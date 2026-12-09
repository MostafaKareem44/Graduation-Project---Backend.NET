using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ChillerApi.Api;
using ChillerApi.Application;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var command = args.FirstOrDefault() is "migrate" or "bootstrap-admin" or "import" ? args[0] : null;
var builder = WebApplication.CreateBuilder(command is null ? args : []);
var config = builder.Configuration;
var connection = config.GetConnectionString("ChillerDb") ??
    "Server=lpc:.;Database=ChillerApi;Integrated Security=True;Encrypt=Mandatory;TrustServerCertificate=False";
builder.Services.AddDbContext<ChillerDb>(o => o.UseSqlServer(connection, sql => sql.CommandTimeout(30)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ITelemetryStore, TelemetryStore>();
builder.Services.AddScoped<TelemetryStore>();
builder.Services.AddScoped<IngestTelemetry>();
builder.Services.AddScoped<ReadingQueries>();
builder.Services.AddScoped<EquipmentStore>();
builder.Services.AddScoped<Reports>();
builder.Services.AddScoped<MaintenanceStore>();
builder.Services.AddScoped<HistoricalImporter>();
builder.Services.AddScoped<PredictionProcessor>();
builder.Services.AddScoped<ModelAdministration>();
builder.Services.AddSingleton<DemoPredictor>();
builder.Services.AddSingleton(_ => new OnnxPredictor(Path.GetFullPath(config["Models:Directory"] ?? "models/artifacts")));
builder.Services.AddSingleton<IFaultPredictionService>(s => s.GetRequiredService<OnnxPredictor>());
builder.Services.AddScoped<IdentityService>();
builder.Services.AddSingleton<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.AddSingleton(_ => TokenSettings.From(config));
builder.Services.AddSingleton(new WorkerSettings(GroupAlerts: config.GetValue("Worker:GroupAlerts", true)));
builder.Services.AddHostedService<PredictionWorker>();
builder.Services.AddHostedService<OutboxWorker>();
builder.Services.AddSingleton<HubSubscriptions>();
builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 4096)
    .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddChillerOpenApi();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
    c.ProblemDetails.Extensions["traceId"] = c.HttpContext.TraceIdentifier);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    o.SerializerOptions.Converters.Add(new OffsetJsonConverter());
    o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<TokenSettings>((options, tokens) =>
    {
        options.TokenValidationParameters = tokens.Validation();
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                if (context.Principal is not { } principal ||
                    !Guid.TryParse(principal.FindFirstValue(TokenSettings.SubjectClaim), out var actor) ||
                    !Guid.TryParse(principal.FindFirstValue(TokenSettings.SessionClaim), out var session))
                {
                    context.Fail("Invalid session.");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<ChillerDb>();
                var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                var roles = await db.AuthSessions.Where(s => s.Id == session && s.AccountId == actor &&
                    s.RevokedAt == null && s.ExpiresAt > now)
                    .SelectMany(s => db.AccountRoles.Where(r => r.AccountId == s.AccountId).Select(r => r.Role))
                    .ToListAsync(context.HttpContext.RequestAborted);
                if (roles.Count == 0 || !roles.ToHashSet().SetEquals(
                    principal.FindAll(TokenSettings.RoleClaim).Select(r => r.Value)))
                    context.Fail("Invalid session.");
            }
        };
    });
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
            context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await ApiSupport.Problem(context.HttpContext, 429, "Request budget exceeded. Retry later.")
            .ExecuteAsync(context.HttpContext);
    };
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        RateLimitPartition.GetFixedWindowLimiter(http.User.Identity?.IsAuthenticated == true
            ? http.User.Actor().ToString() : "ip:" + http.Connection.RemoteIpAddress, _ => new()
            {
                Window = TimeSpan.FromSeconds(10), PermitLimit = config.GetValue("Limits:RequestsPerTenSeconds", 300),
                QueueLimit = 0
            }));
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new() { Window = TimeSpan.FromMinutes(1), PermitLimit = 20, QueueLimit = 0 }));
    o.AddConcurrencyLimiter("reports", policy => { policy.PermitLimit = 4; policy.QueueLimit = 0; });
    o.AddConcurrencyLimiter("models", policy => { policy.PermitLimit = 1; policy.QueueLimit = 0; });
});
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 262144);
var origins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (origins.Length > 0)
    builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));
builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders =
    ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

await using var app = builder.Build();
if (command is not null)
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<ChillerDb>();
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
    if (command == "migrate")
    {
        await db.Database.MigrateAsync(cancel.Token);
        Console.WriteLine("SQL Server migrations applied.");
    }
    else if (command == "bootstrap-admin")
    {
        if (args.Length != 2 || string.IsNullOrEmpty(config["Bootstrap:Password"]))
            throw new InvalidOperationException("Usage: bootstrap-admin <username>. Supply Bootstrap__Password securely.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancel.Token);
        if (await db.Accounts.AnyAsync(cancel.Token))
            throw new InvalidOperationException("Bootstrap is allowed only with an empty account database.");
        var id = await services.GetRequiredService<IdentityService>().CreateAsync(
            new(args[1], config["Bootstrap:Password"]!, [Roles.Admin], null),
            new(null, DateTimeOffset.UtcNow, "bootstrap"), cancel.Token);
        await transaction.CommitAsync(cancel.Token);
        Console.WriteLine($"Administrator account created: {id}");
    }
    else
    {
        if (args.Length is < 4 or > 5 || !Guid.TryParse(args[3], out var runId) || runId == Guid.Empty ||
            args.Length == 5 && (!int.TryParse(args[4], out var limit) || limit < 1))
            throw new InvalidOperationException("Usage: import <csvPath> <timezoneId> <runId> [maxRows]");
        var result = await services.GetRequiredService<HistoricalImporter>().ImportAsync(args[1],
            TimeZoneInfo.FindSystemTimeZoneById(args[2]), runId, args.Length == 5 ? int.Parse(args[4], CultureInfo.InvariantCulture) : null,
            cancel.Token, progress => Console.Error.WriteLine(
                $"Historical import: {progress.Scanned} scanned, {progress.Accepted} accepted, {progress.Rejected} rejected, {progress.Duplicates} duplicates"));
        Console.WriteLine(JsonSerializer.Serialize(result, DataJson.Options));
    }
    return;
}

_ = app.Services.GetRequiredService<TokenSettings>();
app.UseForwardedHeaders();
app.UseMiddleware<ApiMetrics>();
app.UseExceptionHandler(handler => handler.Run(async http =>
{
    var error = http.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var status = error switch
    {
        RuleViolation domain => domain.Status,
        BadHttpRequestException invalid => invalid.StatusCode,
        DbUpdateConcurrencyException => 409,
        DbUpdateException conflict when SqlErrors.Unique(conflict) => 409,
        SqlException { Number: -2 or 1205 } => 503,
        _ => 500
    };
    if (status >= 500)
        app.Logger.LogWarning("Request {TraceId} failed with {ErrorType}", http.TraceIdentifier, error?.GetType().Name);
    if (status == 503) http.Response.Headers.RetryAfter = "2";
    var message = error is RuleViolation rule ? rule.Message : status switch
    {
        409 => "A concurrent update or duplicate resource caused a conflict.",
        503 => "Storage is temporarily busy. Retry later.",
        _ => null
    };
    await ApiSupport.Problem(http, status, message).ExecuteAsync(http);
}));
app.UseStatusCodePages(context => ApiSupport.Problem(context.HttpContext, context.HttpContext.Response.StatusCode)
    .ExecuteAsync(context.HttpContext));
app.Use(async (http, next) =>
{
    if (http.Request.ContentLength > 262144)
    {
        await ApiSupport.Problem(http, 413, "Request body exceeds 256 KiB.").ExecuteAsync(http);
        return;
    }
    await next(http);
});
if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
    app.Use(async (http, next) =>
    {
        if (!http.Request.IsHttps && http.Request.Path != "/health")
        {
            await ApiSupport.Problem(http, 400, "HTTPS is required.").ExecuteAsync(http);
            return;
        }
        await next(http);
    });
if (origins.Length > 0) app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
if (app.Environment.IsDevelopment())
    app.UseWhen(http => http.Request.Path.StartsWithSegments("/demo") && http.Connection.RemoteIpAddress is { } ip &&
                       System.Net.IPAddress.IsLoopback(ip), local => { local.UseDefaultFiles(); local.UseStaticFiles(); });
app.UseAuthorization();

app.MapGet("/health", async (ChillerDb db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "Healthy" }) :
        Results.Json(new { status = "Unavailable" }, statusCode: 503)).AllowAnonymous();
app.MapOpenApi().RequireAuthorization(p => p.RequireRole(Roles.Staff));
app.MapHub<OperationsHub>("/hubs/operations", o => o.CloseOnAuthenticationExpiration = true)
    .RequireAuthorization(p => p.RequireRole(Roles.Staff));
ApiRoutes.Map(app);
await app.RunAsync();

public partial class Program;

internal sealed class OffsetJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (raw is not { Length: >= 20 } || (raw[^1] != 'Z' && raw[^6] is not ('+' or '-')) ||
            !reader.TryGetDateTimeOffset(out var parsed))
            throw new JsonException("An ISO 8601 timestamp with a UTC offset is required.");
        return parsed.ToUniversalTime();
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime());
}
