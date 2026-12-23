#!/usr/bin/env python3
"""Flaky-test detection.

CI runs the full suite, then re-runs ONLY the tests that failed.
A test that fails in run 1 and passes in run 2 is flaky by definition
(same code, same commit, different result).

Usage: flaky-report.py <first.trx> <rerun.trx>
Prints a markdown report; exit 0 always (reporting must not fail CI).
Tag confirmed flaky tests with [Trait("Category","Flaky")] + issue link;
they move to the non-blocking flaky job until fixed.
"""
import sys
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def results(path):
    out = {}
    try:
        root = ET.parse(path).getroot()
    except Exception:
        return out
    for r in root.iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult"):
        out[r.get("testName")] = r.get("outcome")
    return out


def main():
    first, rerun = results(sys.argv[1]), results(sys.argv[2]) if len(sys.argv) > 2 else {}
    failed = sorted(n for n, o in first.items() if o == "Failed")
    flaky = [n for n in failed if rerun.get(n) == "Passed"]
    real = [n for n in failed if n not in flaky]
    print("## Test failure analysis\n")
    if not failed:
        print("No failures. No flaky tests detected in this run.")
        return
    if flaky:
        print(f"### ⚠️ Flaky tests ({len(flaky)}) — failed, then passed on re-run of the same commit\n")
        for n in flaky:
            print(f"- `{n}` — tag `[Trait(\"Category\", \"Flaky\")]` with an issue link, fix or quarantine")
        print()
    if real:
        print(f"### ❌ Consistent failures ({len(real)})\n")
        for n in real:
            print(f"- `{n}`")


if __name__ == "__main__":
    main()
