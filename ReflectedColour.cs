using System;
using UnityEngine;

namespace Radiance
{
    internal static class ReflectedColour
    {
        internal static float Luminance(Color c) => .2126f*c.r+.7152f*c.g+.0722f*c.b;

        // tools/n31_colour.py, fixed-exposure orbital survey (v5 mineral-dust
        // + warm NOREN_STAR LUT, scale=0.003931, bounce=off). Each row starts
        // with the integrated disk, then annuli from limb to centre in steps
        // of 0.2 in outgoing cosine. Phase knots 0, 45, 90, 125 degrees.
        private static readonly Color[,] Profile = {
            {new Color(1.316f,.919f,.872f),new Color(.958f,.993f,1.189f),new Color(1.104f,.958f,1.113f),new Color(1.289f,.921f,.936f),new Color(1.357f,.911f,.831f),new Color(1.395f,.909f,.743f)},
            {new Color(1.330f,.916f,.857f),new Color(1.044f,.974f,1.128f),new Color(1.228f,.935f,.971f),new Color(1.326f,.918f,.852f),new Color(1.358f,.912f,.813f),new Color(1.390f,.905f,.794f)},
            {new Color(1.267f,.922f,.981f),new Color(1.062f,.969f,1.126f),new Color(1.221f,.932f,1.018f),new Color(1.330f,.911f,.912f),new Color(1.343f,.909f,.894f),new Color(1.368f,.895f,.958f)},
            // The central annulus is in shadow in the crescent captures.
            {new Color(1.126f,.951f,1.112f),new Color(1.082f,.969f,1.068f),new Color(1.087f,.965f,1.091f),new Color(1.196f,.928f,1.131f),new Color(1.210f,.903f,1.339f),new Color(1.210f,.903f,1.339f)}
        };

        internal static float PhaseIndex(float cosine)
        {
            float degrees=(float)(Math.Acos(Math.Max(-1,Math.Min(1,cosine)))*180/Math.PI);
            return degrees<90 ? degrees/45 : Math.Min(3,2+(degrees-90)/35);
        }

        // Measured sunlit surface hues in Gamma space (max=1), replacing the
        // game's inert vb ambientGroundColorDay table which stores the same
        // saturated amber (1.000, 0.66, 0.23) placeholder for N31, ASH and TOS.
        // ASH and TOS measured on sunlit noon disks (50-2000 km); N31 measured
        // on sunlit low-altitude desert terrain (matching Profile[0,5] smoothly).
        private static readonly Color N31Ground = new Color(1.000f, 0.663f, 0.617f, 1f);
        private static readonly Color AshirGround = new Color(1.000f, 0.804f, 0.557f, 1f);
        private static readonly Color TeliosGround = new Color(1.000f, 0.928f, 0.709f, 1f);

        internal static Color BodyGround(string code, Color fallback)
        {
            switch (code)
            {
                case "N31": return N31Ground;
                case "ASH": return AshirGround;
                case "TOS": return TeliosGround;
                default: return fallback;
            }
        }

        private static Color Mix(Color a,Color b,float t) => a+(b-a)*t;

        internal static Color N31(Color ground,float altitudeMetres,float phaseIndex,float viewCosine=-1)
        {
            if (altitudeMetres<=0) return ground;
            int row=Math.Min(2,(int)phaseIndex);
            float ring=viewCosine<0 ? 0 : Math.Max(1,Math.Min(5,.5f+5*viewCosine));
            int col=Math.Min(4,(int)ring);
            Color a=Mix(Profile[row,col],Profile[row,col+1],ring-col);
            Color b=Mix(Profile[row+1,col],Profile[row+1,col+1],ring-col);
            Color air=Mix(a,b,phaseIndex-row);
            float t=Math.Min(1,altitudeMetres/100000);
            Color tint=Mix(ground,air*(Luminance(ground)/Luminance(air)),t*t*(3-2*t));
            tint.a=1;
            return tint;
        }
    }
}
