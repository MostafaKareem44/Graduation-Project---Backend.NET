-- Supply @run via sqlcmd -v RunId="<historical-run-guid>".
SET NOCOUNT ON;
DECLARE @run uniqueidentifier = '$(RunId)';
DECLARE @from datetimeoffset = '2025-03-01T00:00:00+00:00';
DECLARE @to datetimeoffset = '2025-03-02T00:00:00+00:00';
DECLARE @device nvarchar(32) = N'CH_01';
DECLARE @cursor datetimeoffset = '2025-03-01T12:00:00+00:00';
SET STATISTICS IO ON;
SET STATISTICS TIME ON;
SET STATISTICS XML ON;

-- Latest measurement in the chosen device / source / run.
SELECT TOP (1) Id, DeviceId, ObservedAt, ReceivedAt, ValuesJson
FROM chiller.SensorReadings
WHERE Source = 2 AND RunScope = @run AND DeviceId = @device
ORDER BY ObservedAt DESC, Id DESC;

-- Second history page. ObservedAt is unique in this device / source / run.
SELECT TOP (10) Id, DeviceId, ObservedAt, ReceivedAt, ValuesJson
FROM chiller.SensorReadings
WHERE Source = 2 AND RunScope = @run AND DeviceId = @device
  AND ObservedAt >= @from AND ObservedAt < @to AND ObservedAt < @cursor
ORDER BY ObservedAt DESC, Id DESC;

-- Current dashboard path, grouped within the requested source / run.
SELECT TOP (200) DeviceId, MAX(ObservedAt) AS ObservedAt, MAX(ReceivedAt) AS LastReceivedAt
FROM chiller.SensorReadings
WHERE Source = 2 AND RunScope = @run
GROUP BY DeviceId ORDER BY DeviceId;

-- Dashboard replacement, keeping distinct maxima for observation and receipt times.
SELECT TOP (200) c.Id AS DeviceId, observed.ObservedAt, received.ReceivedAt AS LastReceivedAt
FROM chiller.Chillers c
CROSS APPLY (
    SELECT TOP (1) r.ObservedAt
    FROM chiller.SensorReadings r
    WHERE r.Source = 2 AND r.RunScope = @run AND r.DeviceId = c.Id
    ORDER BY r.ObservedAt DESC
) observed
CROSS APPLY (
    SELECT TOP (1) r.ReceivedAt
    FROM chiller.SensorReadings r
    WHERE r.Source = 2 AND r.RunScope = @run AND r.DeviceId = c.Id
    ORDER BY r.ReceivedAt DESC
) received
ORDER BY c.Id;

SET STATISTICS XML OFF;
SET STATISTICS TIME OFF;
SET STATISTICS IO OFF;
