using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed record PerformanceBucket(DateTimeOffset BucketStart, int Samples, decimal? AverageCoolingTr,
    decimal? AverageThermalCop, decimal? AverageChilledDeltaTC);
public sealed record DashboardReading(string DeviceId, DateTimeOffset ObservedAt, DateTimeOffset LastReceivedAt);

public sealed class Reports(ChillerDb db, TimeProvider clock)
{
    public Task<List<DashboardReading>> DashboardReadingsAsync(ReadingScope scope, CancellationToken ct) =>
        db.Database.SqlQuery<DashboardReading>($"""
            SELECT TOP (200) c.Id AS DeviceId, observed.ObservedAt, received.ReceivedAt AS LastReceivedAt
            FROM chiller.Chillers c
            CROSS APPLY (
                SELECT TOP (1) r.ObservedAt
                FROM chiller.SensorReadings r
                WHERE r.Source = {(int)scope.Source} AND r.RunScope = {scope.RunScope} AND r.DeviceId = c.Id
                ORDER BY r.ObservedAt DESC
            ) observed
            CROSS APPLY (
                SELECT TOP (1) r.ReceivedAt
                FROM chiller.SensorReadings r
                WHERE r.Source = {(int)scope.Source} AND r.RunScope = {scope.RunScope} AND r.DeviceId = c.Id
                ORDER BY r.ReceivedAt DESC
            ) received
            ORDER BY c.Id
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<PerformanceBucket>> PerformanceAsync(ReadingScope scope, string? device,
        DateTimeOffset? from, DateTimeOffset? to, string? bucket, CancellationToken ct)
    {
        var (start, end) = QueryLimits.Range(from, to, clock.GetUtcNow(), 31);
        var width = bucket switch { null or "hour" => 60, "day" => 1440, "15min" => 15,
            _ => throw new RuleViolation("Bucket must be 15min, hour or day.", 400) };
        var epoch = DateTimeOffset.UnixEpoch;
        var query = scope.Filter(db.SensorReadings.AsNoTracking()).Where(r => r.ObservedAt >= start &&
            r.ObservedAt < end && r.QuarantineReason == null);
        if (device is not null) query = query.Where(r => r.DeviceId == device);
        var values = await query.GroupBy(r => EF.Functions.DateDiffMinute(epoch, r.ObservedAt) / width)
            .Select(g => new { Bucket = g.Key, Count = g.Count(), CoolingTr = g.Average(r => r.ActualCapacityTr),
                Cop = g.Average(r => r.ThermalCop), Delta = g.Average(r => r.ChilledDeltaTC) })
            .OrderBy(x => x.Bucket).ToListAsync(ct);

        return values.Select(x => new PerformanceBucket(epoch.AddMinutes((long)x.Bucket * width),
            x.Count, x.CoolingTr, x.Cop, x.Delta)).ToArray();
    }
}
