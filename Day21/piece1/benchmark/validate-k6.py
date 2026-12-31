"""Validates one k6 run (summary JSON + text) and prints the figures the report uses.

Exit code 0 only if both files exist and are non-empty, the JSON parses, at least one request
was made, every k6 check passed and no request failed. A figure k6 did not report prints as n/a.
Usage: validate-k6.py <summary.json> <summary.txt> <perf|count|stampede>
"""
import json
import os
import sys


def main() -> int:
    json_path, text_path, mode = sys.argv[1:4]
    for path in (json_path, text_path):
        if not os.path.isfile(path) or os.path.getsize(path) == 0:
            print(f"INVALID: {path} is missing or empty", file=sys.stderr)
            return 1
    try:
        with open(json_path, encoding="utf-8") as handle:
            metrics = json.load(handle)["metrics"]
        requests = metrics["http_reqs"]
        checks = metrics["checks"]
    except (ValueError, KeyError) as error:
        print(f"INVALID: {json_path} is not a usable k6 summary ({error!r})", file=sys.stderr)
        return 1

    duration = metrics.get("http_req_duration", {})
    failed = metrics.get("http_req_failed", {})

    def ms(key: str) -> str:
        value = duration.get(key)
        return f"{value:.2f} ms" if isinstance(value, (int, float)) else "n/a"

    print(f"requests={requests['count']} throughput={requests['rate']:.0f}/s")
    print(f"latency p50={ms('med')} p95={ms('p(95)')} p99={ms('p(99)')} max={ms('max')}")
    # k6's http_req_failed is a Rate of "request failed": its "passes" are the failed requests.
    print(f"checks passed={checks['passes']} failed={checks['fails']}; failed requests={failed.get('passes', 'n/a')}")

    if requests["count"] <= 0:
        print("INVALID: no requests were made", file=sys.stderr)
        return 1
    if checks["fails"] != 0 or checks["passes"] <= 0:
        print("INVALID: k6 checks failed", file=sys.stderr)
        return 1
    if isinstance(failed.get("passes"), int) and failed["passes"] != 0:
        print("INVALID: some requests failed", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
