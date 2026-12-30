using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace Radiance
{
    // The stock cloud controller (zl) drives unlit alpha-blended sheets with a
    // single day/night tint driven by the player vessel's sun01. At deep night
    // (or in Survey when the vessel is in daylight), those clouds stay warm and
    // bright. Override _TintColor.rgb per draw using the active camera's solar
    // elevation, preserving alpha and restoring every property block after Far.
    internal sealed class CloudLighting
    {
        private readonly ManualLogSource _log;
        private Type _type;
        private FieldInfo _fL1, _fL2, _fL3, _fColorProp;
        private UnityEngine.Object _controller;
        private float _nextFind;
        private static readonly int TintFallbackId = Shader.PropertyToID("_TintColor");
        private static readonly int EmissiveId = Shader.PropertyToID("_EmissiveColor");
        private int _tintId;
        private bool _resolved, _failed;

        private struct Saved
        {
            public Renderer Renderer;
            public MaterialPropertyBlock Before;
        }

        private readonly List<Saved> _saved = new List<Saved>(12);
        private readonly Stack<MaterialPropertyBlock> _pool = new Stack<MaterialPropertyBlock>(12);
        private readonly List<Renderer> _renderers = new List<Renderer>(8);
        private readonly MaterialPropertyBlock _draw = new MaterialPropertyBlock();

        public CloudLighting(ManualLogSource log) { _log = log; }

        private bool Resolve(GameBinding g)
        {
            if (_failed) return false;
            if (_resolved) return true;
            _type = g.ResolveComponent("cloud controller",
                "layerOneCloud", "layerTwoCloud", "layerThreeCloud", "colorPropertyShaderString");
            if (_type == null) { _failed = true; return false; }
            const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;
            _fL1 = _type.GetField("layerOneCloud", pub);
            _fL2 = _type.GetField("layerTwoCloud", pub);
            _fL3 = _type.GetField("layerThreeCloud", pub);
            _fColorProp = _type.GetField("colorPropertyShaderString", pub);
            _resolved = _fL1 != null && _fL2 != null && _fL3 != null && _fColorProp != null;
            if (!_resolved) _failed = true;
            return _resolved;
        }

        public void Apply(GameBinding g, float mu, float weight = 1f)
        {
            if (_saved.Count > 0) Restore();
            if (weight <= 0.001f || !Resolve(g)) return;

            // Above ~11.5 deg solar elevation keep stock daylight tint verbatim.
            if (mu >= 0.20f) return;

            if (!_controller && Time.unscaledTime >= _nextFind)
            {
                _nextFind = Time.unscaledTime + 2f;
                _controller = GameBinding.FindLive(_type);
                if (_controller != null)
                {
                    string prop = _fColorProp.GetValue(_controller) as string;
                    if (!string.IsNullOrEmpty(prop))
                    {
                        _tintId = Shader.PropertyToID(prop);
                        _log.LogInfo($"N31 cloud lighting bound to '{_type.Name}' ({prop}, fallback _TintColor).");
                    }
                }
            }
            if (!_controller) return;

            // Smooth twilight-to-night factor: 1 in daylight, 0 in deep night.
            float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.10f, 0.20f, mu));
            // Keep deep-night clouds dim and slightly cool (never warm sunlit cream).
            Color nightScale = new Color(0.035f, 0.045f, 0.065f, 1f);
            Color tintScale = Color.Lerp(Color.white, Color.Lerp(nightScale, Color.white, day), Mathf.Clamp01(weight));

            DimArray(_fL1.GetValue(_controller) as GameObject[], tintScale);
            DimArray(_fL2.GetValue(_controller) as GameObject[], tintScale);
            DimArray(_fL3.GetValue(_controller) as GameObject[], tintScale);
        }

        private void DimArray(GameObject[] objs, Color scale)
        {
            if (objs == null) return;
            for (int i = 0; i < objs.Length; i++)
            {
                GameObject go = objs[i];
                if (!go || !go.activeInHierarchy) continue;
                _renderers.Clear();
                go.GetComponentsInChildren(true, _renderers);
                for (int j = 0; j < _renderers.Count; j++)
                {
                    var r = _renderers[j];
                    if (!r || !r.enabled || !r.gameObject.activeInHierarchy || !r.sharedMaterial) continue;
                    var mat = r.sharedMaterial;
                    bool hasTint = _tintId != 0 && mat.HasProperty(_tintId);
                    bool hasFallback = mat.HasProperty(TintFallbackId);
                    bool hasEmissive = mat.HasProperty(EmissiveId);
                    if (!hasTint && !hasFallback && !hasEmissive) continue;

                    var before = _pool.Count > 0 ? _pool.Pop() : new MaterialPropertyBlock();
                    r.GetPropertyBlock(before);
                    r.GetPropertyBlock(_draw);
                    if (hasTint) ScaleColor(_tintId, mat, before, scale);
                    if (hasFallback && TintFallbackId != _tintId) ScaleColor(TintFallbackId, mat, before, scale);
                    if (hasEmissive) ScaleColor(EmissiveId, mat, before, scale);
                    r.SetPropertyBlock(_draw);
                    _saved.Add(new Saved { Renderer = r, Before = before });
                }
            }
        }

        private void ScaleColor(int id, Material mat, MaterialPropertyBlock before, Color scale)
        {
            Color c = before.HasColor(id) ? before.GetColor(id) : mat.GetColor(id);
            _draw.SetColor(id, new Color(c.r * scale.r, c.g * scale.g, c.b * scale.b, c.a));
        }

        public void Restore()
        {
            for (int i = 0; i < _saved.Count; i++)
            {
                var s = _saved[i];
                if (s.Renderer) s.Renderer.SetPropertyBlock(s.Before.isEmpty ? null : s.Before);
                s.Before.Clear();
                _pool.Push(s.Before);
            }
            _saved.Clear();
        }
    }
}
