"""Fails unless the TRX report shows at least one test and every test ran and passed.

dotnet test exits with success when a filter or a discovery problem leaves zero tests,
so CI checks the counters itself. Usage: python3 check_trx.py <report.trx>
"""
import sys
import xml.etree.ElementTree as ET

NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

counters = ET.parse(sys.argv[1]).find(".//t:Counters", NAMESPACE).attrib
total, executed, passed = (int(counters[name]) for name in ("total", "executed", "passed"))
print(f"{sys.argv[1]}: total={total} executed={executed} passed={passed}")

if total == 0 or executed != total or passed != total:
    print("::error::Every test must run and pass, and at least one test must exist.")
    sys.exit(1)
