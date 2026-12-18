# Fetches the report from two running APIs (baseline and optimised, same data) and checks the
# JSON bodies are byte-identical. The baseline takes about 10 s per request.
param([string]$BaselineUrl = 'http://localhost:5098', [string]$OptimisedUrl = 'http://localhost:5099')
$ErrorActionPreference = 'Stop'
$route = '/api/quotes/slow-report'
$out = "$PSScriptRoot\..\evidence"
$b = (Invoke-WebRequest "$BaselineUrl$route" -UseBasicParsing -TimeoutSec 120).Content
$o = (Invoke-WebRequest "$OptimisedUrl$route" -UseBasicParsing -TimeoutSec 120).Content
$b | Set-Content "$out\response-baseline.json" -Encoding utf8 -NoNewline
$o | Set-Content "$out\response-optimised.json" -Encoding utf8 -NoNewline
$same = $b -ceq $o
"baseline bytes: $($b.Length), optimised bytes: $($o.Length), identical: $same"
$h = (Get-FileHash "$out\response-baseline.json").Hash, (Get-FileHash "$out\response-optimised.json").Hash
"SHA-256 baseline $($h[0]) / optimised $($h[1])"
if (-not $same) { exit 1 }
