# Day 18 piece 1: real HTTP evidence against a locally started QuotesApi.
# Safe by design: a throwaway SQLite file in a temp folder, random secrets made at run time
# (nothing is stored), its own port, and it only ever stops the process it started itself.
#   pwsh Day18/piece1/scripts/run-evidence.ps1 [-Port 5188]
param(
    [int]$Port = 5188,
    [int]$BurstRequests = 300
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '../../..')
$dll = Join-Path $root 'QuotesApi/bin/Release/net10.0/QuotesApi.dll'
if (-not (Test-Path $dll)) { throw "Build first: dotnet build QuotesApi.slnx -c Release" }

$work = Join-Path ([IO.Path]::GetTempPath()) "day18-evidence-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
$password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$env:ASPNETCORE_ENVIRONMENT = 'Local'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$env:ConnectionStrings__DefaultConnection = "Data Source=$work/day18.db"
$env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:TestAccount__Enabled = 'true'
$env:TestAccount__Email = 'evidence@example.test'
$env:TestAccount__Password = $password
$env:BackgroundJobs__QueueCapacity = '1'   # small on purpose, so a burst shows the 503 path
$env:ApplicationInsights__Enabled = 'false'

$log = Join-Path $work 'api.log'
$api = Start-Process dotnet -ArgumentList $dll -PassThru -WorkingDirectory (Join-Path $root 'QuotesApi') -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden
$base = "http://localhost:$Port"
try {
    for ($i = 0; $i -lt 60; $i++) {
        try { if ((Invoke-WebRequest "$base/health" -SkipHttpErrorCheck).StatusCode -eq 200) { break } } catch { }
        Start-Sleep -Milliseconds 500
    }
    function Show($title) { Write-Output ''; Write-Output "== $title" }
    function Call($method, $path, $token, $body) {
        $headers = @{}
        if ($token) { $headers.Authorization = "Bearer $token" }
        $args = @{ Uri = "$base$path"; Method = $method; Headers = $headers; SkipHttpErrorCheck = $true }
        if ($body) { $args.Body = ($body | ConvertTo-Json); $args.ContentType = 'application/json' }
        Invoke-WebRequest @args
    }

    Show 'GET /health'
    Write-Output "status: $((Call GET '/health').StatusCode)"

    Show 'POST /api/reports/quotes without a token (expect 401)'
    Write-Output "status: $((Call POST '/api/reports/quotes').StatusCode)"

    $login = Call POST '/api/auth/login' $null @{ email = $env:TestAccount__Email; password = $password }
    $token = ($login.Content | ConvertFrom-Json).access_token
    Show 'POST /api/auth/login'
    Write-Output "status: $($login.StatusCode) (token not printed)"

    Show 'Seed data: 3 live quotes and 1 quote that is then soft-deleted'
    foreach ($q in @(@('Ada', 'abc'), @('Ada', 'abcde'), @('Bob', 'xy'), @('Cy', 'to be deleted'))) {
        $r = Call POST '/api/quotes/' $token @{ author = $q[0]; text = $q[1] }
        Write-Output "POST /api/quotes/ $($q[0]) -> $($r.StatusCode)"
        $last = ($r.Content | ConvertFrom-Json).id
    }
    Write-Output "DELETE /api/quotes/$last -> $((Call DELETE "/api/quotes/$last" $token).StatusCode)"

    Show 'POST /api/reports/quotes (expect 202 + Location + job ID)'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $post = Call POST '/api/reports/quotes' $token
    $sw.Stop()
    Write-Output "status: $($post.StatusCode) in $($sw.ElapsedMilliseconds) ms"
    Write-Output "Location: $($post.Headers.Location)"
    Write-Output "body: $($post.Content)"
    $jobId = ($post.Content | ConvertFrom-Json).jobId

    Show "GET /api/reports/$jobId (poll until finished)"
    for ($i = 0; $i -lt 50; $i++) {
        $get = Call GET "/api/reports/$jobId" $token
        $job = $get.Content | ConvertFrom-Json
        if ($job.status -in 'Succeeded', 'Failed', 'Cancelled') { break }
        Start-Sleep -Milliseconds 100
    }
    Write-Output "status: $($get.StatusCode)"
    Write-Output ($get.Content | ConvertFrom-Json | ConvertTo-Json -Depth 5)

    Show 'GET /api/reports/{unknown id} (expect 404)'
    Write-Output "status: $((Call GET "/api/reports/$([guid]::NewGuid())" $token).StatusCode)"

    Show "Burst: $BurstRequests concurrent POSTs with QueueCapacity=1 (real reports take milliseconds, so how many get 503 depends on timing)"
    $codes = 1..$BurstRequests | ForEach-Object -Parallel {
        $r = Invoke-WebRequest "$using:base/api/reports/quotes" -Method POST -Headers @{ Authorization = "Bearer $using:token" } -SkipHttpErrorCheck
        [pscustomobject]@{ Code = [int]$r.StatusCode; RetryAfter = $r.Headers['Retry-After'] -join '' }
    } -ThrottleLimit 100
    $codes | Group-Object Code | ForEach-Object { Write-Output "HTTP $($_.Name): $($_.Count)" }
    $sample = $codes | Where-Object Code -eq 503 | Select-Object -First 1
    if ($sample) { Write-Output "Retry-After on a 503: $($sample.RetryAfter)" }

    Show 'Worker log lines (job IDs shortened; log is the API console output)'
    Start-Sleep -Milliseconds 500
    $lines = Get-Content $log | Where-Object { $_ -match 'Report job' } | ForEach-Object { $_ | ConvertFrom-Json }
    $lines | Select-Object -First 3 | ForEach-Object {
        $text = $_.'@mt'.Replace('{JobId}', $_.JobId.Substring(0, 8)).Replace('{QuoteCount}', "$($_.QuoteCount)")
        Write-Output "$($_.'@t') $text"
    }
    Write-Output "... total 'Report job ... succeeded' log lines: $(($lines | Measure-Object).Count)"
}
finally {
    if (-not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:Jwt__SigningKey, Env:TestAccount__Password -ErrorAction SilentlyContinue
}
