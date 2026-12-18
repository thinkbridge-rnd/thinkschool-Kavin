# Warm-up (not recorded) then 3 identical measured k6 trials. Run from the repository root
# with the API already running (start-api.ps1, without -LogSql).
param([int]$Vus = 4, [string]$Duration = '120s', [int]$Trials = 3)
$ErrorActionPreference = 'Continue'  # k6 writes warnings to stderr
$out = 'Day11/piece1/evidence/load'
New-Item -ItemType Directory -Force $out | Out-Null
Write-Host 'Warm-up: 1 VU, one full request, not measured'
k6 run --quiet -e VUS=1 -e DURATION=1s Day11/piece1/scripts/load-test.js 2>&1 | Out-Null
foreach ($t in 1..$Trials) {
    Write-Host "Trial $t ($Vus VUs, $Duration)"
    k6 run --quiet -e VUS=$Vus -e DURATION=$Duration `
        --summary-export "$out/trial$t.summary.json" Day11/piece1/scripts/load-test.js 2>&1 | Out-File "$out/trial$t.console.txt"
}
