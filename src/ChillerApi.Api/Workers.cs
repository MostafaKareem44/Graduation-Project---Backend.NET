using System.Collections.Concurrent;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Api;

public sealed class PredictionWorker(IServiceScopeFactory scopes, WorkerSettings settings,
    IConfiguration config, ILogger<PredictionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Worker:Enabled", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<PredictionProcessor>().ProcessAsync(stoppingToken))
                    continue;
                await Task.Delay(settings.PollMilliseconds, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Prediction worker failed to access processing state ({ErrorType})", error.GetType().Name);
                await Task.Delay(2000, stoppingToken);
            }
        }
    }
}

public sealed record HubSubscription(Guid Session, int Source, Guid Run, string? Device);

public sealed class HubSubscriptions
{
    private readonly ConcurrentDictionary<string, HubSubscription> connections = new();
    public void Add(string connection, HubSubscription subscription) => connections[connection] = subscription;
    public void Remove(string connection) => connections.TryRemove(connection, out _);
    public KeyValuePair<string, HubSubscription>[] Matching(OutboxMessage message) => connections.Where(c =>
        c.Value.Source == message.Source && c.Value.Run == message.RunScope &&
        (c.Value.Device == null || c.Value.Device == message.DeviceId)).ToArray();
}

[Authorize]
public sealed class OperationsHub(HubSubscriptions subscriptions, ChillerDb db) : Hub
{
    public async Task Subscribe(DataSource source, Guid? runId, string? device)
    {
        if (source == DataSource.Historical)
            throw new HubException("Historical imports have no realtime feed.");
        ReadingScope scope;
        try { scope = ReadingScope.From(source, runId); }
        catch (RuleViolation error) { throw new HubException(error.Message); }
        if (device is not null && !await db.Chillers.AnyAsync(c => c.Id == device, Context.ConnectionAborted))
            throw new HubException("Unknown device.");
        subscriptions.Add(Context.ConnectionId, new(Context.User!.Session(), (int)scope.Source, scope.RunScope, device));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed class OutboxWorker(IServiceScopeFactory scopes, IHubContext<OperationsHub> hub,
    HubSubscriptions subscriptions, TimeProvider clock, IConfiguration config, ILogger<OutboxWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Worker:Enabled", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await PublishNextAsync(stoppingToken)) continue;
                await Task.Delay(350, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Outbox publication will retry ({ErrorType})", e.GetType().Name);
                await Task.Delay(1500, stoppingToken);
            }
        }
    }

    public async Task<bool> PublishNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ChillerDb>();
        var now = clock.GetUtcNow();
        var ready = db.OutboxMessages.Where(m => m.PublishedAt == null && (m.LeaseUntil == null || m.LeaseUntil <= now));
        var message = await ready.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync(ct);
        if (message is null) return false;

        var lease = Guid.NewGuid();
        if (await ready.Where(m => m.Id == message.Id).ExecuteUpdateAsync(q =>
            q.SetProperty(m => m.LeaseId, lease).SetProperty(m => m.LeaseUntil, now.AddSeconds(30)), ct) != 1)
            return true;

        var listeners = subscriptions.Matching(message);
        if (listeners.Length > 0)
        {
            var sessions = listeners.Select(x => x.Value.Session).Distinct().ToArray();
            var allowed = (await db.AuthSessions.AsNoTracking().Where(s => sessions.Contains(s.Id) &&
                s.RevokedAt == null && s.ExpiresAt > now &&
                db.AccountRoles.Any(r => r.AccountId == s.AccountId && Roles.Staff.Contains(r.Role)))
                .Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            var targets = listeners.Where(x => allowed.Contains(x.Value.Session)).Select(x => x.Key).ToArray();
            if (targets.Length > 0)
            {
                await hub.Clients.Clients(targets).SendAsync("OperationsChanged", new
                {
                    eventId = message.Id, message.Kind, message.DeviceId, source = ((DataSource)message.Source).ToString(),
                    runId = message.RunScope == Guid.Empty ? (Guid?)null : message.RunScope, message.EntityId
                }, ct);
            }
        }

        await db.OutboxMessages.Where(x => x.Id == message.Id && x.LeaseId == lease)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.PublishedAt, clock.GetUtcNow())
                .SetProperty(x => x.LeaseId, (Guid?)null).SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null), ct);
        return true;
    }
}
