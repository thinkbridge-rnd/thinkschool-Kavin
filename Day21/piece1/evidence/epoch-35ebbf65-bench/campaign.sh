#!/usr/bin/env bash
# Campaign on the corrected build only: 3 repetitions of (perf, count, stampede) x (after-l1, after-redis),
# one run at a time through the validated benchmark/run.sh, under the benchmark lock. Stops at the first problem.
# Expects: SEED_DB BIN_AFTER COUNTERS_TOOL REDIS_CONNECTION REDIS_PASSWORD, OUT (new folder), WANT_SHA (expected dll sha256).
set -euo pipefail
B=/c/Users/Kavin/thinkschool-Kavin-day18/Day21/piece1/benchmark
LOCK="${TMPDIR:-/tmp}/quotes-day21-bench.lock"
docker start quotes-day21-redis >/dev/null
docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning ping >/dev/null
[ "$(sha256sum "$BIN_AFTER/QuotesApi.dll" | cut -d' ' -f1)" = "$WANT_SHA" ] || { echo "WRONG BINARY"; exit 1; }
mkdir "$LOCK" 2>/dev/null || { echo "another benchmark holds $LOCK; refusing"; exit 1; }
echo $$ > "$LOCK/owner"; export BENCH_LOCK_OWNER=$$
trap 'rm -rf "$LOCK"' EXIT
precheck() {
  [ -z "$(netstat -ano | grep -E '[:.]5299[[:space:]].*LISTENING' || true)" ] || { echo "PRECHECK FAILED: port 5299 is in use"; exit 1; }
  local stray; stray=$(tasklist | grep -iE '^(k6|dotnet-counters)\.exe' || true)
  [ -z "$stray" ] || { echo "PRECHECK FAILED: leftover benchmark process: $stray"; exit 1; }
}
one() { # <variant> <mode> <rep>
  local variant=$1 mode=$2 rep=$3 dir="$OUT/$2/rep$3/$1"
  echo; echo "################ $variant $mode rep$rep  $(date '+%H:%M:%S')"
  precheck
  local t0=$SECONDS
  timeout 400 bash "$B/run.sh" "$variant" "$mode" "$dir" | sed "s/$REDIS_PASSWORD/***/g"
  # A run is ~30 s of load plus startup. A much longer wall time means the machine slept or stalled (the first attempt
  # of this campaign was invalidated that way), so the numbers are not trusted.
  local took=$((SECONDS - t0)); echo "wall time ${took}s"
  [ "$took" -le 120 ] || { echo "RUN TOOK ${took}s (expected < 120 s): machine stalled or slept; result not trusted"; exit 1; }
  local got; got=$(grep -o 'sha256=[0-9a-f]*' "$dir/$variant-$mode.meta.txt" | cut -d= -f2)
  [ "$got" = "$WANT_SHA" ] || { echo "WRONG BINARY: used $got"; exit 1; }
  echo "binary sha256=${got:0:12} ok"
}
for rep in 1 2 3; do
  for mode in perf count stampede; do for v in after-l1 after-redis; do one $v $mode $rep; done; done
done
echo; echo "CAMPAIGN COMPLETED"
