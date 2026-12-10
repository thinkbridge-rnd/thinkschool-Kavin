#!/usr/bin/env bash
# Copies each test project's Cobertura report to TestResults/coverage/<project>.cobertura.xml,
# so every report keeps its project's name in the artifacts and in the coverage gate.
#
# Usage: collect_coverage.sh <project-name> [<project-name> ...]
#
# Each project's tests run with --results-directory TestResults/<project>. coverlet writes
# TestResults/<project>/<guid>/coverage.cobertura.xml. The TRX logger keeps a second copy as
# a test attachment, deeper (<user>_<machine>_<time>/In/<machine>/), which the pattern below
# does not match. Fails unless each project has exactly one report.
set -euo pipefail
shopt -s nullglob

if [ "$#" -eq 0 ]; then
  echo "::error::No test project given."
  exit 1
fi

mkdir -p TestResults/coverage
status=0
for name in "$@"; do
  reports=(TestResults/"$name"/*/coverage.cobertura.xml)
  if [ "${#reports[@]}" -ne 1 ]; then
    echo "::error::$name: expected 1 coverage report, found ${#reports[@]}."
    status=1
    continue
  fi
  cp "${reports[0]}" "TestResults/coverage/$name.cobertura.xml"
  echo "$name: ${reports[0]}"
done
exit $status
