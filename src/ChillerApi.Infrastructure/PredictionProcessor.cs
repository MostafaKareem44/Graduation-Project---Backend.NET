using System.Diagnostics;
using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed record WorkerSettings(int MaxAttempts = 4, int LeaseSeconds = 45, int TimeoutSeconds = 15,
    int PollMilliseconds = 350, bool GroupAlerts = true);

public sealed class PredictionProcessor(ChillerDb db, TimeProvider time, WorkerSettings settings, DemoPredictor demo, IFaultPredictionService live)
{
    public async Task<bool> ProcessAsync(CancellationToken stoppingToken)
    {
        var now = time.GetUtcNow();
        await db.PredictionJobs.Where(j => j.State == JobState.Running && j.LeaseUntil <= now && j.Attempts >= settings.MaxAttempts)
            .ExecuteUpdateAsync(p => p.SetProperty(j => j.State, JobState.DeadLetter)
                .SetProperty(j => j.FinishedAt, now).SetProperty(j => j.LeaseId, (Guid?)null)
                .SetProperty(j => j.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(j => j.LastError, "LeaseExpired"), stoppingToken);

        var ready = db.PredictionJobs.Where(j => j.Attempts < settings.MaxAttempts &&
            (((j.State == JobState.Pending || j.State == JobState.RetryScheduled) && j.AvailableAt <= now) ||
                (j.State == JobState.Running && j.LeaseUntil <= now)));
        var id = await ready.OrderBy(j => j.AvailableAt).ThenBy(j => j.Id).Select(j => (Guid?)j.Id)
            .FirstOrDefaultAsync(stoppingToken);
        if (id is null) return false;

        var lease = Guid.NewGuid();
        var acquired = await ready.Where(j => j.Id == id).ExecuteUpdateAsync(j => j
            .SetProperty(x => x.State, JobState.Running).SetProperty(x => x.LeaseId, lease)
            .SetProperty(x => x.LeaseUntil, now.AddSeconds(settings.LeaseSeconds))
            .SetProperty(x => x.Attempts, x => x.Attempts + 1), stoppingToken);
        if (acquired != 1) return true;

        var job = await db.PredictionJobs.AsNoTracking().Include(x => x.Reading).SingleAsync(x => x.Id == id, stoppingToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var prediction = await InferAsync(job, deadline.Token);
            await CompleteAsync(job, lease, prediction, stoppingToken);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var failedAt = time.GetUtcNow();
            var terminal = job.Attempts >= settings.MaxAttempts;
            var reason = deadline.IsCancellationRequested ? "InferenceTimeout" : error.GetType().Name;
            await db.PredictionJobs.Where(x => x.Id == id && x.LeaseId == lease && x.State == JobState.Running)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.State, terminal ? JobState.DeadLetter : JobState.RetryScheduled)
                    .SetProperty(j => j.LastError, reason).SetProperty(j => j.LeaseId, (Guid?)null)
                    .SetProperty(j => j.LeaseUntil, (DateTimeOffset?)null)
                    .SetProperty(j => j.FinishedAt, terminal ? failedAt : null)
                    .SetProperty(j => j.AvailableAt, failedAt.AddSeconds(Math.Min(120, 2 << Math.Min(job.Attempts, 6)))),
                    stoppingToken);
        }
        return true;
    }

    private async Task<Prediction> InferAsync(PredictionJob job, CancellationToken ct)
    {
        var reading = job.Reading;
        var prediction = new Prediction { JobId = job.Id, ReadingId = reading.Id, DeviceId = reading.DeviceId,
            Source = reading.Source, RunScope = reading.RunScope, ModelVersionId = job.ModelVersionId, AnchorAt = reading.ObservedAt };
        if (job.ModelVersionId == "unavailable")
        {
            prediction.Status = PredictionStatus.ModelUnavailable;
            prediction.Detail = "No approved live model was active when the job was queued.";
            return prediction;
        }

        var model = await db.ModelVersions.AsNoTracking().SingleAsync(m => m.Id == job.ModelVersionId, ct);
        var manifest = JsonSerializer.Deserialize<ModelManifest>(model.ManifestJson, DataJson.Options)!;
        prediction.TaskType = manifest.TaskType;
        prediction.HorizonMinutes = manifest.HorizonMinutes;
        var earliest = reading.ObservedAt.AddMinutes(-(manifest.HistoryRows - 1) * manifest.SampleMinutes);
        var history = await db.SensorReadings.AsNoTracking().Where(r => r.DeviceId == reading.DeviceId &&
            r.Source == reading.Source && r.RunScope == reading.RunScope && r.ObservedAt >= earliest &&
            r.ObservedAt <= reading.ObservedAt && r.QuarantineReason == null)
            .OrderByDescending(r => r.ObservedAt).Take(manifest.HistoryRows)
            .Select(r => new { r.ObservedAt, r.ValuesJson }).ToListAsync(ct);
        history.Reverse();
        prediction.InputRows = history.Count;
        prediction.WindowStart = history.Count == 0 ? null : history[0].ObservedAt;
        if (history.Count != manifest.HistoryRows ||
            history.Where((item, index) => item.ObservedAt != earliest.AddMinutes(index * manifest.SampleMinutes)).Any())
        {
            prediction.Status = PredictionStatus.InsufficientHistory;
            prediction.Detail = "The approved sampling window is incomplete.";
            return prediction;
        }

        IFaultPredictionService predictor = job.ModelVersionId == "demo-v1" ? demo : live;
        var input = new InferenceInput(manifest, history.Select(r =>
            JsonSerializer.Deserialize<SensorValues>(r.ValuesJson, DataJson.Options)!).ToArray());
        var stopwatch = Stopwatch.StartNew();
        var result = await predictor.PredictAsync(input, ct);
        prediction.ModelMilliseconds = (int)stopwatch.ElapsedMilliseconds;
        prediction.Status = result.Status;
        prediction.Score = result.Score;
        prediction.Probability = result.Probability;
        prediction.FaultCode = result.Score >= manifest.AlertThreshold ? result.FaultCode : null;
        prediction.Detail = result.Detail;
        return prediction;
    }

    private async Task CompleteAsync(PredictionJob job, Guid lease, Prediction prediction, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.PredictionJobs.Where(j => j.Id == job.Id && j.LeaseId == lease &&
                j.State == JobState.Running && j.LeaseUntil > now)
            .ExecuteUpdateAsync(j => j.SetProperty(x => x.State, JobState.Succeeded).SetProperty(x => x.FinishedAt, now)
                .SetProperty(x => x.LeaseId, (Guid?)null).SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(x => x.LastError, (string?)null), ct);
        if (changed != 1) return;

        prediction.CreatedAt = now;
        prediction.QueueToResultMilliseconds = (int)Math.Clamp((now - job.QueuedAt).TotalMilliseconds, 0, int.MaxValue);
        db.Predictions.Add(prediction);
        await db.SaveChangesAsync(ct);
        db.OutboxMessages.Add(Message("prediction.ready", prediction, prediction.Id));

        if (prediction.FaultCode is { } fault)
        {
            var alert = await db.Alerts.SingleOrDefaultAsync(a => a.Source == prediction.Source &&
                a.RunScope == prediction.RunScope && a.DeviceId == prediction.DeviceId && a.FaultCode == fault &&
                a.State != AlertState.Resolved, ct);
            if (alert is not null && !settings.GroupAlerts)
            {
                var prior = alert.State;
                alert.State = AlertState.Resolved;
                alert.Version++;
                db.AlertHistory.Add(new AlertHistory { AlertId = alert.Id, PriorState = prior,
                    ResultingState = AlertState.Resolved, Reason = "Superseded by a later qualifying prediction.", At = now });
                db.OutboxMessages.Add(Message("alert.updated", prediction, alert.Id));
                await db.SaveChangesAsync(ct);
                alert = null;
            }

            if (alert is null)
            {
                alert = new Alert { DeviceId = prediction.DeviceId, Source = prediction.Source, RunScope = prediction.RunScope,
                    FaultCode = fault, PredictionId = prediction.Id, LatestPredictionId = prediction.Id, LastSeenAt = now, OpenedAt = now };
                db.Alerts.Add(alert);
                await db.SaveChangesAsync(ct);
                db.AlertHistory.Add(new AlertHistory { AlertId = alert.Id, ResultingState = alert.State, At = now });
            }
            else
            {
                alert.Repeat(prediction.Id, now);
            }
            db.OutboxMessages.Add(Message("alert.updated", prediction, alert.Id));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static OutboxMessage Message(string kind, Prediction prediction, long entity) => new()
    {
        Kind = kind, DeviceId = prediction.DeviceId, Source = prediction.Source, RunScope = prediction.RunScope,
        EntityId = entity, CreatedAt = prediction.CreatedAt
    };
}
