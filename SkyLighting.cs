using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // The other sky.
    // ===================================================================
    // RenderSettings.skybox is not the only thing drawing stars. fk holds a
    // Space Graphics Toolkit sky object and writes two floats into it every
    // frame from its own curves:
    //
    //     sky.<brightness> = skyBrightnessOverSun01.Evaluate(sun01)
    //     sky.<exposure>   = skyExposureOverSun01.Evaluate(sun01)
    //
    // Those are a second, parallel exposure control for the sky, driven by
    // sun elevation alone and rewritten every frame. Anything Radiance
    // writes to the skybox material is irrelevant to whatever this layer
    // draws -- which is why the stars refuse to go out no matter how far
    // the exposure stops down.
    //
    // The SGT field names are obfuscated, so they are identified by what
    // FEEDS them instead: the curve fields on fk keep their readable names,
    // so the IL is scanned for "load this curve, evaluate it, store into
    // that field" and the target field is whichever one receives it. Robust
    // to the SGT names changing, and it tells brightness from exposure
    // without either being hardcoded.
    internal sealed class SkyLighting
    {
        private readonly ManualLogSource _log;
        public SkyLighting(ManualLogSource log) { _log = log; }

        private FieldInfo _skyField;                 // fk -> the SGT sky instance
        private FieldInfo _brightness, _exposure;    // fields on that instance

        // Reflection with boxing, every frame, for two floats. Compiled
        // accessors instead -- same pattern the binding uses elsewhere.
        private AccessTools.FieldRef<object, object> _skyRef;
        private AccessTools.FieldRef<object, float> _brightnessRef, _exposureRef;
        private float _stockBrightness = -1f, _stockExposure = -1f;
        private float _lastBrightness = -1f, _lastExposure = -1f;

        public bool Resolved => _skyField != null && (_brightness != null || _exposure != null);
        public string BrightnessName => _brightness != null ? _brightness.Name : "-";
        public string ExposureName => _exposure != null ? _exposure.Name : "-";
        public float LiveBrightness { get; private set; } = -1f;
        public float StockBrightness => _stockBrightness;

        public bool Resolve(GameBinding g)
        {
            if (_skyField != null) return Resolved;
            if (g.SunType == null) return false;

            // The sky object is a private field on fk whose type comes from
            // the Space Graphics Toolkit assembly.
            foreach (FieldInfo f in g.SunType.GetFields(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType == null || f.FieldType.Name.IndexOf("Sgt",
                        StringComparison.OrdinalIgnoreCase) < 0) continue;
                _skyField = f;
                break;
            }

            if (_skyField == null)
            {
                _log.LogInfo("No SGT sky object on the sun manager; the skybox material is " +
                             "the only sky layer.");
                return false;
            }

            FindTargets(g.SunType);

            _skyRef = GameBinding.Fast<object>(_skyField);
            if (_brightness != null) _brightnessRef = GameBinding.Fast<float>(_brightness);
            if (_exposure != null) _exposureRef = GameBinding.Fast<float>(_exposure);

            _log.LogInfo($"SGT sky '{_skyField.FieldType.Name}': brightness field=" +
                         $"'{BrightnessName}', exposure field='{ExposureName}'.");
            return Resolved;
        }

        // "Which field does skyBrightnessOverSun01 end up in?" answered by
        // reading the code that does it.
        private void FindTargets(Type sunType)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static |
                                     BindingFlags.Public | BindingFlags.NonPublic |
                                     BindingFlags.DeclaredOnly;

            foreach (MethodInfo m in sunType.GetMethods(all))
            {
                if (m.IsAbstract || m.ContainsGenericParameters) continue;

                string pending = null;
                try
                {
                    if (m.GetMethodBody() == null) continue;

                    foreach (var pair in PatchProcessor.ReadMethodBody(m))
                    {
                        var field = pair.Value as FieldInfo;
                        var called = pair.Value as MethodInfo;
                        if (pending != null && called != null && called.DeclaringType == _skyField.FieldType
                            && called.ReturnType == typeof(void) && called.GetParameters().Length == 1
                            && called.GetParameters()[0].ParameterType == typeof(float) && called.GetMethodBody() != null)
                        {
                            var writes = PatchProcessor.ReadMethodBody(called).Where(i => i.Key == OpCodes.Stfld)
                                .Select(i => i.Value as FieldInfo).Where(f => f != null
                                    && f.DeclaringType == _skyField.FieldType && f.FieldType == typeof(float)).Distinct().ToArray();
                            if (writes.Length == 1)
                            {
                                if (pending == "brightness" && _brightness == null) _brightness = writes[0];
                                else if (pending == "exposure" && _exposure == null) _exposure = writes[0];
                                pending = null;
                            }
                        }
                        if (field == null) continue;

                        if (field.Name == "skyBrightnessOverSun01") { pending = "brightness"; continue; }
                        if (field.Name == "skyExposureOverSun01") { pending = "exposure"; continue; }

                        if (pending == null || field.FieldType != typeof(float)) continue;
                        if (field.DeclaringType != _skyField.FieldType) continue;

                        if (pending == "brightness" && _brightness == null) _brightness = field;
                        else if (pending == "exposure" && _exposure == null) _exposure = field;
                        pending = null;
                    }
                }
                catch
                {
                    // Unreadable body; nothing to learn from it.
                }
            }
        }

        // The game rewrites these every frame from its curves, so the stock
        // value is whatever is there that we did not put there. Same
        // inference Dynamic Sky ran on ambient for six versions: if the live
        // value is the one we wrote, the game has not refreshed it.
        public void Apply(GameBinding g, float renderScale, bool alsoExposure)
        {
            if (!Resolved || g.SunSource == null) return;

            object sky = _skyRef != null ? _skyRef(g.SunSource) : _skyField.GetValue(g.SunSource);
            if (sky == null) return;

            if (_brightness != null)
            {
                float live = _brightnessRef != null
                    ? _brightnessRef(sky) : (float)_brightness.GetValue(sky);
                if (_lastBrightness < 0f || Mathf.Abs(live - _lastBrightness) > 1e-6f)
                    _stockBrightness = live;

                float value = _stockBrightness * renderScale;
                if (_brightnessRef != null) _brightnessRef(sky) = value;
                else _brightness.SetValue(sky, value);
                _lastBrightness = value;
                LiveBrightness = value;
            }

            // Brightness and exposure both scale the same output, so driving
            // both squares the effect. Off by default.
            if (alsoExposure && _exposure != null)
            {
                float live = _exposureRef != null
                    ? _exposureRef(sky) : (float)_exposure.GetValue(sky);
                if (_lastExposure < 0f || Mathf.Abs(live - _lastExposure) > 1e-6f)
                    _stockExposure = live;

                float value = _stockExposure * renderScale;
                if (_exposureRef != null) _exposureRef(sky) = value;
                else _exposure.SetValue(sky, value);
                _lastExposure = value;
            }
        }

        public void Restore(GameBinding g)
        {
            if (!Resolved || g == null || g.SunSource == null) return;

            object sky = _skyField.GetValue(g.SunSource);
            if (sky == null) return;

            if (_brightness != null && _stockBrightness >= 0f)
                _brightness.SetValue(sky, _stockBrightness);
            if (_exposure != null && _stockExposure >= 0f)
                _exposure.SetValue(sky, _stockExposure);
        }
    }
}
