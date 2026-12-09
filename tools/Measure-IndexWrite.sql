-- Run on a local disposable test instance, using the same historical run for each comparison.
SET NOCOUNT ON;
DECLARE @run uniqueidentifier = '$(RunId)';
SELECT TOP (10000) Id + CONVERT(bigint, 0) AS Id, Source, RunScope, DeviceId, ObservedAt, ReceivedAt,
    ValuesJson, ActualCapacityTr, ThermalCop, ChilledDeltaTC, QuarantineReason
INTO #Rows
FROM chiller.SensorReadings
WHERE Source = 2 AND RunScope = @run
ORDER BY Id;

SELECT TOP (0) * INTO #WithoutReceiptIndex FROM #Rows;
SELECT TOP (0) * INTO #WithReceiptIndex FROM #Rows;
CREATE UNIQUE CLUSTERED INDEX PK_A ON #WithoutReceiptIndex (Id);
CREATE UNIQUE CLUSTERED INDEX PK_B ON #WithReceiptIndex (Id);
CREATE UNIQUE INDEX IX_A ON #WithoutReceiptIndex (Source, RunScope, DeviceId, ObservedAt);
CREATE UNIQUE INDEX IX_B ON #WithReceiptIndex (Source, RunScope, DeviceId, ObservedAt);
CREATE INDEX REPORT_A ON #WithoutReceiptIndex (Source, RunScope, ObservedAt)
    INCLUDE (DeviceId, ActualCapacityTr, ThermalCop, ChilledDeltaTC, QuarantineReason);
CREATE INDEX REPORT_B ON #WithReceiptIndex (Source, RunScope, ObservedAt)
    INCLUDE (DeviceId, ActualCapacityTr, ThermalCop, ChilledDeltaTC, QuarantineReason);
CREATE INDEX RECEIPT_B ON #WithReceiptIndex (Source, RunScope, DeviceId, ReceivedAt);

DECLARE @start datetime2;
DECLARE @withoutMs bigint;
DECLARE @withMs bigint;
DECLARE @round int = 1;
DECLARE @results TABLE (RoundNumber int, SampleRows int, WithoutIndexMs bigint, WithIndexMs bigint);
WHILE @round <= 3
BEGIN
    TRUNCATE TABLE #WithoutReceiptIndex;
    TRUNCATE TABLE #WithReceiptIndex;
    IF @round % 2 = 1
    BEGIN
        SET @start = SYSDATETIME();
        INSERT #WithoutReceiptIndex SELECT * FROM #Rows OPTION (MAXDOP 1);
        SET @withoutMs = DATEDIFF_BIG(microsecond, @start, SYSDATETIME()) / 1000;
        SET @start = SYSDATETIME();
        INSERT #WithReceiptIndex SELECT * FROM #Rows OPTION (MAXDOP 1);
        SET @withMs = DATEDIFF_BIG(microsecond, @start, SYSDATETIME()) / 1000;
    END
    ELSE
    BEGIN
        SET @start = SYSDATETIME();
        INSERT #WithReceiptIndex SELECT * FROM #Rows OPTION (MAXDOP 1);
        SET @withMs = DATEDIFF_BIG(microsecond, @start, SYSDATETIME()) / 1000;
        SET @start = SYSDATETIME();
        INSERT #WithoutReceiptIndex SELECT * FROM #Rows OPTION (MAXDOP 1);
        SET @withoutMs = DATEDIFF_BIG(microsecond, @start, SYSDATETIME()) / 1000;
    END;
    INSERT @results VALUES (@round, (SELECT COUNT(*) FROM #Rows), @withoutMs, @withMs);
    SET @round += 1;
END;
SELECT * FROM @results ORDER BY RoundNumber;
