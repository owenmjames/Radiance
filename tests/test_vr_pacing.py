import contextlib
import csv
import io
from pathlib import Path
import tempfile
import unittest

from tools.vr_pacing import report


class PacingTest(unittest.TestCase):
    def run_report(self, rows):
        out = io.StringIO()
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "pacing.csv"
            with path.open("w", newline="") as stream:
                writer = csv.DictWriter(stream, rows[0].keys())
                writer.writeheader()
                writer.writerows(rows)
            with contextlib.redirect_stdout(out):
                report(path)
        return out.getvalue()

    def test_legacy_and_peaks(self):
        old = dict(utc="2026-12-28T12:34:56.1234567Z", event="sample", focused=True,
                   paused=False, seconds=5, stereo=435, panel=0, combined=0,
                   exterior=0, slot=1, submittedPerSec=87, p95GapMs=11.5,
                   skippedDesktop=435, repeatPanel=0)
        self.assertIn("median 87.0 fps", self.run_report([old]))
        row = dict(old, gaps16=3, gaps22=2, gaps33=1, gaps16GC=1, maxGapMs=38,
                   peakOffsetMs=4000, peakSlot=1, peakPanel=False, peakRepeat=False,
                   peakGC=1, peakPreXRMs=29, peakStartXRMs=3, peakDrawMs=5,
                   peakMeshMs=0, peakPriorQueueMs=1, peakPriorEndMs=7,
                   peakUpdateMs=21, peakDesktopMs=2, peakInstrumentMs=0)
        report_text = self.run_report([row, dict(row, event="F5", maxGapMs=45, peakSlot=4),
                                       dict(row, focused=False, maxGapMs=90)])
        self.assertIn("cockpit (1 windows)", report_text)
        self.assertIn("3/2/1 (1", report_text)
        self.assertIn("55.123", report_text)
        self.assertIn("Update=21.00", report_text)
        self.assertLess(report_text.index("gap=45.00"), report_text.index("gap=38.00"))
        self.assertNotIn("gap=90.00", report_text)
