using System;

namespace Radiance
{
    internal static class PlanetFlux
    {
        // Irradiance from a Lambert sphere divided by the reference stellar
        // irradiance and the solid angle of one pixel. Multiply by diffuse
        // reflectance per channel. All distances use the same unit.
        internal static double Signal(double cosine,double starDistance,double observerDistance,
            double radius,double focal,double forward)
        {
            double c=Math.Max(-1,Math.Min(1,cosine));
            double phase=(Math.Sqrt(1-c*c)+Math.Acos(-c)*c)/Math.PI;
            double angular=radius/observerDistance;
            double dilution=StellarDisk.ReferenceDistance/starDistance;
            return (2.0/3)*Math.Max(0,phase)*dilution*dilution*angular*angular*
                focal*focal/(forward*forward*forward);
        }

        // Visible fraction of a uniform disk behind a nearer disk. Angular
        // units, independent of how much their optical footprints overlap.
        internal static double Visible(double r,double front,double separation)
        {
            if(separation>=r+front)return 1;
            if(separation<=Math.Abs(r-front))return front>=r?0:1-front*front/(r*r);
            double x=(separation*separation+r*r-front*front)/(2*separation);
            double y=Math.Sqrt(Math.Max(0,r*r-x*x));
            double area=r*r*Math.Atan2(y,x)+front*front*Math.Atan2(y,separation-x)-separation*y;
            return Math.Max(0,Math.Min(1,1-area/(Math.PI*r*r)));
        }

        // Separably normalized Gaussian. Sum over the footprint stays constant
        // during subpixel motion. Clip to the viewport only AFTER normalization.
        internal static void Weights(float[] taps,int n,double fraction,double sigma)
        {
            double sum=0;
            for(int i=0;i<n;i++) {
                double x=(i-n/2+.5-fraction)/sigma;
                sum+=taps[i]=(float)Math.Exp(-.5*x*x);
            }
            for(int i=0;i<n;i++) taps[i]/=(float)sum;
        }
    }
}
