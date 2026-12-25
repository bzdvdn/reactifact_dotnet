#!/usr/bin/env python3
"""Fail when aggregate Cobertura coverage is below the configured thresholds."""

from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def coverage_files(target: Path) -> list[Path]:
    if target.is_file():
        return [target]
    if not target.exists():
        return []
    return sorted(target.rglob("coverage.cobertura.xml"))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", default="TestResults",
                        help="coverage.cobertura.xml file or directory to search")
    parser.add_argument("--min-line", type=float, default=75.0,
                        help="minimum line coverage percent (default 75)")
    parser.add_argument("--min-branch", type=float, default=60.0,
                        help="minimum branch coverage percent (default 60)")
    args = parser.parse_args()

    files = coverage_files(Path(args.path))
    if not files:
        print(f"error: no coverage.cobertura.xml found under {args.path}", file=sys.stderr)
        return 1

    lines_covered = lines_valid = branches_covered = branches_valid = 0
    for path in files:
        root = ET.parse(path).getroot()
        lines_covered += int(root.attrib.get("lines-covered", 0))
        lines_valid += int(root.attrib.get("lines-valid", 0))
        branches_covered += int(root.attrib.get("branches-covered", 0))
        branches_valid += int(root.attrib.get("branches-valid", 0))

    line_rate = (100.0 * lines_covered / lines_valid) if lines_valid else 0.0
    branch_rate = (100.0 * branches_covered / branches_valid) if branches_valid else 0.0
    print(f"coverage files: {len(files)}")
    print(f"line coverage:   {line_rate:.2f}% ({lines_covered}/{lines_valid}) "
          f"threshold {args.min_line:.2f}%")
    print(f"branch coverage: {branch_rate:.2f}% ({branches_covered}/{branches_valid}) "
          f"threshold {args.min_branch:.2f}%")

    ok = line_rate >= args.min_line and branch_rate >= args.min_branch
    if not ok:
        print("coverage threshold failed", file=sys.stderr)
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
