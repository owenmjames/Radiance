"""Compare CockpitVR CSVs and locate hitches without inferring GPU timings."""
import csv
import sys
from datetime import datetime, timedelta
from pathlib import Path
from statistics import median


def peak_summary(row):
    end = datetime.fromisoformat(row["utc"].replace("Z", "+00:00"))
    when = end - timedelta(seconds=float(row["seconds"]) - float(row["peakOffsetMs"]) / 1000)
    stages = ("PreXR", "StartXR", "Draw", "Mesh", "PriorQueue", "PriorEnd")
    times = " ".join(f"{s}={float(row['peak'+s+'Ms']):.2f}" for s in stages)
    if row.get("peakUpdateMs"):
        times += (f" Update={float(row['peakUpdateMs']):.2f}"
                  f" Desktop={float(row['peakDesktopMs']):.2f}"
                  f" Instruments={float(row['peakInstrumentMs']):.2f}")
    return (f"{when.astimezone().isoformat(timespec='milliseconds')} "
            f"gap={float(row['maxGapMs']):.2f} ms slot={row['peakSlot']} "
            f"panel={row['peakPanel']} repeat={row['peakRepeat']} "
            f"GC={row['peakGC']} {times}")


def report(path):
    groups = {"cockpit": [], "orbit panel": [], "cockpit + panel": []}
    peaks = []
    with path.open(encoding="utf-8-sig") as stream:
        for row in csv.DictReader(stream):
            if (row["focused"] != "True" or row["paused"] != "False"):
                continue
            # Include short transition windows among the peaks, never in the
            # steady comparisons. peakSlot describes the actual late submission.
            if row.get("maxGapMs") and float(row["maxGapMs"]) >= 1000 / 60:
                peaks.append(row)
            if row["event"] != "sample" or float(row["seconds"]) < 4.9:
                continue
            stereo = int(row["stereo"])
            if not stereo:
                continue
            if row["slot"] == "1" and int(row["panel"]) == 0:
                groups["cockpit"].append(row)
            elif row["slot"] == "4" and int(row["exterior"]) == stereo:
                groups["orbit panel"].append(row)
            elif row["slot"] == "1" and int(row["combined"]) == stereo == int(row["panel"]):
                groups["cockpit + panel"].append(row)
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
        if "gaps16" in rows[0]:
            counts = [sum(int(r[k]) for r in rows)
                      for k in ("gaps16", "gaps22", "gaps33", "gaps16GC")]
            print("    Gaps >=16.67/22.22/33.33 ms: {}/{}/{} ({} >=16.67 ms "
                  "overlapped a collection)".format(*counts))
    if peaks:
        print("  Longest intervals per window in local time. Mesh is part of Draw. "
              "PriorQueue and PriorEnd can overlap CPU work.")
        for row in sorted(peaks, key=lambda r: -float(r["maxGapMs"]))[:8]:
            print("   ", peak_summary(row))


if __name__ == "__main__":
    if not sys.argv[1:]:
        sys.exit("Usage: python3 tools/vr_pacing.py OpenXR*.csv")
    for filename in sys.argv[1:]:
        report(Path(filename))
