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

        // ---------- The game's own share (2026-12-08): the zombie bots' EFT parts, timed apart from our code ----------
        private static bool _gamePatched;
        private static readonly Dictionary<MethodBase, string> GameNames = new Dictionary<MethodBase, string>();
        private static readonly Dictionary<string, long> GameFrame = new Dictionary<string, long>();

        /// <summary>
        /// Times the game's code a zombie runs, once, at the first zombie: BotOwner.UpdateManual (its whole think), the
        /// update methods of the parts BotOwner holds (look, move, memory, steering...: any method with "Update" in its
        /// name), the Player's own update methods, and Update/LateUpdate/FixedUpdate of every game component on the
        /// zombie's object. The Player's methods run for the players too: compare with the zombie-free frames.
        /// </summary>
        public static void PatchGame(Harmony harmony, EFT.BotOwner z)
        {
            if (_gamePatched || harmony == null || z == null || z.GetPlayer == null)
                return;
            _gamePatched = true;
            var pre = new HarmonyMethod(typeof(ZombiesFrameTrace), nameof(GamePre));
            var post = new HarmonyMethod(typeof(ZombiesFrameTrace), nameof(GamePost));
            Assembly game = typeof(EFT.BotOwner).Assembly;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var targets = new Dictionary<MethodBase, string>();
            void Add(MethodInfo mi, string name)
            {
                if (mi == null || mi.IsAbstract || mi.IsGenericMethodDefinition || mi.ContainsGenericParameters || mi.GetMethodBody() == null || targets.ContainsKey(mi))
                    return;
                targets[mi] = name;
            }
            Add(AccessTools.Method(typeof(EFT.BotOwner), nameof(EFT.BotOwner.UpdateManual)), "BotOwner.UpdateManual (all of it)");
            // The parts BotOwner holds
            foreach (FieldInfo f in typeof(EFT.BotOwner).GetFields(all))
            {
                Type t = f.FieldType;
                if (!t.IsClass || t.Assembly != game || typeof(UnityEngine.Object).IsAssignableFrom(t) || t.IsGenericType)
                    continue;
                foreach (MethodInfo mi in t.GetMethods(all | BindingFlags.DeclaredOnly))
                    if (mi.Name.Contains("Update") && !mi.IsSpecialName)
                        Add(mi, $"bot.{f.Name}:{t.Name}.{mi.Name}");
            }
            // The Player and its game base classes
            for (Type t = z.GetPlayer.GetType(); t != null && t != typeof(MonoBehaviour) && t.Assembly == game; t = t.BaseType)
                foreach (MethodInfo mi in t.GetMethods(all | BindingFlags.DeclaredOnly))
                    if ((mi.Name.Contains("Update") || mi.Name == "LateUpdate" || mi.Name == "FixedUpdate") && !mi.IsSpecialName)
                        Add(mi, $"player:{t.Name}.{mi.Name}");
            // What runs inside Unity's animation step (2026-12-08: PreLateUpdate.DirectorUpdateAnimationBegin took 30-54 ms
            // with 5-6 zombies, 0.2 ms with none): root motion and IK callbacks, the body's move through physics, and the
            // animator state machines' scripts
            foreach (Type t in TypesOf(game))
            {
                if (typeof(StateMachineBehaviour).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition)
                    foreach (string m in new[] { "OnStateEnter", "OnStateUpdate", "OnStateExit", "OnStateMove", "OnStateIK" })
                        foreach (MethodInfo mi in t.GetMethods(all | BindingFlags.DeclaredOnly))
                            if (mi.Name == m)
                                Add(mi, $"state:{t.Name}.{m}");
            }
            for (Type t = typeof(EFT.MovementContext); t != null && t.Assembly == game; t = t.BaseType)
                foreach (MethodInfo mi in t.GetMethods(all | BindingFlags.DeclaredOnly))
                    if ((mi.Name.Contains("Motion") || mi.Name.Contains("Move")) && !mi.IsSpecialName)
                        Add(mi, $"move:{t.Name}.{mi.Name}");
            try
            {
                object cc = AccessTools.Property(z.GetPlayer.GetType(), "CharacterController")?.GetValue(z.GetPlayer);
                if (cc != null)
                    for (Type t = cc.GetType(); t != null && t != typeof(object) && t != typeof(MonoBehaviour); t = t.BaseType)
                        foreach (MethodInfo mi in t.GetMethods(all | BindingFlags.DeclaredOnly))
                            if (mi.Name.Contains("Move") && !mi.IsSpecialName)
                                Add(mi, $"cc:{t.Name}.{mi.Name}");
            }
            catch
            {
            }
            // Every game component on the zombie's object
            var ours = new HashSet<Assembly> { typeof(ZombiesFrameTrace).Assembly };
            foreach (MonoBehaviour mb in z.GetPlayer.GetComponentsInChildren<MonoBehaviour>(true).Concat(z.GetComponentsInChildren<MonoBehaviour>(true)))
            {
                if (mb == null || ours.Contains(mb.GetType().Assembly))
                    continue;
                Type t = mb.GetType();
                foreach (string m in new[] { "Update", "LateUpdate", "FixedUpdate", "OnAnimatorMove", "OnAnimatorIK" })
                {
                    MethodInfo mi = m == "OnAnimatorIK" ? t.GetMethod(m, all, null, new[] { typeof(int) }, null) : t.GetMethod(m, all, null, Type.EmptyTypes, null);
                    if (mi != null && mi.DeclaringType != typeof(MonoBehaviour))
                        Add(mi, $"component:{mi.DeclaringType?.Name}.{m}");
                }
            }
            int count = 0, failed = 0;
            foreach (var kv in targets)
                try
                {
                    GameNames[kv.Key] = kv.Value;
                    harmony.Patch(kv.Key, prefix: pre, finalizer: post);
                    count++;
                }
                catch
                {
                    failed++;
                }
            ZombiesPlugin.Log.LogInfo($"Zombies frame trace: {count} of the game's methods a zombie runs timed ({failed} could not be)");
            // What a zombie animates: every animator on it (what drives it, how many layers, whether it culls), and how
            // many bones its skinned meshes carry
            try
            {
                var sb = new System.Text.StringBuilder("Zombies frame trace: a zombie's animators:");
                foreach (Animator a in z.GetPlayer.GetComponentsInChildren<Animator>(true))
                    sb.Append($"\n   {a.name}: {(a.runtimeAnimatorController != null ? a.runtimeAnimatorController.name : "no controller")}, layers {(a.isInitialized ? a.layerCount : -1)}, " +
                              $"params {(a.isInitialized ? a.parameterCount : -1)}, cull {a.cullingMode}, update {a.updateMode}, root motion {a.applyRootMotion}, " +
                              $"on {a.enabled && a.gameObject.activeInHierarchy}, playables {a.hasBoundPlayables}, transforms {a.GetComponentsInChildren<Transform>(true).Length}");
                var skins = z.GetPlayer.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                sb.Append($"\n   skinned meshes {skins.Length} ({skins.Count(r => r.enabled && r.gameObject.activeInHierarchy)} on), bones {skins.Sum(r => r.bones?.Length ?? 0)}, " +
                          $"update when offscreen {skins.Count(r => r.updateWhenOffscreen)}; transforms under the body {z.GetPlayer.GetComponentsInChildren<Transform>(true).Length}");
                ZombiesPlugin.Log.LogInfo(sb.ToString());
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogInfo($"Zombies frame trace: animators not read ({e.Message})");
            }
        }

        private static IEnumerable<Type> TypesOf(Assembly asm)
        {
            try
            {
                return asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(t => t != null);
            }
        }

        private static void GamePre(out long __state) => __state = Stopwatch.GetTimestamp();

        private static void GamePost(long __state, MethodBase __originalMethod)
        {
            long took = Stopwatch.GetTimestamp() - __state;
            if (__originalMethod != null && GameNames.TryGetValue(__originalMethod, out string name))
                GameFrame[name] = (GameFrame.TryGetValue(name, out long had) ? had : 0L) + took;
        }

        /// <summary>The game's timed methods since the last call (ms each, into the given table when kept); cleared after.</summary>
        public static void TakeGame(Dictionary<string, double> into, bool keep)
        {
            if (keep)
                foreach (var kv in GameFrame)
                    into[kv.Key] = (into.TryGetValue(kv.Key, out double had) ? had : 0.0) + kv.Value * 1000.0 / Stopwatch.Frequency;
            GameFrame.Clear();
        }

        public static bool GameOn => _gamePatched;
    }
}
