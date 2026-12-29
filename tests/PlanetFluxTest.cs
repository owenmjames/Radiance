#if PLANET_FLUX_TEST
using System;
using Radiance;
class PlanetFluxTest
{
    static void Check(double a,double b)
    {
        if(!(Math.Abs(a-b)<1e-6)) throw new Exception(a+" vs "+b);
    }
    static void Main()
    {
        const double d=StellarDisk.ReferenceDistance;
        double radius=StellarDisk.Radius(3350);
        Check(2*Math.Asin(radius/d)*180/Math.PI,1.58197641);
        Check(StellarDisk.BakedAngularRadius,.0138053485);
        foreach(var air in AtmosphereProfile.All)
            Check(air.ToConstantBuffer()[9], StellarDisk.BakedAngularRadius);
        Check(StellarDisk.Sigma*Math.Pow(3350,4)*Math.Pow(radius/d,2),1361);
        Check(StellarDisk.Radius(0),0);
        Check(PlanetFlux.Signal(1,d,100,1,100,1),2.0/3);
        Check(PlanetFlux.Signal(0,d,100,1,100,1),2/(3*Math.PI));
        Check(PlanetFlux.Signal(-1,d,100,1,100,1),0);
        Check(PlanetFlux.Signal(1,2*d,100,1,100,1),1.0/6);
        Check(PlanetFlux.Signal(1,d,200,1,100,1),1.0/6);
        Check(PlanetFlux.Signal(1,d,100,1,100,.5),16.0/3);
        Check(PlanetFlux.Visible(1,2,0),0);
        Check(PlanetFlux.Visible(2,1,0),.75);
        Check(PlanetFlux.Visible(1,1,2),1);
        Check(PlanetFlux.Visible(1,1,1),1.0/3+Math.Sqrt(3)/(2*Math.PI));
        float[] taps=new float[20];
        for(double s=.55;s<=1.73;s+=.01)
        for(int i=0;i<=100;i++) {
            int n=2*(int)Math.Ceiling(4*s+1);
            PlanetFlux.Weights(taps,n,i*.01,s);
            double sum=0,centroid=0;
            for(int j=0;j<n;j++) {
                sum+=taps[j]; centroid+=(j-n/2+.5)*taps[j];
            }
            Check(sum,1);
            if(Math.Abs(centroid-i*.01)>.011)throw new Exception("Centroid jitter");
        }
        Console.WriteLine("Planet flux and subpixel sweep passed");
    }
}
#endif
