[CmdletBinding()]
param([string]$BaseUrl = 'http://127.0.0.1:5083', [string]$Admin = 'admin')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'LocalApi.ps1')

$demo = New-ChillerDemo $BaseUrl $Admin -WithTechnician
$device = $demo.Devices[0]
$query = "source=Simulation&runId=$($demo.RunId)"
$reading = @{
    deviceId = $device; observedAt = [DateTimeOffset]::UtcNow.ToString('o'); schemaVersion = 1; runId = $demo.RunId
    values = @{ operatingStatus = 'Running'; chilledInC = 8.77; chilledOutC = 8.27; chilledPressureBar = 5.44; loadPressureBar = 4.76 }
}
$receipt = Invoke-ChillerApi $BaseUrl '/api/v1/telemetry' Post -Token $demo.SenderToken -Body $reading
$repeat = Invoke-ChillerApi $BaseUrl '/api/v1/telemetry' Post -Token $demo.SenderToken -Body $reading
if ($repeat.readingId -ne $receipt.readingId -or $repeat.jobId -ne $receipt.jobId) { throw 'Duplicate receipt changed.' }
$latest = Invoke-ChillerApi $BaseUrl "/api/v1/chillers/$device/readings/latest?$query" -Token $demo.AdminToken
if ([decimal]$latest.values.chilledDeltaTC -ne 0.50 -or [decimal]$latest.values.chilledToLoadDropBar -ne 0.68) {
    throw 'Unexpected calculated readings.'
}

$deadline = [DateTimeOffset]::UtcNow.AddSeconds(45)
do {
    $job = Invoke-ChillerApi $BaseUrl $receipt.jobStatusUrl -Token $demo.SenderToken
    if ($job.state -eq 'DeadLetter') { throw "Demo job failed: $($job.lastError)" }
    if ($job.state -ne 'Succeeded') { Start-Sleep -Milliseconds 200 }
} until ($job.state -eq 'Succeeded' -or [DateTimeOffset]::UtcNow -ge $deadline)
if ($job.state -ne 'Succeeded') { throw 'The worker did not finish the job in time.' }
$prediction = Invoke-ChillerApi $BaseUrl "/api/v1/predictions/$($job.predictionId)" -Token $demo.AdminToken
if ($prediction.status -ne 'Completed' -or $prediction.modelVersionId -ne 'demo-v1') { throw 'Unexpected prediction result.' }
$alert = @(Invoke-ChillerApi $BaseUrl "/api/v1/alerts?$query" -Token $demo.AdminToken)[0]
if (-not $alert.id) { throw 'The expected alert was missing.' }

$order = Invoke-ChillerApi $BaseUrl '/api/v1/work-orders' Post -Token $demo.AdminToken -Body @{
    deviceId = $device; alertId = $alert.id; summary = 'Inspect chilled-water differential'
}
$path = "/api/v1/work-orders/$($order.id)"
$order = Invoke-ChillerApi $BaseUrl "$path/assign" Patch -Token $demo.AdminToken -Body @{
    version = $order.version; assigneeId = $demo.Technician.Id
}
$order = Invoke-ChillerApi $BaseUrl "$path/start" Patch -Token $demo.Technician.Token -Body @{ version = $order.version }
$order = Invoke-ChillerApi $BaseUrl "$path/complete" Patch -Token $demo.Technician.Token -Body @{
    version = $order.version; actions = 'Compared inlet and outlet measurements'; observations = 'Synthetic low differential'
}
$order = Invoke-ChillerApi $BaseUrl "$path/approve" Patch -Token $demo.AdminToken -Body @{
    version = $order.version; reason = 'Reviewed the simulated measurements'; inspectionPassed = $true; faultVerified = $true
}
if ($order.state -ne 'Approved') { throw 'Work order did not reach Approved.' }
$closedAlert = Invoke-ChillerApi $BaseUrl "/api/v1/alerts/$($alert.id)" -Token $demo.AdminToken
if ($closedAlert.alert.state -ne 'Resolved') { throw 'Alert was not resolved after approval.' }
$openApi = Invoke-ChillerApi $BaseUrl '/openapi/v1.json' -Token $demo.AdminToken
if (-not $openApi.openapi) { throw 'OpenAPI did not return a specification.' }
[PSCustomObject]@{
    DeviceId = $device; RunId = $demo.RunId; ReadingId = $receipt.readingId; JobId = $receipt.jobId
    PredictionId = $prediction.id; AlertId = $alert.id; WorkOrderId = $order.id; WorkOrderState = $order.state
    Dashboard = "$BaseUrl/demo/index.html?runId=$($demo.RunId)"
}
