#if REFLECTED_CAP_TEST
using System;
using Radiance;
class ReflectedCapTest
{
    static void Main()
    {
        foreach (float radius in new[] { 2703100f, 6300000f, 1800000f })
        {
            double previous = 1;
            for (int h = -1000; h <= 1500; ++h)
            {
                float sine = ReflectedCap.SinRadius(radius, radius+h, true);
                double fraction = 1 - Math.Sqrt(1 - (double)sine*sine);
                if (!(fraction > .95 && fraction <= previous && previous-fraction < .002)
                    || (h <= 0 && fraction != 1))
                    throw new Exception("Discontinuous ground cap at " + h);
                previous = fraction;
            }
            if (ReflectedCap.SinRadius(radius,0,true)!=0 ||
                ReflectedCap.SinRadius(radius,radius-131,false)!=0 ||
                ReflectedCap.SinRadius(radius,2*radius,true)!=.5f ||
                ReflectedCap.SinRadius(radius,2*radius,false)!=.5f)
                throw new Exception("Unexpected overlap or orbital coverage");
            Console.WriteLine("Passed altitude sweep for radius " + radius);
        }
    }
}
#endif
