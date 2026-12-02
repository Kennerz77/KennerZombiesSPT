using System;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Our zombies on EFT's bot mover, without what made them look lost (measured 2026-12-01 with ZombiesMotionProbe).
    /// Only our own zombies: every other bot moves as EFT made it. EFT moves a point along the route and stands the bot at
    /// that point plus its spacing from other bots (BotLocalAvoidance, up to 0.3 m).
    ///  - A new route's first corner: the route starts where the body is, and that start is its first corner, but the
    ///    point stays where it was. So the point first walked to where the body had been, the way the crowd had pushed it,
    ///    and the body went further that way. A moving player gets a new route every 0.15-0.35 s, so a chasing zombie
    ///    spent much of its time on that (one moving player: sideways 26% of the time, away from them 15%; with the start
    ///    skipped 3% and 1.5%).
    ///  - The spacing counted twice: the point put where the body is (a route after a stop, or the link to the navmesh with
    ///    no route) and the spacing added to it again: jumps of 0.3 m.
    /// (EarlyOut is ZombiesRounds.Rise's: a zombie out of the ground early goes at once instead of standing out its rise.)
    /// Turning off EFT's inertia as well (BotMoverInertion) was tried the same day: no better, so it's left alone.
    /// </summary>
    internal static class ZombiesMover
    {
        // Dev file "tune <name> on|off": each one off again in a running match, to compare
        internal static bool SkipStart = true, SpaceOnce = true, StopInReach = true, LockOn = true, EarlyOut = true;

        private static bool _patched;

        public static void Patch(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            try
            {
                harmony.Patch(AccessTools.Method(typeof(BotPathController), nameof(BotPathController.GoToByWay)),
                    postfix: new HarmonyMethod(typeof(ZombiesMover), nameof(PastItsStart)));
                harmony.Patch(AccessTools.Method(typeof(BotMoverImpostor), nameof(BotMoverImpostor.OnWayChangedAction)),
                    prefix: new HarmonyMethod(typeof(ZombiesMover), nameof(FromItsBody)));
                harmony.Patch(AccessTools.Method(typeof(BotMover), nameof(BotMover.SetPlayerToNavMesh)),
                    prefix: new HarmonyMethod(typeof(ZombiesMover), nameof(Link)));
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies mover: not patched, zombies move as EFT's bots do ({e.Message})");
            }
        }

        private const float AtCorner = 0.35f;

        // On to the first corner it isn't already at
        private static void PastItsStart(BotPathController __instance)
        {
            if (!SkipStart || !ZombiesRounds.IsOurs(__instance._owner))
                return;
            Vector3 at = __instance._owner.Position;
            AbstractBotPath path = __instance.CurPath;
            for (int i = 0; path != null && i < 4 && path.CurIndex < path.Length - 1; i++)
            {
                Vector3 to = path.GetPoint(path.CurIndex) - at;
                to.y = 0f;
                if (to.sqrMagnitude > AtCorner * AtCorner)
                    break;
                __instance.IncCornerIndex();
                path = __instance.CurPath;
            }
        }

        // A first route, or one after a stop: EFT puts the point where the body is, spacing and all
        private static void FromItsBody(BotMoverImpostor __instance, bool havePrevWay)
        {
            if (SpaceOnce && !havePrevWay && __instance.ActualPathController.CurPath != null && ZombiesRounds.IsOurs(__instance._owner))
                __instance.LocalAvoidance.DropOffset();
        }

        private static void Link(BotMover __instance)
        {
            BotOwner z = __instance._owner;
            // No route: it's linked from where the body is, spacing and all
            if (SpaceOnce && !__instance.HasPathAndNoComplete && ZombiesRounds.IsOurs(z))
                __instance.LocalAvoidance.DropOffset();
        }
    }
}
