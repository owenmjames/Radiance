using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace Radiance
{
    // ===================================================================
    // The other lighting system.
    // ===================================================================
    // Driving Light.intensity lights the terrain under you and the ship
    // around you, and does nothing whatsoever to the planet hanging in
    // your window -- because distant bodies are not lit by the Unity light
    // at all. The game pushes a per-body float into the planet materials:
    //
    //     material.SetFloat(<obfuscated>, body.solidPlanetStarLightIntensity)
    //
    // pushed by xn on body transitions, not per frame, and defaulting to
    // 0.9 for every body regardless of how far out it orbits. So a moon at
    // the edge of the system is lit exactly as hard as one hugging the
    // star, and no amount of work on the directional light changes either.
    //
    // The property NAME is obfuscated in the code, but shader property
    // names live in the shader asset, which obfuscation does not touch --
    // so rather than guess it, ask the shader for its property table and
    // match on meaning. Anything that reads as a star/sun/light intensity
    // and is not an AMBIENT term is a candidate, and every one that gets
    // driven is logged so the guess is auditable.
    //
    // Both ends are written: the material, for immediate effect, and the
    // source field, so the game's own pushes carry the same value rather
    // than reverting on the next body transition.
    internal sealed class PlanetLighting
    {
        private readonly ManualLogSource _log;
        public PlanetLighting(ManualLogSource log) { _log = log; }

        private struct Entry
        {
            public Renderer Renderer;
            public Material Material;      // the shared asset, for baselines only
            public int BodyIndex;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<Material, Dictionary<string, float>> _matBaseline =
            new Dictionary<Material, Dictionary<string, float>>();
        private readonly Dictionary<Material, Dictionary<string, float>> _matAmbient =
            new Dictionary<Material, Dictionary<string, float>>();
        private readonly Dictionary<Material, Color> _matTwilight =
            new Dictionary<Material, Color>();
        private readonly Dictionary<string, Color> _twilightBaselineByKey =
            new Dictionary<string, Color>();
        private readonly Dictionary<Material, Color> _matStarColor =
            new Dictionary<Material, Color>();
        private readonly Dictionary<string, Color> _starColorBaselineByKey =
            new Dictionary<string, Color>();
        private readonly Dictionary<string, float> _ambientBaselineByKey =
            new Dictionary<string, float>();
        private readonly Dictionary<Shader, string[]> _ambientByShader =
            new Dictionary<Shader, string[]>();

        private static string AmbientKey(int bodyIndex, Material m, string prop)
        {
            string name = m.name ?? "";
            const string suffix = " (Instance)";
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                name = name.Substring(0, name.Length - suffix.Length);
            return $"{bodyIndex}:{name}:{prop}";
        }

        // Material.SetFloat(string) hashes the name on every call, and this
        // now runs for every property of every planet material every frame.
        // Shader.PropertyToID does it once.
        private static readonly Dictionary<string, int> _ids = new Dictionary<string, int>();

        private static int Id(string name)
        {
            if (_ids.TryGetValue(name, out int id)) return id;
            id = Shader.PropertyToID(name);
            _ids[name] = id;
            return id;
        }
        private readonly Dictionary<Shader, string[]> _propsByShader =
            new Dictionary<Shader, string[]>();
        private readonly Dictionary<CelestialBodyProperties, float> _fieldBaseline =
            new Dictionary<CelestialBodyProperties, float>();

        // Per-renderer overrides. The game lights these bodies through
        // GetComponent<MeshRenderer>().material, and .material INSTANTIATES
        // a copy the first time it is touched -- so writing the shared asset
        // writes to something the renderer has stopped using. A property
        // block sits on the renderer itself, overrides whichever material it
        // ends up with, costs no instantiation, and cannot be lost to a
        // material swap.
        private MaterialPropertyBlock _block;

        private FieldInfo _fFullScale;
        internal readonly List<Renderer> ProxyLayers = new List<Renderer>();
        internal Renderer AshirDisk, TeliosDisk;
        internal Renderer DistantN31 { get; private set; }
        internal Renderer DistantBody(string code)
        {
            switch (code)
            {
                case "N31": return DistantN31;
                case "TOS": return TeliosDisk;
                case "ASH": return AshirDisk;
                default: return null;
            }
        }
        internal Renderer FullScaleSurface { get; private set; }
        private FieldInfo[] _terrainArrays;
        private Type _fullScaleType;
        private Component _terrainManager;
        private int _terrainBody = -1;
        private bool _loggedProps;
        private bool _hasWritten;
        private string[] _explicit;

        public int TrackedMaterials => _matBaseline.Count;
        public int DrivenProperties { get; private set; }
        public string LastProperty { get; private set; } = "<none>";
        public float LastScale { get; private set; }
        public float LastValue { get; private set; } = -1f;
        public float LastAmbient { get; private set; } = -1f;
        public int AmbientProperties { get; private set; }
        public int TerrainMaterials { get; private set; }
        public int SkippedFrames { get; private set; }

        // The exposure moves continuously but not by much per frame, and
        // rewriting every property of every planet and terrain material for a
        // change of one part in a thousand is work nobody can see.
        private float _lastStar = float.NaN, _lastAmbient, _lastNight, _lastShine;
        private bool _dirty = true;
        private float _lastReference, _lastPeak, _lastFalloff, _lastTrim;
        private bool _lastInverseSquare, _lastSuppressN31Twilight;
        private Color _lastStarTint = Color.white;
        private float _lastStarTintStrength;
        private int _lastBody;
        private float _refreshAt;
        public bool FalloffClamped { get; private set; }
        public readonly List<string> Trace = new List<string>();

        // ---------------------------------------------------------------
        public void Discover(GameBinding g)
        {
            _dirty = true;
            _entries.Clear();

            CelestialBodyProperties[] bodies = g.Bodies;
            GameObject[] local = g.LocalBodies;

            AshirDisk=TeliosDisk=null;
            ProxyLayers.Clear();
            DistantN31 = null;
            // Distant bodies: localBodies[i] carries a component with a
            // public 'planetObject', and that object's renderer holds the
            // material the star intensity is pushed into.
            if (local != null)
            {
                for (int i = 0; i < local.Length; i++)
                {
                    if (local[i] == null) continue;
                    GameObject planet = FindPlanetObject(local[i]);
                    if (planet == null) continue;
                    if (bodies != null && i < bodies.Length && bodies[i] != null &&
                        bodies[i].bodyName.ToString()=="N31")
                        DistantN31 = planet.GetComponent<MeshRenderer>();
                    else {
                        foreach (Renderer layer in planet.GetComponentsInChildren<MeshRenderer>(true)) {
                            var material=layer.sharedMaterial;
                            if (layer.gameObject==planet || (material && material.shader &&
                                material.shader.name=="ProceduralPlanets/AtmosphereExternal"))
                                ProxyLayers.Add(layer);
                        }
                    }
                    if (bodies!=null && i<bodies.Length && bodies[i]) {
                        string code=bodies[i].bodyName.ToString();
                        if(code=="ASH") AshirDisk=planet.GetComponent<MeshRenderer>();
                        if(code=="TOS") TeliosDisk=planet.GetComponent<MeshRenderer>();
                    }
                    AddRenderer(planet, i, bodies);
                }
            }

            // The body underneath you renders at full scale through a
            // different object entirely.
            int activeIndex = g.ActiveIndex;
            if (activeIndex < 0 || bodies == null || activeIndex >= bodies.Length) activeIndex = -1;

            // The globe and tile arrays belong to the same controller. Re-read
            // its fields on every refresh since meshes swap during descent.
            Component manager = TerrainManager(g, activeIndex);
            GameObject full = manager ? _fFullScale?.GetValue(manager) as GameObject : null;
            FullScaleSurface = full ? full.GetComponent<MeshRenderer>() : null;
            if (full != null) AddRenderer(full, activeIndex, bodies);

            AddTerrainMaterials(manager, activeIndex, bodies);

            Prune();
        }

        internal static GameObject FindPlanetObject(GameObject holder)
        {
            foreach (Component c in holder.GetComponents<Component>())
            {
                if (c == null) continue;
                FieldInfo f = c.GetType().GetField("planetObject",
                    BindingFlags.Public | BindingFlags.Instance);
                if (f == null || f.FieldType != typeof(GameObject)) continue;
                return f.GetValue(c) as GameObject;
            }
            return null;
        }

        private Component TerrainManager(GameBinding g, int body)
        {
            if (_fullScaleType == null)
            {
                _fullScaleType = g.ResolveComponent("full-scale planet renderer",
                    "solidPlanetFullScale", "solidPlanetTerrainMat", "terrainTex");
                if (_fullScaleType != null)
                    _fFullScale = _fullScaleType.GetField("solidPlanetFullScale",
                        BindingFlags.Public | BindingFlags.Instance);
            }

            if (_fullScaleType == null) return null;
            if (_terrainBody != body || !_terrainManager || !_terrainManager.gameObject.activeInHierarchy)
            {
                _terrainManager = GameBinding.FindLive(_fullScaleType) as Component;
                _terrainBody = body;
            }
            return _terrainManager;
        }

        // The ground itself. The terrain renderer does not hang its
        // materials off one tidy object -- they live in arrays on the
        // terrain manager (solidPlanetTerrainMat, terrainTex, the rock sets)
        // and are shared across every tile that uses them. Driving only the
        // full-scale planet object left the actual ground you fly over at
        // stock values, which is why the lighting stopped a kilometre out
        // and why a night side stayed lit like noon: the far terrain was
        // never in the system at all.
        private void AddTerrainMaterials(Component src, int bodyIndex, CelestialBodyProperties[] bodies)
        {
            TerrainMaterials = 0;
            if (!src) return;

            if (_terrainArrays == null)
            {
                var found = new List<FieldInfo>();
                foreach (FieldInfo f in _fullScaleType.GetFields(
                             BindingFlags.Public | BindingFlags.Instance))
                    if (f.FieldType == typeof(Material[])) found.Add(f);

                _terrainArrays = found.ToArray();
                foreach (FieldInfo f in _terrainArrays)
                    _log.LogInfo($"  terrain material array: {f.Name}");
            }

            foreach (FieldInfo f in _terrainArrays)
            {
                var mats = f.GetValue(src) as Material[];
                if (mats == null) continue;

                foreach (Material m in mats)
                {
                    if (m == null || m.shader == null) continue;
                    if (TargetProperties(m.shader).Length == 0
                        && AmbientPropertiesFor(m.shader).Length == 0) continue;

                    // No renderer: these are shared assets used by every tile,
                    // so they are written directly.
                    _entries.Add(new Entry { Renderer = null, Material = m, BodyIndex = bodyIndex });
                    Capture(m, bodyIndex, bodies);
                    TerrainMaterials++;
                }
            }
        }

        private void AddRenderer(GameObject go, int bodyIndex, CelestialBodyProperties[] bodies)
        {
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                Material m = r.sharedMaterial;
                if (m == null || m.shader == null) continue;
                if (TargetProperties(m.shader).Length == 0) continue;

                _entries.Add(new Entry { Renderer = r, Material = m, BodyIndex = bodyIndex });
                Capture(m, bodyIndex, bodies);
            }
        }

        // Baselines are only trustworthy before anything has been written.
        // Once Radiance is driving, the game re-pushes OUR value into the
        // materials on its own schedule -- so a material discovered later
        // would have its "stock" read back as an already-scaled number, and
        // the next tick would scale it again. That compounds every discovery
        // pass, which is a slow-motion version of the same bug that ate
        // Dynamic Sky 0.2.0's ambient.
        //
        // After the first write, the authority is the body's own stock
        // solidPlanetStarLightIntensity, which is the value the game pushes
        // into these properties in the first place.
        private void Capture(Material m, int bodyIndex, CelestialBodyProperties[] bodies)
        {
            if (_matBaseline.ContainsKey(m)) return;

            float? fromField = null;
            if (_hasWritten && bodies != null && bodyIndex >= 0 && bodyIndex < bodies.Length
                && bodies[bodyIndex] != null
                && _fieldBaseline.TryGetValue(bodies[bodyIndex], out float stockField))
                fromField = stockField;

            var baseline = new Dictionary<string, float>();
            foreach (string p in TargetProperties(m.shader))
                if (m.HasProperty(p))
                    baseline[p] = fromField ?? m.GetFloat(p);

            _matBaseline[m] = baseline;

            // The night-side term is a separate quantity with its own stock
            // value, so it gets its own baseline rather than borrowing the
            // body field, which describes direct starlight only. Cache by
            // body/material/property name (ignoring "(Instance)") so a scene
            // transition or cloned material never re-captures a scaled value.
            var ambient = new Dictionary<string, float>();
            foreach (string p in AmbientPropertiesFor(m.shader))
            {
                if (!m.HasProperty(p)) continue;
                string key = AmbientKey(bodyIndex, m, p);
                if (!_ambientBaselineByKey.TryGetValue(key, out float baseVal))
                {
                    baseVal = m.GetFloat(p);
                    _ambientBaselineByKey[key] = baseVal;
                }
                ambient[p] = baseVal;
            }

            _matAmbient[m] = ambient;

            if (m.HasProperty("_ColorTwilight") && !_matTwilight.ContainsKey(m))
            {
                string tkey = AmbientKey(bodyIndex, m, "_ColorTwilight");
                if (!_twilightBaselineByKey.TryGetValue(tkey, out Color baseTw))
                {
                    baseTw = m.GetColor("_ColorTwilight");
                    _twilightBaselineByKey[tkey] = baseTw;
                }
                _matTwilight[m] = baseTw;
            }

            if (m.HasProperty("_LocalStarColor") && !_matStarColor.ContainsKey(m))
            {
                string skey = AmbientKey(bodyIndex, m, "_LocalStarColor");
                if (!_starColorBaselineByKey.TryGetValue(skey, out Color baseSc))
                {
                    baseSc = m.GetColor("_LocalStarColor");
                    _starColorBaselineByKey[skey] = baseSc;
                }
                _matStarColor[m] = baseSc;
            }

            if (!_loggedProps && baseline.Count > 0)
            {
                _loggedProps = true;
                foreach (var kv in baseline)
                    _log.LogInfo($"  driving '{m.shader.name}' {kv.Key} (stock {kv.Value:F3})");
            }
        }

        // Ask the shader what it has. Property names are shader asset data,
        // so they survive the code obfuscation that hides the name at the
        // call site.
        private string _propertyList;
        public bool SetExplicitProperties(string csv)
        {
            if (_propertyList == csv) return false;
            _propertyList = csv;
            // Restore the previous properties before capturing a different set.
            if (_entries.Count > 0) Restore();
            _propsByShader.Clear();
            _dirty = true;
            if (string.IsNullOrEmpty(csv))
            {
                _explicit = null;
                return true;
            }

            string[] parts = csv.Split(',');
            var list = new List<string>();
            foreach (string p in parts)
            {
                string t = p.Trim();
                if (t.Length > 0) list.Add(t);
            }

            _explicit = list.Count == 0 ? null : list.ToArray();
            return true;
        }

        private string[] TargetProperties(Shader shader)
        {
            if (_propsByShader.TryGetValue(shader, out string[] cached)) return cached;

            // An explicit list beats pattern matching: once the right
            // property is known by name, guessing is a liability.
            if (_explicit != null)
            {
                var only = new List<string>();
                int total = shader.GetPropertyCount();
                for (int i = 0; i < total; i++)
                {
                    string nm = shader.GetPropertyName(i);
                    foreach (string want in _explicit)
                        if (string.Equals(nm, want, StringComparison.OrdinalIgnoreCase))
                            only.Add(nm);
                }
                string[] chosen = only.ToArray();
                _propsByShader[shader] = chosen;
                return chosen;
            }

            var list = new List<string>();
            int n = shader.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                ShaderPropertyType t = shader.GetPropertyType(i);
                if (t != ShaderPropertyType.Float && t != ShaderPropertyType.Range) continue;

                string name = shader.GetPropertyName(i);
                if (IsStarIntensity(name)) list.Add(name);
            }

            string[] result = list.ToArray();
            _propsByShader[shader] = result;
            return result;
        }

        // What lights the unlit hemisphere. These are the properties the
        // star matcher deliberately skips, and nothing else was driving
        // them: a distant body does not read the ambient probe, so its night
        // side sat at its stock value while the day side was exposed
        // correctly -- which is why a properly exposed N31 still had a night
        // side that refused to fall into the sky behind it.
        private string[] AmbientPropertiesFor(Shader shader)
        {
            if (_ambientByShader.TryGetValue(shader, out string[] cached)) return cached;

            var list = new List<string>();
            int n = shader.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                ShaderPropertyType t = shader.GetPropertyType(i);
                if (t != ShaderPropertyType.Float && t != ShaderPropertyType.Range) continue;

                string name = shader.GetPropertyName(i);
                if (name.IndexOf("Ambient", StringComparison.OrdinalIgnoreCase) >= 0)
                    list.Add(name);
            }

            string[] result = list.ToArray();
            _ambientByShader[shader] = result;
            return result;
        }

        private static bool IsStarIntensity(string name)
        {
            // Ambient is a different quantity with its own adapter; folding
            // the two together is what made Black Sky's nights unflyable.
            if (name.IndexOf("Ambient", StringComparison.OrdinalIgnoreCase) >= 0) return false;

            bool source = name.IndexOf("Star", StringComparison.OrdinalIgnoreCase) >= 0
                          || name.IndexOf("Sun", StringComparison.OrdinalIgnoreCase) >= 0
                          || name.IndexOf("Light", StringComparison.OrdinalIgnoreCase) >= 0;
            bool magnitude = name.IndexOf("Intensity", StringComparison.OrdinalIgnoreCase) >= 0
                             || name.IndexOf("Strength", StringComparison.OrdinalIgnoreCase) >= 0
                             || name.IndexOf("Brightness", StringComparison.OrdinalIgnoreCase) >= 0;
            return source && magnitude;
        }

        // ---------------------------------------------------------------
        // Each body gets its OWN irradiance, from its own distance to the
        // star. That is the whole point: set the intensity that looks right
        // at N31 and every other world in the system falls where it should
        // without another number being chosen by hand.
        public void Apply(GameBinding g, SceneModel model, float starIntensity,
                          float referenceDistanceM, float stockPeak, bool inverseSquare,
                          float maxFalloff, float trim, bool trace,
                          float ambientFraction, float activeBodyNightFactor,
                          float shineRatio, bool suppressN31Twilight = false, Color? starTintOpt = null,
                          float starTintStrength = 0f)
        {
            Color starTint = starTintOpt ?? Color.white;
            float tintW = Mathf.Clamp01(starTintStrength);
            int activeBody = g.ActiveIndex;
            if (!_dirty && !trace && activeBody == _lastBody && Time.unscaledTime < _refreshAt
                && referenceDistanceM == _lastReference && stockPeak == _lastPeak
                && maxFalloff == _lastFalloff && trim == _lastTrim && inverseSquare == _lastInverseSquare
                && Near(starIntensity, _lastStar)
                && Near(ambientFraction, _lastAmbient) && Near(activeBodyNightFactor, _lastNight)
                && Near(shineRatio, _lastShine)
                && suppressN31Twilight == _lastSuppressN31Twilight
                && Near(starTint.r, _lastStarTint.r) && Near(starTint.g, _lastStarTint.g) && Near(starTint.b, _lastStarTint.b)
                && Near(tintW, _lastStarTintStrength))
            {
                SkippedFrames++;
                return;
            }

            // Revisit orbital falloff even at steady camera exposure.
            _refreshAt = Time.unscaledTime + 0.5f;
            _lastBody = activeBody;
            _lastReference = referenceDistanceM;
            _lastPeak = stockPeak;
            _lastInverseSquare = inverseSquare;
            _lastFalloff = maxFalloff;
            _lastTrim = trim;
            FalloffClamped = false;
            _lastStar = starIntensity;
            _lastAmbient = ambientFraction;
            _lastNight = activeBodyNightFactor;
            _lastShine = shineRatio;
            _lastSuppressN31Twilight = suppressN31Twilight;
            _lastStarTint = starTint;
            _lastStarTintStrength = tintW;
            _dirty = false;

            DrivenProperties = 0;
            AmbientProperties = 0;
            if (trace) Trace.Clear();

            // Only the falloff needs to know where the star is. Without it,
            // every body still gets the driven intensity -- just not its own
            // share of it.
            bool falloffPossible = inverseSquare && model.StarDistance > 0f;

            CelestialBodyProperties[] bodies = g.Bodies;

            // realPlanetLocations, NOT localBodies. The game keeps two sets:
            // true orbital positions, and scaled proxies parked near the
            // camera so distant worlds can be drawn at all. Measuring the
            // star distance off a proxy gives a number that is small by many
            // orders of magnitude, which an inverse square then turns into a
            // brightness that is large by many more -- planets rendering as
            // saturated white with a little detail surviving at the limb.
            GameObject[] real = g.Locations;
            float peak = Mathf.Max(1e-3f, stockPeak);
            float ceiling = Mathf.Max(1f, maxFalloff);

            if (_block == null) _block = new MaterialPropertyBlock();

            for (int e = 0; e < _entries.Count; e++)
            {
                Entry entry = _entries[e];
                Material m = entry.Material;
                if (m == null) continue;
                if (!_matBaseline.TryGetValue(m, out var baseline)) continue;

                bool viaBlock = entry.Renderer != null;

                float falloff = 1f;
                float starDistance = -1f;

                if (falloffPossible && entry.BodyIndex >= 0 && real != null
                    && entry.BodyIndex < real.Length && real[entry.BodyIndex] != null)
                {
                    starDistance = (real[entry.BodyIndex].transform.position
                                    - model.StarPosition).magnitude;
                    if (starDistance > 1f)
                    {
                        float ratio = referenceDistanceM / starDistance;
                        float wanted = ratio * ratio;
                        falloff = Mathf.Clamp(wanted, 1f / ceiling, ceiling);
                        FalloffClamped |= !Mathf.Approximately(falloff, wanted);
                    }
                }

                float scale = starIntensity * falloff * Mathf.Max(0f, trim) / peak;
                bool distant = entry.BodyIndex != activeBody;
                LastScale = scale;

                if (trace && entry.BodyIndex >= 0 && bodies != null
                    && entry.BodyIndex < bodies.Length && bodies[entry.BodyIndex] != null)
                {
                    Trace.Add($"    '{bodies[entry.BodyIndex].name}' " +
                              $"starDist={(starDistance > 0f ? starDistance / 1000f : -1f):F0}km " +
                              $"falloff={falloff:F3} scale={scale:F3}");
                }

                // Read the renderer's existing overrides first so anything
                // the game put there survives.
                if (viaBlock) entry.Renderer.GetPropertyBlock(_block);

                foreach (var kv in baseline)
                {
                    int id = Id(kv.Key);
                    if (viaBlock) _block.SetFloat(id, kv.Value * scale);
                    else m.SetFloat(id, kv.Value * scale);
                    LastProperty = kv.Key;
                    LastValue = kv.Value * scale;
                    DrivenProperties++;
                    _hasWritten = true;
                }

                // Night side. Same exposure as everything else, then a
                // fraction on top: the stock value was authored to keep unlit
                // hemispheres visible in a frame with no exposure system at
                // all, and with one it is far too generous. Left alone on the
                // body underneath you, where crushing the night terrain is
                // how Black Sky made its nights unflyable.
                string entryCode = (entry.BodyIndex >= 0 && bodies != null
                    && entry.BodyIndex < bodies.Length && bodies[entry.BodyIndex] != null)
                    ? GameBinding.EnumName(bodies[entry.BodyIndex].bodyName) : "";

                if (_matAmbient.TryGetValue(m, out var ambientBase))
                {
                    // Keep unified N31's night-side ambient consistent from
                    // surface to orbit instead of ramping 125x brighter below
                    // 145 km (exposed after fixing Menu->Flight compounding).
                    bool flatNight = distant || (suppressN31Twilight
                        && (entryCode == "N31" || entryCode == "ASH" || entryCode == "TOS"));
                    float fraction = flatNight
                        ? Mathf.Max(0f, ambientFraction)
                        : Mathf.Lerp(1f, Mathf.Max(0f, ambientFraction),
                                     Mathf.Clamp01(activeBodyNightFactor));

                    // In SolidPlanetGamma / SolidPlanetGamma_III,
                    // _LocalStarAmbientIntensity is added before the shader
                    // multiplies the whole pixel by _LocalStarIntensity, so
                    // multiplying it by `scale` here squares exposure on the
                    // night side (turning crescent moons into full white
                    // disks). Keep both ambient and terrain planetshine
                    // relative to direct sunlight.
                    float shine = !distant && shineRatio > 0f ? shineRatio : 0f;

                    foreach (var kv in ambientBase)
                    {
                        int id = Id(kv.Key);
                        float value = kv.Value * fraction + shine;
                        if (viaBlock) _block.SetFloat(id, value);
                        else m.SetFloat(id, value);
                        LastAmbient = value;
                        AmbientProperties++;
                    }
                }

                if (_matTwilight.TryGetValue(m, out Color baseTw))
                {
                    bool zeroTw = (suppressN31Twilight && (entryCode == "N31" || entryCode == "TOS")) || entryCode == "ASH";
                    Color tw = zeroTw ? Color.black : baseTw;
                    int tid = Id("_ColorTwilight");
                    if (viaBlock) _block.SetColor(tid, tw);
                    else m.SetColor(tid, tw);
                }

                if (_matStarColor.TryGetValue(m, out Color baseSc))
                {
                    Color sc = new Color(
                        Mathf.Lerp(baseSc.r, starTint.r, tintW),
                        Mathf.Lerp(baseSc.g, starTint.g, tintW),
                        Mathf.Lerp(baseSc.b, starTint.b, tintW),
                        baseSc.a);
                    int sid = Id("_LocalStarColor");
                    if (viaBlock) _block.SetColor(sid, sc);
                    else m.SetColor(sid, sc);
                }

                if (viaBlock) entry.Renderer.SetPropertyBlock(_block);

                // The source field too, so the game's own push carries our
                // value instead of reverting on the next body transition.
                if (bodies != null && entry.BodyIndex >= 0 && entry.BodyIndex < bodies.Length)
                {
                    CelestialBodyProperties b = bodies[entry.BodyIndex];
                    if (b != null)
                    {
                        if (!_fieldBaseline.ContainsKey(b))
                            _fieldBaseline[b] = b.solidPlanetStarLightIntensity;
                        b.solidPlanetStarLightIntensity = _fieldBaseline[b] * scale;
                    }
                }
            }
        }

        internal float AppliedShine => Mathf.Max(0,_lastShine);

        private static bool Near(float a, float b)
        {
            if (float.IsNaN(b)) return false;
            float scale = Mathf.Max(1e-6f, Mathf.Abs(b));
            return Mathf.Abs(a - b) <= scale * 0.002f;
        }

        private void Prune()
        {
            if (_matBaseline.Count == 0) return;

            var dead = new List<Material>();
            foreach (var kv in _matBaseline)
                if (kv.Key == null) dead.Add(kv.Key);
            foreach (Material d in dead)
            {
                _matBaseline.Remove(d);
                _matAmbient.Remove(d);
                _matTwilight.Remove(d);
            }
        }

        public void Report(Action<string> log)
        {
            log($"  explicit property list: " +
                (_explicit != null ? string.Join(", ", _explicit) : "<pattern matching>"));

            int shown = 0;
            foreach (var kv in _matBaseline)
            {
                if (kv.Key == null || shown >= 6) continue;
                foreach (var p in kv.Value)
                    log($"    '{kv.Key.name}' {p.Key}: stock={p.Value:F4} " +
                        $"now={(kv.Key.HasProperty(p.Key) ? kv.Key.GetFloat(p.Key) : -1f):F4} " +
                        $"(block={LastValue:F4})");

                if (_matAmbient.TryGetValue(kv.Key, out var amb))
                    foreach (var p in amb)
                        log($"    '{kv.Key.name}' {p.Key}: stock={p.Value:F4} " +
                            $"now={(kv.Key.HasProperty(p.Key) ? kv.Key.GetFloat(p.Key) : -1f):F4} " +
                            "[night side]");
                shown++;
            }

            if (_matBaseline.Count > shown)
                log($"    ... and {_matBaseline.Count - shown} more materials");
        }

        public void Restore()
        {
            if (_block != null)
            {
                foreach (Entry e in _entries)
                {
                    if (e.Renderer == null || e.Material == null) continue;
                    if (!_matBaseline.TryGetValue(e.Material, out var baseline)) continue;

                    e.Renderer.GetPropertyBlock(_block);
                    foreach (var p in baseline) _block.SetFloat(p.Key, p.Value);
                    if (_matAmbient.TryGetValue(e.Material, out var amb))
                        foreach (var p in amb) _block.SetFloat(p.Key, p.Value);
                    if (_matTwilight.TryGetValue(e.Material, out Color tw))
                        _block.SetColor("_ColorTwilight", tw);
                    e.Renderer.SetPropertyBlock(_block);
                }
            }

            foreach (var kv in _matBaseline)
            {
                if (kv.Key == null) continue;
                foreach (var p in kv.Value) kv.Key.SetFloat(p.Key, p.Value);
            }

            foreach (var kv in _matAmbient)
            {
                if (kv.Key == null) continue;
                foreach (var p in kv.Value) kv.Key.SetFloat(p.Key, p.Value);
            }

            foreach (var kv in _matTwilight)
            {
                if (kv.Key == null) continue;
                kv.Key.SetColor("_ColorTwilight", kv.Value);
            }

            foreach (var kv in _fieldBaseline)
                if (kv.Key != null) kv.Key.solidPlanetStarLightIntensity = kv.Value;

            _matBaseline.Clear();
            _matAmbient.Clear();
            _matTwilight.Clear();
            _twilightBaselineByKey.Clear();
            _ambientBaselineByKey.Clear();
            _fieldBaseline.Clear();
            _entries.Clear();
            _hasWritten = false;
        }
    }
}
