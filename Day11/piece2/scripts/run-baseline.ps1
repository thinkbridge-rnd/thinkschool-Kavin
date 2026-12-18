# Runs the ORIGINAL Piece 1 implementation on the ORIGINAL schema (Author nvarchar(max), no index):
# a detached git worktree of the Piece 1 merge commit, against the QuotesProfiling database that
# Piece 1 created and seeded (this branch's migrations never touch it). Nothing in the repository
# is modified. Run load tests against it with run-trials.ps1 -Label baseline-rerun.
# Remove the worktree afterwards:  git worktree remove --force <path printed below>
param([string]$Commit = 'f68f29e', [string]$Urls = 'http://localhost:5099')
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:TEMP "quotes-baseline-$Commit"
if (-not (Test-Path $dir)) { git worktree add --detach $dir $Commit | Out-Null }
Write-Host "Baseline worktree: $dir"
& "$PSScriptRoot\start-api.ps1" -Database QuotesProfiling -ProjectRoot $dir -Urls $Urls
