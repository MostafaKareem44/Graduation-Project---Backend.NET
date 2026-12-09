using System.Security.Cryptography;
using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ChillerApi.Infrastructure;

public sealed class ModelArtifactException(string message) : Exception(message);

public sealed class OnnxPredictor(string modelDirectory) : IFaultPredictionService, IDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private InferenceSession? session;
    private string? loadedHash;

    public async Task<InferenceResult> PredictAsync(InferenceInput input, CancellationToken cancellationToken)
    {
        var manifest = input.Manifest;
        var features = manifest.Features;
        var values = new float[input.History.Count * features.Length];
        for (var i = 0; i < input.History.Count; i++)
        {
            for (var j = 0; j < features.Length; j++)
            {
                var spec = features[j];
                var feature = SensorFeatures.All[spec.Name].Read(input.History[i]);
                if (feature is null)
                    return new(PredictionStatus.MissingInputs, Detail: spec.Name);

                var value = spec.Name switch
                {
                    "operatingStatus" => spec.Encoding![input.History[i].OperatingStatus!.Value.ToString()],
                    "burnerStatus" => spec.Encoding![input.History[i].BurnerStatus!.Value.ToString()],
                    _ => (float)feature
                };
                var scaled = (value - spec.Offset) / spec.Scale;
                if (!float.IsFinite(scaled))
                    return new(PredictionStatus.MissingInputs, Detail: spec.Name);
                values[i * features.Length + j] = scaled;
            }
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (session is null || !string.Equals(loadedHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                var next = await LoadAsync(manifest, cancellationToken);
                session?.Dispose();
                session = next;
                loadedHash = manifest.Sha256;
            }

            var score = (decimal)Score(session, manifest, values, cancellationToken);
            return new(PredictionStatus.Completed, score, manifest.OutputSemantics == "probability" ? score : null, manifest.FaultCode);
        }
        catch (ModelArtifactException)
        {
            return new(PredictionStatus.ModelUnavailable, Detail: "Approved model cannot be loaded or verified.");
        }
        finally { gate.Release(); }
    }

    public async Task VerifyAsync(ModelManifest manifest, CancellationToken ct)
    {
        using var candidate = await LoadAsync(manifest, ct);
        foreach (var example in manifest.GoldenCases)
        {
            float actual;
            try { actual = Score(candidate, manifest, example.Input, ct); }
            catch (OnnxRuntimeException)
            {
                ct.ThrowIfCancellationRequested();
                throw new ModelArtifactException("The ONNX input or output contract does not match the manifest.");
            }
            if (Math.Abs(actual - example.ExpectedScore) > example.Tolerance)
                throw new ModelArtifactException("An ONNX validation example did not match its expected output.");
        }
    }

    private async Task<InferenceSession> LoadAsync(ModelManifest manifest, CancellationToken ct)
    {
        if (OrtEnv.Instance().GetVersionString() != manifest.RuntimeVersion)
            throw new ModelArtifactException("The installed ONNX Runtime version differs from the manifest.");
        try
        {
            var path = Path.Combine(modelDirectory, manifest.Artifact);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 1 or > 100 * 1024 * 1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ModelArtifactException("The approved artifact is unavailable.");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            if (stream.Length != info.Length)
                throw new ModelArtifactException("Artifact length changed.");
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(manifest.Sha256)))
                throw new ModelArtifactException("The artifact SHA-256 digest differs from the approved manifest.");
            using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            return new InferenceSession(bytes, options);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OnnxRuntimeException)
        {
            ct.ThrowIfCancellationRequested();
            throw new ModelArtifactException("The approved artifact could not be loaded.");
        }
    }

    private static float Score(InferenceSession model, ModelManifest manifest, float[] values, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var options = new RunOptions();
        using var registration = ct.Register(() => options.Terminate = true);
        var tensor = new DenseTensor<float>(values, [1, manifest.HistoryRows, manifest.Features.Length]);
        var input = NamedOnnxValue.CreateFromTensor(manifest.InputName, tensor);
        using var outputs = model.Run([input], [manifest.OutputName], options);
        ct.ThrowIfCancellationRequested();
        var output = outputs.Single().AsTensor<float>();
        if (output.Length != 1)
            throw new ModelArtifactException("ONNX output must contain one score.");
        var score = output.GetValue(0);
        if (!float.IsFinite(score) || score is < 0 or > 1)
            throw new ModelArtifactException("ONNX returned a value outside the approved score range.");
        return score;
    }

    public void Dispose()
    {
        session?.Dispose();
        gate.Dispose();
    }
}

public sealed class ModelAdministration(ChillerDb db, OnnxPredictor predictor)
{
    public async Task<string> RegisterAsync(ModelManifest manifest, AuditContext audit, CancellationToken ct)
    {
        manifest.Validate();
        await VerifyAsync(manifest, ct);
        db.ModelVersions.Add(new ModelVersion { Id = manifest.Version, RegisteredAt = audit.At,
            ManifestJson = JsonSerializer.Serialize(manifest, DataJson.Options) });
        db.AuditLogs.Add(audit.Entry("model.register", manifest.Version, result: manifest.Sha256));
        await db.SaveChangesAsync(ct);
        return manifest.Version;
    }

    public async Task ActivateAsync(string? version, string? reason, AuditContext audit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new RuleViolation("Model activation or rollback requires a reason.");
        if (version is not null)
        {
            var row = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(m =>
                m.Id == version && m.Id != "demo-v1" && m.Id != "unavailable", ct)
                ?? throw new RuleViolation("Approved model was not found.", 404);
            await VerifyAsync(JsonSerializer.Deserialize<ModelManifest>(row.ManifestJson, DataJson.Options)!, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var active = await db.ModelVersions.Where(m => m.Active).Select(m => m.Id).SingleOrDefaultAsync(ct);
        await db.ModelVersions.Where(m => m.Active).ExecuteUpdateAsync(q => q.SetProperty(m => m.Active, false), ct);
        if (version is not null)
            await db.ModelVersions.Where(m => m.Id == version).ExecuteUpdateAsync(q => q.SetProperty(m => m.Active, true), ct);
        db.AuditLogs.Add(audit.Entry("model.activate", "live-model", active, version ?? "unavailable", reason));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task VerifyAsync(ModelManifest manifest, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try { await predictor.VerifyAsync(manifest, limit.Token); }
        catch (ModelArtifactException error) { throw new RuleViolation(error.Message); }
        catch (Exception error) when (!ct.IsCancellationRequested && limit.IsCancellationRequested &&
                                      error is OperationCanceledException or OnnxRuntimeException)
        { throw new RuleViolation("Model validation exceeded its time budget.", 503); }
    }
}
