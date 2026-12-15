#!/usr/bin/env bash
# Day 8 Piece 2 - runs 01..05 against the existing thinkschool-sql container (SQL Server 2022) and saves the evidence.
# Safe to re-run: it only rebuilds objects inside d8_piece2. The sa password is read INSIDE the container from its own
# environment variable; it is never printed, passed on the host command line, or stored.
#
# Usage (Git Bash / WSL, from this folder):   MSYS_NO_PATHCONV=1 ./run-all.sh
set -euo pipefail
cd "$(dirname "$0")"
export MSYS_NO_PATHCONV=1                       # stop Git Bash rewriting /opt/... and /dev/stdin

CONTAINER="${CONTAINER:-thinkschool-sql}"
EV=evidence
mkdir -p "$EV"

# sq <sqlcmd args...>  - reads the script from stdin. -y 0 = do not truncate the plan XML.
sq() {
  docker exec -i "$CONTAINER" bash -c \
    '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -y 0 -b "$@"' _ "$@" -i /dev/stdin
}

# run_measured <script> <label>: raw output (without the plan XML line) -> evidence/<label>-raw.txt,
# the actual plan (one <ShowPlanXML> line) -> evidence/<label>.sqlplan
run_measured() {
  local script=$1 label=$2 out
  out=$(sq -d d8_piece2 < "$script" | tr -d '\r')
  printf '%s\n' "$out" | grep -v '^<ShowPlanXML' > "$EV/$label-raw.txt"
  printf '%s\n' "$out" | grep '^<ShowPlanXML' > "$EV/$label.sqlplan"
  [ "$(wc -l < "$EV/$label.sqlplan")" -eq 1 ] || { echo "ERROR: expected exactly one actual plan in $script" >&2; exit 1; }
}

# stats <raw-file>: emits tagged lines PLAN/READS/CPU/ELA/ROWS parsed from STATISTICS IO/TIME output
stats() {
  awk '
    /^=== PLAN RUN/     { sec = "plan"; next }
    /^=== MEASURED RUN/ { sec = "meas"; next }
    /^=== Saved rows/   { sec = "saved"; next }
    /^Table .Quotes./   { match($0, /logical reads [0-9]+/); r = substr($0, RSTART + 14, RLENGTH - 14)
                          print (sec == "plan" ? "PLAN " : "READS ") r; want = 1; next }
    want && /CPU time/  { want = 0
                          if (sec == "meas") { match($0, /CPU time = [0-9]+/); print "CPU " substr($0, RSTART + 11, RLENGTH - 11)
                                               match($0, /elapsed time = [0-9]+/); print "ELA " substr($0, RSTART + 15, RLENGTH - 15) }
                          next }
    sec == "saved" && /^[0-9]+$/ && !rows { rows = $0; print "ROWS " $0 }
  ' "$1"
}
median() { sort -n | awk '{a[NR]=$1} END{print (NR%2)?a[(NR+1)/2]:(a[NR/2]+a[NR/2+1])/2}'; }

echo "[1] setup: database, 100,000 rows, CIX_Quotes_Id + IX_Quotes_Author"
sq < 01-setup.sql | tr -d '\r' > $EV/01-setup-raw.txt

echo "[2] BEFORE covering index"
run_measured 02-before-covering-index.sql before

echo "[3] create covering index"
sq < 03-create-covering-index.sql | tr -d '\r' > $EV/03-create-covering-index-raw.txt

echo "[4] AFTER covering index"
run_measured 04-after-covering-index.sql after

echo "[5] verify identical results"
sq < 05-verify-results.sql | tr -d '\r' > $EV/05-verify-results-raw.txt
grep -q IDENTICAL $EV/05-verify-results-raw.txt || { echo "ERROR: results differ" >&2; exit 1; }

# ---- plan facts (read from the saved actual plans, not typed by hand) ----
plan_facts() {
  local f=$1
  echo "operators         : $(grep -o 'PhysicalOp="[^"]*"' "$f" | sed 's/PhysicalOp=//; s/"//g' | tr '\n' ',' | sed 's/,$//; s/,/, /g')"
  echo "indexes used      : $(grep -o 'Index="[^"]*"' "$f" | sort -u | sed 's/Index=//; s/"//g' | tr '\n' ' ')"
  echo "key lookup (Lookup=\"1\") : $(grep -c 'Lookup="1"' "$f")"
  echo "actual rows       : $(grep -o 'ActualRows="[0-9]*"' "$f" | sed 's/ActualRows=//; s/"//g' | tr '\n' ' ')"
  echo "per-operator reads: $(grep -o 'ActualLogicalReads="[0-9]*"' "$f" | sed 's/ActualLogicalReads=//; s/"//g' | tr '\n' ' ')"
  echo "Id in plan output : $(grep -c 'Column="Id"' "$f") reference(s)"
  echo "prefetch          : $(grep -c 'WithUnorderedPrefetch="1"' "$f")"
}

tag() { grep "^$2 " <<< "$1" | cut -d' ' -f2; }   # tag "<stats output>" TAG -> values, one per line
B=$(stats $EV/before-raw.txt); A=$(stats $EV/after-raw.txt)
bplan=$(tag "$B" PLAN); breads=$(tag "$B" READS | paste -sd" " -); bcpu=$(tag "$B" CPU | median); bela=$(tag "$B" ELA | median); brows=$(tag "$B" ROWS)
aplan=$(tag "$A" PLAN); areads=$(tag "$A" READS | paste -sd" " -); acpu=$(tag "$A" CPU | median); aela=$(tag "$A" ELA | median); arows=$(tag "$A" ROWS)
median_us() { awk '/^MedianMicrosPerExecution / { print $2; exit }' "$1"; }
bus=$(median_us $EV/before-raw.txt)
aus=$(median_us $EV/after-raw.txt)
[ -n "$bus" ] && [ -n "$aus" ] || { echo "FAIL: timing section missing" >&2; exit 1; }
bm=$(tag "$B" READS | median); am=$(tag "$A" READS | median)

# ---- assessment checks: fail loudly instead of reporting something that did not happen ----
[ "$(grep -c 'Lookup="1"' $EV/before.sqlplan)" -ge 1 ]                        || { echo "FAIL: before plan has no Key Lookup" >&2; exit 1; }
grep -q 'Index="\[IX_Quotes_Author\]"' $EV/before.sqlplan                     || { echo "FAIL: before plan does not use IX_Quotes_Author" >&2; exit 1; }
[ "$(grep -c 'Lookup="1"' $EV/after.sqlplan)" -eq 0 ]                         || { echo "FAIL: after plan still has a Key Lookup" >&2; exit 1; }
grep -q 'Index="\[IX_Quotes_Author_Covering\]"' $EV/after.sqlplan             || { echo "FAIL: after plan does not use the covering index" >&2; exit 1; }
[ "$brows" = "$arows" ] && [ "$brows" = "102" ]                               || { echo "FAIL: row counts $brows/$arows" >&2; exit 1; }

{
  echo "Day 8 Piece 2 - summary generated by run-all.sh from the raw evidence files"
  echo
  echo "## BEFORE (CIX_Quotes_Id + IX_Quotes_Author)"; plan_facts $EV/before.sqlplan
  echo "plan-run logical reads : $bplan"
  echo "7 measured logical reads: $breads"
  echo "median CPU / elapsed ms : $bcpu / $bela   (STATISTICS TIME has 1 ms resolution)"
  echo "median elapsed per execution (7 rounds x 200, microseconds): $(printf '%.1f' "$bus")"
  echo "rows returned           : $brows"
  echo
  echo "## AFTER (+ IX_Quotes_Author_Covering)"; plan_facts $EV/after.sqlplan
  echo "plan-run logical reads : $aplan"
  echo "7 measured logical reads: $areads"
  echo "median CPU / elapsed ms : $acpu / $aela"
  echo "median elapsed per execution (7 rounds x 200, microseconds): $(printf '%.1f' "$aus")"
  echo "rows returned           : $arows"
  echo
  echo "## DELTA"
  awk -v b="$bm" -v a="$am" 'BEGIN { printf "logical reads: %d -> %d, absolute reduction %d, percentage reduction %.2f%%\n", b, a, b - a, 100 * (b - a) / b }'
  awk -v b="$bus" -v a="$aus" 'BEGIN { printf "median elapsed per execution: %.1f us -> %.1f us (%.1fx faster, %.1f%% less)\n", b, a, b / a, 100 * (b - a) / b }'
  echo "result comparison: $(grep -o 'IDENTICAL' $EV/05-verify-results-raw.txt | head -1) (see 05-verify-results-raw.txt)"
} > $EV/summary.txt
cat $EV/summary.txt
# generated text files: drop trailing blanks so `git diff --check` stays clean
sed -i 's/[[:space:]]*$//' $EV/*.txt
