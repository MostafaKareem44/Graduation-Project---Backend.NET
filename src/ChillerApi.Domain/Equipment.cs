namespace ChillerApi.Domain;

public sealed class Location
{
    public int Id { get; set; }
    public required string Name { get; set; }
}

public sealed class ChillerModel
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public decimal RatedCapacityTr { get; set; }
}

public sealed class Chiller
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required Location Location { get; set; }
    public required ChillerModel Model { get; set; }
    public bool AllowsLive { get; set; }
}

public sealed class SensorDefinition
{
    public required string Name { get; set; }
    public required string Unit { get; set; }
}

public sealed class SensorReading
{
    public long Id { get; set; }
    public required string DeviceId { get; set; }
    public int Source { get; set; }
    public Guid RunScope { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public int SchemaVersion { get; set; }
    public required string ValuesJson { get; set; }
    public decimal? ActualCapacityTr { get; set; }
    public decimal? ThermalCop { get; set; }
    public decimal? ChilledDeltaTC { get; set; }
    public required string PayloadHash { get; set; }
    public required string CorrelationId { get; set; }
    public string? QuarantineReason { get; set; }
}

public enum JobState { Pending, Running, Succeeded, RetryScheduled, DeadLetter }
public enum PredictionStatus { Completed, InsufficientHistory, MissingInputs, ModelUnavailable }
public enum PredictionTask { Detection, Forecast }

public sealed class PredictionJob
{
    public Guid Id { get; set; }
    public long ReadingId { get; set; }
    public required SensorReading Reading { get; set; }
    public required string ModelVersionId { get; set; }
    public bool OriginalIngestionJob { get; set; }
    public JobState State { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? LastError { get; set; }
}

public sealed class ModelVersion
{
    public required string Id { get; set; }
    public required string ManifestJson { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset RegisteredAt { get; set; }
}

public sealed class Prediction
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public long ReadingId { get; set; }
    public required string DeviceId { get; set; }
    public int Source { get; set; }
    public Guid RunScope { get; set; }
    public required string ModelVersionId { get; set; }
    public DateTimeOffset AnchorAt { get; set; }
    public DateTimeOffset? WindowStart { get; set; }
    public int InputRows { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public PredictionStatus Status { get; set; }
    public PredictionTask? TaskType { get; set; }
    public int? HorizonMinutes { get; set; }
    public decimal? Score { get; set; }
    public decimal? Probability { get; set; }
    public string? FaultCode { get; set; }
    public string? Detail { get; set; }
    public int ModelMilliseconds { get; set; }
    public int QueueToResultMilliseconds { get; set; }
}
