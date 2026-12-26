using System;
using System.Collections.Generic;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // Which of these is lighting the scene?
    // ===================================================================
    // This project has now found six parallel lighting paths, and every
    // time something looked wrong the next one was found by guessing and
    // testing a whole build. That is a bad loop. A light that cannot be
    // switched off individually cannot be identified, so this switches
    // each one off individually.
    //
    // MUTE takes one contributor out and leaves the rest. SOLO does the
    // opposite: everything off except the one selected. Between them, any
    // stray illumination can be attributed in a few seconds without
    // rebuilding anything -- mute down the list until it disappears, or
    // solo down the list until it appears alone.
    //
    // "Other lights" is the escape hatch for the case where the culprit is
    // not one of ours at all: every Light component in the scene except
    // the star, which is where a stray fill light or a base floodlight
    // would be hiding.
    internal static class Probe
    {
        public enum Channel
        {
            None, StarLight, SkyAmbient, Planetshine, TerrainStar, TerrainAmbient,
            Fog, Atmosphere, SgtSky, Skybox, OtherLights
        }

        public enum Mode { Off, Mute, Solo }

        public static Channel Current = Channel.None;
        public static Mode CurrentMode = Mode.Off;

        private static readonly Dictionary<Light, float> _muted = new Dictionary<Light, float>();
        private static Light[] _buffer = new Light[32];

        public static bool Active(Channel c)
        {
            switch (CurrentMode)
            {
                case Mode.Mute: return Current != c;
                case Mode.Solo: return Current == c || Current == Channel.None;
                default: return true;
            }
        }

        // A scale of 0 or 1, so adapters can multiply rather than branch.
        public static float Scale(Channel c) => Active(c) ? 1f : 0f;

        public static void Next()
        {
            int n = Enum.GetValues(typeof(Channel)).Length;
            Current = (Channel)(((int)Current + 1) % n);
            if (CurrentMode == Mode.Off) CurrentMode = Mode.Mute;
        }

        public static void CycleMode()
        {
            CurrentMode = CurrentMode == Mode.Off ? Mode.Mute
                        : CurrentMode == Mode.Mute ? Mode.Solo
                        : Mode.Off;
        }

        public static string Status =>
            CurrentMode == Mode.Off ? "off" : $"{CurrentMode.ToString().ToUpper()} {Current}";

        // Everything with a Light on it except the star. Restored the
        // moment the channel is no longer muted, so this cannot be left
        // switched off by accident.
        public static void ApplyOtherLights(Light star)
        {
            bool want = !Active(Channel.OtherLights);

            if (!want)
            {
                if (_muted.Count == 0) return;
                foreach (var kv in _muted)
                    if (kv.Key != null) kv.Key.intensity = kv.Value;
                _muted.Clear();
                return;
            }

            int count = FindLights();
            for (int i = 0; i < count; i++)
            {
                Light l = _buffer[i];
                if (l == null || l == star || !l.isActiveAndEnabled) continue;
                if (!_muted.ContainsKey(l)) _muted[l] = l.intensity;
                l.intensity = 0f;
            }
        }

        private static int FindLights()
        {
            // Unsorted: this runs while muting and the order means nothing.
            Light[] all = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            if (_buffer.Length < all.Length) _buffer = new Light[all.Length + 8];
            Array.Copy(all, _buffer, all.Length);
            return all.Length;
        }

        // What is in the scene, whether we drive it or not. The stray light
        // this whole exercise is chasing shows up here if it is a Light at
        // all -- and if nothing here explains it, that is information too.
        public static void Dump(Action<string> log, Light star)
        {
            Light[] all = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            log($"--- Lights in scene: {all.Length} ---");

            int shown = 0;
            foreach (Light l in all)
            {
                if (l == null || !l.isActiveAndEnabled) continue;
                if (l.intensity <= 0.0001f) continue;
                if (shown++ >= 12) { log("    ..."); break; }

                log($"    '{l.name}' {l.type} intensity={l.intensity:F3} " +
                    $"range={l.range:F0} colour={l.color} " +
                    $"mask=0x{l.cullingMask:X}{(l == star ? "   <- the star" : "")}");
            }

            log($"--- Ambient: mode={RenderSettings.ambientMode} " +
                $"intensity={RenderSettings.ambientIntensity:F3} ---");
            log($"    fog={RenderSettings.fog} colour={RenderSettings.fogColor} " +
                $"density={RenderSettings.fogDensity:F5}");
            log($"    skybox={(RenderSettings.skybox != null ? RenderSettings.skybox.name : "<none>")}");
        }

        public static void Restore()
        {
            foreach (var kv in _muted)
                if (kv.Key != null) kv.Key.intensity = kv.Value;
            _muted.Clear();
            CurrentMode = Mode.Off;
            Current = Channel.None;
        }
    }
}
