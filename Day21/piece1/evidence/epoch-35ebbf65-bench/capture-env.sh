#!/usr/bin/env bash
# Records what was measured: binary, git state, working-tree hash, machine. Never prints secrets.
# usage: capture-env.sh <binary dir> <output file>   (run from the repository root)
bin=$1; out=$2
{
  echo "captured=$(date '+%Y-%m-%d %H:%M:%S %z')"
  echo "QuotesApi.dll sha256=$(sha256sum "$bin/QuotesApi.dll" | cut -d' ' -f1)"
  echo "git branch=$(git branch --show-current) HEAD=$(git rev-parse HEAD)"
  echo "tracked diff vs HEAD (QuotesApi/, QuotesApi.slnx) sha256=$(git diff HEAD -- QuotesApi QuotesApi.slnx | sha256sum | cut -d' ' -f1)"
  echo "untracked files under QuotesApi/ (path+content) sha256=$(git ls-files --others --exclude-standard QuotesApi | LC_ALL=C sort | while read -r f; do echo "$f $(sha256sum "$f" | cut -d' ' -f1)"; done | sha256sum | cut -d' ' -f1)"
  echo "untracked file count under QuotesApi/=$(git ls-files --others --exclude-standard QuotesApi | wc -l)"
  echo "os=$(cmd //c ver 2>/dev/null | tr -d '\r' | grep -v '^$')"
  echo "cpu=$(powershell -NoProfile -Command "(Get-CimInstance Win32_Processor | Select-Object -First 1 | ForEach-Object { \$_.Name + ', ' + \$_.NumberOfCores + ' cores, ' + \$_.NumberOfLogicalProcessors + ' logical' })" | tr -d '\r')"
  echo "ram_gb=$(powershell -NoProfile -Command "[math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory/1GB,1)" | tr -d '\r')"
  echo "dotnet=$(dotnet --version)"
  echo "k6=$(k6 version | head -1)"
  echo "redis image=$(docker inspect -f '{{.Config.Image}}' quotes-day21-redis 2>/dev/null) status=$(docker inspect -f '{{.State.Status}}' quotes-day21-redis 2>/dev/null)"
  echo "k6 script params: see benchmark/hot-list.js and stampede.js (50 VUs, 30 s for perf and count; 200 concurrent for stampede)"
} > "$out"
