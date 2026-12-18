# Prints the per-trial table and the mean of the trial percentiles (NOT a pooled percentile),
# the same method as Piece 1. -Baseline defaults to Piece 1's committed k6 summaries.
param([Parameter(Mandatory)][string]$Folder, [string]$Baseline = (Join-Path $PSScriptRoot "..\..\piece1\evidence\load"))
function Get-Trials([string]$dir) {
    $dir = (Resolve-Path $dir).Path
    Get-ChildItem "$dir\trial*.summary.json" | Sort-Object Name | ForEach-Object {
        $m = (Get-Content $_.FullName -Raw | ConvertFrom-Json).metrics
        [pscustomobject]@{ Trial = $_.Name.Substring(5,1); Requests = $m.http_reqs.count; ReqPerSec = [math]::Round($m.http_reqs.rate, 3)
            ErrorPct = [math]::Round($m.http_req_failed.value * 100, 2); ChecksFailed = $m.checks.fails
            P50_ms = [math]::Round($m.http_req_duration.med, 1); P99_ms = [math]::Round($m.http_req_duration.'p(99)', 1); Max_ms = [math]::Round($m.http_req_duration.max, 1) }
    }
}
$b = Get-Trials $Baseline; $o = Get-Trials $Folder
'--- baseline'; $b | Format-Table -AutoSize | Out-String -Width 200
'--- optimised'; $o | Format-Table -AutoSize | Out-String -Width 200
$bm = ($b | Measure-Object P99_ms -Average).Average; $om = ($o | Measure-Object P99_ms -Average).Average
'mean of trial p99: baseline {0:N1} ms, optimised {1:N1} ms, improvement {2:N1}x (target <= {3:N1} ms)' -f $bm, $om, ($bm / $om), ($bm / 10)
'mean of trial p50: baseline {0:N1} ms, optimised {1:N1} ms' -f ($b | Measure-Object P50_ms -Average).Average, ($o | Measure-Object P50_ms -Average).Average

