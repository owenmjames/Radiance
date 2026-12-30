using System;

namespace Radiance
{
    // Immutable physical/optical definition for a world rendered by the shared
    // Bruneton atmospheric scattering pipeline. Adding a new planet requires:
    //   1. A matching Profile entry in Bruneton/generate.cpp -> generate <name>
    //   2. One entry in AtmosphereProfile.All below
    //   3. Listing its .bin/.Sky.bin files in Radiance.csproj
    internal sealed class AtmosphereProfile
    {
        public readonly string Code;
        public readonly string DisplayName;
        public readonly string LutFile;
        public readonly string SkyFile;
        public readonly float BottomKm;
        public readonly float TopKm;
        public readonly float MieG;
        public readonly string MiePhaseFile;
        public readonly float ExtrapG;
        public readonly float ExtrapB;
        public readonly float AirglowScale;
        public readonly float NightScatterScale;
        public readonly bool HasClouds;
        public readonly bool LinearSkyProbe;
        public readonly float SkyFillScale;
        public readonly float OrbitFadeKm;
        public readonly float LegacyMinKm;
        public readonly float GlobeMaxOffsetKm;

        public float ShellKm => TopKm - BottomKm;
        public float H2 => (TopKm - BottomKm) * (TopKm + BottomKm);

        public AtmosphereProfile(
            string code, string displayName, string lutFile, string skyFile,
            float bottomKm, float topKm, float mieG, float extrapG, float extrapB,
            float airglowScale, float nightScatterScale, bool hasClouds, bool linearSkyProbe,
            float skyFillScale, float orbitFadeKm, float legacyMinKm, float globeMaxOffsetKm,
            string miePhaseFile = null)
        {
            Code = code;
            DisplayName = displayName;
            LutFile = lutFile;
            SkyFile = skyFile;
            BottomKm = bottomKm;
            TopKm = topKm;
            MieG = mieG;
            MiePhaseFile = miePhaseFile;
            ExtrapG = extrapG;
            ExtrapB = extrapB;
            AirglowScale = airglowScale;
            NightScatterScale = nightScatterScale;
            HasClouds = hasClouds;
            LinearSkyProbe = linearSkyProbe;
            SkyFillScale = skyFillScale;
            OrbitFadeKm = orbitFadeKm;
            LegacyMinKm = legacyMinKm;
            GlobeMaxOffsetKm = globeMaxOffsetKm;
        }

        // 12-float cbuffer layout matching BodyAtmo : register(b2) in Shaders/Bloom.hlsl.
        public float[] ToConstantBuffer(bool hasMiePhaseLut = false, float nightScatterFactor = 1f) => new float[]
        {
            BottomKm, TopKm, ShellKm, H2,
            MieG, ExtrapG, ExtrapB, AirglowScale,
            NightScatterScale * nightScatterFactor, StellarDisk.BakedAngularRadius, hasMiePhaseLut ? 1f : 0f, 0f
        };

        // N31 Earth-analog N2/O2 desert world with Saharan-like mineral dust:
        //   exact Bohren-Huffman Lorenz-Mie phase LUT (N31Mie.bin,
        //   r_eff = 1.5 um, v_eff = 0.4, n = 1.52, k = 0.0050/0.0025/0.0010),
        //   H_dust = 3.5 km, tau_550 = 0.09, under M3.2V 3350 K NOREN_STAR.
        public static readonly AtmosphereProfile N31 = new AtmosphereProfile(
            code: "N31",
            displayName: "N31",
            lutFile: "N31.bin",
            skyFile: "N31Sky.bin",
            bottomKm: 6360f,
            topKm: 6460f,
            mieG: 0.7397f,
            extrapG: 0.396235f,
            extrapB: 0.144028f,
            airglowScale: 1f,
            nightScatterScale: 1f,
            hasClouds: true,
            linearSkyProbe: false,
            skyFillScale: 1f,
            orbitFadeKm: 150f,
            legacyMinKm: 110f,
            globeMaxOffsetKm: 14f,
            miePhaseFile: "N31Mie.bin");

        // Telios thin CO2/dust atmosphere matching TeliosAtmoFix rebalance:
        //   rho0 = 0.01993 kg/m^3, H = 8.0 km, zero ozone, dust tau_550 = 0.045,
        //   H_dust = 6.0 km, exact Bohren-Huffman Lorenz-Mie phase LUT (TeliosMie.bin,
        //   r_eff = 1.5 um, v_eff = 0.3, n = 1.52, k = 0.0025/0.0022/0.0020),
        //   under M3.2V 3350 K NOREN_STAR.
        //   Airglow disabled (thin CO2 world); night scatter scaled by density (~1/40).
        //   LinearSkyProbe=true avoids .gamma inflation in SphericalHarmonicsL2.
        //   SkyFillScale=0 avoids a visible 1500 m Mid/Far seam because Camera Mid
        //   receives ambientProbe while Camera Far uses Bloom.hlsl surfaceIllumination().
        public static readonly AtmosphereProfile Telios = new AtmosphereProfile(
            code: "TOS",
            displayName: "Telios",
            lutFile: "Telios.bin",
            skyFile: "TeliosSky.bin",
            bottomKm: 2703.1f,
            topKm: 2803.1f,
            mieG: 0.7415f,
            extrapG: 0.406517f,
            extrapB: 0.156297f,
            airglowScale: 0f,
            nightScatterScale: 0.025f,
            hasClouds: false,
            linearSkyProbe: true,
            skyFillScale: 0f,
            orbitFadeKm: 150f,
            legacyMinKm: 110f,
            globeMaxOffsetKm: 10f,
            miePhaseFile: "TeliosMie.bin");

        public static readonly AtmosphereProfile[] All = { N31, Telios };

        public static AtmosphereProfile Find(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            for (int i = 0; i < All.Length; i++)
                if (string.Equals(All[i].Code, code, StringComparison.Ordinal))
                    return All[i];
            return null;
        }
    }
}
