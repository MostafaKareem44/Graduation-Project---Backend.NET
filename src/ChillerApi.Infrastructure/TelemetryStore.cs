using System.Globalization;
using System.Text;
using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public static class SqlErrors
{
    public static bool Unique(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };
}

public sealed record ReadingScope(DataSource Source, Guid RunScope)
{
    public static ReadingScope From(DataSource? source, Guid? runId)
    {
        var value = source ?? DataSource.Live;
        if (!Enum.IsDefined(value) || (value == DataSource.Live ? runId.HasValue : runId is null || runId == Guid.Empty))
            throw new RuleViolation("Select a source with a runId for Simulation or Historical only.", 400);

        return new(value, runId ?? Guid.Empty);
    }

    public IQueryable<SensorReading> Filter(IQueryable<SensorReading> query) =>
        query.Where(r => r.Source == (int)Source && r.RunScope == RunScope);
}

public sealed class TelemetryStore(ChillerDb db) : ITelemetryStore
{
    public async Task<ReadingReceipt> AcceptAsync(SensorReading reading, CancellationToken ct)
    {
        var device = await db.Chillers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reading.DeviceId, ct);
        if (device is null)
            throw new RuleViolation("Device was not found.", 404);
        if (reading.Source == (int)DataSource.Live && !device.AllowsLive)
            throw new RuleViolation("This device is configured for synthetic telemetry.", 403);

        var existing = await FindAsync(reading, ct);
        if (existing is not null)
            return existing;

        db.SensorReadings.Add(reading);
        PredictionJob? job = null;
        if (reading.QuarantineReason is null && reading.Source != (int)DataSource.Historical)
        {
            job = NewJob(reading, await ModelIdAsync(reading.Source, ct), reading.ReceivedAt);
            job.OriginalIngestionJob = true;
            db.PredictionJobs.Add(job);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (SqlErrors.Unique(error))
        {
            db.ChangeTracker.Clear();
            return await FindAsync(reading, ct) ?? throw new RuleViolation("A concurrent write must be retried.", 409);
        }

        return Receipt(reading, job?.Id);
    }

    public async Task<Guid> RequestPredictionAsync(string device, long readingId, AuditContext audit, CancellationToken ct)
    {
        var reading = await db.SensorReadings.SingleOrDefaultAsync(x => x.Id == readingId && x.DeviceId == device, ct)
            ?? throw new RuleViolation("Reading was not found.", 404);
        if (reading.Source == (int)DataSource.Historical || reading.QuarantineReason is not null)
            throw new RuleViolation("Historical or quarantined measurements cannot be queued.");

        var model = await ModelIdAsync(reading.Source, ct);
        var existing = await db.PredictionJobs.Where(j => j.ReadingId == readingId && j.ModelVersionId == model)
            .Select(j => (Guid?)j.Id).SingleOrDefaultAsync(ct);
        if (existing.HasValue) return existing.Value;

        var job = NewJob(reading, model, audit.At);
        db.PredictionJobs.Add(job);
        db.AuditLogs.Add(audit.Entry("prediction.request", job.Id.ToString(), result: model));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (SqlErrors.Unique(error))
        {
            db.ChangeTracker.Clear();
            return await db.PredictionJobs.Where(j => j.ReadingId == readingId && j.ModelVersionId == model)
                .Select(j => j.Id).SingleAsync(ct);
        }
        return job.Id;
    }

    private async Task<string> ModelIdAsync(int source, CancellationToken ct)
    {
        if (source == (int)DataSource.Simulation) return "demo-v1";
        return await db.ModelVersions.Where(m => m.Active).Select(m => m.Id).SingleOrDefaultAsync(ct) ?? "unavailable";
    }

    private static PredictionJob NewJob(SensorReading reading, string model, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), Reading = reading, ModelVersionId = model, AvailableAt = now, QueuedAt = now
    };

    private async Task<ReadingReceipt?> FindAsync(SensorReading value, CancellationToken ct)
    {
        var found = await db.SensorReadings.AsNoTracking().Where(r => r.Source == value.Source && r.RunScope == value.RunScope &&
                r.DeviceId == value.DeviceId && r.ObservedAt == value.ObservedAt)
            .Select(r => new { Reading = r, Job = db.PredictionJobs.Where(j => j.ReadingId == r.Id && j.OriginalIngestionJob)
                .Select(j => (Guid?)j.Id).SingleOrDefault() })
            .SingleOrDefaultAsync(ct);
        if (found is null) return null;
        if (found.Reading.PayloadHash != value.PayloadHash || found.Reading.SchemaVersion != value.SchemaVersion)
            throw new RuleViolation("This reading identity already has a different payload.", 409);
        return Receipt(found.Reading, found.Job);
    }

    private static ReadingReceipt Receipt(SensorReading reading, Guid? jobId) => new(reading.Id, jobId, reading.CorrelationId,
        jobId.HasValue ? $"/api/v1/prediction-jobs/{jobId}" : null, reading.QuarantineReason);
}

public sealed class ReadingQueries(ChillerDb db, TimeProvider clock)
{
    public async Task<ReadingView> LatestAsync(string device, ReadingScope scope, CancellationToken ct)
    {
        var reading = await scope.Filter(db.SensorReadings.AsNoTracking()).Where(x => x.DeviceId == device)
            .OrderByDescending(x => x.ObservedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct)
            ?? throw new RuleViolation("No reading was found in this scope.", 404);
        return View(reading);
    }

    public async Task<ReadingPage> HistoryAsync(string device, ReadingScope scope, DateTimeOffset? from,
        DateTimeOffset? to, int? size, string? cursor, CancellationToken ct)
    {
        var (start, end) = QueryLimits.Range(from, to, clock.GetUtcNow(), 31);
        var count = QueryLimits.Size(size);
        var query = scope.Filter(db.SensorReadings.AsNoTracking()).Where(x =>
            x.DeviceId == device && x.ObservedAt >= start && x.ObservedAt < end);
        if (cursor is not null)
        {
            var (at, id) = ReadCursor(cursor);
            if (at < start || at >= end)
                throw new RuleViolation("Cursor falls outside the requested interval.", 400);
            query = query.Where(x => x.ObservedAt < at || (x.ObservedAt == at && x.Id < id));
        }
        var rows = await query.OrderByDescending(x => x.ObservedAt).ThenByDescending(x => x.Id).Take(count + 1).ToListAsync(ct);
        return new(rows.Take(count).Select(View).ToArray(), rows.Count <= count ? null : WriteCursor(rows[count - 1]));
    }

    public async Task<ReadingView> ByIdAsync(long id, CancellationToken ct)
    {
        var row = await db.SensorReadings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new RuleViolation("Reading was not found.", 404);
        return View(row);
    }

    private static ReadingView View(SensorReading row) => new(row.Id, row.DeviceId, row.ObservedAt, row.ReceivedAt,
        (DataSource)row.Source, row.RunScope == Guid.Empty ? null : row.RunScope, row.SchemaVersion,
        JsonSerializer.Deserialize<SensorValues>(row.ValuesJson, DataJson.Options)!, row.QuarantineReason);

    private static string WriteCursor(SensorReading row) => Convert.ToBase64String(
        Encoding.ASCII.GetBytes(FormattableString.Invariant($"{row.ObservedAt.UtcTicks}:{row.Id}")));

    private static (DateTimeOffset, long) ReadCursor(string cursor)
    {
        Span<byte> decoded = stackalloc byte[48];
        if (!Convert.TryFromBase64String(cursor, decoded, out var used))
            throw new RuleViolation("Invalid cursor.", 400);
        var parts = Encoding.ASCII.GetString(decoded[..used]).Split(':');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks is < 0 or > 3155378975999999999L ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new RuleViolation("Invalid cursor.", 400);
        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }
}

public static class QueryLimits
{
    public static (DateTimeOffset Start, DateTimeOffset End) Range(DateTimeOffset? from, DateTimeOffset? to,
        DateTimeOffset now, int maxDays, int defaultDays = 1)
    {
        var end = (to ?? now).ToUniversalTime();
        if (end < DateTimeOffset.UnixEpoch || end > now.AddMinutes(5))
            throw new RuleViolation("Query end must be between 1970 and the current time plus five minutes.", 400);
        var start = (from ?? end.AddDays(-defaultDays)).ToUniversalTime();
        if (start < DateTimeOffset.UnixEpoch || start >= end || end - start > TimeSpan.FromDays(maxDays))
            throw new RuleViolation($"Query range must be greater than zero and at most {maxDays} days.", 400);
        return (start, end);
    }

    public static int Size(int? take) => take is null ? 50 : take is >= 1 and <= 200 ? take.Value :
        throw new RuleViolation("Page size must be between 1 and 200.", 400);
}
