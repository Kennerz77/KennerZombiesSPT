using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Kino's Nova 6 crawlers, the original's "quads" (user, 2026-12-12):
    /// - The ceilings are whole until the power goes on (the map's "[Ceiling Break power|visit] ..." objects: a patch of
    ///   ceiling over each of the theatre's holes, or a hidden hole in a whole ceiling). The switch thrown: the crawlers'
    ///   screech through the whole map, then the theatre's and the stage's ceilings are knocked in, one after another. The
    ///   foyer's and the dining room's are knocked in the first time a player is under them after that.
    /// - From then on, every round, about three in ten of the zombies to come (F12) is a crawler instead, counted in the round
    ///   and under the alive cap like any zombie. It comes out of a broken ceiling near the players (the map's
    ///   "[Crawler Spawn] ..." spots, BO3's quad_location structs, in an active zone): down the wall on all fours where
    ///   the spot is on a wall (the theatre), else it drops out of the hole.
    /// - Some glow green (F12 share). Only those burst into a small cloud of Nova 6 gas as they die: standing in it blurs
    ///   the view, slows you a little and takes a little health; the cloud thins out after a few seconds. The others die
    ///   limp on the floor (the body stays a while, then sinks away).
    /// A crawler is one of our zombie bots (the host's AI, health, points, power-ups and Fika's sync all as for zombies)
    /// with the human body hidden and the original's quad (zombies.bundle zm_quad) drawn on it, as the hellhounds are.
    /// The host says which bots are crawlers and where each came in (Msg.Nova); every game draws them, breaks the
    /// ceilings and makes the gas.
    /// </summary>
    internal static class ZombiesNova
    {
        private const string Section = "28. Nova 6 crawlers";
        private static ConfigEntry<bool> _on;
        private static ConfigEntry<float> _share, _aura, _gasDamage, _gasReach, _gasSeconds, _gasSlow, _size, _turn, _wallPitch, _pace;

        private static readonly HashSet<string> Ids = new HashSet<string>();

        public static void Bind(ConfigFile config)
        {
            _on = config.Bind(Section, "Nova 6 crawlers", true,
                "On maps with crawler spots (Kino): from the round the power goes on, some of each round's zombies are Nova 6 crawlers.");
            // (A new name: the old 0.17 made them rare, user 2026-12-12)
            _share = config.Bind(Section, "Crawler share of zombies after power", 0.3f, new ConfigDescription(
                "Once the power is on, the chance that the next zombie to come is a crawler instead, where there's a broken " +
                "ceiling near the players (they count in the round and the alive cap).",
                new AcceptableValueRange<float>(0f, 0.8f)));
            _aura = config.Bind(Section, "Green glow share", 0.35f, new ConfigDescription(
                "The share of crawlers that glow green.", new AcceptableValueRange<float>(0f, 1f)));
            _gasDamage = config.Bind(Section, "Gas damage per second", 8f, new ConfigDescription(
                "The health the Nova 6 gas takes each second you stand in it. 0 = harmless.", new AcceptableValueRange<float>(0f, 60f)));
            // (A new name: 2.4 m was too wide, user 2026-12-13: "nova6 gas clouds could be smaller aoe")
            _gasReach = config.Bind(Section, "Gas cloud reach (m)", 1.5f, new ConfigDescription(
                "How far the gas cloud reaches from where the crawler died.", new AcceptableValueRange<float>(0.5f, 6f)));
            _gasSeconds = config.Bind(Section, "Gas cloud lasts (s)", 6f, new ConfigDescription(
                "How long the gas cloud hangs there.", new AcceptableValueRange<float>(1f, 20f)));
            _gasSlow = config.Bind(Section, "Gas walking speed", 0.7f, new ConfigDescription(
                "Your walking and sprinting speed in the gas (1 = not slowed).", new AcceptableValueRange<float>(0.2f, 1f)));
            // (A new name: the old "x walker" 1.25 made every crawler a sprinter, far too fast for its anims, user 2026-12-12)
            _pace = config.Bind(Section, "Crawler pace (share of a full run)", 0.36f, new ConfigDescription(
                "How fast crawlers scuttle at first (0.36 is about 1.8 m/s, the quad's own sprint pace); a little faster each round " +
                "from round 10, to 0.55 at most.", new AcceptableValueRange<float>(0.15f, 0.9f)));
            _size = config.Bind(Section, "Crawler size (m)", 1.8f, new ConfigDescription(
                "The crawler model's size, stood up (it's fitted to this; on all fours it's about half).", new AcceptableValueRange<float>(0.8f, 2.6f)));
            _turn = config.Bind(Section, "Crawler turn (degrees)", 90f, new ConfigDescription(
                "Turns the crawler model on its body, if it ever faces the wrong way.", new AcceptableValueRange<float>(-180f, 180f)));
            _wallPitch = config.Bind(Section, "Wall climb pitch (degrees)", 90f, new ConfigDescription(
                "Spins the crawler on the wall about the wall's normal (90 = as its own wall clip has it, head down; if it ever shows turned on the wall).",
                new AcceptableValueRange<float>(-180f, 180f)));
        }

        public static float Height => _size?.Value ?? 1.8f;
        public static float Turn => _turn?.Value ?? 90f;
        public static float Pace => _pace?.Value ?? 0.36f;

        /// <summary>A crawler's pace in a round (never a sprinter's: its anims are matched to its ground speed).</summary>
        public static float PaceFor(int round) =>
            Mathf.Min(Mathf.Max(Pace, 0.55f), Pace + Mathf.Max(0, round - 10) * 0.01f) * UnityEngine.Random.Range(0.93f, 1.07f);

        // The quad's clips' own ground speeds (their tag_origin travel, BO3's quad_crawl / _crawl_run / _crawl_sprint) at
        // a 1.8 m body: what each plays at 1x
        private const float CrawlClip = 0.73f, RunClip = 1.33f, SprintClip = 2.03f;
        // The prefab, in its own units (measured off the prefab 2026-12-13, logs/quad_measure.txt): its wall clip's wall side off its origin, and how
        // far its skin reaches under its lowest hand or foot bone on the floor clips
        private const float WallSide = 1.63f, SkinUnder = 0.17f;

        public static bool Is(Player p) => p != null && Ids.Contains(p.ProfileId);

        public static bool Is(BotOwner z) => z != null && Is(z.GetPlayer);

        // A crawler the Thundergun just hit (its blast kills): thrown with the rest, never bursting into gas (user,
        // 2026-12-13: "nova 6 zombies killed by the thundergun should still fly with the rest, and the nova 6 could not
        // set off")
        private static readonly Dictionary<string, float> ThunderedAt = new Dictionary<string, float>();

        internal static void Thundered(Player p)
        {
            if (Is(p))
                ThunderedAt[p.ProfileId] = Time.time;
        }

        private static bool WasThundered(Player p) =>
            p != null && ThunderedAt.TryGetValue(p.ProfileId, out float at) && Time.time - at < 1.5f;

        // EFT's own culling (OfflinePlayerCulling.ApplyVisibleState) sets forceRenderingOff on a bot's whole body each
        // time it comes into or goes out of view: a crawler's or hound's hidden human body came back on, bent and
        // stretched (user, 2026-12-13: "some zombies although rare will still have that weird model transformation"; the
        // log had its head back on 33 times). Put out again in the same call, before anything is drawn
        private static bool _cullPatched;

        internal static void PatchCulling(Harmony harmony)
        {
            if (_cullPatched)
                return;
            _cullPatched = true;
            var m = AccessTools.Method(typeof(OfflinePlayerCulling), nameof(OfflinePlayerCulling.ApplyVisibleState));
            if (m == null)
            {
                ZombiesPlugin.Log.LogWarning("Zombies: EFT's player culling not found: crawler and hound bodies may show");
                return;
            }
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(ZombiesNova), nameof(AfterCulling)));
        }

        private static void AfterCulling(OfflinePlayerCulling __instance)
        {
            try
            {
                Player p = __instance?._player;
                if (p == null || !ZombiesMatch.Active)
                    return;
                QuadLook quad = p.GetComponent<QuadLook>();
                if (quad != null)
                    quad.KeepHidden(false);
                ZombiesDogs.HoundLook hound = p.GetComponent<ZombiesDogs.HoundLook>();
                if (hound != null)
                    hound.KeepHidden();
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"nova: culling re-hide failed ({e.Message})");
            }
        }

        // ---------- The map's spots and ceilings ----------

        private sealed class Spot
        {
            public Vector3 At, Floor, WallNormal;
            public Quaternion Facing;
            public bool Wall;
            public int Zone;
            public Ceiling Under;
            // Every walkable floor straight under it, top first (Kino's theatre walls: an opera box ledge at y 13 over
            // the stalls at y 0). The one used is the first a player can walk to from (user's log, 2026-12-13: 38 crawlers
            // "stuck inside" at (-20, 13, -23), on a box ledge with no way off it)
            public List<Vector3> Floors = new List<Vector3>();
            public int FloorAt = -1; // which of Floors leads to a player (-1: none), as of CheckedUntil
            public float CheckedUntil;
        }

        private sealed class Ceiling
        {
            public GameObject Root;
            public string Name;
            public bool Power, Broken, Patch;
            public Vector3 At;
            public int Zone;
            public List<GameObject> Edges = new List<GameObject>();
            public float BreakAt = -1f;
        }

        private static readonly List<Spot> Spots = new List<Spot>();
        private static readonly List<Ceiling> Ceilings = new List<Ceiling>();
        private static bool _powered, _driver;

        public static bool MapHasCrawlers => _on?.Value != false && Spots.Count > 0;

        /// <summary>A new match's rounds (ZombiesRounds): no crawlers yet, no gas.</summary>
        public static void Clear()
        {
            Ids.Clear();
            Clouds.Clear();
            ThunderedAt.Clear();
            QuadLook.ClearBodies();
            _gasBlur = 0f;
            _inGasUntil = -100f;
            _lastSpot = null;
        }

        /// <summary>The match is built (every game): the crawler spots and the ceilings found, all ceilings whole.</summary>
        public static void Start()
        {
            Clear();
            Spots.Clear();
            Ceilings.Clear();
            _powered = false;
            if (!_driver && ZombiesPlugin.Instance != null)
            {
                _driver = true;
                ZombiesPlugin.Instance.gameObject.AddComponent<Driver>();
            }
            var edges = new Dictionary<string, List<GameObject>>();
            var all = UnityEngine.Object.FindObjectsOfType<Transform>(true);
            foreach (Transform t in all)
            {
                if (t == null)
                    continue;
                string n = t.name;
                if (n.StartsWith("[Ceiling Edge ") && n.IndexOf("] ") > 0)
                {
                    string hole = n.Substring("[Ceiling Edge ".Length, n.IndexOf("] ") - "[Ceiling Edge ".Length);
                    if (!edges.TryGetValue(hole, out var list))
                        edges[hole] = list = new List<GameObject>();
                    list.Add(t.gameObject);
                }
            }
            foreach (Transform t in all)
            {
                if (t == null || !t.name.StartsWith("[Ceiling Break ") || t.name.IndexOf("] ") < 0)
                    continue;
                string kind = t.name.Substring("[Ceiling Break ".Length, t.name.IndexOf("] ") - "[Ceiling Break ".Length).Trim();
                var c = new Ceiling
                {
                    Root = t.gameObject,
                    Name = t.name.Substring(t.name.IndexOf("] ") + 2),
                    Power = kind == "power",
                    // A made hole's children are its hidden pieces ("hole ..."); anything else is a patch over a hole
                    Patch = !t.Cast<Transform>().Any(ch => ch.name.StartsWith("hole ")),
                };
                c.At = c.Patch ? Middle(t.gameObject) : t.position;
                if (edges.TryGetValue(c.Name, out var list))
                    c.Edges = list;
                c.Zone = ZombiesZones.ZoneNear(FloorUnder(c.At + Vector3.down * 0.3f) ?? c.At, 3f);
                Whole(c);
                Ceilings.Add(c);
            }
            foreach (Transform t in all)
            {
                if (t == null || !t.name.StartsWith("[Crawler Spawn]"))
                    continue;
                var s = new Spot { At = t.position, Facing = t.rotation };
                // On a wall (within 1.5 m in front or behind): it comes down the wall
                int mask = Solid;
                foreach (Vector3 dir in new[] { t.forward, -t.forward, t.right, -t.right })
                {
                    Vector3 flat = new Vector3(dir.x, 0f, dir.z).normalized;
                    if (flat.sqrMagnitude > 0.5f && Physics.Raycast(s.At, flat, out RaycastHit hit, 1.5f, mask, QueryTriggerInteraction.Ignore)
                        && Mathf.Abs(hit.normal.y) < 0.4f)
                    {
                        s.Wall = true;
                        s.WallNormal = new Vector3(hit.normal.x, 0f, hit.normal.z).normalized;
                        s.At = hit.point + s.WallNormal * 0.25f;
                        break;
                    }
                }
                Vector3 inRoom = s.Wall ? s.At + s.WallNormal * 1.2f : s.At;
                Vector3? floor = FloorUnder(inRoom);
                if (!floor.HasValue)
                {
                    ZombiesDebug.Log($"nova: no floor under crawler spot {t.name} at {s.At}: not used");
                    continue;
                }
                s.Floor = floor.Value;
                s.Floors = FloorsUnder(inRoom, floor.Value);
                s.Zone = ZombiesZones.ZoneNear(s.Floor, 3f);
                s.Under = Ceilings.Where(c => Flat(c.At - s.At) < 10f && Mathf.Abs(c.At.y - s.At.y) < 6f)
                    .OrderBy(c => Flat(c.At - s.At)).FirstOrDefault();
                Spots.Add(s);
            }
            ZombiesPlugin.Log.LogInfo($"Zombies Nova 6: {Spots.Count} crawler spot(s), {Ceilings.Count} ceiling break(s) " +
                                      $"({Ceilings.Count(c => c.Power)} at the power, {Ceilings.Count(c => !c.Power)} when visited)");
            if (MapHasCrawlers)
                Warm();
            // The power already on (a map powered from the start, or a client that heard the host's switch before its build)
            if (ZombiesMatch.PowerIsOn)
                PowerOn(true);
        }

        private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        private static int Solid => LayerMask.GetMask("Default", "HighPolyCollider", "LowPolyCollider", "Terrain");

        private static Vector3 Middle(GameObject g)
        {
            var rs = g.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0)
                return g.transform.position;
            Bounds b = rs[0].bounds;
            foreach (Renderer r in rs)
                b.Encapsulate(r.bounds);
            return b.center;
        }

        // The walkable floor under a point: the first surface down, then the navmesh near it
        private static Vector3? FloorUnder(Vector3 p)
        {
            int mask = Solid;
            Vector3 from = p;
            if (Physics.Raycast(p + Vector3.down * 0.2f, Vector3.down, out RaycastHit hit, 40f, mask, QueryTriggerInteraction.Ignore))
                from = hit.point;
            if (UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit nav, 2.5f, UnityEngine.AI.NavMesh.AllAreas))
                return nav.position;
            if (UnityEngine.AI.NavMesh.SamplePosition(from, out nav, 5f, UnityEngine.AI.NavMesh.AllAreas))
                return nav.position;
            return null;
        }

        // Every walkable floor down from a point, top first: the first (FloorUnder's), then each surface further down
        // with navmesh within 1 m of it, at least 1.5 m under the last. Once per spot, at the map's build.
        private static List<Vector3> FloorsUnder(Vector3 p, Vector3 first)
        {
            var floors = new List<Vector3> { first };
            RaycastHit[] hits = Physics.RaycastAll(p + Vector3.down * 0.2f, Vector3.down, 40f, Solid, QueryTriggerInteraction.Ignore);
            foreach (RaycastHit h in hits.OrderBy(h => h.distance))
            {
                if (h.point.y > floors[floors.Count - 1].y - 1.5f)
                    continue;
                if (UnityEngine.AI.NavMesh.SamplePosition(h.point, out UnityEngine.AI.NavMeshHit nav, 1f, UnityEngine.AI.NavMesh.AllAreas)
                    && nav.position.y < floors[floors.Count - 1].y - 1.5f)
                    floors.Add(nav.position);
            }
            return floors;
        }

        private static readonly UnityEngine.AI.NavMeshPath FloorPath = new UnityEngine.AI.NavMeshPath();

        // The floor a crawler from this spot lands on: the first (top down) with a walk on the navmesh to a player; none
        // (a ledge with no way off, a room shut off by a door): null, and the spot isn't used. Looked at again every 5 s.
        private static Vector3? LandingFor(Spot s, List<Player> players)
        {
            if (Time.time >= s.CheckedUntil)
            {
                s.CheckedUntil = Time.time + 5f;
                int was = s.FloorAt;
                s.FloorAt = -1;
                for (int i = 0; i < s.Floors.Count && s.FloorAt < 0; i++)
                    foreach (Player p in players)
                    {
                        if (!UnityEngine.AI.NavMesh.SamplePosition(p.Transform.position, out UnityEngine.AI.NavMeshHit at, 2f, UnityEngine.AI.NavMesh.AllAreas))
                            continue;
                        if (UnityEngine.AI.NavMesh.CalculatePath(s.Floors[i], at.position, UnityEngine.AI.NavMesh.AllAreas, FloorPath)
                            && FloorPath.status == UnityEngine.AI.NavMeshPathStatus.PathComplete)
                        {
                            s.FloorAt = i;
                            break;
                        }
                    }
                if (s.FloorAt != was)
                    ZombiesDebug.Log($"nova: crawler spot at {s.At}: {(s.FloorAt < 0 ? "no floor under it leads to a player" : $"lands at {s.Floors[s.FloorAt]} (floor {s.FloorAt + 1} of {s.Floors.Count})")}");
            }
            return s.FloorAt < 0 ? (Vector3?)null : s.Floors[s.FloorAt];
        }

        // A ceiling as it is before the power: its patch up, its hole's pieces hidden
        private static void Whole(Ceiling c)
        {
            if (c.Root == null)
                return;
            if (c.Patch)
                c.Root.SetActive(true);
            else
                foreach (Transform ch in c.Root.transform)
                    ch.gameObject.SetActive(false);
            foreach (GameObject e in c.Edges)
                if (e != null)
                    e.SetActive(false);
        }

        // ---------- The power ----------

        /// <summary>
        /// The power goes on (every game): the screech through the whole map, then the theatre's and stage's ceilings are
        /// knocked in one after another. A map powered from the start: knocked in at once, no screech.
        /// </summary>
        public static void PowerOn(bool quiet = false)
        {
            if (_powered || Ceilings.Count == 0 && Spots.Count == 0)
                return;
            _powered = true;
            if (quiet)
            {
                foreach (Ceiling c in Ceilings.Where(c => c.Power))
                    Break(c, false);
                return;
            }
            ZombiesSounds.Head("zm_quad_screech", 0.9f);
            int i = 0;
            foreach (Ceiling c in Ceilings.Where(c => c.Power).OrderBy(_ => UnityEngine.Random.value))
                c.BreakAt = Time.time + 2.2f + i++ * UnityEngine.Random.Range(0.9f, 1.6f);
            ZombiesPlugin.Log.LogInfo($"Zombies Nova 6: the power's on: {i} ceiling(s) in the theatre and on the stage coming down");
        }

        private sealed class Driver : MonoBehaviour
        {
            private float _nextVisit;

            private void Update()
            {
                if (!ZombiesMatch.Active)
                    return;
                foreach (Ceiling c in Ceilings)
                    if (!c.Broken && c.BreakAt > 0f && Time.time >= c.BreakAt)
                        Break(c, true);
                // After the power, a ceiling still whole comes down 1.5 s after a player is first under it
                if (_powered && Time.time >= _nextVisit)
                {
                    _nextVisit = Time.time + 0.5f;
                    var team = ZombiesTeam.List().Where(p => p != null && p.HealthController != null && p.HealthController.IsAlive).ToList();
                    foreach (Ceiling c in Ceilings)
                    {
                        if (c.Broken || c.BreakAt > 0f || c.Power)
                            continue;
                        if (team.Any(p => Under(c, p.Transform.position)))
                        {
                            c.BreakAt = Time.time + 1.5f;
                            ZombiesSounds.At("zm_quad_roof_hit_#", c.At, 1f, 40f);
                        }
                    }
                }
                Gas();
            }
        }

        // A player is in the room under a ceiling: its zone (zones on the map), close enough under it
        private static bool Under(Ceiling c, Vector3 p)
        {
            if (Flat(p - c.At) > 12f || p.y > c.At.y || c.At.y - p.y > 14f)
                return false;
            if (c.Zone == 0 || !ZombiesZones.Any)
                return Flat(p - c.At) < 8f;
            return ZombiesZones.ZoneNear(p, 2f) == c.Zone;
        }

        // Knocked in: a couple of thuds, the patch gone and the hole's broken edge showing, plaster falling and dust
        private static void Break(Ceiling c, bool loud)
        {
            if (c.Broken)
                return;
            c.Broken = true;
            if (c.Root != null)
            {
                if (c.Patch)
                    c.Root.SetActive(false);
                else
                    foreach (Transform ch in c.Root.transform)
                        ch.gameObject.SetActive(true);
            }
            foreach (GameObject e in c.Edges)
                if (e != null)
                    e.SetActive(true);
            if (!loud)
                return;
            ZombiesSounds.At("zm_quad_roof_hit_#", c.At, 1f, 45f);
            ZombiesSounds.At("zm_quad_roof_break_#", c.At, 1f, 55f);
            // The crawlers up there roar as it gives (user, 2026-12-12: scary noises with the ceilings breaking);
            // one roar at a time, so a run of ceilings in the power-on cascade doesn't stack them
            if (Time.time >= _nextRoar)
            {
                _nextRoar = Time.time + 1.1f;
                ZombiesPlugin.Instance.StartCoroutine(Roar(c.At + Vector3.up * 0.5f, UnityEngine.Random.Range(0.15f, 0.4f)));
            }
            ZombiesPlugin.Instance.StartCoroutine(Debris(c.At, Mat(c)));
            ZombiesDebug.Log($"nova: ceiling {c.Name} knocked in at {c.At}");
        }

        private static float _nextRoar;

        private static System.Collections.IEnumerator Roar(Vector3 at, float delay)
        {
            yield return new WaitForSeconds(delay);
            if (ZombiesMatch.Active)
                ZombiesSounds.At("zm_quad_roar_#", at, 1f, 70f);
        }

        private static Material Mat(Ceiling c)
        {
            Renderer r = c.Root != null ? c.Root.GetComponentInChildren<Renderer>(true) : null;
            if (r == null && c.Edges.Count > 0 && c.Edges[0] != null)
                r = c.Edges[0].GetComponentInChildren<Renderer>(true);
            return r != null ? r.sharedMaterial : null;
        }

        // Chunks of plaster falling out of the hole to the floor (no collision of their own: nothing for a player to trip on)
        private static System.Collections.IEnumerator Debris(Vector3 at, Material mat)
        {
            var bits = new List<(Transform t, Vector3 v, Vector3 spin, float floor)>();
            for (int i = 0; i < 9; i++)
            {
                GameObject g = GameObject.CreatePrimitive(PrimitiveType.Cube);
                g.name = "zm_quad_debris";
                UnityEngine.Object.Destroy(g.GetComponent<Collider>());
                Vector3 p = at + new Vector3(UnityEngine.Random.Range(-1f, 1f), -0.2f, UnityEngine.Random.Range(-1f, 1f));
                g.transform.position = p;
                g.transform.rotation = UnityEngine.Random.rotation;
                g.transform.localScale = new Vector3(UnityEngine.Random.Range(0.12f, 0.4f), UnityEngine.Random.Range(0.03f, 0.08f), UnityEngine.Random.Range(0.12f, 0.35f));
                var r = g.GetComponent<Renderer>();
                if (mat != null)
                    r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                float floor = Physics.Raycast(p, Vector3.down, out RaycastHit hit, 30f, Solid, QueryTriggerInteraction.Ignore) ? hit.point.y + 0.03f : p.y - 30f;
                bits.Add((g.transform, new Vector3(UnityEngine.Random.Range(-1f, 1f), UnityEngine.Random.Range(-2f, 0f), UnityEngine.Random.Range(-1f, 1f)),
                    UnityEngine.Random.insideUnitSphere * 400f, floor));
            }
            Dust(at, new Color(0.55f, 0.5f, 0.45f, 0.35f), 3f, 2.5f, 1.2f);
            bool landed = false;
            for (float t = 0f; t < 7f; t += Time.deltaTime)
            {
                float dt = Time.deltaTime;
                for (int i = 0; i < bits.Count; i++)
                {
                    var b = bits[i];
                    if (b.t == null || b.t.position.y <= b.floor)
                        continue;
                    b.v += Vector3.down * Gravity * dt;
                    Vector3 p = b.t.position + b.v * dt;
                    if (p.y <= b.floor)
                    {
                        p.y = b.floor;
                        if (!landed)
                        {
                            landed = true;
                            ZombiesSounds.At("zm_quad_roof_land_#", p, 0.9f, 40f);
                        }
                    }
                    else
                        b.t.Rotate(b.spin * dt, Space.World);
                    b.t.position = p;
                    bits[i] = b;
                }
                yield return null;
            }
            foreach (var b in bits)
                if (b.t != null)
                    UnityEngine.Object.Destroy(b.t.gameObject);
        }

        // ---------- Spawning (host) ----------

        /// <summary>Crawlers come in this round: the power is on, the map has spots, it's a normal round.</summary>
        public static bool Due => _powered && MapHasCrawlers && ZombiesMatch.PowerIsOn;

        public static float Share => _share?.Value ?? 0.3f;

        /// <summary>The most crawlers alive at once: a third of the alive cap ("some but not all").</summary>
        public static int AliveCap(int maxAlive) => Mathf.Max(2, Mathf.CeilToInt(maxAlive * 0.35f));

        /// <summary>Where one comes in, how, and how long its way in takes (the host holds the bot meanwhile).</summary>
        internal sealed class Drop
        {
            public Vector3 From, Floor, WallNormal;
            public Quaternion Facing;
            public bool Wall, Aura;
            public float Seconds;
        }

        private static Spot _lastSpot;

        /// <summary>
        /// A crawler's way in for the players (host): a spot under a broken ceiling in a zone in play, 5-45 m from a player,
        /// not the last one used; null when there's none (a zombie comes instead).
        /// </summary>
        public static Drop Pick(List<Player> players)
        {
            if (!Due || players.Count == 0)
                return null;
            HashSet<int> active = ZombiesZones.Active(players.Select(p => p.Transform.position));
            var ok = Spots.Where(s => (s.Under == null || s.Under.Broken)
                                      && (s.Zone == 0 || ZombiesZones.IsOpen(s.Zone))
                                      && (active.Count == 0 || s.Zone == 0 || active.Contains(s.Zone))
                                      && players.Any(p => { float d = Vector3.Distance(p.Transform.position, s.Floor); return d > 5f && d < 45f; }))
                .ToList();
            if (ok.Count > 1 && _lastSpot != null)
                ok.Remove(_lastSpot);
            // In a random order, the first whose floor leads to a player (one or two navmesh routes looked at, mostly;
            // each spot's answer kept 5 s)
            Spot s = null;
            Vector3 floor = Vector3.zero;
            while (ok.Count > 0 && s == null)
            {
                int i = UnityEngine.Random.Range(0, ok.Count);
                Vector3? land = LandingFor(ok[i], players);
                if (land.HasValue)
                {
                    s = ok[i];
                    floor = land.Value;
                }
                else
                    ok.RemoveAt(i);
            }
            if (s == null)
                return null;
            _lastSpot = s;
            var d = new Drop { From = s.At, Floor = floor, WallNormal = s.WallNormal, Wall = s.Wall, Aura = UnityEngine.Random.value < (_aura?.Value ?? 0.35f) };
            Vector3 look = players.OrderBy(p => Vector3.Distance(p.Transform.position, floor)).First().Transform.position - floor;
            look.y = 0f;
            d.Facing = look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look) : s.Facing;
            d.Seconds = IntroSeconds(d);
            return d;
        }

        // Down the wall at 2.6 m/s to 0.8 m over the floor, then its jump off (0.7 s); or a drop from the hole (user,
        // 2026-12-13: "come down the wall seemingly okay but quite fast and jump off the wall from a bit too high up
        // sometimes": it was 4.5 m/s and 1.2 m)
        private const float WallSpeed = 2.6f, JumpOff = 0.7f, JumpFrom = 0.8f, Gravity = 14f, Hang = 0.35f;

        private static float IntroSeconds(Drop d)
        {
            float h = Mathf.Max(0f, d.From.y - d.Floor.y);
            if (d.Wall)
                return Mathf.Max(0f, h - JumpFrom) / WallSpeed + JumpOff;
            return Hang + Mathf.Sqrt(2f * h / Gravity) + 0.25f;
        }

        // ---------- Marking (every game) ----------

        /// <summary>The host: a new bot is a crawler: every game draws it, coming in its way.</summary>
        public static void MadeOnHost(Player p, Drop d)
        {
            if (p == null)
                return;
            Make(p, d);
            if (ZombiesNet.Online)
                ZombiesNet.Nova(p.ProfileId, d.From, d.Floor, d.WallNormal, d.Wall, d.Aura);
        }

        /// <summary>The host said this bot is a crawler (and how it comes in).</summary>
        public static void MakeRemote(string profileId, Vector3 from, Vector3 floor, Vector3 wallNormal, bool wall, bool aura)
        {
            var d = new Drop { From = from, Floor = floor, WallNormal = wallNormal, Wall = wall, Aura = aura };
            d.Seconds = IntroSeconds(d);
            Player p = Singleton<GameWorld>.Instance?.AllAlivePlayersList.FirstOrDefault(x => x != null && x.ProfileId == profileId);
            if (p != null)
            {
                Make(p, d);
                return;
            }
            ZombiesPlugin.Instance.StartCoroutine(MakeLater(profileId, d));
        }

        private static System.Collections.IEnumerator MakeLater(string profileId, Drop d)
        {
            for (int i = 0; i < 20; i++)
            {
                yield return new WaitForSeconds(0.25f);
                Player p = Singleton<GameWorld>.Instance?.AllAlivePlayersList.FirstOrDefault(x => x != null && x.ProfileId == profileId);
                if (p != null)
                {
                    Make(p, d);
                    yield break;
                }
            }
        }

        private static void Make(Player p, Drop d)
        {
            if (!Ids.Add(p.ProfileId))
                return;
            // No human crawl set under it (user, 2026-12-13: "some zombies look broken ... confuses a normal zombie for a
            // nova 6 one", and "still have the normal zombie sounds"): the hidden body was posed crawling, which showed as a
            // bent-over zombie whenever a piece of it came back into view, and played the human crawl's drag steps
            if (p.GetComponent<QuadLook>() == null)
                p.gameObject.AddComponent<QuadLook>().Init(p, d);
        }

        /// <summary>A crawler's swing (the host's slap, every game): its lunge and shriek in place of a zombie's swing.</summary>
        public static void Attack(Player p) => p?.GetComponent<QuadLook>()?.Attack();

        private static void Warm()
        {
            try
            {
                Vector3 away = new Vector3(0f, -2000f, 0f);
                ZombiesSounds.Clip("zm_quad_explo_0");
                ZombiesSounds.Clip("zm_quad_gas_loop");
                ZombiesSounds.Clip("zm_quad_screech");
                ZombiesSounds.Clip("zm_quad_roar_0");
                Dust(away, new Color(0.3f, 0.9f, 0.2f, 0.1f), 0.2f, 0.5f, 0.1f);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"nova warm-up: {e.Message}");
            }
        }

        // ---------- The gas (every game) ----------

        private sealed class Cloud
        {
            public Vector3 At;
            public float Until, Reach;
        }

        private static readonly List<Cloud> Clouds = new List<Cloud>();
        private static float _gasBlur, _inGasUntil = -100f, _nextGasHurt;
        private static readonly Color GasColour = new Color(0.45f, 0.85f, 0.2f, 0.32f);

        /// <summary>The gas's blur on the view, 0..1 (ZombiesTrapFeel draws it with the trap shock's).</summary>
        public static float GasBlur => ZombiesMatch.Active ? _gasBlur : 0f;

        /// <summary>Walking speed in the gas (ZombiesTrapFeel.MoveFactor takes it in).</summary>
        public static float GasSlow => ZombiesMatch.Active && Time.time < _inGasUntil ? _gasSlow?.Value ?? 0.7f : 1f;

        /// <summary>The gas's green over the view, 0..1.</summary>
        public static float GasTint => Mathf.Clamp01(_gasBlur * 0.8f);

        private static void Burst(Vector3 at)
        {
            float reach = _gasReach?.Value ?? 1.5f, seconds = _gasSeconds?.Value ?? 6f;
            Vector3 mid = at + Vector3.up * 0.6f;
            ZombiesSounds.At("zm_quad_explo_#", mid, 1f, 40f);
            Clouds.Add(new Cloud { At = mid, Until = Time.time + seconds, Reach = reach });
            Dust(mid, GasColour, reach, seconds, 0.8f);
            Glow(mid, new Color(0.4f, 1f, 0.2f), reach * 2.2f, seconds);
            AudioClip loop = ZombiesSounds.Clip("zm_quad_gas_loop");
            if (loop != null)
            {
                var go = new GameObject("zm_quad_gas");
                go.transform.position = mid;
                AudioSource hiss = go.AddComponent<AudioSource>();
                hiss.clip = loop;
                hiss.loop = true;
                hiss.spatialBlend = 1f;
                hiss.rolloffMode = AudioRolloffMode.Linear;
                hiss.minDistance = 1.5f;
                hiss.maxDistance = 18f;
                hiss.volume = 0.5f;
                hiss.priority = 64;
                hiss.Play();
                UnityEngine.Object.Destroy(go, seconds);
            }
        }

        // Every frame: the local player in a cloud: blurred, slowed, a little health gone each half second
        private static void Gas()
        {
            Clouds.RemoveAll(c => Time.time > c.Until);
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            bool inside = false;
            if (me != null && me.HealthController != null && me.HealthController.IsAlive)
            {
                Vector3 head = me.Transform.position + Vector3.up * 1.3f;
                inside = Clouds.Any(c => Vector3.Distance(head, c.At) < c.Reach);
            }
            if (inside)
            {
                _inGasUntil = Time.time + 0.6f;
                if (Time.time >= _nextGasHurt)
                {
                    _nextGasHurt = Time.time + 0.5f;
                    float hurt = (_gasDamage?.Value ?? 8f) * 0.5f;
                    bool safe = ZombiesDebug.NoSlaps?.Value == true || ZombiesPause.Paused || Time.time < ZombiesSlaps.SafeUntil
                                || ZombiesSlaps.IsDown || ZombiesDowned.Mine != ZombiesDowned.State.Up;
                    if (hurt > 0f && !safe)
                        ZombiesSlaps.Hit(me, true, hurt);
                }
            }
            float target = Time.time < _inGasUntil ? 0.85f : 0f;
            _gasBlur = Mathf.MoveTowards(_gasBlur, target, Time.deltaTime * (target > _gasBlur ? 2.5f : 0.8f));
        }

        // A soft cloud of particles (the ceiling's dust, the gas)
        private static Material _puff;

        private static void Dust(Vector3 at, Color colour, float radius, float seconds, float size)
        {
            var go = new GameObject("zm_quad_cloud");
            go.transform.position = at;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = Mathf.Max(0.2f, seconds * 0.7f);
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(seconds * 0.4f, seconds * 0.6f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.35f);
            main.startSize = new ParticleSystem.MinMaxCurve(size * 1.2f, size * 2.4f);
            main.startColor = colour;
            main.gravityModifier = -0.01f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 80;
            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 18), new ParticleSystem.Burst(seconds * 0.3f, 10) });
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = radius * 0.6f;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0.8f, 0.6f), new GradientAlphaKey(0f, 1f) });
            col.color = grad;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = Puff();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            UnityEngine.Object.Destroy(go, seconds + 1f);
        }

        private static Material Puff()
        {
            if (_puff != null)
                return _puff;
            Shader shader = Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Particles/Alpha Blended") ?? Shader.Find("Sprites/Default");
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "KZ_QuadPuff", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    px[y * n + x] = new Color(1f, 1f, 1f, a * a);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            _puff = new Material(shader) { name = "KZ_QuadPuff", mainTexture = tex };
            if (_puff.HasProperty("_TintColor"))
                _puff.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            return _puff;
        }

        private static void Glow(Vector3 at, Color colour, float range, float seconds)
        {
            var go = new GameObject("zm_quad_glow");
            go.transform.position = at;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = colour;
            l.range = range;
            l.intensity = 2.5f;
            l.shadows = LightShadows.None;
            ZombiesPlugin.Instance.StartCoroutine(FadeLight(l, seconds));
        }

        private static System.Collections.IEnumerator FadeLight(Light l, float seconds)
        {
            float start = Time.time;
            while (l != null && Time.time - start < seconds)
            {
                l.intensity = Mathf.Lerp(2.5f, 0f, (Time.time - start) / seconds);
                yield return null;
            }
            if (l != null)
                UnityEngine.Object.Destroy(l.gameObject);
        }

        // ---------- The crawler drawn on a bot (every game) ----------

        /// <summary>
        /// The original's quad drawn on a crawler bot: the human body and gear hidden, the quad at its feet on all fours,
        /// its idle / crawl / run / sprint by its speed, its swing, its sounds; coming in down a wall or out of a hole first;
        /// on death its death throw, then it bursts into gas and is gone.
        /// </summary>
        [DefaultExecutionOrder(32021)]
        internal sealed class QuadLook : MonoBehaviour
        {
            private Player _p;
            private GameObject _quad;
            private Animator _anim;
            private Transform _origin, _mainRoot;
            private Vector3 _originRest, _mainRootRest;
            private readonly List<Renderer> _hidden = new List<Renderer>();
            private HashSet<Renderer> _own = new HashSet<Renderer>();
            private float _nextHide, _nextStep, _nextVox, _busyUntil, _speed, _lastY, _introStart, _introEnd;
            private Vector3 _lastPos;
            private string _state;
            private bool _dead, _intro, _landed;
            private int _hides;
            private Drop _drop;
            private Light _aura;
            // Model units to metres (the prefab is fitted to Height), and its hands and feet (for its contact with the floor)
            private float _k = 0.4f;
            private readonly List<Transform> _limbs = new List<Transform>();
            private float _lift = float.NaN;
            private bool _shownLogged;

            public void Init(Player p, Drop d)
            {
                _p = p;
                _drop = d;
                _lastPos = p.Transform.position;
                _lastY = _lastPos.y;
                GameObject prefab = ZombiesAssets.Model("zm_quad");
                if (prefab == null)
                {
                    ZombiesPlugin.Log.LogWarning("Zombies Nova 6: zombies.bundle has no zm_quad: the crawler shows as a crawling zombie");
                    return;
                }
                ZombiesBodyReset.Remember(p);
                _quad = Instantiate(prefab, p.Transform.Original, false);
                _quad.name = "zm_quad";
                _quad.transform.localPosition = Vector3.zero;
                _quad.transform.localRotation = Quaternion.Euler(0f, Turn, 0f);
                _own = new HashSet<Renderer>(_quad.GetComponentsInChildren<Renderer>(true));
                float made = 0f;
                foreach (Renderer r in _own)
                {
                    Mesh m = r is SkinnedMeshRenderer sk ? sk.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                    if (m != null)
                        made = Mathf.Max(made, m.bounds.size.y * r.transform.lossyScale.y / Mathf.Max(0.0001f, _quad.transform.lossyScale.y));
                }
                float k = made > 0.05f ? Height / made : 0.4f;
                _k = k;
                _quad.transform.localScale = Vector3.one * k;
                foreach (Transform t in _quad.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name == "tag_origin")
                        _origin = t;
                    else if (t.name == "j_mainroot")
                        _mainRoot = t;
                    else if (IsLimb(t.name))
                        _limbs.Add(t);
                }
                if (_origin != null)
                    _originRest = _origin.localPosition;
                if (_mainRoot != null)
                    _mainRootRest = _mainRoot.localPosition;
                _anim = _quad.GetComponentInChildren<Animator>();
                if (_anim != null)
                {
                    _anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    _anim.applyRootMotion = false;
                }
                MakeBoxes();
                Hide();
                if (d != null && d.Aura)
                {
                    var go = new GameObject("zm_quad_aura");
                    go.transform.SetParent(p.Transform.Original, false);
                    go.transform.localPosition = Vector3.up * 0.6f;
                    _aura = go.AddComponent<Light>();
                    _aura.type = LightType.Point;
                    _aura.color = new Color(0.35f, 1f, 0.15f);
                    _aura.range = 3.2f;
                    _aura.intensity = 1.6f;
                    _aura.shadows = LightShadows.None;
                }
                // Its way in: down the wall or out of the hole, the bot held at the floor meanwhile (the host's)
                if (d != null && d.Seconds > 0.1f)
                {
                    _intro = true;
                    _introStart = Time.time;
                    _introEnd = Time.time + d.Seconds;
                    _quad.transform.SetParent(null, true);
                    Play(d.Wall ? "wall" : "idle", 0f);
                    ZombiesSounds.At("zm_quad_spawn_#", d.From, 1f, 40f);
                }
                else
                    Play("idle");
                _nextVox = Time.time + UnityEngine.Random.Range(0.5f, 2f);
                ZombiesDebug.Log($"nova: crawler drawn on {p.ProfileId} (model {made:0.00} m as made, x{k:0.000}), " +
                                 $"{(d == null ? "no way in" : d.Wall ? $"down the wall from {d.From}" : $"dropping from {d.From}")}{(d != null && d.Aura ? ", glowing" : "")}");
            }

            private static readonly List<Renderer> Scan = new List<Renderer>();

            private void Hide()
            {
                if (_p == null)
                    return;
                _hidden.Clear();
                _p.GetComponentsInChildren(true, Scan);
                foreach (Renderer r in Scan)
                    if (r != null && !_own.Contains(r))
                        _hidden.Add(r);
                // The body itself, should it ever sit outside the player's own object
                PlayerBody body = _p.PlayerBody;
                if (body != null && !body.transform.IsChildOf(((Component)_p).transform))
                {
                    body.GetComponentsInChildren(true, Scan);
                    foreach (Renderer r in Scan)
                        if (r != null && !_own.Contains(r))
                            _hidden.Add(r);
                }
                Scan.Clear();
                foreach (Renderer r in _hidden)
                    r.forceRenderingOff = true;
                if (!_dead)
                    Shorten();
            }

            // Every frame (and after EFT's culling): a renderer of the human body back on is put out again at once; logged
            // once (dev) when found in the frame's check, as something other than the culling turned it on
            internal void KeepHidden(bool log = true)
            {
                for (int i = 0; i < _hidden.Count; i++)
                {
                    Renderer r = _hidden[i];
                    if (r == null || r.forceRenderingOff)
                        continue;
                    r.forceRenderingOff = true;
                    if (log && !_shownLogged)
                    {
                        _shownLogged = true;
                        ZombiesDebug.Log($"nova: {_p.ProfileId}'s human body piece {r.name} (under {r.transform.parent?.name}) came back on: hidden again");
                    }
                }
            }

            private static bool IsLimb(string n) =>
                (n.StartsWith("j_wrist") || n.StartsWith("j_ankle") || n.StartsWith("j_ball") || n.StartsWith("j_knee") || n.StartsWith("j_elbow"))
                && !n.Contains("bulge") && !n.Contains("twist");

            private struct HitBox
            {
                public BodyPartCollider Part;
                public Transform At, From, To;
                public float Radius;
            }

            private readonly List<HitBox> _boxes = new List<HitBox>();

            // Which stretch of the quad each of EFT's hit colliders takes, and its radius on a 1.8 m body
            private static bool Stretch(EBodyPartColliderType type, out string from, out string to, out float radius)
            {
                radius = 0.05f;
                from = to = null;
                switch (type)
                {
                    case EBodyPartColliderType.HeadCommon: from = "j_head"; to = "j_head_end"; radius = 0.13f; break;
                    case EBodyPartColliderType.ParietalHead:
                    case EBodyPartColliderType.BackHead:
                    case EBodyPartColliderType.Ears:
                    case EBodyPartColliderType.Eyes:
                    case EBodyPartColliderType.Jaw: from = "j_head"; to = "j_head_end"; radius = 0.11f; break;
                    case EBodyPartColliderType.NeckFront:
                    case EBodyPartColliderType.NeckBack: from = "j_neck"; to = "j_head"; radius = 0.08f; break;
                    case EBodyPartColliderType.RibcageUp:
                    case EBodyPartColliderType.SpineTop:
                    case EBodyPartColliderType.RightSideChestUp:
                    case EBodyPartColliderType.LeftSideChestUp: from = "j_spine4"; to = "j_neck"; radius = 0.17f; break;
                    case EBodyPartColliderType.RibcageLow:
                    case EBodyPartColliderType.RightSideChestDown:
                    case EBodyPartColliderType.LeftSideChestDown: from = "j_spineupper"; to = "j_spine4"; radius = 0.16f; break;
                    case EBodyPartColliderType.SpineDown:
                    case EBodyPartColliderType.Pelvis:
                    case EBodyPartColliderType.PelvisBack: from = "j_spinelower"; to = "j_spineupper"; radius = 0.15f; break;
                    case EBodyPartColliderType.LeftUpperArm: from = "j_shoulder_le"; to = "j_elbow_le"; radius = 0.055f; break;
                    case EBodyPartColliderType.LeftForearm: from = "j_elbow_le"; to = "j_wrist_le"; radius = 0.045f; break;
                    case EBodyPartColliderType.RightUpperArm: from = "j_shoulder_ri"; to = "j_elbow_ri"; radius = 0.055f; break;
                    case EBodyPartColliderType.RightForearm: from = "j_elbow_ri"; to = "j_wrist_ri"; radius = 0.045f; break;
                    case EBodyPartColliderType.LeftThigh: from = "j_hip_le"; to = "j_knee_le"; radius = 0.07f; break;
                    case EBodyPartColliderType.LeftCalf: from = "j_knee_le"; to = "j_ankle_le"; radius = 0.05f; break;
                    case EBodyPartColliderType.RightThigh: from = "j_hip_ri"; to = "j_knee_ri"; radius = 0.07f; break;
                    case EBodyPartColliderType.RightCalf: from = "j_knee_ri"; to = "j_ankle_ri"; radius = 0.05f; break;
                    default: return false;
                }
                return true;
            }

            private void MakeBoxes()
            {
                _boxes.Clear();
                BodyPartCollider[] parts = _p.PlayerBones?.BodyPartColliders;
                if (parts == null || _quad == null)
                    return;
                var bones = new Dictionary<string, Transform>();
                foreach (Transform t in _quad.GetComponentsInChildren<Transform>(true))
                    if (!bones.ContainsKey(t.name))
                        bones[t.name] = t;
                float grow = Height / 1.8f;
                int made = 0, skipped = 0;
                foreach (BodyPartCollider part in parts)
                {
                    if (part == null || part.Collider == null)
                        continue;
                    if (!Stretch(part.BodyPartColliderType, out string from, out string to, out float radius)
                        || !bones.TryGetValue(from, out Transform a) || !bones.TryGetValue(to, out Transform b))
                    {
                        part.Collider.enabled = false;
                        skipped++;
                        continue;
                    }
                    _boxes.Add(new HitBox { Part = part, At = part.Collider.transform, From = a, To = b, Radius = radius * grow });
                    made++;
                }
                _boxes.Sort((x, y) => Depth(x.At).CompareTo(Depth(y.At)));
                Place(true);
                ZombiesDebug.Log($"nova hit boxes: {made} laid on the crawler, {skipped} put away");
            }

            private static int Depth(Transform t)
            {
                int d = 0;
                for (; t != null; t = t.parent)
                    d++;
                return d;
            }

            private void Place(bool size)
            {
                foreach (HitBox box in _boxes)
                {
                    if (box.At == null || box.From == null || box.To == null)
                        continue;
                    Vector3 a = box.From.position, b = box.To.position, along = b - a;
                    float length = along.magnitude;
                    if (length < 0.001f)
                        continue;
                    box.At.SetPositionAndRotation((a + b) * 0.5f, Quaternion.FromToRotation(Vector3.up, along / length));
                    if (!size)
                        continue;
                    Vector3 ls = box.At.lossyScale;
                    float unit = Mathf.Max(0.0001f, (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f);
                    float r = box.Radius / unit, h = (length + 2f * box.Radius) / unit;
                    switch (box.Part.Collider)
                    {
                        case CapsuleCollider c:
                            c.direction = 1;
                            c.center = Vector3.zero;
                            c.radius = r;
                            c.height = h;
                            break;
                        case BoxCollider c:
                            c.center = Vector3.zero;
                            c.size = new Vector3(2f * r, h, 2f * r);
                            break;
                        case SphereCollider c:
                            c.center = Vector3.zero;
                            c.radius = Mathf.Max(r, h * 0.5f);
                            break;
                    }
                }
            }

            // The movement capsule cut to a crawler's height (about half a standing body's)
            private void Shorten()
            {
                ICharacterController cc = _p.CharacterController;
                if (cc == null)
                    return;
                float h = Mathf.Max(cc.radius * 2f + 0.02f, Height * 0.55f);
                if (Mathf.Abs(cc.height - h) < 0.01f)
                    return;
                var cap = cc.GetCollider() as CapsuleCollider;
                float bottom = cap != null ? cap.center.y - cap.height * 0.5f : 0f;
                cc.height = h;
                if (cap != null)
                    cap.center = new Vector3(cap.center.x, bottom + h * 0.5f, cap.center.z);
            }

            private void Play(string state, float fade = 0.15f)
            {
                if (_anim == null || state == _state)
                    return;
                _state = state;
                _anim.CrossFadeInFixedTime(state, fade);
            }

            public void Attack()
            {
                if (_dead || _intro)
                    return;
                string[] swings = { "attack", "attack_2", "attack_double" };
                Play(swings[UnityEngine.Random.Range(0, swings.Length)], 0.08f);
                _busyUntil = Time.time + 0.9f;
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                if (me != null && Vector3.Distance(me.Transform.position, _p.Transform.position) < 30f)
                    ZombiesSounds.At("zm_quad_attack_#", _p.Transform.position + Vector3.up * 0.5f, 0.95f, 25f);
                _nextVox = Time.time + UnityEngine.Random.Range(1.5f, 3f);
            }

            private void Update()
            {
                if (_p == null)
                {
                    Destroy(this);
                    return;
                }
                // The human body's renderers kept hidden (gear can load late): often at first, then now and then (each look
                // walks the whole body: every half second it was most of a slow frame)
                if (Time.time >= _nextHide)
                {
                    _hides++;
                    // (after the first 2 s, every 2 s: KeepHidden puts out anything turned back on each frame; the walk is
                    // only for pieces added late)
                    _nextHide = Time.time + (_hides < 8 ? 0.25f : 2f);
                    Hide();
                }
                if (_dead || _quad == null)
                    return;
                if (_p.HealthController == null || !_p.HealthController.IsAlive)
                {
                    Die();
                    return;
                }
                if (_intro)
                {
                    Intro();
                    return;
                }
                Vector3 pos = _p.Transform.position;
                float dt = Mathf.Max(0.0001f, Time.deltaTime);
                Vector3 flat = pos - _lastPos;
                float vy = (pos.y - _lastY) / dt;
                flat.y = 0f;
                _speed = Mathf.Lerp(_speed, flat.magnitude / dt, 1f - Mathf.Exp(-8f * dt));
                _lastPos = pos;
                _lastY = pos.y;
                if (Time.time >= _busyUntil && vy < -2.5f && -vy > 1.2f * flat.magnitude / dt)
                {
                    Play("jump_down", 0.05f);
                    _busyUntil = Time.time + 0.6f;
                }
                else if (Time.time >= _busyUntil && vy > 2.5f && vy > 1.2f * flat.magnitude / dt)
                {
                    Play("mantle", 0.05f);
                    _busyUntil = Time.time + 0.7f;
                }
                // Each clip at the pace its own hands and feet go (user, 2026-12-12: "move too fast for their anims")
                float size = Height / 1.8f;
                if (Time.time >= _busyUntil)
                {
                    if (_speed > 1.65f * size)
                        Play("sprint");
                    else if (_speed > 1.0f * size)
                        Play("run");
                    else if (_speed > 0.2f)
                        Play("crawl");
                    else
                        Play("idle");
                }
                if (_anim != null)
                    _anim.speed = _state == "sprint" ? Mathf.Clamp(_speed / (SprintClip * size), 0.6f, 1.6f)
                        : _state == "run" ? Mathf.Clamp(_speed / (RunClip * size), 0.6f, 1.5f)
                        : _state == "crawl" ? Mathf.Clamp(_speed / (CrawlClip * size), 0.4f, 1.5f) : 1f;
                Ground(pos, dt);
                Sounds(pos);
            }

            // On the floor under it, whatever the body's capsule does (steps, a slope, a lip): its feet put on the first
            // surface under it and it leans with a slope, a little (user, 2026-12-12: "not on the floor properly")
            private float _groundY;
            private Vector3 _groundUp = Vector3.up;

            private void Ground(Vector3 pos, float dt)
            {
                float want = 0f;
                Vector3 up = Vector3.up;
                // From just over its feet, and only a floor (not a steep edge): from 0.6 m up it found seat edges and debris
                // tops beside it and rode up on them, 0.45 m in the air (user, 2026-12-13: "sometimes they are in the air").
                // Its body stands on the floor itself: a little up for a lip, more down for a step it's over
                if (Physics.Raycast(pos + Vector3.up * 0.25f, Vector3.down, out RaycastHit hit, 1.2f, Solid, QueryTriggerInteraction.Ignore)
                    && Vector3.Angle(Vector3.up, hit.normal) <= 40f)
                {
                    want = Mathf.Clamp(hit.point.y - pos.y, -0.6f, 0.15f);
                    up = Vector3.Angle(Vector3.up, hit.normal) <= 30f ? hit.normal : Vector3.RotateTowards(Vector3.up, hit.normal, 30f * Mathf.Deg2Rad, 0f);
                }
                float k = 1f - Mathf.Exp(-12f * dt);
                _groundY = Mathf.Lerp(_groundY, want, k);
                _groundUp = Vector3.Slerp(_groundUp, up, k).normalized;
                Quaternion face = _p.Transform.Original.rotation * Quaternion.Euler(0f, Turn, 0f);
                _quad.transform.SetPositionAndRotation(pos + Vector3.up * _groundY, Quaternion.FromToRotation(Vector3.up, _groundUp) * face);
            }

            // Coming in: down the wall head first, then its jump off to the floor; or hanging in the hole a moment, then
            // its drop. The model is on its own meanwhile (the bot waits at the floor); back on the bot at the end
            private void Intro()
            {
                Drop d = _drop;
                float t = Time.time - _introStart;
                Vector3 floor = _p.Transform.position;
                if (d.Wall)
                {
                    // (timed off the spot's own floor, as IntroSeconds: the bot's floor could differ, and the time ran out
                    // before the jump, a snap down from high up)
                    float down = Mathf.Max(0f, d.From.y - (d.Floor.y + JumpFrom));
                    float wallTime = down / WallSpeed;
                    // The wall clip is made on a wall already (measured off the prefab, logs/quad_measure.txt: head down, the
                    // wall on the model's +X, its wall side 1.63 model units out from its origin): stood upright with its +X
                    // into the wall, its origin that far off the wall (user, 2026-12-13: "crawl down the wall upside down")
                    Vector3 n = new Vector3(d.WallNormal.x, 0f, d.WallNormal.z);
                    n = n.sqrMagnitude > 0.01f ? n.normalized : -_p.Transform.Original.forward;
                    Vector3 off = n * (WallSide * _k - 0.25f);
                    Vector3 top = d.From + off;
                    Vector3 wallFoot = new Vector3(d.From.x, d.Floor.y + JumpFrom, d.From.z) + off;
                    Quaternion onWall = Quaternion.LookRotation(Vector3.Cross(-n, Vector3.up), Vector3.up)
                                        * Quaternion.AngleAxis((_wallPitch?.Value ?? 90f) - 90f, Vector3.right);
                    if (t < wallTime)
                    {
                        _quad.transform.SetPositionAndRotation(Vector3.Lerp(top, wallFoot, t / Mathf.Max(0.01f, wallTime)), onWall);
                        Play("wall", 0f);
                    }
                    else
                    {
                        float k = Mathf.Clamp01((t - wallTime) / JumpOff);
                        Vector3 p = Vector3.Lerp(wallFoot, floor, k) + Vector3.up * Mathf.Sin(k * Mathf.PI) * 0.5f;
                        _quad.transform.SetPositionAndRotation(p, Quaternion.Slerp(onWall, _p.Transform.Original.rotation * Quaternion.Euler(0f, Turn, 0f), k));
                        Play("wall_jump_off", 0.05f);
                    }
                }
                else
                {
                    Quaternion face = _p.Transform.Original.rotation * Quaternion.Euler(0f, Turn, 0f);
                    if (t < Hang)
                        _quad.transform.SetPositionAndRotation(d.From + Vector3.down * 0.3f, face);
                    else
                    {
                        float ft = t - Hang;
                        float y = Mathf.Max(floor.y, d.From.y - 0.3f - 0.5f * Gravity * ft * ft);
                        Vector3 xz = Vector3.Lerp(new Vector3(d.From.x, 0f, d.From.z), new Vector3(floor.x, 0f, floor.z), Mathf.Clamp01(ft / 0.6f));
                        _quad.transform.SetPositionAndRotation(new Vector3(xz.x, y, xz.z), face);
                        Play("ceiling_drop", 0.05f);
                        if (y <= floor.y + 0.01f && !_landed)
                        {
                            _landed = true;
                            ZombiesSounds.At("zm_quad_roof_land_#", floor, 0.7f, 25f);
                        }
                    }
                }
                if (Time.time < _introEnd)
                    return;
                _intro = false;
                _quad.transform.SetParent(_p.Transform.Original, false);
                _quad.transform.localPosition = Vector3.zero;
                _quad.transform.localRotation = Quaternion.Euler(0f, Turn, 0f);
                _lastPos = _p.Transform.position;
                _lastY = _lastPos.y;
                ZombiesSounds.At("zm_quad_vox_#", _p.Transform.position + Vector3.up * 0.5f, 1f, 35f);
                Play("idle", 0.1f);
            }

            private void Sounds(Vector3 pos)
            {
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                if (me == null)
                    return;
                float d = Vector3.Distance(me.Transform.position, pos);
                if (d > 35f)
                    return;
                if (_speed > 0.4f && Time.time >= _nextStep)
                {
                    _nextStep = Time.time + (_speed > 3f ? 0.2f : 0.34f);
                    ZombiesSounds.At("zm_quad_step_#", pos, 0.4f, 14f);
                }
                if (Time.time >= _nextVox)
                {
                    // BO3's own calls run up to 5 s: one at a time from each
                    _nextVox = Time.time + UnityEngine.Random.Range(4f, 7.5f);
                    ZombiesSounds.At("zm_quad_vox_#", pos + Vector3.up * 0.5f, 0.85f, 30f);
                }
            }

            // After the animator: the quad kept on its body (its anims carry no travel, but its origin and root are held
            // as the hound's are), and the hit boxes laid on its bones
            private void LateUpdate()
            {
                KeepHidden();
                if (_quad == null)
                    return;
                if (_origin != null)
                    _origin.localPosition = _originRest;
                if (_mainRoot != null && _mainRoot.parent != null && !_intro)
                {
                    Vector3 delta = _mainRoot.parent.TransformVector(_mainRoot.localPosition - _mainRootRest);
                    Vector3 up = _quad.transform.up;
                    Vector3 keep = _dead ? Vector3.zero : up * Vector3.Dot(delta, up);
                    _mainRoot.localPosition = _mainRootRest + _mainRoot.parent.InverseTransformVector(keep);
                }
                if (!_dead && !_intro)
                {
                    Settle();
                    Place(false);
                }
            }

            // Its hands and feet on the floor (user, 2026-12-13: "they still look to crawl above the floor"): the floor clips
            // carry it 0.75 to 1.1 model units up (0.3 to 0.4 m); the lowest hand or foot (less its skin) put on the floor
            // under it each frame, smoothed so a lifted hand doesn't bob it
            private void Settle()
            {
                if (_limbs.Count == 0)
                    return;
                Transform q = _quad.transform;
                Vector3 up = q.up;
                float low = float.MaxValue;
                foreach (Transform t in _limbs)
                    if (t != null)
                        low = Mathf.Min(low, Vector3.Dot(t.position - q.position, up));
                if (low == float.MaxValue)
                    return;
                float want = Mathf.Clamp(-(low - SkinUnder * _k), -0.8f, 0.2f);
                _lift = float.IsNaN(_lift) ? want : Mathf.Lerp(_lift, want, 1f - Mathf.Exp(-10f * Time.deltaTime));
                q.position += up * _lift;
            }

            // Shot dead: its death throw where it lies, then the Nova 6 burst and it's gone
            private void Die()
            {
                _dead = true;
                foreach (HitBox box in _boxes)
                    if (box.Part != null && box.Part.Collider != null)
                        box.Part.Collider.enabled = false;
                if (_aura != null)
                    Destroy(_aura.gameObject);
                Vector3 at = _intro ? _quad.transform.position : _p.Transform.position;
                _intro = false;
                _quad.transform.SetParent(null, true);
                string[] deaths = { "death", "death_2", "death_3", "death_4", "death_5", "death_6" };
                Play(deaths[UnityEngine.Random.Range(0, deaths.Length)], 0.05f);
                if (_anim != null)
                    _anim.speed = 1f;
                ZombiesSounds.At("zm_quad_death_#", at + Vector3.up * 0.5f, 0.95f, 30f);
                Transform pelvis = _p.PlayerBones?.Pelvis?.Original;
                // The Thundergun's: it rides its thrown body, then lies where that lands; no gas
                if (WasThundered(_p) && pelvis != null)
                {
                    ThunderedAt.Remove(_p.ProfileId);
                    ZombiesPlugin.Instance.StartCoroutine(Thrown(_quad, pelvis, _k));
                }
                // Only a glowing one bursts into gas; the rest lie where they fell (user, 2026-12-12)
                else if (_drop != null && _drop.Aura)
                    ZombiesPlugin.Instance.StartCoroutine(Pop(_quad, at));
                else
                {
                    if (Physics.Raycast(at + Vector3.up * 0.6f, Vector3.down, out RaycastHit floor, 2f, Solid, QueryTriggerInteraction.Ignore))
                        _quad.transform.position = new Vector3(_quad.transform.position.x, floor.point.y, _quad.transform.position.z);
                    Lie(_quad);
                    ZombiesPlugin.Instance.StartCoroutine(LieDown(_quad, _quad.transform.position.y, _k));
                }
                _quad = null;
            }

            // A body left lying: gone after a while (sunk into the floor), the oldest first past a dozen
            private static readonly List<GameObject> Bodies = new List<GameObject>();

            // The death throw holds it about 0.7 m up (logs/quad_measure.txt): through the throw, its lowest bone (less its
            // skin) eased onto the floor it fell on
            private static readonly WaitForEndOfFrame EndOfFrame = new WaitForEndOfFrame();

            // Thrown by the Thundergun: kept on the (hidden) human body's pelvis as its ragdoll flies and tumbles, until
            // it has lain still half a second (6 s at most); then on the floor under it, as any other body
            private static System.Collections.IEnumerator Thrown(GameObject quad, Transform pelvis, float k)
            {
                if (quad == null || pelvis == null)
                    yield break;
                Vector3 offset = Quaternion.Inverse(pelvis.rotation) * (quad.transform.position - pelvis.position);
                Quaternion turn = Quaternion.Inverse(pelvis.rotation) * quad.transform.rotation;
                Vector3 last = pelvis.position;
                float still = 0f;
                for (float t = 0f; t < 6f && quad != null && pelvis != null; t += Time.deltaTime)
                {
                    yield return EndOfFrame;
                    if (quad == null || pelvis == null)
                        break;
                    quad.transform.SetPositionAndRotation(pelvis.position + pelvis.rotation * offset, pelvis.rotation * turn);
                    float moved = (pelvis.position - last).magnitude / Mathf.Max(0.0001f, Time.deltaTime);
                    last = pelvis.position;
                    still = moved < 0.15f ? still + Time.deltaTime : 0f;
                    if (t > 0.6f && still > 0.5f)
                        break;
                }
                if (quad == null)
                    yield break;
                // Upright on the floor where it came down, facing where it was
                Vector3 at = quad.transform.position;
                Vector3 fwd = Vector3.ProjectOnPlane(quad.transform.forward, Vector3.up);
                quad.transform.rotation = Quaternion.LookRotation(fwd.sqrMagnitude > 0.01f ? fwd : Vector3.forward, Vector3.up);
                if (Physics.Raycast(at + Vector3.up * 1f, Vector3.down, out RaycastHit floor, 4f, Solid, QueryTriggerInteraction.Ignore))
                    quad.transform.position = new Vector3(at.x, floor.point.y, at.z);
                Lie(quad);
                ZombiesPlugin.Instance.StartCoroutine(LieDown(quad, quad.transform.position.y, k));
            }

            private static System.Collections.IEnumerator LieDown(GameObject quad, float floorY, float k)
            {
                Transform[] bones = quad != null ? quad.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("j_")).ToArray() : null;
                // Through the longest death (death_6, 3.7 s now that the deaths play through: 2026-12-13)
                for (float t = 0f; quad != null && t < 4f; t += Time.deltaTime)
                {
                    yield return EndOfFrame;
                    if (quad == null)
                        yield break;
                    float low = float.MaxValue;
                    foreach (Transform b in bones)
                        if (b != null)
                            low = Mathf.Min(low, b.position.y);
                    if (low == float.MaxValue)
                        yield break;
                    float want = floorY + SkinUnder * k - low;
                    Vector3 pos = quad.transform.position;
                    quad.transform.position = new Vector3(pos.x, pos.y + Mathf.Clamp(want, -0.9f, 0.3f) * Mathf.Min(1f, 12f * Time.deltaTime), pos.z);
                }
            }

            private static void Lie(GameObject quad)
            {
                Bodies.RemoveAll(b => b == null);
                Bodies.Add(quad);
                while (Bodies.Count > 12)
                {
                    Destroy(Bodies[0]);
                    Bodies.RemoveAt(0);
                }
                ZombiesPlugin.Instance.StartCoroutine(Sink(quad, 30f));
            }

            private static System.Collections.IEnumerator Sink(GameObject quad, float after)
            {
                yield return new WaitForSeconds(after);
                for (float t = 0f; quad != null && t < 2f; t += Time.deltaTime)
                {
                    quad.transform.position += Vector3.down * (0.35f * Time.deltaTime);
                    yield return null;
                }
                if (quad != null)
                    Destroy(quad);
            }

            /// <summary>A new match: the bodies of the last one gone.</summary>
            public static void ClearBodies()
            {
                foreach (GameObject b in Bodies)
                    if (b != null)
                        Destroy(b);
                Bodies.Clear();
            }

            private static System.Collections.IEnumerator Pop(GameObject quad, Vector3 at)
            {
                yield return new WaitForSeconds(0.7f);
                Burst(at);
                float t = 0f;
                Vector3 scale = quad != null ? quad.transform.localScale : Vector3.one;
                while (quad != null && t < 0.2f)
                {
                    t += Time.deltaTime;
                    quad.transform.localScale = scale * (1f - t / 0.2f);
                    yield return null;
                }
                if (quad != null)
                    Destroy(quad);
            }

            private void OnDestroy()
            {
                if (_quad != null)
                    Destroy(_quad);
                if (_aura != null)
                    Destroy(_aura.gameObject);
            }
        }
    }
}
