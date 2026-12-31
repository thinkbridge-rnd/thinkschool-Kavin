"""Sums a dotnet-counters CSV (1 s samples of Counter<long> rates) per counter name."""
import csv, sys, collections
totals = collections.OrderedDict()
with open(sys.argv[1], newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        name = row["Counter Name"].split(" (")[0].split(" Rate")[0]
        totals[name] = totals.get(name, 0) + float(row["Mean/Increment"])
for name in sorted(totals):
    print(f"  {name} = {totals[name]:.0f}")
