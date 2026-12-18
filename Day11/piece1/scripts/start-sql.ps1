# Starts the isolated profiling SQL Server 2022 container (port 14331). Same pinned image
# as the SqlServer integration tests. The SA password is generated once and kept in the
# user-level env var QUOTES_PROFILING_SA_PASSWORD; it is never written to the repository.
$ErrorActionPreference = 'Stop'
$image = 'mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04@sha256:11927f5edc5122658e90b3a80ee36e8aef779310bf771415c1d89271859c73fd'
if (-not $env:QUOTES_PROFILING_SA_PASSWORD) {
    $env:QUOTES_PROFILING_SA_PASSWORD = 'Aa1!' + (-join ((48..57)+(65..90)+(97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ }))
    [Environment]::SetEnvironmentVariable('QUOTES_PROFILING_SA_PASSWORD', $env:QUOTES_PROFILING_SA_PASSWORD, 'User')
}
docker run -d --name quotes-profiling-sql -p 14331:1433 -e ACCEPT_EULA=Y `
    -e "MSSQL_SA_PASSWORD=$env:QUOTES_PROFILING_SA_PASSWORD" $image
