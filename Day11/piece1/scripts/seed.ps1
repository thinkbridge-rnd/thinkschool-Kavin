# Seeds QuotesProfiling (the API must have started once so the migrations created the tables).
$ErrorActionPreference = 'Stop'
docker cp "$PSScriptRoot\seed.sql" quotes-profiling-sql:/tmp/seed.sql
docker exec -e "SQLCMDPASSWORD=$env:QUOTES_PROFILING_SA_PASSWORD" quotes-profiling-sql `
    /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -d QuotesProfiling -b -i /tmp/seed.sql
