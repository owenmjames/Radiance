"""Linear-light test of the compositing order, independent of any engine."""
from math import exp, isclose

def radiance(planet, optical_depth, airlight):
    # airlight is the already integrated light scattered toward the eye.
    return tuple(p*exp(-d)+a for p,d,a in zip(planet,optical_depth,airlight))

def display(scene, ev):
    # Deliberately simple finite-white shoulder, unit white at input 4.
    def shoulder(x):
        return min(1.0, x*(1+x/16)/(1+x))
    return tuple(shoulder(x*2**ev) for x in scene)

def run():
    depth=(.8,.95,1.15)
    haze=(.08,.14,.25)
    def planet(v):return (v,v,v)
    def sample(v):return radiance(planet(v),depth,haze)
    assert radiance(planet(2),planet(0),planet(0)) == planet(2)
    assert radiance(planet(0),depth,haze)==haze
    assert all(isclose(x,y) for x,y in zip(radiance(planet(1),planet(100),haze),haze))
    assert sample(min(1,2))==sample(min(1,16))
    assert all(hi>lo for hi,lo in zip(sample(16),sample(2)))
    assert display(sample(16),0)==planet(1)
    assert max(display(sample(16),-2))<1
    assert all(hi>lo for hi,lo in zip(display(sample(16),-2),display(sample(2),-2)))
    print('Input | pre-clipped then haze | HDR then haze | HDR display at -2 EV | HDR display at 0 EV')
    for v in (.25,1,2,4,8,16):
        fmt=lambda a:' '.join('%.3f'%x for x in a)
        print(v,fmt(sample(min(1,v))),fmt(sample(v)),fmt(display(sample(v),-2)),fmt(display(sample(v),0)),sep=' | ')
if __name__=='__main__':run()
