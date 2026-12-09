using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChillerApi.Api;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.ML.OnnxRuntime;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ChillerApi.Tests;

[Collection("SQL")]
public sealed class ApiTests(SqlFixture fixture)
{
    [SqlFact]
    public async Task ConcurrentRetriesAndOperationalReviewArePersisted()
    {
        using var admin = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        await CreateChiller(admin, "PATH01");
        await fixture.CreateUserAsync(admin, "path-sim", Roles.Simulator, "PATH01");
        await fixture.CreateUserAsync(admin, "path-sim-other", Roles.Simulator, "PATH01");
        var techId = await fixture.CreateUserAsync(admin, "path-tech", Roles.Technician);
        await fixture.CreateUserAsync(admin, "path-other", Roles.Technician);
        await fixture.CreateUserAsync(admin, "path-viewer", Roles.Viewer);
        using var simulator = fixture.Authorized(await fixture.LoginAsync("path-sim"));
        using var otherSimulator = fixture.Authorized(await fixture.LoginAsync("path-sim-other"));
        using var tech = fixture.Authorized(await fixture.LoginAsync("path-tech"));
        using var other = fixture.Authorized(await fixture.LoginAsync("path-other"));
        using var viewer = fixture.Authorized(await fixture.LoginAsync("path-viewer"));

        var run = Guid.NewGuid();
        var input = new SubmitReading("PATH01", DateTimeOffset.UtcNow.AddMinutes(-10), 1,
            new() { ChilledInC = 9m, ChilledOutC = 8m }, run);
        var requests = Enumerable.Range(0, 8).Select(_ => simulator.PostAsJsonAsync("/api/v1/telemetry", input)).ToArray();
        var responses = await Task.WhenAll(requests);
        var receipts = new List<ReadingReceipt>();
        foreach (var response in responses)
        {
            using (response) receipts.Add(await Read<ReadingReceipt>(response, HttpStatusCode.Accepted));
        }
        var receipt = receipts[0];
        Assert.All(receipts, r => Assert.Equal(receipt, r));
        using (var conflict = await simulator.PostAsJsonAsync("/api/v1/telemetry", input with { Values = new() { ChilledInC = 18 } }))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var wrongOwner = await otherSimulator.PostAsJsonAsync("/api/v1/telemetry", input))
            Assert.Equal(HttpStatusCode.Forbidden, wrongOwner.StatusCode);
        using (var missingScope = await admin.GetAsync("/api/v1/chillers/PATH01/readings/latest"))
            Assert.Equal(HttpStatusCode.NotFound, missingScope.StatusCode);
        using (var latest = await admin.GetAsync($"/api/v1/chillers/PATH01/readings/latest?source=Simulation&runId={run}"))
        {
            var result = await Json(latest);
            Assert.Equal(1m, result.GetProperty("values").GetProperty("chilledDeltaTC").GetDecimal());
        }

        await ProcessAsync();
        using (var job = await simulator.GetAsync(receipt.JobStatusUrl))
            Assert.Equal("Succeeded", (await Json(job)).GetProperty("state").GetString());
        using (var wrongJob = await otherSimulator.GetAsync(receipt.JobStatusUrl))
            Assert.Equal(HttpStatusCode.NotFound, wrongJob.StatusCode);

        using (var next = await simulator.PostAsJsonAsync("/api/v1/telemetry", input with { ObservedAt = input.ObservedAt.AddMinutes(5) }))
            Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
        await ProcessAsync();
        using var alerts = await admin.GetAsync($"/api/v1/alerts?source=Simulation&runId={run}");
        var alert = Assert.Single((await Json(alerts)).EnumerateArray());
        var alertId = alert.GetProperty("id").GetInt64();
        Assert.Equal(2, alert.GetProperty("occurrences").GetInt32());
        using (var history = await admin.GetAsync($"/api/v1/chillers/PATH01/readings?source=Simulation&runId={run}&take=1"))
        {
            var page = await Json(history);
            Assert.Single(page.GetProperty("items").EnumerateArray());
            var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
            using var older = await admin.GetAsync($"/api/v1/chillers/PATH01/readings?source=Simulation&runId={run}&take=1&cursor={cursor}");
            Assert.Equal(receipt.ReadingId, Assert.Single((await Json(older)).GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        }
        using (var dashboard = await viewer.GetAsync($"/api/v1/dashboard/summary?source=Simulation&runId={run}"))
            Assert.Equal(0, (await Json(dashboard)).GetProperty("queueDepth").GetInt32());
        using (var performance = await viewer.GetAsync($"/api/v1/reports/performance?source=Simulation&runId={run}"))
            Assert.NotEmpty((await Json(performance)).EnumerateArray());

        using var created = await admin.PostAsJsonAsync("/api/v1/work-orders", new NewWorkOrder("PATH01", "Check cooling", alertId));
        var order = await Json(created, HttpStatusCode.Created);
        var path = $"/api/v1/work-orders/{order.GetProperty("id").GetInt64()}";
        using (var invalid = await admin.PatchAsJsonAsync(path + "/approve", Change(1)))
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        using (var assign = await admin.PatchAsJsonAsync(path + "/assign", Change(1) with { AssigneeId = techId }))
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        using (var hidden = await other.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var startOther = await other.PatchAsJsonAsync(path + "/start", Change(2)))
            Assert.Equal(HttpStatusCode.NotFound, startOther.StatusCode);
        using (var viewerApprove = await viewer.PatchAsJsonAsync(path + "/approve", Change(2)))
            Assert.Equal(HttpStatusCode.Forbidden, viewerApprove.StatusCode);

        var transitions = await Task.WhenAll(tech.PatchAsJsonAsync(path + "/start", Change(2)),
            tech.PatchAsJsonAsync(path + "/start", Change(2)));
        foreach (var transition in transitions) transition.Dispose();
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, transitions.Select(r => r.StatusCode).Order());
        using (var complete = await tech.PatchAsJsonAsync(path + "/complete", Change(3) with { Actions = "Inspected pump", Parts = "Seal" }))
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        using (var noInspection = await admin.PatchAsJsonAsync(path + "/approve", Change(4)))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, noInspection.StatusCode);
        using (var approved = await admin.PatchAsJsonAsync(path + "/approve",
            Change(4) with { Reason = "Inspection completed", InspectionPassed = true, FaultVerified = true }))
            Assert.Equal("Approved", (await Json(approved)).GetProperty("state").GetString());
        using (var faults = await viewer.GetAsync($"/api/v1/faults?source=Simulation&runId={run}"))
            Assert.Equal("EngineerReviewedSimulation", Assert.Single((await Json(faults)).EnumerateArray())
                .GetProperty("verification").GetString());

        await using var db = fixture.Db();
        Assert.Equal(2, await db.SensorReadings.CountAsync(r => r.RunScope == run));
        Assert.Equal(2, await db.Predictions.CountAsync(p => p.RunScope == run));
        Assert.Equal(1, await db.Alerts.CountAsync(a => a.RunScope == run && a.State == AlertState.Resolved));
        Assert.True(await db.OutboxMessages.AnyAsync(m => m.RunScope == run && m.Kind == "alert.updated"));
    }

    [SqlFact]
    public async Task DenialPathsAndRefreshRotationDoNotLeakCredentialsOrData()
    {
        using var admin = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        using var anonymous = fixture.Client;
        using (var request = await anonymous.GetAsync("/api/v1/chillers"))
            Assert.Equal(HttpStatusCode.Unauthorized, request.StatusCode);
        await CreateChiller(admin, "SEC01", allowLive: true);
        await CreateChiller(admin, "SEC02", allowLive: true);
        var id = await fixture.CreateUserAsync(admin, "sec-collector", Roles.Collector, "SEC01");
        var credentials = await fixture.LoginAsync("sec-collector");
        using var collector = fixture.Authorized(credentials);
        var jwt = new JwtSecurityTokenHandler();
        var active = jwt.ReadJwtToken(credentials.AccessToken);
        var prior = DateTime.UtcNow;
        var expiredToken = jwt.WriteToken(new JwtSecurityToken(active.Issuer, active.Audiences.Single(),
            active.Claims.Where(c => c.Type is "sub" or "sid" or "role"), prior.AddMinutes(-30), prior.AddMinutes(-1),
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(fixture.Key)), SecurityAlgorithms.HmacSha256)));
        using (var expired = fixture.Authorized(credentials with { AccessToken = expiredToken }))
        using (var denial = await expired.PostAsync("/api/v1/auth/logout", null))
            Assert.Equal(HttpStatusCode.Unauthorized, denial.StatusCode);

        using (var denied = await collector.PostAsJsonAsync("/api/v1/telemetry",
            new SubmitReading("SEC02", DateTimeOffset.UtcNow, 1, new())))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var hub = await collector.PostAsync("/hubs/operations/negotiate?negotiateVersion=1", null))
            Assert.Equal(HttpStatusCode.Forbidden, hub.StatusCode);
        using (var hub = await anonymous.PostAsync("/hubs/operations/negotiate?negotiateVersion=1", null))
            Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
        using (var hub = await admin.PostAsync("/hubs/operations/negotiate?negotiateVersion=1", null))
            Assert.Equal(HttpStatusCode.OK, hub.StatusCode);

        using (var over = await collector.PostAsync("/api/v1/telemetry", new StringContent(new string(' ', 270000), Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        using (var window = await admin.GetAsync("/api/v1/chillers/SEC01/readings?from=2000-01-01T00:00:00Z&to=2025-01-01T00:00:00Z"))
            Assert.Equal(HttpStatusCode.BadRequest, window.StatusCode);
        using (var schema = await collector.PostAsync("/api/v1/telemetry", new StringContent(
            """{"deviceId":"SEC01","observedAt":"2025-01-01T00:15:00Z","schemaVersion":1,"values":{"anomalyLabel":2}}""",
            Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.BadRequest, schema.StatusCode);

        var suspect = new SubmitReading("SEC01", DateTimeOffset.UtcNow, 1, new SensorValues { GasInletPressureKPa = 400 });
        using (var accepted = await collector.PostAsJsonAsync("/api/v1/telemetry", suspect))
        {
            var data = await Read<ReadingReceipt>(accepted, HttpStatusCode.Accepted);
            Assert.Null(data.JobId);
            Assert.NotNull(data.QuarantineReason);
        }
        using (var batch = await collector.PostAsJsonAsync("/api/v1/telemetry/batch",
            new SubmitReading?[] { suspect, suspect with { DeviceId = "SEC02" }, null }))
        {
            var items = await Json(batch);
            Assert.Equal(new[] { 202, 403, 400 }, items.EnumerateArray().Select(x => x.GetProperty("status").GetInt32()));
            Assert.NotEqual(0, items[0].GetProperty("receipt").GetProperty("readingId").GetInt64());
        }
        using (var refresh = await anonymous.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(credentials.RefreshToken)))
        {
            var newTokens = await Read<Tokens>(refresh, HttpStatusCode.OK);
            using var updated = fixture.Authorized(newTokens);
            using (var retired = await collector.PostAsync("/api/v1/auth/logout", null))
                Assert.Equal(HttpStatusCode.Unauthorized, retired.StatusCode);
            using (var reuse = await anonymous.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(credentials.RefreshToken)))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
                Assert.DoesNotContain(credentials.RefreshToken, await reuse.Content.ReadAsStringAsync());
            }
            using (var logout = await updated.PostAsync("/api/v1/auth/logout", null))
                Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            using (var retired = await updated.PostAsync("/api/v1/auth/logout", null))
                Assert.Equal(HttpStatusCode.Unauthorized, retired.StatusCode);
        }
        using (var access = await admin.PutAsJsonAsync($"/api/v1/users/{id}/roles", new UpdateRoles([], null)))
            Assert.Equal(HttpStatusCode.NoContent, access.StatusCode);
        Assert.DoesNotContain(fixture.Logs, x => x.Contains(credentials.RefreshToken) || x.Contains(credentials.AccessToken));
        await using var db = fixture.Db();
        Assert.False(await db.SensorReadings.AnyAsync(r => r.DeviceId == "SEC02"));
        Assert.Equal(1, await db.SensorReadings.CountAsync(r => r.DeviceId == "SEC01"));
    }

    [SqlFact]
    public async Task WorkerRecoversExpiredLeaseAndPreservesPinnedModelAcrossTimeout()
    {
        using var admin = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        await CreateChiller(admin, "JOBS01", allowLive: true);
        await fixture.CreateUserAsync(admin, "jobs-collector", Roles.Collector, "JOBS01");
        using var collector = fixture.Authorized(await fixture.LoginAsync("jobs-collector"));

        var now = DateTimeOffset.UtcNow.AddMinutes(-20);
        using var first = await collector.PostAsJsonAsync("/api/v1/telemetry",
            new SubmitReading("JOBS01", now, 1, new SensorValues { ChilledInC = 9, ChilledOutC = 8 }));
        var unavailable = (await Read<ReadingReceipt>(first, HttpStatusCode.Accepted)).JobId;
        var manifest = Manifest("window-v1", "window.onnx", history: 2);
        await using (var db = fixture.Db())
        {
            db.ModelVersions.Add(new ModelVersion { Id = manifest.Version, Active = true,
                ManifestJson = JsonSerializer.Serialize(manifest, DataJson.Options), RegisteredAt = now });
            await db.SaveChangesAsync();
        }
        using var second = await collector.PostAsJsonAsync("/api/v1/telemetry",
            new SubmitReading("JOBS01", now.AddMinutes(10), 1, new SensorValues { ChilledInC = 9, ChilledOutC = 8 }));
        var insufficient = (await Read<ReadingReceipt>(second, HttpStatusCode.Accepted)).JobId;
        using var third = await collector.PostAsJsonAsync("/api/v1/telemetry",
            new SubmitReading("JOBS01", now.AddMinutes(15), 1, new SensorValues { ChilledInC = 10, ChilledOutC = 9 }));
        var timeout = (await Read<ReadingReceipt>(third, HttpStatusCode.Accepted)).JobId;
        await using (var db = fixture.Db())
        {
            var job = await db.PredictionJobs.SingleAsync(j => j.Id == insufficient);
            job.State = JobState.Running;
            job.Attempts = 1;
            job.LeaseUntil = now;
            job.LeaseId = Guid.NewGuid();
            await db.SaveChangesAsync();
        }

        await ProcessAsync(new SlowPredictor(), new(TimeoutSeconds: 1), max: 10);
        await using (var db = fixture.Db())
        {
            Assert.Equal(PredictionStatus.ModelUnavailable, await db.Predictions.Where(p => p.JobId == unavailable)
                .Select(p => p.Status).SingleAsync());
            Assert.Equal(PredictionStatus.InsufficientHistory, await db.Predictions.Where(p => p.JobId == insufficient)
                .Select(p => p.Status).SingleAsync());
            var job = await db.PredictionJobs.SingleAsync(j => j.Id == timeout);
            Assert.Equal(JobState.RetryScheduled, job.State);
            Assert.Equal("InferenceTimeout", job.LastError);
            Assert.Equal(manifest.Version, job.ModelVersionId);
            Assert.False(await db.Predictions.AnyAsync(p => p.JobId == timeout));
            job.AvailableAt = now;
            (await db.ModelVersions.SingleAsync(m => m.Active)).Active = false;
            await db.SaveChangesAsync();
        }
        await ProcessAsync(new FastPredictor(), max: 10);
        await using var final = fixture.Db();
        var prediction = await final.Predictions.SingleAsync(p => p.JobId == timeout);
        Assert.Equal("window-v1", prediction.ModelVersionId);
        Assert.Equal(2, prediction.InputRows);
        Assert.Equal(PredictionStatus.Completed, prediction.Status);
    }

    [SqlFact]
    public async Task ModelDigestMismatchPreventsRegistration()
    {
        using var admin = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        using var viewerBootstrap = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        await fixture.CreateUserAsync(viewerBootstrap, "model-viewer", Roles.Viewer);
        using var viewer = fixture.Authorized(await fixture.LoginAsync("model-viewer"));
        var manifest = Manifest("wrong-hash", "sample.onnx");
        await File.WriteAllBytesAsync(Path.Combine(fixture.ModelDirectory, manifest.Artifact), [1, 2, 3]);
        using (var denied = await viewer.PostAsJsonAsync("/api/v1/models", manifest, DataJson.Options))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var response = await admin.PostAsJsonAsync("/api/v1/models", manifest, DataJson.Options);
        var instance = await Json(response, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("SHA-256", instance.GetProperty("detail").GetString());
        await using var db = fixture.Db();
        Assert.False(await db.ModelVersions.AnyAsync(m => m.Id == manifest.Version));
    }

    [SqlFact]
    public async Task ApprovedOnnxModelProducesScoreForLiveReadingAndCanBeRolledBack()
    {
        using var admin = fixture.Authorized(await fixture.LoginAsync("test-admin"));
        await CreateChiller(admin, "ONNX01", allowLive: true);
        await fixture.CreateUserAsync(admin, "onnx-collector", Roles.Collector, "ONNX01");
        using var collector = fixture.Authorized(await fixture.LoginAsync("onnx-collector"));

        // Opset 13 ReduceMean with keepdims=0, one [1,1,1] float input and one scalar output.
        var artifact = Convert.FromBase64String("CAg6bAorCgVpbnB1dBIFc2NvcmUiClJlZHVjZU1lYW4qDwoIa2VlcGRpbXMYAKABAhIPY2hpbGxlci1maXh0dXJlWhsKBWlucHV0EhIKEAgBEgwKAggBCgIIAQoCCAFiDwoFc2NvcmUSBgoECAESAEICEA0=");
        var manifest = Manifest("synthetic-approved", "scalar-fixture.onnx") with
        {
            Sha256 = Convert.ToHexString(SHA256.HashData(artifact)),
            GoldenCases = [new([0.25f], 0.25f, 0.0001f)],
            TaskType = PredictionTask.Forecast,
            HorizonMinutes = 30
        };
        await File.WriteAllBytesAsync(Path.Combine(fixture.ModelDirectory, manifest.Artifact), artifact);
        using (var registered = await admin.PostAsJsonAsync("/api/v1/models", manifest, DataJson.Options))
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        using (var activated = await admin.PutAsJsonAsync("/api/v1/models/active",
            new { version = manifest.Version, reason = "Synthetic ONNX acceptance" }))
            Assert.Equal(HttpStatusCode.NoContent, activated.StatusCode);

        try
        {
            using var accepted = await collector.PostAsJsonAsync("/api/v1/telemetry",
                new SubmitReading("ONNX01", DateTimeOffset.UtcNow, 1, new SensorValues { ChilledInC = 8.5m, ChilledOutC = 8m }));
            var receipt = await Read<ReadingReceipt>(accepted, HttpStatusCode.Accepted);
            await ProcessAsync();
            await using var db = fixture.Db();
            var result = await db.Predictions.SingleAsync(p => p.JobId == receipt.JobId);
            Assert.Equal(manifest.Version, result.ModelVersionId);
            Assert.Equal(PredictionStatus.Completed, result.Status);
            Assert.Equal(0.5m, result.Score);
            Assert.Null(result.Probability);
            Assert.Equal(PredictionTask.Forecast, result.TaskType);
            Assert.Equal(30, result.HorizonMinutes);
        }
        finally
        {
            using var rolledBack = await admin.PutAsJsonAsync("/api/v1/models/active",
                new { version = (string?)null, reason = "End of synthetic acceptance" });
            Assert.Equal(HttpStatusCode.NoContent, rolledBack.StatusCode);
        }
    }

    [SqlFact]
    public async Task HistoricalImportStoresTrainingLabelsWithoutJobsAndCanBeResumed()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "sample.csv");
        var run = Guid.NewGuid();
        await using var db = fixture.Db();
        var importer = new HistoricalImporter(db, TimeProvider.System);
        var initial = await importer.ImportAsync(file, TimeZoneInfo.Utc, run, null, CancellationToken.None);
        var repeated = await importer.ImportAsync(file, TimeZoneInfo.Utc, run, null, CancellationToken.None);
        Assert.Equal(2, initial.Accepted);
        Assert.Equal(0, initial.Rejected);
        Assert.Equal(0, repeated.Accepted);
        Assert.Equal(2, repeated.Duplicates);
        Assert.Equal(2, await db.SensorReadings.CountAsync(r => r.RunScope == run));
        Assert.Equal("SyntheticUnverified", (await db.FaultEvents.SingleAsync(r => r.RunScope == run)).Verification);
        Assert.False(await db.PredictionJobs.AnyAsync(j => j.Reading.RunScope == run));
        Assert.False(await db.Alerts.AnyAsync(a => a.RunScope == run));
    }

    [SqlFact]
    public async Task OutboxDeliversToSubscribedScopeAndStopsAfterSessionRevocation()
    {
        var tokens = await fixture.LoginAsync("test-admin");
        using var admin = fixture.Authorized(tokens);
        await CreateChiller(admin, "HUB01");
        using var testDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = testDeadline.Token;
        using var socket = await fixture.SocketClient(tokens).ConnectAsync(new Uri("ws://localhost/hubs/operations"), ct);
        await SendAsync(socket, "{\"protocol\":\"json\",\"version\":1}", ct);
        Assert.Contains("{}", await ReceiveAsync(socket, ct));
        var run = Guid.NewGuid();
        await SendAsync(socket, JsonSerializer.Serialize(new
        {
            type = 1, invocationId = "scope-1", target = "Subscribe", arguments = new object[] { "Simulation", run, "HUB01" }
        }), ct);
        var confirmation = await ReceiveAsync(socket, ct);
        Assert.Contains("scope-1", confirmation);
        Assert.DoesNotContain("\"error\"", confirmation);

        await SeedMessageAsync(Guid.NewGuid(), 1, ct);
        await SeedMessageAsync(run, 2, ct);
        while (await fixture.Outbox.PublishNextAsync(ct)) { }
        var notification = await ReceiveAsync(socket, ct);
        Assert.Contains("OperationsChanged", notification);
        Assert.Contains(run.ToString(), notification);
        Assert.Contains("\"entityId\":2", notification);
        Assert.DoesNotContain("\"entityId\":1", notification);

        using (var logout = await admin.PostAsync("/api/v1/auth/logout", null, ct))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await SeedMessageAsync(run, 3, ct);
        while (await fixture.Outbox.PublishNextAsync(ct)) { }
        using var noEvent = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReceiveAsync(socket, noEvent.Token));
    }

    private async Task SeedMessageAsync(Guid run, int entity, CancellationToken ct)
    {
        await using var db = fixture.Db();
        db.OutboxMessages.Add(new OutboxMessage { Kind = "prediction.ready", Source = (int)DataSource.Simulation,
            RunScope = run, DeviceId = "HUB01", EntityId = entity, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    private static Task SendAsync(WebSocket socket, string json, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json + "\u001e")), WebSocketMessageType.Text,
            endOfMessage: true, ct);

    private static async Task<string> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var data = new MemoryStream();
        WebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            data.Write(buffer, 0, part.Count);
        } while (!part.EndOfMessage);
        return Encoding.UTF8.GetString(data.ToArray());
    }

    private async Task ProcessAsync(IFaultPredictionService? live = null, WorkerSettings? settings = null, int max = 50)
    {
        using var onnx = new OnnxPredictor(fixture.ModelDirectory);
        for (var i = 0; i < max; i++)
        {
            await using var db = fixture.Db();
            var processor = new PredictionProcessor(db, TimeProvider.System, settings ?? new(), new DemoPredictor(), live ?? onnx);
            if (!await processor.ProcessAsync(CancellationToken.None))
                return;
        }
        Assert.Fail("The fixture did not drain its eligible jobs.");
    }

    private static ModelManifest Manifest(string version, string path, int history = 1) => new(version, "onnx",
        OrtEnv.Instance().GetVersionString(), path, new string('0', 64), [new("chilledDeltaTC", "degC", "float32")],
        "reject", history, 5, PredictionTask.Detection, null, "input", "score", "score", "low-output",
        0.8m, [new(new float[history], 0, 0.001f)]);

    private static async Task CreateChiller(HttpClient admin, string id, bool allowLive = false)
    {
        using var response = await admin.PostAsJsonAsync("/api/v1/chillers",
            new ChillerInput(id, id, "Test lab", "Synthetic test", 300, allowLive));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static WorkUpdate Change(int version) => new(version, null, null, null, null, null, null, null);

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK) =>
        await Read<JsonElement>(response, status);

    private sealed class SlowPredictor : IFaultPredictionService
    {
        public async Task<InferenceResult> PredictAsync(InferenceInput input, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    private sealed class FastPredictor : IFaultPredictionService
    {
        public Task<InferenceResult> PredictAsync(InferenceInput input, CancellationToken cancellationToken) =>
            Task.FromResult(new InferenceResult(PredictionStatus.Completed, 0.1m));
    }
}
