using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Radiance
{
    // ===================================================================
    // Finding the game's own lighting writers.
    // ===================================================================
    // An overhaul cannot be additive: as long as the stock curves are
    // still writing, anything the model decides is in a fight it loses at
    // a rate of once per FixedUpdate. So before Radiance drives anything
    // it locates every method that writes the quantity it intends to own,
    // and hooks it.
    //
    // Targets are found by what a method DOES -- does its IL contain a
    // call to this setter -- rather than by name, because the names are
    // obfuscated and shuffle between builds. An offline Cecil pass over
    // Assembly-CSharp found the full set this has to reproduce at runtime:
    //
    //   RenderSettings.ambientIntensity   3 methods  (uw.jye, zz.hfy, zz.FixedUpdate)
    //   Light.intensity, star only        3 methods  (fk.dhw, fk.eqe, fk.gbw)
    //   Light.intensity, everything else  17 methods (vessel, station, strobes -- not ours)
    //   RenderSettings.ambientMode        0 methods
    //   RenderSettings.ambientProbe       0 methods
    //
    // The last two lines are why the probe is the injection point for
    // planetshine: nothing in 583k lines of game code ever touches them,
    // so there is nobody to fight.
    internal static class Seize
    {
        public static readonly MethodInfo AmbientIntensitySetter =
            typeof(RenderSettings).GetProperty("ambientIntensity",
                BindingFlags.Public | BindingFlags.Static)?.GetSetMethod();

        public static readonly MethodInfo LightIntensitySetter =
            typeof(Light).GetProperty("intensity",
                BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod();

        // Candidate narrowing. Scanning every method in the assembly is
        // affordable exactly once, offline; at load time it is not. A
        // component that writes ambient from ambientLightOverAltitude has
        // to hold a reference to the body manager to read that curve, so
        // that field is the filter.
        public static List<Type> TypesHoldingFieldOfType(Type fieldType)
        {
            var found = new List<Type>();
            if (fieldType == null) return found;

            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public |
                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            foreach (Type t in typeof(CelestialBodyProperties).Assembly.GetTypes())
            {
                if (t == null || !typeof(Component).IsAssignableFrom(t)) continue;
                foreach (FieldInfo fi in t.GetFields(f))
                {
                    if (fi.FieldType != fieldType) continue;
                    found.Add(t);
                    break;
                }
            }
            return found;
        }

        public static List<MethodBase> FindCallers(IEnumerable<Type> types, MethodInfo target)
        {
            var found = new List<MethodBase>();
            if (target == null || types == null) return found;

            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static |
                                     BindingFlags.Public | BindingFlags.NonPublic |
                                     BindingFlags.DeclaredOnly;

            foreach (Type t in types)
            {
                if (t == null) continue;
                foreach (MethodInfo m in t.GetMethods(all))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters) continue;
                    if (Calls(m, target)) found.Add(m);
                }
            }
            return found;
        }

        public static bool Calls(MethodBase m, MethodInfo target)
        {
            try
            {
                if (m.GetMethodBody() == null) return false;

                foreach (var pair in PatchProcessor.ReadMethodBody(m))
                {
                    var called = pair.Value as MethodBase;
                    if (called == null) continue;
                    if (called == target
                        || (called.Name == target.Name
                            && called.DeclaringType == target.DeclaringType))
                        return true;
                }
            }
            catch
            {
                // Unreadable body: extern, abstract, or an obfuscation
                // artefact. Nothing patchable there either way.
            }
            return false;
        }
    }
}
