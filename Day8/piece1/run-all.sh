#!/usr/bin/env bash
# Day 8 Piece 1 - runs every script in order against the existing thinkschool-sql container
# (SQL Server 2022) and saves the evidence. Safe to re-run: it only rebuilds objects inside d8_piece1.
# The sa password is read INSIDE the container from its own environment; it is never printed or stored.
#
# Usage (Git Bash / WSL, from this folder):   MSYS_NO_PATHCONV=1 ./run-all.sh
set -euo pipefail
cd "$(dirname "$0")"
export MSYS_NO_PATHCONV=1                       # stop Git Bash rewriting /opt/... and /dev/stdin

CONTAINER="${CONTAINER:-thinkschool-sql}"
EV=evidence
PL=$EV/plans
mkdir -p "$PL"

# sq <sqlcmd args...>  - reads the script from stdin. -y 0 = do not truncate the plan XML.
sq() {
  docker exec -i "$CONTAINER" bash -c \
    '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -y 0 -b "$@"' _ "$@" -i /dev/stdin
}

# keep <statsfile>  - writes the measurement lines of a sqlcmd run (stdin) to <statsfile>; result rows are dropped.
keep() {
  # Keeps: section markers, index-state rows, fingerprints, the "Table ..." I/O line of the measured
  # query and the "CPU time/elapsed time" line right after it (the execution-time line).
  tr -d '\r' | awk '
    /^(=== |[0-9]+[ 	]+(HEAP|CLUSTERED|NONCLUSTERED)|Q[0-9][ 	]|Rows_)/ { print; next }
    /^Table / { print; want = 1; next }
    want && /CPU time/ { print; want = 0 }
  ' > "$1" || true
}

# measure <script> <statsfile> <plan-name>... [-- sqlcmd args]
# Runs the script, writes the statistics lines to <statsfile> and each actual plan (one per
# <ShowPlanXML> line, in order) to evidence/plans/<plan-name>.sqlplan.
measure() {
  local script=$1 stats=$2; shift 2
  local names=() args=()
  while [ $# -gt 0 ] && [ "$1" != "--" ]; do names+=("$1"); shift; done
  [ "${1:-}" = "--" ] && shift
  args=("$@")
  local out; out=$(sq -d d8_piece1 "${args[@]}" < "$script")
  printf '%s\n' "$out" | keep "$stats"
  local i=0
  while IFS= read -r line; do
    printf '%s\n' "${line%$'\r'}" > "$PL/${names[$i]}.sqlplan"; i=$((i+1))
  done < <(printf '%s\n' "$out" | grep '^<ShowPlanXML' || true)
  [ "$i" -eq "${#names[@]}" ] || { echo "ERROR: $script produced $i plans, expected ${#names[@]}" >&2; exit 1; }
}

echo "[0] environment"
docker exec "$CONTAINER" bash -c 'echo "image: $(cat /etc/os-release | grep PRETTY_NAME)"' > $EV/00-environment.txt
echo 'SELECT @@VERSION AS Version; SELECT name, compatibility_level, recovery_model_desc FROM sys.databases WHERE name = N'"'"'d8_piece1'"'"';' \
  | sq 2>/dev/null >> $EV/00-environment.txt || true

echo "[1] create heap table";   sq < 01-create-table.sql   | tr -d '\r' > $EV/01-create-table.txt
echo "[2] generate 100,000 rows"; sq < 02-generate-data.sql | tr -d '\r' > $EV/02-generate-data.txt

echo "[3] heap baseline (Q1,Q2,Q3)"
measure 03-baseline-measurements.sql $EV/03-baseline-measurements.txt \
  baseline-q1-heap baseline-q2-heap baseline-q3-heap

for step in 1 2 3; do
  echo "[4/5] step $step: measure BEFORE, create index, measure AFTER"
  measure 05-indexed-measurements.sql $EV/step$step-before.txt step$step-q$step-before -- -v Step=$step
  sq -v Step=$step < 04-create-indexes.sql | tr -d '\r' > $EV/step$step-create-index.txt
  measure 05-indexed-measurements.sql $EV/step$step-after.txt  step$step-q$step-after  -- -v Step=$step
done

echo "[7] diagnostics (key lookup / scan explanations)"
measure 07-diagnostics.sql $EV/07-diagnostics.txt diag1-covered-author diag2-popular-author diag3-one-year-range

echo "[8] read-gap and typed-date checks (diagnostic)"
measure 08-read-gap-and-typed-dates-check.sql $EV/08-read-gap-and-typed-dates-check.txt   gap-a1-q2-default gap-a2-q3-default typed-b1-q3-cast typed-b2-q3-parameters

sq < 09-index-shape.sql | tr -d '\r' > $EV/09-index-shape.txt

echo "[6] write-side overhead"
sq < 06-write-performance.sql | tr -d '\r' > $EV/06-write-performance.txt

echo "[summary] plan operators and result fingerprints"
{
  for f in "$PL"/*.sqlplan; do
    echo "## $(basename "$f" .sqlplan)"
    echo "operators : $(grep -o 'PhysicalOp="[^"]*"' "$f" | sed 's/PhysicalOp=//; s/"//g' | tr '\n' ' ')"
    echo "indexes   : $(grep -o 'Index="[^"]*"' "$f" | sort -u | sed 's/Index=//; s/"//g' | tr '\n' ' ')"
    echo "actualRows: $(grep -o 'ActualRows="[0-9]*"' "$f" | sed 's/ActualRows=//; s/"//g' | tr '\n' ' ')"
    echo
  done
} > $EV/plan-summary.txt
{
  echo "Result fingerprints (Q, Rows_, Chk, SumId) per stage - identical per query = identical results"
  for f in $EV/03-baseline-measurements.txt $EV/step*-before.txt $EV/step*-after.txt; do
    grep -E '^Q[0-9]\s' "$f" | sed "s|^|$(basename "$f"): |"
  done
} > $EV/result-fingerprints.txt
# generated text files: drop trailing blanks so `git diff --check` stays clean
for f in $EV/00-environment.txt $EV/plan-summary.txt; do sed -i 's/[[:space:]]*$//' "$f"; done
sed -i '${/^$/d;}' $EV/plan-summary.txt
echo "done - evidence in $EV/"
