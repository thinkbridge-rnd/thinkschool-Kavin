# Captures the ACTUAL execution plan (.sqlplan) and STATISTICS IO/TIME of the optimised report
# query (text copied from evidence/ef-sql-one-request.jsonl) for one index variant, then times
# 20 unprofiled executions. Run with the API stopped. Windows PowerShell 5.1.
#   .\capture-plans.ps1 -Label after-final
param([string]$Label = 'after', [string]$Database = 'QuotesProfilingOptimized')
$ErrorActionPreference = 'Stop'
if ($Database -notmatch '^QuotesProfiling\w*$') { throw 'Only QuotesProfiling* databases are allowed.' }
$out = "$PSScriptRoot\..\evidence"; New-Item -ItemType Directory -Force "$out\plans" | Out-Null
$cs = "Server=localhost,14331;Database=$Database;User Id=sa;Password=$env:QUOTES_PROFILING_SA_PASSWORD;TrustServerCertificate=True;Encrypt=True"
$sql = "SELECT [q].[Author], COUNT(*), COALESCE(SUM(CAST(CAST(LEN([q].[Text] + N'x') AS int) AS bigint) - CAST(1 AS bigint)), CAST(0 AS bigint)), MAX([q].[Id])`r`nFROM [Quotes] AS [q]`r`nWHERE [q].[IsDeleted] = CAST(0 AS bit)`r`nGROUP BY [q].[Author]`r`nORDER BY [q].[Author]"
$conn = New-Object System.Data.SqlClient.SqlConnection $cs
$msgs = New-Object System.Collections.Generic.List[string]
$conn.add_InfoMessage({ param($s, $e) $msgs.Add($e.Message) })
$conn.Open()
function Run([string]$text) { $c = $conn.CreateCommand(); $c.CommandText = $text; $c.CommandTimeout = 120; $c }
function Drain($r) { $n = 0; $plan = $null; do { if ($r.FieldCount -eq 1 -and $r.GetName(0) -like '*Showplan*') { while ($r.Read()) { $plan = $r.GetString(0) } } else { while ($r.Read()) { $n++ } } } while ($r.NextResult()); $r.Close(); @($n, $plan) }
1..3 | ForEach-Object { $null = Drain (Run $sql).ExecuteReader() }          # warm buffer cache and plan
foreach ($s in 'SET STATISTICS IO ON', 'SET STATISTICS TIME ON', 'SET STATISTICS XML ON') { [void](Run $s).ExecuteNonQuery() }
$msgs.Clear(); $rows, $plan = Drain (Run $sql).ExecuteReader()
foreach ($s in 'SET STATISTICS XML OFF', 'SET STATISTICS IO OFF', 'SET STATISTICS TIME OFF') { [void](Run $s).ExecuteNonQuery() }
$plan | Set-Content "$out\plans\$Label.sqlplan" -Encoding utf8
$times = 1..20 | ForEach-Object { $sw = [Diagnostics.Stopwatch]::StartNew(); $null = Drain (Run $sql).ExecuteReader(); $sw.Elapsed.TotalMilliseconds } | Sort-Object
$idx = (Run "SELECT name + ' ' + COALESCE(filter_definition, '') FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Quotes') AND type_desc = 'NONCLUSTERED'").ExecuteReader()
$names = @(); while ($idx.Read()) { $names += $idx.GetString(0) }; $idx.Close()
$ops = ([regex]::Matches($plan, 'PhysicalOp="([^"]+)"') | ForEach-Object { $_.Groups[1].Value }) -join ' <- '
$text = @("===== $Label | rows returned: $rows | nonclustered indexes: $($names -join '; ') =====", "Operators (root first): $ops") + ($msgs | ForEach-Object { $_.TrimEnd() }) +
    @("20 unprofiled executions, client-side elapsed ms: median {0:N1}, min {1:N1}, max {2:N1}" -f $times[9], $times[0], $times[19])
$text | Set-Content "$out\sql-statistics-$Label.txt" -Encoding utf8
$text
