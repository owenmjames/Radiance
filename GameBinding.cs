using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // Everything Radiance knows about Flight of Nova's own types.
    // ===================================================================
    // Nothing here is addressed by name. The game's classes are obfuscated
    // (fk, hc, xo, xz, vb) and those names move between builds, so each
    // type is identified by the shape of its public fields instead -- the
    // field names survive obfuscation because Unity needs them to
    // serialise scenes. This is the same approach Dynamic Sky has been
    // running on since 0.1, and it has survived every patch so far.
    //
    // Reads go through HarmonyLib FieldRef delegates rather than
    // FieldInfo.GetValue: compiled field loads, no boxing, no allocation.
    // Anything that fails to resolve degrades to null and the model treats
    // that source as absent rather than throwing.
    internal sealed class GameBinding
    {
        private readonly ManualLogSource _log;

        public GameBinding(ManualLogSource log) { _log = log; }

        // --- resolved types ---
        public Type SunType;       // fk  -- sun elevation, drives the star light
        public Type AtmoType;      // hc  -- fog/atmosphere manager, owns hc.planet
        public Type BodyType;      // xo  -- celestial body manager
        public Type EnvType;       // xz  -- environment root, owns the star object
        public Type ColourType;    // vb  -- the per-planet ambient colour tables
        public Type ForgeSkyType;  // bab -- owns planetForge_sky (SgtSky)

        // --- live instances ---
        public UnityEngine.Object SunSource, AtmoSource, BodySource, ColourSource, ForgeSkySource;
        public GameObject SunObject;
        public Light StarLight;

        // --- field access ---
        private AccessTools.FieldRef<object, float> _sun01, _altitude;
        private AccessTools.FieldRef<object, int> _activeIndex, _closestIndex;
        private AccessTools.FieldRef<object, GameObject> _planet;
        private AccessTools.FieldRef<object, GameObject[]> _locations, _localBodies;
        private AccessTools.FieldRef<object, CelestialBodyProperties[]> _bodies;
        private AccessTools.FieldRef<object, Color[]> _groundDay, _groundNight, _skyDay;
        private FieldInfo _fEngineRoot, _fSun, _fDayLight;

        public bool Ready => SunSource != null && AtmoSource != null;

        public float Sun01 => _sun01 != null && SunSource != null ? _sun01(SunSource) : 1f;
        public float Altitude => _altitude != null && AtmoSource != null ? _altitude(AtmoSource) : 0f;
        public int ActiveIndex => _activeIndex != null && BodySource != null ? _activeIndex(BodySource) : -1;
        public int ClosestIndex => _closestIndex != null && BodySource != null ? _closestIndex(BodySource) : -1;
        private AccessTools.FieldRef<object, GameObject> _spaceSky, _groundSky, _forgeSky;
        public GameObject GroundSky => _groundSky != null && AtmoSource != null ? _groundSky(AtmoSource) : null;
        public GameObject SpaceSky => _spaceSky != null && AtmoSource != null ? _spaceSky(AtmoSource) : null;
        public GameObject ForgeSky => _forgeSky != null && ForgeSkySource != null ? _forgeSky(ForgeSkySource) : null;
        public GameObject Planet => _planet != null && AtmoSource != null ? _planet(AtmoSource) : null;
        public GameObject[] Locations => _locations != null && BodySource != null ? _locations(BodySource) : null;
        public GameObject[] LocalBodies => _localBodies != null && BodySource != null ? _localBodies(BodySource) : null;

        // Which renderer draws the world you are at. The game ships two, and
        // they differ in a way that matters here: Legacy terrain is lit by
        // standard shaders that read the ambient probe, PlanetForge terrain
        // brings its own lighting and ignores it.
        // The short enum name of the world you are at -- N31, TOS, ASH and
        // so on. Readable, unlike the class names around it, because it is
        // an enum the game serialises.
        // Cache enum spellings by value, independent of scene and body lifetimes.
        // The owner type of these serialized enums changes across game builds.
        private static class Names<T> where T : struct, Enum
        {
            internal static readonly System.Collections.Generic.Dictionary<T,string> Values =
                new System.Collections.Generic.Dictionary<T,string>();
        }
        internal static string EnumName<T>(T value) where T : struct, Enum
        {
            var names=Names<T>.Values;
            if (!names.TryGetValue(value,out var name)) names[value]=name=value.ToString();
            return name;
        }

        public string ActiveBodyName
        {
            get
            {
                CelestialBodyProperties[] bodies = Bodies;
                int i = ActiveIndex;
                if (bodies == null || i < 0 || i >= bodies.Length || bodies[i] == null)
                    return "?";
                return EnumName(bodies[i].bodyName);
            }
        }

        public string ActiveTerrainSystem
        {
            get
            {
                CelestialBodyProperties[] bodies = Bodies;
                int i = ActiveIndex;
                if (bodies == null || i < 0 || i >= bodies.Length || bodies[i] == null)
                    return "?";
                return EnumName(bodies[i].terrainSystem);
            }
        }
        public CelestialBodyProperties[] Bodies => _bodies != null && BodySource != null ? _bodies(BodySource) : null;

        // The star direction. fk itself uses -transform.forward: a light's
        // forward is the direction light TRAVELS, so the negation points at
        // the star. Dynamic Sky validated this against the 0.4 logs, where
        // using the light's POSITION gave a sun sitting at the planet centre.
        public Vector3 StarDirection
        {
            get
            {
                Transform t = StarLight != null ? StarLight.transform
                            : SunObject != null ? SunObject.transform : null;
                return t != null ? -t.forward : Vector3.zero;
            }
        }

        // Per-body albedo tint. The game writes these tables into
        // RenderSettings.ambientSkyColor / ambientGroundColor every frame
        // and Unity ignores every one of them, because ambientMode is
        // Skybox and in that mode ambient comes from the cubemap. They are
        // authored, day/night aware, and completely inert -- which makes
        // them the closest thing to an art-directed albedo colour the game
        // has. Ground colour first: planetshine is reflected off terrain.
        public Color BodyTint(int index, float sunUp)
        {
            if (ColourSource == null || index < 0) return Color.white;

            Color[] day = _groundDay != null ? _groundDay(ColourSource) : null;
            Color[] night = _groundNight != null ? _groundNight(ColourSource) : null;
            if (day == null || index >= day.Length)
            {
                Color[] sky = _skyDay != null ? _skyDay(ColourSource) : null;
                if (sky == null || index >= sky.Length) return Color.white;
                return Normalise(sky[index]);
            }

            Color c = day[index];
            if (night != null && index < night.Length)
                c = Color.Lerp(night[index], c, Mathf.Clamp01(sunUp));
            return Normalise(c);
        }

        // The tables carry brightness as well as hue, and brightness is the
        // model's job. Take the hue and hand back a unit-ish colour.
        private static Color Normalise(Color c)
        {
            float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            if (m < 1e-4f) return Color.white;
            return new Color(c.r / m, c.g / m, c.b / m, 1f);
        }

        // ---------------------------------------------------------------
        // Resolution
        // ---------------------------------------------------------------
        public void ResolveTypes()
        {
            SunType = ResolveComponent("sun elevation source",
                "sun01", "nightTime", "lightIntensityOverSun01",
                "skyBrightnessOverSun01", "skyExposureOverSun01");

            AtmoType = ResolveComponent("fog/atmosphere manager",
                "nighTimeDetected", "nightAlpha", "currentDistFromSurface",
                "endOfAtmoAltitude");

            BodyType = ResolveComponent("celestial body manager",
                "bodiesProperties", "localBodies", "activeIndex",
                "closestIndex", "closestDist");

            EnvType = ResolveComponent("environment root",
                "sun", "planetRoot", "playerCharacter");

            ColourType = ResolveComponent("per-planet colour tables",
                "ambientSkyColorDay", "ambientSkyColorNight",
                "ambientGroundColorDay", "ambientGroundColorNight",
                "ambientEquatorColorDefault");

            ForgeSkyType = ResolveComponent("PlanetForge sky holder", "planetForge_sky");

            var flags = BindingFlags.Public | BindingFlags.Instance;

            if (SunType != null) _sun01 = Fast<float>(SunType.GetField("sun01", flags));
            if (AtmoType != null)
            {
                _altitude = Fast<float>(AtmoType.GetField("currentDistFromSurface", flags));
                var skyField = AtmoType.GetField("atmoFromSpace", flags);
                if (skyField != null && skyField.FieldType==typeof(GameObject)) _spaceSky=Fast<GameObject>(skyField);
                var groundField=AtmoType.GetField("atmoFromGround",flags);
                if (groundField!=null && groundField.FieldType==typeof(GameObject)) _groundSky=Fast<GameObject>(groundField);
                _planet = Fast<GameObject>(AtmoType.GetField("planet", flags));
                _fEngineRoot = AtmoType.GetField("engineRoot", flags);
            }
            if (BodyType != null)
            {
                _bodies = Fast<CelestialBodyProperties[]>(BodyType.GetField("bodiesProperties", flags));
                _locations = Fast<GameObject[]>(BodyType.GetField("realPlanetLocations", flags));
                _localBodies = Fast<GameObject[]>(BodyType.GetField("localBodies", flags));
                _activeIndex = Fast<int>(BodyType.GetField("activeIndex", flags));
                _closestIndex = Fast<int>(BodyType.GetField("closestIndex", flags));
            }
            if (EnvType != null) _fSun = EnvType.GetField("sun", flags);
            if (ColourType != null)
            {
                _groundDay = Fast<Color[]>(ColourType.GetField("ambientGroundColorDay", flags));
                _groundNight = Fast<Color[]>(ColourType.GetField("ambientGroundColorNight", flags));
                _skyDay = Fast<Color[]>(ColourType.GetField("ambientSkyColorDay", flags));
            }
            if (ForgeSkyType != null)
                _forgeSky = Fast<GameObject>(ForgeSkyType.GetField("planetForge_sky", flags));
        }

        public bool ResolveInstances()
        {
            if (SunType == null || AtmoType == null) return false;

            SunSource = FindLive(SunType);
            AtmoSource = FindLive(AtmoType);
            if (BodyType != null) BodySource = FindLive(BodyType);
            if (ColourType != null) ColourSource = FindLive(ColourType);
            if (ForgeSkyType != null) ForgeSkySource = FindLive(ForgeSkyType);

            if (SunSource == null || AtmoSource == null) return false;

            ResolveStar();
            return true;
        }

        // xz owns the star object, reached through hc.engineRoot -- the same
        // route fk takes. The Light itself hangs off a small holder
        // component with a single public 'dayLight' GameObject, found by
        // looking at what is actually on the star object rather than by
        // searching the assembly for a type with that field.
        private void ResolveStar()
        {
            if (SunObject == null && EnvType != null && _fSun != null)
            {
                GameObject root = _fEngineRoot != null
                    ? _fEngineRoot.GetValue(AtmoSource) as GameObject : null;
                Component env = root != null ? root.GetComponent(EnvType) : null;
                if (env == null) env = FindLive(EnvType) as Component;
                if (env != null) SunObject = _fSun.GetValue(env) as GameObject;
            }

            if (SunObject == null || StarLight != null) return;

            foreach (Component c in SunObject.GetComponents<Component>())
            {
                if (c == null) continue;
                FieldInfo f = c.GetType().GetField("dayLight",
                    BindingFlags.Public | BindingFlags.Instance);
                if (f == null || f.FieldType != typeof(GameObject)) continue;

                _fDayLight = f;
                var holder = f.GetValue(c) as GameObject;
                if (holder != null) StarLight = holder.GetComponent<Light>();
                break;
            }

            if (StarLight == null)
                StarLight = SunObject.GetComponentInChildren<Light>();

            _log.LogInfo(StarLight != null
                ? $"Star light resolved: '{StarLight.name}' type={StarLight.type} " +
                  $"intensity={StarLight.intensity:F3}"
                : "Star light NOT resolved; the eclipse adapter will stay off.");
        }

        // ---------------------------------------------------------------
        public Type ResolveComponent(string label, params string[] fields)
        {
            Type match = null;
            int count = 0;

            foreach (Type t in typeof(CelestialBodyProperties).Assembly.GetTypes())
            {
                if (t == null || t.IsAbstract || !typeof(Component).IsAssignableFrom(t)) continue;

                bool all = true;
                foreach (string f in fields)
                {
                    if (t.GetField(f, BindingFlags.Public | BindingFlags.Instance) == null)
                    {
                        all = false;
                        break;
                    }
                }
                if (!all) continue;

                count++;
                match = t;
            }

            string sig = string.Join(", ", fields);
            if (count == 1)
            {
                _log.LogInfo($"Resolved {label}: '{match.Name}'");
                return match;
            }

            _log.LogWarning(count == 0
                ? $"No component matches {label} {{{sig}}}."
                : $"{label} {{{sig}}} is ambiguous -- {count} types match.");
            return null;
        }

        public static UnityEngine.Object FindLive(Type t)
        {
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t))
            {
                var c = o as Component;
                if (c != null && c.gameObject.activeInHierarchy) return o;
            }
            return null;
        }

        public static AccessTools.FieldRef<object, T> Fast<T>(FieldInfo f)
        {
            if (f == null) return null;
            try { return AccessTools.FieldRefAccess<object, T>(f); }
            catch (Exception) { return null; }
        }
    }
}
