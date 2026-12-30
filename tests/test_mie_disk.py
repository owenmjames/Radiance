import math
import pathlib
import struct
import unittest

from tools.mie_phase import disk_average, solid_angle_integral, NOREN_RADIUS, SAMPLES


class DiskTests(unittest.TestCase):
    def test_spherical_cap(self):
        # The mean direction of a uniform cap projects onto its axis
        # with length (1+cos(radius))/2. A dipole tests every view angle.
        self.assertAlmostEqual(NOREN_RADIUS, 0.01380535, places=7)
        phase = [2 - 2*(i/1020)**2 for i in range(1021)]
        for radius in (0, NOREN_RADIUS, 0.3):
            for i, value in enumerate(disk_average(phase, radius)):
                mu = 1 - 2*(i/(SAMPLES-1))**2
                expected = 1 + mu*(1 + math.cos(radius))/2
                self.assertAlmostEqual(value, expected, delta=5e-7)

    def test_shipped_tables(self):
        root = pathlib.Path(__file__).resolve().parents[1] / "Bruneton"
        for name in ("N31", "Telios"):
            data = (root / (name + "Mie.bin")).read_bytes()
            self.assertEqual(len(data), 256 * 16)
            r, g, b, a = zip(*struct.iter_unpack("<4f", data))
            self.assertFalse(any(a))
            for channel in (r, g, b):
                self.assertTrue(all(math.isfinite(v) and v > 0 for v in channel))
                self.assertAlmostEqual(solid_angle_integral(channel), 1, places=7)
                self.assertEqual(max(channel), channel[0])
