# Seeds an isolated QuotesProfiling* database with the exact Piece 1 dataset
# (100 authors x 1,000 quotes, every 37th soft-deleted). Reuses Piece 1's seed.sql, only
# swapping the database-name guard. The API must have started once so migrations created the tables.
param([string]$Database = 'QuotesProfilingOptimized')
$ErrorActionPreference = 'Stop'
if ($Database -notmatch '^QuotesProfiling\w*$') { throw 'Only QuotesProfiling* databases are allowed.' }
$sql = (Get-Content "$PSScriptRoot\..\..\piece1\scripts\seed.sql" -Raw).Replace("N'QuotesProfiling'", "N'$Database'")
$tmp = Join-Path $env:TEMP "seed-$Database.sql"; Set-Content $tmp $sql -Encoding utf8
docker cp $tmp quotes-profiling-sql:/tmp/seed.sql
docker exec -e "SQLCMDPASSWORD=$env:QUOTES_PROFILING_SA_PASSWORD" quotes-profiling-sql `
    /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -d $Database -b -i /tmp/seed.sql
Remove-Item $tmp
