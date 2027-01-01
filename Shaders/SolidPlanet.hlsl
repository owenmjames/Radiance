// Clean replacement for ProceduralPlanets/SolidPlanetGamma_III.
// Preserves the material property, constant buffer, and texture slot ABI
// so existing SolidPlanetMat_* assets bind without modification.
//
// Fixes relative to stock SolidPlanetGamma_III:
//   1. Paired with a ZWrite Off variant (Radiance/SolidPlanetFade) during
//      atmosphere-to-globe cross-fades so terrain depth stays real until opaque.
//   2. Removes the hardcoded _ColorAtmosphere lerp and (1 + 2 * fresnel) limb
//      blow-out that stayed 3x bright at exact N.V == 0 regardless of falloff.
//   3. Removes the fake pow(1 - (N.L)^2, 80) _ColorTwilight terminator band.
//   4. Gates specular strictly on geometric and shaded N.L > 0 so Phong glare
//      never leaks across the night side.
//   5. Guards pow/rsq against NaN and negative bases for FP16 HDR safety.

cbuffer Globals : register(b0) {
    float4 _Pad0;
    float4 _Pad1;
    int _TilingHeightBase;          // offset 32 (cb0[2].x)
    int _TilingHeightDetail;        // offset 36 (cb0[2].y)
    int _TilingBiome;               // offset 40 (cb0[2].z)
    int _TilingBiome1;              // offset 44 (cb0[2].w)
    int _TilingBiome2;              // offset 48 (cb0[3].x)
    int _TilingClouds;              // offset 52 (cb0[3].y)
    int _TilingCloudsFar;           // offset 56 (cb0[3].z)
    int _LerpCloudsDistance;        // offset 60 (cb0[3].w)
    int _FallOff;                   // offset 64 (cb0[4].x)
    int _Pad4y;                     // offset 68 (cb0[4].y)
    int _TilingSurface;             // offset 72 (cb0[4].z)
    float _DetailHeight;            // offset 76 (cb0[4].w)
    float _SurfaceRoughness;        // offset 80 (cb0[5].x)
    float _LiquidOpacity;           // offset 84 (cb0[5].y)
    float2 _Pad5zw;
    float4 _ColorLiquid;            // offset 96 (cb0[6])
    float4 _ColorIce;               // offset 112 (cb0[7])
    float4 _ColorClouds;            // offset 128 (cb0[8])
    float4 _Pad9;                   // offset 144 (cb0[9])
    float4 _ColorTwilight;          // offset 160 (cb0[10]) - unused
    float4 _ColorAtmosphere;        // offset 176 (cb0[11]) - unused
    float4 _ColorSpecular;          // offset 192 (cb0[12])
    float _CloudOpacity;            // offset 208 (cb0[13].x)
    float _CloudHeight;             // offset 212 (cb0[13].y)
    float _CloudSpeed;              // offset 216 (cb0[13].z)
    float _CloudShadow;             // offset 220 (cb0[13].w)
    float _SpecularPowerLiquid;     // offset 224 (cb0[14].x)
    float _AtmosphereFalloff;       // offset 228 (cb0[14].y) - unused
    float2 _Pad14zw;
    float4 _LocalStarPosition;      // offset 240 (cb0[15])
    float4 _LocalStarColor;         // offset 256 (cb0[16])
    float _LocalStarIntensity;      // offset 272 (cb0[17].x)
    float _LocalStarAmbientIntensity; // offset 276 (cb0[17].y)
    float _Alpha;                   // offset 280 (cb0[17].z)
    float _Pad17w;
};

cbuffer UnityPerCamera : register(b1) {
    float4 _Time;                   // offset 0  (cb1[0])
    float4 _CamPad1;
    float4 _CamPad2;
    float4 _CamPad3;
    float3 _WorldSpaceCameraPos;    // offset 64 (cb1[4].xyz)
    float _CamPad4w;
};

cbuffer UnityPerDraw : register(b2) {
    float4x4 unity_ObjectToWorld;   // offset 0  (cb2[0..3])
    float4x4 unity_WorldToObject;   // offset 64 (cb2[4..7])
};

cbuffer UnityPerFrame : register(b3) {
    float4 _FramePad[17];
    float4x4 unity_MatrixVP;        // offset 272 (cb3[17..20])
};

#ifdef NO_CLOUDS
// CLOUDS_OFF texture and sampler registers match Unity's Entry 6 table exactly.
Texture2D<float4> _TexMaps           : register(t0);
Texture2D<float4> _TexLookupLiquid   : register(t1);
Texture2D<float4> _TexLookupPolar    : register(t2);
Texture2D<float4> _TexBiome1DiffSpec : register(t3);
Texture2D<float4> _TexBiome2DiffSpec : register(t4);
Texture2D<float4> _TexBiome1Normal   : register(t5);
Texture2D<float4> _TexBiome2Normal   : register(t6);
Texture2D<float4> _TexIceDiffuse     : register(t7);

SamplerState s_TexMaps           : register(s0);
SamplerState s_TexBiome1DiffSpec : register(s1);
SamplerState s_TexBiome1Normal   : register(s2);
SamplerState s_TexBiome2DiffSpec : register(s3);
SamplerState s_TexBiome2Normal   : register(s4);
SamplerState s_TexIceDiffuse     : register(s5);
SamplerState s_TexLookupLiquid   : register(s6);
SamplerState s_TexLookupPolar    : register(s7);
#else
// CLOUDS_ON texture and sampler registers match Unity's Entry 5 table exactly.
Texture2D<float4> _TexMaps           : register(t0);
Texture2D<float4> _TexLookupLiquid   : register(t1);
Texture2D<float4> _TexLookupPolar    : register(t2);
Texture2D<float4> _TexClouds         : register(t3);
Texture2D<float4> _TexCloudsFar      : register(t4);
Texture2D<float4> _TexBiome1DiffSpec : register(t5);
Texture2D<float4> _TexBiome2DiffSpec : register(t6);
Texture2D<float4> _TexBiome1Normal   : register(t7);
Texture2D<float4> _TexBiome2Normal   : register(t8);
Texture2D<float4> _TexIceDiffuse     : register(t9);

SamplerState s_TexMaps           : register(s0);
SamplerState s_TexBiome1DiffSpec : register(s1);
SamplerState s_TexBiome1Normal   : register(s2);
SamplerState s_TexBiome2DiffSpec : register(s3);
SamplerState s_TexBiome2Normal   : register(s4);
SamplerState s_TexIceDiffuse     : register(s5);
SamplerState s_TexClouds         : register(s6);
SamplerState s_TexCloudsFar      : register(s7);
SamplerState s_TexLookupLiquid   : register(s8);
SamplerState s_TexLookupPolar    : register(s9);
#endif

struct VSIn {
    float4 pos     : POSITION0;
    float4 uv0     : TEXCOORD0;
    float4 uv1     : TEXCOORD1;
    float3 normal  : NORMAL0;
    float4 tangent : TANGENT0;
};

struct VSOut {
    float4 clipPos  : SV_POSITION0;
    float4 uvs      : TEXCOORD0;  // xy = uv0, zw = uv1
    float4 hUv0     : TEXCOORD1;  // xy = base height uv0, zw = detail height uv0
    float4 hUv1     : TEXCOORD2;  // xy = base height uv1, zw = detail height uv1
    float4 unused3  : TEXCOORD3;
    float4 surfUv   : TEXCOORD5;  // xy = surf uv0, zw = surf uv1
    float4 biomeUv  : TEXCOORD6;  // xy = biome uv0, zw = biome uv1
    float3 wNormal  : TEXCOORD7;
    float3 wPos     : TEXCOORD8;
    float3 wTangent : TEXCOORD9;
    float3 oNormal  : TEXCOORD10;
    float3 wBitang  : TEXCOORD11;
    float3 lTang    : TEXCOORD12;
    float3 lBitang  : TEXCOORD13;
    float4 misc     : COLOR0;     // w = polar seam blend factor
};

float2 EquirectUv(float2 uv, float tile) {
    return float2(uv.x * tile, uv.y * tile * 0.5);
}

VSOut PlanetVS(VSIn v) {
    VSOut o;
    float4 wp4 = mul(unity_ObjectToWorld, float4(v.pos.xyz, 1.0));
    float3 wPos = mul((float3x3)unity_ObjectToWorld, v.pos.xyz) + unity_ObjectToWorld._m03_m13_m23 * v.pos.w;
    o.clipPos = mul(unity_MatrixVP, wp4);

    float2 u0 = v.uv0.xy;
    float2 u1 = v.uv1.xy;
    o.uvs = float4(u0, u1);
    float tBase = (float)_TilingHeightBase;
    float tDet  = (float)_TilingHeightDetail;
    float tBio  = (float)_TilingBiome;
    float tSurf = (float)_TilingSurface;

    o.hUv0 = float4(EquirectUv(u0, tBase), EquirectUv(u0, tDet));
    o.hUv1 = float4(EquirectUv(u1, tBase), EquirectUv(u1, tDet));
    o.unused3 = 0;
    o.surfUv  = float4(EquirectUv(u0, tSurf), u1 * (tSurf * 0.5));
    o.biomeUv = float4(EquirectUv(u0, tBio),  u1 * (tBio * 0.5));

    float3 wN = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
    float3 wT = normalize(mul((float3x3)unity_ObjectToWorld, v.tangent.xyz));
    float3 oN = normalize(mul(v.normal, (float3x3)unity_WorldToObject));
    float3 wB = normalize(cross(wT, oN) * v.tangent.w);
    // Match tangent basis used for lighting against the local object frame.
    float3 lT = normalize(-(unity_ObjectToWorld._m00_m10_m20 + unity_ObjectToWorld._m02_m12_m22));
    float3 lB = normalize(-cross(lT, oN));

    o.wNormal  = wN;
    o.wPos     = wPos;
    o.wTangent = wT;
    o.oNormal  = oN;
    o.wBitang  = wB;
    o.lTang    = lT;
    o.lBitang  = lB;

    float polar = saturate(abs(v.pos.y) - 3.0);
    o.misc = float4(0.0, 0.0, 0.0, polar);
    return o;
}

float SafePow(float x, float p) {
    return x > 1e-6 ? exp2(log2(x) * p) : 0.0;
}

float2 UnpackDxT5nm(float4 s) {
    return s.wy;
}

float4 PlanetPS(VSOut v, bool useClouds) {
    float pole = v.misc.w;
    float h0 = _TexMaps.Sample(s_TexMaps, v.hUv0.xy).r
             + _TexMaps.Sample(s_TexMaps, v.hUv0.zw).r * _DetailHeight;
    float h1 = _TexMaps.Sample(s_TexMaps, v.hUv1.xy).r
             + _TexMaps.Sample(s_TexMaps, v.hUv1.zw).r * _DetailHeight;
    float height = lerp(h0, h1, pole);

    float liquidMask = _TexLookupLiquid.Sample(s_TexLookupLiquid, float2(height, 0.0)).r;
    float polarCoord = _TexMaps.Sample(s_TexMaps, v.uvs.zw).w;
    float iceMask    = _TexLookupPolar.Sample(s_TexLookupPolar, float2(height, polarCoord)).r;

    float b0 = _TexMaps.Sample(s_TexMaps, v.biomeUv.xy).g;
    float b1 = _TexMaps.Sample(s_TexMaps, v.biomeUv.zw).g;
    float biome = lerp(b0, b1, pole);

    float3 b1Pole = _TexBiome1DiffSpec.Sample(s_TexBiome1DiffSpec, v.surfUv.zw).rgb;
    float3 b2Pole = _TexBiome2DiffSpec.Sample(s_TexBiome2DiffSpec, v.surfUv.zw).rgb;
    float3 iceCol = _TexIceDiffuse.Sample(s_TexIceDiffuse, v.surfUv.zw).rgb;
    float3 surfPole = lerp(lerp(b1Pole, b2Pole, biome), iceCol, iceMask);

    float3 b1Eq = _TexBiome1DiffSpec.Sample(s_TexBiome1DiffSpec, v.surfUv.xy * (float)_TilingBiome1).rgb;
    float3 b2Eq = _TexBiome2DiffSpec.Sample(s_TexBiome2DiffSpec, v.surfUv.xy * (float)_TilingBiome2).rgb;
    float3 surfEq = lerp(b1Eq, b2Eq, biome);

    float3 albedo = lerp(surfEq, surfPole, pole);
    // Blend liquid basin tint where the lookup mask enables oceans/lakes.
    float3 liquidTint = lerp(_ColorLiquid.rgb, albedo, liquidMask);
    albedo = lerp(albedo, liquidTint, _LiquidOpacity);
    // Blend polar/highland ice tint.
    albedo = lerp(albedo, _ColorIce.rgb, iceMask * (1.0 - liquidMask));

    // Reconstruct tangent-space surface normal from DXT5nm biome normal maps.
    // Match SolidPlanetGamma_III's liquid-mask normal flatten and cloud bump blend.
    float2 n1p = 1.0 - UnpackDxT5nm(_TexBiome1Normal.Sample(s_TexBiome1Normal, v.surfUv.zw));
    float2 n2p = 1.0 - UnpackDxT5nm(_TexBiome2Normal.Sample(s_TexBiome2Normal, v.surfUv.zw));
    float2 nPole = lerp(n1p, n2p, biome);
    float2 n1e = UnpackDxT5nm(_TexBiome1Normal.Sample(s_TexBiome1Normal, v.surfUv.xy));
    float2 n2e = UnpackDxT5nm(_TexBiome2Normal.Sample(s_TexBiome2Normal, v.surfUv.xy));
    float2 nEq = lerp(n1e, n2e, biome);
    float2 nXY = (lerp(nEq, nPole, pole) - 0.5) * liquidMask + 0.5;

    float cloudAlpha = 0.0;
    float2 cloudNormal = float2(0.5, 0.5);
    float distMix = 0.0;
    float2 cUvEq = 0, cUvP = 0, cfUvEq = 0, cfUvP = 0;
#ifndef NO_CLOUDS
    if (useClouds) {
        float cTile = (float)_TilingClouds;
        float cfTile = (float)_TilingCloudsFar;
        float lerpDist = max(1.0, (float)_LerpCloudsDistance);
        float drift = _CloudSpeed * _Time.x * 0.001;

        cUvEq  = float2(v.uvs.x * cTile - drift, v.uvs.y * cTile * 0.5);
        cUvP   = float2(v.uvs.z * cTile,         v.uvs.w * cTile) * 0.5;
        cfUvEq = float2(v.uvs.x * cfTile - drift, v.uvs.y * cfTile * 0.5);
        cfUvP  = float2(v.uvs.z * cfTile,         v.uvs.w * cfTile) * 0.5;

        float3 cNearS = lerp(_TexClouds.Sample(s_TexClouds, cUvEq).rgb,
                             _TexClouds.Sample(s_TexClouds, cUvP).rgb, pole);
        float3 cFarS  = lerp(_TexCloudsFar.Sample(s_TexCloudsFar, cfUvEq).rgb,
                             _TexCloudsFar.Sample(s_TexCloudsFar, cfUvP).rgb, pole);

        float camDist = length(v.wPos - _WorldSpaceCameraPos);
        distMix = min(1.0, SafePow(camDist / lerpDist, (float)_FallOff));
        float3 cloudSample = lerp(cNearS, cFarS, distMix);
        cloudAlpha = cloudSample.r;
        cloudNormal = (cloudSample.gb - 0.5) * _CloudOpacity + 0.5;
        nXY = lerp(nXY, cloudNormal, saturate(cloudAlpha));
    }
#endif
    float2 nSigned = nXY * 2.0 - 1.0;

    float3 N = normalize(v.wTangent * nSigned.x + v.wBitang * nSigned.y + v.oNormal * _SurfaceRoughness);
    float3 L = normalize(_LocalStarPosition.xyz);
    float3 V = normalize(_WorldSpaceCameraPos - v.wPos);
    float NgeomL = dot(normalize(v.wNormal), L);
    float NdotL_surf = saturate(dot(N, L));

    // Secondary lighting normal aligned with the local sphere frame for polar continuity.
    float3 Npole = normalize(v.lTang * nSigned.x + v.lBitang * nSigned.y + v.oNormal * _SurfaceRoughness);
    float NdotL_pole = saturate(dot(Npole, L));
    float NdotL = lerp(NdotL_surf, NdotL_pole, pole);

#ifndef NO_CLOUDS
    if (useClouds) {
        // Cloud shadow offset along tangent-projected light vector.
        float2 lightTang = float2(dot(N.xy, L.yx * float2(1.0, -1.0)),
                                  dot(N.xz, L.zx * float2(1.0, -1.0)));
        float2 shOff = lightTang * (_CloudHeight * 0.001);
        float shNear = lerp(_TexClouds.Sample(s_TexClouds, cUvEq + shOff).r,
                            _TexClouds.Sample(s_TexClouds, cUvP + shOff).r, pole);
        float shFar  = lerp(_TexCloudsFar.Sample(s_TexCloudsFar, cfUvEq + shOff).r,
                            _TexCloudsFar.Sample(s_TexCloudsFar, cfUvP + shOff).r, pole);
        float shadow = lerp(shNear, shFar, distMix) * _CloudShadow;
        albedo = max(0.0, albedo - shadow * _CloudOpacity);

        float3 cloudLit = albedo * (1.0 - _CloudOpacity) + _ColorClouds.rgb * (2.0 * _CloudOpacity);
        albedo = lerp(albedo, cloudLit, cloudAlpha);
    }
#endif

    // Specular strictly gated on N.L > 0 to eliminate night-side Phong bleed.
    float specGate = smoothstep(0.0, 0.06, NgeomL) * smoothstep(0.0, 0.04, NdotL);
    float specMask = (1.0 - _LiquidOpacity) * (1.0 - cloudAlpha * _CloudOpacity) * 0.5 * specGate;
    float3 R = reflect(-L, N);
    float spec = SafePow(saturate(dot(R, V)), max(0.5, _SpecularPowerLiquid)) * specMask;
    float3 specTerm = _ColorSpecular.rgb * spec;

    // No fake _ColorTwilight stripe and no _ColorAtmosphere/(1+2*fresnel) rim.
    float3 illum = NdotL + _LocalStarAmbientIntensity + specTerm;
    float3 rgb = albedo * illum * _LocalStarIntensity * _LocalStarColor.rgb;
    return float4(max(0.0, rgb), saturate(_Alpha));
}

VSOut vsMain(VSIn v) { return PlanetVS(v); }
#ifdef NO_CLOUDS
float4 psNoClouds(VSOut v) : SV_Target0 { return PlanetPS(v, false); }
#else
float4 psClouds(VSOut v) : SV_Target0 { return PlanetPS(v, true); }
#endif
