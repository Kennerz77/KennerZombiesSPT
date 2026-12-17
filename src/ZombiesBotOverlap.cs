using System.Runtime.CompilerServices;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The zombies skip EFT's head-overlap push in a zombies match (user, 2026-12-08: "performance is still tanked").
    /// Every frame, inside the animation step, each player's MovementContext.LimitMotionXZ asks PlayerOverlapManager
    /// where the head collider would be after this frame's motion. That means an OverlapSphere against the low-poly,
    /// door and terrain layers, then Physics.ComputePenetration against up to 16 colliders, then a nudge back out of walls.
    /// On Kino those are big merged mesh colliders, and the frame trace measured 24-36 ms a frame for 5-7 zombies
    /// (state:PlayerStateContainer.OnStateMove, nearly all of it in move:MovementContext.LimitMotionXZ).
    /// A zombie walks the navmesh and its character controller still keeps its body out of the walls, so the head
    /// push changes nothing you'd see. Fika's remote players skip it the same way (ObservedMovementContext keeps only
    /// InputMotionBeforeLimit). Your own player and every bot in a normal raid keep it.
    /// </summary>
    internal static class ZombiesBotOverlap
    {
        private static readonly AccessTools.FieldRef<MovementContext, Player> PlayerOf =
            AccessTools.FieldRefAccess<MovementContext, Player>("_player");

        // Whether a player is a zombie, worked out once per player (the role never changes)
        private static readonly ConditionalWeakTable<Player, object> Zombies = new ConditionalWeakTable<Player, object>();
        private static readonly object Yes = new object(), No = new object();

        public static void Patch(Harmony harmony)
        {
            var m = AccessTools.Method(typeof(MovementContext), nameof(MovementContext.LimitMotionXZ));
            if (m != null)
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(ZombiesBotOverlap), nameof(SkipForZombies)),
                    postfix: new HarmonyMethod(typeof(ZombiesBotOverlap), nameof(Measured)));
        }

        // ZombiesDebug only: who still runs the full head push, and what it costs (user, 2026-12-14: round 25 on Kino
        // spent 6-7 ms a frame in LimitMotionXZ although the zombies skip it; the player's own, or bots not taken as
        // zombies?). One line every 10 s.
        private static readonly System.Diagnostics.Stopwatch Watch = new System.Diagnostics.Stopwatch();
        private static double _mineMs, _othersMs, _worstMs;
        private static int _mineCalls, _otherCalls, _frames, _lastFrame;
        private static string _worstWho;
        private static float _nextReport;

        private static void Measured(MovementContext __instance, bool __runOriginal)
        {
            if (!Watch.IsRunning)
                return;
            Watch.Stop();
            if (!__runOriginal)
                return;
            double ms = Watch.Elapsed.TotalMilliseconds;
            Player p = PlayerOf(__instance);
            if (p != null && p.IsYourPlayer)
            {
                _mineMs += ms;
                _mineCalls++;
            }
            else
            {
                _othersMs += ms;
                _otherCalls++;
            }
            if (ms > _worstMs)
            {
                _worstMs = ms;
                _worstWho = p == null ? "?" : $"{(p.IsYourPlayer ? "you" : p.Profile?.Info?.Settings?.Role.ToString() ?? "bot")} at {p.Transform.position}";
            }
            if (Time.frameCount != _lastFrame)
            {
                _lastFrame = Time.frameCount;
                _frames++;
            }
            if (Time.unscaledTime < _nextReport)
                return;
            _nextReport = Time.unscaledTime + 10f;
            if (_frames > 0)
                ZombiesDebug.Log($"head push (LimitMotionXZ, run in full): yours {_mineMs / _frames:0.00} ms/frame ({_mineCalls} calls), " +
                                 $"others {_othersMs / _frames:0.00} ms/frame ({_otherCalls} calls), worst {_worstMs:0.0} ms ({_worstWho})");
            _mineMs = _othersMs = _worstMs = 0;
            _mineCalls = _otherCalls = _frames = 0;
        }

        private static bool SkipForZombies(MovementContext __instance, ref Vector3 motion, float deltaTime)
        {
            if (!ZombiesMatch.Active)
                return true;
            if (ZombiesDebug.On)
                Watch.Restart();
            Player p = PlayerOf(__instance);
            if (p == null || !p.IsAI)
                return true;
            object z = Zombies.GetValue(p, x =>
            {
                if (!ZombiesTeam.IsZombie(x))
                    return No;
                // Once per zombie: it walks through the map's player clips
                ZombiesPlayerClips.ForZombie(x);
                return Yes;
            });
            if (z != Yes)
                return true;
            // What the original sets before its overlap push: the animation reads it
            if (deltaTime > 0f)
                __instance.InputMotionBeforeLimit = motion / deltaTime;
            return false;
        }
    }
}
