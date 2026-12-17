using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine.LowLevel;

namespace KennerZombies
{
    /// <summary>
    /// Where a frame goes, in a build where Unity's profiler markers read nothing (2026-12-08: Kino dropped from 110 to
    /// ~23 fps with 5 zombies; our code ~1.3 ms; the markers' "WaitForPresentOnGfxThread 0.0" turned out to be the only
    /// marker returning anything, so it proved nothing about the GPU). A timestamp is put before every step of Unity's
    /// frame loop (PlayerLoop): the time from one stamp to the next is that step's. The steps that matter: scripts
    /// (Update.ScriptRunBehaviourUpdate, where the game's bots think), physics (FixedUpdate.PhysicsFixedUpdate), animation
    /// (PreLateUpdate.DirectorUpdateAnimation*), skinning (PostLateUpdate.UpdateAllSkinnedMeshes), rendering
    /// (PostLateUpdate.FinishFrameRendering: culling and drawing on the main thread, and its waits for the render thread
    /// and the GPU), and the time outside the loop (vsync, present). Installed once, with the frame report on (dev only).
    /// </summary>
    internal static class ZombiesLoopTrace
    {
        private const string Outside = "(outside the loop: present, vsync)";
        private static bool _installed;
        private static readonly List<string> Labels = new List<string>();
        private static readonly Dictionary<string, int> Ids = new Dictionary<string, int>();
        private static long[] _frame = new long[0];
        private static long[] _slow = new long[0];
        private static long[] _all = new long[0];
        private static int _lastId = -1;
        private static long _lastTs, _frameStart;
        private static int _slowFrames, _allFrames;
        private static long _slowTicks = (long)(Stopwatch.Frequency * 0.034);

        public static bool On => _installed;

        public static void Install()
        {
            if (_installed)
                return;
            _installed = true;
            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            if (root.subSystemList == null)
                return;
            Id(Outside);
            var phases = root.subSystemList.ToArray();
            for (int p = 0; p < phases.Length; p++)
            {
                PlayerLoopSystem phase = phases[p];
                string phaseName = phase.type?.Name ?? "phase" + p;
                var list = new List<PlayerLoopSystem>();
                bool first = p == 0;
                foreach (PlayerLoopSystem sub in phase.subSystemList ?? new PlayerLoopSystem[0])
                {
                    list.Add(Stamp(phaseName + "." + (sub.type?.Name ?? "?"), first));
                    first = false;
                    list.Add(sub);
                }
                // The phase's own end: what follows it until the next phase's first stamp (nothing, normally)
                list.Add(Stamp(p == phases.Length - 1 ? Outside : phaseName + " (end)", first));
                phase.subSystemList = list.ToArray();
                phases[p] = phase;
            }
            root.subSystemList = phases;
            PlayerLoop.SetPlayerLoop(root);
            ZombiesPlugin.Log.LogInfo($"Zombies loop trace: {Labels.Count} steps of the frame timed");
        }

        private static int Id(string label)
        {
            if (Ids.TryGetValue(label, out int id))
                return id;
            id = Labels.Count;
            Labels.Add(label);
            Ids[label] = id;
            System.Array.Resize(ref _frame, Labels.Count);
            System.Array.Resize(ref _slow, Labels.Count);
            System.Array.Resize(ref _all, Labels.Count);
            return id;
        }

        private static PlayerLoopSystem Stamp(string label, bool frameStart)
        {
            int id = Id(label);
            return new PlayerLoopSystem
            {
                type = typeof(ZombiesLoopTrace),
                updateDelegate = () => Tick(id, frameStart),
            };
        }

        // The step from the last stamp ends here; the frame ends at the first stamp of the loop
        private static void Tick(int id, bool frameStart)
        {
            long now = Stopwatch.GetTimestamp();
            if (_lastId >= 0)
                _frame[_lastId] += now - _lastTs;
            if (frameStart)
            {
                if (_frameStart > 0)
                {
                    bool slow = now - _frameStart > _slowTicks;
                    for (int i = 0; i < _frame.Length; i++)
                    {
                        _all[i] += _frame[i];
                        if (slow)
                            _slow[i] += _frame[i];
                    }
                    _allFrames++;
                    if (slow)
                        _slowFrames++;
                }
                System.Array.Clear(_frame, 0, _frame.Length);
                _frameStart = now;
            }
            _lastId = id;
            _lastTs = now;
        }

        /// <summary>
        /// The report's lines: the biggest steps, averaged over the slow frames (over 34 ms) and over every frame, since the
        /// last call; cleared after.
        /// </summary>
        public static string Report(int top)
        {
            if (!_installed || _allFrames == 0)
                return null;
            double ms = 1000.0 / Stopwatch.Frequency;
            var sb = new System.Text.StringBuilder();
            sb.Append($"\n   frame loop, every frame ({_allFrames}): " + string.Join(", ",
                Enumerable.Range(0, Labels.Count).OrderByDescending(i => _all[i]).Take(top).Select(i => $"{Labels[i]} {_all[i] * ms / _allFrames:0.0} ms")));
            if (_slowFrames > 0)
                sb.Append($"\n   frame loop, slow frames ({_slowFrames}): " + string.Join(", ",
                    Enumerable.Range(0, Labels.Count).OrderByDescending(i => _slow[i]).Take(top).Select(i => $"{Labels[i]} {_slow[i] * ms / _slowFrames:0.0} ms")));
            System.Array.Clear(_all, 0, _all.Length);
            System.Array.Clear(_slow, 0, _slow.Length);
            _allFrames = _slowFrames = 0;
            return sb.ToString();
        }
    }
}
