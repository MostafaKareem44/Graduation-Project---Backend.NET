function Assert-LocalApi {
    param([string]$BaseUrl)
    $uri = [Uri]$BaseUrl
    if (-not $uri.IsAbsoluteUri -or -not $uri.IsLoopback -or $uri.AbsolutePath -ne '/' -or $uri.UserInfo) {
        throw 'Supply a loopback API origin, such as http://127.0.0.1:5083.'
    }
    if (-not $env:CHILLER_ADMIN_PASSWORD) { throw 'Set CHILLER_ADMIN_PASSWORD in this PowerShell session.' }
}

function Invoke-ChillerApi {
    param([string]$BaseUrl, [string]$Path, [string]$Method = 'Get', [string]$Token, $Body)
    $options = @{ Uri = $BaseUrl.TrimEnd('/') + $Path; Method = $Method; TimeoutSec = 25; ErrorAction = 'Stop' }
    if ($Token) { $options.Headers = @{ Authorization = "Bearer $Token" } }
    if ($null -ne $Body) {
        $options.ContentType = 'application/json'
        $options.Body = ConvertTo-Json -InputObject $Body -Depth 12 -Compress
    }
    $result = Invoke-RestMethod @options
    foreach ($item in $result) { $item }
}

function New-ChillerDemo {
    param([string]$BaseUrl, [string]$Admin = 'admin', [int]$DeviceCount = 1, [switch]$WithTechnician)
    Assert-LocalApi $BaseUrl
    $id = [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $adminSession = Invoke-ChillerApi $BaseUrl '/api/v1/auth/login' Post -Body @{
        username = $Admin; password = $env:CHILLER_ADMIN_PASSWORD
    }
    $devices = @(1..$DeviceCount | ForEach-Object {
        $name = ('DEMO{0}{1:00}' -f $id.ToUpperInvariant(), $_)
        $null = Invoke-ChillerApi $BaseUrl '/api/v1/chillers' Post -Token $adminSession.accessToken -Body @{
            id = $name; name = "Synthetic chiller $_"; location = 'Local demo lab'
            model = 'Synthetic chiller'; ratedCapacityTr = 300; allowsLive = $false
        }
        $name
    })
    $user = "sim-$id"
    $secret = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    $null = Invoke-ChillerApi $BaseUrl '/api/v1/users' Post -Token $adminSession.accessToken -Body @{
        username = $user; password = $secret; roles = @('Simulator'); devices = $devices
    }
    $sender = Invoke-ChillerApi $BaseUrl '/api/v1/auth/login' Post -Body @{ username = $user; password = $secret }
    $tech = $null
    if ($WithTechnician) {
        $user = "tech-$id"
        $record = Invoke-ChillerApi $BaseUrl '/api/v1/users' Post -Token $adminSession.accessToken -Body @{
            username = $user; password = $secret; roles = @('Technician')
        }
        $session = Invoke-ChillerApi $BaseUrl '/api/v1/auth/login' Post -Body @{ username = $user; password = $secret }
        $tech = @{ Id = $record.id; Token = $session.accessToken }
    }
    @{
        Devices = $devices; RunId = [Guid]::NewGuid().ToString()
        AdminToken = $adminSession.accessToken; SenderToken = $sender.accessToken; Technician = $tech
    }
}
