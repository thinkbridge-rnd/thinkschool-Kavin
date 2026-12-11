#!/bin/bash
# usage: experiment.sh <label>     (label: before | after)
# Secrets live only in shell variables / the app's environment; nothing secret is written to disk or printed.
set -u
LABEL="$1"
BASE="${EXPERIMENT_DIR:?set EXPERIMENT_DIR to an empty scratch directory outside the repository}"
APP_DIR="$(git rev-parse --show-toplevel)/QuotesApi"
STAMP="$(date +%Y%m%d%H%M%S)-$$"
DB="$BASE/day5-$LABEL-$STAMP.db"
APPLOG="$BASE/app-$LABEL-$STAMP.log"
OUT="$BASE/results-$LABEL-$STAMP.tsv"
URL='http://127.0.0.1:5055'
PAGE_QS='page=1&size=50'
set -o noclobber
: > "$DB" || { echo "db already exists"; exit 1; }
# An empty file is a valid empty SQLite database; EF MigrateAsync populates it.

export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection="Data Source=$(cygpath -m "$DB")"
export Jwt__SigningKey="$(openssl rand -base64 48)"
export SeedUser__Email='day5@example.test'
SEED_PW="$(openssl rand -hex 16)"
export SeedUser__Password="$SEED_PW"

cd "$APP_DIR" || exit 1
dotnet "$APP_DIR/bin/Release/net10.0/QuotesApi.dll" --urls "$URL" > "$APPLOG" 2>&1 &
APP_PID=$!
cleanup() { kill "$APP_PID" 2>/dev/null; wait "$APP_PID" 2>/dev/null; unset SEED_PW SeedUser__Password Jwt__SigningKey; }
trap cleanup EXIT

for i in $(seq 1 60); do
  curl -s -o /dev/null "$URL/api/quotes?page=1&size=1" && break
  sleep 1
done

# Login. The body goes through stdin so the password never appears in a process argument list.
TOKEN="$(printf '{"email":"day5@example.test","password":"%s"}' "$SEED_PW" \
  | curl -s -X POST "$URL/api/auth/login" -H 'Content-Type: application/json' --data @- \
  | sed -n 's/.*"access_token":"\([^"]*\)".*/\1/p')"
[ -n "$TOKEN" ] || { echo "login failed"; exit 1; }

# 50 deterministic synthetic quotes (seeding needs can-edit-quotes; the measured GET does not).
for n in $(seq -w 1 50); do
  # curl config on stdin keeps the bearer token out of the process argument list.
  printf 'url = "%s/api/quotes"\nrequest = "POST"\nheader = "Content-Type: application/json"\nheader = "Authorization: Bearer %s"\ndata = "{\\"author\\":\\"Synthetic Author %s\\",\\"text\\":\\"Synthetic quote number %s for the Day 5 experiment.\\"}"\n' \
      "$URL" "$TOKEN" "$n" "$n" \
    | curl -s -o /dev/null -w '%{http_code}\n' -K -
done | sort | uniq -c | sed 's/^/seed status: /'

trace_id() { openssl rand -hex 16; }
printf 'phase\trun\tstatus\ttime_ms\titems\ttrace_id\n' > "$OUT"
request() { # phase run   (phase "control" sends no traceparent: the server starts its own trace)
  local tid; tid="$(trace_id)"; local sid; sid="$(openssl rand -hex 8)"
  local body; body="$BASE/body-$$.json"
  local res
  if [ "$1" = "control" ]; then
    res="$(curl -s -o "$body" -w '%{http_code} %{time_total}' "$URL/api/quotes?$PAGE_QS")"
    tid="none"
  else
    res="$(curl -s -o "$body" -w '%{http_code} %{time_total}' "$URL/api/quotes?$PAGE_QS" -H "traceparent: 00-$tid-$sid-01")"
  fi
  local items; items="$(grep -o '"id"' "$body" | wc -l)"
  local status="${res%% *}" secs="${res##* }"
  printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$1" "$2" "$status" "$(awk -v s="$secs" 'BEGIN{printf "%.1f", s*1000}')" "$items" "$tid" >> "$OUT"
}
for i in 1 2 3; do request warmup "$i"; done
for i in $(seq 1 15); do request measured "$i"; done
request control 1
rm -f "$BASE/body-$$.json"

sleep 8   # bounded wait for the batched OTLP export (default schedule delay is 5 s)
echo "results: $OUT"
echo "applog:  $APPLOG"
echo "db:      $DB"
grep -v '^$' "$OUT"
