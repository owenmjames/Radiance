using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // The atmosphere exposes itself, and saturates doing it.
    // ===================================================================
    // Flight of Nova's atmosphere is Sean O'Neill's scattering model, and
    // that shader family ends with
    //
    //     colour = 1 - exp(-m_hdrExposure * scatteredLight)
    //
    // which is a tonemapper baked into the pass. It cannot emit anything
    // above 1.0 no matter what the render target can hold, so a bright sky
    // over a bright surface pins to white INSIDE the shader. Camera HDR
    // does not help. Exposure at the grader does not help. The detail is
    // gone before any of them see it.
    //
    // The one thing that does help is the exposure the shader is already
    // applying to itself: drop m_hdrExposure and the same scattered light
    // lands further down the curve, where the gradient still exists. With
    // scattered light at 5.0, an exposure of 0.8 gives 0.98 -- flat white.
    // At 0.1 the same input gives 0.39, and the sky has structure again.
    //
    // So this is not a hack around the shader; it is the shader's own
    // exposure knob, driven by the same gain everything else is getting.
    // ca pushes its fields into the material on a 0.1s timer, so writing
    // the field is enough -- no material access required.
    internal sealed class AtmosphereLighting
    {
        private readonly ManualLogSource _log;
        public AtmosphereLighting(ManualLogSource log) { _log = log; }

        private Type _type;
        private AccessTools.FieldRef<object, float> _rExposure, _rESun, _rUpdateStep;
        private readonly Dictionary<UnityEngine.Object, float> _baseline =
            new Dictionary<UnityEngine.Object, float>();
        private readonly Dictionary<UnityEngine.Object, float> _baselineESun =
            new Dictionary<UnityEngine.Object, float>();
        private readonly Dictionary<UnityEngine.Object, float> _baselineStep =
            new Dictionary<UnityEngine.Object, float>();
        private readonly Dictionary<UnityEngine.Object, float> _lastDrivenSun =
            new Dictionary<UnityEngine.Object, float>();
        private UnityEngine.Object[] _instances;

        public int Instances => _instances != null ? _instances.Length : 0;
        public float LastValue { get; private set; } = -1f;
        public float StockValue { get; private set; } = -1f;
        public float LastESun { get; private set; } = -1f;
        public float StockESun { get; private set; } = -1f;
        public bool AtFloor { get; private set; }
        public float StockStep { get; private set; } = -1f;

        public bool Resolve(GameBinding g)
        {
            if (_type != null) return true;

            _type = g.ResolveComponent("atmospheric scattering",
                "m_hdrExposure", "m_ESun", "m_waveLength", "m_kr", "m_km", "m_g",
                "m_innerRadius", "m_outerRadius", "m_scaleDepth");
            if (_type == null) return false;

            var flags = BindingFlags.Public | BindingFlags.Instance;
            _rExposure = GameBinding.Fast<float>(_type.GetField("m_hdrExposure", flags));
            _rESun = GameBinding.Fast<float>(_type.GetField("m_ESun", flags));
            _rUpdateStep = GameBinding.Fast<float>(_type.GetField("updateTimeStep", flags));
            return _rExposure != null;
        }

        public void Discover()
        {
            if (_type == null) return;
            // Include both ground and space even when one shell is inactive.
            // Unloaded prefabs and unrelated assets are outside this adapter.
            _instances = UnityEngine.Object.FindObjectsByType(_type,
                FindObjectsInactive.Include, FindObjectsSortMode.None);

            foreach (UnityEngine.Object o in _instances)
            {
                if (o == null || _baseline.ContainsKey(o)) continue;

                float stock = _rExposure(o);
                _baseline[o] = stock;
                StockValue = stock;

                if (_rESun != null)
                {
                    float esun = _rESun(o);
                    _baselineESun[o] = esun;
                    StockESun = esun;
                }

                if (_rUpdateStep != null)
                {
                    float step = _rUpdateStep(o);
                    _baselineStep[o] = step;
                    StockStep = step;
                }
                _log.LogInfo($"Atmosphere '{o.name}': stock m_hdrExposure={stock:F3}" +
                             (_rESun != null ? $", m_ESun={_rESun(o):F1}" : ""));
            }
        }

        // Two halves, matching every other adapter:
        //
        //   m_ESun          the star's actual irradiance -- the INPUT. This
        //                   is what was missing. Driving the star light to
        //                   200x lit the terrain 200x brighter, the exposure
        //                   stopped down to match, and the atmosphere -- still
        //                   scattering at its stock 20 -- was crushed by the
        //                   same 200x. A black sky over correctly exposed
        //                   ground is what an unscaled input looks like.
        //
        //   m_hdrExposure   the exposure -- the OUTPUT.
        //
        // The shader computes 1 - exp(-hdrExposure * scatter), and scatter is
        // proportional to ESun, so it is their PRODUCT that sets the result.
        // Scaling both keeps the sky's brightness relative to the ground
        // fixed while letting the pair track exposure together.
        // The component copies its fields into the shader on its own timer
        // -- 0.1s by default -- so an exposure that moves every frame arrives
        // at the sky in ten steps a second. The terrain, written directly,
        // moves smoothly, and the two visibly disagree. Zeroing the timer
        // costs about twenty material writes a frame instead of two a second
        // and puts the sky back in step with everything else.
        public void Apply(float renderScale, float floor, float irradianceScale, bool driveESun,
                          bool updateEveryFrame)
        {
            if (_type == null || _instances == null) return;

            AtFloor = false;
            foreach (UnityEngine.Object o in _instances)
            {
                if (o == null) continue;
                if (!_baseline.TryGetValue(o, out float stock)) continue;

                if (_rUpdateStep != null && _baselineStep.TryGetValue(o, out float stockStep))
                    _rUpdateStep(o) = updateEveryFrame ? 0f : stockStep;

                float wanted = stock * renderScale;
                float value = Mathf.Max(floor, wanted);
                AtFloor |= value > wanted + 1e-9f;
                _rExposure(o) = value;
                LastValue = value;

                if (_rESun == null) continue;
                if (!_baselineESun.TryGetValue(o, out float stockESun)) continue;

                // Flight of Nova rewrites the space atmosphere's incident
                // light with altitude. Preserve those changes and never use
                // our own scaled output as the next baseline.
                float live = _rESun(o);
                bool driven = _lastDrivenSun.TryGetValue(o, out float previous);
                if ((!driven || live != previous) && live >= 0f && !float.IsInfinity(live))
                    _baselineESun[o] = stockESun = live;
                if (!driveESun)
                {
                    if (driven && live == previous) _rESun(o) = stockESun;
                    _lastDrivenSun.Remove(o);
                    continue;
                }
                float esun = stockESun * Mathf.Max(0f, irradianceScale);
                _lastDrivenSun[o] = esun;
                StockESun = stockESun;
                _rESun(o) = esun;
                LastESun = esun;
            }
        }

        public void Restore()
        {
            foreach (var kv in _baseline)
                if (kv.Key != null && _rExposure != null) _rExposure(kv.Key) = kv.Value;

            foreach (var kv in _baselineESun)
                if (kv.Key != null && _rESun != null) _rESun(kv.Key) = kv.Value;

            foreach (var kv in _baselineStep)
                if (kv.Key != null && _rUpdateStep != null) _rUpdateStep(kv.Key) = kv.Value;

            _baseline.Clear();
            _baselineESun.Clear();
            _lastDrivenSun.Clear();
            _baselineStep.Clear();
            _instances = null;
        }
    }
}
