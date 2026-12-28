"""Generate an offline visual study using the local Flight of Nova map files."""
import json
import sys
from pathlib import Path

root = Path(sys.argv[1]) if len(sys.argv)>1 else Path.home()/'.local/share/Steam/steamapps/common/FlightOfNova/FlightOfNova_Data/StreamingAssets'
out = Path(sys.argv[2]) if len(sys.argv)>2 else Path('outposts.html')

def read(path):
    # Read the embedded JSON string without deserializing the binary wrapper.
    raw = path.read_bytes()
    return json.JSONDecoder().raw_decode(raw[raw.index(b'{'):].decode('utf8','replace'))[0]

career = {(v['planet'],v['outpostIndex']):v['polarCoords'] for v in
          read(root/'OutpostCoordsLocationsDat_0.pso')['outpostCoords']}
worlds = []
for name,body,file,radius,start in [('N31',0,330,6300,'BRUME LARSEN'),('Telios',4,346,2703.1,'KAPELOOS'),('Ashir',5,399,1800,'DORF ALPHA')]:
    maps = []
    seen = set()
    for m in read(root/f'MapSurfaceData_{file}')['mapSurfaceDataStruct']:
        if not m['mapName'] or m['mapType'] or m['thisMapDoNotHaveOutposts'] or m['mapPlanet']!=body:
            continue
        sites = []
        for idx,pos,kind in zip(m['outposts'],m['outpostsMapLocalPosXZ'],m['outpostType'],strict=True):
            if idx<0 or idx in seen or (pos['x']==pos['y']==0 and not kind):
                continue
            seen.add(idx)
            c=career.get((body,idx))
            if not c or abs(c['x']/1000-radius)>50:
                c=None
            sites.append([idx,-pos['x']/1000,-pos['y']/1000,kind,c])
        if sites:
            maps.append(dict(name=m['mapName'],center=m['mapPolarCoords'],sites=sites))
    maps.sort(key=lambda a:a['name']!=start)
    assert maps and maps[0]['name']==start
    print(name,len(maps),len(seen))
    worlds.append(dict(name=name,r=radius,maps=maps))
if out.suffix=='.dat':
    # Local build resource. Never ship synthetic offsets in the live renderer.
    import struct
    with out.open('wb') as stream:
        for world,code in zip(worlds,(b'N31',b'TOS',b'ASH'),strict=True):
            for region in world['maps']:
                for idx,_,_,_,point in region['sites']:
                    if not point or not (-180<=point['y']<=180 and -90<=point['z']<=90):
                        raise ValueError(f"Invalid coordinates for {code} outpost {idx}")
                    stream.write(struct.pack('<3sfff',code,point['x'],point['y'],point['z']))
    sys.exit(0)

template=Path(__file__).with_name('preview.html.in').read_text()
out.write_text(template.replace('/*DATA*/',json.dumps(worlds,allow_nan=False).replace('<',r'\u003c')))

if len(sys.argv)>3:
    import shutil
    shutil.copyfile(sys.argv[3],out.with_name('reference.png'))
    study=Path(__file__).with_name('crescent.html.in').read_text()
    out.with_name('crescent.html').write_text(study.replace('/*ASH*/',json.dumps(worlds[2]).replace('<',r'\u003c')).replace('PREVIEW_FILE',out.name))
