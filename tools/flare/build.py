"""Build the offline optics preview from the shader and both surface LUT rows."""
import json
import math
from pathlib import Path
import struct
import sys

here = Path(__file__).resolve().parent
repo = here.parents[1]
shader = (repo / 'Shaders/SolarFlare.hlsl').read_text()
template = (here / 'preview.html.in').read_text()
rows = []
for body in ['N31', 'Telios']:
    with (repo / 'Bruneton' / (body + '.bin')).open('rb') as f:
        rows.extend(struct.unpack('<1024e', f.read(2048)))
# Angular radius at N31 for fixed bolometric irradiance and effective temperature.
ratio = math.sqrt(1361 / (5.670374419e-8 * 3350**4))
for token, value in [('/*SOLAR_FLARE*/', shader), ('/*RATIO*/', str(ratio)),
                     ('/*SURFACE*/', json.dumps(rows, allow_nan=False))]:
    assert template.count(token) == 1
    template = template.replace(token, value)
Path(sys.argv[1] if len(sys.argv)>1 else 'flare-preview.html').write_text(template)
