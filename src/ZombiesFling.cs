using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Throws a fresh corpse through the air, the way the Thundergun does (that mod's own copy stays): a body marked by
    /// <see cref="Mark"/> is flung at the given velocity the moment the game makes its corpse. Thunder Wall uses it to
    /// send the zombies it kills straight up (user, 2026-12-01; BO3: "blasted vertically"). Set up on every game so the
    /// bodies fly for everyone in co-op, not only the shooter.
    /// </summary>
    internal static class ZombiesFling
    {
        private static readonly AccessTools.FieldRef<Player, Corpse> CorpseOf = AccessTools.FieldRefAccess<Player, Corpse>("Corpse");

        // Bodies to throw, and how fast, until the game makes their corpse (a stale mark is dropped after 3 s)
        private static readonly Dictionary<Player, (Vector3 velocity, float at)> ToFling = new Dictionary<Player, (Vector3, float)>();

        private static Harmony _harmony;

        public static void Patch(Harmony harmony)
        {
            _harmony = harmony;
            harmony.Patch(AccessTools.Method(typeof(Player), nameof(Player.ApplyCorpseImpulse)),
                new HarmonyMethod(typeof(ZombiesFling), nameof(CorpseImpulsePrefix)));
            PatchOverrides();
        }

        private static bool _overridesPatched;

        /// <summary>
        /// Other mods' players (Fika's) override ApplyCorpseImpulse without calling EFT's own, so the hook above never
        /// runs for them: every override found among the loaded player types gets the same prefix. By reflection only, so
        /// this needs no other mod referenced (the same trick the Thundergun uses).
        /// </summary>
        private static void PatchOverrides()
        {
            if (_overridesPatched || _harmony == null)
                return;
            int patched = 0;
            foreach (Assembly asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                foreach (System.Type t in types)
                {
                    if (t == typeof(Player) || !typeof(Player).IsAssignableFrom(t))
                        continue;
                    MethodInfo m = t.GetMethod(nameof(Player.ApplyCorpseImpulse), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                        null, System.Type.EmptyTypes, null);
                    if (m == null || m.IsAbstract)
                        continue;
                    try
                    {
                        _harmony.Patch(m, new HarmonyMethod(typeof(ZombiesFling), nameof(CorpseImpulsePrefix)));
                        patched++;
                    }
                    catch (System.Exception e)
                    {
                        ZombiesPlugin.Log.LogWarning($"Zombies fling: {t.FullName}.ApplyCorpseImpulse not hooked ({e.Message})");
                    }
                }
            }
            if (patched > 0)
                _overridesPatched = true;
        }

        /// <summary>Throw this body at <paramref name="velocity"/> when it next becomes a corpse (within 3 s).</summary>
        public static void Mark(Player zombie, Vector3 velocity)
        {
            if (zombie == null)
                return;
            PatchOverrides();
            ToFling[zombie] = (velocity, Time.time);
        }

        private static bool CorpseImpulsePrefix(Player __instance)
        {
            if (!ToFling.TryGetValue(__instance, out var fling))
                return true;
            ToFling.Remove(__instance);
            Corpse corpse = CorpseOf(__instance);
            if (corpse?.Ragdoll == null || Time.time - fling.at > 3f)
                return true;
            if (ZombiesPlugin.Instance != null)
                ZombiesPlugin.Instance.StartCoroutine(Throw(corpse.Ragdoll, fling.velocity));
            return false;
        }

        // The whole ragdoll, every bone at the same speed, over the first physics steps (the ragdoll clamps bones to
        // 2 m/s at first, so the throw is held a few steps to win and carry): the same as the Thundergun's fling
        private const int Steps = 8;

        private static IEnumerator Throw(CorpseRagdoll ragdoll, Vector3 velocity)
        {
            for (int step = 0; step < Steps; step++)
            {
                foreach (RigidbodySpawner spawner in ragdoll._rigidbodySpawners ?? new RigidbodySpawner[0])
                {
                    Rigidbody body = spawner?.Rigidbody;
                    if (body == null || body.isKinematic)
                        continue;
                    body.velocity = velocity;
                }
                yield return new WaitForFixedUpdate();
            }
        }

        public static void Reset() => ToFling.Clear();
    }
}
