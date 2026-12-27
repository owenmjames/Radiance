using System;
using UnityEngine;

namespace Radiance
{
    internal static class ReflectedColour
    {
        internal static float Luminance(Color c) => .2126f*c.r+.7152f*c.g+.0722f*c.b;

        // tools/n31_colour.py, fixed-exposure orbital survey. Each row starts
        // with the integrated disk, then annuli from limb to centre in steps
        // of 0.2 in outgoing cosine. Phase knots 0, 45, 90, 125 degrees.
        private static readonly Color[,] Profile = {
            {new Color(1.247f,.933f,.933f),new Color(.971f,.996f,1.124f),new Color(1.071f,.967f,1.120f),new Color(1.196f,.940f,1.016f),new Color(1.267f,.928f,.925f),new Color(1.310f,.924f,.844f)},
            {new Color(1.257f,.930f,.934f),new Color(1.018f,.984f,1.100f),new Color(1.175f,.947f,1.009f),new Color(1.240f,.933f,.957f),new Color(1.276f,.926f,.916f),new Color(1.303f,.921f,.890f)},
            {new Color(1.199f,.937f,1.034f),new Color(1.025f,.982f,1.101f),new Color(1.166f,.946f,1.050f),new Color(1.231f,.931f,1.009f),new Color(1.255f,.925f,.990f),new Color(1.273f,.913f,1.061f)},
            // The central annulus is in shadow in the crescent captures.
            {new Color(.972f,.982f,1.263f),new Color(.974f,.995f,1.122f),new Color(.997f,.981f,1.197f),new Color(.982f,.969f,1.364f),new Color(.973f,.974f,1.332f),new Color(.973f,.974f,1.332f)}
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
