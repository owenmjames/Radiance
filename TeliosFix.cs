using System;
using System.Collections;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;

namespace Radiance
{
    // Folded-in port of TeliosAtmosphereFix (v1.3.1):
    //   1. Rebalances Telios's thin Mars-like CO2 atmosphere:
    //        rho0 = 1.196 / 60 = 0.01993 kg/m^3, H = 60000 / |ln(0.00055)| = 7994 m
    //        space threshold = 65,593 m
    //   2. Moves MEREEK station from 75 km to a 150 km circular orbit and
    //      updates its displayed short name (e.g. MER-75 -> MER-150) and markers.
    //
    // Resolves game manager components semantically by their public Unity-serialized
    // field names so minor game updates do not break compilation.
    public partial class RadiancePlugin
    {
        private const float TeliosGravG = 6.67384e-11f;
        private const string MereekStationName = "MEREEK";

        private ConfigEntry<bool> _teliosFixEnabled;
        private ConfigEntry<float> _mereekTargetAlt;
        private bool _teliosAtmoPatched, _mereekPatched;

        private void BindTeliosConfig()
        {
            _teliosFixEnabled = Config.Bind("Telios", "EnableAtmosphereAndMereekFix", true,
                "Fold in TeliosAtmoFix: rebalance Telios to a thin Mars-like atmosphere " +
                "(rho0=0.0199 kg/m^3, H=8 km, space=65.6 km) and move MEREEK station to 150 km. " +
                "Disable standalone TeliosAtmoFix.dll if this is enabled.");
            _mereekTargetAlt = Config.Bind("Telios", "MereekTargetAltitudeMeters", 150000f,
                "Target circular orbital altitude (m) for MEREEK station around Telios.");
        }

        private IEnumerator ApplyTeliosFixRoutine()
        {
            if (_teliosFixEnabled == null || !_teliosFixEnabled.Value) yield break;

            int attempts = 0;
            const int maxAttempts = 3000; // ~5 min at 0.1 s cadence
            const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;

            Type orbitalType = null, engineType = null, infoType = null, temoinType = null;
            MethodInfo repositionMethod = null;
            bool typesSearched = false;

            while ((!_teliosAtmoPatched || !_mereekPatched) && attempts < maxAttempts)
            {
                CelestialBodyProperties teliosBody = null;
                var allBodies = Resources.FindObjectsOfTypeAll<CelestialBodyProperties>();
                for (int i = 0; i < allBodies.Length; i++)
                {
                    var body = allBodies[i];
                    if (body != null && body.name != null &&
                        body.name.IndexOf("TELIOS", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        teliosBody = body;
                        if (!_teliosAtmoPatched)
                        {
                            ApplyTeliosAtmosphereValues(body);
                            _teliosAtmoPatched = true;
                        }
                        break;
                    }
                }

                if (!_mereekPatched && teliosBody != null)
                {
                    if (!typesSearched)
                    {
                        typesSearched = true;
                        orbitalType = _binding.ResolveComponent("orbital station manager",
                            "orbitalObject", "orbitalLaunchAltitude", "orbitalLaunchForce",
                            "orbitalDeltaLongitudeOneSec", "orbitalStationLongitude", "orbitalTemoin");
                        engineType = _binding.EnvType;
                        infoType = _binding.ResolveComponent("orbital station info",
                            "objectName", "objectShortName", "marker_name");
                        temoinType = _binding.ResolveComponent("orbital station marker",
                            "marker_name", "name_noZTest");
                        if (engineType != null)
                        {
                            repositionMethod = engineType.GetMethod("klx", pub, null,
                                new[] { typeof(GameObject), typeof(float), typeof(float), typeof(float), typeof(float) },
                                null);
                            if (repositionMethod == null)
                                Logger.LogWarning("TeliosFix: engine immediate reposition method not found; MEREEK will take its 150 km orbit on next load/body switch.");
                        }
                    }

                    if (orbitalType != null && infoType != null)
                    {
                        var managers = Resources.FindObjectsOfTypeAll(orbitalType);
                        var engines = engineType != null ? Resources.FindObjectsOfTypeAll(engineType) : Array.Empty<UnityEngine.Object>();
                        var engine = engines.Length > 0 ? engines[0] : null;
                        for (int i = 0; i < managers.Length; i++)
                        {
                            if (managers[i] != null && PatchMereekStation(
                                managers[i], orbitalType, infoType, temoinType,
                                engine, repositionMethod, teliosBody, _mereekTargetAlt.Value))
                            {
                                _mereekPatched = true;
                                break;
                            }
                        }
                    }
                }

                if (!_teliosAtmoPatched || !_mereekPatched)
                {
                    attempts++;
                    yield return new WaitForSeconds(0.1f);
                }
            }

            if (!_teliosAtmoPatched)
                Logger.LogWarning("TeliosFix: Telios CelestialBodyProperties not found.");
            if (!_mereekPatched)
                Logger.LogWarning("TeliosFix: MEREEK station not found in orbitalObject[].");
        }

        private void ApplyTeliosAtmosphereValues(CelestialBodyProperties body)
        {
            body.atmo_airDensity_Divisor = 60f;
            body.atmo_airDensity_PowDivisor = 60000f;
            body.flightMode_Space_AltitudeThreshold = 65593f;
            body.situation_Space_AltitudeThreshold = 65593f;
            body.physicsZDM_altitudeThreshold = 140464f;
            body.instruments_atmoAltLowerThreshold = 26593f;
            body.instruments_atmoAltUpperThreshold = 70000f;
            body.windball_velocityMarker_AltThreshold = 26593f;
            body.verticalSpeed_display_AltThreshold = 70000f;
            body.visualWind_AirParticles_AltThreshold = 17593f;
            body.airHullEffect_AltThreshold = 29593f;
            body.windSound_AltitudeThreshold = 29593f;
            Logger.LogInfo($"TeliosFix: atmosphere rebalance applied to '{body.name}' (divisor=60, powDivisor=60000, space=65.6 km).");
        }

        private bool PatchMereekStation(
            object manager, Type orbitalType, Type infoType, Type temoinType,
            object engine, MethodInfo repositionMethod,
            CelestialBodyProperties teliosBody, float targetAltitude)
        {
            const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;
            var objects = orbitalType.GetField("orbitalObject", pub)?.GetValue(manager) as GameObject[];
            var alts = orbitalType.GetField("orbitalLaunchAltitude", pub)?.GetValue(manager) as float[];
            var forces = orbitalType.GetField("orbitalLaunchForce", pub)?.GetValue(manager) as float[];
            var dLon = orbitalType.GetField("orbitalDeltaLongitudeOneSec", pub)?.GetValue(manager) as float[];
            var lons = orbitalType.GetField("orbitalStationLongitude", pub)?.GetValue(manager) as float[];
            var temoins = orbitalType.GetField("orbitalTemoin", pub)?.GetValue(manager) as GameObject[];
            if (objects == null || alts == null || forces == null || dLon == null ||
                teliosBody == null || teliosBody.radius <= 0f || teliosBody.mass <= 0f)
                return false;

            var fObjName = infoType.GetField("objectName", pub);
            var fShortName = infoType.GetField("objectShortName", pub);
            var fInfoMarker = infoType.GetField("marker_name", pub);
            if (fObjName == null) return false;

            int index = -1;
            GameObject stationObj = null;
            Component info = null;
            for (int i = 0; i < objects.Length; i++)
            {
                var candidate = objects[i];
                if (!candidate) continue;
                var cInfo = candidate.GetComponent(infoType);
                if (!cInfo) continue;
                string name = fObjName.GetValue(cInfo) as string;
                if (name != null && name.Equals(MereekStationName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    stationObj = candidate;
                    info = cInfo;
                    break;
                }
            }
            if (index < 0 || index >= alts.Length || index >= forces.Length || index >= dLon.Length)
                return false;

            float oldAlt = alts[index];
            float orbitalRadius = teliosBody.radius + targetAltitude;
            float orbitalVelocity = Mathf.Sqrt(TeliosGravG * teliosBody.mass / orbitalRadius);
            float period = 2f * Mathf.PI * Mathf.Sqrt(
                orbitalRadius * orbitalRadius * orbitalRadius / (TeliosGravG * teliosBody.mass));
            float deltaLon = 360f / period;

            alts[index] = targetAltitude;
            forces[index] = orbitalVelocity;
            dLon[index] = deltaLon;

            bool isActiveAtTelios =
                _binding.Bodies != null &&
                _binding.ActiveIndex >= 0 &&
                _binding.ActiveIndex < _binding.Bodies.Length &&
                _binding.Bodies[_binding.ActiveIndex] == teliosBody;

            bool repositioned = false;
            if (isActiveAtTelios && stationObj.activeSelf && engine != null && repositionMethod != null &&
                lons != null && index < lons.Length)
            {
                repositionMethod.Invoke(engine, new object[] { stationObj, orbitalVelocity, orbitalRadius, lons[index], 0f });
                repositioned = true;
            }

            string oldShort = fShortName?.GetValue(info) as string;
            string newShort = DeriveStationShortName(oldShort, targetAltitude);
            if (fShortName != null) fShortName.SetValue(info, newShort);

            var infoMarker = fInfoMarker?.GetValue(info) as GameObject;
            SetAnyText(infoMarker, newShort);

            if (temoinType != null && temoins != null && index < temoins.Length && temoins[index])
            {
                var temoin = temoins[index].GetComponent(temoinType);
                if (temoin != null)
                {
                    SetAnyText(temoinType.GetField("marker_name", pub)?.GetValue(temoin) as GameObject, newShort);
                    SetAnyText(temoinType.GetField("name_noZTest", pub)?.GetValue(temoin) as GameObject, newShort);
                }
            }

            Logger.LogInfo(
                $"TeliosFix: MEREEK patched [{index}] {oldAlt / 1000f:F1} km -> {targetAltitude / 1000f:F1} km " +
                $"('{oldShort}' -> '{newShort}', v={orbitalVelocity:F1} m/s, T={period:F1} s, " +
                $"dlon={deltaLon:F6} deg/s, repositioned={repositioned}).");
            return true;
        }

        private static string DeriveStationShortName(string oldShortName, float newAltitudeMeters)
        {
            if (string.IsNullOrEmpty(oldShortName)) return oldShortName;
            int lastDash = oldShortName.LastIndexOf('-');
            if (lastDash < 0) return oldShortName;
            return $"{oldShortName.Substring(0, lastDash)}-{Mathf.RoundToInt(newAltitudeMeters / 1000f)}";
        }

        private static void SetAnyText(GameObject go, string value)
        {
            if (!go || value == null) return;
            var comps = go.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                var c = comps[i];
                if (!c) continue;
                string tn = c.GetType().Name;
                if (tn != "TextMeshProUGUI" && tn != "TextMeshPro" && tn != "Text") continue;
                var prop = c.GetType().GetProperty("text");
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(c, value, null);
                    return;
                }
            }
        }
    }
}
