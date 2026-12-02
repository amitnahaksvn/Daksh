#!/usr/bin/env python3
"""Fails when a source file's line coverage, read from coverlet's cobertura reports, is under a threshold.

usage: check_coverage.py <results-dir> <file-name-suffix> <min-percent>
"""
import glob
import sys
import xml.etree.ElementTree as ET

results, suffix, minimum = sys.argv[1], sys.argv[2], float(sys.argv[3])
hit, total = set(), set()
for report in glob.glob(f"{results}/**/coverage.cobertura.xml", recursive=True):
    for cls in ET.parse(report).getroot().iter("class"):
        if not cls.get("filename", "").endswith(suffix):
            continue
        for line in cls.iter("line"):
            key = (cls.get("filename"), line.get("number"))
            total.add(key)
            if int(line.get("hits", "0")) > 0:
                hit.add(key)
if not total:
    sys.exit(f"No coverage found for {suffix} under {results}")
pct = 100.0 * len(hit) / len(total)
print(f"{suffix}: {pct:.1f}% of {len(total)} lines (minimum {minimum}%)")
sys.exit(0 if pct >= minimum else 1)
