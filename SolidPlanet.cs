using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private const string StockPlanetShaderName = "ProceduralPlanets/SolidPlanetGamma_III";
        private const string CustomPlanetOpaqueName = "Radiance/SolidPlanet";
        private const string CustomPlanetFadeName = "Radiance/SolidPlanetFade";

        private AssetBundle _planetBundle;
        private Shader _planetOpaque, _planetFade;
        private bool _planetBundleAttempted, _planetShaderFailed;
        private bool _usePlanetShader = true;
        private readonly Dictionary<Material, Shader> _stockPlanetShaders = new Dictionary<Material, Shader>();

        private bool EnsurePlanetShaders()
        {
            if (!_usePlanetShader || _planetShaderFailed || _stockPhoto) return false;
            if (_planetOpaque && _planetFade) return true;
            if (_planetBundleAttempted) return false;
            _planetBundleAttempted = true;
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(Info.Location), "RadianceBloom", "SolidPlanet.bundle");
                if (!File.Exists(path))
                {
                    Logger.LogWarning($"SolidPlanet bundle missing at {path}; keeping stock {StockPlanetShaderName}.");
                    _planetShaderFailed = true;
                    return false;
                }
                _planetBundle = AssetBundle.LoadFromFile(path);
                if (!_planetBundle)
                {
                    Logger.LogWarning($"Failed to load SolidPlanet bundle from {path}; keeping stock {StockPlanetShaderName}.");
                    _planetShaderFailed = true;
                    return false;
                }
                var opaque = _planetBundle.LoadAsset<Shader>("assets/radiance/solidplanet.shader");
                var fade = _planetBundle.LoadAsset<Shader>("assets/radiance/solidplanetfade.shader");
                if (!opaque || !fade || !opaque.isSupported || !fade.isSupported)
                {
                    Logger.LogWarning($"SolidPlanet shaders invalid or unsupported (opaque={opaque?.isSupported}, fade={fade?.isSupported}); keeping stock {StockPlanetShaderName}.");
                    UnloadPlanetBundle();
                    _planetShaderFailed = true;
                    return false;
                }
                _planetOpaque = opaque;
                _planetFade = fade;
                Logger.LogInfo($"Loaded custom planet shaders: {opaque.name} (ZWrite On), {fade.name} (ZWrite Off).");
                return true;
            }
            catch (Exception e)
            {
                Logger.LogWarning($"SolidPlanet shader load failed; keeping stock {StockPlanetShaderName}. {e}");
                UnloadPlanetBundle();
                _planetShaderFailed = true;
                return false;
            }
        }

        private bool UsingCustomPlanetShader(Material m)
        {
            if (!m) return false;
            var s = m.shader;
            return s && (s == _planetOpaque || s == _planetFade);
        }

        private bool IsPlanetFading(Renderer r)
        {
            var m = r ? r.sharedMaterial : null;
            return m && _planetFade && m.shader == _planetFade;
        }

        private bool ApplyPlanetShader(Renderer r, bool fading)
        {
            if (!r) return false;
            var m = r.sharedMaterial;
            if (!m) return false;
            if (!_usePlanetShader || _stockPhoto)
            {
                RestorePlanetMaterial(m);
                return false;
            }
            var cur = m.shader;
            if (!cur) return false;
            bool isStock = cur.name == StockPlanetShaderName;
            bool isCustom = cur == _planetOpaque || cur == _planetFade;
            if (!isStock && !isCustom) return false;
            if (!EnsurePlanetShaders()) return false;
            if (isStock && !_stockPlanetShaders.ContainsKey(m))
                _stockPlanetShaders[m] = cur;
            Shader target = fading ? _planetFade : _planetOpaque;
            if (cur != target)
            {
                int q = m.renderQueue;
                m.shader = target;
                m.renderQueue = q;
            }
            return true;
        }

        private void RestorePlanetMaterial(Material m)
        {
            if (!m || !_stockPlanetShaders.TryGetValue(m, out var orig)) return;
            int q = m.renderQueue;
            if (orig) m.shader = orig;
            m.renderQueue = q;
            _stockPlanetShaders.Remove(m);
        }

        private void RestorePlanetShaders()
        {
            if (_stockPlanetShaders.Count == 0) return;
            foreach (var kv in _stockPlanetShaders)
            {
                var m = kv.Key;
                if (!m || !kv.Value) continue;
                int q = m.renderQueue;
                m.shader = kv.Value;
                m.renderQueue = q;
            }
            _stockPlanetShaders.Clear();
        }

        private void UnloadPlanetBundle()
        {
            RestorePlanetShaders();
            _planetOpaque = _planetFade = null;
            if (_planetBundle)
            {
                _planetBundle.Unload(true);
                _planetBundle = null;
            }
        }
    }
}
