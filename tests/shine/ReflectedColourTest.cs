#if REFLECTED_COLOUR_TEST
using System;
using Radiance;
using UnityEngine;

class ReflectedColourTest
{
    static void Main()
    {
        Color ground=new Color(1,.656f,.229f);
        for (int phase=0;phase<=180;phase++) {
            float knot=ReflectedColour.PhaseIndex((float)Math.Cos(phase*Math.PI/180));
            for (int i=-1;i<=10;i++) {
                Color last=ground;
                for (int km=0;km<=110;km++) {
                    var c=ReflectedColour.N31(ground,km*1000,knot,i/10f);
                    if (Math.Abs(ReflectedColour.Luminance(c)-ReflectedColour.Luminance(ground))>1e-6 ||
                        Math.Abs(c.b-last.b)>.02 || c.a!=1 || c.r<=0 || c.g<=0 || c.b<=0)
                        throw new Exception("Unexpected hue or brightness");
                    last=c;
                }
            }
        }
        Color mean=ReflectedColour.N31(ground,185000,0);
        Color rim=ReflectedColour.N31(ground,185000,0,0);
        Color crescent=ReflectedColour.N31(ground,185000,3);
        if (mean.r<=mean.b || rim.b<=rim.r || crescent.b<=crescent.r)
            throw new Exception("Disk, limb or phase mismatch");
        Console.WriteLine("Orbital RGB {0:F3} {1:F3} {2:F3}",mean.r,mean.g,mean.b);
    }
}
#endif
