"""Measure equal-exposure N31 captures. See SCIENCE.md for the camera setup."""
import sys
from pathlib import Path
import numpy as np
from PIL import Image

def measure(directory):
    y,x=np.ogrid[-720:720,-1280:1280]
    rho=np.hypot(y+.5,x+.5)/334
    # Perspective projection of the 6300 km sphere at 20400 km.
    k=(6300/20400)**2
    mu=np.sqrt(np.maximum(0,1-rho**2/(1-k+k*rho**2)))
    weights=(1+k/(1-k)*rho**2)**-1.5  # solid angle per pixel
    for group in [('full',),('p45a','p45b'),('east','west'),('p125a','p125b')]:
        frames=[]
        for name in group:
            with Image.open(directory/(name+'.png')) as im:
                assert im.size==(2560,1440)
                c=np.asarray(im.convert('RGB'),dtype=float)/255
            frames.append(np.where(c<=.04045,c/12.92,((c+.055)/1.055)**2.4))
        rgb=np.mean(frames,axis=0)
        print(group[0],end=' ')
        for lo,hi in [(0,1),(0,.2),(.2,.4),(.4,.6),(.6,.8),(.8,1)]:
            mask=(rho<1)&(mu>=lo)&(mu<hi)
            avg=np.average(rgb[mask],axis=0,weights=weights[mask])
            # Convert the mean back to Unity Gamma material space.
            g=np.where(avg<=.0031308,12.92*avg,1.055*avg**(1/2.4)-.055)
            print(' '.join('%.3f'%v for v in g/(g@[.2126,.7152,.0722])),end=' | ')
        print()

if __name__=='__main__':
    measure(Path(sys.argv[1]))
