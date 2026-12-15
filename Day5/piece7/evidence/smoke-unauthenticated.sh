#!/usr/bin/env bash
# Unauthenticated live smoke test for the Quotes API (read-only and rejection paths).
#
# usage:  BASE_URL=https://<host> ./smoke-unauthenticated.sh
#
# Safe by design: no account, no token, no password and no record is created or changed.
# Every request is sequential (about 25 in total); there is no load. Request bodies
# contain only placeholders, and the only "credential" sent is a deliberately invalid
# string. The base URL is read from the environment and is never written into the output.
set -u
: "${BASE_URL:?set BASE_URL, for example https://quotes-api.<host>}"
BASE_URL="${BASE_URL%/}"
pass=0; fail=0
BODY="$(mktemp)"; trap 'rm -f "$BODY"' EXIT

# check <label> <expected-status> <method> <path> [json-body] [extra curl args...]
check() {
  local label="$1" expect="$2" method="$3" path="$4" data="${5:-}"; shift 5 2>/dev/null || shift $#
  local args=(-s -o "$BODY" -m 120 -w '%{http_code} %{time_total}' "$@")
  # curl waits for a body after "-X HEAD"; --head is the correct form.
  if [ "$method" = HEAD ]; then args+=(--head); else args+=(-X "$method"); fi
  [ -n "$data" ] && args+=(-H 'Content-Type: application/json' -d "$data")
  local out code secs
  out=$(curl "${args[@]}" "$BASE_URL$path"); code=${out%% *}; secs=${out##* }
  local result=FAIL; [ "$code" = "$expect" ] && result=PASS
  [ "$result" = PASS ] && pass=$((pass+1)) || fail=$((fail+1))
  printf '%-4s %-7s %-34s expected=%-3s actual=%-3s %6.3fs  %s\n' \
    "$result" "$method" "$path" "$expect" "$code" "$secs" "$label"
}

echo "== smoke test started $(date -u +%FT%TZ)"
check "health, first request (may be a cold start)"           200 GET  /health
check "health again (warm)"                                    200 GET  /health
check "health accepts HEAD"                                    200 HEAD /health
check "health rejects POST"                                    405 POST /health '{}'
check "list quotes"                                            200 GET  /api/quotes
check "list quotes, page 1 size 2"                             200 GET  '/api/quotes?page=1&size=2'
check "pagination: size over 100"                              400 GET  '/api/quotes?size=101'
check "pagination: page 0"                                     400 GET  '/api/quotes?page=0'
check "pagination: size 0"                                     400 GET  '/api/quotes?size=0'
check "quote that does not exist"                              404 GET  /api/quotes/999999
check "quote id not an integer (route constraint)"             404 GET  /api/quotes/abc
check "collection that does not exist"                         404 GET  /api/collections/999999
check "create quote without a token"                           401 POST /api/quotes '{"author":"smoke","text":"smoke"}'
check "create quote with a malformed bearer token"             401 POST /api/quotes '{"author":"smoke","text":"smoke"}' -H 'Authorization: Bearer not-a-real-token'
check "delete quote without a token"                           401 DELETE /api/quotes/1
check "create collection without a token"                      401 POST /api/collections '{"name":"smoke"}'
check "add collection item without a token"                    401 POST /api/collections/1/items '{"quoteId":1}'
check "remove collection item without a token"                 401 DELETE /api/collections/1/items/1
check "login: empty body fails validation"                     400 POST /api/auth/login '{}'
check "login: unknown account"                                 401 POST /api/auth/login '{"email":"smoke-nonexistent@invalid.example","password":"placeholder-not-a-real-password"}'
check "refresh: empty body fails validation"                   400 POST /api/auth/refresh '{}'
check "refresh: invalid token"                                 401 POST /api/auth/refresh '{"refresh_token":"not-a-real-token"}'
check "logout: empty body fails validation"                    400 POST /api/auth/logout '{}'
check "logout: unknown token (idempotent, documented 204)"     204 POST /api/auth/logout '{"refresh_token":"not-a-real-token"}'
check "unknown route"                                          404 GET  /api/does-not-exist
echo "== finished $(date -u +%FT%TZ): PASS=$pass FAIL=$fail"
[ "$fail" -eq 0 ]
