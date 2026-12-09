using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Api;

public static class ApiRoutes
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();
        MapIdentity(api);

        api.MapGet("/chillers", (EquipmentStore store, string? after, int? take, CancellationToken ct) =>
            store.Query().Where(d => after == null || string.Compare(d.Id, after) > 0).OrderBy(d => d.Id)
                .Take(QueryLimits.Size(take)).ToListAsync(ct)).Staff().WithTags("Chillers");
        api.MapGet("/chillers/{id}", async (string id, EquipmentStore store, CancellationToken ct) =>
            await store.Query().SingleOrDefaultAsync(x => x.Id == id, ct) ??
            throw new RuleViolation("Device was not found.", 404)).Staff().WithTags("Chillers");
        api.MapPost("/chillers", async (ChillerInput dto, EquipmentStore store, HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            var result = await store.SaveAsync(dto, null, http.Audit(time), ct);
            return TypedResults.Created("/api/v1/chillers/" + result.Id, result);
        }).RequireAuthorization(p => p.RequireRole(Roles.Admin)).WithTags("Chillers");
        api.MapPut("/chillers/{id}", (string id, ChillerInput dto, EquipmentStore store, HttpContext http, TimeProvider time, CancellationToken ct) =>
            store.SaveAsync(dto, id, http.Audit(time), ct)).RequireAuthorization(p => p.RequireRole(Roles.Admin)).WithTags("Chillers");
        api.MapGet("/chillers/{id}/status", async (string id, DataSource? source, Guid? runId, ReadingQueries reads,
            TimeProvider time, CancellationToken ct) =>
        {
            var reading = await reads.LatestAsync(id, ReadingScope.From(source, runId), ct);
            return new { reading.DeviceId, reading.ObservedAt, reading.ReceivedAt, reading.Values.OperatingStatus,
                reading.QuarantineReason, reading.Source, reading.RunId, minutesSinceReceipt = (time.GetUtcNow() - reading.ReceivedAt).TotalMinutes };
        }).Staff().WithTags("Chillers");

        MapTelemetry(api);
        MapPrediction(api);
        MapMaintenance(api);
        MapReports(api);
    }

    private static void MapIdentity(RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Authentication");
        auth.MapPost("/login", (LoginRequest request, IdentityService identity, HttpContext http, CancellationToken ct) =>
            identity.LoginAsync(request, http.TraceIdentifier, ct)).AllowAnonymous().RequireRateLimiting("login")
            .WithDescription("Exchange username and password for a 15-minute access token and a single-use refresh token.");
        auth.MapPost("/refresh", (RefreshRequest request, IdentityService identity, HttpContext http, CancellationToken ct) =>
            identity.RefreshAsync(request, http.TraceIdentifier, ct)).AllowAnonymous().RequireRateLimiting("login")
            .WithDescription("Rotate a refresh token and revoke the previous access session.");
        auth.MapPost("/logout", async (IdentityService identity, HttpContext http, CancellationToken ct) =>
        {
            await identity.LogoutAsync(http.User.Actor(), http.User.Session(), http.TraceIdentifier, ct);
            return TypedResults.NoContent();
        });

        var admin = api.MapGroup("").RequireAuthorization(p => p.RequireRole(Roles.Admin)).WithTags("Administration");
        admin.MapGet("/users", (ChillerDb db, string? after, int? take, CancellationToken ct) =>
            db.Accounts.AsNoTracking().Where(a => after == null || string.Compare(a.NormalizedUsername, after.ToUpper()) > 0)
                .OrderBy(a => a.NormalizedUsername).Take(QueryLimits.Size(take)).AsSplitQuery()
                .Select(a => new { a.Id, a.Username, roles = a.Roles.Select(r => r.Role),
                    devices = a.Grants.Select(d => d.DeviceId) }).ToListAsync(ct));
        admin.MapPost("/users", async (NewUser request, IdentityService identity, HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            var id = await identity.CreateAsync(request, http.Audit(time), ct);
            return TypedResults.Json(new { id }, statusCode: 201);
        });
        admin.MapPut("/users/{id:guid}/roles", async (Guid id, UpdateRoles request, IdentityService identity,
            HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            await identity.ChangeRolesAsync(id, request, http.Audit(time), ct);
            return TypedResults.NoContent();
        });
        admin.MapGet("/audit-logs", (ChillerDb db, long? before, int? take, CancellationToken ct) =>
            db.AuditLogs.AsNoTracking().Where(a => before == null || a.Id < before).OrderByDescending(a => a.Id)
                .Take(QueryLimits.Size(take)).ToListAsync(ct));
        admin.MapGet("/models", (ChillerDb db, int? take, CancellationToken ct) => db.ModelVersions.AsNoTracking()
            .OrderByDescending(m => m.RegisteredAt).Take(QueryLimits.Size(take))
            .Select(m => new { m.Id, m.Active, m.RegisteredAt }).ToListAsync(ct));
        admin.MapPost("/models", async (ModelManifest manifest, ModelAdministration models, HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            var id = await models.RegisterAsync(manifest, http.Audit(time), ct);
            return TypedResults.Json(new { id }, statusCode: 201);
        }).RequireRateLimiting("models");
        admin.MapPut("/models/active", async (ModelActivation update, ModelAdministration models, HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            await models.ActivateAsync(update.Version, update.Reason, http.Audit(time), ct);
            return TypedResults.NoContent();
        }).RequireRateLimiting("models");
    }

    private static void MapTelemetry(RouteGroupBuilder api)
    {
        var write = api.MapGroup("/telemetry").RequireAuthorization(p => p.RequireRole(Roles.Submitters)).WithTags("Telemetry");
        write.MapPost("", async (SubmitReading request, IngestTelemetry handler, HttpContext http, ChillerDb db, CancellationToken ct) =>
        {
            var source = await AuthorizeReading(request, http, db, ct);
            var result = await handler.HandleAsync(request, source, http.TraceIdentifier, ct);
            return TypedResults.Accepted(result.JobStatusUrl ?? $"/api/v1/readings/{result.ReadingId}", result);
        }).WithDescription("Collector identity determines Live source. Simulator identity requires an owned runId. " +
            "ISO 8601 observedAt requires an offset. Successful retries return the original receipt; changed payloads return 409. " +
            "Quarantined readings have no job. Chilled differential is inlet minus outlet; pressure drop is chilled minus load, in bar.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(409).ProducesProblem(413).ProducesProblem(429);

        write.MapPost("/batch", async (SubmitReading?[] items, IngestTelemetry handler, HttpContext http, ChillerDb db, CancellationToken ct) =>
        {
            if (items.Length is < 1 or > 100)
                throw new RuleViolation("Batch must contain 1 to 100 items.", 400);
            var results = new List<BatchItem>(items.Length);
            for (var i = 0; i < items.Length; i++)
            {
                try
                {
                    var request = items[i] ?? throw new RuleViolation("Reading is required.", 400);
                    var source = await AuthorizeReading(request, http, db, ct);
                    results.Add(new(i, 202, await handler.HandleAsync(request, source, http.TraceIdentifier, ct), null));
                }
                catch (RuleViolation error) { results.Add(new(i, error.Status, null, error.Message)); }
                finally { db.ChangeTracker.Clear(); }
            }
            return TypedResults.Ok(results);
        }).WithDescription("Each well-formed item commits independently. The response identifies item status and receipt by index. " +
            "Malformed JSON or a body above 256 KiB rejects the whole request.");

        api.MapGet("/chillers/{id}/readings/latest",
            (string id, DataSource? source, Guid? runId, ReadingQueries queries, CancellationToken ct) =>
                queries.LatestAsync(id, ReadingScope.From(source, runId), ct)).Staff().WithTags("Telemetry");
        api.MapGet("/chillers/{id}/readings",
            (string id, DataSource? source, Guid? runId, DateTimeOffset? from, DateTimeOffset? to,
                int? take, string? cursor, ReadingQueries queries, CancellationToken ct) =>
                queries.HistoryAsync(id, ReadingScope.From(source, runId), from, to, take, cursor, ct))
            .Staff().WithTags("Telemetry").WithDescription("Descending observation time and reading ID. End is exclusive; " +
                "maximum range 31 days, maximum page 200. Keep source, run, device and explicit range fixed when continuing.");
        api.MapGet("/readings/{id:long}", (long id, ReadingQueries readings, CancellationToken ct) => readings.ByIdAsync(id, ct))
            .Staff().WithTags("Telemetry");
    }

    private static void MapPrediction(RouteGroupBuilder api)
    {
        api.MapGet("/predictions", (DataSource? source, Guid? runId, long? before, int? take, ChillerDb db, CancellationToken ct) =>
            Predictions(source, runId, before, db).OrderByDescending(p => p.Id).Take(QueryLimits.Size(take)).ToListAsync(ct))
            .Staff().WithTags("Predictions");
        api.MapGet("/predictions/{id:long}", async (long id, ChillerDb db, CancellationToken ct) =>
            await db.Predictions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) ??
            throw new RuleViolation("Prediction was not found.", 404)).Staff().WithTags("Predictions");
        api.MapGet("/chillers/{id}/predictions", (string id, DataSource? source, Guid? runId, long? before, int? take,
            ChillerDb db, CancellationToken ct) => Predictions(source, runId, before, db).Where(p => p.DeviceId == id)
                .OrderByDescending(p => p.Id).Take(QueryLimits.Size(take)).ToListAsync(ct)).Staff().WithTags("Predictions");
        api.MapPost("/chillers/{id}/predict", async (string id, ManualPrediction request, TelemetryStore telemetry,
            HttpContext http, TimeProvider time, CancellationToken ct) =>
        {
            var jobId = await telemetry.RequestPredictionAsync(id, request.ReadingId, http.Audit(time), ct);
            return TypedResults.Accepted($"/api/v1/prediction-jobs/{jobId}", new { jobId });
        }).RequireAuthorization(p => p.RequireRole(Roles.Reviewers)).WithTags("Predictions");
        api.MapGet("/prediction-jobs/{id:guid}", async (Guid id, HttpContext http, ChillerDb db, CancellationToken ct) =>
        {
            var job = await db.PredictionJobs.AsNoTracking().Where(j => j.Id == id)
                .Select(j => new { j.Id, j.ReadingId, j.State, j.Attempts, j.ModelVersionId, j.QueuedAt, j.FinishedAt,
                    j.LastError, j.Reading.DeviceId, j.Reading.Source, j.Reading.RunScope, j.Reading.CorrelationId,
                    predictionId = db.Predictions.Where(p => p.JobId == id).Select(p => (long?)p.Id).SingleOrDefault() })
                .SingleOrDefaultAsync(ct) ?? throw new RuleViolation("Prediction job was not found.", 404);
            if (Roles.Submitters.Any(http.User.IsInRole))
            {
                await ApiSupport.EnsureDeviceAsync(http, db, job.DeviceId, ct);
                var simulator = http.User.IsInRole(Roles.Simulator);
                var actor = http.User.Actor();
                if (simulator ? (job.Source != (int)DataSource.Simulation ||
                        !await db.SimulationRuns.AnyAsync(r => r.Id == job.RunScope && r.OwnerId == actor, ct))
                    : job.Source != (int)DataSource.Live)
                    throw new RuleViolation("Prediction job was not found.", 404);
            }
            return new { job.Id, job.ReadingId, job.State, job.Attempts, job.ModelVersionId, job.QueuedAt,
                job.FinishedAt, job.LastError, job.CorrelationId, job.predictionId };
        }).RequireAuthorization(p => p.RequireRole([.. Roles.Staff, .. Roles.Submitters])).WithTags("Predictions");

        var admin = api.MapGroup("/prediction-jobs").RequireAuthorization(p => p.RequireRole(Roles.Admin)).WithTags("Predictions");
        admin.MapGet("/dead-letter", (int? take, ChillerDb db, CancellationToken ct) =>
            db.PredictionJobs.AsNoTracking().Where(j => j.State == JobState.DeadLetter).OrderByDescending(j => j.FinishedAt)
                .Take(QueryLimits.Size(take)).Select(j => new { j.Id, j.ReadingId, j.ModelVersionId, j.Attempts, j.LastError, j.FinishedAt })
                .ToListAsync(ct));
        admin.MapPost("/{id:guid}/retry", async (Guid id, JobRetry request, HttpContext http, TimeProvider time, ChillerDb db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000)
                throw new RuleViolation("Job retry requires a reason.", 400);
            var audit = http.Audit(time);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var changed = await db.PredictionJobs.Where(j => j.Id == id && j.State == JobState.DeadLetter)
                .ExecuteUpdateAsync(q => q.SetProperty(j => j.State, JobState.Pending).SetProperty(j => j.Attempts, 0)
                    .SetProperty(j => j.AvailableAt, audit.At).SetProperty(j => j.FinishedAt, (DateTimeOffset?)null)
                    .SetProperty(j => j.LastError, (string?)null), ct);
            if (changed != 1) throw new RuleViolation("Only dead-letter jobs can be retried.", 409);
            db.AuditLogs.Add(audit.Entry("job.retry", id.ToString(), "DeadLetter", "Pending", request.Reason));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Accepted($"/api/v1/prediction-jobs/{id}");
        });
    }

    private static void MapMaintenance(RouteGroupBuilder api)
    {
        var alerts = api.MapGroup("/alerts").WithTags("Alerts").Staff();
        alerts.MapGet("", (DataSource? source, Guid? runId, AlertState? state, long? before, int? take,
            ChillerDb db, CancellationToken ct) =>
        {
            var scope = ReadingScope.From(source, runId);
            return db.Alerts.AsNoTracking().Where(a => a.Source == (int)scope.Source && a.RunScope == scope.RunScope &&
                (state == null || a.State == state) && (before == null || a.Id < before))
                .OrderByDescending(a => a.Id).Take(QueryLimits.Size(take)).ToListAsync(ct);
        });
        alerts.MapGet("/{id:long}", async (long id, ChillerDb db, CancellationToken ct) =>
        {
            var alert = await db.Alerts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ??
                throw new RuleViolation("Alert was not found.", 404);
            var history = await db.AlertHistory.AsNoTracking().Where(a => a.AlertId == id).OrderByDescending(a => a.Id)
                .Take(100).ToListAsync(ct);
            return new { alert, history };
        });
        foreach (var (name, state) in new[] { ("acknowledge", AlertState.Acknowledged), ("resolve", AlertState.Resolved) })
        {
            alerts.MapPatch("/{id:long}/" + name, (long id, AlertReview request, TimeProvider time,
                HttpContext http, MaintenanceStore store, CancellationToken ct) =>
                store.ReviewAlertAsync(id, request, state, http.Audit(time), ct))
                .RequireAuthorization(p => p.RequireRole(Roles.Reviewers)).ProducesProblem(409).ProducesProblem(422);
        }

        var orders = api.MapGroup("/work-orders").WithTags("Maintenance");
        orders.MapGet("", (DataSource? source, Guid? runId, int? take, long? before, HttpContext http, MaintenanceStore store, CancellationToken ct) =>
            store.Orders(http.User.Actor(), SeeAllOrders(http), ReadingScope.From(source, runId)).Where(o => before == null || o.Id < before)
                .OrderByDescending(o => o.Id).Take(QueryLimits.Size(take)).ToListAsync(ct)).Staff();
        orders.MapGet("/{id:long}", async (long id, HttpContext http, MaintenanceStore store, ChillerDb db, CancellationToken ct) =>
        {
            var order = await store.Orders(http.User.Actor(), SeeAllOrders(http)).SingleOrDefaultAsync(o => o.Id == id, ct) ??
                throw new RuleViolation("Work order was not found.", 404);
            var records = await db.MaintenanceRecords.AsNoTracking().Where(o => o.WorkOrderId == id).OrderBy(o => o.Id)
                .Take(200).ToListAsync(ct);
            return new { order, records };
        }).Staff();
        orders.MapPost("", async (NewWorkOrder request, TimeProvider time, HttpContext http, MaintenanceStore store, CancellationToken ct) =>
        {
            var result = await store.CreateAsync(request, http.Audit(time), ct);
            return TypedResults.Created($"/api/v1/work-orders/{result.Id}", result);
        }).RequireAuthorization(p => p.RequireRole(Roles.Reviewers));
        foreach (var action in Enum.GetValues<WorkAction>())
        {
            orders.MapPatch("/{id:long}/" + action.ToString().ToLowerInvariant(),
                (long id, WorkUpdate request, TimeProvider time, HttpContext http, MaintenanceStore store, CancellationToken ct) =>
                    store.UpdateAsync(id, action, request, Roles.Reviews(http.User), http.Audit(time), ct))
                .RequireAuthorization(p => p.RequireRole(action is WorkAction.Start or WorkAction.Complete ? Roles.Work : Roles.Reviewers))
                .WithDescription("Send the current version with each transition. Approval requires completed work and a recorded inspection.")
                .ProducesProblem(409).ProducesProblem(422);
        }
    }

    private static void MapReports(RouteGroupBuilder api)
    {
        api.MapGet("/faults", (DataSource? source, Guid? runId, long? before, int? take, ChillerDb db, CancellationToken ct) =>
            Faults(source, runId, db).Where(f => before == null || f.Id < before).OrderByDescending(f => f.Id)
                .Take(QueryLimits.Size(take)).ToListAsync(ct)).Staff().WithTags("Faults");
        api.MapGet("/chillers/{id}/faults", (string id, DataSource? source, Guid? runId, long? before, int? take,
            ChillerDb db, CancellationToken ct) => Faults(source, runId, db).Where(f => f.DeviceId == id && (before == null || f.Id < before))
                .OrderByDescending(f => f.Id).Take(QueryLimits.Size(take)).ToListAsync(ct)).Staff().WithTags("Faults");

        api.MapGet("/dashboard/summary", async (DataSource? source, Guid? runId, TimeProvider time, ChillerDb db,
            Reports reportsService, CancellationToken ct) =>
        {
            var scope = ReadingScope.From(source, runId);
            var now = time.GetUtcNow();
            var readings = scope.Filter(db.SensorReadings.AsNoTracking());
            var latest = await reportsService.DashboardReadingsAsync(scope, ct);
            var jobs = db.PredictionJobs.AsNoTracking().Where(j => j.Reading.Source == (int)scope.Source &&
                j.Reading.RunScope == scope.RunScope && (j.State == JobState.Pending || j.State == JobState.Running || j.State == JobState.RetryScheduled));
            var queue = await jobs.GroupBy(_ => 1).Select(g => new { depth = g.Count(), oldest = g.Min(j => j.QueuedAt) })
                .FirstOrDefaultAsync(ct);
            var openAlerts = await db.Alerts.CountAsync(a => a.Source == (int)scope.Source &&
                a.RunScope == scope.RunScope && a.State != AlertState.Resolved, ct);
            var quarantined = await readings.CountAsync(r => r.ObservedAt >= now.AddHours(-24) && r.QuarantineReason != null, ct);
            return new { scope.Source, runId, latest, openAlerts, quarantinedLast24Hours = quarantined,
                queueDepth = queue?.depth ?? 0, oldestPendingSeconds = queue is null ? 0 : (now - queue.oldest).TotalSeconds };
        }).Staff().RequireRateLimiting("reports").WithTags("Dashboard");

        var reports = api.MapGroup("/reports").Staff().RequireRateLimiting("reports").WithTags("Reports");
        reports.MapGet("/performance", (DataSource? source, Guid? runId, string? device, DateTimeOffset? from, DateTimeOffset? to,
            string? bucket, Reports reports, CancellationToken ct) =>
            reports.PerformanceAsync(ReadingScope.From(source, runId), device, from, to, bucket, ct));
        reports.MapGet("/faults", (DataSource? source, Guid? runId, DateTimeOffset? from, DateTimeOffset? to,
            TimeProvider time, ChillerDb db, CancellationToken ct) =>
        {
            var (start, end) = QueryLimits.Range(from, to, time.GetUtcNow(), 366, 30);
            return Faults(source, runId, db).Where(f => f.StartedAt >= start && f.StartedAt < end)
                .GroupBy(f => new { f.FaultCode, f.Verification })
                .Select(g => new { g.Key.FaultCode, g.Key.Verification, count = g.Count() })
                .OrderByDescending(g => g.count).Take(200).ToListAsync(ct);
        });
        reports.MapGet("/maintenance", (DataSource? source, Guid? runId, DateTimeOffset? from, DateTimeOffset? to, TimeProvider time,
            HttpContext http, MaintenanceStore store, CancellationToken ct) =>
        {
            var (start, end) = QueryLimits.Range(from, to, time.GetUtcNow(), 366, 30);
            return store.Orders(http.User.Actor(), SeeAllOrders(http), ReadingScope.From(source, runId))
                .Where(o => o.CreatedAt >= start && o.CreatedAt < end)
                .GroupBy(o => o.State).Select(g => new { state = g.Key, count = g.Count() }).ToListAsync(ct);
        });
    }

    private static IQueryable<Prediction> Predictions(DataSource? source, Guid? runId, long? before, ChillerDb db)
    {
        var scope = ReadingScope.From(source, runId);
        return db.Predictions.AsNoTracking().Where(p => p.Source == (int)scope.Source && p.RunScope == scope.RunScope &&
            (before == null || p.Id < before));
    }

    private static IQueryable<FaultEvent> Faults(DataSource? source, Guid? runId, ChillerDb db)
    {
        var scope = ReadingScope.From(source, runId);
        return db.FaultEvents.AsNoTracking().Where(f => f.Source == (int)scope.Source && f.RunScope == scope.RunScope);
    }

    private static async Task<DataSource> AuthorizeReading(SubmitReading request, HttpContext http, ChillerDb db, CancellationToken ct)
    {
        if (!TelemetryRules.ValidDeviceId(request.DeviceId))
            throw new RuleViolation("Invalid device ID.", 400);
        await ApiSupport.EnsureDeviceAsync(http, db, request.DeviceId, ct);
        var source = http.User.IsInRole(Roles.Simulator) ? DataSource.Simulation : DataSource.Live;
        if (source == DataSource.Simulation && request.RunId is { } run && run != Guid.Empty)
            await ApiSupport.BindSimulationRunAsync(run, http, db, ct);
        return source;
    }

    private static bool SeeAllOrders(HttpContext http) =>
        Roles.Reviews(http.User) || (http.User.IsInRole(Roles.Viewer) && !http.User.IsInRole(Roles.Technician));

    private static T Staff<T>(this T builder) where T : IEndpointConventionBuilder =>
        builder.RequireAuthorization(p => p.RequireRole(Roles.Staff));

    private sealed record ModelActivation(string? Version, string Reason);
    private sealed record JobRetry(string Reason);
    public sealed record BatchItem(int Index, int Status, ReadingReceipt? Receipt, string? Detail);
}
