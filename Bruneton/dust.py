"""Pack N31's slant dust optical depth into transmittance alpha (model km)."""
from math import sqrt, exp, pi
from pathlib import Path
from struct import pack_into, unpack_from

R, TOP = 6360., 6460.
H = sqrt(TOP**2 - R**2)
SCALE = 3.5
EXTINCTION = .011  # per km at reference level, vertical optical depth .0385


def column(r, p, length, steps=512):
    # Midpoints along a spherical chord. p is signed distance from tangent.
    ds = length / steps
    return EXTINCTION * ds * sum(
        exp(-max(0., sqrt(r*r + s*(s+2*p)) - R) / SCALE)
        for s in ((i+.5)*ds for i in range(steps)))


def pack(path):
    data = bytearray(path.read_bytes())
    if len(data) != 8519680:
        raise ValueError("Unexpected Bruneton table size")
    for y in range(64):
        rho = H*y/63
        r = sqrt(R*R + rho*rho)
        for x in range(256):
            d = TOP-r + (rho+H-(TOP-r))*x/255
            p = ((TOP-r)*(TOP+r)-d*d)/(2*d) if d else r
            pack_into('<e', data, (y*256+x)*8+6, column(r,p,d))
    def read(x,y):
        return unpack_from('<e', data, (y*256+x)*8+6)[0]
    assert abs(read(0,0)-EXTINCTION*SCALE) < .0001
    assert read(0,63)==0
    assert abs(read(255,63)-EXTINCTION*sqrt(2*pi*R*SCALE)) < .005
    assert read(255,63)==2*read(255,0)
    path.write_bytes(data)


if __name__ == '__main__':
    pack(Path(__file__).with_name('N31.bin'))
