# Seeds a DISPOSABLE local database through the real Quotes API (no backend changes, no auth bypass).
# 1. Starts QuotesApi (Development) against a throw-away SQLite file passed via configuration.
# 2. Uses the existing development-user seed (SeedUser:Email / SeedUser:Password) with a random password
#    that lives only in this process's memory and environment. It is never printed or written to disk.
# 3. Logs in through POST /api/auth/login and creates quotes through the authenticated POST /api/quotes.
# Usage (from repo root):  .\Day13\piece1\evidence\review\seed-real-api.ps1 -DbPath C:\temp\quotes-review.db
param(
    [Parameter(Mandatory)] [string] $DbPath,
    [string] $BaseUrl = 'http://localhost:5181'
)
$ErrorActionPreference = 'Stop'
if (Test-Path $DbPath) { throw "Refusing to reuse an existing database: $DbPath" }

$bytes = New-Object byte[] 24
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$password = [Convert]::ToBase64String($bytes)
$env:SeedUser__Email = 'review-seed@example.test'
$env:SeedUser__Password = $password
$env:ConnectionStrings__DefaultConnection = "Data Source=$DbPath"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = $BaseUrl

$api = Start-Process dotnet -ArgumentList 'run', '--project', 'QuotesApi\QuotesApi.csproj', '--no-launch-profile' `
    -PassThru -WindowStyle Hidden -RedirectStandardOutput "$DbPath.out.log" -RedirectStandardError "$DbPath.err.log"

# Bounded wait for startup (no blind sleep).
$deadline = (Get-Date).AddSeconds(60)
do {
    Start-Sleep -Milliseconds 500
    try { $up = (Invoke-WebRequest "$BaseUrl/health" -UseBasicParsing).StatusCode -eq 200 } catch { $up = $false }
} until ($up -or (Get-Date) -gt $deadline)
if (-not $up) { throw 'API did not start in 60 s. See the .out.log/.err.log next to the database.' }

$login = Invoke-RestMethod "$BaseUrl/api/auth/login" -Method Post -ContentType 'application/json' `
    -Body (@{ email = $env:SeedUser__Email; password = $password } | ConvertTo-Json)
$headers = @{ Authorization = "Bearer $($login.access_token)" }
Remove-Item Env:SeedUser__Password

# Original sample text with fictional authors (no real person is quoted or misattributed).
$quotes = @(
    @{ author = 'Mira Okafor'; text = 'A calm mind notices what a busy one walks past.' },
    @{ author = 'Jonas Lindqvist'; text = 'Write the first draft for yourself, the second for your reader, and the third for the truth.' },
    @{ author = 'Priya Raman'; text = 'Good software is mostly the quiet kindness of a future maintainer.' },
    @{ author = 'Tomas Herrera'; text = 'Measure twice, cut once, and then take a moment to enjoy the straight line.' },
    @{ author = 'Amara Nwosu-Castellanos'; text = 'Patience is not waiting around. It is the steady work you keep doing while the answer is still forming, and that long sentence is here to prove cards cope with length.' },
    @{ author = 'Leila Haddad'; text = 'Small habits, repeated gently, build the largest changes.' },
    @{ author = 'Ben Whitaker'; text = 'Ask the simple question first. It is rarely as simple as it sounds.' }
)
foreach ($q in $quotes) {
    Invoke-RestMethod "$BaseUrl/api/quotes" -Method Post -Headers $headers -ContentType 'application/json' -Body ($q | ConvertTo-Json) | Out-Null
}
"Seeded $($quotes.Count) quotes. API process id: $($api.Id) (stop it with Stop-Process -Id $($api.Id))."
