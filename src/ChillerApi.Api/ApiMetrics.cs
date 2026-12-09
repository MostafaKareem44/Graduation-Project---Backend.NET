using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ChillerApi.Api;

internal sealed class ApiMetrics(RequestDelegate next)
{
    private static readonly Meter Meter = new("ChillerApi.Telemetry");
    private static readonly Histogram<double> Latency = Meter.CreateHistogram<double>("chiller.telemetry.http.duration", "ms");
    private static readonly Counter<long> Responses = Meter.CreateCounter<long>("chiller.telemetry.http.responses");

    public async Task InvokeAsync(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method) || !http.Request.Path.StartsWithSegments("/api/v1/telemetry"))
        {
            await next(http);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        await next(http);
        var tags = new TagList
        {
            { "http.response.status_code", http.Response.StatusCode },
            { "telemetry.batch", http.Request.Path.Equals("/api/v1/telemetry/batch") }
        };
        Responses.Add(1, tags);
        Latency.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds, tags);
    }
}
