using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The stutter hunt (the user: moving and looking go in steps in a match, smooth in a normal raid): each of the
    /// match's per-frame jobs is timed, with the memory it takes (garbage the collector must clear; Unity's collector
    /// stops the whole game while it runs). Every 5 s the log gets the frame rate, the worst frames, how often the
    /// collector ran, and the jobs that cost the most time and memory.
    /// </summary>
    internal static class ZombiesProfile
    {
        private class Cost
        {
            public double Ms, WorstMs;
            public long Bytes;
            public int Calls;
        }

        private static readonly Dictionary<string, Cost> Costs = new Dictionary<string, Cost>();
        private static readonly Stopwatch Watch = new Stopwatch();
        private static float _since = -1f, _worstFrame;
        private static int _frames, _slowFrames, _gcStart, _gcInSlow;
        private static int _lastGc;


        // Jobs that have thrown (said once in the log each)
        private static readonly HashSet<string> Failed = new HashSet<string>();

        /// <summary>
        /// Runs one job, timed. A job that throws is logged (once) and the rest of the frame goes on: the score HUD
        /// throwing every frame once stopped the match's fade-in further down the same OnGUI, so the match never loaded
        /// in (no round 1, the loading music playing on: user, 2026-11-28).
        /// </summary>
        /// <summary>
        /// The same with an argument, for a job that needs the player: call it with a lambda that captures nothing
        /// (p => X.Tick(p)), which the compiler makes once. "() => X.Tick(me)" made a closure and a delegate every
        /// frame for each of the match's 23 ticks (2026-12-16).
        /// </summary>
        public static void Measure<T>(string name, Action<T> job, T arg)
        {
            if (!ZombiesDebug.FrameReportOn)
            {
                try
                {
                    job(arg);
                }
                catch (Exception e)
                {
                    if (Failed.Add(name))
                        ZombiesPlugin.Log.LogError($"Zombies: {name} failed ({e.GetType().Name}: {e.Message}); carrying on without it this frame\n{e.StackTrace}");
                }
                return;
            }
            long before = GC.GetTotalMemory(false);
            Watch.Restart();
            try
            {
                job(arg);
            }
            catch (Exception e)
            {
                if (Failed.Add(name))
                    ZombiesPlugin.Log.LogError($"Zombies: {name} failed ({e.GetType().Name}: {e.Message}); carrying on without it this frame\n{e.StackTrace}");
            }
            finally
            {
                Watch.Stop();
                Count(name, Watch.Elapsed.TotalMilliseconds, GC.GetTotalMemory(false) - before);
            }
        }

        private static void Count(string name, double ms, long bytes)
        {
            if (!Costs.TryGetValue(name, out Cost c))
                Costs[name] = c = new Cost();
            c.Ms += ms;
            c.WorstMs = Math.Max(c.WorstMs, ms);
            c.Calls++;
            if (bytes > 0)
                c.Bytes += bytes;
        }

        private static long _probeAt;

        /// <summary>
        /// Memory made between two probes inside one job, to find which part of it makes garbage (frame report only):
        /// ProbeStart() first, then Probe("part") after each part. Shown in the report's memory lines.
        /// </summary>
        public static void ProbeStart()
        {
            if (ZombiesDebug.FrameReportOn)
                _probeAt = GC.GetTotalMemory(false);
        }

        public static void Probe(string name)
        {
            if (!ZombiesDebug.FrameReportOn)
                return;
            long now = GC.GetTotalMemory(false);
            Count(name, 0, now - _probeAt);
            _probeAt = now;
        }

        public static void Measure(string name, Action job)
        {
            // Not timed with "Detailed log" off (release default): the job still runs, and one that throws is still
            // caught and logged once, so a broken HUD piece can't stall the match
            if (!ZombiesDebug.FrameReportOn)
            {
                try
                {
                    job();
                }
                catch (Exception e)
                {
                    if (Failed.Add(name))
                        ZombiesPlugin.Log.LogError($"Zombies: {name} failed ({e.GetType().Name}: {e.Message}); carrying on without it this frame\n{e.StackTrace}");
                }
                return;
            }
            long before = GC.GetTotalMemory(false);
            Watch.Restart();
            try
            {
                job();
            }
            catch (Exception e)
            {
                if (Failed.Add(name))
                    ZombiesPlugin.Log.LogError($"Zombies: {name} failed ({e.GetType().Name}: {e.Message}); carrying on without it this frame\n{e.StackTrace}");
            }
            finally
            {
                Watch.Stop();
                long after = GC.GetTotalMemory(false);
                if (!Costs.TryGetValue(name, out Cost c))
                    Costs[name] = c = new Cost();
                double ms = Watch.Elapsed.TotalMilliseconds;
                c.Ms += ms;
                c.WorstMs = Math.Max(c.WorstMs, ms);
                c.Calls++;
                if (after > before)
                    c.Bytes += after - before;
            }
        }

        // ---------- Where a slow frame went (2026-11-29: two ~40 ms frames a second in zombies matches, none in a normal
        // raid, never in the mode's timed jobs). Unity's own profiler markers, read through ProfilerRecorder: on each frame
        // over 34 ms, how long each part of the game's loop took in it; the 5 s report lists the biggest on average ----------
        private static readonly string[] MarkerNames =
        {
            "Update.ScriptRunBehaviourUpdate", "PreLateUpdate.ScriptRunBehaviourLateUpdate", "FixedUpdate.ScriptRunBehaviourFixedUpdate",
            "Update.ScriptRunDelayedDynamicFrameRate", "FixedUpdate.PhysicsFixedUpdate", "PreUpdate.AIUpdatePostScript",
            "PreLateUpdate.DirectorUpdateAnimationBegin", "PreLateUpdate.DirectorUpdateAnimationEnd", "PostLateUpdate.UpdateAllSkinnedMeshes",
            "PreLateUpdate.ParticleSystemBeginUpdateAll", "PostLateUpdate.UpdateAudio", "PostLateUpdate.FinishFrameRendering",
            "Gfx.WaitForPresentOnGfxThread", "GC.Collect", "Loading.ReadObject", "Initialization.AsyncUploadTimeSlicedUpdate",
            "PostLateUpdate.UpdateAllRenderers", "Camera.Render",
        };
        private static Unity.Profiling.ProfilerRecorder[] _recorders;
        private static bool _markersLive;
        private static int _slowSeen;
        private static readonly Dictionary<string, double> SlowIn = new Dictionary<string, double>();

        private static readonly Dictionary<string, double> SlowOurs = new Dictionary<string, double>();
        private static double _slowOursTotal;
        private static readonly Dictionary<string, double> SlowGame = new Dictionary<string, double>();

        private static void Markers(float dt)
        {
            // Our own code's time in the frame just finished (every Kennerz mod's Updates and coroutines, ZombiesFrameTrace)
            try
            {
                if (ZombiesMatch.Active)
                {
                    ZombiesFrameTrace.PatchOnce(ZombiesPlugin.HarmonyInstance);
                    ZombiesLoopTrace.Install();
                    if (!ZombiesFrameTrace.GameOn)
                    {
                        EFT.BotOwner first = ZombiesRounds.Zombies.FirstOrDefault(z => z != null && z.GetPlayer != null);
                        if (first != null)
                            ZombiesFrameTrace.PatchGame(ZombiesPlugin.HarmonyInstance, first);
                    }
                }
                if (ZombiesFrameTrace.On)
                {
                    double ours = ZombiesFrameTrace.Take(SlowOurs, dt > 0.034f);
                    ZombiesFrameTrace.TakeGame(SlowGame, dt > 0.034f);
                    if (dt > 0.034f)
                        _slowOursTotal += ours;
                }
            }
            catch (Exception e)
            {
                if (Failed.Add("frame trace"))
                    ZombiesPlugin.Log.LogWarning($"Zombies: frame trace failed ({e.Message})");
            }
            try
            {
                if (_recorders == null)
                {
                    _recorders = MarkerNames.Select(n => Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Internal, n, 1)).ToArray();
                    return;
                }
                if (dt <= 0.034f)
                    return;
                _slowSeen++;
                for (int i = 0; i < _recorders.Length; i++)
                {
                    if (!_recorders[i].Valid)
                        continue;
                    double ms = _recorders[i].LastValue / 1e6;
                    if (ms <= 0.0)
                        continue;
                    _markersLive = true;
                    string name = MarkerNames[i].Substring(MarkerNames[i].IndexOf('.') + 1);
                    SlowIn[name] = (SlowIn.TryGetValue(name, out double had) ? had : 0.0) + ms;
                }
            }
            catch (Exception e)
            {
                if (Failed.Add("profiler markers"))
                    ZombiesPlugin.Log.LogWarning($"Zombies: profiler markers not read ({e.Message})");
            }
        }

        /// <summary>Once a frame (the match's Update).</summary>
        public static void Frame()
        {
            // The 5 s report only with "Detailed log" on (it was in every release log too)
            if (!ZombiesDebug.FrameReportOn)
            {
                _since = -1f;
                Costs.Clear();
                return;
            }
            float dt = Time.unscaledDeltaTime;
            Markers(dt);
            int gc = GC.CollectionCount(0);
            if (_since < 0f)
            {
                _since = Time.unscaledTime;
                _gcStart = gc;
                _lastGc = gc;
                return;
            }
            _frames++;
            _worstFrame = Mathf.Max(_worstFrame, dt);
            if (dt > 0.034f)
            {
                _slowFrames++;
                if (gc != _lastGc)
                    _gcInSlow++;
            }
            _lastGc = gc;
            float span = Time.unscaledTime - _since;
            if (span < 5f)
                return;
            var sb = new StringBuilder();
            sb.Append($"[profile] {_frames / span:0} fps over {span:0.0} s, worst frame {_worstFrame * 1000f:0} ms, {_slowFrames} frames over 34 ms " +
                      $"({_gcInSlow} with a garbage collection), collections {gc - _gcStart}, heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
            foreach (var kv in Costs.OrderByDescending(k => k.Value.Ms).Take(6))
                sb.Append($"\n   {kv.Key}: {kv.Value.Ms / Math.Max(1, _frames):0.00} ms/frame (worst {kv.Value.WorstMs:0.0}), {kv.Value.Bytes / span / 1024f:0} KB/s");
            foreach (var kv in Costs.Where(k => k.Value.Bytes / span > 10 * 1024).OrderByDescending(k => k.Value.Bytes).Take(14))
                sb.Append($"\n   memory: {kv.Key} {kv.Value.Bytes / span / 1024f:0} KB/s");
            if (_slowSeen > 0)
            {
                sb.Append(_markersLive
                    ? $"\n   slow frames ({_slowSeen}) spent most in: " + string.Join(", ", SlowIn.OrderByDescending(k => k.Value).Take(5).Select(k => $"{k.Key} {k.Value / _slowSeen:0.0} ms"))
                    : "\n   slow frames: the game's own timings (profiler markers) aren't available in this build");
                if (ZombiesFrameTrace.On)
                    sb.Append($"\n   slow frames: our mods' code {_slowOursTotal / _slowSeen:0.0} ms of each on average; most: " +
                              string.Join(", ", SlowOurs.OrderByDescending(k => k.Value).Take(6).Select(k => $"{k.Key} {k.Value / _slowSeen:0.0} ms")));
                if (ZombiesFrameTrace.GameOn && SlowGame.Count > 0)
                    sb.Append($"\n   slow frames: the zombies' game code: " +
                              string.Join(", ", SlowGame.OrderByDescending(k => k.Value).Take(10).Select(k => $"{k.Key} {k.Value / _slowSeen:0.0} ms")));
                SlowIn.Clear();
                SlowOurs.Clear();
                SlowGame.Clear();
                _slowOursTotal = 0;
                _slowSeen = 0;
            }
            string loop = ZombiesLoopTrace.Report(8);
            if (loop != null)
                sb.Append(loop);
            ZombiesPlugin.Log.LogInfo(sb.ToString());
            Costs.Clear();
            _since = Time.unscaledTime;
            _frames = _slowFrames = _gcInSlow = 0;
            _gcStart = gc;
            _worstFrame = 0f;
        }
    }
}
