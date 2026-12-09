namespace ChillerApi.Contracts;

public enum DataSource { Live, Simulation, Historical }
public enum OperatingState { Running, Standby, Startup, Shutdown }
public enum BurnerState { Firing, Off, Ignition, IgnitionFault }

public sealed record SensorValues
{
    public OperatingState? OperatingStatus { get; init; }
    public decimal? OperatingLoadPct { get; init; }
    public decimal? TowerBeforeC { get; init; }
    public decimal? TowerAfterC { get; init; }
    public decimal? CoolingPressureBar { get; init; }
    public decimal? CoolingSpeedHz { get; init; }
    public decimal? FansSpeedHz { get; init; }
    public decimal? ChilledInC { get; init; }
    public decimal? ChilledOutC { get; init; }
    public decimal? ChilledPressureBar { get; init; }
    public decimal? ChilledSpeedHz { get; init; }
    public decimal? LoadPressureBar { get; init; }
    public decimal? GasInletPressureKPa { get; init; }
    public decimal? GasFlowNm3PerHour { get; init; }
    public decimal? BurnerFiringPct { get; init; }
    public BurnerState? BurnerStatus { get; init; }
    public decimal? GeneratorHtgC { get; init; }
    public decimal? ExhaustGasC { get; init; }
    public decimal? AbsorberC { get; init; }
    public decimal? SolutionC { get; init; }
    public decimal? VacuumPressureKPaAbs { get; init; }
    public decimal? ActualCoolingCapacityTr { get; init; }
    public decimal? ThermalCop { get; init; }
    public decimal? ChilledDeltaTC => Difference(ChilledInC, ChilledOutC);
    public decimal? ChilledToLoadDropBar => Difference(ChilledPressureBar, LoadPressureBar);

    private static decimal? Difference(decimal? left, decimal? right) =>
        left is >= -1000000000 and <= 1000000000 && right is >= -1000000000 and <= 1000000000 ? left - right : null;
}

public sealed record SubmitReading(string DeviceId, DateTimeOffset ObservedAt, int SchemaVersion,
    SensorValues Values, Guid? RunId = null);

public sealed record ReadingReceipt(long ReadingId, Guid? JobId, string CorrelationId, string? JobStatusUrl,
    string? QuarantineReason);

public sealed record ReadingView(long Id, string DeviceId, DateTimeOffset ObservedAt, DateTimeOffset ReceivedAt,
    DataSource Source, Guid? RunId, int SchemaVersion, SensorValues Values, string? QuarantineReason);

public sealed record ReadingPage(IReadOnlyList<ReadingView> Items, string? NextCursor);

public sealed record ChillerInput(string Id, string Name, string Location, string Model, decimal RatedCapacityTr, bool AllowsLive = false);
public sealed record ChillerView(string Id, string Name, string Location, string Model, decimal RatedCapacityTr, bool AllowsLive);
public sealed record ManualPrediction(long ReadingId);
public sealed record AlertReview(int Version, string? Reason);
public sealed record NewWorkOrder(string DeviceId, string Summary, long? AlertId);
public sealed record WorkUpdate(int Version, Guid? AssigneeId, string? Reason, string? Actions,
    string? Parts, string? Observations, bool? InspectionPassed, bool? FaultVerified);

public sealed record LoginRequest(string Username, string Password);
public sealed record RefreshRequest(string RefreshToken);
public sealed record Tokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, Guid UserId);
public sealed record NewUser(string Username, string Password, string[] Roles, string[]? Devices);
public sealed record UpdateRoles(string[] Roles, string[]? Devices);
