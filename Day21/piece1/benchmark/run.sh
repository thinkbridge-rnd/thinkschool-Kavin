#!/usr/bin/env bash
# Usage: run.sh <before|after-l1|after-redis> <perf|count|stampede> <outdir>
# Needs: built output dirs (BIN_BEFORE for "before", BIN_AFTER for the others), a seeded SQLite
# file (SEED_DB), k6, and for after-redis a Redis reachable through REDIS_CONNECTION (never
# printed or stored in outdir). Optional: COUNTERS_TOOL (dotnet-counters) for the cache counters.
#
# Exit code 0 only when the whole run is complete and valid: the app started and was healthy,
# k6 exited 0 and wrote both its text and JSON output, every k6 check passed. Anything else
# exits non-zero, writes <outdir>/<variant>-<mode>.FAILED with the reason, and never prints a
# measurement it did not take (a database count that was not measured is "n/a", not 0).
set -euo pipefail

PORT=5299
LOCK_DIR="${BENCH_LOCK_DIR:-${TMPDIR:-/tmp}/quotes-day21-bench.lock}"

variant=${1:?variant}; mode=${2:?mode}; out=${3:?outdir}
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
tag="$variant-$mode"
app_pid=""; counters_pid=""; lock_taken=0

fail() {
  echo "RUN FAILED ($tag): $*" >&2
  mkdir -p "$out"; echo "$*" > "$out/$tag.FAILED"
  exit 1
}

cleanup() {
  # Only processes this script started and identified: the app on our port (found after the port
  # was verified free) and our own dotnet-counters child. Never by image name.
  if [ -n "$app_pid" ]; then taskkill //PID "$app_pid" //F >/dev/null 2>&1 || true; fi
  if [ -n "$counters_pid" ]; then kill "$counters_pid" 2>/dev/null || true; fi
  if [ "$lock_taken" = 1 ]; then rm -rf "$LOCK_DIR"; fi
}
trap cleanup EXIT

port_listener() { netstat -ano | grep -E "[:.]$PORT[[:space:]].*LISTENING" | awk '{print $5}' | head -1 || true; }

# --- inputs --------------------------------------------------------------------------------
case "$variant" in
  before) bin=${BIN_BEFORE:-} ;;
  after-l1|after-redis) bin=${BIN_AFTER:-} ;;
  *) fail "unknown variant '$variant'" ;;
esac
case "$mode" in perf|count|stampede) ;; *) fail "unknown mode '$mode'" ;; esac
[ -n "$bin" ] || fail "binary directory not set for variant '$variant' (BIN_BEFORE / BIN_AFTER)"
[ -f "$bin/QuotesApi.dll" ] || fail "no QuotesApi.dll in '$bin'"
[ -f "${SEED_DB:-}" ] || fail "SEED_DB is not set or the file does not exist"
command -v k6 >/dev/null || fail "k6 not found on PATH"
if [ "$variant" = after-redis ]; then [ -n "${REDIS_CONNECTION:-}" ] && [ -n "${REDIS_PASSWORD:-}" ] || fail "REDIS_CONNECTION / REDIS_PASSWORD not set"; fi

# Never overwrite earlier evidence.
if [ -e "$out/$tag.k6.json" ] || [ -e "$out/$tag.OK" ]; then fail "'$out' already holds a result for $tag; use a new output directory"; fi

# --- one benchmark at a time ---------------------------------------------------------------
# A campaign driver can take the lock itself and export BENCH_LOCK_OWNER=<its pid>; a lone run
# takes it here. A stale lock is reported, never removed automatically.
if [ -d "$LOCK_DIR" ] && [ -n "${BENCH_LOCK_OWNER:-}" ] && [ "$(cat "$LOCK_DIR/owner" 2>/dev/null)" = "$BENCH_LOCK_OWNER" ]; then
  :
elif mkdir "$LOCK_DIR" 2>/dev/null; then
  echo $$ > "$LOCK_DIR/owner"; lock_taken=1
else
  fail "another benchmark holds the lock ($LOCK_DIR, owner pid $(cat "$LOCK_DIR/owner" 2>/dev/null || echo unknown)); remove it by hand only if that process is gone"
fi

# --- the port must be free -----------------------------------------------------------------
existing=$(port_listener)
[ -z "$existing" ] || fail "port $PORT is already in use by pid $existing; refusing to start (not touching it)"

mkdir -p "$out"
db="$out/$tag.db"; cp "$SEED_DB" "$db"
log="$out/$tag.log"

# Which binary was measured, for the report.
{
  echo "variant=$variant mode=$mode"
  echo "bin=$bin"
  echo "QuotesApi.dll sha256=$(sha256sum "$bin/QuotesApi.dll" | cut -d' ' -f1)"
  echo "QuotesApi.dll modified=$(date -r "$bin/QuotesApi.dll" '+%Y-%m-%d %H:%M:%S')"
  echo "repo HEAD=$(git -C "$here" rev-parse --short HEAD 2>/dev/null || echo unknown) (working tree has uncommitted Day 21 changes)"
  echo "started=$(date '+%Y-%m-%d %H:%M:%S')"
} > "$out/$tag.meta.txt"

export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$PORT"
export ConnectionStrings__DefaultConnection="Data Source=$(cygpath -m "$db")"
# A fresh random 256-bit key per run (Base64), generated with Python so the bytes are exact.
Jwt__SigningKey=$(python -c "import os,base64;print(base64.b64encode(os.urandom(32)).decode())"); export Jwt__SigningKey
export Messaging__Enabled=false
# Per-command logging costs time, so only the count and stampede runs turn it on.
efLevel=Warning; [ "$mode" != perf ] && efLevel=Information
unset Redis__ConnectionString
if [ "$variant" = after-redis ]; then
  export Redis__ConnectionString="$REDIS_CONNECTION"
  docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning flushall >/dev/null
  docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning config resetstat >/dev/null
fi

# --- start the app and wait until it is healthy --------------------------------------------
(cd "$bin" && exec dotnet QuotesApi.dll "--Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command=$efLevel" > "$log" 2>&1) &
healthy=0
for _ in $(seq 1 60); do
  if curl -fs -o /dev/null "http://127.0.0.1:$PORT/health"; then healthy=1; break; fi
  sleep 0.5
done
app_pid=$(port_listener)
[ "$healthy" = 1 ] || fail "the app did not become healthy within 30 s (first log lines: $(head -c 300 "$log" | tr '\n' ' '))"
[ -n "$app_pid" ] || fail "the app answered /health but no listener was found on port $PORT"
tasklist //FI "PID eq $app_pid" 2>/dev/null | grep -qi dotnet || { bad=$app_pid; app_pid=""; fail "the listener on port $PORT (pid $bad) is not a dotnet process; not touching it"; }
echo "app pid=$app_pid" >> "$out/$tag.meta.txt"

# --- optional cache counters ---------------------------------------------------------------
counters_csv="$out/$tag.counters.csv"
if [ -n "${COUNTERS_TOOL:-}" ] && [ "$variant" != before ] && [ "$mode" != perf ]; then
  "$COUNTERS_TOOL" collect --process-id "$app_pid" --counters QuotesApi.Cache --refresh-interval 1 --format csv -o "$(cygpath -m "$counters_csv")" > "$out/$tag.counters.log" 2>&1 &
  counters_pid=$!; sleep 3
fi

# --- load ----------------------------------------------------------------------------------
db_measured=0; [ "$mode" != perf ] && db_measured=1
before_cmds=$(grep -c "Executed DbCommand" "$log" || true)
script=hot-list.js; [ "$mode" = stampede ] && script=stampede.js
k6_exit=0
(cd "$here" && k6 run --quiet --summary-export "$(cygpath -m "$out")/$tag.k6.json" "$script" > "$out/$tag.k6.txt" 2>&1) || k6_exit=$?
sleep 2
after_cmds=$(grep -c "Executed DbCommand" "$log" || true)
[ -n "$(port_listener)" ] || fail "the app was no longer listening after the load (crashed?); see $log"
[ "$k6_exit" = 0 ] || fail "k6 exited with $k6_exit (a threshold or check failed, or it could not run); see $out/$tag.k6.txt"

python "$here/validate-k6.py" "$out/$tag.k6.json" "$out/$tag.k6.txt" "$mode" | tee "$out/$tag.result.txt" || fail "k6 output is missing or invalid, or checks failed"

if [ "$db_measured" = 1 ]; then
  echo "db_commands_during_load=$((after_cmds - before_cmds)) (EF 'Executed DbCommand' log lines)" | tee -a "$out/$tag.result.txt"
else
  echo "db_commands_during_load=n/a (not measured in perf mode: EF command logging is off)" | tee -a "$out/$tag.result.txt"
fi

if [ "$variant" = after-redis ]; then
  docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning info commandstats | grep -E "cmdstat_(get|set|del|eval|evalsha|hget|hmget|hset|hmset|expire):" | tee -a "$out/$tag.result.txt" || true
  docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning info stats | grep -E "keyspace_(hits|misses)" | tee -a "$out/$tag.result.txt"
fi

# Stop the app now so dotnet-counters (which ends and flushes when its target exits) can finish.
taskkill //PID "$app_pid" //F >/dev/null 2>&1 || true; app_pid=""
if [ -n "$counters_pid" ]; then
  wait "$counters_pid" || true; counters_pid=""
  [ -s "$counters_csv" ] || fail "the counters collector wrote no data"
  echo "cache counters ($tag; each request is exactly one l1.hit or one l1.miss):" | tee -a "$out/$tag.result.txt"
  python "$here/sum-counters.py" "$counters_csv" | tee -a "$out/$tag.result.txt"
fi

date '+finished=%Y-%m-%d %H:%M:%S' >> "$out/$tag.meta.txt"
touch "$out/$tag.OK"
echo "RUN OK ($tag)"
