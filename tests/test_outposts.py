"""Check the local build resource against the interactive study."""
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
ASSETS = Path.home()/'.local/share/Steam/steamapps/common/FlightOfNova/FlightOfNova_Data/StreamingAssets'


@unittest.skipUnless(ASSETS.is_dir(), 'requires local Flight of Nova maps')
class OutpostTest(unittest.TestCase):
    def test_catalog(self):
        with tempfile.TemporaryDirectory() as work:
            binary, html = (Path(work)/name for name in ('lights.dat', 'preview.html'))
            for output in (binary, html):
                subprocess.run([sys.executable, ROOT/'tools/outposts/build.py', ASSETS, output],
                               check=True, capture_output=True)
            data = html.read_text().split('const worlds=', 1)[1]
            worlds = json.JSONDecoder().raw_decode(data)[0]
            records = list(struct.iter_unpack('<3sfff', binary.read_bytes()))
            self.assertEqual(len(records), len(set(records)))

            raw = (ASSETS/'OutpostCoordsLocationsDat_0.pso').read_bytes()
            career = json.JSONDecoder().raw_decode(raw[raw.index(b'{'):].decode('utf8', 'replace'))[0]['outpostCoords']
            expected_all = []
            for body, radius, code in ((0, 6300, b'N31'), (4, 2703.1, b'TOS'), (5, 1800, b'ASH')):
                seen = set()
                for entry in sorted((e for e in career if e['planet'] == body), key=lambda e: e['outpostIndex']):
                    idx = entry['outpostIndex']
                    p = entry['polarCoords']
                    if idx in seen or not p or p['x'] < 1000 or abs(p['x']/1000 - radius) > 50:
                        continue
                    seen.add(idx)
                    expected_all.append((code, p['x'], p['y'], p['z']))

            self.assertTrue(expected_all)
            self.assertEqual(len(records), len(expected_all))
            for actual, target in zip(records, expected_all):
                self.assertEqual(actual[0], target[0])
                for a, b in zip(actual[1:], target[1:]):
                    self.assertAlmostEqual(a, b, delta=1e-5)

            record_map = {(c, round(x, 3), round(y, 4), round(z, 4)) for c, x, y, z in records}
            for world in worlds:
                code = {'N31': b'N31', 'Ashir': b'ASH', 'Telios': b'TOS'}[world['name']]
                for region in world['maps']:
                    for site in region['sites']:
                        p = site[4]
                        if p:
                            self.assertIn((code, round(p['x'], 3), round(p['y'], 4), round(p['z'], 4)), record_map)
