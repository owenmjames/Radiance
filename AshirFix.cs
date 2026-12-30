using System;
using System.Collections;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;

namespace Radiance
{
    // Folded-in port of AshirAtmoRemoval (v8.1.0), resolving proxy/shell types
    // semantically so minor game updates do not break compilation.
    //
    // Ashir is airless yet renders an atmosphere at three separate ranges:
    //   1. Close range (SgtSky shell): flatten skyFogDensityOverAltitude and zero
    //      sky_density / sky_height on PlanetForgeVisualData. Do NOT collapse
    //      sky_innerMeshRadius — it feeds SgtSky -> sun01 on PlanetForge worlds,
    //      and collapsing it removes Ashir's night side.
    //   2. Mid range (solidPlanetFullScale halo): push
    //      PF_altitudeToEnableSolidPlanetAtmo to 1e12 and flatten
    //      solidPlanetAtmoAlphaOverAltitude so the game's 0.5 s check keeps it off.
    //   3. Far range (>7,100 km local-body proxy): disable externalAtmosphere on
    //      the pooled proxy whose planetName == "ASHIR".
    public partial class RadiancePlugin
    {
        private const string AshirTargetBodyName = "ASHIR";
        private const float AshirNeverEnable = 1e12f;

        private ConfigEntry<bool> _ashirFixEnabled;
        private bool _ashirDataPatched, _ashirProxyPatched;

        private void BindAshirConfig()
        {
            _ashirFixEnabled = Config.Bind("Ashir", "RemoveAtmosphere", true,
                "Fold in AshirAtmoRemoval: remove Ashir's stock atmosphere at close, mid, " +
                "and far (>7,100 km proxy) ranges while preserving its night side. " +
                "Disable standalone AshirAtmoRemoval.dll if this is enabled.");
        }

        private IEnumerator ApplyAshirFixRoutine()
        {
            if (_ashirFixEnabled == null || !_ashirFixEnabled.Value) yield break;

            const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;
            Type proxyType = null, shellType = null;
            FieldInfo fPlanetName = null, fPlanetObj = null, fExtAtmo = null;
            bool typesSearched = false;

            for (int attempt = 0; attempt < 600 && (!_ashirDataPatched || !_ashirProxyPatched); attempt++)
            {
#if SCREENSHOT_BUILD
                while (_stockPhoto) yield return null;
#endif
                if (!_ashirDataPatched)
                {
                    var allBodies = Resources.FindObjectsOfTypeAll<CelestialBodyProperties>();
                    for (int i = 0; i < allBodies.Length; i++)
                    {
                        var body = allBodies[i];
                        if (body != null && body.fullBodyName.ToString() == AshirTargetBodyName)
                        {
                            ApplyAshirAtmosphereData(body);
                            _ashirDataPatched = true;
                            break;
                        }
                    }
                }

                if (!_ashirProxyPatched && _ashirDataPatched)
                {
                    if (!typesSearched)
                    {
                        typesSearched = true;
                        proxyType = _binding.ResolveComponent("local-body proxy",
                            "planetName", "planetObject", "atmoPlanet_far", "atmoPlanet_close");
                        shellType = _binding.ResolveComponent("planet shell",
                            "externalAtmosphere", "testDirLight");
                        fPlanetName = proxyType?.GetField("planetName", pub);
                        fPlanetObj = proxyType?.GetField("planetObject", pub);
                        fExtAtmo = shellType?.GetField("externalAtmosphere", pub);
                    }

                    if (proxyType != null && shellType != null &&
                        fPlanetName != null && fPlanetObj != null && fExtAtmo != null)
                    {
                        int patched = 0;
                        foreach (var proxy in Resources.FindObjectsOfTypeAll(proxyType))
                        {
                            if (proxy == null) continue;
                            if (fPlanetName.GetValue(proxy) as string != AshirTargetBodyName) continue;
                            var planetObj = fPlanetObj.GetValue(proxy) as GameObject;
                            if (planetObj == null) continue;
                            var shell = planetObj.GetComponent(shellType);
                            if (shell == null) continue;
                            var extAtmo = fExtAtmo.GetValue(shell) as GameObject;
                            if (extAtmo == null) continue;

                            var mr = extAtmo.GetComponent<MeshRenderer>();
#if SCREENSHOT_BUILD
                            bool active = extAtmo.activeSelf, visible = mr && mr.enabled;
                            PhotoAtmosphere += stock =>
                            {
                                if (mr) mr.enabled = stock && visible;
                                if (extAtmo) extAtmo.SetActive(stock && active);
                            };
#endif
                            if (mr != null) mr.enabled = false;
                            extAtmo.SetActive(false);
                            patched++;
                        }

                        if (patched > 0)
                        {
                            _ashirProxyPatched = true;
                            Logger.LogInfo($"AshirFix: disabled {patched} far-range proxy atmosphere object(s).");
                        }
                    }
                }

                if (!_ashirDataPatched || !_ashirProxyPatched)
                    yield return new WaitForSeconds(0.5f);
            }

            if (!_ashirDataPatched)
                Logger.LogWarning("AshirFix: Ashir CelestialBodyProperties not found.");
            if (!_ashirProxyPatched)
                Logger.LogWarning("AshirFix: far-range proxy atmosphere for ASHIR not found.");
        }

        private void ApplyAshirAtmosphereData(CelestialBodyProperties ashir)
        {
#if SCREENSHOT_BUILD
            var threshold = ashir.PF_altitudeToEnableSolidPlanetAtmo;
            var halo = ashir.solidPlanetAtmoAlphaOverAltitude;
            var fog = ashir.skyFogDensityOverAltitude;
            var zero = AnimationCurve.Constant(0f, 1f, 0f);
            PhotoAtmosphere += stock =>
            {
                if (!ashir) return;
                ashir.PF_altitudeToEnableSolidPlanetAtmo = stock ? threshold : AshirNeverEnable;
                ashir.solidPlanetAtmoAlphaOverAltitude = stock ? halo : zero;
                ashir.skyFogDensityOverAltitude = stock ? fog : zero;
            };
#endif
            // Mid-range halo.
            ashir.PF_altitudeToEnableSolidPlanetAtmo = AshirNeverEnable;
            ashir.solidPlanetAtmoAlphaOverAltitude = AnimationCurve.Constant(0f, 1f, 0f);

            // Close-range SgtSky density curve.
            ashir.skyFogDensityOverAltitude = AnimationCurve.Constant(0f, 1f, 0f);

            // Close-range visual data: zero thickness/density, preserve sky_innerMeshRadius.
            int index = ashir.PF_terrain_visualDataIndex;
            bool visualPatched = false;
            float keptRadius = -1f;
            if (index >= 0)
            {
                string wanted = "PlanetForgeVisualData_" + index;
                var datas = Resources.FindObjectsOfTypeAll<PlanetForgeVisualData>();
                for (int i = 0; i < datas.Length; i++)
                {
                    var data = datas[i];
                    if (data != null && data.name == wanted)
                    {
#if SCREENSHOT_BUILD
                        var height = data.sky_height;
                        var density = data.sky_density;
                        PhotoAtmosphere += stock =>
                        {
                            if (!data) return;
                            data.sky_height = stock ? height : 1f;
                            data.sky_density = stock ? density : 0f;
                        };
#endif
                        data.sky_height = 1f;
                        data.sky_density = 0f;
                        keptRadius = data.sky_innerMeshRadius;
                        visualPatched = true;
                        break;
                    }
                }
            }

            Logger.LogInfo($"AshirFix: mid/close atmosphere removed on '{ashir.name}' " +
                           $"(visualData={(visualPatched ? $"patched, preserved sky_innerMeshRadius={keptRadius}" : "missing")}).");
        }
    }
}
