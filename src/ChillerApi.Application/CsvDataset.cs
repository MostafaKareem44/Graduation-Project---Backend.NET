using System.Globalization;
using ChillerApi.Contracts;
using Microsoft.VisualBasic.FileIO;

namespace ChillerApi.Application;

public sealed record CsvFault(int AnomalyLabel, decimal? DegradationLevel, string? Id, string? Category,
    string? Description, string? RelatedComponent, string? RelatedSensor, string? ExpectedBehavior,
    string? Severity, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, string? RelationshipConfidence);

public sealed record CsvReading(string DeviceId, string Model, decimal RatedCapacityTr, DateTimeOffset ObservedAt,
    SensorValues Values, decimal? ReportedChilledDeltaTC, decimal? ReportedCoolingDeltaTC, decimal? ReportedDropBar, CsvFault Fault)
{
    public SubmitReading ToReading(Guid run) => new(DeviceId, ObservedAt, 1, Values, run);
}

public static class CsvDataset
{
    public const string Header = "Chiller_ID,Chiller_Model,Chiller_Capacity_TR,Timestamp,Operating_Status,Operating_Load_Percentage,Tower Temperature Before (C),Tower Temperature After (C),Cooling Pressure (Bar),Cooling Speed (HZ),Fans Speed (HZ),Chilled Temperature in (C),Chilled Temperature out (C),Chilled Pressure (Bar),Chilled Speed (HZ),load Pressure (Bar),Gas_Inlet_Pressure_kPa,Gas_Flow_Rate_Nm3_h,Burner_Firing_Rate_Pct,Burner_Status,Generator_HTG_Temp_C,Exhaust_Gas_Temp_C,Absorber_Temp_C,Solution_Temp_C,Vacuum_Pressure_kPa_abs,Cooling_Capacity_TR,Thermal_COP,Chilled_Delta_T_C,Cooling_Delta_T_C,Chilled_to_Load_Pressure_Drop_Bar,Anomaly_Label,Degradation_Level,Fault_ID,Fault_Category,Fault_Description,Related_Component,Related_Sensor,Expected_Sensor_Behavior,Fault_Severity,Fault_Start_Time,Fault_End_Time,Relationship_Confidence";

    public static IEnumerable<(long Line, CsvReading? Reading)> Stream(string path, TimeZoneInfo timezone,
        CancellationToken cancellationToken)
    {
        using var file = new TextFieldParser(path) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true };
        file.SetDelimiters(",");
        if (file.ReadFields() is not { } header || !header.SequenceEqual(Header.Split(',')))
            throw new FormatException("CSV headers do not match the supported chiller schema.");

        while (!file.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = file.LineNumber;
            CsvReading? reading;
            try { reading = Parse(file.ReadFields(), timezone); }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException or MalformedLineException)
            { reading = null; }
            yield return (line, reading);
        }
    }

    private static CsvReading Parse(string[]? row, TimeZoneInfo timezone)
    {
        if (row is not { Length: 42 } || !TelemetryRules.ValidDeviceId(row[0]) || row[1].Length is 0 or > 180)
            throw new FormatException("Invalid row.");
        decimal? Number(int i) => row[i].Length == 0 ? null :
            decimal.Parse(row[i], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        string? Label(int i) => row[i].Length == 0 ? null : row[i];
        DateTimeOffset When(int i)
        {
            var local = DateTime.ParseExact(row[i], ["M/d/yyyy H:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "M/d/yyyy H:mm:ss"],
                CultureInfo.InvariantCulture, DateTimeStyles.None);
            if (timezone.IsInvalidTime(local) || timezone.IsAmbiguousTime(local))
                throw new FormatException("Timestamp is ambiguous or invalid in the supplied timezone.");
            return new DateTimeOffset(local, timezone.GetUtcOffset(local)).ToUniversalTime();
        }

        var capacity = Number(2);
        var anomaly = int.Parse(row[30], NumberStyles.None, CultureInfo.InvariantCulture);
        if (capacity is null or <= 0 or > 9999999 || anomaly is < 0 or > 2)
            throw new FormatException("Invalid capacity or anomaly label.");

        var operating = row[4] switch
        {
            "Running" => OperatingState.Running, "Standby" => OperatingState.Standby,
            "Startup" => OperatingState.Startup, "Shutdown" => OperatingState.Shutdown,
            "" => (OperatingState?)null, _ => throw new FormatException("Unknown operating state.")
        };
        var burner = row[19] switch
        {
            "FIRING" => BurnerState.Firing, "OFF" => BurnerState.Off, "IGNITION" => BurnerState.Ignition,
            "IGNITION_FAULT" => BurnerState.IgnitionFault, "" => (BurnerState?)null,
            _ => throw new FormatException("Unknown burner state.")
        };
        var values = new SensorValues
        {
            OperatingStatus = operating, OperatingLoadPct = Number(5), TowerBeforeC = Number(6),
            TowerAfterC = Number(7), CoolingPressureBar = Number(8), CoolingSpeedHz = Number(9),
            FansSpeedHz = Number(10), ChilledInC = Number(11), ChilledOutC = Number(12),
            ChilledPressureBar = Number(13), ChilledSpeedHz = Number(14), LoadPressureBar = Number(15),
            GasInletPressureKPa = Number(16), GasFlowNm3PerHour = Number(17), BurnerFiringPct = Number(18),
            BurnerStatus = burner, GeneratorHtgC = Number(20), ExhaustGasC = Number(21), AbsorberC = Number(22),
            SolutionC = Number(23), VacuumPressureKPaAbs = Number(24), ActualCoolingCapacityTr = Number(25),
            ThermalCop = Number(26)
        };

        var fault = new CsvFault(anomaly, Number(31), Label(32), Label(33), Label(34), Label(35), Label(36),
            Label(37), Label(38), row[39].Length == 0 ? null : When(39), row[40].Length == 0 ? null : When(40), Label(41));
        if (anomaly > 0 && (string.IsNullOrWhiteSpace(fault.Id) || fault.Id == "NONE" ||
            fault.Id.Length > 100 || string.IsNullOrWhiteSpace(fault.Category) || fault.Category.Length > 120))
            throw new FormatException("Labeled rows require a valid incident ID and category.");

        return new CsvReading(row[0], row[1], capacity.Value, When(3), values, Number(27), Number(28), Number(29), fault);
    }
}
