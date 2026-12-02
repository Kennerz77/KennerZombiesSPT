using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Dev only (the dev file's "probe on" / "probe off"; nothing runs without it): how every zombie moves on this game,
    /// frame by frame, so waiting, jitter, sliding and floating are numbers. Sorted by what the zombie is doing (the host
    /// knows; on a joined game all of them are "seen"). "probe off" logs the sums and the worst moments.
    /// </summary>
    [DefaultExecutionOrder(32100)]
    internal class ZombiesMotionProbe : MonoBehaviour
    {
        private class Track
        {
            public Vector3 Last, LastStep, WindowAt;
            public float WindowTime, StillSince = -1f, SideSince = -1f, AwaySince = -1f, StoppedAt = -1f, NextGround;
            public bool WaitLogged, SideLogged, AwayLogged, Moving;
            public string State;
        }

        private class Sum
        {
            public float Seconds, Moving, WaitFree, WaitQueued, Sideways, Away, Metres;
            public int Reversals, Jumps, MicroStops, Waits, GroundChecks, Floating, Sunk;
            public float WorstFloat, WorstSunk, WorstJump;
        }

        private const float StillSpeed = 0.12f, WaitFrom = 2.2f, WaitLog = 1f;
        private static ZombiesMotionProbe _it;
        private readonly Dictionary<Player, Track> _tracks = new Dictionary<Player, Track>();
        private readonly Dictionary<string, Sum> _sums = new Dictionary<string, Sum>();
        private readonly List<string> _events = new List<string>();
        private readonly Dictionary<string, int> _eventCount = new Dictionary<string, int>();
        private readonly Dictionary<string, float[]> _kinds = new Dictionary<string, float[]>(); // moving, sideways, away
        private float _began;
        private int _frames;
        private float _slowest;

        public static void Set(bool on)
        {
            if (_it != null)
            {
                _it.Report();
                Destroy(_it);
                _it = null;
            }
            if (on)
            {
                _it = ZombiesPlugin.Instance.gameObject.AddComponent<ZombiesMotionProbe>();
                _it._began = Time.time;
            }
        }

        private void Event(string kind, string text)
        {
            _eventCount.TryGetValue(kind, out int n);
            _eventCount[kind] = n + 1;
            if (n < 12)
                _events.Add($"{kind} at {Time.time - _began:0.0} s: {text}");
        }

        private void LateUpdate()
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            float dt = Time.deltaTime;
            if (world == null || dt <= 0f)
                return;
            _frames++;
            _slowest = Mathf.Max(_slowest, dt);
            List<Player> all = world.AllAlivePlayersList;
            List<Player> zombies = all.Where(p => p != null && ZombiesTeam.IsZombie(p) && p.HealthController?.IsAlive == true).ToList();
            List<Player> people = ZombiesTeam.List().Where(p => p != null && p.HealthController.IsAlive && ZombiesRounds.ProbeStanding(p)).ToList();
            foreach (Player gone in _tracks.Keys.Where(k => k == null || !zombies.Contains(k)).ToList())
                _tracks.Remove(gone);
            foreach (Player z in zombies)
                One(z, zombies, people, dt);
        }

        private void One(Player z, List<Player> zombies, List<Player> people, float dt)
        {
            Vector3 at = z.Transform.position;
            string state = ZombiesNet.IsHost ? ZombiesRounds.ProbeState(z.AIData?.BotOwner) : "seen";
            if (!_tracks.TryGetValue(z, out Track t) || t.State != state)
            {
                // New, or doing something else now: the last state's moves don't count for this one
                _tracks[z] = new Track { Last = at, WindowAt = at, WindowTime = Time.time, State = state };
                return;
            }
            if (!_sums.TryGetValue(state, out Sum s))
                _sums[state] = s = new Sum();
            s.Seconds += dt;
            Vector3 step = at - t.Last;
            float flat = new Vector2(step.x, step.z).magnitude;
            s.Metres += flat;
            // A step back on the one before: jitter
            if (flat > 0.004f && new Vector2(t.LastStep.x, t.LastStep.z).magnitude > 0.004f
                && step.x * t.LastStep.x + step.z * t.LastStep.z < 0f)
                s.Reversals++;
            // Further in one frame than 8 m/s allows, and over 25 cm: a jump
            if (step.magnitude > Mathf.Max(0.25f, 8f * dt))
            {
                s.Jumps++;
                s.WorstJump = Mathf.Max(s.WorstJump, step.magnitude);
                Event("jump", $"{state} zombie moved {step.magnitude:0.00} m in a {dt * 1000f:0} ms frame, {t.Last} to {at}");
            }
            t.Last = at;
            if (flat > 0.0005f)
                t.LastStep = step;

            // Its height over the ground under it, 4 times a second
            if (Time.time >= t.NextGround)
            {
                t.NextGround = Time.time + 0.25f;
                if (Physics.Raycast(at + Vector3.up * 0.6f, Vector3.down, out RaycastHit hit, 4f, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                {
                    float over = at.y - hit.point.y;
                    s.GroundChecks++;
                    if (over > 0.15f)
                    {
                        s.Floating++;
                        if (over > s.WorstFloat)
                        {
                            s.WorstFloat = over;
                            Event("float", $"{state} zombie {over:0.00} m over {hit.collider.name} at {at}");
                        }
                    }
                    else if (over < -0.15f)
                    {
                        s.Sunk++;
                        s.WorstSunk = Mathf.Max(s.WorstSunk, -over);
                    }
                }
            }

            // The rest from its speed over a fifth of a second
            float window = Time.time - t.WindowTime;
            if (window < 0.2f)
                return;
            Vector3 gone = at - t.WindowAt;
            gone.y = 0f;
            t.WindowAt = at;
            t.WindowTime = Time.time;
            float speed = gone.magnitude / window;
            bool moving = speed > StillSpeed;
            if (moving)
                s.Moving += window;
            // Walking, stopped under 0.6 s, walking again: a stutter
            if (t.Moving && !moving)
                t.StoppedAt = Time.time;
            else if (!t.Moving && moving && t.StoppedAt > 0f && Time.time - t.StoppedAt < 0.6f)
                s.MicroStops++;
            t.Moving = moving;

            Player target = people.OrderBy(p => (p.Transform.position - at).sqrMagnitude).FirstOrDefault();
            if (target == null)
                return;
            Vector3 to = target.Transform.position - at;
            to.y = 0f;
            float far = to.magnitude;

            // Standing still out of reach of everyone: free to go, or behind another zombie on the way
            if (!moving && far > WaitFrom)
            {
                if (t.StillSince < 0f)
                    t.StillSince = Time.time - window;
                bool queued = zombies.Any(o => o != z && Blocks(at, to, o.Transform.position));
                if (queued)
                    s.WaitQueued += window;
                else
                    s.WaitFree += window;
                if (!t.WaitLogged && Time.time - t.StillSince > WaitLog)
                {
                    t.WaitLogged = true;
                    s.Waits++;
                    Event(queued ? "wait behind another" : "WAIT, free to go",
                        $"{state} zombie at {at}, {far:0.0} m from {target.Profile?.Nickname}{(ZombiesNet.IsHost ? ", " + ZombiesRounds.ProbeRoute(z.AIData?.BotOwner) : "")}");
                }
            }
            else
            {
                t.StillSince = -1f;
                t.WaitLogged = false;
            }

            float[] byKind = null;
            if (state == "hunting")
            {
                string kind = ZombiesRounds.ProbeKind(z.AIData?.BotOwner);
                if (!_kinds.TryGetValue(kind, out byKind))
                    _kinds[kind] = byKind = new float[3];
                if (moving)
                    byKind[0] += window;
            }

            // Walking one way and facing another
            float off = moving && speed > 0.4f ? Vector3.Angle(gone, Vector3.ProjectOnPlane(z.Transform.forward, Vector3.up)) : 0f;
            if (off > 60f)
            {
                s.Sideways += window;
                if (byKind != null)
                    byKind[1] += window;
                if (t.SideSince < 0f)
                    t.SideSince = Time.time;
                if (!t.SideLogged && Time.time - t.SideSince > 0.5f)
                {
                    t.SideLogged = true;
                    Event("sideways", $"{state} zombie at {at} walks {off:0} degrees off its facing at {speed:0.0} m/s, {far:0.0} m from its player");
                }
            }
            else
            {
                t.SideSince = -1f;
                t.SideLogged = false;
            }

            // Walking away from the nearest player, with a clear line to them
            if (moving && speed > 0.4f && far > WaitFrom && Vector3.Angle(gone, to) > 110f
                && !Physics.Linecast(at + Vector3.up * 1.2f, target.Transform.position + Vector3.up * 1.2f, LayersMaskController.HighPolyWithTerrainMask))
            {
                s.Away += window;
                if (byKind != null)
                    byKind[2] += window;
                if (t.AwaySince < 0f)
                    t.AwaySince = Time.time;
                if (!t.AwayLogged && Time.time - t.AwaySince > 0.7f)
                {
                    t.AwayLogged = true;
                    Event("away", $"{state} zombie at {at} walks away from {target.Profile?.Nickname}, {far:0.0} m off in plain sight{(ZombiesNet.IsHost ? ", " + ZombiesRounds.ProbeRoute(z.AIData?.BotOwner) : "")}");
                }
            }
            else
            {
                t.AwaySince = -1f;
                t.AwayLogged = false;
            }
        }

        private static bool Blocks(Vector3 at, Vector3 to, Vector3 other)
        {
            Vector3 d = other - at;
            if (Mathf.Abs(d.y) > 1.5f)
                return false;
            d.y = 0f;
            return d.magnitude < 1.1f && Vector3.Angle(d, to) < 60f;
        }

        private void Report()
        {
            float secs = Mathf.Max(0.01f, Time.time - _began);
            ZombiesPlugin.Log.LogInfo($"[probe] {secs:0} s, {_frames / secs:0} frames a second, slowest frame {_slowest * 1000f:0} ms, {(ZombiesNet.IsHost ? "host" : "joined")}");
            foreach (KeyValuePair<string, Sum> kv in _sums.OrderByDescending(k => k.Value.Seconds))
            {
                Sum s = kv.Value;
                float min = Mathf.Max(0.001f, s.Seconds / 60f);
                ZombiesPlugin.Log.LogInfo($"[probe] {kv.Key}: {s.Seconds:0} zombie-seconds, moving {s.Moving / Mathf.Max(0.01f, s.Seconds) * 100f:0}%, {s.Metres / Mathf.Max(0.01f, s.Moving):0.00} m/s when moving"
                    + $" | per zombie-minute: stutters {s.MicroStops / min:0.0}, step reversals {s.Reversals / min:0.0}, jumps {s.Jumps / min:0.00} (worst {s.WorstJump:0.00} m)"
                    + $" | still and out of reach: free {s.WaitFree / s.Seconds * 100f:0.0}%, behind another {s.WaitQueued / s.Seconds * 100f:0.0}%, {s.Waits} over {WaitLog:0} s"
                    + $" | sideways {s.Sideways / s.Seconds * 100f:0.0}%, walking away {s.Away / s.Seconds * 100f:0.0}%"
                    + $" | floating {s.Floating} of {s.GroundChecks} (worst {s.WorstFloat:0.00} m), sunk {s.Sunk} (worst {s.WorstSunk:0.00} m)");
            }
            foreach (KeyValuePair<string, float[]> kv in _kinds)
                ZombiesPlugin.Log.LogInfo($"[probe] hunting by {kv.Key}: {kv.Value[0]:0} s moving, sideways {kv.Value[1] / Mathf.Max(0.01f, kv.Value[0]) * 100f:0.0}%, away {kv.Value[2] / Mathf.Max(0.01f, kv.Value[0]) * 100f:0.0}%");
            foreach (string e in _events)
                ZombiesPlugin.Log.LogInfo("[probe] " + e);
            foreach (KeyValuePair<string, int> kv in _eventCount)
                ZombiesPlugin.Log.LogInfo($"[probe] {kv.Key}: {kv.Value} in all");
            ZombiesPlugin.Log.LogInfo("[probe] end");
        }
    }
}
