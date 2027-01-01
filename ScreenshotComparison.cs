using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private bool _stockPhoto, _keepShip;
        private Light _photoStar;
        private float _originalIntensity;
        private event System.Action<bool> PhotoAtmosphere;

        // Harmony keeps this snapshot per invocation, including secondary cameras.
        private struct PhotoGrade
        {
            public Bloom.Pass pass;
            public float brightness, contrast, amount;
            public bool active;
        }

        private static void PhotoGradePrefix(object __instance, ref RenderTexture __0,
            ref RenderTexture __1, out PhotoGrade __state)
        {
            __state = default;
            if (!_gradeLive || __instance == null) return;
            __state.active = true;
            __state.brightness = _rBrightness(__instance);
            if (_rContrast != null) __state.contrast = _rContrast(__instance);
            if (_rAmount != null) __state.amount = _rAmount(__instance);
            GraderPrefix(__instance, ref __0, ref __1, out __state.pass);
        }

        private static void PhotoGradePostfix(object __instance, RenderTexture __0, PhotoGrade __state)
        {
            if (!__state.active) return;
            try { GraderPostfix(__instance, __0, __state.pass); }
            finally
            {
                _rBrightness(__instance) = __state.brightness;
                if (_rContrast != null) _rContrast(__instance) = __state.contrast;
                if (_rAmount != null) _rAmount(__instance) = __state.amount;
                _tonemap?.ReturnPhotoLut(__instance);
            }
        }

        // Update has already detached the previous frame's HDR stack. Switch before
        // LateUpdate writes any of this frame's lighting or camera settings.
        private bool ComparisonFrame()
        {
            if (!_armed) return false;
            bool desktop = DesktopOnly();
            if (desktop)
            {
                if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.V))
                    SetStockPhoto(!_stockPhoto);
                if (Input.GetKey(KeyCode.LeftAlt))
                {
                    if (Input.GetKeyDown(KeyCode.P) && (_paused || Time.timeScale > 0f))
                        PauseFlight(!_paused);
                    if (Input.GetKeyDown(KeyCode.U))
                    {
                        _keepShip = _clean = !_clean;
                        _refreshClean = 0;
                        if (_clean) RefreshClean();
                        else RestoreClean();
                    }
                }
            }
            if (!_stockPhoto)
            {
                // The game may not have run a patched intensity writer yet.
                if (_photoStar != _binding.StarLight)
                {
                    _photoStar = _binding.StarLight;
                    if (_photoStar) _originalIntensity = _photoStar.intensity;
                }
                return false;
            }
            if (!desktop)
            {
                SetStockPhoto(false);
                return false;
            }
            if (ValidStack()) ApplySurvey();
            return true;
        }

        private void SetStockPhoto(bool stock)
        {
            _stockPhoto = stock;
            PhotoAtmosphere?.Invoke(stock);
            if (_probeSphere) _probeSphere.SetActive(!stock);
            Logger.LogInfo(stock ? "View: stock graphics" : "View: Radiance");
            if (!stock)
            {
                _nextAtmoDiscover = _nextPlanetDiscover = _nextAirRushScan = 0f;
                _nextScan = _nextHudSearch = 0f;
                _meterFrames = _meterEvery;
                return;
            }

            _gradeLive = _meterWanted = _bloomWanted = _tonemapWanted = false;
            RestorePlanetShaders();
            _clouds?.Restore();
            RestoreExternalHud();
            RestoreAirRush();
            Probe.Restore();
            _planetLighting.Restore();
            _atmosphere.Restore();
            _sky.Restore(_binding);
            _fog.Restore();
            foreach (var entry in _skyboxBaseline)
                if (entry.Key) entry.Key.SetFloat("_Exposure", entry.Value);
            _skyboxBaseline.Clear();

            var light = _binding.StarLight;
            if (light && light == _photoStar)
                light.intensity = _stockStarIntensity >= 0f ? _stockStarIntensity : _originalIntensity;
            if (_driveAmbient && _baselineCaptured)
            {
                RenderSettings.ambientProbe = _baselineProbe;
                RenderSettings.ambientMode = _stockAmbientMode;
                RenderSettings.ambientIntensity = _gameAmbientIntensity >= 0f
                    ? _gameAmbientIntensity : _stockAmbientIntensity;
                _ambientHandedBack = true;
            }
        }
    }
}
