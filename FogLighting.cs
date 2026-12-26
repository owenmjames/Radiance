using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // Fog is light.
    // ===================================================================
    // RenderSettings.fogColor is scattered daylight, painted over distant
    // and shaded geometry alike. It is written from the per-planet colour
    // tables by eight methods on the atmosphere manager and one on the
    // colour tables themselves, and until now Radiance drove none of them.
    //
    // So on a world with an atmosphere -- and only there -- stopping the
    // exposure down darkened every light in the scene while the haze
    // stayed exactly as bright as it shipped. Over ground the sun is not
    // reaching, that reads as an inexplicable light source: it survives
    // the star being switched off, it appears where nothing is lit, and it
    // disappears at the altitude the game turns fog off.
    //
    // The awkward part is that the game does not SET the colour so much as
    // ease toward it:
    //
    //     fogColor = Color.Lerp(fogColor, target, dt * speed)
    //
    // which reads back the value we wrote. Scaling that result again each
    // frame would feed our own output into its filter. So the stock value
    // is put back before the game's method runs and re-scaled after it:
    // the game always lerps on its own numbers, and never sees ours.
    internal sealed class FogLighting
    {
        private readonly ManualLogSource _log;
        public FogLighting(ManualLogSource log) { _log = log; }

        private static Color _stock = Color.black;
        private static bool _haveStock;
        private static float _scale = 1f;
        private static bool _active;

        public static Color Stock => _stock;
        public bool Patched { get; private set; }

        public static readonly MethodInfo FogColorSetter =
            typeof(RenderSettings).GetProperty("fogColor",
                BindingFlags.Public | BindingFlags.Static)?.GetSetMethod();

        public void Patch(Harmony harmony, GameBinding g)
        {
            if (harmony == null || FogColorSetter == null) return;

            var candidates = new List<Type>();
            if (g.AtmoType != null) candidates.Add(g.AtmoType);
            if (g.ColourType != null) candidates.Add(g.ColourType);
            if (candidates.Count == 0) return;

            var prefix = new HarmonyMethod(
                AccessTools.Method(typeof(FogLighting), nameof(FogWritePrefix)));
            var postfix = new HarmonyMethod(
                AccessTools.Method(typeof(FogLighting), nameof(FogWritePostfix)));

            int patched = 0;
            foreach (MethodBase m in Seize.FindCallers(candidates, FogColorSetter))
            {
                try
                {
                    harmony.Patch(m, prefix: prefix, postfix: postfix);
                    patched++;
                }
                catch (Exception e)
                {
                    _log.LogWarning($"  could not patch fog writer " +
                                    $"{m.DeclaringType?.Name}.{m.Name}: {e.Message}");
                }
            }

            Patched = patched > 0;
            _log.LogInfo(Patched
                ? $"Fog colour is driven through {patched} patched writer(s)."
                : "No fog writers found; haze will not track the exposure.");
        }

        // Hand the game its own value back, so its lerp runs on stock.
        private static void FogWritePrefix()
        {
            if (_active && _haveStock) RenderSettings.fogColor = _stock;
        }

        // Take what it produced as the new stock, then expose it.
        private static void FogWritePostfix()
        {
            _stock = RenderSettings.fogColor;
            _haveStock = true;

            if (_active) RenderSettings.fogColor = Scaled(_stock, _scale);
        }

        private static Color Scaled(Color c, float scale)
        {
            return new Color(c.r * scale, c.g * scale, c.b * scale, c.a);
        }

        // Between the game's own writes the exposure keeps moving, so the
        // colour is refreshed every frame from the stock value.
        public void Apply(float renderScale, bool enabled)
        {
            _scale = Mathf.Max(0f, renderScale);
            _active = enabled && Patched;

            if (!_active || !_haveStock) return;
            RenderSettings.fogColor = Scaled(_stock, _scale);
        }

        public void Restore()
        {
            if (_haveStock) RenderSettings.fogColor = _stock;
            _active = false;
        }
    }
}
