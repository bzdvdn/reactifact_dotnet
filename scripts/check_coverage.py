#!/usr/bin/env python3
"""Fail when aggregate or per-package Cobertura coverage is below thresholds."""

from __future__ import annotations

import argparse
import json
import os
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path


def coverage_files(target: Path) -> list[Path]:
    if target.is_file():
        return [target]
    if not target.exists():
        return []
    return sorted(target.rglob("coverage.cobertura.xml"))


def parse_branch(condition: str | None) -> tuple[int, int]:
    if not condition or "(" not in condition or ")" not in condition:
        return 0, 0
    part = condition.split("(", 1)[1].split(")", 1)[0]
    if "/" not in part:
        return 0, 0
    covered, total = part.split("/", 1)
    try:
        return int(covered), int(total)
    except ValueError:
        return 0, 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", default="TestResults",
                        help="coverage.cobertura.xml file or directory to search")
    parser.add_argument("--min-line", type=float, default=75.0,
                        help="minimum aggregate line coverage percent (default 75)")
    parser.add_argument("--min-branch", type=float, default=60.0,
                        help="minimum aggregate branch coverage percent (default 60)")
    parser.add_argument("--min-package-line", type=float, default=0.0,
                        help="minimum per-package line coverage percent (0 disables)")
    parser.add_argument("--min-package-branch", type=float, default=0.0,
                        help="minimum per-package branch coverage percent (0 disables)")
    parser.add_argument("--postgres-min-line", type=float, default=None,
                        help="override package line threshold for PostgreSQL packages")
    parser.add_argument("--postgres-min-branch", type=float, default=None,
                        help="override package branch threshold for PostgreSQL packages")
    parser.add_argument("--ratchet", default=None,
                        help="optional JSON coverage baseline; enforces max(floor, baseline) per package/aggregate")
    args = parser.parse_args()
    ratchet = None
    if args.ratchet:
        try:
            ratchet = json.loads(Path(args.ratchet).read_text(encoding="utf-8"))
        except (OSError, ValueError) as exc:
            print(f"error: cannot read coverage ratchet {args.ratchet}: {exc}", file=sys.stderr)
            return 1

    min_line = args.min_line
    min_branch = args.min_branch
    if ratchet:
        aggregate = ratchet.get("aggregate", {})
        min_line = max(min_line, float(aggregate.get("line", 0)))
        min_branch = max(min_branch, float(aggregate.get("branch", 0)))

    files = coverage_files(Path(args.path))
    if not files:
        print(f"error: no coverage.cobertura.xml found under {args.path}", file=sys.stderr)
        return 1

    lines_covered = lines_valid = branches_covered = branches_valid = 0
    # package -> (filename, line number) -> (hit, branch covered, branch total)
    # Taking max hits/branch coverage across files avoids double counting when
    # multiple test projects emit coverage for the same referenced assembly.
    package_lines: dict[str, dict[tuple[str, str], tuple[int, int, int]]] = defaultdict(dict)
    for path in files:
        root = ET.parse(path).getroot()
        lines_covered += int(root.attrib.get("lines-covered", 0))
        lines_valid += int(root.attrib.get("lines-valid", 0))
        branches_covered += int(root.attrib.get("branches-covered", 0))
        branches_valid += int(root.attrib.get("branches-valid", 0))
        for package in root.findall("packages/package"):
            package_name = package.attrib.get("name", "")
            merged = package_lines[package_name]
            for cls in package.findall("classes/class"):
                filename = cls.attrib.get("filename", "")
                for line in cls.findall("lines/line"):
                    key = (filename, line.attrib.get("number", ""))
                    hit = 1 if int(line.attrib.get("hits", "0")) > 0 else 0
                    branch_cov, branch_total = parse_branch(line.attrib.get("condition-coverage"))
                    old_hit, old_cov, old_total = merged.get(key, (0, 0, 0))
                    merged[key] = (
                        max(hit, old_hit),
                        max(branch_cov, old_cov),
                        max(branch_total, old_total),
                    )

    line_rate = (100.0 * lines_covered / lines_valid) if lines_valid else 0.0
    branch_rate = (100.0 * branches_covered / branches_valid) if branches_valid else 0.0
    print(f"coverage files: {len(files)}")
    print(f"line coverage:   {line_rate:.2f}% ({lines_covered}/{lines_valid}) "
          f"threshold {min_line:.2f}%")
    print(f"branch coverage: {branch_rate:.2f}% ({branches_covered}/{branches_valid}) "
          f"threshold {min_branch:.2f}%")

    ok = line_rate >= min_line and branch_rate >= min_branch
    ratchet_packages = ratchet.get("packages", {}) if ratchet else {}
    if args.min_package_line > 0 or args.min_package_branch > 0 or ratchet_packages:
        postgres_dsn_set = bool(os.environ.get("REACTIFACT_TEST_POSTGRES"))
        print("per-package coverage:")
        failures: list[str] = []
        for name in sorted(package_lines):
            entries = package_lines[name].values()
            pkg_lines = len(entries)
            pkg_line_cov = sum(1 for hit, _, _ in entries if hit)
            pkg_branch_valid = sum(total for _, _, total in entries)
            pkg_branch_cov = sum(covered for _, covered, _ in entries)
            pkg_line_rate = (100.0 * pkg_line_cov / pkg_lines) if pkg_lines else 0.0
            pkg_branch_rate = (
                100.0 * pkg_branch_cov / pkg_branch_valid if pkg_branch_valid else 0.0
            )
            is_postgres = name in ("Reactifact.Postgres", "Reactifact.Knowledge.Postgres")
            line_threshold = (
                args.postgres_min_line
                if is_postgres and args.postgres_min_line is not None
                else args.min_package_line
            )
            branch_threshold = (
                args.postgres_min_branch
                if is_postgres and args.postgres_min_branch is not None
                else args.min_package_branch
            )
            baseline = ratchet_packages.get(name)
            if baseline:
                line_threshold = max(line_threshold, float(baseline.get("line", 0)))
                branch_threshold = max(branch_threshold, float(baseline.get("branch", 0)))
            status = "ok"
            if is_postgres and not postgres_dsn_set:
                status = "skipped (REACTIFACT_TEST_POSTGRES not set)"
            else:
                if line_threshold > 0 and pkg_line_rate < line_threshold:
                    status = "FAIL"
                    failures.append(f"{name} line {pkg_line_rate:.2f}% < {line_threshold:.2f}%")
                if branch_threshold > 0 and pkg_branch_rate < branch_threshold:
                    status = "FAIL"
                    failures.append(
                        f"{name} branch {pkg_branch_rate:.2f}% < {branch_threshold:.2f}%"
                    )
            print(f"  {name:45} L {pkg_line_rate:6.2f}% ({pkg_line_cov}/{pkg_lines})  "
                  f"B {pkg_branch_rate:6.2f}% ({pkg_branch_cov}/{pkg_branch_valid})  {status}")
        if failures:
            for failure in failures:
                print(f"package coverage threshold failed: {failure}", file=sys.stderr)
            ok = False

    if not ok:
        print("coverage threshold failed", file=sys.stderr)
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
