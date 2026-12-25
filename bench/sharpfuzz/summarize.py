#!/usr/bin/env python3
"""Prints the table of the SharpFuzz comparison from the results of compare.sh (bench/sharpfuzz/results)."""
import json, re, statistics, sys
from pathlib import Path

results = Path(sys.argv[1] if len(sys.argv) > 1 else Path(__file__).parent / "results")
fuzzers = ["sharpfuzz", "dotnetfuzz"]
names = {"sharpfuzz": "SharpFuzz", "dotnetfuzz": "dotnet fuzz"}

def runs(fuzzer, target):
    folder = results / fuzzer / target
    return sorted(folder.iterdir(), key=lambda p: int(p.name)) if folder.exists() else []

def found(fuzzer, run):
    log = (run / "fuzz.log").read_text(errors="replace")
    if fuzzer == "sharpfuzz":
        match = re.search(r"EXECUTIONS: (\d+)", log)
        return int(match[1]) if match and "Planted bug" in log else None
    crashes = list((run / "crashes").glob("*.txt"))
    if not any("Planted bug" in c.read_text(errors="replace") for c in crashes):
        return None
    return json.loads((run / "fuzzer-stats.json").read_text())["executions"]

def fmt(n):
    return "∞" if n is None else f"{n / 1000:.1f}k" if n >= 10_000 else f"{n:,}"

targets = sorted({p.name for f in fuzzers for p in (results / f).iterdir()})
print("| Target | " + " | ".join(names[f] for f in fuzzers) + " |")
print("| --- | " + " | ".join("---:" for _ in fuzzers) + " |")
for target in targets:
    cells = []
    for f in fuzzers:
        values = [found(f, r) for r in runs(f, target)]
        hits = sorted(v for v in values if v is not None)
        median = statistics.median([v if v is not None else float("inf") for v in values])
        cells.append(f"{len(hits)}/{len(values)}, {fmt(None if median == float('inf') else int(median))}")
    print(f"| {target} | " + " | ".join(cells) + " |")
