"""Inspect Radiance's signed orbital buffers. All values are game RGB."""
from pathlib import Path
import sys
import numpy as np

def read(path):
    with path.open('rb') as f:
        if f.readline().strip()!=b'PF':
            raise ValueError(path)
        w,h=map(int,f.readline().split())
        if float(f.readline())!=-1:
            raise ValueError(path)
        return np.fromfile(f,dtype='<f4').reshape(h,w,3)[::-1]

def inspect(folder):
    images={p.stem:read(p) for p in sorted(folder.glob('*.pfm'))}
    ref=images['far-ldr']
    hdr=images['far-hdr']
    print((folder/'scene.txt').read_text().splitlines()[0])
    # Compare displayed chroma while keeping raw negative values for diagnosis.
    def redness(a):
        r,g,b=np.clip(a,0,1).transpose(2,0,1)
        return r-(g+b)*.5
    mask=(redness(hdr)-redness(ref)>.18)&(ref.max(axis=2)>.12)
    print('Pixels with increased red dominance',mask.sum())
    if not mask.any():
        mask=np.ones(ref.shape[:2],dtype=bool)
    for name,image in images.items():
        rgb=image[mask]
        print(name,'median',np.round(np.nanmedian(rgb,axis=0),4),
              'negative', (rgb<-.001).sum(axis=0),'nonfinite',(~np.isfinite(rgb)).sum(axis=0),
              'above white',(rgb>1).sum(axis=0),
              'red excess',round(float(np.nanmedian((redness(image)-redness(ref))[mask])),4))

if __name__=='__main__':
    root=Path.home()/'.local/share/Steam/steamapps/common/FlightOfNova/BepInEx/RadianceCaptures'
    inspect(Path(sys.argv[1]) if len(sys.argv)>1 else max(root.iterdir()))
