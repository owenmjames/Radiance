"""Verify the blend hypothesis on the original uncorrected N31 captures."""
from orbit import Path, read, np, sys
import re

def verify(folder):
    info=(folder/'scene.txt').read_text()
    line=next(s for s in info.splitlines() if s.startswith('solid SolidPlanet_FullScale '))
    assert 'block._Alpha=' not in line, 'Use an uncorrected capture'
    alpha=float(re.search(r' _Alpha=([^ ]+)',line).group(1))
    assert alpha>1
    hdr,bg,reference=[read(folder/(name+'.pfm')) for name in ('far-hdr','without-solid','far-ldr')]
    # Compare changed pixels without LDR highlight saturation. Other solid
    # bodies, if present, are also absent from the isolated background.
    mask=(np.max(np.abs(hdr-bg),axis=2)>.02)&(np.max(reference,axis=2)<.99)
    predicted=bg+(hdr-bg)/alpha
    err=np.abs(np.clip(predicted,0,1)-reference)[mask]
    fraction=(err.max(axis=1)<.01).mean()
    print(folder.name,alpha,mask.sum(),fraction)
    assert mask.sum()>10000 and fraction>.99

for arg in sys.argv[1:]: verify(Path(arg))
