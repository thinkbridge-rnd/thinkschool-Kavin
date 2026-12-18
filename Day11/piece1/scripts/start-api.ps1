# Runs the API in Release against the isolated QuotesProfiling database with the slow
# endpoint enabled. Startup applies the real SQL Server migrations (creates the DB).
# Optional -LogSql turns on EF Core command logging (use for the single-request capture,
# not for load tests). Run from the repository root.
param([switch]$LogSql, [string]$Urls = 'http://localhost:5099')
$ErrorActionPreference = 'Stop'
if (-not $env:QUOTES_PROFILING_SA_PASSWORD) { throw 'Set QUOTES_PROFILING_SA_PASSWORD first.' }
$env:ASPNETCORE_ENVIRONMENT = 'Profiling'   # not Development (no dev user seed) and not Production
$env:ASPNETCORE_URLS = $Urls
$env:Database__Provider = 'SqlServer'
$env:ConnectionStrings__DefaultConnection = "Server=localhost,14331;Database=QuotesProfiling;User Id=sa;Password=$env:QUOTES_PROFILING_SA_PASSWORD;TrustServerCertificate=True;Encrypt=True"
$env:Profiling__EnableSlowReport = 'true'
$env:Jwt__SigningKey = [Convert]::ToBase64String([byte[]](1..32 | ForEach-Object { Get-Random -Maximum 256 }))
if ($LogSql) { Set-Item -Path "env:Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command" -Value "Information" }
dotnet run --project QuotesApi/QuotesApi.csproj --configuration Release --no-launch-profile
