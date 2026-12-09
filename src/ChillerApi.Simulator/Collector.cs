using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Contracts;

namespace ChillerApi.Simulator;

public interface IReadOnlyEquipment
{
    IAsyncEnumerable<SubmitReading> ReadAsync(CancellationToken cancellationToken);
}

public sealed class DurableCollector : IDisposable
{
    private readonly string directory;
    private readonly HttpClient http;
    private readonly FileStream ownership;
    private readonly int capacity;

    public DurableCollector(string directory, HttpClient http, int capacity = 10000)
    {
        this.directory = Path.GetFullPath(directory);
        this.http = http;
        this.capacity = capacity;
        Directory.CreateDirectory(this.directory);
        ownership = new FileStream(Path.Combine(this.directory, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        foreach (var file in Directory.EnumerateFiles(this.directory, "*.tmp"))
            File.Delete(file);
    }

    public async Task BufferAsync(SubmitReading reading, CancellationToken ct)
    {
        if (Directory.EnumerateFiles(directory, "*.json").Take(capacity).Count() == capacity)
            throw new IOException("The durable buffer is full. Resume delivery before taking more readings.");
        var name = $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}";
        var pending = Path.Combine(directory, name + ".json");
        var temporary = Path.Combine(directory, name + ".tmp");
        await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(output, reading, DataJson.Options, ct);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, pending);
    }

    public async Task<Delivery> FlushAsync(string token, CancellationToken ct)
    {
        var sent = 0;
        var rejected = 0;
        foreach (var file in Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/telemetry");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(await File.ReadAllTextAsync(file, ct), Encoding.UTF8, "application/json");
            try
            {
                using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (result.StatusCode == HttpStatusCode.Accepted)
                {
                    File.Delete(file);
                    sent++;
                    continue;
                }

                if (result.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or
                    HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnprocessableEntity)
                {
                    var rejectedDirectory = Directory.CreateDirectory(Path.Combine(directory, "rejected"));
                    File.Move(file, Path.Combine(rejectedDirectory.FullName, Path.GetFileName(file)));
                    rejected++;
                    continue;
                }

                return new(sent, rejected, true);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException)
            {
                return new(sent, rejected, true);
            }
        }

        return new(sent, rejected, false);
    }

    public void Dispose() => ownership.Dispose();
}

public sealed record Delivery(int Sent, int Rejected, bool Backlog);
