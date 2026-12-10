"""Fails unless a merged Cobertura report shows at least the minimum production line coverage.

Usage: python3 check_coverage.py <merged-cobertura.xml> <minimum-percent> <assembly>

The report is ReportGenerator's merge of the per-project coverlet reports. It must contain
only the given production assembly, with at least one coverable line. The totals on the
<coverage> element are not trusted alone: they must be non-negative integers and must equal
the counts recomputed from the distinct (file, line) entries, so a line covered by several
test projects is counted once. The comparison is exact (no floating-point rounding).
"""
import sys
import xml.etree.ElementTree as ET
from decimal import ROUND_DOWN, Decimal, InvalidOperation


def read_counter(element, name):
    """Returns the attribute as a non-negative int, or raises ValueError."""
    value = element.get(name)
    if value is None or not value.isdigit():
        raise ValueError(f"{name}={value!r} is not a non-negative integer")
    return int(value)


def check(path, minimum, assembly):
    """Returns an error message, or None when the coverage is acceptable."""
    try:
        root = ET.parse(path).getroot()
    except FileNotFoundError:
        return "the report is missing"
    except ET.ParseError as error:
        return f"the report is not valid XML ({error})"
    if root.tag != "coverage":
        return f"the root element is <{root.tag}>, not <coverage>"

    try:
        covered = read_counter(root, "lines-covered")
        valid = read_counter(root, "lines-valid")
    except ValueError as error:
        return f"invalid counter: {error}"

    packages = [package.get("name") for package in root.iter("package")]
    if packages != [assembly]:
        return f"expected only the {assembly} assembly, found {packages or 'none'}"

    hits = {}
    for cls in root.iter("class"):
        for line in cls.findall("./lines/line"):
            key = (cls.get("filename"), line.get("number"))
            try:
                hits[key] = max(hits.get(key, 0), read_counter(line, "hits"))
            except ValueError as error:
                return f"invalid line entry in {key[0]}: {error}"
    counted_valid = len(hits)
    counted_covered = sum(1 for count in hits.values() if count > 0)

    if valid == 0 or counted_valid == 0:
        return f"no coverable {assembly} lines were measured"
    if (covered, valid) != (counted_covered, counted_valid):
        return (f"inconsistent totals: lines-covered={covered} lines-valid={valid}, "
                f"but the line entries give {counted_covered} of {counted_valid}")

    # Rounded down for display only, so the message never shows more than was measured.
    percent = (Decimal(covered) * 100 / Decimal(valid)).quantize(Decimal("0.01"), ROUND_DOWN)
    print(f"{assembly} line coverage: {percent}% ({covered} of {valid} lines); minimum {minimum}%.")
    if Decimal(covered) * 100 < minimum * Decimal(valid):
        return f"line coverage {percent}% is below the minimum of {minimum}%"
    return None


def main(args):
    if len(args) != 3:
        print("::error::Usage: check_coverage.py <merged-cobertura.xml> <minimum-percent> <assembly>")
        return 1
    path, minimum_text, assembly = args
    try:
        minimum = Decimal(minimum_text)
    except InvalidOperation:
        minimum = None
    if minimum is None or not minimum.is_finite() or not 0 <= minimum <= 100:
        print(f"::error::The minimum must be a number from 0 to 100, not {minimum_text!r}.")
        return 1

    error = check(path, minimum, assembly)
    if error is not None:
        print(f"::error::{path}: {error}.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
