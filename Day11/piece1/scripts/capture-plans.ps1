# Captures ACTUAL execution plans (.sqlplan) and STATISTICS IO/TIME for the two statements
# EF Core emits (text copied from evidence/ef-sql-one-request.jsonl). Run with the API idle.
# Windows PowerShell 5.1; connects to the isolated QuotesProfiling database only.
$ErrorActionPreference = 'Stop'
$out = 'Day11/piece1/evidence'; New-Item -ItemType Directory -Force "$out/plans" | Out-Null
$cs = "Server=localhost,14331;Database=QuotesProfiling;User Id=sa;Password=$env:QUOTES_PROFILING_SA_PASSWORD;TrustServerCertificate=True;Encrypt=True"
$authorsSql = 'SELECT [q0].[Author] FROM ( SELECT DISTINCT [q].[Author] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit) ) AS [q0] ORDER BY [q0].[Author]'
$perAuthorSql = 'SELECT [q].[Id], [q].[Author], [q].[IsDeleted], [q].[OwnerId], [q].[Text] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author'

$conn = New-Object System.Data.SqlClient.SqlConnection $cs
$script:messages = New-Object System.Collections.Generic.List[string]
$conn.add_InfoMessage({ param($s, $e) $script:messages.Add($e.Message) })
$conn.FireInfoMessageEventOnUserErrors = $false
$conn.Open()

function Invoke-Profiled([string]$name, [string]$sql, [string]$author) {
    $script:messages.Clear()
    foreach ($set in 'SET STATISTICS IO ON', 'SET STATISTICS TIME ON', 'SET STATISTICS XML ON') {
        $c = $conn.CreateCommand(); $c.CommandText = $set; [void]$c.ExecuteNonQuery()
    }
    $cmd = $conn.CreateCommand(); $cmd.CommandTimeout = 120; $cmd.CommandText = $sql
    if ($author) { [void]$cmd.Parameters.Add('@author', [System.Data.SqlDbType]::NVarChar, 4000); $cmd.Parameters['@author'].Value = $author }
    $plan = $null; $rowCount = 0
    $r = $cmd.ExecuteReader()
    do {
        if ($r.FieldCount -eq 1 -and $r.GetName(0) -like '*Showplan*') { while ($r.Read()) { $plan = $r.GetString(0) } }
        else { while ($r.Read()) { $rowCount++ } }
    } while ($r.NextResult())
    $r.Close()
    $c = $conn.CreateCommand(); $c.CommandText = 'SET STATISTICS XML OFF; SET STATISTICS IO OFF; SET STATISTICS TIME OFF'; [void]$c.ExecuteNonQuery()
    [pscustomobject]@{ Name = $name; Rows = $rowCount; Plan = $plan; Messages = @($script:messages) }
}

# 1) the authors query, 2) one per-author query (the statement repeated 100 times)
$stats = New-Object System.Collections.Generic.List[string]
$a = Invoke-Profiled 'authors-query' $authorsSql $null
$p = Invoke-Profiled 'per-author-query (Author 001)' $perAuthorSql 'Author 001'
foreach ($x in $a, $p) {
    $file = ($x.Name -split ' ')[0]
    $x.Plan | Set-Content "$out/plans/$file.sqlplan" -Encoding utf8
    $stats.Add("===== $($x.Name) | rows returned: $($x.Rows) ====="); $x.Messages | ForEach-Object { $stats.Add($_.TrimEnd()) }; $stats.Add('')
}

# 3) the whole N+1 loop: every author's query, with logical reads and CPU/elapsed summed
$authors = 1..100 | ForEach-Object { 'Author {0:D3}' -f $_ }
$reads = 0; $cpu = 0; $elapsed = 0
foreach ($au in $authors) {
    $x = Invoke-Profiled "loop $au" $perAuthorSql $au
    foreach ($m in $x.Messages) {
        if ($m -match "Table 'Quotes'. Scan count \d+, logical reads (\d+)") { $reads += [int]$Matches[1] }
        if ($m -match 'CPU time = (\d+) ms,\s+elapsed time = (\d+) ms' -and $m -notmatch 'parse and compile') { $cpu += [int]$Matches[1]; $elapsed += [int]$Matches[2] }
    }
}
$stats.Add('===== all 100 per-author queries (the N+1 loop), summed =====')
$stats.Add("Quotes logical reads: $reads; CPU time: $cpu ms; elapsed time: $elapsed ms")
$stats | Set-Content "$out/sql-statistics.txt" -Encoding utf8
$conn.Close()
Get-Content "$out/sql-statistics.txt"
