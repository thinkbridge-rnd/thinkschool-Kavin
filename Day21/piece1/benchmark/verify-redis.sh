#!/usr/bin/env bash
# Manual end-to-end check against a REAL Redis container, in a REAL separate API process (not part
# of CI). The in-process tests cannot reproduce the races this script was written for: with
# HybridCache tag invalidation a read right after a write returned stale data in a real process,
# and after a Redis outage an old L2 copy could be served again once Redis was back.
#   1. 20 x (read, write, read): every second read must contain the new quote.
#   2. Redis stopped: cold reads and writes still succeed; the write time is bounded
#      (Caching:InvalidationTimeout, 250 ms by default) and the read after it is fresh.
#   3. Redis started again: reads for ~70 s (longer than the 60 s L2 lifetime) must NEVER show
#      the old page. Before the L2-distrust fix a stale page reappeared ~50 s after recovery.
#   4. Two real API processes on the SAME Redis and database, then a restart. Each process lifetime has
#      its own cache epoch in the keys, so (a) the writing process always reads its own write,
#      (b) two processes that reach the same generation number do not read each other's entries
#      (before the epoch, the second writer served the first one's page and missed its own write),
#      (c) a restarted process does not reuse the previous lifetime's entries. The OTHER process is
#      NOT guaranteed to see a write at once; that is printed as an observation, never asserted.
# Exit code 0 only if every check passed.
# Needs: BIN_AFTER (built API output), REDIS_CONNECTION, REDIS_PASSWORD, container quotes-day21-redis.
set -uo pipefail
out=${1:?output dir}; mkdir -p "$out"
base=http://127.0.0.1:5299
failures=0
check() { if [ "$2" = "$3" ]; then echo "   PASS: $1 ($2)"; else echo "   FAIL: $1 (expected $3, got $2)"; failures=$((failures + 1)); fi; }

[ -n "${BIN_AFTER:-}" ] && [ -f "$BIN_AFTER/QuotesApi.dll" ] || { echo "BIN_AFTER is not set to a built API"; exit 1; }
[ -n "${REDIS_CONNECTION:-}" ] && [ -n "${REDIS_PASSWORD:-}" ] || { echo "REDIS_CONNECTION / REDIS_PASSWORD not set"; exit 1; }
# Never touch a process that was there before: refuse if the port is taken.
for port in 5299 5298; do
  [ -z "$(netstat -ano | grep -E "[:.]$port[[:space:]].*LISTENING")" ] || { echo "port $port is already in use; refusing to start"; exit 1; }
done

db="$out/verify.db"; rm -f "$db"*   # empty database: new quotes always land on page 1
email=verify@example.test; pw=$(python -c "import os,base64;print(base64.b64encode(os.urandom(18)).decode().replace('=','').replace('+','').replace('/',''))")   # random, never stored
api_pid=""; second_pid=""
stop_api() {
  [ -n "$api_pid" ] && taskkill //PID "$api_pid" //F >/dev/null 2>&1; api_pid=""
  [ -n "$second_pid" ] && taskkill //PID "$second_pid" //F >/dev/null 2>&1; second_pid=""
}
trap 'stop_api; docker start quotes-day21-redis >/dev/null 2>&1' EXIT
redis() { docker exec quotes-day21-redis redis-cli -a "$REDIS_PASSWORD" --no-auth-warning "$@"; }

export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=$base
export ConnectionStrings__DefaultConnection="Data Source=$(cygpath -m "$db")"
export Messaging__Enabled=false TestAccount__Enabled=true TestAccount__Email=$email TestAccount__Password=$pw
export Jwt__SigningKey; Jwt__SigningKey=$(python -c "import os,base64;print(base64.b64encode(os.urandom(32)).decode())")
export Redis__ConnectionString="$REDIS_CONNECTION"
docker start quotes-day21-redis >/dev/null 2>&1
redis flushall >/dev/null
(cd "$BIN_AFTER" && dotnet QuotesApi.dll > "$out/verify.log" 2>&1 &)
for _ in $(seq 1 60); do curl -s -o /dev/null $base/health && break; sleep 0.5; done
api_pid=$(netstat -ano | grep -E "127.0.0.1:5299 .*LISTENING" | awk '{print $5}' | head -1)
[ -n "$api_pid" ] || { echo "the API did not start; see $out/verify.log"; exit 1; }

token=
for _ in $(seq 1 20); do   # the account is provisioned just before the API starts listening
  token=$(curl -s -X POST $base/api/auth/login -H 'Content-Type: application/json' -d "{\"email\":\"$email\",\"password\":\"$pw\"}" | python -c "import sys,json;print(json.load(sys.stdin)['access_token'])" 2>/dev/null) && [ -n "$token" ] && break
  sleep 0.5
done
[ -n "$token" ] || { echo "login failed"; exit 1; }
count() { curl -s -m 10 "$base/api/quotes?page=1&size=100" | grep -o '"id"' | wc -l; }
write() { curl -s -m 10 -o /dev/null -w '%{http_code} %{time_total}' -X POST $base/api/quotes -H "Authorization: Bearer $token" \
  -H 'Content-Type: application/json' -d "{\"author\":\"Verifier\",\"text\":\"$1\"}"; }

echo "1. read, write, read x 20 (real Redis):"
fresh=0
for i in $(seq 1 20); do
  a=$(count); write "quote $i" >/dev/null; b=$(count)
  [ "$b" -gt "$a" ] && fresh=$((fresh + 1))
done
check "fresh reads after a write" "$fresh" 20
echo "   Redis keys: $(redis keys '*' | tr '\n' ' ')"

echo "2. STOP Redis:"
docker stop quotes-day21-redis >/dev/null
curl -s -o /dev/null -w '   cold page 2 with Redis down: HTTP %{http_code} in %{time_total}s\n' "$base/api/quotes?page=2&size=10"
w=$(write 'written while Redis is down'); code=${w%% *}; secs=${w##* }
echo "   write with Redis down: HTTP $code in ${secs}s (invalidation is bounded at 250 ms)"
check "write status" "$code" 201
check "write finished in under 0.6 s" "$(python -c "print('yes' if $secs < 0.6 else 'no')")" yes
check "quotes visible on page 1 right after that write (Redis still down)" "$(count)" 21

echo "3. START Redis, then read page 1 for ~70 s (L2 lifetime is 60 s); every read must show 21 quotes:"
docker start quotes-day21-redis >/dev/null
for t in 3 10 10 10 10 10 10 10; do
  sleep $t
  n=$(count)
  if [ "$n" = 21 ]; then echo "   read ok: 21 quotes (page 1)"; else echo "   FAIL: stale read after recovery: $n quotes (expected 21)"; failures=$((failures + 1)); fi
done
curl -s -o /dev/null -w '   page 3 after recovery: HTTP %{http_code} in %{time_total}s\n' "$base/api/quotes?page=3&size=10"
echo "   Redis keys: $(redis keys '*' | tr '\n' ' ')"
echo "Cache-related log messages (count):"
grep -o '"@mt":"[^"]*\(Cache\|cache\)[^"]*"' "$out/verify.log" | cut -c1-160 | sort | uniq -c

echo "4. Two processes on one Redis, then restarts (each process lifetime has its own cache epoch):"
base2=http://127.0.0.1:5298
countAt() { curl -s -m 10 "$1/api/quotes?page=1&size=100" | grep -o '"id"' | wc -l; }
writeAt() { curl -s -m 10 -o /dev/null -w '%{http_code}' -X POST "$1/api/quotes" -H "Authorization: Bearer $token" -H 'Content-Type: application/json' -d "{\"author\":\"Verifier\",\"text\":\"$2\"}"; }
listening_pid() { netstat -ano | grep -E "127.0.0.1:$1 .*LISTENING" | awk '{print $5}' | head -1; }

# Starts one API on port $1 (same database, same Redis, same signing key) and sets LISTEN_PID.
# Deliberately NOT called inside $(...): under Git Bash the background dotnet.exe inherits the pipe of a
# command substitution, so $(...) would wait until the API exits (this hung the first attempt of step 4).
# Every wait is bounded; returns 1 on timeout.
LISTEN_PID=""
start_instance() {
  LISTEN_PID=""
  (cd "$BIN_AFTER" && ASPNETCORE_URLS=http://127.0.0.1:$1 nohup dotnet QuotesApi.dll > "$out/verify-$1.log" 2>&1 < /dev/null &)
  for _ in $(seq 1 60); do curl -s -m 2 -o /dev/null http://127.0.0.1:$1/health && break; sleep 0.5; done
  LISTEN_PID=$(listening_pid "$1")
  [ -n "$LISTEN_PID" ]
}
# Stops the API this script started (by the pid it recorded) and waits, bounded, until the port is free.
stop_instance() {
  [ -n "$1" ] && taskkill //PID "$1" //F >/dev/null 2>&1
  for _ in $(seq 1 20); do [ -z "$(listening_pid "$2")" ] && return 0; sleep 0.5; done
  return 1
}
# Polls (bounded, 5 s) until Redis holds at least $1 entries whose key contains $2: the L2 write of a load is asynchronous.
wait_for_redis_keys() {
  for _ in $(seq 1 25); do [ "$(redis keys '*' | grep -c "$2")" -ge "$1" ] && return 0; sleep 0.2; done
  return 1
}

start_instance 5298 || { echo "the second API did not start; see $out/verify-5298.log"; exit 1; }
second_pid=$LISTEN_PID
total=$(count)
echo "   quotes before: $total. Process 2 (port 5298, generation 0) caches page 1: $(countAt $base2) quotes"
check "write on process 1" "$(writeAt $base "four-1")" 201; total=$((total + 1))
check "process 1 sees its own write at once" "$(count)" "$total"
echo "   observation, not asserted: process 2 now returns $(countAt $base2) quotes (database holds $total; another process is not guaranteed to be fresh)"

echo "   a) two processes at the SAME generation number: restart process 1 (generation back at 0), write once on each"
stop_instance "$api_pid" 5299 || { echo "   FAIL: process 1 did not stop"; failures=$((failures + 1)); }; api_pid=""
start_instance 5299 || { echo "the restarted API did not start; see $out/verify-5299.log"; exit 1; }
api_pid=$LISTEN_PID
check "restarted process 1 reads the current data" "$(count)" "$total"
check "write on restarted process 1 (generation 0 -> 1)" "$(writeAt $base "four-2")" 201; total=$((total + 1))
check "restarted process 1 sees its own write" "$(count)" "$total"
wait_for_redis_keys 1 ':g1:1:100' || echo "   note: generation-1 entry of process 1 not seen in Redis yet"
check "write on process 2 (generation 0 -> 1, the same number process 1 just used)" "$(writeAt $base2 "four-3")" 201; total=$((total + 1))
check "process 2 sees its own write (does not pick up process 1's generation-1 entry)" "$(countAt $base2)" "$total"

echo "   b) restart reusing a generation number: process 2 has a generation-1 entry in Redis; restart it, write once"
wait_for_redis_keys 2 ':g1:1:100' || echo "   note: fewer than two generation-1 entries in Redis yet"
stop_instance "$second_pid" 5298 || { echo "   FAIL: process 2 did not stop"; failures=$((failures + 1)); }; second_pid=""
start_instance 5298 || { echo "the restarted second API did not start; see $out/verify-5298.log"; exit 1; }
second_pid=$LISTEN_PID
check "write on restarted process 2 (generation 0 -> 1, old lifetime's generation-1 entry still in Redis)" "$(writeAt $base2 "four-4")" 201; total=$((total + 1))
check "restarted process 2 sees its own write and the earlier ones" "$(countAt $base2)" "$total"

wait_for_redis_keys 3 ':g1:1:100'
epochs=$(redis keys '*' | grep -o 'quotes:list:v2:[0-9a-f]*' | sort -u | wc -l)
echo "   Redis keys: $(redis keys '*' | grep 'quotes:list' | sort | tr '\n' ' ')"
[ "$epochs" -ge 3 ] && echo "   PASS: at least three process lifetimes have their own key namespace ($epochs)" || { echo "   FAIL: expected at least 3 epochs in Redis, got $epochs"; failures=$((failures + 1)); }
stop_api

echo
if [ "$failures" = 0 ]; then echo "RESULT: ALL CHECKS PASSED"; else echo "RESULT: $failures CHECK(S) FAILED"; exit 1; fi
