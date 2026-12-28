"""Compare CockpitVR timing CSVs using complete, focused steady-view windows."""
import csv
import sys
from pathlib import Path
from statistics import median


def report(path):
    groups = {"cockpit": [], "orbit panel": []}
    with path.open(encoding="utf-8-sig") as stream:
        for row in csv.DictReader(stream):
            if (row["event"] != "sample" or row["focused"] != "True"
                    or row["paused"] != "False" or float(row["seconds"]) < 4.9):
                continue
            stereo = int(row["stereo"])
            if not stereo:
                continue
            if row["slot"] == "1" and int(row["panel"]) == 0:
                groups["cockpit"].append(row)
            elif row["slot"] == "4" and int(row["exterior"]) == stereo:
                groups["orbit panel"].append(row)
    print(path.name)
    for name, rows in groups.items():
        if not rows:
            continue
        fps = [float(r["submittedPerSec"]) for r in rows]
        gaps = [float(r["p95GapMs"]) for r in rows]
        skipped = sum(int(r["skippedDesktop"]) for r in rows)
        repeated = sum(int(r["repeatPanel"]) for r in rows)
        print(f"  {name} ({len(rows)} windows)  median {median(fps):.1f} fps, "
              f"low {min(fps):.1f} fps, median/worst window p95 gap "
              f"{median(gaps):.2f}/{max(gaps):.2f} ms, "
              f"{skipped} desktop skips, {repeated} panel repeats")


if __name__ == "__main__":
    if not sys.argv[1:]:
        sys.exit("Usage: python3 tools/vr_pacing.py OpenXR*.csv")
    for filename in sys.argv[1:]:
        report(Path(filename))
