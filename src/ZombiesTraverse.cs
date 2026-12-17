using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original zombies' own traversals (user, 2026-11-15: "drop from ledges: jump down, stumble, back to walking,
    /// smooth" and the window vaults): clips from the original game retargeted onto the zombies' bodies
    /// (tools/retarget_traversal.py -> data/zombie_traverse.json, every limb within 2 deg of the source).
    /// - Climb(): in through a barricade's window (traverse_v6; a crawler: crawl_mantle_over_36; a sprinter: run_mantle_over_36)
    /// - Drop(): down a nav link or a Map Kit ledge (a ledge, a hole in a floor): jump_down_36..160 picked by the height,
    ///   run_ and crawl_ versions.
    /// - JumpUp(): up a Map Kit ledge (user 2026-11-15: zombies jump up to a player above): jump_up_36..160 picked by the
    ///   height, run_ and crawl_ versions, the clip's climb put on the ledge's real edge.
    /// The host moves the body along the clip's own root motion fitted between the two spots (its forward travel and
    /// its drop stretched to the real ones), and every game plays the pose (Msg.Traverse), blended in and out of the
    /// game's own walk (ZombieAnimPlayer.Traverse).
    /// </summary>
    internal static class ZombiesTraverse
    {
        private const string Section = "21. Zombie animations (dev)";
        public static ConfigEntry<bool> WindowClimb, LedgeDrops, LedgeClimbs, BoardTears, WindowAttacks;
        public static ConfigEntry<float> Clearance, ClimbSpeed, LedgeClimbSpeed;

        // The original's jump-down heights (inches in its names) in metres, as retargeted
        private static readonly (string clip, float drop)[] Drops =
        {
            ("jump_down_36", 1.01f), ("jump_down_48", 1.35f), ("jump_down_72", 2.02f), ("jump_down_96", 2.69f),
            ("jump_down_128", 3.59f), ("jump_down_160", 4.50f),
        };
        private static readonly (string clip, float drop)[] RunDrops =
        {
            ("run_jump_down_36", 1.01f), ("run_jump_down_48", 1.35f), ("run_jump_down_72", 2.02f), ("run_jump_down_96", 2.69f),
        };
        private static readonly (string clip, float drop)[] CrawlDrops =
        {
            ("crawl_jump_down_36", 1.02f), ("crawl_jump_down_48", 1.37f), ("crawl_jump_down_72", 2.03f), ("crawl_jump_down_96", 2.69f),
        };

        // The original's jump-ups (inches in its names) in metres, as retargeted (crawl_jump_up_48 rises only 1.05 m: left out)
        private static readonly (string clip, float drop)[] Ups =
        {
            ("jump_up_36", 1.01f), ("jump_up_48", 1.35f), ("jump_up_72", 2.02f), ("jump_up_96", 2.69f),
            ("jump_up_128", 3.59f), ("jump_up_160", 4.49f),
        };
        private static readonly (string clip, float drop)[] RunUps =
        {
            ("run_jump_up_36", 1.02f), ("run_jump_up_48", 1.35f), ("run_jump_up_72", 2.02f), ("run_jump_up_96", 2.70f),
        };
        private static readonly (string clip, float drop)[] CrawlUps =
        {
            ("crawl_jump_up_36", 1.01f), ("crawl_jump_up_72", 2.02f), ("crawl_jump_up_96", 2.67f), ("crawl_jump_up_128", 3.59f),
            ("crawl_jump_up_160", 4.30f),
        };

        public static void Bind(ConfigFile config)
        {
            WindowClimb = config.Bind(Section, "Original window climb", true,
                "Zombies climb in through the barricades with the original's own climb animation (off: the game's vault, else the scripted arc).");
            LedgeDrops = config.Bind(Section, "Original ledge drops", true,
                "Zombies jump down ledges (Map Kit ledges and nav links) with the original's own jump-down animations.");
            LedgeClimbs = config.Bind(Section, "Original ledge jump-ups", true,
                "Zombies jump up Map Kit ledges to a player above with the original's own jump-up animations (off: they glide up).");
            LedgeClimbSpeed = config.Bind(Section, "Ledge jump-up speed", 1f, new ConfigDescription(
                "How fast the ledge jump-up plays (1 = the original's own speed; the high ones take 5-7 s).",
                new AcceptableValueRange<float>(0.5f, 2f)));
            // User, 2026-11-15 (the vaultingexample.mp4 reference): "they vault very high": the window clip clears 1.42 m (the
            // original's sill), the sandbags are 0.75-1.11 m: the lift is now cut to the sill each window measures
            Clearance = config.Bind(Section, "Window climb clearance", 0.12f, new ConfigDescription(
                "How far (m) the zombies' legs clear a window's sill when they climb over (the climb's height follows each window's own sill).",
                new AcceptableValueRange<float>(0f, 0.6f)));
            ClimbSpeed = config.Bind(Section, "Window climb speed", 1f, new ConfigDescription(
                "How fast the window climb plays (1 = the original's own speed; lower is slower and smoother).",
                new AcceptableValueRange<float>(0.5f, 1.5f)));
            // User, 2026-11-26: the board-tear and window-attack clips from the original (tools/retarget_traversal.py)
            BoardTears = config.Bind(Section, "Original board tears", true,
                "Zombies tear the boards off with the original's own grab, hold and pull (off: an arm swing and the board comes off). Crawlers always swing.");
            WindowAttacks = config.Bind(Section, "Original window attacks", true,
                "A zombie at a window swings in through it at a player standing just inside, with the original's own attack. Off: the old slap, which reached anyone within 1.3 m.");
        }

        public static bool CanClimb => WindowClimb?.Value != false && ZombiesAnim.TraverseReady;
        public static bool CanTear => BoardTears?.Value != false && ZombiesAnim.TraverseReady && ZombiesAnim.Get("boardtear_aligned_m_1_grab") != null;
        public static bool CanWindowAttack => WindowAttacks?.Value != false && ZombiesAnim.TraverseReady && ZombiesAnim.Get("win_attack_arm_l_out") != null;

        /// <summary>
        /// A board torn off the original's way (user, 2026-11-26): the zombie lines up where the original's grab puts its
        /// hands on the board, then grab (steps up, hands on), hold, pull (the board comes off <paramref name="rip"/>,
        /// it steps back), played back to back. The clip set is its tear place's (l / m / r across the window) and, of
        /// its six boards, the one whose hands meet this board's height (our windows aren't the original's size).
        /// done(false) when it can't run (nothing torn): the caller swings instead.
        /// </summary>
        public static IEnumerator Tear(BotOwner z, ZombiesBarricade b, int place, int places, Func<Vector3, Vector3> ground,
            Action<int> rip, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            if (body == null || b == null)
            {
                done(false);
                yield break;
            }
            string side = places >= 3 ? "lmr".Substring(Mathf.Clamp(place, 0, 2), 1) : places == 2 ? (place == 0 ? "l" : "r") : "m";
            // Facing in through the window (its front, +Z, is the outside); the zombie's right
            Vector3 fwd = -b.transform.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 0.0001f ? fwd.normalized : body.Transform.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            // Its place across the window: 0.55 m apart, left (its left) to right
            float across = places <= 1 ? 0f : (place - (places - 1) * 0.5f) * 0.55f;
            if (!b.ReserveBoard(6f, Vector3.Dot(right, b.transform.right) * across, out int index, out Vector3 grip))
            {
                done(false);
                yield break;
            }
            Vector3 here = body.Transform.position;
            ZombiesAnim.Clip grab = null;
            float bestOff = float.MaxValue;
            for (int n = 1; n <= 6; n++)
            {
                ZombiesAnim.Clip c = ZombiesAnim.Get($"boardtear_aligned_{side}_{n}_grab");
                if (c == null || c.ReachTime < 0f || c.Root == null)
                    continue;
                float off = Mathf.Abs(c.Reach.y - (grip.y - here.y));
                if (off < bestOff)
                {
                    bestOff = off;
                    grab = c;
                }
            }
            string stem = grab?.Name.Substring(0, grab.Name.Length - "_grab".Length);
            ZombiesAnim.Clip hold = stem == null ? null : ZombiesAnim.Get(stem + "_hold");
            ZombiesAnim.Clip pull = stem == null ? null : ZombiesAnim.Get(stem + "_pull");
            if (grab == null || hold == null || pull?.Root == null)
            {
                done(false);
                yield break;
            }
            // Where it starts so the grab's hands end on the board (along the ground), where the grab ends, and where
            // the pull takes it back to
            Vector3 start = ground(grip - right * grab.Reach.x - fwd * grab.Reach.z);
            // Never up onto what's in the way: the drop from the grip found the sandbags or the barricade itself at a
            // tall (door-sized) entry, and the zombie tore the boards hanging in the air (user, 2026-11-26)
            if (start.y > here.y + 0.35f || start.y < here.y - 0.6f)
                start.y = here.y;
            Vector4 ge = grab.Root[grab.Root.Length - 1], pe = pull.Root[pull.Root.Length - 1];
            Vector3 at = start + right * ge.x + fwd * ge.z;
            Vector3 back = at + right * pe.x + fwd * pe.z;
            at.y = back.y = start.y;
            // Into its start spot, turning to face in
            for (float t = 0f; t < 0.35f; t += Time.deltaTime)
            {
                if (body == null || !body.HealthController.IsAlive || ZombiesShock.Stopped(z))
                {
                    done(false);
                    yield break;
                }
                body.Teleport(Vector3.Lerp(here, start, Mathf.SmoothStep(0f, 1f, t / 0.35f)), false);
                ZombiesRounds.Face(z, start + fwd * 3f + Vector3.up * 1.2f);
                yield return null;
            }
            bool ok = false;
            yield return Play(z, body, grab.Name, start, at, r => ok = r, face: fwd, blendOut: false, settle: false);
            if (!ok || ZombiesShock.Stopped(z))
            {
                done(ok);
                yield break;
            }
            yield return Play(z, body, hold.Name, at, at, r => ok = r, face: fwd, blendIn: false, blendOut: false, settle: false);
            if (!ok || ZombiesShock.Stopped(z))
            {
                done(ok);
                yield break;
            }
            yield return Play(z, body, pull.Name, at, back, r => ok = r, face: fwd, blendIn: false,
                eventAt: pull.Length * 0.3f, onEvent: () => rip(index));
            ZombiesDebug.Log($"[ai] zombie tore board {index + 1} with {stem} (hands {bestOff:0.00} m off its height)");
            done(true);
        }

        /// <summary>
        /// The original's reach-through attack at a window (user, 2026-11-26): one of its two arm swings, in place, facing
        /// <paramref name="target"/>; at the swing's furthest reach <paramref name="hit"/> runs if <paramref name="lands"/>
        /// still says yes. done(false) when it can't run.
        /// </summary>
        public static IEnumerator WindowAttack(BotOwner z, Vector3 target, Func<bool> lands, Action hit, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            ZombiesAnim.Clip c = ZombiesAnim.Get(UnityEngine.Random.value < 0.5f ? "win_attack_arm_l_out" : "win_attack_arm_r_out");
            if (body == null || c == null || c.ReachTime < 0f)
            {
                done(false);
                yield break;
            }
            Vector3 here = body.Transform.position;
            bool ok = false;
            yield return Play(z, body, c.Name, here, here, r => ok = r, face: target - here, eventAt: c.ReachTime,
                onEvent: () =>
                {
                    if (lands())
                        hit();
                });
            done(ok);
        }
        public static bool CanDrop => LedgeDrops?.Value != false && ZombiesAnim.TraverseReady;
        public static bool CanJumpUp => LedgeClimbs?.Value != false && ZombiesAnim.TraverseReady;

        /// <summary>In through a barricade: from the outside spot to the landing inside, the window's colliders off meanwhile.</summary>
        public static IEnumerator Climb(BotOwner z, ZombiesBarricade b, Vector3 from, Vector3 to, bool sprinter, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            if (body == null || !CanClimb)
            {
                done(false);
                yield break;
            }
            string clip = ZombiesCrawlers.Is(body) ? "crawl_mantle_over_36" : sprinter ? "run_mantle_over_36" : "traverse_v6";
            List<Collider> off = b != null ? b.GetComponentsInChildren<Collider>(false).Where(c => c.enabled).ToList() : new List<Collider>();
            foreach (Collider c in off)
                c.enabled = false;
            float sill = Sill(b, from, to);
            bool ok = false;
            try
            {
                yield return Play(z, body, clip, from, to, r => ok = r, sill, ClimbSpeed?.Value ?? 1f);
            }
            finally
            {
                foreach (Collider c in off)
                    if (c != null)
                        c.enabled = true;
            }
            if (ok)
                ZombiesDebug.Log($"[traverse] climbed in with {clip} at {to} over a {sill:0.00} m sill");
            done(ok);
        }

        /// <summary>
        /// Over a seat row or a low wall on a level link (BO3's mantle_over links): the window climb's mantle with the
        /// obstacle's height as its sill. The plain walk across was pulled back by the bot's own mover every frame (user,
        /// 2026-12-11: "zombies still arent jumping over obstacles in the theatre"; log "walked a nav link: 0.0 m, 2.0 m short").
        /// </summary>
        public static IEnumerator Over(BotOwner z, Vector3 from, Vector3 to, float top, bool sprinter, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            if (body == null || !CanClimb)
            {
                done(false);
                yield break;
            }
            string clip = ZombiesCrawlers.Is(body) ? "crawl_mantle_over_36" : sprinter ? "run_mantle_over_36" : "traverse_v6";
            bool ok = false;
            yield return Play(z, body, clip, from, to, r => ok = r, Mathf.Clamp(top, 0.2f, 1.5f), ClimbSpeed?.Value ?? 1f);
            if (ok)
                ZombiesDebug.Log($"[traverse] mantled over a {top:0.00} m top with {clip}, {from} to {to}");
            done(ok);
        }

        /// <summary>Down a ledge (a one-way link's high end to its low end): the jump-down nearest the height.</summary>
        public static IEnumerator Drop(BotOwner z, Vector3 from, Vector3 to, bool sprinter, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            float height = from.y - to.y;
            if (body == null || !CanDrop || height < 0.6f)
            {
                done(false);
                yield break;
            }
            var set = ZombiesCrawlers.Is(body) ? CrawlDrops : sprinter && height < 3f ? RunDrops : Drops;
            var pick = set.OrderBy(d => Mathf.Abs(d.drop - height)).First();
            string clip = pick.clip;
            // Taller than the tallest clip (the user's 6 m bridge drops, 2026-11-16): played slower, as a fall takes
            // longer the higher it is (time goes with the square root of the height), so it doesn't drop at 1.5x speed
            float speed = height > pick.drop && pick.drop > 0.1f ? Mathf.Sqrt(pick.drop / height) : 1f;
            bool ok = false;
            yield return Play(z, body, clip, from, to, r => ok = r, 0f, speed);
            if (ok)
                ZombiesDebug.Log($"[traverse] dropped {height:0.0} m with {clip}{(speed < 1f ? $" at {speed:0.00}x (taller than the clip)" : "")}");
            done(ok);
        }

        /// <summary>Up a ledge (a link's low end to its high end): the jump-up nearest the height, its climb on the real edge.</summary>
        public static IEnumerator JumpUp(BotOwner z, Vector3 from, Vector3 to, bool sprinter, Action<bool> done)
        {
            Player body = z?.GetPlayer;
            float height = to.y - from.y;
            if (body == null || !CanJumpUp || height < 0.6f)
            {
                done(false);
                yield break;
            }
            var set = ZombiesCrawlers.Is(body) ? CrawlUps : sprinter && height < 3f ? RunUps : Ups;
            string clip = set.OrderBy(d => Mathf.Abs(d.drop - height)).First().clip;
            Vector3? edge = Edge(from, to);
            bool ok = false;
            yield return Play(z, body, clip, from, to, r => ok = r, 0f, LedgeClimbSpeed?.Value ?? 1f, edge);
            if (ok)
                ZombiesDebug.Log($"[traverse] jumped up {height:0.0} m with {clip}{(edge.HasValue ? "" : " (no edge found)")}");
            done(ok);
        }

        private static int _edgeMask = -1;

        /// <summary>
        /// Where a ledge's edge is between its low and high spots (at the high floor's height): the wall below it (a ray
        /// along the floor below), else where the high floor ends (rays down, walked back from the high spot: a bridge or
        /// a floor with nothing under its edge). Null when neither is found.
        /// </summary>
        private static Vector3? Edge(Vector3 low, Vector3 high)
        {
            try
            {
                if (_edgeMask == -1)
                    _edgeMask = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default");
                Vector3 flat = new Vector3(high.x - low.x, 0f, high.z - low.z);
                float dist = flat.magnitude;
                if (dist < 0.05f)
                    return null;
                Vector3 dir = flat / dist;
                if (Physics.Raycast(low + Vector3.up * 0.5f, dir, out RaycastHit wall, dist + 0.5f, _edgeMask, QueryTriggerInteraction.Ignore)
                    && wall.normal.y < 0.5f)
                    return new Vector3(wall.point.x, high.y, wall.point.z);
                Vector3 last = high;
                for (float back = 0f; back <= dist; back += 0.1f)
                {
                    Vector3 p = high - dir * back;
                    if (!Physics.Raycast(new Vector3(p.x, high.y + 0.5f, p.z), Vector3.down, 0.9f, _edgeMask, QueryTriggerInteraction.Ignore))
                        return back > 0f ? last : (Vector3?)null;
                    last = new Vector3(p.x, high.y, p.z);
                }
            }
            catch
            {
            }
            return null;
        }

        // The clip on every game, the body moved along its root (here, on the host) between the two spots: its forward
        // travel stretched to the real distance and its fall to the real drop, facing the way it goes. With an edge (a
        // jump-up): the clip's climb (its root at half the rise) put just off the real edge, the travel before and after
        // stretched to fit on each side of it.
        // face: which way the body looks (else along from -> to); blendIn / blendOut off for clips played back to back;
        // settle off for all but the last of those (the mover re-linked between them shifted the body); onEvent runs once
        // the clip is eventAt seconds in (a board coming off in the pull)
        private static IEnumerator Play(BotOwner z, Player body, string name, Vector3 from, Vector3 to, Action<bool> done,
            float sill = 0f, float speed = 1f, Vector3? edge = null, Vector3? face = null, bool blendIn = true, bool blendOut = true,
            bool settle = true, float eventAt = -1f, Action onEvent = null)
        {
            ZombiesAnim.Clip c = ZombiesAnim.PlayTraverse(body, name, sill, speed, blendIn, blendOut);
            if (c == null)
            {
                done(false);
                yield break;
            }
            if (ZombiesNet.Online)
                ZombiesNet.Traverse(body.ProfileId, name, sill, speed, blendIn, blendOut);
            Vector4 end = c.Root[c.Root.Length - 1];
            Vector3 flat = new Vector3(to.x - from.x, 0f, to.z - from.z);
            Vector3 facing = face.HasValue && new Vector3(face.Value.x, 0f, face.Value.z).sqrMagnitude > 0.0001f
                ? new Vector3(face.Value.x, 0f, face.Value.z).normalized
                : flat.sqrMagnitude > 0.0001f ? flat.normalized : body.Transform.forward;
            bool evented = onEvent == null;
            // The climb's spot: the clip's travel when it's half way up, and the real one just off the edge
            float clipKnee = -1f;
            Vector3 knee = Vector3.zero;
            if (edge.HasValue && Mathf.Abs(end.y) > 0.1f && end.z > 0.3f)
            {
                for (int i = 0; i < c.Root.Length; i++)
                    if (Mathf.Abs(c.Root[i].y) >= 0.5f * Mathf.Abs(end.y))
                    {
                        clipKnee = Mathf.Clamp(c.Root[i].z, 0.1f, end.z - 0.1f);
                        break;
                    }
                // Never behind where it starts or past where it lands
                float along = Vector3.Dot(edge.Value - facing * 0.3f - from, facing), total = Vector3.Dot(to - from, facing);
                knee = from + facing * Mathf.Clamp(along, 0f, Mathf.Max(0f, total));
            }
            try
            {
                z.Mover?.Stop();
                z.Sprint(false);
            }
            catch
            {
            }
            speed = Mathf.Clamp(speed, 0.3f, 2f);
            for (float t = 0f; t < c.Length; t += Time.deltaTime * speed)
            {
                if (body == null || !body.HealthController.IsAlive)
                {
                    done(false);
                    yield break;
                }
                // Shocked mid-climb or mid-drop (the Wunderwaffe): its tesla clip has taken over the pose, so the body
                // stops moving along this one and is set down on the floor under it (it walked on, shocked, before)
                if (ZombiesShock.Stopped(z))
                {
                    Vector3 here = body.Transform.position;
                    if (Physics.Raycast(here + Vector3.up * 0.5f, Vector3.down, out RaycastHit floor, 12f,
                            LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default"), QueryTriggerInteraction.Ignore))
                        here = floor.point;
                    Settle(z, body, here);
                    ZombiesDebug.Log($"[ai] zombie shocked during {name}: stopped at {here}");
                    done(true);
                    yield break;
                }
                if (!evented && t >= eventAt)
                {
                    evented = true;
                    try
                    {
                        onEvent();
                    }
                    catch (Exception e)
                    {
                        ZombiesDebug.Log($"[ai] {name} event failed: {e.Message}");
                    }
                }
                Vector4 r = ZombiesAnim.RootAt(c, t);
                float across = Mathf.Abs(end.z) > 0.05f ? Mathf.Clamp01(r.z / end.z) : t / c.Length;
                // Its fall: the clip's own drop (the stumble is in the pose), or along with the travel when it has none
                float down = Mathf.Abs(end.y) > 0.1f ? Mathf.Clamp01(r.y / end.y) : across;
                Vector3 at = new Vector3(Mathf.Lerp(from.x, to.x, across), Mathf.Lerp(from.y, to.y, down), Mathf.Lerp(from.z, to.z, across));
                if (clipKnee > 0f)
                {
                    Vector3 flatAt = r.z <= clipKnee ? Vector3.Lerp(from, knee, Mathf.Clamp01(r.z / clipKnee))
                        : Vector3.Lerp(knee, to, Mathf.Clamp01((r.z - clipKnee) / (end.z - clipKnee)));
                    at = new Vector3(flatAt.x, at.y, flatAt.z);
                }
                body.Teleport(at, false);
                ZombiesRounds.Face(z, at + facing * 3f + Vector3.up * 1.2f);
                yield return null;
            }
            if (!evented && body != null && body.HealthController.IsAlive)
            {
                try
                {
                    onEvent();
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"[ai] {name} event failed: {e.Message}");
                }
            }
            if (body != null && body.HealthController.IsAlive)
            {
                if (settle)
                    Settle(z, body, to);
                else
                    body.Teleport(to, false);
            }
            done(true);
        }

        /// <summary>
        /// Puts the body down at a spot through the bot's own mover: it lets the move stand and links the bot to the
        /// navmesh there. A plain teleport left the mover's last linked spot up on the ledge, and with a path to follow
        /// it put the zombie straight back there (user, 2026-11-17: "once a zombie drops it teleports them right back up").
        /// </summary>
        private static void Settle(BotOwner z, Player body, Vector3 to)
        {
            try
            {
                if (z?.Mover != null)
                {
                    // The mover takes the height of its last good link for a second after it (still the bridge
                    // above, 6 m up and under a metre aside): re-linked there, the zombie went straight back up
                    // (user, 2026-11-17, after the first fix). Its last good link is where it landed now
                    z.Mover._lastGoodCastPoint = to;
                    z.Mover._lastGoodCastPointTime = Time.time;
                    z.Mover.Teleport(to);
                    z.Mover.SetPlayerToNavMesh(to);
                }
                else
                    body.Teleport(to, false);
            }
            catch
            {
                body.Teleport(to, false);
            }
        }

        /// <summary>
        /// A window's sill above the floor outside it (the window's own colliders already off): straight down through the
        /// window's middle onto whatever's there (sandbags, a wall, a ledge). 1 m if nothing sensible is found.
        /// </summary>
        private static float Sill(ZombiesBarricade b, Vector3 from, Vector3 to)
        {
            try
            {
                float floor = from.y;
                if (Physics.Raycast(from + Vector3.up * 0.5f, Vector3.down, out RaycastHit ground, 2f, ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore))
                    floor = ground.point.y;
                Vector3 mid = b != null ? b.transform.position : (from + to) * 0.5f;
                mid.y = floor + 1.6f;
                float best = -1f;
                foreach (RaycastHit hit in Physics.RaycastAll(mid, Vector3.down, 1.6f, ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider == null || hit.collider.GetComponentInParent<Player>() != null)
                        continue;
                    best = Mathf.Max(best, hit.point.y - floor);
                }
                return best >= 0.2f && best <= 1.5f ? best : 1f;
            }
            catch
            {
                return 1f;
            }
        }

        /// <summary>The host said this zombie is climbing or dropping now: the pose here (its moves come from the network).</summary>
        public static void PlayRemote(string profileId, string clip, float sill, float speed, bool blendIn = true, bool blendOut = true)
        {
            GameWorld world = Comfort.Common.Singleton<GameWorld>.Instance;
            if (world == null || string.IsNullOrEmpty(profileId))
                return;
            foreach (Player p in world.AllAlivePlayersList)
                if (p != null && p.ProfileId == profileId)
                {
                    ZombiesAnim.PlayTraverse(p, clip, sill, speed, blendIn, blendOut);
                    return;
                }
        }
    }
}
