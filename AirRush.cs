using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Radiance
{
    public partial class RadiancePlugin
    {
        private Type _airRushType;
        private FieldInfo _windBallField;
        private bool _airRushResolved, _liveRemoveAirRush = true;
        private float _nextAirRushScan;
        private readonly Dictionary<Renderer, bool> _windBallSaved = new Dictionary<Renderer, bool>();
        private bool RemoveAirRushActive => _removeAirRushCfg != null && _removeAirRushCfg.Value && _liveRemoveAirRush;

        private void RefreshAirRushHosts()
        {
            if (!_airRushResolved)
            {
                _airRushResolved = true;
                _airRushType = _binding.ResolveComponent("wind/air-rush effects",
                    "windBall", "airParticles", "particleSystemWind", "airHullEffectAndTrail");
                if (_airRushType != null)
                    _windBallField = _airRushType.GetField("windBall",
                        BindingFlags.Public | BindingFlags.Instance);
            }
            if (_airRushType == null || _windBallField == null) return;
            if (Time.unscaledTime < _nextAirRushScan) return;
            _nextAirRushScan = Time.unscaledTime + 1f;

            double started = Time.realtimeSinceStartupAsDouble;
            foreach (var obj in UnityEngine.Object.FindObjectsByType(_airRushType,
                         FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var c = obj as Component;
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                var go = _windBallField.GetValue(c) as GameObject;
                if (go == null) continue;
                var r = go.GetComponent<MeshRenderer>();
                if (r != null && !_windBallSaved.ContainsKey(r))
                {
                    _windBallSaved[r] = r.forceRenderingOff;
                    Logger.LogInfo($"Resolved windBall air-rush renderer '{go.name}' on '{c.gameObject.name}' (forceRenderingOff={r.forceRenderingOff}).");
                }
            }
            ReportSlowScan("air-rush", started, ref _nextWindReport);
        }

        private void UpdateAirRush()
        {
            RefreshAirRushHosts();
            if (_windBallSaved.Count == 0) return;
            bool hide = RemoveAirRushActive;
            List<Renderer> stale = null;
            foreach (var kv in _windBallSaved)
            {
                var r = kv.Key;
                if (!r) { (stale ?? (stale = new List<Renderer>())).Add(r); continue; }
                bool desired = hide || kv.Value;
                if (r.forceRenderingOff != desired) r.forceRenderingOff = desired;
            }
            if (stale != null) foreach (var r in stale) _windBallSaved.Remove(r);
        }

        private void RestoreAirRush()
        {
            foreach (var kv in _windBallSaved)
                if (kv.Key) kv.Key.forceRenderingOff = kv.Value;
            _windBallSaved.Clear();
            _nextAirRushScan = 0f;
        }
    }
}
