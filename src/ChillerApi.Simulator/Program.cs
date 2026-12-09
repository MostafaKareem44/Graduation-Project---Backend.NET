using System.Globalization;
using System.Runtime.CompilerServices;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Simulator;

if (args.Length < 3 || args[0] is not ("replay" or "collect-demo" or "drain") ||
    !Uri.TryCreate(args[1], UriKind.Absolute, out var url))
    throw new ArgumentException("""
        Usage:
          replay <baseUrl> <spool> <csv> <timezone> <runId> <rowsPerSecond> [maxRows]
          collect-demo <baseUrl> <spool> <deviceId> <periodSeconds> <count>
          drain <baseUrl> <spool>
        Supply CHILLER_COLLECTOR_TOKEN in the environment.
        """);

if (url.Scheme != Uri.UriSchemeHttps && !(url.IsLoopback && url.Scheme == Uri.UriSchemeHttp) ||
    url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || url.AbsolutePath != "/")
    throw new ArgumentException("Use the HTTPS origin. Loopback HTTP is allowed for local evaluation.");
var token = Environment.GetEnvironmentVariable("CHILLER_COLLECTOR_TOKEN");
if (string.IsNullOrWhiteSpace(token))
    throw new ArgumentException("Set CHILLER_COLLECTOR_TOKEN.");

IReadOnlyEquipment? equipment = args[0] switch
{
    "replay" when args.Length is 7 or 8 && Guid.TryParse(args[5], out var run) && run != Guid.Empty =>
        new CsvEquipment(args[3], TimeZoneInfo.FindSystemTimeZoneById(args[4]), run,
            TimeSpan.FromSeconds(1d / Positive(args[6], 1000)), args.Length == 8 ? Positive(args[7]) : int.MaxValue),
    "collect-demo" when args.Length == 6 && TelemetryRules.ValidDeviceId(args[3]) =>
        new LocalEquipment(args[3], TimeSpan.FromSeconds(Positive(args[4], 86400)), Positive(args[5])),
    "drain" when args.Length == 3 => null,
    _ => throw new ArgumentException("Invalid collector arguments.")
};

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = url, Timeout = TimeSpan.FromSeconds(5) };
using var collector = new DurableCollector(args[2], http);
var initial = await collector.FlushAsync(token, stop.Token);
var sent = initial.Sent;
var rejected = initial.Rejected;
var buffered = 0;
var retryAt = initial.Backlog ? DateTimeOffset.UtcNow.AddSeconds(2) : DateTimeOffset.MinValue;
if (equipment is not null)
{
    await foreach (var reading in equipment.ReadAsync(stop.Token))
    {
        await collector.BufferAsync(reading, stop.Token);
        buffered++;
        if (DateTimeOffset.UtcNow < retryAt) continue;
        var delivery = await collector.FlushAsync(token, stop.Token);
        sent += delivery.Sent;
        rejected += delivery.Rejected;
        retryAt = delivery.Backlog ? DateTimeOffset.UtcNow.AddSeconds(2) : DateTimeOffset.MinValue;
    }
}

var final = await collector.FlushAsync(token, stop.Token);
Console.WriteLine($"Buffered {buffered}; sent {sent + final.Sent}; rejected {rejected + final.Rejected}; backlog {final.Backlog}.");
return final.Backlog ? 2 : rejected + final.Rejected > 0 ? 3 : 0;

static int Positive(string value, int max = int.MaxValue) =>
    int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= max
        ? number : throw new ArgumentException($"Expected a positive whole number at most {max}.");

internal sealed class CsvEquipment(string path, TimeZoneInfo zone, Guid run, TimeSpan interval, int max) : IReadOnlyEquipment
{
    public async IAsyncEnumerable<SubmitReading> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var (line, row) in CsvDataset.Stream(path, zone, cancellationToken))
        {
            if (row is null)
            {
                Console.Error.WriteLine($"Skipped invalid CSV row {line}.");
                continue;
            }
            yield return row.ToReading(run);
            if (++count == max) yield break;
            await Task.Delay(interval, cancellationToken);
        }
    }
}

internal sealed class LocalEquipment(string device, TimeSpan interval, int count) : IReadOnlyEquipment
{
    public async IAsyncEnumerable<SubmitReading> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(device, DateTimeOffset.UtcNow, 1, new SensorValues
            {
                OperatingStatus = OperatingState.Running, ChilledInC = 11.82m, ChilledOutC = 8.77m,
                ChilledPressureBar = 5.44m, LoadPressureBar = 4.76m
            });
            if (i + 1 < count) await Task.Delay(interval, cancellationToken);
        }
    }
}
