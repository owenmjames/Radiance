using System;

namespace Radiance
{
    internal static class StellarDisk
    {
        // Bolometric irradiance at N31's semimajor axis (metres, kelvin, watts).
        internal const double ReferenceDistance = 15.8602e9;
        internal const double ReferenceFlux = 1361;
        internal const double Sigma = 5.670374419e-8;
        internal static double Radius(double temperature) =>
            temperature>=1500 && temperature<=15000
                ? ReferenceDistance*Math.Sqrt(ReferenceFlux/Sigma)/(temperature*temperature) : 0;
    }
}
