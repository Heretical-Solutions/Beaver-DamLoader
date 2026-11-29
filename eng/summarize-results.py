#!/usr/bin/env python3
"""Summarize VSTest TRX files: totals and per-category counts.

Usage: eng/summarize-results.py [--label NAME <path-to.trx>]... 

A label is the category a run was filtered to, because the NUnit adapter does not
always write TestCategory into the TRX.
"""
import sys
import xml.etree.ElementTree as ElementTree
from collections import Counter
from pathlib import Path

NS = {
    "t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010",
}

# TRX outcome names mapped onto the words this project reports.
OUTCOMES = {
    "Passed": "passed",
    "Failed": "failed",
    "NotExecuted": "skipped",
    "Timeout": "failed",
    "Aborted": "failed",
    "Inconclusive": "skipped",
    "Error": "failed",
}


def categories_of(unit: ElementTree.Element, fallback: str) -> list:
    result = []

    # The NUnit adapter can carry a category either as a TestCategory entry or as a Trait.
    for category in unit.iterfind(".//t:TestCategory", NS):
        text = (category.get("value") or category.text or "").strip()

        if text:
            result.append(text)

    for trait in unit.iterfind(".//t:Traits/t:Trait/t:Value", NS):
        text = (trait.text or "").strip()

        if text and text not in result:
            result.append(text)

    return result or [fallback]


def summarize(path: Path, label: str = "(all)") -> int:
    tree = ElementTree.parse(path)

    counts: Counter = Counter()

    by_category: Counter = Counter()

    failures = []

    for unit in tree.getroot().iterfind(".//t:UnitTestResult", NS):
        outcome = unit.get("outcome") or "Unknown"

        bucket = OUTCOMES.get(outcome, "failed")

        counts[bucket] += 1

        name = unit.get("testName") or "?"

        for category in categories_of(unit, label):
            by_category[(category, bucket)] += 1

            if bucket != "passed":
                failures.append(f"{category}: {name} [{outcome}]")

    total = sum(counts.values())

    print(f"{path.name} [{label}]: total {total}, passed {counts['passed']}, "
          f"failed {counts['failed']}, skipped {counts['skipped']}")

    categories = sorted({key[0] for key in by_category})

    for category in categories:
        row = ", ".join(
            f"{bucket}={by_category[(category, bucket)]}"
            for bucket in ("passed", "failed", "skipped")
            if by_category[(category, bucket)]
        )

        print(f"  {category:14s} {row}")

    for failure in failures[:20]:
        print("  FAIL " + failure, file=sys.stderr)

    if len(failures) > 20:
        print(f"  ... {len(failures) - 20} more failures", file=sys.stderr)

    return 0 if counts["failed"] == 0 else 1


def main() -> int:
    if len(sys.argv) < 2:
        raise SystemExit("Usage: eng/summarize-results.py <path-to.trx> [...]")

    status = 0

    arguments = sys.argv[1:]

    pairs = []

    index = 0

    while index < len(arguments):
        if arguments[index] == "--label":
            label = arguments[index + 1]

            index += 2

            pairs.append((Path(arguments[index]), label))

            index += 1

            continue

        pairs.append((Path(arguments[index]), "(all)"))

        index += 1

    for path, label in pairs:
        if not path.is_file():
            print(f"missing TRX: {path}", file=sys.stderr)

            status = 1

            continue

        status |= summarize(path, label)

    return status


if __name__ == "__main__":
    sys.exit(main())
