using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// An animation level of detail for the zombies' bodies. Each zombie's body animator costs about 0.13 ms a frame,
    /// and a crowd of 24 round the player took the game from about 85 fps to 53 (K8, 2026-12-16: 3.2 ms of the 19 ms
    /// frame was their animators). With a crowd, each body animator is updated only every 2nd frame (the nearest few
    /// every frame), every 3rd or 4th far off or behind the camera, each time with all the time it missed.
    /// Two ways to do it, picked by <see cref="Mode"/>:
    /// 1, by hand: the animator switched off and stepped here with Update(time), as the game itself does when it
    ///    fast-forwards a player onto a mounted gun. Each step runs on the main thread, one after another.
    /// 2, Unity's own pass: the animator switched on only on its frames, its speed raised to make up the frames it
    ///    missed. Unity's pass runs the animators side by side on worker threads.
    /// Not on a headless host (nothing is drawn there). A zombie that dies is let go and left switched off: the game
    /// switches its body animator off itself as it dies, for the ragdoll.
    /// </summary>
    internal static class ZombiesAnimLod
    {
        private const string Section = "29. Performance";
        private static ConfigEntry<bool> _on;
        private static ConfigEntry<int> _from;
        private static ConfigEntry<float> _full;

        public static bool On => _on?.Value != false;

        /// <summary>1: stepped by hand; 2: Unity's own pass on its frames only (see the class notes).</summary>
        // Measured (K54, B1, 24 zombies within 2 m, 5 windows each, 2026-12-16): off 17.6 ms a frame, by hand 18.5 ms
        // (slower: one after another on the main thread), Unity's pass 16.6 ms. So mode 2.
        internal static int Mode = 2;
        private static int _modeWas;
        private const int NearestFull = 3;

        public static void Bind(ConfigFile config)
        {
            _on = config.Bind(Section, "Zombie animation level of detail", true,
                "With a crowd of zombies, their bodies animate a little less often (the nearest few and close ones every frame). Saves frame time with many zombies round you.");
            _from = config.Bind(Section, "Animation level of detail from zombies", 6, new ConfigDescription(
                "Only with at least this many zombies about: fewer, and every zombie animates every frame.", new AcceptableValueRange<int>(1, 64)));
            _full = config.Bind(Section, "Full animation within m", 4f, new ConfigDescription(
                "The nearest three zombies animate every frame when they're this close to the camera.", new AcceptableValueRange<float>(0f, 20f)));
        }

        private sealed class Driven
        {
            public Player Player;
            public IAnimator Animator;
            public bool KeepWas;
            public float BaseSpeed, SetSpeed;
            public bool OnByUs;
            public float Owed, Distance;
            public int Phase;
            public bool Seen; // still a zombie about at the last look
        }

        private static readonly Dictionary<Player, Driven> Taken = new Dictionary<Player, Driven>();
        private static readonly List<Driven> Steps = new List<Driven>();
        private static readonly List<Player> Gone = new List<Player>();
        private static float _nextLook;
        private static int _frame, _zombies, _nextPhase;
        private static Camera _camera;
        private static bool _broken;

        /// <summary>Started once with the plugin: runs after every script's Update and before Unity animates, each frame.</summary>
        public static IEnumerator Run()
        {
            while (true)
            {
                yield return null;
                try
                {
                    Step();
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogError($"Zombies: animation level of detail failed ({e.GetType().Name}: {e.Message}); every zombie animates as normal\n{e.StackTrace}");
                    _broken = true;
                    try
                    {
                        LetAllGo();
                    }
                    catch
                    {
                        Taken.Clear();
                        Steps.Clear();
                    }
                }
            }
        }

        private static bool Alive(Player p) => p != null && p.HealthController != null && p.HealthController.IsAlive;

        private static void Step()
        {
            if (Mode != _modeWas)
            {
                LetAllGo();
                _modeWas = Mode;
            }
            if (_broken || !On || ZombiesNet.Headless || !ZombiesMatch.Active || !Singleton<GameWorld>.Instantiated)
            {
                if (Taken.Count > 0)
                    LetAllGo();
                return;
            }
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 0.5f;
                Look();
            }
            if (_zombies < (_from?.Value ?? 6))
            {
                if (Taken.Count > 0)
                    LetAllGo();
                return;
            }
            _frame++;
            float dt = Time.deltaTime;
            if (dt <= 0f)
                return;
            Vector3 eye = _camera != null ? _camera.transform.position : Vector3.zero;
            // Dead, gone or swapped: let go. Dead ones stay switched off (the game did that for the ragdoll); one the game
            // switched on itself is the game's again
            for (int i = Steps.Count - 1; i >= 0; i--)
            {
                Driven d = Steps[i];
                Player p = d.Player;
                bool same = p != null && ReferenceEquals(p.BodyAnimatorCommon, d.Animator);
                if (!Alive(p) || !same || d.Animator.enabled && !d.OnByUs)
                {
                    LetGo(d, Alive(p) && same && !d.Animator.enabled);
                    continue;
                }
                d.Distance = _camera != null ? Vector3.Distance(eye, p.Transform.position) : 0f;
            }
            // The nearest few close ones animate every frame (the ones slapping you)
            float n1 = float.MaxValue, n2 = float.MaxValue, n3 = float.MaxValue;
            foreach (Driven d in Steps)
            {
                float x = d.Distance;
                if (x < n1)
                {
                    n3 = n2;
                    n2 = n1;
                    n1 = x;
                }
                else if (x < n2)
                {
                    n3 = n2;
                    n2 = x;
                }
                else if (x < n3)
                    n3 = x;
            }
            float fullWithin = Mathf.Min(_full?.Value ?? 4f, n3);
            foreach (Driven d in Steps)
            {
                d.Owed += dt;
                int every = d.Distance <= fullWithin ? 1 : Every(d);
                bool due = (_frame + d.Phase) % every == 0;
                if (Mode == 1)
                {
                    if (!due)
                        continue;
                    d.Animator.Update(d.Owed);
                    d.Owed = 0f;
                    continue;
                }
                // Mode 2: on for this frame's pass, its speed making up the frames it missed; off again on the next
                if (d.OnByUs && Mathf.Abs(d.Animator.speed - d.SetSpeed) > 0.0001f)
                    d.BaseSpeed = d.Animator.speed; // the game set a new speed while we held it
                else if (!d.OnByUs && Mathf.Abs(d.Animator.speed - d.BaseSpeed) > 0.0001f)
                    d.BaseSpeed = d.Animator.speed;
                if (due)
                {
                    float speed = d.BaseSpeed * d.Owed / dt;
                    d.Animator.speed = d.SetSpeed = speed;
                    if (!d.Animator.enabled)
                        d.Animator.enabled = true;
                    d.OnByUs = true;
                    d.Owed = 0f;
                }
                else if (d.OnByUs)
                {
                    d.Animator.enabled = false;
                    d.Animator.speed = d.BaseSpeed;
                    d.OnByUs = false;
                }
            }
        }

        private static int Every(Driven d)
        {
            if (_camera == null)
                return 2;
            Vector3 view = _camera.WorldToViewportPoint(d.Player.Transform.position + Vector3.up);
            bool onScreen = view.z > 0f && view.x > -0.1f && view.x < 1.1f && view.y > -0.1f && view.y < 1.1f;
            if (onScreen)
                return d.Distance < 30f ? 2 : 3;
            return d.Distance < 30f ? 3 : 4;
        }

        // Twice a second: the zombies about now, new ones taken, ones no longer about let go
        private static void Look()
        {
            _camera = Camera.main;
            foreach (Driven d in Taken.Values)
                d.Seen = false;
            _zombies = 0;
            foreach (Player p in Singleton<GameWorld>.Instance.AllAlivePlayersList)
            {
                if (p == null || p.IsYourPlayer || !ZombiesTeam.IsZombie(p) || !Alive(p))
                    continue;
                _zombies++;
                if (Taken.TryGetValue(p, out Driven had))
                {
                    had.Seen = true;
                    continue;
                }
                // The game steps this one by hand itself: left alone
                if (p.BodyUpdateMode == Player.EUpdateMode.Manual)
                    continue;
                IAnimator a = p.BodyAnimatorCommon;
                if (a == null || !a.enabled)
                    continue;
                var d = new Driven
                {
                    Player = p, Animator = a, KeepWas = a.keepAnimatorControllerStateOnDisable, BaseSpeed = a.speed, SetSpeed = a.speed,
                    Phase = _nextPhase++ % 12, Seen = true, OnByUs = true,
                };
                Taken[p] = d;
                Steps.Add(d);
            }
            Gone.Clear();
            foreach (var kv in Taken)
                if (!kv.Value.Seen)
                    Gone.Add(kv.Key);
            foreach (Player p in Gone)
                LetGo(Taken[p], Alive(p));
            if (_zombies < (_from?.Value ?? 6))
                return;
            // Taken over only with a crowd about: its state kept while it's off (as the game does), and in mode 1 switched
            // off for good (stepped in Step from the next frame on)
            foreach (Driven d in Steps)
                if (!d.Animator.keepAnimatorControllerStateOnDisable)
                {
                    d.Animator.keepAnimatorControllerStateOnDisable = true;
                    if (Mode == 1 && d.Animator.enabled)
                    {
                        d.Animator.enabled = false;
                        d.OnByUs = false;
                        d.Owed = 0f;
                    }
                }
        }

        private static void LetGo(Driven d, bool switchBackOn)
        {
            Steps.Remove(d);
            if (d.Player != null)
                Taken.Remove(d.Player);
            else
                RemoveNull(d);
            try
            {
                if (d.Animator == null)
                    return;
                d.Animator.speed = d.BaseSpeed;
                if (switchBackOn && !d.Animator.enabled)
                    d.Animator.enabled = true;
                d.Animator.keepAnimatorControllerStateOnDisable = d.KeepWas;
            }
            catch
            {
                // its body went with the zombie
            }
        }

        private static void RemoveNull(Driven d)
        {
            Player key = null;
            foreach (var kv in Taken)
                if (kv.Value == d)
                {
                    key = kv.Key;
                    break;
                }
            if (!ReferenceEquals(key, null))
                Taken.Remove(key);
        }

        /// <summary>Every zombie back to animating itself (crowd gone, switched off, match over).</summary>
        public static void LetAllGo()
        {
            for (int i = Steps.Count - 1; i >= 0; i--)
            {
                Driven d = Steps[i];
                Player p = d.Player;
                LetGo(d, Alive(p) && ReferenceEquals(p.BodyAnimatorCommon, d.Animator));
            }
            Taken.Clear();
            Steps.Clear();
        }
    }
}
