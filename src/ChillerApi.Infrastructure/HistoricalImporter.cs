using System.Data;
using System.Diagnostics;
using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed record ImportResult(Guid RunId, long Scanned, long Accepted, long Rejected, long Duplicates,
    double ElapsedSeconds, long PeakWorkingSetBytes, IReadOnlyList<long> MalformedLines);
public sealed record ImportProgress(long Scanned, long Accepted, long Rejected, long Duplicates);

public sealed class HistoricalImporter(ChillerDb db, TimeProvider clock)
{
    private const int BatchSize = 5000;

    public async Task<ImportResult> ImportAsync(string path, TimeZoneInfo timezone, Guid run, int? maxRows, CancellationToken ct,
        Action<ImportProgress>? progress = null)
    {
        if (run == Guid.Empty)
            throw new RuleViolation("An explicit nonempty historical run identity is required.", 400);
        var stopwatch = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        long scanned = 0, rejected = 0, accepted = 0, duplicates = 0;
        var badLines = new List<long>();
        var batch = new List<(SensorReading Reading, CsvReading Csv)>(BatchSize);
        var known = new Dictionary<string, (string Model, decimal Capacity)>(StringComparer.Ordinal);
        var observed = clock.GetUtcNow();
        var nextUpdate = 50000;
        foreach (var (line, csv) in CsvDataset.Stream(path, timezone, ct))
        {
            if (maxRows.HasValue && scanned >= maxRows) break;
            scanned++;
            if (csv is null || !Compatible(csv, known))
            {
                rejected++;
                if (badLines.Count < 20) badLines.Add(line);
                continue;
            }

            SensorReading row;
            try { row = TelemetryRules.Prepare(csv.ToReading(run), DataSource.Historical, observed, "import-" + run.ToString("N")); }
            catch (RuleViolation)
            {
                rejected++;
                if (badLines.Count < 20) badLines.Add(line);
                continue;
            }

            if (!known.ContainsKey(csv.DeviceId))
            {
                if (!await EnsureDeviceAsync(csv, run, ct))
                {
                    rejected++;
                    if (badLines.Count < 20) badLines.Add(line);
                    continue;
                }
                known.Add(csv.DeviceId, (csv.Model, csv.RatedCapacityTr));
            }
            batch.Add((row, csv));
            if (batch.Count >= BatchSize) await FlushAsync();
        }

        if (batch.Count > 0) await FlushAsync();
        return new(run, scanned, accepted, rejected, duplicates, stopwatch.Elapsed.TotalSeconds, process.PeakWorkingSet64, badLines);

        async Task FlushAsync()
        {
            var result = await WriteBatchWithRetryAsync(batch, run, ct);
            accepted += result.Accepted;
            duplicates += result.Duplicates;
            rejected += batch.Count - result.Accepted - result.Duplicates;
            batch.Clear();
            if (scanned >= nextUpdate)
            {
                progress?.Invoke(new(scanned, accepted, rejected, duplicates));
                nextUpdate += 50000;
            }
        }
    }

    private async Task<(int Accepted, int Duplicates)> WriteBatchWithRetryAsync(
        List<(SensorReading Reading, CsvReading Csv)> batch, Guid run, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await WriteBatchAsync(batch, run, ct); }
            catch (SqlException error) when (attempt < 2 && error.Number is -2 or 1205 or 64 or 233)
            { await Task.Delay(TimeSpan.FromSeconds(attempt + 1), ct); }
        }
    }

    private static bool Compatible(CsvReading csv, Dictionary<string, (string Model, decimal Capacity)> known) =>
        !known.TryGetValue(csv.DeviceId, out var prior) || (prior.Model == csv.Model && prior.Capacity == csv.RatedCapacityTr);

    private async Task<bool> EnsureDeviceAsync(CsvReading csv, Guid run, CancellationToken ct)
    {
        var already = await db.HistoricalDevices.FindAsync([run, csv.DeviceId], ct);
        if (already is not null)
            return already.ReportedModel == csv.Model && already.RatedCapacityTr == csv.RatedCapacityTr;

        if (!await db.Chillers.AnyAsync(x => x.Id == csv.DeviceId, ct))
        {
            var location = await db.Locations.SingleOrDefaultAsync(x => x.Name == "Synthetic historical data", ct) ??
                new Location { Name = "Synthetic historical data" };
            var model = await db.ChillerModels.SingleOrDefaultAsync(x => x.Name == csv.Model && x.RatedCapacityTr == csv.RatedCapacityTr, ct) ??
                new ChillerModel { Name = csv.Model, RatedCapacityTr = csv.RatedCapacityTr };
            db.Chillers.Add(new Chiller { Id = csv.DeviceId, Name = csv.DeviceId, Location = location, Model = model });
        }
        db.HistoricalDevices.Add(new HistoricalDevice { DeviceId = csv.DeviceId, RunScope = run,
            ReportedModel = csv.Model, RatedCapacityTr = csv.RatedCapacityTr });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }

    private async Task<(int Accepted, int Duplicates)> WriteBatchAsync(
        List<(SensorReading Reading, CsvReading Csv)> batch, Guid run, CancellationToken ct)
    {
        var stageJson = SerializeStage(batch);
        var connection = (SqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        try
        {
            await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await using var command = new SqlCommand(CreateStage + CommitStage, connection, tx) { CommandTimeout = 60 };
            command.Parameters.Add("@rows", SqlDbType.NVarChar, -1).Value = stageJson;
            command.Parameters.Add("@run", SqlDbType.UniqueIdentifier).Value = run;
            command.Parameters.Add("@source", SqlDbType.Int).Value = (int)DataSource.Historical;
            var total = (0, 0);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct)) total = (reader.GetInt32(0), reader.GetInt32(1));
            }
            await tx.CommitAsync(ct);
            return total;
        }
        finally { await connection.CloseAsync(); }
    }

    private static string SerializeStage(List<(SensorReading Reading, CsvReading Csv)> batch) =>
        JsonSerializer.Serialize(batch.Select((item, index) =>
        {
            var (row, csv) = item;
            var fault = csv.Fault;
            var hasLabel = fault.AnomalyLabel > 0;
            var metadata = hasLabel ? JsonSerializer.Serialize(new { fault.Description, fault.RelatedComponent, fault.RelatedSensor,
                fault.ExpectedBehavior, fault.Severity, fault.RelationshipConfidence }, DataJson.Options) : null;
            return new { RowNumber = index, row.DeviceId, row.ObservedAt, row.ReceivedAt, row.SchemaVersion, row.ValuesJson,
                row.ActualCapacityTr, row.ThermalCop, row.ChilledDeltaTC, row.PayloadHash, row.CorrelationId, row.QuarantineReason,
                FaultId = hasLabel ? fault.Id : null, FaultCode = hasLabel ? fault.Category : null, FaultMetadata = metadata,
                FaultStart = fault.StartedAt, FaultEnd = fault.EndedAt, Anomaly = fault.AnomalyLabel,
                Degradation = fault.DegradationLevel };
        }));

    private const string CreateStage = """
        SET NOCOUNT ON;
        CREATE TABLE #ChillerImport (
            RowNumber int NOT NULL, DeviceId nvarchar(32) COLLATE DATABASE_DEFAULT NOT NULL,
            ObservedAt datetimeoffset(7) NOT NULL, ReceivedAt datetimeoffset(7) NOT NULL, SchemaVersion int NOT NULL,
            ValuesJson nvarchar(max) NOT NULL, ActualCapacityTr decimal(15,6) NULL, ThermalCop decimal(15,6) NULL,
            ChilledDeltaTC decimal(15,6) NULL, PayloadHash char(64) COLLATE DATABASE_DEFAULT NOT NULL,
            CorrelationId varchar(64) NOT NULL, QuarantineReason nvarchar(160) NULL,
            FaultId nvarchar(100) COLLATE DATABASE_DEFAULT NULL, FaultCode nvarchar(120) COLLATE DATABASE_DEFAULT NULL,
            FaultMetadata nvarchar(max) NULL, FaultStart datetimeoffset(7) NULL, FaultEnd datetimeoffset(7) NULL,
            Anomaly int NOT NULL, Degradation decimal(20,8) NULL,
            PRIMARY KEY (DeviceId, ObservedAt, RowNumber)
        );
        INSERT #ChillerImport
        SELECT RowNumber, DeviceId, ObservedAt, ReceivedAt, SchemaVersion, ValuesJson, ActualCapacityTr, ThermalCop,
            ChilledDeltaTC, PayloadHash, CorrelationId, QuarantineReason, FaultId, FaultCode, FaultMetadata,
            FaultStart, FaultEnd, Anomaly, Degradation
        FROM OPENJSON(@rows) WITH (
            RowNumber int, DeviceId nvarchar(32), ObservedAt datetimeoffset(7), ReceivedAt datetimeoffset(7),
            SchemaVersion int, ValuesJson nvarchar(max), ActualCapacityTr decimal(15,6), ThermalCop decimal(15,6),
            ChilledDeltaTC decimal(15,6), PayloadHash char(64), CorrelationId varchar(64), QuarantineReason nvarchar(160),
            FaultId nvarchar(100), FaultCode nvarchar(120), FaultMetadata nvarchar(max),
            FaultStart datetimeoffset(7), FaultEnd datetimeoffset(7), Anomaly int, Degradation decimal(20,8)
        ) OPTION (MAXDOP 1);

        """;

    private const string CommitStage = """
        CREATE TABLE #Added (Id bigint, DeviceId nvarchar(32) COLLATE DATABASE_DEFAULT,
            ObservedAt datetimeoffset(7), PRIMARY KEY (DeviceId, ObservedAt));
        SELECT d.DeviceId, d.ObservedAt, d.FirstRow, r.PayloadHash AS ExistingHash INTO #Identities
        FROM (SELECT DeviceId, ObservedAt, MIN(RowNumber) AS FirstRow FROM #ChillerImport GROUP BY DeviceId, ObservedAt) d
        OUTER APPLY (
            SELECT TOP (1) PayloadHash FROM chiller.SensorReadings WITH (UPDLOCK, HOLDLOCK,
                INDEX(IX_SensorReadings_Source_RunScope_DeviceId_ObservedAt), FORCESEEK)
            WHERE Source = @source AND RunScope = @run AND DeviceId = d.DeviceId AND ObservedAt = d.ObservedAt
        ) r OPTION (MAXDOP 1);
        CREATE UNIQUE CLUSTERED INDEX IX_Identities ON #Identities(DeviceId, ObservedAt) WITH (MAXDOP = 1);
        INSERT chiller.SensorReadings (DeviceId, Source, RunScope, ObservedAt, ReceivedAt, SchemaVersion,
            ValuesJson, ActualCapacityTr, ThermalCop, ChilledDeltaTC, PayloadHash, CorrelationId, QuarantineReason)
        OUTPUT inserted.Id, inserted.DeviceId, inserted.ObservedAt INTO #Added
        SELECT s.DeviceId, @source, @run, s.ObservedAt, s.ReceivedAt, s.SchemaVersion, s.ValuesJson, s.ActualCapacityTr,
            s.ThermalCop, s.ChilledDeltaTC, s.PayloadHash, s.CorrelationId, s.QuarantineReason
        FROM #Identities d INNER JOIN #ChillerImport s
        ON s.DeviceId = d.DeviceId AND s.ObservedAt = d.ObservedAt AND s.RowNumber = d.FirstRow
        WHERE d.ExistingHash IS NULL
        OPTION (MAXDOP 1);
        DECLARE @accepted int = @@ROWCOUNT;

        IF EXISTS (SELECT 1 FROM #ChillerImport WHERE Anomaly > 0) AND @accepted > 0
        BEGIN
            SELECT a.Id AS ReadingId, s.* INTO #Labels
            FROM #Added a INNER JOIN #Identities d ON d.DeviceId = a.DeviceId AND d.ObservedAt = a.ObservedAt
            INNER JOIN #ChillerImport s ON s.DeviceId = d.DeviceId AND s.ObservedAt = d.ObservedAt AND s.RowNumber = d.FirstRow
            WHERE s.Anomaly > 0 OPTION (MAXDOP 1);

            INSERT chiller.FaultTypes (Code)
            SELECT DISTINCT FaultCode FROM #Labels l
            WHERE NOT EXISTS (SELECT 1 FROM chiller.FaultTypes t WITH (UPDLOCK, HOLDLOCK) WHERE t.Code = l.FaultCode)
            OPTION (MAXDOP 1);

            WITH Incidents AS (
                SELECT *, ROW_NUMBER() OVER (PARTITION BY DeviceId, FaultId ORDER BY RowNumber) AS Rank FROM #Labels
            )
            INSERT chiller.FaultEvents (DeviceId, FaultCode, Source, RunScope, ExternalId, StartedAt, EndedAt, Verification, MetadataJson)
            SELECT DeviceId, FaultCode, @source, @run, FaultId, FaultStart, FaultEnd, 'SyntheticUnverified', FaultMetadata
            FROM Incidents l WHERE Rank = 1 AND NOT EXISTS (
                SELECT 1 FROM chiller.FaultEvents f WITH (UPDLOCK, HOLDLOCK)
                WHERE f.Source = @source AND f.RunScope = @run AND f.DeviceId = l.DeviceId AND f.ExternalId = l.FaultId
            ) OPTION (MAXDOP 1);
            INSERT chiller.TrainingAnnotations (ReadingId, FaultEventId, AnomalyLabel, DegradationLevel)
            SELECT l.ReadingId, f.Id, l.Anomaly, l.Degradation FROM #Labels l INNER JOIN chiller.FaultEvents f
            ON f.Source = @source AND f.RunScope = @run AND f.DeviceId = l.DeviceId AND f.ExternalId = l.FaultId
            OPTION (MAXDOP 1);
            DROP TABLE #Labels;
        END;

        SELECT @accepted AS Accepted, COUNT(*) - @accepted AS Duplicates
        FROM #ChillerImport s INNER JOIN #Identities d ON d.DeviceId = s.DeviceId AND d.ObservedAt = s.ObservedAt
        INNER JOIN #ChillerImport winner ON winner.DeviceId = d.DeviceId AND winner.ObservedAt = d.ObservedAt
           AND winner.RowNumber = d.FirstRow
        WHERE s.PayloadHash = COALESCE(d.ExistingHash, winner.PayloadHash) OPTION (MAXDOP 1);
        DROP TABLE #Added;
        DROP TABLE #Identities;
        DROP TABLE #ChillerImport;
        """;
}
