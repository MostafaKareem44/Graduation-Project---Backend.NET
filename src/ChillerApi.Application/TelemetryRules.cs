using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChillerApi.Contracts;
using ChillerApi.Domain;

namespace ChillerApi.Application;

public static class DataJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false), new CanonicalDecimalConverter() }
    };

    private sealed class CanonicalDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture), skipInputValidation: true);
    }
}

public static class TelemetryRules
{
    public static SensorReading Prepare(SubmitReading request, DataSource source, DateTimeOffset now, string correlationId)
    {
        if (!ValidDeviceId(request.DeviceId) || request.Values is null || request.SchemaVersion != 1 ||
            request.ObservedAt == default || request.ObservedAt < DateTimeOffset.UnixEpoch ||
            request.ObservedAt > now.AddMinutes(5))
            throw new RuleViolation("Provide a registered device, values, a valid observedAt and schemaVersion 1.", 400);

        if (source == DataSource.Live ? request.RunId.HasValue : request.RunId is null || request.RunId == Guid.Empty)
            throw new RuleViolation("A nonempty runId is required for replay or import. Live submissions omit runId.", 400);

        var values = request.Values;
        var json = JsonSerializer.SerializeToUtf8Bytes(values, DataJson.Options);
        return new SensorReading
        {
            DeviceId = request.DeviceId, Source = (int)source, RunScope = request.RunId ?? Guid.Empty,
            ObservedAt = request.ObservedAt.ToUniversalTime(), ReceivedAt = now.ToUniversalTime(),
            SchemaVersion = request.SchemaVersion, ValuesJson = System.Text.Encoding.UTF8.GetString(json),
            PayloadHash = Convert.ToHexString(SHA256.HashData(json)), CorrelationId = correlationId,
            ActualCapacityTr = Metric(values.ActualCoolingCapacityTr),
            ThermalCop = Metric(values.ThermalCop), ChilledDeltaTC = Metric(values.ChilledDeltaTC),
            QuarantineReason = Quarantine(values)
        };
    }

    public static bool ValidDeviceId(string? id) => id is { Length: > 0 and <= 32 } &&
        id.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '_' or '-');

    private static decimal? Metric(decimal? value) => value is >= -9999999 and <= 9999999 ? value : null;

    private static string? Quarantine(SensorValues values)
    {
        foreach (var (name, feature) in SensorFeatures.All)
        {
            var value = feature.Read(values);
            if (value.HasValue && (value < feature.Minimum || value > feature.Maximum))
                return name + " outside preliminary engineering bounds";
        }
        return null;
    }
}

public sealed record SensorFeature(string Unit, decimal Minimum, decimal Maximum, Func<SensorValues, decimal?> Read);

public static class SensorFeatures
{
    public static readonly IReadOnlyDictionary<string, SensorFeature> All = new Dictionary<string, SensorFeature>(StringComparer.Ordinal)
    {
        ["operatingStatus"] = new("state", 0, 3, v => (int?)v.OperatingStatus),
        ["operatingLoadPct"] = new("%", 0, 110, v => v.OperatingLoadPct),
        ["towerBeforeC"] = new("degC", -40, 80, v => v.TowerBeforeC),
        ["towerAfterC"] = new("degC", -40, 80, v => v.TowerAfterC),
        ["coolingPressureBar"] = new("bar", 0, 40, v => v.CoolingPressureBar),
        ["coolingSpeedHz"] = new("Hz", 0, 100, v => v.CoolingSpeedHz),
        ["fansSpeedHz"] = new("Hz", 0, 100, v => v.FansSpeedHz),
        ["chilledInC"] = new("degC", -30, 80, v => v.ChilledInC),
        ["chilledOutC"] = new("degC", -30, 80, v => v.ChilledOutC),
        ["chilledPressureBar"] = new("bar", 0, 40, v => v.ChilledPressureBar),
        ["chilledSpeedHz"] = new("Hz", 0, 100, v => v.ChilledSpeedHz),
        ["loadPressureBar"] = new("bar", 0, 40, v => v.LoadPressureBar),
        ["gasInletPressureKPa"] = new("kPa", 0, 300, v => v.GasInletPressureKPa),
        ["gasFlowNm3PerHour"] = new("Nm3/h", 0, 1000, v => v.GasFlowNm3PerHour),
        ["burnerFiringPct"] = new("%", 0, 110, v => v.BurnerFiringPct),
        ["burnerStatus"] = new("state", 0, 3, v => (int?)v.BurnerStatus),
        ["generatorHtgC"] = new("degC", -30, 350, v => v.GeneratorHtgC),
        ["exhaustGasC"] = new("degC", -30, 500, v => v.ExhaustGasC),
        ["absorberC"] = new("degC", -30, 180, v => v.AbsorberC),
        ["solutionC"] = new("degC", -30, 250, v => v.SolutionC),
        ["vacuumPressureKPaAbs"] = new("kPa abs", 0, 105, v => v.VacuumPressureKPaAbs),
        ["actualCoolingCapacityTr"] = new("TR", 0, 2000, v => v.ActualCoolingCapacityTr),
        ["thermalCop"] = new("ratio", 0, 10, v => v.ThermalCop),
        ["chilledDeltaTC"] = new("degC", -110, 110, v => v.ChilledDeltaTC),
        ["chilledToLoadDropBar"] = new("bar", -40, 40, v => v.ChilledToLoadDropBar)
    };
}

public interface ITelemetryStore
{
    Task<ReadingReceipt> AcceptAsync(SensorReading reading, CancellationToken cancellationToken);
}

public sealed class IngestTelemetry(ITelemetryStore store, TimeProvider clock)
{
    public Task<ReadingReceipt> HandleAsync(SubmitReading command, DataSource source, string correlationId,
        CancellationToken cancellationToken) =>
        store.AcceptAsync(TelemetryRules.Prepare(command, source, clock.GetUtcNow(), correlationId), cancellationToken);
}
