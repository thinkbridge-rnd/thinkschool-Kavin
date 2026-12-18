# Runs the API in Release with the profiling report endpoint enabled, against an isolated
# database in the Piece 1 SQL container (start-sql.ps1). Startup applies the EF migrations.
#   Optimised (this branch):  .\Day11\piece2\scripts\start-api.ps1
#   Original (Piece 1 code):  .\Day11\piece2\scripts\run-baseline.ps1  (uses -ProjectRoot of a
#                             worktree at commit f68f29e and the QuotesProfiling database)
# -LogSql turns on EF command logging: for the single-request capture only, never for load tests.
param(
    [string]$Database = 'QuotesProfilingOptimized',
    [string]$ProjectRoot = '.',
    [switch]$LogSql,
    [string]$Urls = 'http://localhost:5099')
$ErrorActionPreference = 'Stop'
if (-not $env:QUOTES_PROFILING_SA_PASSWORD) { throw 'Set QUOTES_PROFILING_SA_PASSWORD first (start-sql.ps1).' }
if ($Database -notmatch '^QuotesProfiling\w*$') { throw 'Only QuotesProfiling* databases are allowed.' }
$env:ASPNETCORE_ENVIRONMENT = 'Profiling'
$env:ASPNETCORE_URLS = $Urls
$env:Database__Provider = 'SqlServer'
$env:ConnectionStrings__DefaultConnection = "Server=localhost,14331;Database=$Database;User Id=sa;Password=$env:QUOTES_PROFILING_SA_PASSWORD;TrustServerCertificate=True;Encrypt=True"
$env:Profiling__EnableSlowReport = 'true'
$env:Jwt__SigningKey = [Convert]::ToBase64String([byte[]](1..32 | ForEach-Object { Get-Random -Maximum 256 }))
if ($LogSql) { Set-Item -Path 'env:Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command' -Value 'Information' }
dotnet run --project "$ProjectRoot/QuotesApi/QuotesApi.csproj" --configuration Release --no-launch-profile
