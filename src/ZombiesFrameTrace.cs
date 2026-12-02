using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The stutter hunt, round two (2026-11-29): two ~40 ms frames a second in every zombies match (none in a normal raid),
    /// never in the mode's own timed jobs, not the GPU (Gfx.WaitForPresent 0) and not the garbage collector; Unity's other
    /// timings aren't readable in the game's build. So every Update, LateUpdate, FixedUpdate and OnGUI of every Kennerz mod's
    /// components, and every step of their coroutines, is timed (Harmony, once, the first match with "Detailed log" on).
    /// ZombiesProfile reads what ran in each slow frame: if our code is a small part of it, the time is the game's own
    /// (most likely its zombie bots). Dev only: with Detailed log off nothing is patched.
    /// </summary>
    internal static class ZombiesFrameTrace
    {
        private static bool _patched;
        private static readonly Dictionary<MethodBase, string> Names = new Dictionary<MethodBase, string>();
        // What our code took since the last frame report read it (ticks)
        private static readonly Dictionary<string, long> ThisFrame = new Dictionary<string, long>();
        private static long _thisFrameTotal;
        private static int _depth;

        public static void PatchOnce(Harmony harmony)
        {
            if (_patched || harmony == null)
                return;
            _patched = true;
            int count = 0, failed = 0;
            var pre = new HarmonyMethod(typeof(ZombiesFrameTrace), nameof(Pre));
            // A finalizer, not a postfix: it runs even when the method throws (a postfix would leave the nesting count off)
            var post = new HarmonyMethod(typeof(ZombiesFrameTrace), nameof(Post));
            var self = typeof(ZombiesFrameTrace).Assembly;
            var assemblies = BepInEx.Bootstrap.Chainloader.PluginInfos
                .Where(p => p.Key.StartsWith("com.kennerz", StringComparison.OrdinalIgnoreCase) && p.Value.Instance != null)
                .Select(p => p.Value.Instance.GetType().Assembly).Distinct().ToList();
            foreach (Assembly asm in assemblies)
            {
                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                foreach (Type t in types)
                {
                    if (t.IsGenericTypeDefinition || t == typeof(ZombiesFrameTrace))
                        continue;
                    var methods = new List<MethodInfo>();
                    if (typeof(MonoBehaviour).IsAssignableFrom(t))
                        foreach (string m in new[] { "Update", "LateUpdate", "FixedUpdate", "OnGUI" })
                        {
                            MethodInfo mi = t.GetMethod(m, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                            if (mi != null && !mi.IsAbstract)
                                methods.Add(mi);
                        }
                    // A coroutine's steps (the compiler's state machine)
                    else if (typeof(System.Collections.IEnumerator).IsAssignableFrom(t) && t.Name.Contains(">d__"))
                    {
                        MethodInfo mi = t.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                        if (mi != null)
                            methods.Add(mi);
                    }
                    foreach (MethodInfo mi in methods)
                    {
                        try
                        {
                            Names[mi] = Short(asm, t, mi);
                            harmony.Patch(mi, prefix: pre, finalizer: post);
                            count++;
                        }
                        catch
                        {
                            failed++;
                        }
                    }
                }
            }
            ZombiesPlugin.Log.LogInfo($"Zombies frame trace: {count} methods timed in {assemblies.Count} Kennerz assemblies ({failed} could not be)");
        }

        private static string Short(Assembly asm, Type t, MethodInfo mi)
        {
            string type = t.FullName ?? t.Name;
            // A coroutine: Outer.<Name>d__3 -> Outer.Name (coroutine)
            int lt = type.IndexOf("+<", StringComparison.Ordinal);
            if (lt >= 0)
            {
                int gt = type.IndexOf('>', lt);
                string outer = type.Substring(0, lt);
                return $"{asm.GetName().Name}:{outer.Substring(outer.LastIndexOf('.') + 1)}.{type.Substring(lt + 2, gt - lt - 2)} (coroutine)";
            }
            return $"{asm.GetName().Name}:{type.Substring(type.LastIndexOf('.') + 1)}.{mi.Name}";
        }

        private static void Pre(out long __state)
        {
            _depth++;
            __state = Stopwatch.GetTimestamp();
        }

        private static void Post(long __state, MethodBase __originalMethod)
        {
            if (--_depth < 0)
                _depth = 0;
            long took = Stopwatch.GetTimestamp() - __state;
            if (__originalMethod == null || !Names.TryGetValue(__originalMethod, out string name))
                return;
            ThisFrame[name] = (ThisFrame.TryGetValue(name, out long had) ? had : 0L) + took;
            // Only the outermost call counts towards the frame's total (a coroutine started from an Update is inside it)
            if (_depth == 0)
                _thisFrameTotal += took;
        }

        /// <summary>
        /// Our code's time since the last call (ms) and its biggest parts; cleared after. Called once a frame by the frame
        /// report, so it's the frame just finished.
        /// </summary>
        public static double Take(Dictionary<string, double> into, bool keep)
        {
            double total = _thisFrameTotal * 1000.0 / Stopwatch.Frequency;
            if (keep)
                foreach (var kv in ThisFrame)
                    into[kv.Key] = (into.TryGetValue(kv.Key, out double had) ? had : 0.0) + kv.Value * 1000.0 / Stopwatch.Frequency;
            ThisFrame.Clear();
            _thisFrameTotal = 0;
            return total;
        }

        public static bool On => _patched;
    }
}
