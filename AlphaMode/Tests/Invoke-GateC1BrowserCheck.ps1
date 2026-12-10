param([Parameter(Mandatory)][string]$Manifest,
      [string]$Browser = 'C:\Program Files\Google\Chrome\Application\chrome.exe')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Resolve-Path -LiteralPath $Manifest)
$lab = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
$state = Get-Content -LiteralPath "$root\Provisioned.json" -Raw | ConvertFrom-Json
$server = 'DESKTOP-A8BADGT\MSSQLSERVER02'
if ($lab.RunId -notmatch '^\d{8}T\d{6}Z$' -or $lab.Database -cne "AlphaModeGateC_$($lab.RunId)" -or
    $lab.Server -cne $server -or $state.Database -cne $lab.Database -or $state.ResultsEnabled -or
    !(Test-Path -LiteralPath "$root\HistoricalPreservation.psv")) { throw 'Unverified clone or scoring configuration.' }
$target = sqlcmd -S $server -d $lab.Database -E -C -b -h -1 -W -Q "SET NOCOUNT ON; SELECT CONCAT(DB_NAME(),'|',CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),'|',(SELECT COUNT(*) FROM dbo.__EFMigrationsHistory));"
if ($LASTEXITCODE -or ($target | Select-Object -First 1) -ne "$($lab.Database)|$server|19") { throw 'Verified clone connection failed.' }

$secret = Get-Content -LiteralPath "$root\Credentials.dpapi" | ConvertTo-SecureString
$value = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
try {
    $decoded = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($value) | ConvertFrom-Json | ConvertFrom-Json
} finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($value) }
$admin = $decoded | Select-Object -First 1
$player = $decoded | Select-Object -Skip 1 -First 1
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$address = "http://127.0.0.1:$port"

$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__DefaultConnection = "Server=$server;Database=$($lab.Database);Integrated Security=true;TrustServerCertificate=true"
$env:Features__TournamentWithQualifiers = 'true'
$env:Championship__ResultsEnabled = 'false'
$env:Logging__LogLevel__Default = 'Warning'
$env:HTTP_PROXY = 'http://127.0.0.1:1'
$env:HTTPS_PROXY = 'http://127.0.0.1:1'
$env:NO_PROXY = '127.0.0.1,localhost'

$repo = Split-Path -Parent $PSScriptRoot
$process = Start-Process -FilePath (Get-Command dotnet).Source -WorkingDirectory $repo -WindowStyle Hidden -PassThru -ArgumentList @('bin\Debug\net8.0\AlphaMode.Web.dll','--urls',$address) -RedirectStandardOutput "$root\BrowserApp.stdout.log" -RedirectStandardError "$root\BrowserApp.stderr.log"
try {
    $ready = $false
    for ($i=0; $i -lt 30 -and !$process.HasExited; $i++) {
        try {
            if ((Invoke-WebRequest -Uri "$address/login" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break }
        } catch { Start-Sleep -Milliseconds 300 }
    }
    if (!$ready) { throw 'Isolated browser application did not start.' }
    $env:ALPHAMODE_BROWSER_TEST_PASSWORD = $player.Password
    $env:ALPHAMODE_BROWSER_TEST_ADMIN_PASSWORD = $admin.Password
    & node --experimental-websocket "$PSScriptRoot\AdminDashboard.browser.cjs" $Browser $address $player.Email $admin.Email |
        Tee-Object -FilePath "$root\BrowserCheck.log"
    if ($LASTEXITCODE) { throw 'Browser verification failed.' }
} finally {
    Remove-Item Env:ALPHAMODE_BROWSER_TEST_PASSWORD,Env:ALPHAMODE_BROWSER_TEST_ADMIN_PASSWORD -ErrorAction SilentlyContinue
    if (!$process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
}
