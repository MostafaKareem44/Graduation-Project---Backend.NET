using System.Net;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using ChillerApi.Simulator;
using Xunit;

namespace ChillerApi.Tests;

public sealed class DomainTests
{
    [Fact]
    public async Task DemoDerivesMeasurementsAndDoesNotClaimProbability()
    {
        var request = new SubmitReading("CH_01", DateTimeOffset.UtcNow, 1,
            new SensorValues { ChilledInC = 11.82m, ChilledOutC = 8.77m, ChilledPressureBar = 5.44m, LoadPressureBar = 4.76m },
            Guid.NewGuid());
        var prepared = TelemetryRules.Prepare(request, DataSource.Simulation, DateTimeOffset.UtcNow, "test");
        Assert.Equal(3.05m, prepared.ChilledDeltaTC);
        Assert.Equal(0.68m, request.Values.ChilledToLoadDropBar);
        var result = await new DemoPredictor().PredictAsync(new(ModelManifest.Demo, [request.Values]), TestContextToken.None);
        Assert.Equal(0.2375m, result.Score);
        Assert.Null(result.Probability);
    }

    [Fact]
    public void OversizedDecimalIsQuarantinedWithoutArithmeticOverflow()
    {
        var request = new SubmitReading("CH_01", DateTimeOffset.UtcNow, 1,
            new SensorValues { ChilledInC = decimal.MaxValue, ChilledOutC = decimal.MinValue });
        var prepared = TelemetryRules.Prepare(request, DataSource.Live, DateTimeOffset.UtcNow, "test");
        Assert.StartsWith("chilledInC", prepared.QuarantineReason);
        Assert.Null(prepared.ChilledDeltaTC);
    }

    [Fact]
    public void WorkOrderRequiresInspectionAndSupportsRework()
    {
        var now = DateTimeOffset.UtcNow;
        var order = new WorkOrder { Summary = "Cooling check", DeviceId = "CH_01" };
        Assert.Throws<RuleViolation>(() => order.Apply(WorkAction.Approve, null, "checked", null, true, true, now));
        order.Apply(WorkAction.Assign, Guid.NewGuid(), null, null, null, null, now);
        order.Apply(WorkAction.Start, null, null, null, null, null, now);
        order.Apply(WorkAction.Complete, null, null, "Checked pump", null, null, now);
        Assert.Throws<RuleViolation>(() => order.Apply(WorkAction.Approve, null, "checked", null, null, true, now));
        order.Apply(WorkAction.Rework, null, "Pump did not hold pressure", null, false, false, now);
        order.Apply(WorkAction.Start, null, null, null, null, null, now);
        order.Apply(WorkAction.Complete, null, null, "Replaced seal", null, null, now);
        order.Apply(WorkAction.Approve, null, "Inspection passed", null, true, true, now);
        Assert.Equal(OrderState.Approved, order.State);
    }

    [Fact]
    public async Task CollectorRetainsReadingAcrossOutageAndRestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ChillerSpool_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var failing = new HttpClient(new Transport(HttpStatusCode.ServiceUnavailable)) { BaseAddress = new("http://localhost") };
            using (var collector = new DurableCollector(folder, failing))
            {
                await collector.BufferAsync(new("CH_01", DateTimeOffset.UtcNow, 1, new()), TestContextToken.None);
                Assert.True((await collector.FlushAsync("fixture", TestContextToken.None)).Backlog);
            }
            using var healthy = new HttpClient(new Transport(HttpStatusCode.Accepted)) { BaseAddress = new("http://localhost") };
            using var resumed = new DurableCollector(folder, healthy);
            Assert.Equal(new Delivery(1, 0, false), await resumed.FlushAsync("fixture", TestContextToken.None));
            Assert.Empty(Directory.EnumerateFiles(folder, "*.json"));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void CsvMapsAllColumnsAndRejectsAmbiguousLocalTime()
    {
        var file = Path.GetTempFileName();
        try
        {
            const string values = "CH_01,\"Synthetic, unconfirmed\",300,11/2/2025 1:30,Running,50,20,24,2.5,45,34,11.82,8.77,5.44,43,4.76,4.5,41,48,FIRING,114,141,25,80,0.69,153,1.283,3.05,4,0.68,0,0,NONE,Normal,Normal,None,None,Normal,NONE,,,CONFIRMED_NONE";
            File.WriteAllText(file, CsvDataset.Header + Environment.NewLine + values);
            var row = Assert.Single(CsvDataset.Stream(file, TimeZoneInfo.Utc, TestContextToken.None)).Reading;
            Assert.NotNull(row);
            Assert.Equal(300, row.RatedCapacityTr);
            Assert.Equal(153, row.Values.ActualCoolingCapacityTr);
            Assert.Equal(3.05m, row.Values.ChilledDeltaTC);
            Assert.Null(Assert.Single(CsvDataset.Stream(file, TimeZoneInfo.FindSystemTimeZoneById("America/New_York"),
                TestContextToken.None)).Reading);
        }
        finally { File.Delete(file); }
    }

    private sealed class Transport(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}

internal static class TestContextToken
{
    public static CancellationToken None => CancellationToken.None;
}
