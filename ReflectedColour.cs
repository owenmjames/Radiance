using System;
using UnityEngine;

namespace Radiance
{
    internal static class ReflectedColour
    {
        internal static float Luminance(Color c) => .2126f*c.r+.7152f*c.g+.0722f*c.b;

        // Frozen pre-0.52.12 profile from tools/compute_n31_profile.py.
        // Compare the corrected offline sampler to captures before updating.
        // Integrated from M3.2V 3350 K
        // Bruneton/N31.bin + N31Sky.bin (albedo=(0.345, 0.156, 0.072),
        // star=(1.542, 1.000, 0.433)). Each row starts with the integrated
        // disk, then annuli from limb to centre in steps of 0.2 in outgoing
        // cosine. Phase knots 0, 45, 90, 125 degrees.
        private static readonly Color[,] Profile = {
            {new Color(1.339f,.929f,.707f),new Color(1.235f,.949f,.814f),new Color(1.246f,.948f,.789f),new Color(1.284f,.941f,.753f),new Color(1.318f,.934f,.723f),new Color(1.397f,.917f,.653f)},
            {new Color(1.366f,.922f,.691f),new Color(1.323f,.930f,.741f),new Color(1.347f,.926f,.707f),new Color(1.384f,.918f,.680f),new Color(1.384f,.918f,.680f),new Color(1.354f,.925f,.697f)},
            {new Color(1.355f,.924f,.703f),new Color(1.339f,.927f,.721f),new Color(1.349f,.926f,.700f),new Color(1.365f,.923f,.692f),new Color(1.359f,.924f,.699f),new Color(1.346f,.926f,.719f)},
            {new Color(1.321f,.932f,.724f),new Color(1.267f,.946f,.745f),new Color(1.322f,.933f,.713f),new Color(1.343f,.927f,.711f),new Color(1.338f,.928f,.721f),new Color(1.299f,.938f,.737f)}
        };

        internal static float PhaseIndex(float cosine)
        {
            float degrees=(float)(Math.Acos(Math.Max(-1,Math.Min(1,cosine)))*180/Math.PI);
            return degrees<90 ? degrees/45 : Math.Min(3,2+(degrees-90)/35);
        }

        // Measured sunlit surface hues in Gamma space (max=1), replacing the
        // game's inert vb ambientGroundColorDay table which stores the same
        // saturated amber (1.000, 0.66, 0.23) placeholder for N31, ASH and TOS.
        // N31 and TOS measured under un-adapted M3.2V 3350 K sunlight (wb=0.0;
        // TOS inverted from SgtSky-hidden wb=0.5 terrain [1.000,0.801,0.619],
        // fixing the cyan-blue belly bounce on Telios under wb=0.5).
        // ASH pending M3.2V re-measurement.
        private static readonly Color N31Ground = new Color(1.000f, 0.702f, 0.493f, 1f);
        private static readonly Color AshirGround = new Color(1.000f, 0.804f, 0.557f, 1f);
        private static readonly Color TeliosGround = new Color(1.000f, 0.718f, 0.429f, 1f);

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
