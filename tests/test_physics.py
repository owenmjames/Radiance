"""Independent checks on the shipped optical tables and offline disk sampler."""
from pathlib import Path
import math
import unittest

import numpy as np

from tools import compute_n31_profile as profile

TABLES = Path(__file__).resolve().parents[1] / "Bruneton"


class OpticalTables(unittest.TestCase):
    def test_reference_spectrum(self):
        def power(wavelength):
            return wavelength**-5 / math.expm1(1.438776877e7 / (wavelength * 3350))
        for nm, ratio in [(440, .433), (680, 1.542)]:
            self.assertAlmostEqual(power(nm) / power(550), ratio, delta=.0005)

    def test_transmission(self):
        # Beer-Lambert, independent of the LUT's numerical integration.
        nm = np.array([680., 550., 440.])
        ozone = np.array([1.209e-25, 3.5e-25, 1.582e-26])
        for world, density, tau, exponent, du in [
                ("N31", 1., .09, -.1361, 300), ("Telios", .0252, .045, -.1741, 0)]:
            with self.subTest(world=world):
                raw = np.fromfile(TABLES / (world + ".bin"), dtype="<f2")
                self.assertEqual(raw.size, (256 * 64 + 256 * 128 * 32) * 4)
                self.assertTrue(np.isfinite(raw).all())
                tr = raw[:256 * 64 * 4].reshape(64, 256, 4)[:, :, :3].astype(float)
                self.assertTrue(((0 <= tr) & (tr <= 1)).all())
                depth = (1.24062e-6 * (nm / 1000)**-4 * density * 8000
                         + tau * (nm / 550)**-exponent + du * 2.687e20 * ozone)
                np.testing.assert_allclose(tr[0, 0], np.exp(-depth), atol=.0006)
                # A complete grazing chord has twice the half-chord depth.
                np.testing.assert_allclose(tr[-1, -1], tr[0, -1]**2, atol=.00025)
                sky = np.fromfile(TABLES / (world + "Sky.bin"), dtype="<f2").reshape(16, 64, 4)
                self.assertTrue(np.isfinite(sky).all())
                self.assertTrue((sky[0, 0, :3] == 0).all())
                self.assertTrue((sky[0, 32, :3] > sky[0, 30, :3]).all())

    def test_finite_star_bakes(self):
        # Solar-limb-sensitive single-Mie samples (r, mu, nu, mu_s).
        # Reference samples from the mineral dust bake at 3350 K.
        for world, index, reference in [
                ("N31", (1, 127, 6, 13), .00410461),
                ("Telios", (24, 127, 7, 5), .266846)]:
            data = np.memmap(TABLES / (world + ".bin"), mode="r", dtype="<f2",
                             offset=256 * 64 * 8, shape=(32, 128, 8, 32, 4))
            self.assertAlmostEqual(float(data[index + (3,)]), reference,
                                   delta=reference * .01, msg=world)

    def test_n31_twilight(self):
        _, _, sky = profile.load_tables(TABLES)
        for altitude in (0, 2.4, 5):
            mu = np.sin(np.deg2rad([-18, -12, -6, -3, 0, 6]))
            light = profile.bilerp2d(sky, .5 + .5 * mu, np.full_like(mu, altitude / 100))
            self.assertTrue((np.diff(light[:, :3], axis=0) > 0).all())
            self.assertTrue((light[0, :3] < 1e-6).all())

    def test_scattering_texel_centres(self):
        # Encode x/y indices to expose a reversed view axis or a slice bleed.
        y, x = np.mgrid[0:128, 0:256]
        data = np.broadcast_to(np.stack([x, y], axis=-1), (32, 128, 256, 2))
        def sample(view, sun, nu):
            return profile.scattering_top(data, view, sun, np.array(nu))
        np.testing.assert_allclose(sample(-1., 1., -1.), [31, 63], atol=1e-7)
        np.testing.assert_allclose(sample(-1., -.5, 1.), [224, 63], atol=1e-7)
        np.testing.assert_allclose(sample(-profile.H / profile.T, 1., 0.), [143, 0], atol=1e-5)

    def test_disk_and_limb(self):
        for _, rings in profile.compute_profile(TABLES):
            colours = np.asarray(rings)
            self.assertTrue((colours > 0).all())
            np.testing.assert_allclose(colours @ [.2126, .7152, .0722], 1., atol=1e-7)
            self.assertGreater(colours[1, 2] / colours[1, 0], colours[0, 2] / colours[0, 0])
