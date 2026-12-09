using ChillerApi.Contracts;
using ChillerApi.Domain;

namespace ChillerApi.Application;

public sealed record FeatureSpec(string Name, string Unit, string Type, float Offset = 0, float Scale = 1,
    Dictionary<string, float>? Encoding = null);

public sealed record GoldenCase(float[] Input, float ExpectedScore, float Tolerance);
public sealed record ModelManifest(string Version, string Format, string RuntimeVersion, string Artifact, string Sha256,
    FeatureSpec[] Features, string MissingValuePolicy, int HistoryRows, int SampleMinutes, PredictionTask TaskType,
    int? HorizonMinutes, string InputName, string OutputName, string OutputSemantics, string FaultCode, decimal AlertThreshold,
    GoldenCase[] GoldenCases)
{
    public static ModelManifest Demo { get; } = new("demo-v1", "demo", "builtin", "", "",
        [new("chilledDeltaTC", "degC", "float32")], "reject", 1, 5, PredictionTask.Detection, null,
        "", "", "score", "poor-cooling-performance", 0.6m, []);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Version) || Version.Length > 48 ||
            Version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) ||
            Format != "onnx" || Version is "demo-v1" or "unavailable" ||
            string.IsNullOrWhiteSpace(RuntimeVersion) || string.IsNullOrWhiteSpace(Artifact) ||
            !string.Equals(Artifact, Path.GetFileName(Artifact), StringComparison.Ordinal) ||
            !Artifact.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) ||
            Sha256 is not { Length: 64 } || !Sha256.All(Uri.IsHexDigit) ||
            Features is not { Length: > 0 and <= 32 } ||
            Features.Select(f => f?.Name).Distinct(StringComparer.Ordinal).Count() != Features.Length ||
            HistoryRows is < 1 or > 288 || SampleMinutes is < 1 or > 60 || MissingValuePolicy != "reject" ||
            (TaskType == PredictionTask.Forecast ? HorizonMinutes is null or < 1 or > 10080 : HorizonMinutes is not null) ||
            string.IsNullOrWhiteSpace(InputName) || string.IsNullOrWhiteSpace(OutputName) ||
            OutputSemantics is not ("score" or "probability") || string.IsNullOrWhiteSpace(FaultCode) ||
            FaultCode.Length > 80 || AlertThreshold is < 0 or > 1 || GoldenCases is not { Length: > 0 and <= 20 })
            throw new RuleViolation("Invalid model manifest.");

        foreach (var item in Features)
        {
            if (item?.Name is null || !SensorFeatures.All.TryGetValue(item.Name, out var feature) ||
                item.Unit != feature.Unit || item.Type != "float32" || !float.IsFinite(item.Offset) ||
                !float.IsFinite(item.Scale) || item.Scale <= 0)
                throw new RuleViolation("Invalid model feature or unit.");

            var states = item.Name switch
            {
                "operatingStatus" => Enum.GetNames<OperatingState>(),
                "burnerStatus" => Enum.GetNames<BurnerState>(),
                _ => []
            };
            if (states.Length == 0 ? item.Encoding is not null :
                item.Encoding is null || item.Encoding.Count != states.Length ||
                states.Any(s => !item.Encoding.TryGetValue(s, out var value) || !float.IsFinite(value)))
                throw new RuleViolation("Categorical encoding must cover exactly the supported enum values.");
        }

        foreach (var item in GoldenCases)
        {
            if (item?.Input?.Length != Features.Length * HistoryRows || item.Input.Any(v => !float.IsFinite(v)) ||
                !float.IsFinite(item.ExpectedScore) || item.ExpectedScore is < 0 or > 1 ||
                !float.IsFinite(item.Tolerance) || item.Tolerance is < 0 or > 0.05f)
                throw new RuleViolation("Invalid model validation example.");
        }
    }
}

public sealed record InferenceInput(ModelManifest Manifest, IReadOnlyList<SensorValues> History);
public sealed record InferenceResult(PredictionStatus Status, decimal? Score = null, decimal? Probability = null,
    string? FaultCode = null, string? Detail = null);

public interface IFaultPredictionService
{
    Task<InferenceResult> PredictAsync(InferenceInput input, CancellationToken cancellationToken);
}

public sealed class DemoPredictor : IFaultPredictionService
{
    public Task<InferenceResult> PredictAsync(InferenceInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.History[^1].ChilledDeltaTC is not { } delta)
            return Task.FromResult(new InferenceResult(PredictionStatus.MissingInputs, Detail: "chilledInC,chilledOutC"));

        var state = input.History[^1].OperatingStatus;
        var score = state is OperatingState.Shutdown or OperatingState.Standby or OperatingState.Startup
            ? 0m : Math.Clamp((4m - delta) / 4m, 0m, 1m);
        return Task.FromResult(new InferenceResult(PredictionStatus.Completed, score, FaultCode: input.Manifest.FaultCode));
    }
}
