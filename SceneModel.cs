using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    internal struct BodyReport
    {
        public string Name;
        public int Index;
        public float Distance, Radius, AngRadDeg, LitFraction, Irradiance, ShadowFactor;
        public Color Tint;
        public bool Occluder;

        // For the exposure model: where it is, how much sky it covers, and
        // how bright its disc actually looks. MeanRadiance is the honest
        // answer to "how bright is that planet" -- total reflected
        // irradiance divided by the solid angle it arrives over.
        public Vector3 Direction;
        public float SolidAngle;
        public float MeanRadiance;

        // Which renderer draws this world. The game ships two -- Legacy and
        // PlanetForge -- with different materials and different lighting
        // inputs, so an adapter that works on one may not touch the other.
        public string TerrainSystem;
    }

    internal struct ModelSettings
    {
        // Where the ground is, when you are standing on some. Light from
        // below the local horizon has a planet in the way.
        public Vector3 GroundNormal;
        public float GroundOcclusion;      // 0 = free space, 1 = on the surface
        public int GroundBodyIndex;        // body providing the horizon; never occludes itself
        // Irradiance arriving from the star, in whatever units the RENDERER
        // is working in -- i.e. the star light's actual intensity, not a
        // notional 1.0. Getting this wrong scales every reflected quantity
        // in the model by the same error, which is exactly how the metering
        // came to disagree with the picture.
        public float StarIrradiance;
        public float Albedo;
        public float Gain;
        public int Samples;
        public int MaxBodies;
        public float PenumbraFraction;
        public float SolarHalfAngle; // radians; > 0 uses exact spherical horizon + disk occlusion
        public bool UseColourTables;
        public bool FlipProbeDirections;
    }

    // ===================================================================
    // The model. One evaluation per frame, in linear radiometric terms,
    // with no knowledge of any engine knob.
    // ===================================================================
    // Everything downstream is an adapter over this: the ambient probe,
    // the star light, and eventually exposure. Keeping the model ignorant
    // of the knobs is the whole architecture -- eight independent curves
    // fighting each other is what the stock lighting already is, and the
    // only way not to reproduce that is to have exactly one place where a
    // lighting quantity is decided.
    //
    // PLANETSHINE. A body in view is an area source, not a point: in low
    // orbit it fills a hemisphere. So it is integrated rather than
    // approximated by a phase function. The visible cap is sampled
    // uniformly in solid angle; each sample is traced back to the surface
    // point it came from, and that point's outgoing radiance is
    //
    //     L = albedo * E_star * max(0, dot(N, toStar)) / PI
    //
    // i.e. a Lambertian sphere, which gives the terminator and the
    // crescent for free -- a body just past new contributes almost
    // nothing, and it comes from the correct side of the disc.
    //
    // Each sample is then projected into SH L2, which is the right basis
    // for a source this large. SH is diffuse-only; the specular glint of
    // a planet on a hull needs a proxy light and is not in this version.
    internal sealed partial class SceneModel
    {
        public SphericalHarmonicsL2 Planetshine;
        public float EclipseFactor = 1f;
        public float ExternalEclipse = 1f;
        // Everything arriving from reflecting bodies, in the same units as
        // StarIrradiance. This is what the ambient probe carries -- and what
        // terrain that cannot read the probe has been missing.
        public float TotalPlanetshine;
        public float StarDistance = -1f;
        public Vector3 StarPosition;
        public string StarBodyName = "<not found>";
        public float SunUp;
        public Vector3 StarDir;
        public Vector3 CameraPos;
        public int BodiesConsidered;
        public readonly List<BodyReport> Reports = new List<BodyReport>();

        private readonly List<Candidate> _candidates = new List<Candidate>();

        private struct BodyInfo
        {
            public CelestialBodyProperties Body;
            public string Name, Code, Terrain;
            public bool IsStar;
        }
        private BodyInfo[] _info = Array.Empty<BodyInfo>();
        private Vector2[] _azimuths = Array.Empty<Vector2>();

        private struct Candidate
        {
            public string Name;
            public int Index;
            public Vector3 Position;
            public float Radius;
            public bool IsStar;
        }

        // NOR / NOREN_STAR is in bodiesProperties exactly like the planets
        // are, and treating it as one is wrong twice over. As a reflector it
        // contributes nothing (every sample normal on the near face points
        // away from itself, so the cosine test rejects all of them) -- but
        // as an OCCLUDER it is catastrophic: the camera is always on the far
        // side of the star from the star, dead centre, so the cylinder test
        // reports total eclipse at all times and silently zeroes the star
        // and hull terms in the metering.
        //
        // Matched on the readable FullPlanetName enum rather than the
        // obfuscated field, and by substring so a second star would work.
        private static bool LooksLikeStar(CelestialBodyProperties b)
        {
            if (b == null) return false;
            string full = b.fullBodyName.ToString();
            return full.IndexOf("STAR", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public void PrepareGeometry(GameBinding g, Vector3 camPos)
        {
            Planetshine.Clear();
            Reports.Clear();
            _candidates.Clear();
            ExternalEclipse = EclipseFactor = 1f;
            TotalPlanetshine = 0f;
            StarDistance = -1f;
            StarPosition = Vector3.zero;
            StarBodyName = "<not found>";
            CameraPos = camPos;
            BodiesConsidered = 0;

            StarDir = g.StarDirection;
            if (StarDir.sqrMagnitude < 1e-6f) return;
            StarDir = StarDir.normalized;

            // The game's own night test is sun01 < 0.5; the band around it
            // is twilight, and it is only used here to blend the day/night
            // halves of the colour tables.
            SunUp = Mathf.Clamp01(Mathf.InverseLerp(0.45f, 0.62f, g.Sun01));

            CollectBodies(g);

            // Apparent size orders the work: the body filling your view is
            // worth integrating, a dot three AU away is not. Shadow is still
            // evaluated for every body -- being eclipsed by something small
            // and close is exactly the case a size cap would throw away.
            if (_apparentSize == null) _apparentSize = CompareApparentSize;
            _candidates.Sort(_apparentSize);

            // Noren has a physical transform even when its body properties
            // omit a usable terrain radius. In stellar gravity this transform
            // follows planetRoot at the floating origin.
            var locations=g.Locations;
            if(locations!=null && locations.Length>NorenStar.StarIndex && locations[NorenStar.StarIndex]) {
                Vector3 position=locations[NorenStar.StarIndex].transform.position;
                float distance=(position-CameraPos).magnitude;
                if(distance>1 && !float.IsInfinity(distance)) {
                    StarPosition=position;
                    StarDistance=distance;
                    StarBodyName="NOREN_STAR";
                    return;
                }
            }

            foreach (var star in _candidates)
            {
                if (!star.IsStar) continue;
                StarDistance = (star.Position - CameraPos).magnitude;
                StarPosition = star.Position;
                StarBodyName = star.Name;
                break;
            }
        }

        public void EvaluateLighting(GameBinding g, ModelSettings s)
        {
            int integrated = 0;
            int cap = Mathf.Max(1, s.MaxBodies);
            foreach (Candidate c in _candidates)
            {
                // The star lights the scene; it is not lit BY it, and it
                // cannot eclipse itself. All it contributes here is its
                // distance, which is what makes irradiance fall off
                // correctly across the system.
                if (c.IsStar) continue;

                BodyReport r = Contribute(c, g, s, integrated < cap);
                if (r.Irradiance > 0f || r.Occluder) Reports.Add(r);
                TotalPlanetshine += r.Irradiance;
                if (c.Index!=g.ActiveIndex && r.ShadowFactor<ExternalEclipse)
                    ExternalEclipse=r.ShadowFactor;
                if (r.ShadowFactor < EclipseFactor) EclipseFactor = r.ShadowFactor;
                if (r.SolidAngle > 0f) integrated++;
            }

            Reports.Sort((a, b) => b.Irradiance.CompareTo(a.Irradiance));
        }

        // hc.planet is the authority for the body underneath you -- Dynamic
        // Sky validated that path against its geometry check (ratio 1.000).
        // Everything else comes from xo.realPlanetLocations, whose entries
        // line up index-for-index with bodiesProperties.
        private void CollectBodies(GameBinding g)
        {
            CelestialBodyProperties[] bodies = g.Bodies;
            if (bodies == null) return;

            if (_info.Length != bodies.Length) _info = new BodyInfo[bodies.Length];
            for (int i = 0; i < bodies.Length; i++)
            {
                var body = bodies[i];
                if (body == null || ReferenceEquals(_info[i].Body, body)) continue;
                _info[i] = new BodyInfo { Body = body, Name = body.name,
                    Code = body.bodyName.ToString(),
                    Terrain = body.terrainSystem.ToString(), IsStar = LooksLikeStar(body) };
            }
            int active = g.ActiveIndex;
            if (active < 0 || active >= bodies.Length) active = g.ClosestIndex;

            GameObject planet = g.Planet;
            if (planet != null && active >= 0 && active < bodies.Length && bodies[active] != null
                && bodies[active].radius > 1f)
            {
                _candidates.Add(new Candidate
                {
                    Name = _info[active].Name,
                    Index = active,
                    Position = planet.transform.position,
                    Radius = bodies[active].radius,
                    IsStar = _info[active].IsStar
                });
            }

            GameObject[] locations = g.Locations;
            if (locations == null) return;

            for (int i = 0; i < locations.Length && i < bodies.Length; i++)
            {
                if (i == active || locations[i] == null || bodies[i] == null) continue;
                if (bodies[i].radius <= 1f) continue;

                _candidates.Add(new Candidate
                {
                    Name = _info[i].Name,
                    Index = i,
                    Position = locations[i].transform.position,
                    Radius = bodies[i].radius,
                    IsStar = _info[i].IsStar
                });
            }
        }

        private Comparison<Candidate> _apparentSize;

        private int CompareApparentSize(Candidate a, Candidate b)
        {
            float ka = a.Radius / Mathf.Max(1f, (a.Position - CameraPos).magnitude);
            float kb = b.Radius / Mathf.Max(1f, (b.Position - CameraPos).magnitude);
            return kb.CompareTo(ka);
        }

        private BodyReport Contribute(Candidate c, GameBinding g, ModelSettings s, bool integrate)
        {
            var r = new BodyReport
            {
                Name = c.Name,
                Index = c.Index,
                Radius = c.Radius,
                ShadowFactor = 1f,
                Tint = Color.white,
                TerrainSystem = _info[c.Index].Terrain
            };

            // Shadow FIRST. The body you are standing on is the one most
            // likely to be between you and the star, and the "inside the
            // body" test below was skipping exactly that case: its tolerance
            // is 0.01% of the radius, which on a 2000 km world is 200 metres,
            // so anything landed fell through it with ShadowFactor left at
            // 1.0 -- full sunlight, at night, through the planet.
            r.ShadowFactor = Shadow(c, s);
            if (r.ShadowFactor < 1f) r.Occluder = true;

            Vector3 delta = c.Position - CameraPos;
            float d = delta.magnitude;
            r.Distance = d;
            float sinTheta = ReflectedCap.SinRadius(c.Radius, d, c.Index == s.GroundBodyIndex);
            if (sinTheta <= 0f) return r;

            BodiesConsidered++;

            Vector3 toBody = delta / d;
            r.Direction = toBody;
            float cosTheta = Mathf.Sqrt(Mathf.Max(0f, 1f - sinTheta * sinTheta));
            r.AngRadDeg = Mathf.Asin(sinTheta) * Mathf.Rad2Deg;

            r.Tint = s.UseColourTables ? ReflectedColour.BodyGround(_info[c.Index].Code, g.BodyTint(c.Index, 1)) : Color.white;
            bool tintAir=s.UseColourTables && _info[c.Index].Code=="N31";
            float phaseIndex=tintAir ? ReflectedColour.PhaseIndex(Vector3.Dot(-toBody,StarDir)) : 0;
            Color ground=r.Tint, weightedTint=Color.clear;
            if (!integrate) return r;

            // Solid angle of the visible cap, split evenly across samples.
            // Equivalent to 1 - cos(theta) without cancellation for small discs.
            float capHeight = sinTheta * sinTheta / (1f + cosTheta);
            float omega = 2f * Mathf.PI * capHeight;
            r.SolidAngle = omega;
            int n = Mathf.Clamp(s.Samples, 4, 65536);
            if (_azimuths.Length != n)
            {
                _azimuths = new Vector2[n];
                for (int i = 0; i < n; i++)
                {
                    float phi = 2f * Mathf.PI * RadicalInverse2(i);
                    _azimuths[i] = new Vector2(Mathf.Cos(phi), Mathf.Sin(phi));
                }
            }
            float w = omega / n;
            float albedo = BodyAlbedo(_info[c.Index].Code, s.Albedo);
            float k = albedo * Mathf.Max(0f, s.StarIrradiance) / Mathf.PI;

            bool occlude = s.GroundOcclusion > 0.001f
                           && s.GroundNormal.sqrMagnitude > 1e-6f
                           && c.Index != s.GroundBodyIndex;

            Vector3 tangent = Vector3.Cross(toBody, Mathf.Abs(toBody.y) < 0.9f ? Vector3.up : Vector3.right);
            if (tangent.sqrMagnitude < 1e-8f) tangent = Vector3.Cross(toBody, Vector3.forward);
            tangent.Normalize();
            Vector3 bitangent = Vector3.Cross(toBody, tangent);

            float totalE = 0f, litSum = 0f;

            for (int i = 0; i < n; i++)
            {
                // Uniform in solid angle over the cap: cos(theta) uniform in
                // [cosTheta, 1], phi from a radical-inverse sequence so the
                // samples are evenly spread with no RNG and no allocation.
                float u1 = (i + 0.5f) / n;
                float height = capHeight * (1f - u1);
                float cz = 1f - height;
                float sz = Mathf.Sqrt(height * (2f - height));
                Vector2 az = _azimuths[i];
                Vector3 radial = tangent * az.x + bitangent * az.y;
                Vector3 dir = toBody * cz + radial * sz;

                // Unit-sphere intersection in the ray plane. The impact
                // parameter is distance from the ray to the centre / radius.
                // Avoid subtracting two planet-scale positions at the limb.
                float impact = Mathf.Clamp01(sz / sinTheta);
                float depth = Mathf.Sqrt(Mathf.Max(0f, 1f - impact * impact));
                Vector3 normal = radial * (impact * cz - depth * sz)
                               - toBody * (impact * sz + depth * cz);
                // At the surface all rays see the same local normal.
                // Avoid cancellation at grazing incidence on the terminator.
                if (sinTheta == 1f) normal = -toBody;
                float cosInc = Vector3.Dot(normal, StarDir);
                if (cosInc <= 0f) continue;                 // unlit side of the body

                float radiance = k * cosInc;

                // Horizon occlusion. Spherical harmonics carry no shadowing
                // of their own, so without this a planet BELOW you lights the
                // underside of your craft straight through the ground it is
                // parked on -- and the terrain, which does not read the probe
                // at all, stays black while the ship glows. Cull the samples
                // the planet you are standing on is in the way of.
                if (occlude)
                {
                    float above = Vector3.Dot(dir, s.GroundNormal);
                    float visible = Mathf.SmoothStep(0f, 1f,
                        Mathf.InverseLerp(-0.05f, 0.1f, above));
                    radiance *= Mathf.Lerp(1f, visible, s.GroundOcclusion);
                    if (radiance <= 0f) continue;
                }

                litSum += 1f / n;
                totalE += radiance * w;

                // depth is the cosine of the outgoing ray at the sampled surface.
                Color tint=tintAir ? ReflectedColour.N31(ground,d-c.Radius,phaseIndex,depth) : ground;
                if (tintAir) weightedTint+=tint*(radiance*w);
                // SphericalHarmonicsL2 operates in linear light even when Unity's
                // project color space is Gamma; passing Gamma values double-encodes
                // and shifts orange desert bounce toward lavender under white balance.
                Planetshine.AddDirectionalLight(s.FlipProbeDirections ? -dir : dir,
                                                tint.linear, radiance * w * s.Gain);
            }

            if (tintAir && totalE>0) r.Tint=weightedTint/totalE;
            r.Irradiance = totalE;
            r.LitFraction = litSum;
            r.MeanRadiance = omega > 1e-9f ? totalE / omega : 0f;
            return r;
        }

        // Is the camera inside this body's shadow? A cylinder rather than a
        // cone -- at these distances the difference is far below the
        // softening width. The soft edge stands in for the penumbra and,
        // on a body with air, for twilight: it is what stops the terminator
        // being a hard line when the star light adapter is driving.
        private float Shadow(Candidate c, ModelSettings s)
        {
            Vector3 rel = CameraPos - c.Position;
            float along = Vector3.Dot(rel, StarDir);
            if (s.SolarHalfAngle > 0f)
            {
                float r = rel.magnitude;
                float horiz = r > c.Radius ? -Mathf.Acos(Mathf.Clamp01(c.Radius / r)) : 0f;
                float el = Mathf.Asin(Mathf.Clamp(along / Mathf.Max(r, 1f), -1f, 1f));
                return Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(horiz - s.SolarHalfAngle, horiz + s.SolarHalfAngle, el));
            }
            if (along >= 0f) return 1f;                     // star-facing side

            float perp = (rel - StarDir * along).magnitude;
            float soft = Mathf.Max(1f, c.Radius * Mathf.Max(1e-4f, s.PenumbraFraction));
            return Mathf.SmoothStep(0f, 1f,
                Mathf.InverseLerp(c.Radius - soft, c.Radius + soft, perp));
        }

        // Per-body Bond albedo (Earth-like N31, lunar Ashir, Martian Telios),
        // falling back to the shared Planetshine.Albedo setting for other bodies.
        internal static float BodyAlbedo(string code, float fallback)
        {
            switch (code)
            {
                case "N31": return 0.30f;
                case "ASH": return 0.12f;
                case "TOS": return 0.25f;
                default: return fallback;
            }
        }

        private static float RadicalInverse2(int i)
        {
            uint bits = (uint)i;
            bits = (bits << 16) | (bits >> 16);
            bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
            bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
            bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
            bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
            return bits * 2.3283064365386963e-10f;
        }
    }
}
