using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // A filmic curve, through the grader's own lookup table.
    // ===================================================================
    // This looked like it needed a custom shader, and therefore an
    // AssetBundle, because a LUT clamps its input to [0,1] and cannot
    // recover a blown highlight. Pre-exposure changed that: the frame
    // arriving at the grader is already inside the range, so there is
    // nothing left to recover and everything left to SHAPE.
    //
    // The grader builds a 16^3 Texture3D and samples it every frame. Its
    // neutral version is built as
    //
    //     array[i + j*n + k*n*n] = Color(i, j, k) / (n-1)
    //
    // so the layout is known exactly, and a curve baked into that array is
    // applied by code that already exists. No shader, no bundle, no extra
    // pass -- the cost is the LUT's resolution, which is the one place this
    // may not be good enough: 16 samples per axis can band across a gentle
    // gradient.
    //
    // The curve itself is Hable's filmic, normalised so black stays black
    // and white stays white, evaluated in LINEAR space. A straight exposure
    // is a line with a corner at white; this is a line with a toe and a
    // shoulder, which is what stops a sunlit limb from ending in a hard
    // edge and gives the midtones somewhere to breathe.
    internal sealed class Tonemapper
    {
        private readonly ManualLogSource _log;
        public Tonemapper(ManualLogSource log) { _log = log; }

        private FieldInfo _lutField;
        private AccessTools.FieldRef<object, object> _lutRef;
        private Texture3D _ours, _stock;
        private float _builtStrength = -1f, _builtWhite = -1f;
        private int _size;

        public bool Ready => _lutField != null && _ours != null;
        public int Size => _size;

        public bool Resolve(Type graderType)
        {
            if (_lutField != null) return true;
            if (graderType == null) return false;

            foreach (FieldInfo f in graderType.GetFields(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType != typeof(Texture3D)) continue;
                _lutField = f;
                _lutRef = GameBinding.Fast<object>(f);   // called once per grading frame
                _log.LogInfo($"Grader LUT field found: '{f.Name}'.");
                return true;
            }

            _log.LogWarning("No Texture3D on the grader; the tonemap curve cannot be installed.");
            return false;
        }

        // Called from the grader prefix: cheap, and it re-asserts the table
        // if the grader has rebuilt its own in the meantime.
        public void Install(object grader, float strength, float white)
        {
            if (_lutField == null || grader == null) return;

            var current = (_lutRef != null ? _lutRef(grader) : _lutField.GetValue(grader))
                          as Texture3D;

            // The grader builds a neutral table on first use. Wait for it,
            // then match its size so the shader's scale and offset -- which
            // it computed from that table -- stay correct.
            if (current == null) return;
            if (current != _ours) _stock = current;

            int size = Mathf.Clamp(current.width, 2, 64);
            if (_ours == null || _size != size
                || !Mathf.Approximately(strength, _builtStrength)
                || !Mathf.Approximately(white, _builtWhite))
            {
                Build(size, strength, white);
            }

            if (current == _ours) return;

            if (_lutRef != null) _lutRef(grader) = _ours;
            else _lutField.SetValue(grader, _ours);
        }

        private void Build(int size, float strength, float white)
        {
            _size = Mathf.Clamp(size, 2, 64);
            strength = Mathf.Clamp01(strength);
            white = Mathf.Max(1.01f, white);

            var pixels = new Color[_size * _size * _size];
            float step = 1f / (_size - 1);

            float zero = Hable(0f);
            float span = Mathf.Max(1e-6f, Hable(white) - zero);

            // Each channel follows the same independent curve. Evaluate
            // each input level once, then assemble the 3D lookup table.
            bool gamma = QualitySettings.activeColorSpace == ColorSpace.Gamma;
            var curve = new float[_size];
            for (int i = 0; i < _size; i++)
            {
                float input = i * step;
                float light = gamma ? Mathf.GammaToLinearSpace(input) : input;
                float shaped = Shape(light, white, zero, span);
                curve[i] = Mathf.Lerp(input, gamma ? Mathf.LinearToGammaSpace(shaped) : shaped, strength);
            }
            int index = 0;
            for (int k = 0; k < _size; k++)
            for (int j = 0; j < _size; j++)
            for (int i = 0; i < _size; i++)
                pixels[index++] = new Color(curve[i], curve[j], curve[k], 1f);

            if (_ours != null) UnityEngine.Object.Destroy(_ours);

            _ours = new Texture3D(_size, _size, _size, TextureFormat.ARGB32, false)
            {
                name = "RadianceTonemapLUT",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            _ours.SetPixels(pixels);
            _ours.Apply();

            _builtStrength = strength;
            _builtWhite = white;
            _log.LogInfo($"Tonemap LUT built: {_size}^3, strength {strength:F2}, " +
                         $"white point {white:F2}.");
        }

        private static float Shape(float x, float white, float zero, float span)
        {
            return Mathf.Clamp01((Hable(x * white) - zero) / span);
        }

        // Hable's Uncharted 2 filmic operator.
        private static float Hable(float x)
        {
            const float a = 0.15f, b = 0.50f, c = 0.10f,
                        d = 0.20f, e = 0.02f, f = 0.30f;
            return ((x * (a * x + c * b) + d * e) / (x * (a * x + b) + d * f)) - e / f;
        }

#if SCREENSHOT_BUILD
        // Return each camera's LUT to its owner without destroying the cached curve.
        public void ReturnPhotoLut(object grader)
        {
            if (_stock && _ours && ReferenceEquals(_lutField.GetValue(grader), _ours))
                _lutField.SetValue(grader, _stock);
        }
#endif

        public void Restore(object grader)
        {
            if (_lutField != null && grader != null && _stock != null && ReferenceEquals(_lutField.GetValue(grader), _ours))
                _lutField.SetValue(grader, _stock);
            _stock = null;

            if (_ours != null)
            {
                UnityEngine.Object.Destroy(_ours);
                _ours = null;
            }
        }
    }
}
