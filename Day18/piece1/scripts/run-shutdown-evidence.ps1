# Day 18 piece 1: graceful shutdown of a REAL API process.
# Queues many jobs, then sends a real Ctrl+C (the same signal as pressing it in a terminal)
# and shows from the API's own log that the queued jobs finished before the process exited.
# Windows only: it delivers Ctrl+C with the Win32 console API.
#   pwsh Day18/piece1/scripts/run-shutdown-evidence.ps1 [-Port 5189] [-Jobs 1500] [-Quotes 6000]
param(
    [int]$Port = 5189,
    [int]$Jobs = 1500,
    [int]$Quotes = 6000   # more rows make each report slower, so a backlog exists when Ctrl+C arrives
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '../../..')
$apiDir = Join-Path $root 'QuotesApi'
$dll = Join-Path $apiDir 'bin/Release/net10.0/QuotesApi.dll'
if (-not (Test-Path $dll)) { throw "Build first: dotnet build QuotesApi.slnx -c Release" }

Add-Type -Namespace Native -Name Console -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool FreeConsole();
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(uint pid);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint group);
'@

$work = Join-Path ([IO.Path]::GetTempPath()) "day18-shutdown-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
$password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$env:ASPNETCORE_ENVIRONMENT = 'Local'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$env:ConnectionStrings__DefaultConnection = "Data Source=$work/day18.db"
$env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:TestAccount__Enabled = 'true'
$env:TestAccount__Email = 'evidence@example.test'
$env:TestAccount__Password = $password
$env:BackgroundJobs__QueueCapacity = '5000'
$env:ApplicationInsights__Enabled = 'false'

# cmd gives the API its own hidden console, so the Ctrl+C below cannot reach this script.
$log = Join-Path $work 'api.log'
$cmd = Start-Process cmd -ArgumentList "/c dotnet `"$dll`" > `"$log`" 2>&1" -WorkingDirectory $apiDir -WindowStyle Hidden -PassThru
$base = "http://localhost:$Port"
try {
    for ($i = 0; $i -lt 60; $i++) {
        try { if ((Invoke-WebRequest "$base/health" -SkipHttpErrorCheck).StatusCode -eq 200) { break } } catch { }
        Start-Sleep -Milliseconds 500
    }
    $login = Invoke-RestMethod "$base/api/auth/login" -Method POST -ContentType 'application/json' `
        -Body (@{ email = $env:TestAccount__Email; password = $password } | ConvertTo-Json)
    $token = $login.access_token
    $headers = @{ Authorization = "Bearer $token" }

    1..$Quotes | ForEach-Object -Parallel {
        $null = Invoke-WebRequest "$using:base/api/quotes/" -Method POST -Headers $using:headers -ContentType 'application/json' `
            -Body (@{ author = "Author $($_ % 50)"; text = "Quote number $_" } | ConvertTo-Json) -SkipHttpErrorCheck
    } -ThrottleLimit 50
    Write-Output "Seeded $Quotes quotes."

    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    $accepted = 1..$Jobs | ForEach-Object -Parallel {
        (Invoke-WebRequest "$using:base/api/reports/quotes" -Method POST -Headers $using:headers -SkipHttpErrorCheck).StatusCode
    } -ThrottleLimit 50
    $acceptedCount = ($accepted | Where-Object { $_ -eq 202 } | Measure-Object).Count
    Write-Output "Queued $acceptedCount jobs (HTTP 202) in $($stopwatch.ElapsedMilliseconds) ms, just before shutdown."

    # Find the dotnet child of the hidden cmd, attach to its console and send Ctrl+C.
    $dotnet = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($cmd.Id) AND Name = 'dotnet.exe'" | Select-Object -First 1
    if (-not $dotnet) { throw 'API process not found' }
    $sent = Get-Date
    [Native.Console]::FreeConsole() | Out-Null
    if (-not [Native.Console]::AttachConsole([uint32]$dotnet.ProcessId)) { throw "AttachConsole failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    [Native.Console]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
    [Native.Console]::GenerateConsoleCtrlEvent(0, 0) | Out-Null   # CTRL_C_EVENT
    Start-Sleep -Milliseconds 300
    [Native.Console]::FreeConsole() | Out-Null
    Write-Output "Ctrl+C sent at $($sent.ToUniversalTime().ToString('HH:mm:ss.fff')) UTC."

    $exited = Wait-Process -Id $dotnet.ProcessId -Timeout 40 -ErrorAction SilentlyContinue; $null = $exited
    $stillRunning = [bool](Get-Process -Id $dotnet.ProcessId -ErrorAction SilentlyContinue)
    Write-Output "API process still running 40 s later: $stillRunning"

    $records = Get-Content $log | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_ | ConvertFrom-Json }
    $succeeded = $records | Where-Object { $_.'@mt' -like 'Report job*succeeded*' }
    $cancelled = $records | Where-Object { $_.'@mt' -like 'Report job*cancelled*' }
    $shutdown = $records | Where-Object { $_.'@mt' -like '*shutting down*' } | Select-Object -First 1
    Write-Output "Host log: '$($shutdown.'@mt')' at $($shutdown.'@t')"
    Write-Output "Jobs succeeded in the log: $(($succeeded | Measure-Object).Count) of $acceptedCount queued"
    Write-Output "Jobs cancelled by shutdown: $(($cancelled | Measure-Object).Count)"
    $after = $succeeded | Where-Object { [datetime]$_.'@t' -gt $shutdown.'@t' }
    Write-Output "Jobs that finished AFTER the shutdown signal (the drain): $(($after | Measure-Object).Count)"
}
finally {
    $leftover = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($cmd.Id)" -ErrorAction SilentlyContinue
    foreach ($p in $leftover) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
    if (-not $cmd.HasExited) { Stop-Process -Id $cmd.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 300
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:Jwt__SigningKey, Env:TestAccount__Password -ErrorAction SilentlyContinue
}
