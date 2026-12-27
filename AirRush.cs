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
        private readonly List<Component> _airRushHosts = new List<Component>();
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
            if (Time.unscaledTime < _nextAirRushScan && _airRushHosts.Count > 0) return;
            _nextAirRushScan = Time.unscaledTime + 1f;

            _airRushHosts.Clear();
            foreach (var obj in Resources.FindObjectsOfTypeAll(_airRushType))
            {
                var c = obj as Component;
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                _airRushHosts.Add(c);
                var go = _windBallField.GetValue(c) as GameObject;
                if (go == null) continue;
                var r = go.GetComponent<MeshRenderer>();
                if (r != null && !_windBallSaved.ContainsKey(r))
                {
                    _windBallSaved[r] = r.forceRenderingOff;
                    Logger.LogInfo($"Resolved windBall air-rush renderer '{go.name}' on '{c.gameObject.name}' (forceRenderingOff={r.forceRenderingOff}).");
                }
            }
        }

        private void UpdateAirRush()
        {
            RefreshAirRushHosts();
            if (_airRushHosts.Count == 0) return;
            bool hide = RemoveAirRushActive;
            List<Renderer> stale = null;
            foreach (var kv in _windBallSaved)
            {
                var r = kv.Key;
                if (!r) { (stale ?? (stale = new List<Renderer>())).Add(r); continue; }
                r.forceRenderingOff = hide ? true : kv.Value;
            }
            if (stale != null) foreach (var r in stale) _windBallSaved.Remove(r);
        }

        private void RestoreAirRush()
        {
            foreach (var kv in _windBallSaved)
                if (kv.Key) kv.Key.forceRenderingOff = kv.Value;
            _windBallSaved.Clear();
            _airRushHosts.Clear();
        }
    }
}
