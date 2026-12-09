#Requires -Version 7
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://127.0.0.1:5083',
    [string]$Admin = 'admin',
    [ValidateSet('Burst','Nominal')][string]$Mode = 'Burst',
    [ValidateRange(1,10)][int]$Devices = 10,
    [ValidateRange(1,300)][int]$Ticks = 20,
    [ValidateRange(1,16)][int]$Concurrency = 4,
    [int]$ApiProcessId,
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'LocalApi.ps1')

function Measure-Distribution {
    param($Values)
    $samples = @($Values | Sort-Object)
    if (-not $samples.Count) { return $null }
    $last = $samples.Count - 1
    [ordered]@{
        samples = $samples.Count
        p50 = [Math]::Round($samples[[Math]::Min($last, [Math]::Ceiling(0.50 * $samples.Count) - 1)], 2)
        p95 = [Math]::Round($samples[[Math]::Min($last, [Math]::Ceiling(0.95 * $samples.Count) - 1)], 2)
        p99 = [Math]::Round($samples[[Math]::Min($last, [Math]::Ceiling(0.99 * $samples.Count) - 1)], 2)
        p95LowSample = ($samples.Count -lt 20); p99LowSample = ($samples.Count -lt 100)
    }
}

$demo = New-ChillerDemo $BaseUrl $Admin -DeviceCount $Devices
$api = $BaseUrl.TrimEnd('/')
$warmRun = [Guid]::NewGuid().ToString()
foreach ($device in $demo.Devices) {
    $null = Invoke-ChillerApi $api '/api/v1/telemetry' Post -Token $demo.SenderToken -Body @{
        deviceId = $device; runId = $warmRun; observedAt = [DateTimeOffset]::UtcNow.AddMinutes(-5).ToString('o')
        schemaVersion = 1; values = @{ chilledInC = 12; chilledOutC = 8 }
    }
}
$warmDeadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
do {
    $warmQueue = Invoke-ChillerApi $api "/api/v1/dashboard/summary?source=Simulation&runId=$warmRun" -Token $demo.AdminToken
    if ($warmQueue.queueDepth -gt 0) { Start-Sleep -Milliseconds 250 }
} until ($warmQueue.queueDepth -eq 0 -or [DateTimeOffset]::UtcNow -ge $warmDeadline)
if ($warmQueue.queueDepth -gt 0) { throw 'Warm-up queue did not drain.' }

$query = "source=Simulation&runId=$($demo.RunId)"
$when = [DateTimeOffset]::UtcNow
$from = [Uri]::EscapeDataString($when.AddHours(-24).ToString('o'))
$to = [Uri]::EscapeDataString($when.AddMinutes(1).ToString('o'))
$period = if ($Mode -eq 'Nominal') { 300 } else { 1 }
$anchor = $when.AddSeconds(-1 - ($period * $Ticks))
if ($Mode -eq 'Nominal' -and $Ticks -gt 3) {
    throw 'Use 1–3 nominal ticks per launch so the short-lived session stays valid.'
}
$items = @(for ($tick = 0; $tick -lt $Ticks; $tick++) {
    for ($d = 0; $d -lt $Devices; $d++) {
        [PSCustomObject]@{ Tick = $tick; Device = $demo.Devices[$d]; Observed = $anchor.AddSeconds($period * $tick).ToString('o') }
    }
})
$sender = $demo.SenderToken
$reader = $demo.AdminToken
$run = $demo.RunId
$before = if ($ApiProcessId) { Get-Process -Id $ApiProcessId }
$cpuBefore = if ($before) { $before.TotalProcessorTime.TotalSeconds }
$stopwatch = [Diagnostics.Stopwatch]::StartNew()
$rows = [Collections.Generic.List[object]]::new()
$groups = if ($Mode -eq 'Nominal') { @($items | Group-Object Tick) } else { ,([PSCustomObject]@{ Group = $items }) }
foreach ($wave in $groups) {
    if ($Mode -eq 'Nominal' -and $rows.Count -gt 0) {
        $target = $period * [int]$wave.Name
        $remaining = $target - $stopwatch.Elapsed.TotalSeconds
        if ($remaining -gt 0) { Start-Sleep -Seconds $remaining }
    }
    $observations = $wave.Group | ForEach-Object -ThrottleLimit $Concurrency -Parallel {
        $api = $using:api
        $query = $using:query
        $sender = $using:sender
        $reader = $using:reader
        $run = $using:run
        $from = $using:from
        $to = $using:to

        function Sample($Kind, $Url, $Method, $Token, $Body, $Headers = @{}) {
            $Headers.Authorization = "Bearer $Token"
            $call = @{ Uri = $Url; Method = $Method; Headers = $Headers; TimeoutSec = 25; SkipHttpErrorCheck = $true; MaximumRedirection = 0 }
            if ($Body) { $call.ContentType = 'application/json'; $call.Body = $Body }
            $clock = [Diagnostics.Stopwatch]::StartNew()
            try {
                $reply = Invoke-WebRequest @call
                $clock.Stop()
                $data = if ($reply.StatusCode -lt 300) { $reply.Content | ConvertFrom-Json }
                [PSCustomObject]@{ Kind = $Kind; Status = $reply.StatusCode; Ms = $clock.Elapsed.TotalMilliseconds
                    ReadingId = $data.readingId; Queue = $data.queueDepth; Oldest = $data.oldestPendingSeconds }
            } catch {
                [PSCustomObject]@{ Kind = $Kind; Status = 0; Ms = $clock.Elapsed.TotalMilliseconds
                    ReadingId = $null; Queue = $null; Oldest = $null }
            }
        }

        $item = $_
        $body = @{ deviceId = $item.Device; runId = $run; observedAt = $item.Observed; schemaVersion = 1
            values = @{ chilledInC = 9.25; chilledOutC = 8.25; operatingStatus = 'Running' } } |
            ConvertTo-Json -Depth 5 -Compress
        Sample 'ingest' "$api/api/v1/telemetry" 'Post' $sender $body
        if ($item.Tick % 2 -eq 0) {
            Sample 'latest' "$api/api/v1/chillers/$($item.Device)/readings/latest?$query" 'Get' $reader $null
            Sample 'history' "$api/api/v1/chillers/$($item.Device)/readings?$query&from=$from&to=$to&take=10" 'Get' $reader $null
        }
        if ($item.Device.EndsWith('01') -and $item.Tick % 2 -eq 0) {
            Sample 'dashboard' "$api/api/v1/dashboard/summary?$query" 'Get' $reader $null
        }
    }
    foreach ($sample in $observations) { $rows.Add($sample) }
}
$stopwatch.Stop()
$drain = [Diagnostics.Stopwatch]::StartNew()
$largestQueue = [int](($rows | Measure-Object -Property Queue -Maximum).Maximum)
$oldest = [double](($rows | Measure-Object -Property Oldest -Maximum).Maximum)
do {
    $summary = Invoke-ChillerApi $api "/api/v1/dashboard/summary?$query" -Token $reader
    $largestQueue = [Math]::Max($largestQueue, $summary.queueDepth)
    $oldest = [Math]::Max($oldest, $summary.oldestPendingSeconds)
    if ($summary.queueDepth -gt 0) { Start-Sleep -Milliseconds 300 }
} until ($summary.queueDepth -eq 0 -or $drain.Elapsed.TotalSeconds -ge 120)
$drain.Stop()
$after = if ($ApiProcessId) { Get-Process -Id $ApiProcessId }
$predictions = [Collections.Generic.List[object]]::new()
$suffix = ''
do {
    $part = @(Invoke-ChillerApi $api "/api/v1/predictions?$query&take=200$suffix" -Token $reader)
    foreach ($prediction in $part) { $predictions.Add($prediction) }
    if ($part.Count -eq 200) { $suffix = "&before=$($part[-1].id)" }
} while ($part.Count -eq 200)
$stored = 0
foreach ($device in $demo.Devices) {
    $continuation = ''
    do {
        $page = Invoke-ChillerApi $api "/api/v1/chillers/$device/readings?$query&take=200&from=$from&to=$to$continuation" -Token $reader
        $stored += $page.items.Count
        if ($page.nextCursor) { $continuation = '&cursor=' + [Uri]::EscapeDataString($page.nextCursor) }
    } while ($page.nextCursor)
}
$alerts = @(Invoke-ChillerApi $api "/api/v1/alerts?$query&take=200" -Token $reader)
$receiptIds = @($rows | Where-Object { $_.Kind -eq 'ingest' -and $_.Status -eq 202 } | Select-Object -ExpandProperty ReadingId)
$distributions = [ordered]@{}
foreach ($kind in 'ingest','latest','history','dashboard') {
    $series = $rows | Where-Object { $_.Kind -eq $kind -and $_.Status -in 200,202 }
    $distributions[$kind] = Measure-Distribution @($series | ForEach-Object Ms)
}
$commit = if (Test-Path (Join-Path $PSScriptRoot '../.git')) { git -C "$PSScriptRoot/.." rev-parse HEAD } else { 'no Git metadata' }
$result = [ordered]@{
    timestampUtc = $when.ToString('o'); commit = $commit; sdk = (dotnet --version); mode = $Mode
    runId = $run; devices = $Devices; ticks = $Ticks; concurrency = $Concurrency; warmupReadings = $Devices
    submitted = $items.Count; accepted = $receiptIds.Count; uniqueReceipts = @($receiptIds | Sort-Object -Unique).Count
    stored = $stored; predictions = $predictions.Count
    uniquePredictionJobs = @($predictions | ForEach-Object jobId | Sort-Object -Unique).Count
    alertGroups = $alerts.Count; alertOccurrences = ($alerts | Measure-Object -Property occurrences -Sum).Sum
    workloadSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
    acceptedPerSecond = [Math]::Round($receiptIds.Count / $stopwatch.Elapsed.TotalSeconds, 2)
    requestsByStatus = @($rows | Group-Object Kind, Status | Sort-Object Name | ForEach-Object { @{ kindAndStatus = $_.Name; count = $_.Count } })
    responseMilliseconds = $distributions
    queueToPredictionMilliseconds = Measure-Distribution @($predictions | ForEach-Object queueToResultMilliseconds)
    modelMilliseconds = Measure-Distribution @($predictions | ForEach-Object modelMilliseconds)
    queueMaxSampled = $largestQueue; oldestJobSecondsMaxSampled = $oldest; queueAtEnd = $summary.queueDepth
    drainSeconds = [Math]::Round($drain.Elapsed.TotalSeconds, 3)
    apiCpuSecondsWithDrain = if ($after) { [Math]::Round($after.TotalProcessorTime.TotalSeconds - $cpuBefore, 3) }
    apiWorkingSetBytes = if ($after) { $after.WorkingSet64 }
    apiPeakWorkingSetBytes = if ($after) { $after.PeakWorkingSet64 }
    logicalCpus = [Environment]::ProcessorCount
}
$json = $result | ConvertTo-Json -Depth 8
if ($OutputPath) { Set-Content -Encoding utf8 -LiteralPath $OutputPath -Value $json }
$json
if ($result.queueAtEnd -ne 0 -or $result.accepted -ne $result.submitted -or $result.stored -ne $result.uniqueReceipts -or
    $result.stored -ne $result.predictions -or $result.predictions -ne $result.uniquePredictionJobs -or
    $result.alertGroups -ne $Devices -or $result.alertOccurrences -ne $result.predictions) {
    throw 'Benchmark reconciliation failed. See the recorded counts.'
}
