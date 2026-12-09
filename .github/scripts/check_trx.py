"""Fails unless every given TRX report exists, has tests, and every test ran and passed.

Usage: python3 check_trx.py <report.trx> [<report.trx> ...]

dotnet test exits with success when a filter or a discovery problem leaves zero tests
(the report then says total="0"), and when a test is skipped (a skipped xUnit test shows
as total="2" executed="1", with notExecuted="0"). So the counters are checked here:
total > 0 and executed == passed == total. No test counts are hard-coded.
"""
import sys
import xml.etree.ElementTree as ET

NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def check(path):
    """Returns an error message, or None when the report is acceptable."""
    try:
        counters = ET.parse(path).find(".//t:Counters", NAMESPACE)
    except FileNotFoundError:
        return "the report is missing"
    except ET.ParseError as error:
        return f"the report is not valid XML ({error})"
    if counters is None:
        return "the report has no Counters element"

    total, executed, passed = (int(counters.get(name, "0")) for name in ("total", "executed", "passed"))
    print(f"{path}: total={total} executed={executed} passed={passed}")
    if total == 0:
        return "no tests ran"
    if executed != total:
        return f"{total - executed} test(s) did not run (skipped or not executed)"
    if passed != total:
        return f"{total - passed} test(s) did not pass"
    return None


def main(paths):
    if not paths:
        print("::error::No TRX report given.")
        return 1

    failures = [(path, error) for path in paths if (error := check(path)) is not None]
    for path, error in failures:
        print(f"::error::{path}: {error}.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
