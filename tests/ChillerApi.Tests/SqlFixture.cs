using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ChillerApi.Api;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ChillerApi.Tests;

public sealed class SqlFactAttribute : FactAttribute
{
    public SqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CHILLER_TEST_SQL")))
            Skip = "Set CHILLER_TEST_SQL to an instance that permits a new disposable test database.";
    }
}

[CollectionDefinition("SQL", DisableParallelization = true)]
public sealed class SqlCollection : ICollectionFixture<SqlFixture>;

public sealed class SqlFixture : IAsyncLifetime
{
    public readonly string Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
    public readonly string Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    public readonly string ModelDirectory = Path.Combine(Path.GetTempPath(), "chiller-models-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> previousEnvironment = new();
    private TestHost? host;
    private DbContextOptions<ChillerDb>? options;
    private readonly TestLogs logs = new();
    public ChillerDb Db() => new(options!);
    public HttpClient Client => host!.CreateClient();
    public IReadOnlyCollection<string> Logs => logs.Messages;
    public OutboxWorker Outbox => host!.Services.GetServices<IHostedService>().OfType<OutboxWorker>().Single();

    public WebSocketClient SocketClient(Tokens tokens)
    {
        var socket = host!.Server.CreateWebSocketClient();
        socket.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + tokens.AccessToken;
        return socket;
    }

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable("CHILLER_TEST_SQL");
        if (string.IsNullOrWhiteSpace(configured)) return;
        var connection = new SqlConnectionStringBuilder(configured) { InitialCatalog = "ChillerApiTest_" + Guid.NewGuid().ToString("N") };
        options = new DbContextOptionsBuilder<ChillerDb>().UseSqlServer(connection.ConnectionString).Options;
        Directory.CreateDirectory(ModelDirectory);
        Set("ConnectionStrings__ChillerDb", connection.ConnectionString);
        Set("Auth__SigningKeyBase64", Key);
        Set("Models__Directory", ModelDirectory);
        Set("Worker__Enabled", "false");
        Set("Limits__RequestsPerTenSeconds", "1000");
        await using (var db = Db()) await db.Database.MigrateAsync();
        host = new TestHost(logs);

        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IdentityService>();
        await accounts.CreateAsync(new("test-admin", Password, [Roles.Admin], null), new(null, DateTimeOffset.UtcNow, "test"),
            TestContextToken.None);
    }

    public async Task DisposeAsync()
    {
        host?.Dispose();
        if (options is not null)
        {
            await using var db = Db();
            if (db.Database.GetDbConnection().Database.StartsWith("ChillerApiTest_", StringComparison.Ordinal))
                await db.Database.EnsureDeletedAsync();
        }
        if (Directory.Exists(ModelDirectory)) Directory.Delete(ModelDirectory, recursive: true);
        foreach (var (name, value) in previousEnvironment) Environment.SetEnvironmentVariable(name, value);
    }

    public async Task<Tokens> LoginAsync(string username)
    {
        using var client = Client;
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(username, Password));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Tokens>())!;
    }

    public HttpClient Authorized(Tokens tokens)
    {
        var client = Client;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    public async Task<Guid> CreateUserAsync(HttpClient admin, string username, string role, params string[] devices)
    {
        using var response = await admin.PostAsJsonAsync("/api/v1/users", new NewUser(username, Password, [role], devices));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private void Set(string name, string value)
    {
        previousEnvironment[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    private sealed class TestHost(TestLogs logs) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Testing")
            .ConfigureLogging(o => o.AddProvider(logs));
    }
}

internal sealed class TestLogs : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Logger(Messages);
    public void Dispose() { }

    private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }
}
