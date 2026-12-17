using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Comfort.Common;
using EFT;
using EFT.Game.Spawning;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original's rounds in a zombies match: each round has a number of zombies (the original's formula: round 1 solo is 6, more each
    /// round and for each player), spawned at the layout's zombie spawns in open zones near the players (shared out
    /// between them, at most 24 alive at once, the original's pace quickening each round). The zombies are EFT's own infected
    /// (their brain and animations). A zombie far from every player for a while despawns and goes back in the count to
    /// come again near someone. At a barricade's outside a zombie tears the boards off one by one, then climbs through.
    /// Kills are counted by ZombiesStats (points). When a round's zombies are all spawned and dead, the next round starts.
    /// Only the host spawns (Fika sends its bots to the others); solo you're the host.
    /// </summary>
    internal static class ZombiesRounds
    {
        private const float FirstRoundAfter = 2f, RoundBreak = 10f, FarDistance = 60f, FarSeconds = 10f, SpawnerRange = 30f; // SpawnerRange under LeftBehindDistance: a new zombie is never "left behind" at once
        private const float BoardTearSeconds = 1.5f, BarricadeReach = 1.7f, FeedReach = 35f;

        // Each zombie's barricade: it goes there first, tears it down and climbs in, and only then hunts 
        private static readonly Dictionary<BotOwner, ZombiesBarricade> Feeds = new Dictionary<BotOwner, ZombiesBarricade>();
        // The barricades a zombie has already given up on: it never goes back to one (two windows close together had
        // it walking back and forth between them)
        private static readonly Dictionary<BotOwner, HashSet<ZombiesBarricade>> Tried = new Dictionary<BotOwner, HashSet<ZombiesBarricade>>();

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MaxAlive;
        public static ConfigEntry<string> ZombieType;
        public static ConfigEntry<float> FirstSpawnDelay, WalkSpeed, CounterX, CounterY, CounterSize, Toughness;
        public static ConfigEntry<int> HardestRound, FastestRound;
        public static ConfigEntry<bool> ShowLeft;
        public static ConfigEntry<float> RoundGap, SpawnGrace;

        /// <summary>
        /// The round the zombies are made for: the round itself up to F12's "Hardest round" (25), then held there (the
        /// user, 2026-11-08: the original's curve to round 25, then the game stays as hard and can go on). The original itself has no cap
        /// (the original game 4 brought one in).
        /// </summary>
        public static int Hard(int round) => Math.Min(round, Math.Max(1, HardestRound?.Value ?? 20));

        /// <summary>The round the zombies' speed is made for: held sooner than their health ("Speed stops at round").</summary>
        private static int Quick(int round) => Math.Min(Hard(round), Math.Max(1, FastestRound?.Value ?? 12));
        public static ConfigEntry<bool> TearSwing, VaultAnim;
        public static ConfigEntry<float> BoardSeconds;
        public static ConfigEntry<int> WaddleRounds, SprintersFrom, LastSprintsFrom;
        public static ConfigEntry<float> SpeedUp;

        // Each zombie's pace, chosen as it spawns (the original: walkers early, joggers, then runners and sprinters)
        private static readonly Dictionary<BotOwner, float> Pace = new Dictionary<BotOwner, float>();

        public static int Round { get; private set; }
        private static int _toSpawn, _spawnedThisRound, _inFlight, _playerTurn;
        // This round is a hellhound round (ZombiesDogs): only dogs come
        private static bool _dogRound;
        // Dogs on their way in a mixed round (their lightning ball showing), for the cap on dogs at once
        private static int _dogBalls;

        /// <summary>This round is a hellhound round (dogs only, no power-ups from them).</summary>
        public static bool DogRound => _dogRound;
        private static float _nextSpawn, _roundStartsAt = -1f, _nextCheck;
        private static readonly Dictionary<BotOwner, float> Alive = new Dictionary<BotOwner, float>(); // zombie -> time it went far
        private static readonly Dictionary<BotOwner, float> NextTear = new Dictionary<BotOwner, float>();
        private static readonly HashSet<BotOwner> ClimbedIn = new HashSet<BotOwner>();

        /// <summary>The zombie is inside the play area: climbed in through its barricade, or spawned inside.</summary>
        public static bool Inside(BotOwner z) => z != null && ClimbedIn.Contains(z);

        /// <summary>The zombie is busy: climbing in, swinging or tearing a board.</summary>
        public static bool IsBusy(BotOwner z) => z != null && Busy.Contains(z);
        private static List<(Vector3 position, Quaternion rotation)> _spawners = new List<(Vector3, Quaternion)>();

        // Spawns whose zombie comes in silently (no rise out of the ground: a hidden spot it walks out of), and spawns inside
        // the play area whose zombie hunts at once (never sent to a barricade, even one whose outside faces it). By position,
        // like SpawnZones; set by the layout (MapEditor.Entry.Appears / Inside).
        private static readonly HashSet<Vector3> AppearSpawns = new HashSet<Vector3>(), InsideSpawns = new HashSet<Vector3>();
        private static GUIStyle _style;

        public static void Bind(ConfigFile config, string section)
        {
            Enabled = config.Bind(section, "Zombies spawn", true, "Rounds of zombies in a zombies match (off: an empty map to look round).");
            MaxAlive = config.Bind(section, "Most zombies at once", 24, new ConfigDescription("", new AcceptableValueRange<int>(1, 60)));
            ZombieType = config.Bind(section, "Zombie bot type", "infectedAssault", "EFT's bot role spawned as zombies (infectedAssault: EFT's infected).");
            // The original: 2 s at round 1, 5% quicker a round (6 s left only 2-6 alive at once even at round 4 and rounds dragged, user
            // 2026-11-09). New key so the old saved 6 isn't kept.
            // 2 -> 1.4 and left behind 8 -> 6 s (user, 2026-12-12: "zombie spawning is faster keep the gameplay going
            // nicely"); a value still at the old default moves
            FirstSpawnDelay = config.Bind(section, "Seconds between spawns, round 1", 1.4f, new ConfigDescription(
                "Seconds between zombies spawning in round 1; 5% quicker each round after.", new AcceptableValueRange<float>(0.5f, 15f)));
            if (Mathf.Abs(FirstSpawnDelay.Value - 2f) < 0.001f)
                FirstSpawnDelay.Value = 1.4f;
            CounterX = config.Bind("6. Scores on screen", "Round counter across", 0.02f, new ConfigDescription(
                "The round number's gap from the right edge of the screen (it sits in the top right corner).", new AcceptableValueRange<float>(0f, 1f)));
            CounterY = config.Bind("6. Scores on screen", "Round counter up", 0.977f, new ConfigDescription(
                "How high the round number sits, from the bottom (0) to the top (1).", new AcceptableValueRange<float>(0f, 1f)));
            CounterSize = config.Bind("6. Scores on screen", "Round counter size", 1.42f, new ConfigDescription(
                "How big the round number is.", new AcceptableValueRange<float>(0.3f, 3f)));
            ShowLeft = config.Bind("6. Scores on screen", "Show zombies left", true,
                "Under the round number: how many zombies are left this round (alive plus still to come). Handy.");
            SpawnGrace = config.Bind(section, "Wait after round music (s)", 1.5f, new ConfigDescription(
                "No zombies come until the round-start music has finished, plus this many seconds.", new AcceptableValueRange<float>(0f, 10f)));
            OutsideMost = config.Bind(section, "Zombie still outside: comes again after (s)", 75f, new ConfigDescription(
                "A zombie that hasn't climbed in this long after spawning is taken away and spawns again at a way in near the players.",
                new AcceptableValueRange<float>(20f, 600f)));
            LeftBehind = config.Bind(section, "Zombie left behind: comes again after (s)", 6f, new ConfigDescription(
                "A zombie out of every player's sight and in a zone no player is in, with no player within 35 m (12 m when its zone isn't next to any player's), for this long, is taken away and spawns again at a way in near the players (players running between rooms: the zombies catch up). 0: off.",
                new AcceptableValueRange<float>(0f, 60f)));
            if (Mathf.Abs(LeftBehind.Value - 8f) < 0.001f)
                LeftBehind.Value = 6f;
            LastFewMost = config.Bind(section, "Last two zombies: round moves on after (s)", 90f, new ConfigDescription(
                "With two or fewer zombies left in a round for this long, they die (unless fighting a player right then) and the next round starts.",
                new AcceptableValueRange<float>(20f, 600f)));
            RoundGap = config.Bind(section, "Pause between rounds (s)", 3f, new ConfigDescription(
                "Quiet time after the round-end music finishes before the next round starts. A round-end music of 12 s or more has none: the next round cuts it at 12 s, as the original does.", new AcceptableValueRange<float>(0f, 20f)));
            HardestRound = config.Bind(section, "Hardest round", 20, new ConfigDescription(
                "Zombies stop getting tougher here (the classic numbers up to it): their health, how many come, how fast they spawn and " +
                "walk stay at this round's from then on, so a match can go on as long as you can hold out. The round counter keeps counting.",
                new AcceptableValueRange<int>(5, 100)));
            // User, 2026-12-14 (round 23, Pack-a-Punched with perks): "zombies are hard to kill ... and theyre way too quick
            // their speed should cap with their hp too": the health stops at 20 (2,710; was 25: 4,365) and the speed at 12
            // (a third of them sprint, the rest run; every one sprinted from 18). A value at the old default moves over
            if (HardestRound.Value == 25)
                HardestRound.Value = 20;
            FastestRound = config.Bind(section, "Speed stops at round", 12, new ConfigDescription(
                "Zombies stop getting quicker here: how many walk, run and sprint stays at this round's mix from then on (12: about a third " +
                "sprint, the rest run; 18 or more: every one sprints). Never past the hardest round.",
                new AcceptableValueRange<int>(1, 100)));
            Toughness = config.Bind(section, "Zombie toughness x", 1f, new ConfigDescription(
                "On top of the health per round (150 at round 1, +100 a round to 9, then 10% more each round).", new AcceptableValueRange<float>(0.1f, 5f)));
            // User, 2026-11-15: "by round 4 or 5 zombies should be moving a bit quicker": 3 slow rounds (was 5) and
            // +0.035 a round after (was 0.02: round 6 was barely faster than round 1). Keys renamed so saved values don't hold
            // the old ones (round 5 now ~1.7x round 1's walk, round 10 ~3.5x)
            WaddleRounds = config.Bind(section, "Slow walker rounds", 3, new ConfigDescription(
                "Rounds of nothing but slow walkers before they start speeding up.", new AcceptableValueRange<int>(1, 30)));
            // User, 2026-12-12: "lower round zombies could be a bit faster": walkers 0.131 -> 0.17 and +0.029 a round
            // (was 0.035), so round 10 is where it was (0.376) and only the early rounds quicken; a value still at the
            // old default moves to the new one (both are moved below, after WalkSpeed)
            SpeedUp = config.Bind(section, "Speed-up each round", 0.029f, new ConfigDescription(
                "How much faster (0-1 of EFT's walk) zombies get each round after the waddle.", new AcceptableValueRange<float>(0f, 0.2f)));
            // User, 2026-12-13: "im on round 11 and it barely feels like im being chased": every zombie of a round walked
            // at the one pace (round 11: 1.4 m/s) till the sprinters at 18. The original rolls each zombie's speed
            SpeedMix = config.Bind(section, "Original speed mix", true,
                "Each zombie's speed rolled as in the original: walkers, runners and (from about round 9) sprinters, with more " +
                "runners and sprinters every round (round 5 about half run, round 11 three quarters run and a quarter sprint, " +
                "round 18 on all sprint). Off: every zombie of a round at the same pace, sprinters only from 'Sprinters from round'.");
            SpeedMixPerRound = config.Bind(section, "Speed mix per round", 4f, new ConfigDescription(
                "With the original speed mix: how fast the mix moves on each round (the original's 4; lower keeps walkers longer).",
                new AcceptableValueRange<float>(1f, 10f)));
            SprintersFrom = config.Bind(section, "Sprinters from round", 18, new ConfigDescription(
                "The round some zombies start sprinting (the later rounds).", new AcceptableValueRange<int>(2, 60)));
            // The original: the round's last zombie runs for you (user, 2026-11-26: "does the last zombie in round 9 not sprint?")
            LastSprintsFrom = config.Bind(section, "Last zombie sprints from round", 4, new ConfigDescription(
                "From this round, the round's last zombie (all the others dead, none left to come) sprints. Never a crawler.",
                new AcceptableValueRange<int>(1, 100)));
            BoardSeconds = config.Bind(section, "Seconds per board torn off", 3f, new ConfigDescription(
                "How long a barricade holds per board: one board comes off every this many seconds, however many zombies are at it.",
                new AcceptableValueRange<float>(0.5f, 10f)));
            TearSwing = config.Bind(section, "Zombies swing at boards", true, "A zombie at a barricade swings its arms (EFT's infected attack) and the board comes off on the hit.");
            VaultAnim = config.Bind(section, "Zombies use the vault animation", true,
                "Climbing in over a barricade plays EFT's own vault animation on the body (off: the body just follows the path).");
            WalkSpeed = config.Bind(section, "Walker speed", 0.17f, new ConfigDescription(
                "How fast the slowest zombies walk (0-1 of EFT's walk); joggers and runners come in with the rounds.", new AcceptableValueRange<float>(0.05f, 1f)));
            if (Mathf.Abs(WalkSpeed.Value - 0.131f) < 0.0005f)
                WalkSpeed.Value = 0.17f;
            if (Mathf.Abs(SpeedUp.Value - 0.035f) < 0.0005f)
                SpeedUp.Value = 0.029f;
        }

        /// <summary>A new match: round 1 starts a moment after the players are in.</summary>
        public static void Start(IEnumerable<MapEditor.Entry> entries)
        {
            Clear();
            SpawnZones.Clear();
            var spawns = entries.Where(e => e.Type == MapEditor.Kind.ZombieSpawn).ToList();
            _spawners = spawns.Select(e => (MapEditor.Pos(e), MapEditor.Rotation(e))).ToList();
            // A zone picked in F8 wins over where the spawn stands
            foreach (MapEditor.Entry e in spawns.Where(e => e.Zone > 0))
                SpawnZones[MapEditor.Pos(e)] = e.Zone;
            AppearSpawns.Clear();
            InsideSpawns.Clear();
            foreach (MapEditor.Entry e in spawns)
            {
                if (e.Appears)
                    AppearSpawns.Add(MapEditor.Pos(e));
                if (e.Inside)
                    InsideSpawns.Add(MapEditor.Pos(e));
            }
            Round = 0;
            _roundStartsAt = Time.time + FirstRoundAfter;
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: {_spawners.Count} zombie spawns ({InsideSpawns.Count} inside, {AppearSpawns.Count} appear without rising), round 1 in {FirstRoundAfter:0} s");
        }

        public static void Clear()
        {
            foreach (BotOwner z in Alive.Keys.ToList())
                Despawn(z);
            Alive.Clear();
            LeftSince.Clear();
            ZombiesOnlyOurs.Reset();
            ZombiesZombieVox.Reset();
            FeedRoute.Clear();
            FeedRecheck.Clear();
            ZombiesTrails.Clear();
            ClimbFree.Clear();
            GroundDrop.Clear();
            GroundOut.Clear();
            NextHunt.Clear();
            HuntQueue.Clear();
            _players = new List<Player>();
            NextTear.Clear();
            NextSlap.Clear();
            Unreach.Clear();
            NextThrow.Clear();
            NextThrowAt.Clear();
            Pace.Clear();
            ZombiesCrawlers.Clear();
            ZombiesDogs.Clear();
            ZombiesNova.Clear();
            _novaInFlight = 0;
            _dogRound = false;
            Rising.Clear();
            Busy.Clear();
            HeldUntil.Clear();
            WebWindow.Clear();
            ClimbingUntil.Clear();
            ZombiesShock.Clear();
            Feeds.Clear();
            LoggedWeapons.Clear();
            Progress.Clear();
            Unsticks.Clear();
            StuckSpots.Clear();
            OutsideWalks.Clear();
            NextReroute.Clear();
            Tried.Clear();
            LastPathComplete.Clear();
            SpawnLeads.Clear();
            NoPathLogged.Clear();
            ObstacleTops.Clear();
            ZombiesHealth.Clear();
            ZombiesWidow.Clear();
            LastGoal.Clear();
            DogVia.Clear();
            NextRouteOver.Clear();
            LockedOn.Clear();
            LastKind.Clear();
            StoodInReach.Clear();
            ShambleRest.Clear();
            Crawls.Clear();
            ClimbedIn.Clear();
            Round = 0;
            _toSpawn = _spawnedThisRound = _inFlight = _dogBalls = 0;
            PendingTo.Clear();
            FromInside.Clear();
            _pendingInside = 0;
            HiddenSince.Clear();
            _leftFromHost = _leftSent = -1;
            _roundStartsAt = -1f;
        }

        /// <summary>the original's zombies in a round (zombie_max_ai 24, 6 more per extra player, early rounds cut down).</summary>
        public static int ZombiesInRound(int round, int players)
        {
            float multiplier = Mathf.Max(1f, round / 5f);
            if (round >= 10)
                multiplier *= round * 0.15f;
            float max = 24f + (players <= 1 ? 0.5f * 6f * multiplier : (players - 1) * 6f * multiplier);
            float early = round switch { 1 => 0.25f, 2 => 0.3f, 3 => 0.5f, 4 => 0.7f, 5 => 0.9f, _ => 1f };
            return Mathf.Max(1, Mathf.FloorToInt(max * early));
        }

        // The original's spawn pace: slow at first, 5% quicker each round, at least 0.08 s
        private static float SpawnDelay => Mathf.Max(0.08f, (FirstSpawnDelay?.Value ?? 1.4f) * Mathf.Pow(0.95f, Hard(Round) - 1));

        // A new zombie's pace: every zombie waddles for the first rounds, then they all get a little faster each round,
        // close together (a narrow spread, no sudden runners mixed in); some sprint only from late rounds
        private static ConfigEntry<bool> SpeedMix;
        private static ConfigEntry<float> SpeedMixPerRound;

        private static float PickPace()
        {
            // The exfil swarm: a mix, not every one a sprinter (user, 2026-12-13: "exfil zombies are a bit too quick like
            // waytoo quick we should have different speed zombies for it too"): a quarter sprint, near half run, the rest
            // at the round's own pace
            if (ZombiesExfil.Swarming && ZombiesExfil.SwarmSprint)
            {
                float roll = UnityEngine.Random.value;
                if (roll < 0.25f)
                    return 1.4f;
                if (roll < 0.7f)
                    return UnityEngine.Random.Range(0.7f, 0.95f);
            }
            float walk = WalkSpeed?.Value ?? 0.17f;
            int waddle = WaddleRounds?.Value ?? 3;
            int r = Quick(Round); // held at "Speed stops at round"
            float spread = UnityEngine.Random.Range(0.93f, 1.07f);
            if (r <= waddle)
                return walk * spread;
            float pace = Mathf.Min(1f, (walk + (r - waddle) * (SpeedUp?.Value ?? 0.029f)) * spread);
            // The original (BO3's set_zombie_run_cycle): a roll from the round's speed to 35 over it; up to 35 walks, up to
            // 70 runs, over that sprints. The walkers keep the round's walking pace (at most a fast walk).
            if (SpeedMix?.Value ?? true)
            {
                float speed = r * (SpeedMixPerRound?.Value ?? 4f);
                float roll = UnityEngine.Random.Range(speed, speed + 35f);
                if (roll > 70f)
                    return 1.4f;
                if (roll > 35f)
                    return UnityEngine.Random.Range(0.8f, 0.95f);
                return Mathf.Min(pace, 0.5f);
            }
            if (r >= (SprintersFrom?.Value ?? 18) && UnityEngine.Random.value < Mathf.Min(0.5f, 0.15f + (r - (SprintersFrom?.Value ?? 18)) * 0.03f))
                return 1.4f;
            return pace;
        }

        /// <summary>A crawler (ZombiesCrawlers) drags itself on: a share of a walker's pace, never sprinting.</summary>
        internal static void Crawl(BotOwner z)
        {
            if (z == null)
                return;
            float crawl = (WalkSpeed?.Value ?? 0.17f) * ZombiesCrawlers.SpeedOfWalker;
            Pace[z] = Pace.TryGetValue(z, out float now) ? Mathf.Min(Mathf.Min(1f, now), crawl) : crawl;
        }

        // EFT's infected brain sets its own speed and sprints every frame (a walker ran): our zombies keep their pace
        private static bool _pacePatched;

        // ---------- Zombies swing only when the mode says (user, 2026-11-29: zombies tried to slap downed players): the
        // game's own infected AI swings its knife at anyone in reach, a downed player lying there too. On the game that
        // runs the AI (solo, or the host) a zombie's knife swing goes through only when it's ours; the other games replay
        // the host's (Fika), so they're left alone ----------
        private static bool _ourKick, _kicksPatched;

        /// <summary>A zombie's swing started by the mode (its slap, throw, a Turned zombie's).</summary>
        internal static void OurKick(Player.KnifeController arms)
        {
            _ourKick = true;
            try
            {
                arms.MakeKnifeKick();
            }
            finally
            {
                _ourKick = false;
            }
        }

        public static void PatchKicks(Harmony harmony)
        {
            if (_kicksPatched)
                return;
            _kicksPatched = true;
            var prefix = new HarmonyMethod(typeof(ZombiesRounds), nameof(OnlyOurKick));
            int n = 0;
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = asm.GetName().Name;
                if (name != "Assembly-CSharp" && !name.StartsWith("Fika", StringComparison.OrdinalIgnoreCase))
                    continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
                foreach (Type t in types)
                {
                    if (t == null || !typeof(Player.KnifeController).IsAssignableFrom(t) || t.IsGenericTypeDefinition)
                        continue;
                    var mi = t.GetMethod("MakeKnifeKick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    if (mi == null || mi.IsAbstract)
                        continue;
                    try
                    {
                        harmony.Patch(mi, prefix: prefix);
                        n++;
                    }
                    catch (Exception e)
                    {
                        ZombiesPlugin.Log.LogWarning($"Zombies: {t.Name}.MakeKnifeKick not patched ({e.Message})");
                    }
                }
            }
            ZombiesPlugin.Log.LogInfo($"Zombies: zombies swing only when the mode says ({n} knife controller(s))");
        }

        private static readonly System.Reflection.FieldInfo HandsOwner = AccessTools.Field(typeof(Player.ItemHandsController), "_player");

        private static bool OnlyOurKick(Player.KnifeController __instance)
        {
            if (_ourKick || !ZombiesMatch.Active || ZombiesNet.Online && !ZombiesNet.IsHost)
                return true;
            Player p = HandsOwner?.GetValue(__instance) as Player;
            return p == null || p.IsYourPlayer || !ZombiesTeam.IsZombie(p);
        }

        public static void PatchPace(Harmony harmony)
        {
            if (_pacePatched)
                return;
            _pacePatched = true;
            ZombiesMover.Patch(harmony);
            harmony.Patch(AccessTools.Method(typeof(BotMover), nameof(BotMover.SetTargetMoveSpeed), new[] { typeof(float) }),
                prefix: new HarmonyMethod(typeof(ZombiesRounds), nameof(KeepSpeed)));
            harmony.Patch(AccessTools.Method(typeof(BotMover), nameof(BotMover.Sprint)),
                prefix: new HarmonyMethod(typeof(ZombiesRounds), nameof(KeepSprint)));
            // Only our orders move a zombie: EFT's infected brain no longer routes it on its own (dodging shots, side
            // steps, wandering), so it comes straight on along its route
            var onlyOurs = new HarmonyMethod(typeof(ZombiesRounds), nameof(OnlyOurRoute));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(BotMover)))
                if (m.Name == nameof(BotMover.GoToPoint) || m.Name == nameof(BotMover.CurrentStateGoToPoint))
                    harmony.Patch(m, prefix: onlyOurs);
            harmony.Patch(AccessTools.Method(typeof(BotMover), nameof(BotMover.GoToByWay)),
                prefix: new HarmonyMethod(typeof(ZombiesRounds), nameof(OnlyOurWay)));
            var way = new HarmonyMethod(typeof(ZombiesRounds), nameof(OnlyOurWay));
            var noWay = AccessTools.Method(typeof(BotMover), nameof(BotMover.GoToPointNoWay));
            if (noWay != null)
                harmony.Patch(noWay, prefix: way);
            // The bots' own mover overrides GoToByWay: EFT's infected brain walked them through that, straight at the
            // player (into walls) once a window was open. Every override blocked the same way.
            int overrides = 0;
            foreach (Type t in AccessTools.AllTypes().Where(t => t != typeof(BotMover) && typeof(BotMover).IsAssignableFrom(t)))
                foreach (var m in AccessTools.GetDeclaredMethods(t).Where(m => m.Name == nameof(BotMover.GoToByWay) || m.Name == nameof(BotMover.GoToPointNoWay)))
                {
                    harmony.Patch(m, prefix: way);
                    overrides++;
                }
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: zombie moves only ours ({overrides} mover override(s) blocked too)");
            // Only our facing too: EFT's infected brain turned them to where they walk every frame while the hunt
            // turned them to the player every 0.15 s, a fight that read as twitching, side-stepping, rugged walking
            // (the user, 2026-11-08). The two-argument forms are what every look order ends in.
            var onlyOurLook = new HarmonyMethod(typeof(ZombiesRounds), nameof(OnlyOurLook));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(BotSteering)).Where(m =>
                         (m.Name == nameof(BotSteering.LookToPoint) || m.Name == nameof(BotSteering.LookToMovingDirection)
                          || m.Name == nameof(BotSteering.LookToDirection) || m.Name == nameof(BotSteering.LookToPathDestPoint))
                         && m.GetParameters().Any(x => x.ParameterType == typeof(float))))
                harmony.Patch(m, prefix: onlyOurLook);
        }

        private static bool _ourLook;

        private static bool OnlyOurLook(BotSteering __instance) =>
            _ourLook || __instance?._owner == null || !Alive.ContainsKey(__instance._owner);

        /// <summary>Our zombie turned to look at a point (the only look orders it takes).</summary>
        public static void Face(BotOwner z, Vector3 point)
        {
            _ourLook = true;
            try { z?.Steering?.LookToPoint(point); }
            catch { }
            finally { _ourLook = false; }
        }

        /// <summary>Our zombie facing the way it walks (its route).</summary>
        private static void FaceAlong(BotOwner z)
        {
            _ourLook = true;
            try { z?.Steering?.LookToMovingDirection(); }
            catch { }
            finally { _ourLook = false; }
        }

        // In with the players, a zombie faces the one it's after only this close (or on a clear straight line at them);
        // further off it faces the way its route goes, so it walks round corners instead of side-stepping
        // 4 m -> 1.8 m (user, 2026-11-27: "some drift sideways and dont come to the player properly"): within 4 m a zombie
        // whose route bent round a prop or a doorway faced the player and walked its route sideways
        private const float FaceWithin = 1.8f;

        private static bool _ourMove;

        private static bool OnlyOurRoute(BotMover __instance, ref UnityEngine.AI.NavMeshPathStatus __result)
        {
            if (_ourMove || __instance?._owner == null || !Alive.ContainsKey(__instance._owner))
                return true;
            __result = UnityEngine.AI.NavMeshPathStatus.PathComplete;
            return false;
        }

        private static bool OnlyOurWay(BotMover __instance) =>
            _ourMove || __instance?._owner == null || !Alive.ContainsKey(__instance._owner);

        private static void KeepSpeed(BotMover __instance, ref float target)
        {
            if (__instance?._owner != null && Pace.TryGetValue(__instance._owner, out float pace))
                target = Mathf.Min(1f, pace) * PaceFactor(__instance._owner) * (ZombiesWidow.Webbed(__instance._owner) ? ZombiesWidow.Slow : 1f);
        }

        private static void KeepSprint(BotMover __instance, ref bool val)
        {
            if (__instance?._owner != null && Pace.TryGetValue(__instance._owner, out float pace))
                val = pace > 1f && !ZombiesWidow.Webbed(__instance._owner) && PaceFactor(__instance._owner) >= 1f;
        }

        // After a swing (a slap or a board ripped) the zombie is held where it stands until the swing's animation is over,
        // then its pace eases back in: it used to walk on mid-swing and slide out of it at full pace
        private const float SlapHold = 1.05f, RipHold = 0.8f, PaceEaseIn = 0.6f;
        private static readonly Dictionary<BotOwner, float> HeldUntil = new Dictionary<BotOwner, float>();

        private static float PaceFactor(BotOwner z)
        {
            if (!HeldUntil.TryGetValue(z, out float until))
                return 1f;
            float since = Time.time - until;
            if (since < 0f)
                return 0f;
            if (since >= PaceEaseIn)
            {
                HeldUntil.Remove(z);
                return 1f;
            }
            return since / PaceEaseIn;
        }

        /// <summary>Held where it stands this long (a shocked zombie: ZombiesShock).</summary>
        internal static void HoldFor(BotOwner z, float seconds) => Hold(z, seconds);

        /// <summary>Busy this long (no swings, no throws), unless it already was (that one ends itself).</summary>
        internal static void BusyFor(BotOwner z, float seconds)
        {
            if (z == null || !Busy.Add(z))
                return;
            ZombiesPlugin.Instance.StartCoroutine(Unbusy(z, seconds));
        }

        private static System.Collections.IEnumerator Unbusy(BotOwner z, float seconds)
        {
            yield return new WaitForSeconds(seconds);
            Busy.Remove(z);
        }

        private static void Hold(BotOwner z, float seconds)
        {
            // Never shorter than a shock's hold (a walk's 0.5 s re-hold or a ledge's 0.05 s release cut it short)
            HeldUntil[z] = Mathf.Max(Time.time + seconds, ZombiesShock.HeldTill(z));
            try
            {
                z.Mover?.Stop();
                z.Sprint(false);
                z.SetTargetMoveSpeed(0f);
            }
            catch
            {
            }
        }

        /// <summary>The zombies, for the log: a line, or (full) a line on each one.</summary>
        // EFT's infected brain moves its bots at full run whatever target speed they're given (the 2026-11-08 speed log:
        // round 1 walkers at pace 0.11 going 4.3-4.7 m/s): the pace is held on the body itself, with EFT's own state
        // speed limit (the barbed-wire one: our zombies never walk on wire), and no sprinting unless it's a sprinter
        private static void CapSpeed(BotOwner z, Player body)
        {
            try
            {
                if (body?.MovementContext == null || !Pace.TryGetValue(z, out float pace))
                    return;
                bool sprinter = pace > 1f && !ZombiesWidow.Webbed(z) && PaceFactor(z) >= 1f;
                float limit = sprinter ? 1f : Mathf.Clamp01(Mathf.Min(1f, pace) * PaceFactor(z) * (ZombiesWidow.Webbed(z) ? ZombiesWidow.Slow : 1f));
                var mc = body.MovementContext;
                mc.RemoveStateSpeedLimit(Player.ESpeedLimit.BarbedWire);
                if (!sprinter)
                {
                    mc.AddStateSpeedLimit(Mathf.Max(0.01f, limit), Player.ESpeedLimit.BarbedWire);
                    if (body.Physical != null && body.Physical.Sprinting)
                        mc.EnableSprint(false);
                }
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"zombie speed cap failed: {e.Message}");
            }
        }

        // Each zombie's real speed over the ground (m/s), measured every couple of seconds
        private static readonly Dictionary<BotOwner, (Vector3 at, float t, float speed)> Speed = new Dictionary<BotOwner, (Vector3, float, float)>();

        private static void MeasureSpeed(BotOwner z, Vector3 at)
        {
            if (!Speed.TryGetValue(z, out var s))
            {
                Speed[z] = (at, Time.time, 0f);
                return;
            }
            float dt = Time.time - s.t;
            if (dt < 2f)
                return;
            Vector3 d = at - s.at;
            d.y = 0f;
            Speed[z] = (at, Time.time, d.magnitude / dt);
        }

        public static string Describe(bool full)
        {
            var s = new System.Text.StringBuilder();
            float now = Time.time;
            List<BotOwner> alive = Alive.Keys.Where(z => z != null).ToList();
            s.Append($"round {Round}: {alive.Count} alive ({alive.Count(Rising.Contains)} rising, {alive.Count(Busy.Contains)} busy (swinging or climbing), " +
                     $"{alive.Count(z => HeldUntil.TryGetValue(z, out float u) && now < u)} held after a swing, {alive.Count(ZombiesWidow.Webbed)} webbed, " +
                     $"{alive.Count(ClimbedIn.Contains)} climbed in), {_spawnedThisRound}/{_toSpawn} spawned, {_inFlight} on the way");
            if (_roundStartsAt > 0f)
                s.Append($", next round in {_roundStartsAt - now:0} s");
            // How fast they really move (walking ones only: rising/busy ones stand still)
            Player meNow = Singleton<GameWorld>.Instance?.MainPlayer;
            var moving = alive.Where(z => !Rising.Contains(z) && !Busy.Contains(z) && Speed.TryGetValue(z, out var v) && v.speed > 0.05f).ToList();
            var webbed = alive.Where(z => ZombiesWidow.Webbed(z) && Speed.ContainsKey(z)).ToList();
            if (webbed.Count > 0)
                s.Append(" | webbed speeds " + string.Join(", ", webbed.Take(10).Select(z => $"{Speed[z].speed:0.00}{(Busy.Contains(z) ? " busy" : "")}{(ClimbedIn.Contains(z) ? " in" : " out")}")));
            if (moving.Count > 0)
                s.Append(" | speeds " + string.Join(", ", moving.Take(8).Select(z => $"{Speed[z].speed:0.00} m/s" + (ZombiesWidow.Webbed(z) ? " webbed" : "") +
                    (meNow != null ? $" @{Vector3.Distance(meNow.Transform.position, z.Position):0} m" : "") + (ClimbedIn.Contains(z) ? " in" : " out")
                    + $" (pace {(Pace.TryGetValue(z, out float pz) ? pz : 0f):0.00})")));
            if (!full)
                return s.ToString();
            s.AppendLine();
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            int i = 0;
            foreach (BotOwner z in alive)
            {
                i++;
                try
                {
                    Vector3 p = z.Position;
                    string state = Rising.Contains(z) ? "rising" : Busy.Contains(z) ? "busy" : ZombiesWidow.Webbed(z) ? "webbed" : "hunting";
                    float pace = Pace.TryGetValue(z, out float pc) ? pc : -1f;
                    s.AppendLine($"  zombie {i}: {p} zone {ZombiesZones.ZoneAt(p)}, {state}, pace {pace:0.00} x{PaceFactor(z):0.00}, " +
                                 $"{(me != null ? Vector3.Distance(me.Transform.position, p).ToString("0.0") + " m from me" : "")}, " +
                                 $"{(ClimbedIn.Contains(z) ? "inside" : "outside")}, far for {(Alive.TryGetValue(z, out float far) && far > 0f ? now - far : 0f):0} s, " +
                                 $"speed {z.GetPlayer?.MovementContext?.CharacterMovementSpeed ?? -1f:0.00}");
                }
                catch (Exception e)
                {
                    s.AppendLine($"  zombie {i}: unreadable ({e.Message})");
                }
            }
            return s.ToString();
        }

        /// <summary>In with the players (climbed in, or spawned inside).</summary>
        internal static bool IsIn(BotOwner z) => z != null && ClimbedIn.Contains(z);

        // Until when a zombie is moved along a climb or a ledge (its own script would fight being Turned)
        private static readonly Dictionary<BotOwner, float> ClimbingUntil = new Dictionary<BotOwner, float>();

        /// <summary>
        /// Why a zombie can't be Turned (ZombiesAltAmmo), or null when it can: in with the players and on its feet. One
        /// mid-swing can (it's busy most of the time it's next to a player, which is when it's shot; its swing then
        /// doesn't land: Slap).
        /// </summary>
        internal static string WhyNotTurn(BotOwner z) =>
            z == null || !Alive.ContainsKey(z) ? "not one of the round's"
            : !ClimbedIn.Contains(z) ? "still outside"
            : Rising.Contains(z) ? "rising"
            : ClimbingUntil.TryGetValue(z, out float until) && Time.time < until ? "climbing"
            : ZombiesCrawlers.Is(z.GetPlayer) ? "a crawler"
            : ZombiesShock.Stopped(z) ? "shocked" : null;

        /// <summary>A Turned zombie, ready to be run at the others (DriveCrawlers).</summary>
        internal static void Run(BotOwner z)
        {
            Pace[z] = 1.4f;
            HeldUntil.Remove(z);
            LastGoal.Remove(z);
            ZombiesTrails.Forget(z);
        }

        /// <summary>The zombies alive now (Widow's Wine's web).</summary>
        public static IEnumerable<BotOwner> Zombies => Alive.Keys;

        public static void Tick()
        {
            if (Enabled?.Value != true || !ZombiesMatch.Active || !ZombiesPlugin.RaidStarted || !IsHost() || ZombiesPause.Paused || ZombiesGameOver.Active)
                return;
            // Garbage per part (frame report only)
            ZombiesProfile.ProbeStart();
            // The zombies-left count to the team (from here, not the HUD: a Fika headless draws nothing)
            SendLeft();
            // The Turned zombie's swings and its end (the host's, a headless's too)
            ZombiesAltAmmo.Tick();
            ZombiesProfile.Probe("Rounds: left, Turned");
            if (Time.time >= _nextStrayCheck)
            {
                _nextStrayCheck = Time.time + 1f;
                RemoveStrays();
            }
            ZombiesProfile.Probe("Rounds: strays");
            // Round 1 counts down from the moment the player has the pistol (the original: 10 s after you're in)
            if (Round == 0 && !ZombiesMatch.LoadedIn)
                _roundStartsAt = Time.time + FirstRoundAfter;
            // Between rounds
            if (_roundStartsAt > 0f)
            {
                if (Time.time >= _roundStartsAt)
                    NextRound();
                return;
            }
            if (Time.time >= _nextCheck)
            {
                _nextCheck = Time.time + 0.5f;
                CheckZombies();
            }
            ZombiesProfile.Probe("Rounds: check");
            // The original hunting: trails recorded every frame, and the ones in with the players looked at a few a frame
            // (each about every 0.15 s) instead of all together every 0.5 s
            ZombiesTrails.Record(_players);
            ZombiesProfile.Probe("Rounds: trails");
            DriveCrawlers();
            ZombiesProfile.Probe("Rounds: crawlers");
            HuntSome();
            ZombiesProfile.Probe("Rounds: hunt");
            // The exfil swarm (lever pulled until the exfil closes): they never stop coming, quicker and more at once,
            // and the round can't end meanwhile
            bool swarm = ZombiesExfil.Swarming;
            if (swarm && !_wasSwarm)
            {
                _swarmBase = _spawnedThisRound;
                // The swarm floods in (user, 2026-11-29: "in exfil the zombies werent really going crazy": on a one-window
                // map every zombie queued to tear boards and climb one at a time): every board off, climbs close together
                ZombiesBarricade.TearAll();
                ZombiesPlugin.Log.LogInfo("Zombies rounds: exfil swarm: every window's boards torn off");
            }
            _wasSwarm = swarm;
            bool dogs = _dogRound && !swarm;
            int cap = swarm ? ZombiesExfil.SwarmMax : dogs ? Math.Min(MaxAlive.Value, ZombiesDogs.AliveCap(ZombiesTeam.List().Count)) : MaxAlive.Value;
            if ((swarm || _spawnedThisRound + _inFlight < _toSpawn) && Alive.Count + _inFlight < cap && Time.time >= _nextSpawn)
            {
                // A dog round: the original's wait between dogs (shorter each dog round, and as the round goes on)
                _nextSpawn = Time.time + (dogs ? ZombiesDogs.SpawnWait(Round, _spawnedThisRound, _toSpawn) : SpawnDelay * (swarm ? ZombiesExfil.SwarmDelay : 1f));
                if (dogs)
                    SpawnDog();
                // Dogs among zombies (user, 2026-12-09; off by default since 2026-12-12), at most the dog round's cap at once
                else if (!swarm && ZombiesDogs.Mixed(Round) && UnityEngine.Random.value < ZombiesDogs.MixChance
                         && Alive.Keys.Count(ZombiesDogs.Is) + _dogBalls < ZombiesDogs.AliveCap(ZombiesTeam.List().Count))
                    SpawnDog();
                // Nova 6 crawlers among the zombies from the round the power went on (Kino), in the round's count and the
                // alive cap, at most a third of the cap at once; no spot near the players: a zombie comes instead
                else if (!swarm && ZombiesNova.Due && UnityEngine.Random.value < ZombiesNova.Share
                         && Alive.Keys.Count(ZombiesNova.Is) + _novaInFlight < ZombiesNova.AliveCap(cap) && SpawnNova())
                {
                }
                else
                    SpawnOne();
            }
            ZombiesProfile.Probe("Rounds: spawn");
            // The last one of the round sprints (the original), unless it's a crawler (the crawler trick stays)
            if (!swarm && !_dogRound && _spawnedThisRound >= _toSpawn && _inFlight == 0 && Alive.Count == 1 && Hard(Round) >= (LastSprintsFrom?.Value ?? 4))
            {
                BotOwner last = Alive.Keys.First();
                if (last != null && !ZombiesCrawlers.Is(last.GetPlayer) && Pace.TryGetValue(last, out float lastPace) && lastPace <= 1f)
                {
                    Pace[last] = 1.4f;
                    ZombiesPlugin.Log.LogInfo($"Zombies rounds: round {Round}'s last zombie sprints");
                }
            }
            // The round's last couple taking too long (lost, stuck, out of reach): they die and the round moves on
            int stillToCome = Math.Max(0, _toSpawn - _spawnedThisRound) + Alive.Count + _inFlight;
            if (!swarm && _toSpawn > 0 && _roundStartsAt < 0f && stillToCome > 0 && stillToCome <= 2)
            {
                if (_fewSince < 0f)
                    _fewSince = Time.time;
                else if (Time.time - _fewSince > (LastFewMost?.Value ?? 90f))
                {
                    int killed = 0;
                    foreach (BotOwner z in Alive.Keys.ToList())
                    {
                        Player body = z?.GetPlayer;
                        if (body == null)
                            continue;
                        // One in a fight with a player right now is left to them
                        if (_players.Any(p => p != null && Vector3.Distance(p.Transform.position, z.Position) < 6f))
                            continue;
                        body.ActiveHealthController?.Kill(EDamageType.Undefined);
                        killed++;
                    }
                    _spawnedThisRound = _toSpawn;
                    ZombiesPlugin.Log.LogInfo($"Zombies rounds: round {Round}'s last {stillToCome} took over {LastFewMost?.Value ?? 90f:0} s: {killed} put down, the round moves on");
                    _fewSince = -1f;
                }
            }
            else
                _fewSince = -1f;
            if (!swarm && _spawnedThisRound >= _toSpawn && _inFlight == 0 && Alive.Count == 0)
            {
                ZombiesPlugin.Log.LogInfo($"Zombies rounds: round {Round} done");
                // A hellhound round: the last dog killed always drops a Max Ammo (the original's full_ammo), where it died
                if (_dogRound)
                {
                    Vector3 at = ZombiesDogs.LastDeath;
                    if (at == Vector3.zero)
                        at = _players.FirstOrDefault(p => p != null)?.Transform.position ?? Vector3.zero;
                    if (at != Vector3.zero)
                    {
                        ZombiesPowerUps.Drop(ZombiesPowerUps.Kind.MaxAmmo, at + Vector3.up * 0.1f);
                        ZombiesPlugin.Log.LogInfo($"Zombies rounds: the last hellhound's Max Ammo at {at}");
                    }
                }
                // The original: the round end music plays out, then the next round starts as it ends
                // The original: the round end music plays out, then a short quiet, then the next round (user 2026-11-09: a longer pause)
                // (RoundEnded counts the pause in: added again here, the number went up after the music, 2026-12-08)
                _roundStartsAt = Time.time + ZombiesRoundFx.RoundEnded();
                // The others' counters flash and their round end music plays too (they only heard round starts)
                ZombiesNet.RoundEnd(Round);
            }
        }

        /// <summary>The round the exits open from (the basement exfil, ZB-013).</summary>
        public const int ExfilRound = 15;

        /// <summary>Time stood still (a pause): the round's timers move on by it.</summary>
        public static void ShiftTimers(float seconds)
        {
            if (_roundStartsAt > 0f)
                _roundStartsAt += seconds;
            _nextSpawn += seconds;
            _nextCheck += seconds;
        }

        private static float _nextStrayCheck;
        private static readonly Dictionary<string, float> StraySeen = new Dictionary<string, float>();

        // EFT's own bot spawning (scavs, raiders...) finds the map's bot zone and fills it; on a zombies map only our
        // infected belong: any other bot is taken off the map as soon as it shows up. Since 2026-11-12 (user: strictly the
        // players and our zombies) that's every AI the core didn't spawn itself, other mods' squads, dogs and bosses too,
        // and an infected-role bot someone else made (ZombiesOnlyOurs refuses most of them before they're even made)
        private static void RemoveStrays()
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world == null)
                return;
            foreach (Player p in world.AllAlivePlayersList.Where(x => x != null && x.IsAI).ToList())
            {
                string role = p.Profile?.Info?.Settings?.Role.ToString() ?? "";
                if (ZombiesOnlyOurs.IsOurs(p))
                    continue;
                BotOwner bot = p.AIData?.BotOwner;
                // Not the moment it shows up: taken off right after spawning, it was still in EFT's waiting list of new
                // bots, which then threw "An item with the same key has already been added: BotN" every frame on the
                // headless (~59/s) and kept every later bot out of that list (user's test, 2026-11-09). Its first 4 s
                // (and until EFT has it active) it's left alone
                if (!StraySeen.TryGetValue(p.ProfileId, out float seen))
                {
                    StraySeen[p.ProfileId] = Time.time;
                    continue;
                }
                if (Time.time - seen < 4f || (bot != null && bot.BotState != EBotState.Active))
                    continue;
                StraySeen.Remove(p.ProfileId);
                // Made, then turned into ours by its spawn callback in the meantime: one of ours after all
                if (ZombiesOnlyOurs.IsOurs(p))
                    continue;
                ZombiesPlugin.Log.LogInfo($"Zombies rounds: a {role} bot isn't one of our zombies: taken off the map");
                try
                {
                    if (bot != null)
                        bot.LeaveData.RemoveFromMap();
                    else
                        p.ActiveHealthController?.Kill(EDamageType.Undefined);
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies rounds: couldn't remove a {role} bot ({e.Message})");
                }
            }
        }

        public static void NextRound()
        {
            Round++;
            int players = Math.Max(1, ZombiesTeam.List().Count);
            // A hellhound round: only dogs, the original's few (players x 6, from the third dog round x 8)
            _dogRound = ZombiesDogs.IsDogRound(Round);
            _toSpawn = _dogRound ? ZombiesDogs.Count(Round, players) : ZombiesInRound(Hard(Round), players);
            _spawnedThisRound = 0;
            _roundStartsAt = -1f;
            // No zombies until the round-start music is done, plus a short grace (user 2026-11-09)
            // A dog round's first lightning ball comes right as the announcer finishes (no grace after)
            _nextSpawn = Time.time + ZombiesRoundFx.StartLength + (_dogRound ? 0f : SpawnGrace?.Value ?? 1.5f);
            ZombiesBarricade.NewRound();
            NewRoundHere();
            ZombiesNet.Round(Round);
            ZombiesRoundFx.RoundStarted(Round);
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: round {Round}, {_toSpawn} {(_dogRound ? "hellhounds" : "zombies")} ({players} player{(players == 1 ? "" : "s")})");
            TopUpProfiles(_toSpawn);
        }

        // ---------- Spawning ----------

        /// <summary>the original's zombie health for a round.</summary>
        public static float BoHealth(int round) => (round = Hard(round)) < 10 ? 150f + 100f * (Mathf.Max(1, round) - 1) : 950f * Mathf.Pow(1.1f, round - 9);


        /// <summary>A client: the host's round (its number on screen, and what a new round brings here).</summary>
        public static void RoundFromHost(int round)
        {
            if (ZombiesNet.IsHost || round == Round)
                return;
            bool next = round > Round;
            Round = round;
            _roundStartsAt = -1f;
            if (next)
            {
                ZombiesBarricade.NewRound();
                NewRoundHere();
                ZombiesRoundFx.RoundStarted(Round);
            }
        }

        /// <summary>A client: the host's round is over (its counter flashes, the round end music plays).</summary>
        public static void RoundEndFromHost(int round)
        {
            if (ZombiesNet.IsHost || round != Round)
                return;
            ZombiesRoundFx.RoundEnded();
        }

        // Zombies left this round: alive now plus still to come (the host's own count; a Fika client gets the host's)
        private static int _leftFromHost = -1, _leftSent = -1;
        private static float _leftSentAt;

        public static int Left => ZombiesNet.IsHost ? Math.Max(0, _toSpawn - _spawnedThisRound) + Alive.Count : _leftFromHost;

        /// <summary>A client: the host's zombies-left count.</summary>
        public static void LeftFromHost(int left)
        {
            if (!ZombiesNet.IsHost)
                _leftFromHost = left;
        }

        // Host: the count to the team when it changes (at most twice a second)
        private static void SendLeft()
        {
            if (!ZombiesNet.IsHost)
                return;
            int left = Left;
            if (left == _leftSent || Time.unscaledTime - _leftSentAt < 0.5f)
                return;
            _leftSent = left;
            _leftSentAt = Time.unscaledTime;
            ZombiesNet.Left(left);
        }

        // What each player's game does as a round starts: grenades back, the power-up count, the dead come back
        private static void NewRoundHere()
        {
            // The basement exfil (ZB-013) opens from round 15
            if (ZombiesExfil.Present)
                ZombiesExfil.RoundStarted(Round);
            else if (Round >= ExfilRound && !ZombiesPower.ExfilsOpen)
                ZombiesPower.OpenExfils();
            if (Round > 1)
                ZombiesGrenades.NewRound();
            ZombiesPowerUps.NewRound();
            ZombiesLitter.NewRound();
            if (Singleton<GameWorld>.Instance?.MainPlayer is Player me && ZombiesDowned.Mine == ZombiesDowned.State.Dead)
                ZombiesDowned.Respawn(me);
        }

        private static bool IsHost()
        {
            if (!ZombiesNet.IsHost)
                return false;
            // Solo, or Fika's host: the one whose game runs the bots
            return Singleton<IBotGame>.Instantiated && Singleton<IBotGame>.Instance.BotsController?.BotSpawner != null;
        }

        // A hellhound round's next dog (the original's dog_spawn_factory_logic): for the player the fewest dogs hunt (in
        // turn), at a dog spot 10-25 m from them in an open zone, never at a barricade; it runs in at once
        private static void SpawnDog()
        {
            var players = ZombiesTeam.List().Where(p => p != null && p.HealthController.IsAlive).ToList();
            if (players.Count == 0)
                return;
            Player who = players[_playerTurn++ % players.Count];
            Vector3? at = ZombiesDogs.Spot(who.Transform.position, players);
            if (!at.HasValue)
            {
                ZombiesDebug.Log($"dog spawn: no spot near {who.Transform.position} (tried again next time)");
                return;
            }
            Vector3 look = who.Transform.position - at.Value;
            look.y = 0f;
            ZombiesDebug.Log($"dog spawn at {at.Value} ({Vector3.Distance(at.Value, who.Transform.position):0} m from its player)");
            // The original: the ball of lightning first, the dog drops out of it (EFT's own spawn takes a moment more)
            ZombiesDogs.Warn(at.Value);
            ZombiesPlugin.Instance.StartCoroutine(DogAfterBall(at.Value, look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look) : Quaternion.identity));
        }

        private static System.Collections.IEnumerator DogAfterBall(Vector3 at, Quaternion facing)
        {
            // Held as on its way meanwhile (the round's count and the alive cap see it)
            _inFlight++;
            _dogBalls++;
            yield return new WaitForSeconds(Mathf.Max(0f, ZombiesDogs.BallSeconds - 0.6f));
            _inFlight = Mathf.Max(0, _inFlight - 1);
            _dogBalls = Mathf.Max(0, _dogBalls - 1);
            if (ZombiesMatch.Active && (_dogRound || ZombiesDogs.Mixed(Round)))
                Spawn(at, facing, null, true);
        }

        // Nova 6 crawlers on their way (the bot not made yet): under the crawlers' own cap
        private static int _novaInFlight;

        // A Nova 6 crawler (ZombiesNova): out of a broken ceiling near the players, down the wall or dropping from the hole
        private static bool SpawnNova()
        {
            var players = ZombiesTeam.List().Where(p => p != null && p.HealthController.IsAlive).ToList();
            ZombiesNova.Drop drop = ZombiesNova.Pick(players);
            if (drop == null)
                return false;
            ZombiesDebug.Log($"crawler spawn: {(drop.Wall ? "down the wall" : "out of the ceiling")} from {drop.From} to {drop.Floor}");
            Spawn(drop.Floor, drop.Facing, null, false, drop);
            return true;
        }

        // A crawler held at its floor spot while it comes in (its model down the wall or out of the hole): no hunting,
        // tearing or slapping till it's down
        private static System.Collections.IEnumerator HoldForNova(BotOwner z, Vector3 spot, float seconds)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Rising.Add(z);
            for (float t = 0f; t < seconds; t += Time.deltaTime)
            {
                if (body == null || !body.HealthController.IsAlive)
                    break;
                if ((body.Transform.position - spot).sqrMagnitude > 0.04f)
                    body.Teleport(spot, false);
                yield return null;
            }
            Rising.Remove(z);
        }

        private static void SpawnOne()
        {
            var players = ZombiesTeam.List().Where(p => p != null && p.HealthController.IsAlive).ToList();
            var open = _spawners.Where(s => ZombiesZones.IsOpen(SpawnZone(s.position))).ToList();
            if (players.Count == 0 || open.Count == 0)
                return;
            // The original's active zones (user, 2026-12-12: "a player running across the map then waiting for zombies
            // for ages and then going back to find barriers all ripped off with no zombies to account for it"): only the
            // spawns of the zones players are in and the open zones touching them; none there: the old rule below
            HashSet<int> active = ZombiesZones.Active(players.Select(p => p.Transform.position));
            if (active.Count > 0)
            {
                var inPlay = open.Where(s => active.Contains(SpawnZone(s.position))).ToList();
                if (inPlay.Count > 0)
                    open = inPlay;
            }
            // No zones on the map: only spawns whose way in leads to a player on foot (a window into a room still shut
            // behind a door or debris doesn't feed yet); none at all (a navmesh gap) and every open one is used
            // Near the players first (user, 2026-12-08: zombies left behind in the rooms players ran from have to catch
            // up): only the open spawns within SpawnerRange of a player, when there are any
            var close = open.Where(s => players.Any(p => Vector3.Distance(p.Transform.position, s.position) < SpawnerRange)).ToList();
            if (close.Count > 0)
                open = close;
            // With zones: a spawn in a zone next to the players' only feeds while its zombies can walk to a player (user,
            // 2026-12-13: "i was in the closed off dressing room - door to stage was closed but zombies were still
            // spawning on stage despite there being no direct way to me"); the players' own zones always do
            var own = new HashSet<int>(players.Select(p => ZombiesZones.ZoneAt(p.Transform.position)));
            var leading = open.Where(s => ZombiesZones.Any && own.Contains(SpawnZone(s.position)) || Leads(s.position, players, ZombiesZones.Any)).ToList();
            if (leading.Count > 0)
                open = leading;
            // A spawn whose zombie appears in the open (no rise, no barricade to come in by) is only used out of every
            // player's sight: BO3 hides those spots, but a ported one can sit in plain view (Kino's VIP spawn next to Mule
            // Kick, user 2026-12-08: "zombies teleport in the corner"). All of them seen: the others only
            var hidden = open.Where(s => !PopsInView(s.position, players)).ToList();
            if (hidden.Count > 0)
                open = hidden;
            // Shared out between the players: each in turn gets one
            Player who = players[_playerTurn++ % players.Count];
            // Spread over the windows (the original: every open barricade gets worked, solo too): the open window with the fewest
            // zombies on their way to it (ties: the one nearest the player whose turn it is), then one of its own spawns.
            // Spawns that feed no window (inside ones) count as a "window" of their own.
            // The inside spawns' count is their zombies of the last InsideFresh seconds (it was always 0, so they won every
            // tie: user, 2026-12-13, "in the theatre the majority of zombies seem to come from the middle area rather than
            // equally from surrounding barriers", and the two stage-front barriers never used). Ties: any of them, not the
            // nearest (the nearest window took every tie).
            int inside = HeadedInside();
            var byWindow = open.GroupBy(s => WayIn(s.position, FeedReach)).ToList();
            var pick = byWindow
                .OrderBy(g => g.Key == null ? inside : HeadedTo(g.Key))
                .ThenBy(g => UnityEngine.Random.value)
                .First();
            // The exfil swarm floods the hold area: the ways in nearest it take them (the two nearest, in turn), not a
            // spread over every window (user, 2026-11-10)
            Vector3? hold = ZombiesExfil.Swarming ? ZombiesExfil.HoldCentre : null;
            if (hold.HasValue)
            {
                var near = byWindow.Where(g => g.Key != null).OrderBy(g => Vector3.Distance(g.Key.transform.position, hold.Value)).Take(2).ToList();
                if (near.Count > 0)
                    pick = near.OrderBy(g => HeadedTo(g.Key)).First();
            }
            var spots = pick.OrderBy(s => Vector3.Distance(s.position, who.Transform.position)).Take(3).ToList();
            var at = spots[UnityEngine.Random.Range(0, spots.Count)];
            ZombiesDebug.Log($"spawn: barricade {(pick.Key != null ? pick.Key.Entry.ToString() : "none")} ({(pick.Key != null ? HeadedTo(pick.Key) : inside)} already on their way, {byWindow.Count} ways in open)");
            Spawn(at.position, at.rotation, pick.Key, fromInside: pick.Key == null);
        }

        // How many zombies alive outside are headed for this barricade (not climbed in yet)
        // (spawns asked for and not here yet count too: on a Fika headless a bot takes seconds to come, and every
        // request in between had picked the same barricade)
        private static int HeadedTo(ZombiesBarricade b) => Feeds.Count(kv => kv.Value == b && kv.Key != null && !ClimbedIn.Contains(kv.Key) && Alive.ContainsKey(kv.Key))
            + (b != null && PendingTo.TryGetValue(b, out int n) ? n : 0);

        // Spawns asked for and not here yet, by the barricade they'll feed
        private static readonly Dictionary<ZombiesBarricade, int> PendingTo = new Dictionary<ZombiesBarricade, int>();

        // Zombies from inside spawns (no barricade), counted for the spread like a window's queue while they're new:
        // about the time a window's zombie takes to walk up and climb in
        private const float InsideFresh = 15f;
        private static readonly HashSet<BotOwner> FromInside = new HashSet<BotOwner>();
        private static int _pendingInside;

        private static int HeadedInside()
        {
            float now = Time.time;
            FromInside.RemoveWhere(z => z == null || !Alive.ContainsKey(z) || !SpawnedAt.TryGetValue(z, out float t) || now - t > InsideFresh);
            return FromInside.Count + _pendingInside;
        }

        // Its place in the queue outside its barricade: the first three side by side at the boards, the rest in rows
        // behind them; the queue moves up as zombies climb in
        private static Vector3 QueueSpot(BotOwner z, ZombiesBarricade b)
        {
            var queue = Feeds.Where(kv => kv.Value == b && kv.Key != null && !ClimbedIn.Contains(kv.Key) && Alive.ContainsKey(kv.Key))
                .Select(kv => kv.Key).OrderBy(o => o.Id).ToList();
            int k = Mathf.Max(0, queue.IndexOf(z));
            float side = (k % 3 - 1) * 0.65f, back = 0.8f + (k / 3) * 0.9f;
            // A spot in the queue is only one a zombie can stand on and walk to from the window's own outside spot
            // (user's log, 2026-11-13: the upstairs window #8's back rows were off its ledge, in mid-air, so "no path",
            // and those zombies walked straight at a spot over the yard and stood under it for good). Off the ledge:
            // pulled in towards the window row by row; nothing fits: the window's outside spot itself
            Vector3 front = OutsidePoint(b);
            for (float b2 = back; b2 >= 0.8f - 0.01f; b2 -= 0.9f)
                foreach (float s2 in side == 0f ? new[] { 0f } : new[] { side, 0f })
                {
                    Vector3 spot = OutsideGround(b, b.transform.position + b.transform.forward * b2 + b.transform.right * s2);
                    if (QueueSpotOk(front, spot, out Vector3 onMesh))
                        return onMesh;
                }
            return front;
        }

        private static bool QueueSpotOk(Vector3 front, Vector3 spot, out Vector3 onMesh)
        {
            onMesh = spot;
            if (!UnityEngine.AI.NavMesh.SamplePosition(spot, out UnityEngine.AI.NavMeshHit hit, 0.6f, UnityEngine.AI.NavMesh.AllAreas)
                || Mathf.Abs(hit.position.y - front.y) > 1.2f)
                return false;
            if (!UnityEngine.AI.NavMesh.SamplePosition(front, out UnityEngine.AI.NavMeshHit f, 1f, UnityEngine.AI.NavMesh.AllAreas))
                return true; // the window's own spot is off the navmesh too: nothing to check against
            onMesh = hit.position;
            return !UnityEngine.AI.NavMesh.Raycast(f.position, hit.position, out _, UnityEngine.AI.NavMesh.AllAreas);
        }

        // ---------- Which window a spawn feeds ----------

        // The barricade a zombie from this spawn goes in by: the nearest within reach whose outside faces the spawn,
        // at about the spawn's own height (a yard's spawn never takes the window a floor up)
        private const float FeedHeight = 2.5f;

        // A barricade higher or lower than FeedHeight still takes a spawn whose zombies can walk to its outside (a ramp
        // up to an upstairs window: zm_stronghold #8, 2026-11-08); worked out once per spawn and barricade
        private static readonly Dictionary<(Vector3, int), bool?> FeedRoute = new Dictionary<(Vector3, int), bool?>();
        private static readonly Dictionary<(Vector3, int), float> FeedRecheck = new Dictionary<(Vector3, int), float>();

        // A spawn that pops a zombie into the open (appears without rising and has no barricade) while a player is close or
        // has a line of sight to it (chest height both ends)
        private const float PopNear = 8f, PopSight = 60f;

        private static bool PopsInView(Vector3 spawn, List<Player> players)
        {
            if (!AppearSpawns.Contains(spawn) || WayIn(spawn, FeedReach) != null)
                return false;
            foreach (Player p in players)
            {
                float d = Vector3.Distance(p.Transform.position, spawn);
                if (d < PopNear || (d < PopSight && Sees(p.Transform.position, spawn)))
                    return true;
            }
            return false;
        }

        // A spawn's way in: none for an inside spawn (it hunts at once), else the barricade facing it
        private static ZombiesBarricade WayIn(Vector3 spawn, float reach) => InsideSpawns.Contains(spawn) ? null : FeedFor(spawn, reach);

        // The nearest barricade facing the spawn, unless the navmesh shows its outside can't be walked to from the spawn
        // (Kino 2026-12-11: the crem room 1 spawn took the foyer window 7 m off in a walled-off pocket and stood there,
        // past its own crem window 8 m off). None facing: the nearest one its zombies can walk to the outside of, even
        // with the spawn behind its line (Kino's alley spawn beside barricade_alleyway2 hunted at once, never using it).
        private static ZombiesBarricade FeedFor(Vector3 spawn, float reach) =>
            ZombiesBarricade.Nearest(spawn, reach, b => Vector3.Distance(b.transform.position, spawn) <= reach
                                                       && Vector3.Dot(spawn - b.transform.position, b.transform.forward) > 0f
                                                       && (Mathf.Abs(spawn.y - b.transform.position.y) <= FeedHeight ? Route(spawn, b) != false : WalksTo(spawn, b)))
            ?? ZombiesBarricade.Nearest(spawn, reach, b => Vector3.Distance(b.transform.position, spawn) <= reach && WalksTo(spawn, b));

        private static bool WalksTo(Vector3 spawn, ZombiesBarricade b) => Route(spawn, b) == true;

        // Can a zombie from the spawn walk to 1.2 m outside the barricade? null when either end is off the navmesh (no
        // say either way); worked out once per spawn and barricade, a "can't walk" again every 20 s
        private static bool? Route(Vector3 spawn, ZombiesBarricade b)
        {
            var key = (spawn, b.GetInstanceID());
            if (FeedRoute.TryGetValue(key, out bool? ok) && (ok != false || Time.time < FeedRecheck[key]))
                return ok;
            bool? was = FeedRoute.TryGetValue(key, out bool? w) ? w : (bool?)true;
            Vector3 outside = b.transform.position + b.transform.forward * 1.2f;
            ok = UnityEngine.AI.NavMesh.SamplePosition(spawn, out _, 3f, UnityEngine.AI.NavMesh.AllAreas)
                 && UnityEngine.AI.NavMesh.SamplePosition(outside, out _, 2f, UnityEngine.AI.NavMesh.AllAreas)
                ? Reaches(spawn, outside) : (bool?)null;
            FeedRoute[key] = ok;
            FeedRecheck[key] = Time.time + 20f; // a "can't walk" is looked at again: a door shut at the start may have cut it
            if (ok != was)
                ZombiesDebug.Log($"spawn at {spawn} {(ok == null ? "has no navmesh to judge" : ok == true ? "walks" : "can't walk")} to barricade {b.Entry} ({Vector3.Distance(spawn, b.transform.position):0.0} m, {b.transform.position.y - spawn.y:+0.0;-0.0} m up/down)");
            return ok;
        }

        private static readonly Dictionary<Vector3, (bool ok, float until)> SpawnLeads = new Dictionary<Vector3, (bool, float)>();

        // A spawn leads to a player: from just inside its window (or the spawn itself, with none), a walkable route on
        // the navmesh as it stands now (shut doors and debris cut out of it) to any player. Checked every 3 s at most.
        // A map with zones is gated by them instead, except a spawn in a zone next to the players' (neighbour).
        private static bool Leads(Vector3 spawn, List<Player> players, bool neighbour = false)
        {
            if (ZombiesZones.Any && !neighbour)
                return true;
            if (SpawnLeads.TryGetValue(spawn, out var known) && Time.time < known.until)
                return known.ok;
            ZombiesBarricade feeds = WayIn(spawn, FeedReach);
            Vector3 from = feeds != null ? feeds.transform.position - feeds.transform.forward * 1.5f : spawn;
            // On foot: not over a ledge (they're shortcuts down for zombies already in, not a way in)
            bool ok = players.Any(p => Reaches(from, p.Transform.position, noLedges: true));
            if (!SpawnLeads.TryGetValue(spawn, out var before) || before.ok != ok)
                ZombiesDebug.Log($"spawn at {spawn} {(ok ? "leads to a player" : "doesn't lead to any player yet")} (way in: {(feeds != null ? "barricade " + feeds.Entry : "none")})");
            SpawnLeads[spawn] = (ok, Time.time + 3f);
            return ok;
        }

        // A zombie spawn's zone: the zone it's in; outside every zone (a yard), the zone of the barricade it feeds (the
        // nearest within 15 m whose outside faces it, by the room just inside that barricade)
        private static readonly Dictionary<Vector3, int> SpawnZones = new Dictionary<Vector3, int>();

        private static int SpawnZone(Vector3 spawn)
        {
            if (SpawnZones.TryGetValue(spawn, out int known))
                return known;
            int zone = ZombiesZones.ZoneAt(spawn);
            if (zone == 0)
            {
                ZombiesBarricade feeds = WayIn(spawn, 15f);
                if (feeds != null)
                    zone = feeds.Zone > 0 ? feeds.Zone : ZombiesZones.ZoneAt(feeds.transform.position - feeds.transform.forward * 1.5f);
            }
            SpawnZones[spawn] = zone;
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: zombie spawn at {spawn} is zone {(zone == 0 ? (ZombiesZones.Any ? "none (never spawns)" : "none (no zones: always on)") : zone.ToString())}");
            return zone;
        }

        private static BotZone _zone;

        // The navmesh point nearest a spawn marker (within 1.5 m), else the marker itself
        private static Vector3 StandSpot(Vector3 marker) =>
            UnityEngine.AI.NavMesh.SamplePosition(marker + Vector3.up * 0.3f, out UnityEngine.AI.NavMeshHit hit, 1.5f, UnityEngine.AI.NavMesh.AllAreas)
                ? hit.position : marker;

        // A new zombie carried far above its spawn in its first seconds (the game's rescue for a body inside geometry
        // puts it on the highest surface over it) goes back to its spawn
        private const float KeepDownSeconds = 6f, KeepDownRise = 3f;

        private static System.Collections.IEnumerator KeepDown(BotOwner z, Vector3 spot)
        {
            float until = Time.time + KeepDownSeconds;
            bool told = false;
            while (Time.time < until)
            {
                yield return null;
                Player body = z?.GetPlayer;
                if (body == null || !body.HealthController.IsAlive)
                    yield break;
                if (body.Transform.position.y - spot.y > KeepDownRise)
                {
                    if (!told)
                        ZombiesPlugin.Log.LogInfo($"Zombies rounds: a new zombie was lifted from {spot} to {body.Transform.position}: put back");
                    told = true;
                    body.Teleport(spot, false);
                }
            }
        }

        private static async void Spawn(Vector3 position, Quaternion rotation, ZombiesBarricade target, bool dog = false, ZombiesNova.Drop nova = null, bool fromInside = false)
        {
            // On the way until the bot is really here (EFT's spawn calls back later): counted against the round's
            // total and its barricade till then, or 30 s at most (a spawn EFT never finishes)
            _inFlight++;
            if (nova != null)
                _novaInFlight++;
            if (target != null)
                PendingTo[target] = (PendingTo.TryGetValue(target, out int had) ? had : 0) + 1;
            if (fromInside)
                _pendingInside++;
            bool released = false;
            void Release()
            {
                if (released)
                    return;
                released = true;
                _inFlight = Mathf.Max(0, _inFlight - 1);
                if (nova != null)
                    _novaInFlight = Mathf.Max(0, _novaInFlight - 1);
                if (target != null && PendingTo.TryGetValue(target, out int n))
                    PendingTo[target] = Mathf.Max(0, n - 1);
                if (fromInside)
                    _pendingInside = Mathf.Max(0, _pendingInside - 1);
            }
            bool asked = false;
            try
            {
                BotsController bots = Singleton<IBotGame>.Instance.BotsController;
                BotSpawner spawner = bots.BotSpawner;
                // Found once (a scene search on every spawn cost ~40 ms each: a hitch per zombie)
                if (_zone == null)
                    _zone = UnityEngine.Object.FindObjectsOfType<BotZone>().FirstOrDefault();
                BotZone zone = _zone;
                if (zone == null)
                {
                    ZombiesPlugin.Log.LogWarning("Zombies rounds: the map has no bot zone to spawn in");
                    return;
                }
                if (!Enum.TryParse(ZombieType.Value, true, out WildSpawnType role))
                    role = WildSpawnType.infectedAssault;
                // EFT's zombie profiles run low over a round and it hands back one it has already used: it drops that
                // spawn without a word ("generate profile with same id" in its own error log) and the round sat 30 s
                // waiting for a zombie that never came, again and again (user, 2026-11-10: round 4's long wait for the
                // last zombie). Another profile is tried at once, EFT is asked for more, and a spawn with none is
                // let go straight away
                BotCreationData data = null;
                for (int tries = 0; tries < 6; tries++)
                {
                    data = await BotCreationData.Create(new GetProfileDataParams(EPlayerSide.Savage, role, BotDifficulty.normal, 0f), spawner._botCreator, 1, spawner);
                    if (data?.Profiles != null && data.Profiles.Any(pr => pr != null))
                        break;
                    if (tries == 0)
                        TopUpProfiles(10);
                    data = null;
                    await System.Threading.Tasks.Task.Delay(150);
                }
                if (data == null)
                {
                    ZombiesPlugin.Log.LogWarning("Zombies rounds: EFT had no unused zombie profile after 6 tries: this spawn is let go (the next one tries again)");
                    return;
                }
                // Stood on the navmesh, not the raw marker: a ported BO3 riser spot can sit under a prop or in the floor,
                // and the game lifted a body stuck in geometry onto the first surface from above (Kino, 2026-12-08: the
                // theatre's risers ended on its roof at y 23.77, stuck there)
                Vector3 stand = StandSpot(position);
                var point = new SpawnPoint
                {
                    Id = Guid.NewGuid().ToString(), Name = "zm_spawn", Position = stand, Rotation = rotation,
                    Sides = EPlayerSideMask.All, Categories = ESpawnCategoryMask.All, BotZone = zone, DelayToCanSpawnSec = 0f,
                };
                ZombiesOnlyOurs.Expect(data);
                spawner.SpawnBotsInZoneOnPositions(new List<ISpawnPoint> { point }, zone, data, owner =>
                {
                    Release();
                    ZombiesOnlyOurs.Done(data);
                    ZombiesOnlyOurs.Mark(owner);
                    Alive[owner] = -1f;
                    SpawnedAt[owner] = Time.time;
                    if (ZombiesExfil.Swarming)
                        SwarmSpawned.Add(owner);
                    Pace[owner] = dog ? 1.4f : nova != null ? ZombiesNova.PaceFor(Quick(Round)) : PickPace();
                    // No weapon in sight from the first frame (the original's zombies are empty-handed)
                    HideWeapons(owner);
                    // It walks through the map's player clips (also done at its first move; this covers every controller type)
                    ZombiesPlayerClips.ForZombie(owner.GetPlayer);
                    // A hellhound: in among the players already (no barricade, no rise), its own health, drawn as a dog
                    if (dog)
                    {
                        ClimbedIn.Add(owner);
                        ZombiesDogs.MadeOnHost(owner.GetPlayer);
                        ZombiesPlugin.Instance.StartCoroutine(KeepDown(owner, stand));
                        _spawnedThisRound++;
                        ZombiesDebug.Log($"hellhound spawned at {position} ({Alive.Count} alive, {_spawnedThisRound}/{_toSpawn})");
                        return;
                    }
                    // A Nova 6 crawler: in among the players already (out of the ceiling), held while it comes in
                    if (nova != null)
                    {
                        ClimbedIn.Add(owner);
                        ZombiesNova.MadeOnHost(owner.GetPlayer, nova);
                        ZombiesPlugin.Instance.StartCoroutine(HoldForNova(owner, stand, nova.Seconds));
                        ZombiesPlugin.Instance.StartCoroutine(KeepDown(owner, stand));
                        _spawnedThisRound++;
                        ZombiesDebug.Log($"crawler spawned at {stand} ({Alive.Count} alive, {_spawnedThisRound}/{_toSpawn})");
                        return;
                    }
                    // Its way in: the barricade facing its spawn (outside it), or none (it spawned inside: hunts at once)
                    ZombiesBarricade feeds = WayIn(position, FeedReach);
                    if (feeds != null)
                        Feeds[owner] = feeds;
                    else
                    {
                        ClimbedIn.Add(owner);
                        FromInside.Add(owner);
                    }
                    ZombiesDebug.Log($"zombie's way in: {(feeds != null ? $"barricade {feeds.Entry} at {feeds.transform.position} ({Vector3.Distance(feeds.transform.position, position):0.0} m)" : "none within " + FeedReach + " m, hunts at once")}");
                    // An "appears" spawn is a hidden spot the zombie walks out of: no rise out of the ground
                    if (!AppearSpawns.Contains(position))
                        ZombiesPlugin.Instance.StartCoroutine(Rise(owner, stand));
                    ZombiesPlugin.Instance.StartCoroutine(KeepDown(owner, stand));
                    _spawnedThisRound++;
                    ZombiesDebug.Log($"zombie spawned at {position} ({Alive.Count} alive, {_spawnedThisRound}/{_toSpawn})");
                });
                asked = true;
                ZombiesPlugin.Instance.StartCoroutine(ReleaseLater(30f, Release));
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogError($"Zombies rounds: spawn failed: {e.Message}");
            }
            finally
            {
                if (!asked)
                    Release();
            }
        }

        // Asks EFT's bot profile store to keep this many more zombie profiles ready (fetched from the server)
        private static void TopUpProfiles(int count)
        {
            try
            {
                if (!Enum.TryParse(ZombieType.Value, true, out WildSpawnType role))
                    role = WildSpawnType.infectedAssault;
                if (Singleton<IBotGame>.Instantiated && Singleton<IBotGame>.Instance.BotsController?.BotSpawner?._botCreator is BotCreatorClient creator)
                {
                    creator.AddToTargetBackup(BotDifficulty.normal, role, count);
                    ZombiesDebug.Log($"spawn: asked EFT to keep {count} more zombie profiles ready");
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies rounds: zombie profile top-up skipped: {e.Message}");
            }
        }

        private static System.Collections.IEnumerator ReleaseLater(float seconds, Action release)
        {
            yield return new WaitForSeconds(seconds);
            release();
        }

        // ---------- The zombies alive ----------

        private static List<Player> _players = new List<Player>();
        private static readonly List<BotOwner> HuntQueue = new List<BotOwner>();
        private static readonly Dictionary<BotOwner, float> NextHunt = new Dictionary<BotOwner, float>();
        private static int _huntAt;
        private const int HuntsPerFrame = 3;
        private const float HuntEvery = 0.15f;

        // The zombies in with the players, a few each frame, round robin
        private static void HuntSome()
        {
            if (HuntQueue.Count == 0 || _players.Count == 0)
                return;
            int done = 0;
            for (int tries = 0; tries < HuntQueue.Count && done < HuntsPerFrame; tries++)
            {
                _huntAt = (_huntAt + 1) % HuntQueue.Count;
                BotOwner z = HuntQueue[_huntAt];
                if (z == null || !Alive.ContainsKey(z) || !ClimbedIn.Contains(z) || Rising.Contains(z) || Busy.Contains(z) || ZombiesShock.Stopped(z))
                    continue;
                if (NextHunt.TryGetValue(z, out float next) && Time.time < next)
                    continue;
                Player body = z.GetPlayer;
                if (body == null || !body.HealthController.IsAlive)
                    continue;
                NextHunt[z] = Time.time + HuntEvery;
                Hunt(z, _players);
                done++;
            }
        }

        // Kept and filled again each check, not made new: CheckZombies runs twice a second and its LINQ, lists and
        // closures were a large part of the match's garbage (EFT holds the collector off in a raid, 2026-12-16)
        private static readonly List<BotOwner> CheckList = new List<BotOwner>();
        private static readonly List<Vector3> PlayerSpots = new List<Vector3>();
        private static HashSet<int> _activeZones;

        private static void CheckZombies()
        {
            List<Player> players = _players;
            players.Clear();
            foreach (Player p in ZombiesTeam.List())
                if (p != null && p.HealthController.IsAlive)
                    players.Add(p);
            // The zones in play, once per check (LeftBehindFor worked them out again for every zombie)
            _activeZones = null;
            if (ZombiesZones.Any && players.Count > 0)
            {
                PlayerSpots.Clear();
                foreach (Player p in players)
                    PlayerSpots.Add(p.Transform.position);
                _activeZones = ZombiesZones.Active(PlayerSpots);
            }
            HuntQueue.Clear();
            foreach (BotOwner q in Alive.Keys)
                if (ClimbedIn.Contains(q))
                    HuntQueue.Add(q);
            CheckList.Clear();
            CheckList.AddRange(Alive.Keys);
            ZombiesProfile.Probe("Rounds check: lists");
            foreach (BotOwner z in CheckList)
            {
                // Dead only by its health (a bot just spawned isn't active yet: that isn't dead). Gone from the world counts too
                Player body = z == null ? null : z.GetPlayer;
                if (z == null || body == null || body.HealthController != null && !body.HealthController.IsAlive)
                {
                    Alive.Remove(z);
                    NextTear.Remove(z);
                    ClimbedIn.Remove(z);
                    NextHunt.Remove(z);
                    Speed.Remove(z);
                    LockedOn.Remove(z);
                    Gathering.Remove(z);
                    LastKind.Remove(z);
                    StoodInReach.Remove(z);
                    LeftSince.Remove(z);
                    ZombiesTrails.Forget(z);
                    continue;
                }
                Vector3 at = z.Position;
                MeasureSpeed(z, at);
                CapSpeed(z, body);
                float nearest = players.Count == 0 ? 0f : float.MaxValue;
                foreach (Player p in players)
                    nearest = Mathf.Min(nearest, Vector3.Distance(p.Transform.position, at));
                ZombiesProfile.Probe("Rounds check: speed");
                // Far from everyone for a while: gone, and back in the count to come again near someone
                if (nearest > FarDistance)
                {
                    if (Alive[z] < 0f)
                        Alive[z] = Time.time;
                    else if (Time.time - Alive[z] > FarSeconds)
                    {
                        Despawn(z);
                        Alive.Remove(z);
                        _spawnedThisRound--;
                        ZombiesDebug.Log("zombie despawned (far), back in the count");
                        continue;
                    }
                }
                else
                    Alive[z] = -1f;
                // Never got in (user, 2026-11-10: a round stuck on a zombie nobody could find): still outside its
                // barricade this long after spawning, and not mid-climb or rising: gone, back in the count to come
                // again at a way in near the players
                if (!ClimbedIn.Contains(z) && !Busy.Contains(z) && !Rising.Contains(z)
                    && SpawnedAt.TryGetValue(z, out float born) && Time.time - born > (OutsideMost?.Value ?? 75f))
                {
                    AiLog($"[ai] zombie still outside {Time.time - born:0} s after spawning (at {at}, {nearest:0} m from the nearest player): back in the count to come again");
                    Despawn(z);
                    Alive.Remove(z);
                    SpawnedAt.Remove(z);
                    OutsideWalks.Remove(z);
                    _spawnedThisRound--;
                    continue;
                }
                // Left behind (user, 2026-12-08: players sprint from room to room and the zombies in the rooms they left
                // never catch up): no player within LeftBehindDistance, none in its zone and none sees it, for LeftBehind
                // seconds: gone, back in the count to spawn again at a way in near the players (BO3 cleans up its far
                // zombies the same way). Not mid-climb, rising, shocked or gathered at the stage for the teleporter
                bool leftBehind = LeftBehindFor(z, at, nearest, players);
                ZombiesProfile.Probe("Rounds check: left behind");
                if (leftBehind)
                {
                    AiLog($"[ai] zombie left behind at {at} (zone {ZombiesZones.ZoneAt(at)}, {nearest:0} m from the nearest player, unseen): back in the count to come again near the players");
                    Despawn(z);
                    Alive.Remove(z);
                    SpawnedAt.Remove(z);
                    OutsideWalks.Remove(z);
                    LeftSince.Remove(z);
                    _spawnedThisRound--;
                    continue;
                }
                HideWeapons(z);
                ZombiesProfile.Probe("Rounds check: hide weapons");
                ZombiesBlockers.Ignore(body);
                // Busy far longer than any scripted move takes: that move died half way (it would stand there all round)
                if (Busy.Contains(z) && Busy.For(z) > BusyMost && !ZombiesShock.Stopped(z))
                {
                    AiLog($"[ai] zombie at {at} busy {Busy.For(z):0} s (its scripted move never finished): freed, hunting again");
                    Busy.Remove(z);
                    LastGoal.Remove(z);
                    Progress.Remove(z);
                }
                // Shocked (the Wunderwaffe): no new walk, route, climb or swing while the lightning holds it. Its busy
                // flag alone isn't enough: a walk that ends clears it
                if (Rising.Contains(z) || Busy.Contains(z) || ZombiesShock.Stopped(z))
                    continue;
                ZombiesProfile.Probe("Rounds check: busy");
                TryBarricade(z);
                ZombiesProfile.Probe("Rounds check: barricade");
                // In with the players: HuntSome looks at it (a few a frame); outside: here, every 0.5 s
                if (!ClimbedIn.Contains(z) || ZombiesTrails.On?.Value == false)
                    Hunt(z, players);
                ZombiesProfile.Probe("Rounds check: hunt outside");
                // Held still on purpose (the game over, a pause): not stuck. The game over's held zombies were all
                // "stuck" and sent back (42 of the 69 stuck lines in the logs)
                if (ZombiesGameOver.Active || ZombiesGameOver.Falling || ZombiesPause.Paused)
                {
                    Progress[z] = (at, Time.time);
                    continue;
                }
                bool stuck = Stuck(z, at, nearest);
                ZombiesProfile.Probe("Rounds check: stuck");
                if (stuck)
                    continue;
            }
        }

        // ---------- Stuck zombies ----------

        // Not getting anywhere for a while (no path through the yard, caught on a corner): outside, it's walked to its
        // barricade along a straight line; inside, it goes back in the count and comes again. Each case logged.
        // Inside, a zombie shuffling against a corner moves a little all the time: 1 m (not 0.5) counts as getting nowhere
        private const float StuckSeconds = 6f, StuckInsideSeconds = 12f, StuckMove = 0.5f, StuckMoveInside = 1f;
        // Inside, before it's sent back: at 4 s and again at 8 s it walks itself along Unity's route to its player
        // for a few metres (off the corner or prop its bot is caught on)
        private static readonly float[] UnstickAt = { 4f, 8f };
        private static readonly Dictionary<BotOwner, (Vector3 at, float since)> Progress = new Dictionary<BotOwner, (Vector3, float)>();
        private static readonly Dictionary<BotOwner, int> Unsticks = new Dictionary<BotOwner, int>();
        // Where its first walk free started. The walk moves it more than 1 m, which used to start its count again, and its
        // route led it straight back: one zombie got "try 1" 12 times at one spot in the theatre and held up the round
        // (user's B1 log, 2026-12-17). Its tries now count on until it is StuckSpotLeft m away from that spot; both
        // walks done and stuck again: back in the count at once
        private static readonly Dictionary<BotOwner, Vector3> StuckSpots = new Dictionary<BotOwner, Vector3>();
        private const float StuckSpotLeft = 4f;
        // Zombies outside already walked straight to their barricade once (stuck again: rerouted or back in the count)
        private static readonly HashSet<BotOwner> OutsideWalks = new HashSet<BotOwner>();

        // The "[ai]" lines (stuck, left behind, rerouted, freed) only with "Log the zombies" on (off in release builds):
        // about 100 lines a match in players' logs otherwise (user's B1 release log, 2026-12-17)
        private static void AiLog(string text)
        {
            if (ZombiesTrace.WatchZombies?.Value == true)
                ZombiesPlugin.Log.LogInfo(text);
        }

        private static bool Stuck(BotOwner z, Vector3 at, float nearestPlayer)
        {
            float now = Time.time;
            float radius = ClimbedIn.Contains(z) ? StuckMoveInside : StuckMove;
            // Webbed: slow on purpose, not stuck (its count starts again once the web's gone). Turned: waiting for another
            // zombie to come in, never walked to a player or taken off the map
            if (!Progress.TryGetValue(z, out var p) || Vector3.Distance(p.at, at) > radius || ZombiesWidow.Webbed(z) || ZombiesAltAmmo.IsTurned(z) || GatheredNear(z, at))
            {
                Progress[z] = (at, now);
                if (!StuckSpots.TryGetValue(z, out Vector3 spot) || Vector3.Distance(spot, at) > StuckSpotLeft)
                {
                    Unsticks.Remove(z);
                    StuckSpots.Remove(z);
                }
                return false;
            }
            Feeds.TryGetValue(z, out ZombiesBarricade b);
            bool outside = !ClimbedIn.Contains(z);
            // Waiting its turn at the window, or at a player slapping: not stuck
            if (nearestPlayer < 2.5f || outside && b != null && (Vector3.Distance(at, b.transform.position) <= BarricadeReach + 1.5f || Vector3.Distance(at, QueueSpot(z, b)) <= 1.5f))
            {
                Progress[z] = (at, now);
                return false;
            }
            float still = now - p.since;
            if (outside && b != null && still > StuckSeconds)
            {
                Vector3 to = QueueSpot(z, b);
                // Over a drop from it (or under one), or already walked there once: no straight walk gets it in (user's log,
                // 2026-12-13: 17 "walked there" at (-20.7, 4.3, -22), 5.8 m over barricade 98 at the stage front, its
                // zombies stood there for good). Another barricade it can walk to; none: back in the count.
                if (Mathf.Abs(at.y - to.y) > 2f || OutsideWalks.Contains(z))
                {
                    OutsideWalks.Remove(z);
                    if (Reroute(z, at, $"stuck {still:0} s outside, {at.y - to.y:+0.0;-0.0} m from its barricade {b.Entry}"))
                        return true;
                    AiLog($"[ai] zombie stuck {still:0} s outside at {at} (zone {ZombiesZones.ZoneAt(at)}), no way to its barricade {b.Entry} or another: back in the count");
                    Progress.Remove(z);
                    Unsticks.Remove(z);
                    StuckSpots.Remove(z);
                    Despawn(z);
                    Alive.Remove(z);
                    _spawnedThisRound--;
                    return true;
                }
                OutsideWalks.Add(z);
                // Its own barricade (never another): a straight walk to its place in the queue there
                AiLog($"[ai] zombie stuck {still:0} s outside at {at} (zone {ZombiesZones.ZoneAt(at)}), {Vector3.Distance(at, to):0.0} m from its barricade {b.Entry}: walked there");
                Progress[z] = (at, now + 20f);
                ZombiesPlugin.Instance.StartCoroutine(Shamble(z, to));
                return true;
            }
            // Inside and near a player (in sight): never sent back, it walks at them instead (ChaseStraight)
            if (!outside && nearestPlayer < 5f)
            {
                Progress[z] = (at, now);
                return false;
            }
            int tries = Unsticks.TryGetValue(z, out int u) ? u : 0;
            // Both walks done and stuck again near the same spot: no third go
            bool spent = tries >= UnstickAt.Length && still > UnstickAt[0];
            if (!outside && still <= StuckInsideSeconds && !spent)
            {
                int done = tries;
                if (done < UnstickAt.Length && still > UnstickAt[done] && !Busy.Contains(z))
                {
                    Unsticks[z] = done + 1;
                    if (!StuckSpots.ContainsKey(z))
                        StuckSpots[z] = at;
                    Player to = NearestStanding(at);
                    if (to != null)
                    {
                        AiLog($"[ai] zombie stuck {still:0} s inside at {at}, {nearestPlayer:0.0} m from the nearest player: walks itself along the route (try {done + 1})");
                        ZombiesPlugin.Instance.StartCoroutine(UnstickWalk(z, to));
                        return true;
                    }
                }
                return false;
            }
            if (!outside && (still > StuckInsideSeconds || spent))
            {
                AiLog($"[ai] zombie stuck {still:0} s inside at {at} (zone {ZombiesZones.ZoneAt(at)}), {nearestPlayer:0.0} m from the nearest player{(spent ? ", after both walks" : "")}: back in the count");
                Progress.Remove(z);
                Unsticks.Remove(z);
                StuckSpots.Remove(z);
                Despawn(z);
                Alive.Remove(z);
                _spawnedThisRound--;
                return true;
            }
            return false;
        }

        // The point just outside a barricade, where a zombie stands to tear its boards
        private static Vector3 OutsidePoint(ZombiesBarricade b) => OutsideGround(b, b.transform.position + b.transform.forward * 0.8f);

        // A barricade set on a sill (a concrete barrier, a wall top) had its outside spot up in the air at the boards'
        // height: no navmesh there, and its zombies stopped short in the yard for good (barricade 1 under the three
        // containers, the user 2026-11-08: 23 "no path" lines, none got in). The spot is taken down to the walkable
        // ground in front, out to 2.2 m, ground well under the sill first (not the barrier's own top). Kept per
        // barricade (they never move in a match).
        private static readonly Dictionary<ZombiesBarricade, float> GroundDrop = new Dictionary<ZombiesBarricade, float>();
        private static readonly Dictionary<ZombiesBarricade, float> GroundOut = new Dictionary<ZombiesBarricade, float>();

        private static Vector3 OutsideGround(ZombiesBarricade b, Vector3 spot)
        {
            if (b == null)
                return spot;
            if (!GroundDrop.TryGetValue(b, out float drop))
            {
                drop = 0f;
                float extra = 0f, sill = b.transform.position.y;
                bool found = false;
                foreach (bool low in new[] { true, false })
                {
                    foreach (float d in new[] { 0.8f, 1.1f, 1.4f, 1.8f, 2.2f })
                    {
                        Vector3 p = b.transform.position + b.transform.forward * d;
                        if (!UnityEngine.AI.NavMesh.SamplePosition(p - Vector3.up * 1f, out UnityEngine.AI.NavMeshHit hit, 1.6f, UnityEngine.AI.NavMesh.AllAreas))
                            continue;
                        Vector3 flat = hit.position - p;
                        flat.y = 0f;
                        if (flat.magnitude > 0.7f || hit.position.y > sill + 0.3f || low && hit.position.y > sill - 0.4f)
                            continue;
                        drop = sill - hit.position.y;
                        extra = d - 0.8f;
                        found = true;
                        break;
                    }
                    if (found)
                        break;
                }
                GroundDrop[b] = drop;
                GroundOut[b] = extra;
                if (found && (drop > 0.3f || extra > 0.01f))
                    AiLog($"[ai] barricade at {b.transform.position}: its outside spot taken down {drop:0.00} m and {extra:0.0} m further out to the ground");
                else if (!found)
                    AiLog($"[ai] barricade at {b.transform.position}: no walkable ground found in front of it (outside spot left at the boards' height)");
            }
            return spot + b.transform.forward * GroundOut[b] - Vector3.up * drop;
        }

        // The zone a barricade feeds: the one set on it, else the room just inside it
        private static int BarricadeZone(ZombiesBarricade b) =>
            b.Zone > 0 ? b.Zone : ZombiesZones.ZoneAt(b.transform.position - b.transform.forward * 1.5f);

        private static readonly UnityEngine.AI.NavMeshPath ScratchPath = new UnityEngine.AI.NavMeshPath();

        // A walkable route on the navmesh from one place to another (both snapped to it)
        private static bool Reaches(Vector3 from, Vector3 to, bool noLedges = false)
        {
            if (!UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit a, 3f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.SamplePosition(to, out UnityEngine.AI.NavMeshHit b, 2f, UnityEngine.AI.NavMesh.AllAreas))
                return false;
            bool Whole() => UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, ScratchPath)
                            && ScratchPath.status == UnityEngine.AI.NavMeshPathStatus.PathComplete;
            return noLedges ? ZombiesNavLinks.WithoutLedges(Whole) : Whole();
        }

        private static readonly Dictionary<BotOwner, float> NextReroute = new Dictionary<BotOwner, float>();

        /// <summary>
        /// A zombie outside whose barricade it can't walk to (no route on the navmesh, as when a yard doesn't join one
        /// window): it takes the nearest other barricade in an open zone that it can reach, instead of standing at a
        /// dead end or being walked through a wall. Returns true when it switched. At most one check in 5 s per zombie.
        /// </summary>
        private static bool Reroute(BotOwner z, Vector3 at, string why)
        {
            if (ClimbedIn.Contains(z) || NextReroute.TryGetValue(z, out float next) && Time.time < next)
                return false;
            NextReroute[z] = Time.time + 5f;
            Feeds.TryGetValue(z, out ZombiesBarricade current);
            if (!Tried.TryGetValue(z, out HashSet<ZombiesBarricade> tried))
                Tried[z] = tried = new HashSet<ZombiesBarricade>();
            ZombiesBarricade better = ZombiesBarricade.Nearest(at, 150f,
                b => b != current && !tried.Contains(b) && ZombiesZones.IsOpen(BarricadeZone(b)) && Reaches(at, OutsidePoint(b)));
            if (better == null)
                return false;
            if (current != null)
                tried.Add(current);
            Feeds[z] = better;
            LastGoal.Remove(z);
            Progress.Remove(z);
            AiLog($"[ai] zombie at {at} (zone {ZombiesZones.ZoneAt(at)}): {why}; new barricade {better.Entry} at {better.transform.position} " +
                                      $"({(current != null ? "was " + current.Entry : "none before")}, {Vector3.Distance(at, better.transform.position):0} m)");
            return true;
        }

        private const float ChaseStraightWithin = 2.5f; // was 10: round 1 walkers hovered at you from 10 m
        private static readonly Dictionary<BotOwner, bool> LastPathComplete = new Dictionary<BotOwner, bool>();

        // Nothing solid between a zombie's chest and the player's
        // Nothing solid between a zombie and its player at chest or head height: its swing reaches them. Only a window lets
        // a zombie reach through (WindowSlap); through a wall it swung and hit (user, 2026-11-30: "zombies try reach the
        // player through the wall but that should only happen at barriers")
        private static bool NoWallBetween(Vector3 zombie, Vector3 player) =>
            ClearLine(zombie + Vector3.up * 1.2f, player + Vector3.up * 1.2f) || ClearLine(zombie + Vector3.up * 1.6f, player + Vector3.up * 1.6f);

        private static readonly RaycastHit[] WallHits = new RaycastHit[8];

        // The map between two points, any body (a player's, a zombie's) along it not counting
        private static bool ClearLine(Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 0.05f)
                return true;
            int n = Physics.RaycastNonAlloc(a, d / len, WallHits, len, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"), QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (WallHits[i].collider != null && WallHits[i].collider.GetComponentInParent<Player>() == null)
                    return false;
            return true;
        }

        private static bool LeftBehindFor(BotOwner z, Vector3 at, float nearest, List<Player> players)
        {
            float after = LeftBehind?.Value ?? 6f;
            // Its zone (outside: the zone of the barricade it's headed for) not active: no player in it or a zone touching
            // it, so it's out of play much closer than LeftBehindDistance (a window behind a wall, a room the players
            // ran from); it would only tear boards nobody sees (user, 2026-12-12)
            float far = LeftBehindDistance;
            int its = PlayZone(z, at);
            if (its != 0 && ZombiesZones.Any)
            {
                HashSet<int> active = _activeZones ?? ZombiesZones.Active(players.Select(p => p.Transform.position));
                if (active.Count > 0 && !active.Contains(its))
                    far = OutOfPlayDistance;
            }
            bool left = after > 0f && players.Count > 0 && nearest > far
                && !Busy.Contains(z) && !Rising.Contains(z) && !ZombiesShock.Stopped(z) && !Gathering.ContainsKey(z)
                && !(SpawnedAt.TryGetValue(z, out float born) && Time.time - born < LeftBehindAfterSpawn);
            if (left)
            {
                foreach (Player p in players)
                    if (its != 0 && ZombiesZones.ZoneNear(p.Transform.position) == its || Sees(p.Transform.position, at))
                    {
                        left = false;
                        break;
                    }
            }
            if (!left)
            {
                LeftSince.Remove(z);
                return false;
            }
            if (!LeftSince.TryGetValue(z, out float since))
            {
                LeftSince[z] = Time.time;
                return false;
            }
            return Time.time - since > after;
        }

        // The zone a zombie is in play for: in with the players, the zone it stands in; outside, the zone of the
        // barricade it's headed for (the room it will climb into)
        private static int PlayZone(BotOwner z, Vector3 at)
        {
            if (!ClimbedIn.Contains(z) && Feeds.TryGetValue(z, out ZombiesBarricade b) && b != null)
                return BarricadeZone(b);
            return ZombiesZones.ZoneNear(at);
        }

        private static bool Sees(Vector3 from, Vector3 to) =>
            !Physics.Linecast(from + Vector3.up * 1.2f, to + Vector3.up * 1.2f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"), QueryTriggerInteraction.Ignore);

        // The most a straight-walking zombie steps up or down in one go (a kerb, a stair): never onto a sandbag or fence
        private const float MaxStep = 0.45f;

        // The ground under a straight-walk step: the navmesh where it lies within a step of the feet, else the collider
        // straight below (cast from a step up, so a prop's top over the head is never taken), else the same height
        private static Vector3 OnGround(Vector3 next, float feetY)
        {
            var probe = new Vector3(next.x, feetY, next.z);
            if (UnityEngine.AI.NavMesh.SamplePosition(probe, out UnityEngine.AI.NavMeshHit onMesh, 0.6f, UnityEngine.AI.NavMesh.AllAreas)
                && Mathf.Abs(onMesh.position.y - feetY) <= MaxStep)
                return new Vector3(next.x, onMesh.position.y, next.z);
            if (Physics.Raycast(probe + Vector3.up * MaxStep, Vector3.down, out RaycastHit ground, MaxStep + 1.5f,
                    LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default"), QueryTriggerInteraction.Ignore))
                return new Vector3(next.x, ground.point.y, next.z);
            return probe;
        }

        // Up to 3 s straight at the player (following them), at the zombie's own pace, kept on the ground, never into a
        // wall (it stops when something is in the way); then the normal hunt again
        private static System.Collections.IEnumerator ChaseStraight(BotOwner z, Player target)
        {
            Player body = z?.GetPlayer;
            if (body == null || target == null)
                yield break;
            Busy.Add(z);
            // Its own walking speed (a round 1 walker creeps), from how fast it has really been going
            float speed = Mathf.Clamp(Speed.TryGetValue(z, out var sp) && sp.speed > 0.05f ? sp.speed : 0.5f, 0.25f, 3f);
            if (ZombiesCrawlers.Is(body))
                speed = CrawlPace;
            ZombiesDebug.Log($"zombie: last stretch straight at the player ({speed:0.00} m/s)");
            float until = Time.time + 3f, nextHold = 0f;
            while (body != null && body.HealthController.IsAlive && target != null && Time.time < until)
            {
                Vector3 at = body.Transform.position, goal = target.Transform.position;
                Vector3 flat = new Vector3(goal.x - at.x, 0f, goal.z - at.z);
                if (flat.magnitude <= SlapReach * 0.8f || ZombiesShock.Stopped(z))
                    break;
                if (Time.time >= nextHold)
                {
                    nextHold = Time.time + 0.25f;
                    Hold(z, 0.5f);
                }
                Vector3 step = flat.normalized * Mathf.Min(flat.magnitude, WebSpeed(z, speed) * Time.deltaTime);
                if (Physics.SphereCast(at + Vector3.up * 1f, 0.3f, step.normalized, out _, 0.45f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider"), QueryTriggerInteraction.Ignore))
                    break;
                Vector3 next = OnGround(at + step, at.y);
                body.Teleport(next, false);
                Face(z, goal + Vector3.up * 1.4f);
                yield return null;
            }
            Busy.Remove(z);
            LastGoal.Remove(z);
        }

        // ---------- Crawlers, walked by us (user, 2026-11-27: "crawlers are still erratic move too fast animation and sound wise") ----------
        // Measured in game: EFT walked a crawler's body at a steady 1.0 m/s in stops and starts (its own infected walk;
        // neither the pace, the state speed limit nor a lower MaxSpeed changed it), under a crawl made for 0.35 m/s. The
        // hunt now only gives a crawler its goal (CrawlTo); DriveCrawlers walks it there every frame along Unity's navmesh
        // route at the crawl clip's own pace, its bot held still the whole way (like the scripted walks).

        private sealed class CrawlWay
        {
            public Vector3 Goal, RoutedTo;
            public float Given, Stop, Routed = -10f, NextHold;
            // No navmesh route: a straight line
            public bool Straight;
            public readonly List<Vector3> Corners = new List<Vector3>();
            public int Leg;
            // A Turned zombie's run: whether it ran last frame, and where our step left it (its legs' own movement since)
            public bool Ran;
            public Vector3 LeftAt;
        }

        // The Turned zombie's legs: EFT's own run, or sprint, the way it goes. Its bot is stopped, so nothing else asks for
        // a move. Until 2026-12-01 it was only teleported along, held at speed 0, and glided (user)
        private static void RunLegs(Player body, Vector3 dir, bool sprint)
        {
            // As EFT's BotMover.TurnMove: the way to go, from the way the body faces
            Vector3 v = Quaternion.Euler(0f, 0f, body.Rotation.x) * new Vector2(dir.x, dir.z);
            body.ChangeSpeed(1f);
            body.EnableSprint(sprint);
            body.Move(new Vector2(v.x, v.y).normalized);
        }

        private static void StopLegs(CrawlWay w, Player body)
        {
            if (!w.Ran)
                return;
            w.Ran = false;
            body.EnableSprint(false);
            body.Move(Vector2.zero);
        }

        private static readonly Dictionary<BotOwner, CrawlWay> Crawls = new Dictionary<BotOwner, CrawlWay>();

        /// <summary>A crawler's ground speed (m/s): the crawl clip's own, so its arms and its body move together.</summary>
        private static float CrawlPace => ZombiesAnim.CrawlClipSpeed?.Value ?? 0.35f;

        private static void CrawlTo(BotOwner z, Vector3 goal, float stopWithin)
        {
            if (!Crawls.TryGetValue(z, out CrawlWay w))
                Crawls[z] = w = new CrawlWay();
            w.Goal = goal;
            w.Given = Time.time;
            w.Stop = stopWithin;
        }

        private static void DriveCrawlers()
        {
            if (Crawls.Count == 0)
                return;
            List<BotOwner> gone = null;
            foreach (KeyValuePair<BotOwner, CrawlWay> kv in Crawls)
            {
                BotOwner z = kv.Key;
                CrawlWay w = kv.Value;
                Player body = z?.GetPlayer;
                if (body == null || body.HealthController == null || !body.HealthController.IsAlive)
                {
                    (gone ??= new List<BotOwner>()).Add(z);
                    continue;
                }
                // A scripted move of its own (a window, a link, a swing), a shock or a daze: those move or hold it
                if (Busy.Contains(z) || ZombiesShock.Stopped(z))
                {
                    StopLegs(w, body);
                    continue;
                }
                bool turned = ZombiesAltAmmo.IsTurned(z);
                // Otherwise EFT never walks it, arrived or not (left alone at its window, EFT shoved it about at 1.2-1.8 m/s)
                if (Time.time >= w.NextHold)
                {
                    w.NextHold = Time.time + 0.25f;
                    if (turned)
                    {
                        // Only its route is stopped: a hold's speed of 0 would stop its legs too
                        HeldUntil.Remove(z);
                        z.Mover?.Stop();
                    }
                    else
                        Hold(z, 0.5f);
                }
                // No goal lately: it stays put
                if (Time.time - w.Given > 2f)
                {
                    StopLegs(w, body);
                    continue;
                }
                Vector3 at = body.Transform.position;
                Vector3 left = w.Goal - at;
                left.y = 0f;
                if (left.magnitude <= w.Stop)
                {
                    StopLegs(w, body);
                    continue;
                }
                if (Time.time - w.Routed > 1.5f || Vector3.Distance(w.RoutedTo, w.Goal) > 0.8f)
                    RouteCrawl(w, at);
                while (w.Leg < w.Corners.Count - 1 && FlatDistance(w.Corners[w.Leg], at) < 0.3f)
                    w.Leg++;
                Vector3 aim = w.Leg < w.Corners.Count ? w.Corners[w.Leg] : w.Goal;
                Vector3 flat = aim - at;
                flat.y = 0f;
                if (flat.magnitude < 0.05f)
                {
                    StopLegs(w, body);
                    continue;
                }
                // A Turned zombie runs its route the same way; with no route it stops at walls
                if (turned && w.Straight && Physics.SphereCast(at + Vector3.up, 0.3f, flat.normalized, out _, 0.5f,
                        LayerMask.GetMask("HighPolyCollider", "LowPolyCollider"), QueryTriggerInteraction.Ignore))
                {
                    StopLegs(w, body);
                    continue;
                }
                if (turned)
                {
                    // On its own legs, which move its body too: our step only makes up what they fall short of its speed
                    bool sprint = ZombiesAltAmmo.Sprints(z);
                    Vector3 way = flat.normalized;
                    Vector3 ran = w.Ran ? at - w.LeftAt : Vector3.zero;
                    float step = Mathf.Min(flat.magnitude, (sprint ? ZombiesAltAmmo.SprintSpeed : ZombiesAltAmmo.CloseSpeed) * Time.deltaTime)
                                 - Mathf.Max(0f, Vector3.Dot(ran, way));
                    if (step > 0f)
                        body.Teleport(OnGround(at + way * step, at.y), false);
                    w.LeftAt = body.Transform.position;
                    w.Ran = true;
                    Face(z, aim + Vector3.up * 1.4f);
                    RunLegs(body, way, sprint);
                    continue;
                }
                // No PaceFactor: it's 0 while held, and the hold above is renewed all the time, so crawlers hardly
                // moved (15% of the time, measured 2026-12-01). Swings, boards and shocks stop it further up
                float speed = CrawlPace * (ZombiesWidow.Webbed(z) ? ZombiesWidow.CrawlSlow : 1f);
                Vector3 next = OnGround(at + flat.normalized * Mathf.Min(flat.magnitude, speed * Time.deltaTime), at.y);
                body.Teleport(next, false);
                Face(z, aim + Vector3.up * 0.3f);
            }
            if (gone != null)
                foreach (BotOwner z in gone)
                    Crawls.Remove(z);
        }

        // Unity's navmesh route from here to the goal, corner to corner (none: straight at it)
        private static void RouteCrawl(CrawlWay w, Vector3 at)
        {
            w.Routed = Time.time;
            w.RoutedTo = w.Goal;
            w.Corners.Clear();
            w.Leg = 0;
            w.Straight = false;
            if (UnityEngine.AI.NavMesh.SamplePosition(at, out UnityEngine.AI.NavMeshHit a, 1.5f, UnityEngine.AI.NavMesh.AllAreas)
                && UnityEngine.AI.NavMesh.SamplePosition(w.Goal, out UnityEngine.AI.NavMeshHit b, 2f, UnityEngine.AI.NavMesh.AllAreas))
            {
                var route = new UnityEngine.AI.NavMeshPath();
                if (UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, route)
                    && route.status != UnityEngine.AI.NavMeshPathStatus.PathInvalid && route.corners.Length > 1)
                    w.Corners.AddRange(route.corners.Skip(1));
            }
            if (w.Corners.Count == 0)
            {
                w.Corners.Add(w.Goal);
                w.Straight = true;
            }
        }

        private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // A walk to a point, kept on the ground, facing the way it goes. The bot's own walking is held off the whole way
        // (its old route fought the steps and walked it backwards); it ends at the point, or after 45 s.
        // It follows Unity's own navmesh route there when there is one (whole or partial), corner to corner, and only
        // walks a straight line when there's none (2026-11-10: EFT said "no path" from the west spawns to barricade 1,
        // the straight line ran into a container's end and was retried every 0.5 s for minutes).
        private static readonly Dictionary<BotOwner, float> ShambleRest = new Dictionary<BotOwner, float>();

        private static System.Collections.IEnumerator Shamble(BotOwner z, Vector3 to)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            if (ShambleRest.TryGetValue(z, out float rest) && Time.time < rest)
                yield break;
            Busy.Add(z);
            var stops = new List<Vector3>();
            if (UnityEngine.AI.NavMesh.SamplePosition(body.Transform.position, out UnityEngine.AI.NavMeshHit sa, 2f, UnityEngine.AI.NavMesh.AllAreas)
                && UnityEngine.AI.NavMesh.SamplePosition(to, out UnityEngine.AI.NavMeshHit sb, 3f, UnityEngine.AI.NavMesh.AllAreas))
            {
                var route = new UnityEngine.AI.NavMeshPath();
                if (UnityEngine.AI.NavMesh.CalculatePath(sa.position, sb.position, UnityEngine.AI.NavMesh.AllAreas, route)
                    && route.status != UnityEngine.AI.NavMeshPathStatus.PathInvalid && route.corners.Length > 2)
                    stops.AddRange(route.corners.Skip(1).Take(route.corners.Length - 2));
            }
            bool routed = stops.Count > 0;
            stops.Add(to);
            int leg = 0;
            // Its own pace (a steady shamble, not a dash), never slower than a slow walk
            float speed = Mathf.Max(0.7f, 1.1f * Mathf.Clamp(Pace.TryGetValue(z, out float pace) ? pace * 4f : 1f, 0.6f, 2.5f));
            if (ZombiesCrawlers.Is(body))
                speed = CrawlPace;
            float until = Time.time + 45f, nextStop = 0f;
            string why = "time ran out";
            Vector3 start = body.Transform.position;
            while (body != null && body.HealthController.IsAlive && Time.time < until)
            {
                if (ZombiesShock.Stopped(z))
                {
                    why = "shocked";
                    break;
                }
                Vector3 at = body.Transform.position;
                Vector3 aim = stops[leg];
                Vector3 flat = new Vector3(aim.x - at.x, 0f, aim.z - at.z);
                if (flat.magnitude < 0.4f)
                {
                    if (++leg < stops.Count)
                        continue;
                    why = "arrived";
                    break;
                }
                if (Time.time >= nextStop)
                {
                    nextStop = Time.time + 0.25f;
                    Hold(z, 0.5f);
                }
                Vector3 dir = flat.normalized;
                // Never through or onto a fence, sandbags or a wall: it stops (the 2026-11-07 video had one walking
                // along the fence tops: the navmesh 1.5 m up was taken as its ground)
                // On Unity's route the corners already keep clear of walls (by the agent's width): a slimmer check there
                if (Physics.SphereCast(at + Vector3.up * 1f, routed ? 0.2f : 0.3f, dir, out RaycastHit wall, routed ? 0.3f : 0.45f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider"), QueryTriggerInteraction.Ignore))
                {
                    why = $"blocked by {wall.collider.name}";
                    break;
                }
                Vector3 next = OnGround(at + dir * Mathf.Min(flat.magnitude, speed * Time.deltaTime), at.y);
                body.Teleport(next, false);
                Face(z, aim + Vector3.up * 1.4f);
                yield return null;
            }
            LastGoal.Remove(z);
            Busy.Remove(z);
            if (body != null)
            {
                float moved = Vector3.Distance(start, body.Transform.position);
                // Blocked before it got anywhere: no new walk for 5 s (it was restarted every 0.5 s, 270 times)
                if (why.StartsWith("blocked") && moved < 0.3f)
                    ShambleRest[z] = Time.time + 5f;
                AiLog($"[ai] zombie's {(routed ? $"navmesh-route walk ({stops.Count} legs, reached {leg})" : "straight walk")} to its barricade: {why}, "
                                          + $"{Vector3.Distance(body.Transform.position, to):0.0} m left (moved {moved:0.0} m)");
            }
        }

        // Logger (2026-11-10: zombies from the west spawns never reached barricade 1; the editor's navmesh has a whole
        // way there, the game said "no path", so something added in the match cuts it). Once a minute per goal: Unity's
        // own route (whole, partial and where it ends, or none), how far the ends are off the navmesh, and every carving
        // obstacle within 4 m of where the route stops or of the goal. Reads only.
        private static readonly Dictionary<Vector3, float> WhyLogged = new Dictionary<Vector3, float>();

        private static void WhyNoPath(Vector3 from, Vector3 goal)
        {
            try
            {
                if (WhyLogged.TryGetValue(goal, out float last) && Time.time - last < 60f)
                    return;
                WhyLogged[goal] = Time.time;
                bool a = UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit ha, 2f, UnityEngine.AI.NavMesh.AllAreas);
                bool b = UnityEngine.AI.NavMesh.SamplePosition(goal, out UnityEngine.AI.NavMeshHit hb, 3f, UnityEngine.AI.NavMesh.AllAreas);
                var path = new UnityEngine.AI.NavMeshPath();
                if (a && b)
                    UnityEngine.AI.NavMesh.CalculatePath(ha.position, hb.position, UnityEngine.AI.NavMesh.AllAreas, path);
                Vector3 stop = path.corners.Length > 0 ? path.corners[path.corners.Length - 1] : from;
                var near = new List<string>();
                foreach (UnityEngine.AI.NavMeshObstacle o in UnityEngine.Object.FindObjectsOfType<UnityEngine.AI.NavMeshObstacle>())
                {
                    if (o == null || !o.enabled || !o.carving)
                        continue;
                    Vector3 c = o.transform.TransformPoint(o.center);
                    Vector3 size = Vector3.Scale(o.size, o.transform.lossyScale);
                    float d = Mathf.Min(Vector3.Distance(c, stop), Vector3.Distance(c, goal));
                    if (d < 4f + size.magnitude / 2f)
                        near.Add($"{o.name} at {c} size {size} turn {o.transform.eulerAngles.y:0}");
                }
                AiLog($"[ai] why no path {from} -> {goal}: start {(a ? $"{Vector3.Distance(from, ha.position):0.00} m off the navmesh" : "OFF the navmesh")}, "
                    + $"goal {(b ? $"{Vector3.Distance(goal, hb.position):0.00} m off" : "OFF the navmesh")}; Unity's route: {path.status}, {path.corners.Length} corners, "
                    + $"stops at {stop} ({Vector3.Distance(stop, goal):0.0} m short). Carving near: {(near.Count == 0 ? "none" : string.Join("; ", near))}");
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"[ai] why-no-path logger failed: {e.Message}");
            }
        }

        // Unity's route from here towards a point: where a partial one ends (the reachable navmesh nearest the goal)
        private static readonly UnityEngine.AI.NavMeshPath ReachPath = new UnityEngine.AI.NavMeshPath();

        private static readonly int NavWalls = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");

        /// <summary>
        /// The walkable spot nearest a player that's on their side of any wall and on their floor. Pressed up to a wall a
        /// player is off the navmesh, and its nearest point could be through a thin wall, in the room behind: the zombies
        /// went there and stood (user, 2026-11-29, One Room: "if im stood right up to the wall zombies cant path to me").
        /// </summary>
        private static Vector3 NavNearPlayer(Vector3 p)
        {
            bool Good(Vector3 q) => Mathf.Abs(q.y - p.y) < 1.2f
                && !Physics.Linecast(p + Vector3.up * 0.6f, q + Vector3.up * 0.6f, NavWalls, QueryTriggerInteraction.Ignore);
            // The nearest point first (the usual case: nothing in the way)
            if (UnityEngine.AI.NavMesh.SamplePosition(p, out UnityEngine.AI.NavMeshHit near, 3f, UnityEngine.AI.NavMesh.AllAreas) && Good(near.position))
                return near.position;
            // Else a ring round the player, near first: the nearest point that's on their side
            Vector3 best = p;
            float bestD = float.MaxValue;
            foreach (float d in new[] { 0.5f, 0.9f, 1.4f })
            {
                for (int i = 0; i < 12; i++)
                {
                    Vector3 probe = p + Quaternion.Euler(0f, i * 30f, 0f) * Vector3.forward * d;
                    if (!UnityEngine.AI.NavMesh.SamplePosition(probe, out UnityEngine.AI.NavMeshHit h, 0.6f, UnityEngine.AI.NavMesh.AllAreas) || !Good(h.position))
                        continue;
                    float dd = (h.position - p).sqrMagnitude;
                    if (dd < bestD)
                    {
                        bestD = dd;
                        best = h.position;
                    }
                }
                if (bestD < float.MaxValue)
                    break;
            }
            return best;
        }

        private static bool NearestReachable(Vector3 from, Vector3 goal, out Vector3 reach)
        {
            reach = goal;
            if (!UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit a, 2f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.SamplePosition(NavNearPlayer(goal), out UnityEngine.AI.NavMeshHit b, 3f, UnityEngine.AI.NavMesh.AllAreas))
                return false;
            if (!UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, ReachPath) || ReachPath.corners.Length == 0
                || ReachPath.status == UnityEngine.AI.NavMeshPathStatus.PathInvalid)
                return false;
            reach = ReachPath.corners[ReachPath.corners.Length - 1];
            return true;
        }

        // Our own walks (the last stretch, off a snag, across a link) of a webbed zombie: as slow as its own walking
        private static float WebSpeed(BotOwner z, float speed) => ZombiesWidow.Webbed(z) ? Mathf.Min(speed, ZombiesWidow.WalkSpeed) : speed;

        // At its window a webbed zombie takes this much longer before each board it tears and its climb in
        private const float WebWindowWait = 4f;
        private static readonly Dictionary<BotOwner, float> WebWindow = new Dictionary<BotOwner, float>();

        private static bool WebWaits(BotOwner z)
        {
            if (!ZombiesWidow.Webbed(z))
            {
                WebWindow.Remove(z);
                return false;
            }
            if (!WebWindow.TryGetValue(z, out float from) || Time.time > from + WebWindowWait)
            {
                WebWindow[z] = Time.time + WebWindowWait;
                return true;
            }
            return Time.time < from;
        }

        // ---------- Nav links walked across ----------
        private static readonly Dictionary<BotOwner, float> NextCross = new Dictionary<BotOwner, float>();

        private static bool TryCrossLink(BotOwner z, Vector3 at, Vector3 goal)
        {
            if (ZombiesNavLinks.Ends.Count == 0 || Busy.Contains(z) || Rising.Contains(z)
                || (NextCross.TryGetValue(z, out float next) && Time.time < next))
                return false;
            foreach (var (a, b, oneWay) in ZombiesNavLinks.Ends)
            {
                // Which end it's standing at (within 1.2 m across, 1.5 m up/down); the far end is where it goes
                Vector3 from, to;
                if (Near(at, a))
                {
                    from = a;
                    to = b;
                }
                else if (!oneWay && Near(at, b))
                {
                    from = b;
                    to = a;
                }
                else
                    continue;
                // Only when its player is on the far side: the far end is nearer the player than this one, by a margin
                // (or its route there goes over this link: the player beyond a wall the long way round from the far end; it
                // stood at the theatre's seat link, user 2026-12-12: "zombies slumped doing nothing in the main theatre")
                float here = Vector3.Distance(from, goal), there = Vector3.Distance(to, goal);
                if (there > here - 0.5f && !RouteOver(z, at, to, goal))
                    continue;
                // A ledge (ends 0.6 m or more apart in height): only when its player is nearer the far end's floor too
                // (Map Kit ledges, user 2026-11-15: up to a player above, down to one below)
                if (Mathf.Abs(to.y - from.y) >= 0.6f && Mathf.Abs(goal.y - to.y) >= Mathf.Abs(goal.y - from.y))
                    continue;
                // Hellhounds never jump up a ledge: they run round by the stairs (user, 2026-12-12: "dont make it where
                // dogs climb up the stage only that they run around up the stairs"; DogAround routes them)
                if (to.y - from.y >= 0.6f && ZombiesDogs.Is(z))
                    continue;
                NextCross[z] = Time.time + 4f;
                // A drop (the far end well below): the original's jump-down; a rise: its jump-up; else the plain walk across
                if (from.y - to.y >= 0.6f && ZombiesTraverse.CanDrop)
                    ZombiesPlugin.Instance.StartCoroutine(LedgeLink(z, from, to, false));
                else if (to.y - from.y >= 0.6f && ZombiesTraverse.CanJumpUp)
                    ZombiesPlugin.Instance.StartCoroutine(LedgeLink(z, from, to, true));
                // Something knee-high or more in the way (a seat row, a low wall): the original's mantle over it
                else if (ObstacleTop(from, to) is float top && top >= 0.35f && ZombiesTraverse.CanClimb)
                    // (its height over the end it stands at: the clip's sill is over its own feet)
                    ZombiesPlugin.Instance.StartCoroutine(OverLink(z, to, top - (from.y - Mathf.Min(from.y, to.y))));
                else
                    ZombiesPlugin.Instance.StartCoroutine(CrossLink(z, to));
                return true;
            }
            return false;
        }

        // A hound's way up to a player above it, with the ledges (jump-ups) left out: a point a little way along the
        // stairs' route, so the bot's own route from there can't take the ledge either. Worked out at most every 1.5 s
        private static readonly Dictionary<BotOwner, (Vector3 goal, Vector3 via, float until)> DogVia = new Dictionary<BotOwner, (Vector3, Vector3, float)>();
        private static readonly UnityEngine.AI.NavMeshPath DogPath = new UnityEngine.AI.NavMeshPath();

        private static Vector3 DogAround(BotOwner z, Vector3 at, Vector3 goal)
        {
            if (DogVia.TryGetValue(z, out var v) && Time.time < v.until && Vector3.Distance(v.goal, goal) < 2f
                && Vector3.Distance(at, v.via) > 1.5f)
                return v.via;
            Vector3 via = goal;
            if (UnityEngine.AI.NavMesh.SamplePosition(at, out UnityEngine.AI.NavMeshHit a, 2f, UnityEngine.AI.NavMesh.AllAreas)
                && UnityEngine.AI.NavMesh.SamplePosition(goal, out UnityEngine.AI.NavMeshHit b, 3f, UnityEngine.AI.NavMesh.AllAreas)
                && ZombiesNavLinks.WithoutLedges(() => UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, DogPath)
                                                       && DogPath.status == UnityEngine.AI.NavMeshPathStatus.PathComplete))
            {
                // The corner 4 m or more along the route (or the end): far enough to keep going, near enough to stay on it
                Vector3[] c = DogPath.corners;
                float walked = 0f;
                for (int i = 1; i < c.Length; i++)
                {
                    walked += Vector3.Distance(c[i - 1], c[i]);
                    via = c[i];
                    if (walked >= 4f && Vector3.Distance(c[i], at) > 1.5f)
                        break;
                }
            }
            DogVia[z] = (goal, via, Time.time + 1.5f);
            return via;
        }

        private static readonly UnityEngine.AI.NavMeshPath LinkPath = new UnityEngine.AI.NavMeshPath();

        // The navmesh route from here to the goal goes over to the link's far end first (its first few corners)
        private static readonly Dictionary<BotOwner, float> NextRouteOver = new Dictionary<BotOwner, float>();

        private static bool RouteOver(BotOwner z, Vector3 at, Vector3 to, Vector3 goal)
        {
            // A route each second at most per zombie (it's asked on every look while it stands at a link's end)
            if (NextRouteOver.TryGetValue(z, out float next) && Time.time < next)
                return false;
            NextRouteOver[z] = Time.time + 1f;
            if (!UnityEngine.AI.NavMesh.SamplePosition(at, out UnityEngine.AI.NavMeshHit a, 2f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.SamplePosition(goal, out UnityEngine.AI.NavMeshHit b, 3f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, LinkPath)
                || LinkPath.status == UnityEngine.AI.NavMeshPathStatus.PathInvalid)
                return false;
            Vector3[] c = LinkPath.corners;
            for (int i = 1; i < c.Length && i <= 3; i++)
                if (new Vector2(c[i].x - to.x, c[i].z - to.z).magnitude < 1.2f && Mathf.Abs(c[i].y - to.y) < 1f)
                    return true;
            return false;
        }

        private static bool Near(Vector3 at, Vector3 end) =>
            new Vector2(at.x - end.x, at.z - end.z).magnitude < 1.8f && Mathf.Abs(at.y - end.y) < 1.5f;

        // Down a ledge: to its edge, then the original's jump-down (stumble and all) to the far end; up one: the
        // original's jump-up from where it stands to the top. The walk across if the clip can't run
        private static System.Collections.IEnumerator LedgeLink(BotOwner z, Vector3 from, Vector3 to, bool up)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Busy.Add(z);
            ClimbingUntil[z] = Time.time + (up ? 16f : 6f);
            Hold(z, up ? 16f : 6f);
            bool dropped = false;
            bool sprinter = Pace.TryGetValue(z, out float pace) && pace > 1f;
            // From where it stands (within the link's reach) to the far end
            yield return up ? ZombiesTraverse.JumpUp(z, body.Transform.position, to, sprinter, ok => dropped = ok)
                : ZombiesTraverse.Drop(z, body.Transform.position, to, sprinter, ok => dropped = ok);
            Hold(z, 0.05f);
            ClimbingUntil.Remove(z);
            Busy.Remove(z);
            LastGoal.Remove(z);
            if (!dropped && body != null && body.HealthController.IsAlive)
                ZombiesPlugin.Instance.StartCoroutine(CrossLink(z, to));
        }

        // The highest top a walk across a link climbs over (BO3's mantle_over_48 is 1.22 m)
        private const float MantleTop = 1.45f;

        // How high a half wall between a level link's ends may reach over its lower end and still be climbed: Kino's
        // right-hand theatre half wall has a rail 1.6 m over the low side (1.3 m over the high side it's crossed from)
        private const float MantleReach = 1.8f;

        // The highest top between a level link's ends, over the lower end's floor (null: nothing up to a mantle's height).
        // Looked at every 10 cm: a half wall is thinner than the old eighths of the link (user, 2026-12-13: "zombies still
        // are not vaulting the walls in the main theatre"; they stood 2 m short at that wall, 40 times a match)
        // Worked out once per link a match (the walls don't move): up to 80 rays the first time, none after
        private static readonly Dictionary<(Vector3, Vector3), float?> ObstacleTops = new Dictionary<(Vector3, Vector3), float?>();
        private static int _obstacleFloors = -1;

        private static float? ObstacleTop(Vector3 from, Vector3 to)
        {
            if (ObstacleTops.TryGetValue((from, to), out float? known))
                return known;
            float? top = FindObstacleTop(from, to);
            ObstacleTops[(from, to)] = top;
            return top;
        }

        private static float? FindObstacleTop(Vector3 from, Vector3 to)
        {
            if (_obstacleFloors == -1)
                _obstacleFloors = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default");
            int floors = _obstacleFloors;
            float low = Mathf.Min(from.y, to.y);
            float best = -1f;
            int n = Mathf.Clamp(Mathf.CeilToInt(new Vector2(to.x - from.x, to.z - from.z).magnitude / 0.1f), 8, 80);
            for (int i = 1; i < n; i++)
            {
                Vector3 p = Vector3.Lerp(from, to, (float)i / n);
                if (Physics.Raycast(new Vector3(p.x, low + MantleReach + 0.3f, p.z), Vector3.down, out RaycastHit hit, MantleReach + 0.6f, floors, QueryTriggerInteraction.Ignore)
                    && hit.point.y <= low + MantleReach)
                    best = Mathf.Max(best, hit.point.y - low);
            }
            return best > 0f ? best : (float?)null;
        }

        // A mantle over a link's obstacle, from where it stands; the walk across if the clip can't run
        private static System.Collections.IEnumerator OverLink(BotOwner z, Vector3 to, float top)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Busy.Add(z);
            ClimbingUntil[z] = Time.time + 6f;
            Hold(z, 6f);
            bool over = false;
            bool sprinter = Pace.TryGetValue(z, out float pace) && pace > 1f;
            yield return ZombiesTraverse.Over(z, body.Transform.position, to, top, sprinter, ok => over = ok);
            Hold(z, 0.05f);
            ClimbingUntil.Remove(z);
            Busy.Remove(z);
            LastGoal.Remove(z);
            if (!over && body != null && body.HealthController.IsAlive)
                ZombiesPlugin.Instance.StartCoroutine(CrossLink(z, to));
        }

        // A short straight walk across the link (through a doorway too tight for the bake): its pace, on the ground
        private static System.Collections.IEnumerator CrossLink(BotOwner z, Vector3 to)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Busy.Add(z);
            float speed = Mathf.Max(0.8f, 1.1f * Mathf.Clamp(Pace.TryGetValue(z, out float pace) ? pace * 4f : 1f, 0.6f, 2.5f));
            if (ZombiesCrawlers.Is(body))
                speed = CrawlPace;
            float until = Time.time + 6f, nextHold = 0f;
            Vector3 start = body.Transform.position;
            // Its own mover off first, as the climbs do: following its path it pulled the body back each frame
            try
            {
                z.Mover?.Stop();
            }
            catch
            {
            }
            while (body != null && body.HealthController.IsAlive && Time.time < until)
            {
                Vector3 at = body.Transform.position;
                Vector3 flat = new Vector3(to.x - at.x, 0f, to.z - at.z);
                if (flat.magnitude < 0.3f || ZombiesShock.Stopped(z))
                    break;
                // Slowed by a web: as long as it takes
                if (ZombiesWidow.Webbed(z))
                    until += Time.deltaTime;
                if (Time.time >= nextHold)
                {
                    nextHold = Time.time + 0.25f;
                    Hold(z, 0.5f);
                }
                Vector3 step = at + flat.normalized * Mathf.Min(flat.magnitude, WebSpeed(z, speed) * Time.deltaTime);
                step.y = Mathf.MoveTowards(at.y, to.y, 4f * Time.deltaTime);
                // The real floor under the step (not the navmesh: in the gap its nearest point is back where it
                // started, and every step snapped back: "walked 0.1 m, 1.5 m short")
                // Looked for from over a mantle's height first (a BO3 mantle_over link crosses a seat row or a low wall:
                // from 0.8 m the ray began inside the seats' box, the step went into it and was pushed back each frame,
                // Kino 2026-12-08 "walked 0.0 m, 2.0 m short"); a top higher than a mantle (a beam overhead) is not
                // stood on: the low look then
                int floors = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default");
                float low = Mathf.Min(at.y, to.y);
                if (Physics.Raycast(new Vector3(step.x, low + MantleTop + 0.3f, step.z), Vector3.down, out RaycastHit over, MantleTop + 1.5f, floors, QueryTriggerInteraction.Ignore)
                    && over.point.y <= low + MantleTop)
                    // Up onto the top at once (part way, the body sat in the box and was pushed back), down it eases
                    step.y = over.point.y >= at.y ? over.point.y : Mathf.MoveTowards(at.y, over.point.y, 4f * Time.deltaTime);
                else if (Physics.Raycast(step + Vector3.up * 0.8f, Vector3.down, out RaycastHit floor, 2f, floors, QueryTriggerInteraction.Ignore))
                    step.y = floor.point.y;
                body.Teleport(step, false);
                Face(z, to + Vector3.up * 1.4f);
                yield return null;
            }
            LastGoal.Remove(z);
            Busy.Remove(z);
            if (body != null)
                ZombiesDebug.Log($"[ai] zombie walked a nav link: {Vector3.Distance(start, body.Transform.position):0.0} m, {Vector3.Distance(body.Transform.position, to):0.0} m short (from {start} to {to}, now at {body.Transform.position})");
        }

        // The standing player nearest a spot (down or dead ones aren't hunted), or null
        private static Player NearestStanding(Vector3 at)
        {
            Player best = null;
            float bestD = float.MaxValue;
            foreach (Player p in _players)
            {
                if (p == null || !p.HealthController.IsAlive)
                    continue;
                bool up = p.IsYourPlayer ? ZombiesDowned.Mine == ZombiesDowned.State.Up : ZombiesNet.StateOf(p.ProfileId) == ZombiesNet.State.Up;
                float d = (p.Transform.position - at).sqrMagnitude;
                if (up && d < bestD)
                {
                    bestD = d;
                    best = p;
                }
            }
            return best;
        }

        private static readonly UnityEngine.AI.NavMeshPath UnstickPath = new UnityEngine.AI.NavMeshPath();
        private const float UnstickSeconds = 3f, UnstickMetres = 6f;

        /// <summary>
        /// A zombie inside that's got nowhere for a few seconds (its bot caught on a prop or a corner the navmesh goes
        /// round: the same few spots in every match) walks itself a few metres along Unity's own route to its player, at its
        /// own pace, kept on the floor, its bot held; then the normal hunt takes over again from clear ground.
        /// </summary>
        private static System.Collections.IEnumerator UnstickWalk(BotOwner z, Player target)
        {
            Player body = z?.GetPlayer;
            if (body == null || target == null)
                yield break;
            Vector3 from = body.Transform.position;
            if (!UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit a, 2f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.SamplePosition(target.Transform.position, out UnityEngine.AI.NavMeshHit b, 3f, UnityEngine.AI.NavMesh.AllAreas)
                || !UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, UnstickPath)
                || UnstickPath.status == UnityEngine.AI.NavMeshPathStatus.PathInvalid || UnstickPath.corners.Length < 2)
            {
                ZombiesDebug.Log($"[ai] unstick at {from}: no route on the navmesh to the player");
                yield break;
            }
            var corners = new List<Vector3>(UnstickPath.corners);
            Busy.Add(z);
            float speed = Mathf.Clamp(Speed.TryGetValue(z, out var sp) && sp.speed > 0.3f ? sp.speed : 1f, 0.6f, 3f);
            if (ZombiesCrawlers.Is(body))
                speed = CrawlPace;
            float until = Time.time + UnstickSeconds, nextHold = 0f, walked = 0f;
            int leg = 1;
            try
            {
                while (body != null && body.HealthController.IsAlive && Time.time < until && walked < UnstickMetres && leg < corners.Count
                       && !ZombiesShock.Stopped(z))
                {
                    Vector3 at = body.Transform.position, to = corners[leg];
                    Vector3 flat = new Vector3(to.x - at.x, 0f, to.z - at.z);
                    if (flat.magnitude < 0.2f)
                    {
                        leg++;
                        continue;
                    }
                    // Close enough to swing: the hunt does the rest
                    if (InSlapReach(at, target.Transform.position))
                        break;
                    if (Time.time >= nextHold)
                    {
                        nextHold = Time.time + 0.25f;
                        Hold(z, 0.5f);
                    }
                    float stepLen = Mathf.Min(flat.magnitude, WebSpeed(z, speed) * Time.deltaTime);
                    Vector3 step = at + flat.normalized * stepLen;
                    step.y = Mathf.MoveTowards(at.y, to.y, 4f * Time.deltaTime);
                    if (Physics.Raycast(step + Vector3.up * 0.8f, Vector3.down, out RaycastHit floor, 2f,
                            LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default"), QueryTriggerInteraction.Ignore))
                        step.y = floor.point.y;
                    body.Teleport(step, false);
                    walked += stepLen;
                    Face(z, to + Vector3.up * 1.4f);
                    yield return null;
                }
            }
            finally
            {
                // Progress isn't reset here: a walk that got it off the snag moved it past the stuck radius (that resets
                // it); one that didn't leaves the 12 s count running, so it's still sent back on time
                Busy.Remove(z);
                LastGoal.Remove(z);
                ZombiesTrails.Forget(z);
            }
            ZombiesDebug.Log($"[ai] unstick walk: {walked:0.0} m from {from}");
        }

        private const float SlapReach = 1.3f, SlapEvery = 1.8f;
        private static readonly Dictionary<BotOwner, float> NextSlap = new Dictionary<BotOwner, float>();
        private static readonly Dictionary<BotOwner, (Vector3 at, float time)> LastGoal = new Dictionary<BotOwner, (Vector3, float)>();
        private static readonly Dictionary<BotOwner, float> NoPathLogged = new Dictionary<BotOwner, float>();

        // The original's zombie: straight for the nearest player still standing (downed players are left alone); outside a
        // barricade it goes to the barricade first. Close enough, it slaps (ZombiesSlaps; each client takes its own).
        private static void Hunt(BotOwner z, List<Player> players)
        {
            // Down or dead players aren't hunted (a teammate's state comes over the network). One list kept, not a new
            // one per zombie per check (2026-12-16)
            List<Player> standing = HuntStanding;
            standing.Clear();
            foreach (Player p in players)
                if (Standing(p))
                    standing.Add(p);
            if (standing.Count == 0)
                return;
            Vector3 at = z.Position;
            // Someone away on a teleporter trip: their zombies gather (TargetWhileAway)
            Vector3? gather = null;
            Player target = ZombiesTeleporter.AnyAway ? TargetWhileAway(z, at, standing, out gather) : TargetFor(z, at, standing);
            if (!gather.HasValue)
                Gathering.Remove(z);
            Vector3 goal = gather ?? target.Transform.position;
            // Webbed (Widow's Wine): it hunts on as it would, only far slower (CapSpeed, WebSpeed and its swings below);
            // never held still (user, 2026-12-01: "widows web is completely freezing zombies, it should just slow them down
            // a ton")
            // At one end of a nav link with its player towards the other: walked across (EFT's bot movement stops
            // where the navmesh does, in the middle of the link: zombies stood in the basement doorway, user 2026-11-09)
            if (TryCrossLink(z, at, goal))
                return;
            // Turned (Pack-a-Punch's Alternate Ammo): it fights for the players, going for the zombie nearest it (its own
            // swings: ZombiesAltAmmo); outside still, it waits where it is
            Vector3? turned = ZombiesAltAmmo.TurnedGoal(z);
            if (turned.HasValue)
            {
                NextSlap[z] = Time.time + SlapEvery;
                if (!ClimbedIn.Contains(z))
                {
                    Hold(z, 0.3f);
                    return;
                }
                // Run there by our own code, right up to it: it swings on the way (user, 2026-12-01: "he can move and
                // attack"; stopping 1.1 m off, it stood there to swing)
                CrawlTo(z, turned.Value, 0.7f);
                return;
            }
            // A Cymbal Monkey playing near: those in with the players go to it and nothing else (no slaps)
            Vector3? monkey = ClimbedIn.Contains(z) ? ZombiesMonkey.LureFor(at) : null;
            if (monkey.HasValue)
            {
                // Whatever it was doing (a held swing, a straight chase) is dropped: straight off to the monkey
                Busy.Remove(z);
                NextSlap[z] = Time.time + SlapEvery;
                goal = monkey.Value;
                Hunting(z, goal);
                Face(z, goal + Vector3.up * 0.3f);
                return;
            }
            // In with the players, its player away on a trip: it waits at the gather spot (outside, it still comes in by
            // its barricade, as ever)
            if (gather.HasValue && ClimbedIn.Contains(z))
            {
                GatherAt(z, at, gather.Value, target);
                return;
            }
            if (!ClimbedIn.Contains(z))
            {
                // One barricade, kept: one with none yet takes the nearest facing it, once, and sticks with it
                if (!Feeds.TryGetValue(z, out ZombiesBarricade b) || b == null)
                {
                    b = ZombiesBarricade.Nearest(at, 25f, x => Vector3.Dot(at - x.transform.position, x.transform.forward) > 0f);
                    if (b != null)
                        Feeds[z] = b;
                }
                if (b != null)
                    goal = QueueSpot(z, b);
            }
            ZombiesTrails.Kind kind = ZombiesTrails.Kind.Path;
            try
            {
                float pace = Pace.TryGetValue(z, out float p) ? p : 1f;
                z.Sprint(pace > 1f);
                z.SetTargetMoveSpeed(Mathf.Min(1f, pace));
                // A new route only when the goal has moved or a while has passed: re-routing every check cancels the
                // bot's own steps (it span on the spot)
                // Inside: the original hunting (ZombiesTrails): straight at the player when there's a clear line, else along the
                // player's trail (a fixed crumb: a new route only when the crumb changes), else a full route, rationed
                bool hunting = ClimbedIn.Contains(z);
                if (hunting && ZombiesTrails.On?.Value != false)
                {
                    goal = ZombiesTrails.GoalFor(z, at, target, out kind);
                    LastKind[z] = kind;
                }
                // A full route to the player goes to the walkable spot on THEIR side of any wall
                if (hunting && kind == ZombiesTrails.Kind.Path)
                    goal = NavNearPlayer(goal);
                // A crawler: only its goal from here; DriveCrawlers walks it there at the crawl's pace
                if (ZombiesCrawlers.Is(z.GetPlayer))
                {
                    CrawlTo(z, goal, hunting ? SlapReach * 0.8f : 0.3f);
                    goto CrawlerMoved;
                }
                if (hunting && StandsInReach(z, at, target.Transform.position))
                {
                    Face(z, target.Transform.position + Vector3.up * 1.4f);
                    goto CrawlerMoved;
                }
                // A hound with its player up a ledge from it (Kino's stage): the way round with the ledges left out
                if (ZombiesDogs.Is(z) && goal.y - at.y >= 0.6f && kind != ZombiesTrails.Kind.Direct)
                    goal = DogAround(z, at, goal);
                float moved, every;
                if (!hunting)
                {
                    moved = 1.5f;
                    every = 2f;
                }
                else if (ZombiesTrails.On?.Value == false)
                {
                    moved = 0.6f;
                    every = 0.5f;
                }
                else if (kind == ZombiesTrails.Kind.Direct)
                {
                    moved = 0.8f;
                    every = 0.35f;
                }
                else if (kind == ZombiesTrails.Kind.Trail)
                {
                    moved = 0.3f;
                    every = 3f;
                }
                else
                {
                    moved = 2.5f;
                    every = 1.5f;
                }
                bool due = !LastGoal.TryGetValue(z, out (Vector3 at, float time) last) || Vector3.Distance(last.at, goal) > moved || Time.time - last.time > every;
                // Straight lines and trail crumbs are cheap; a full route waits its turn (a few a frame)
                if (due && (kind == ZombiesTrails.Kind.Direct || kind == ZombiesTrails.Kind.Trail || ZombiesTrails.Budget()))
                {
                    LastGoal[z] = (goal, Time.time);
                    UnityEngine.AI.NavMeshPathStatus status;
                    _ourMove = true;
                    status = UnityEngine.AI.NavMeshPathStatus.PathInvalid;
                    try
                    {
                        status = z.GoToPoint(goal, false, 0.6f, false, false, true, false, false);
                        // The player on a bit of navmesh the rest doesn't join (a corner of the basement behind props):
                        // EFT's route says "no path" and the zombies stood upstairs (user, 2026-11-09). Unity's own
                        // route still reaches the nearest point it can: it goes there, the close chase does the rest
                        if (status != UnityEngine.AI.NavMeshPathStatus.PathComplete && ClimbedIn.Contains(z)
                            && NearestReachable(at, goal, out Vector3 reach) && Vector3.Distance(reach, at) > 1f)
                        {
                            status = z.GoToPoint(reach, false, 0.6f, false, false, true, false, false);
                            if (status == UnityEngine.AI.NavMeshPathStatus.PathComplete)
                                AiLog($"[ai] zombie at {at}: no full way to its player at {target.Transform.position} ({target.Profile?.Nickname}), heading to the nearest reachable point {reach} ({Vector3.Distance(reach, goal):0.0} m from them): the navmesh doesn't join the player's spot to the rest");
                        }
                    }
                    finally
                    {
                        _ourMove = false;
                        LastPathComplete[z] = status == UnityEngine.AI.NavMeshPathStatus.PathComplete;
                    }
                    if (status != UnityEngine.AI.NavMeshPathStatus.PathComplete
                        && (!NoPathLogged.TryGetValue(z, out float logged) || Time.time - logged > 10f))
                    {
                        NoPathLogged[z] = Time.time;
                        AiLog($"[ai] zombie at {at} (zone {ZombiesZones.ZoneAt(at)}) has {(status == UnityEngine.AI.NavMeshPathStatus.PathPartial ? "only part of a path" : "no path")} to {goal} " +
                                                  $"({(ClimbedIn.Contains(z) ? "hunting" : "going to its barricade")}): the navmesh doesn't join them");
                        if (!ClimbedIn.Contains(z))
                            WhyNoPath(at, goal);
                    }
                    // Outside, with no way on foot to its barricade: it keeps that barricade (one window, chosen once,
                    // never swapped) and walks straight to it
                    if (status != UnityEngine.AI.NavMeshPathStatus.PathComplete && !ClimbedIn.Contains(z) && !Busy.Contains(z)
                        && Feeds.TryGetValue(z, out ZombiesBarricade own) && own != null)
                        ZombiesPlugin.Instance.StartCoroutine(Shamble(z, OutsidePoint(own)));
                }
            }
            catch
            {
            }
            if (!ClimbedIn.Contains(z))
            {
                // Outside: facing along its way to the barricade, and the boards once it's there (waiting its turn)
                if (Feeds.TryGetValue(z, out ZombiesBarricade mine) && mine != null && Vector3.Distance(at, OutsidePoint(mine)) < 2.5f)
                    Face(z, mine.transform.position + Vector3.up * 1.2f);
                else
                    FaceAlong(z);
            }
            if (ClimbedIn.Contains(z))
            {
                // Facing the one it's after when close or on a straight line at them, else along its route
                if (kind == ZombiesTrails.Kind.Direct || Vector3.Distance(target.Transform.position, at) <= FaceWithin)
                    Face(z, target.Transform.position + Vector3.up * 1.4f);
                else
                    FaceAlong(z);
                // In with them but no route the last stretch (they stand on something the navmesh doesn't cover): close
                // enough and in sight, it walks straight at them instead of standing a few metres off
                float d = Vector3.Distance(target.Transform.position, at);
                if (d > SlapReach && d < ChaseStraightWithin && !Busy.Contains(z) && ZombiesTrails.SameFloor(at, target.Transform.position)
                    && Sees(at, target.Transform.position)
                    && (!LastPathComplete.TryGetValue(z, out bool whole) || !whole || Progress.TryGetValue(z, out var pr) && Time.time - pr.since > 2f))
                    ZombiesPlugin.Instance.StartCoroutine(ChaseStraight(z, target));
            }
            CrawlerMoved:
            // Outside at its window with the player inside: only the original's reach-through attack, and only at a player
            // standing just inside the window (user, 2026-11-26: the old slap reached anyone within 1.3 m, through walls)
            if (!ClimbedIn.Contains(z) && ZombiesTraverse.CanWindowAttack && Feeds.TryGetValue(z, out ZombiesBarricade win) && win != null
                && Vector3.Dot(target.Transform.position - win.transform.position, win.transform.forward) < 0.2f)
            {
                // Only the one at the front of the window reaches in (user, 2026-11-29: "only one zombie whos at the front of
                // the barrier should reach over to grab the player not all of them")
                if (!Busy.Contains(z) && FrontAt(win, z) && ThroughWindow(win, at, target.Transform.position, 0f) && !ZombiesPause.Paused
                    && (!NextSlap.TryGetValue(z, out float nextWin) || Time.time >= nextWin))
                {
                    NextSlap[z] = Time.time + (SlapEvery + 1f) * (ZombiesWidow.Webbed(z) ? ZombiesWidow.SlapSlow : 1f);
                    ZombiesPlugin.Instance.StartCoroutine(WindowSlap(z, target, win));
                }
            }
            else if (InSlapReach(at, target.Transform.position) && NoWallBetween(at, target.Transform.position))
            {
                Unreach.Remove(z);
                // Paused: no swing starts
                if (!ZombiesPause.Paused && (!NextSlap.TryGetValue(z, out float next) || Time.time >= next))
                {
                    // Webbed: its swings come far slower (the original's web: user, 2026-11-30)
                    NextSlap[z] = Time.time + SlapEvery * (ZombiesWidow.Webbed(z) ? ZombiesWidow.SlapSlow : 1f);
                    ZombiesPlugin.Instance.StartCoroutine(Slap(z, target));
                }
            }
            // The rubble throw (MaybeThrow) is off: the user would rather patch the map's glitch spots (2026-11-08)
            else if (ClimbedIn.Contains(z) && ThrowRubble)
                MaybeThrow(z, at, target);
        }

        /// <summary>What a zombie is doing (host), for the dev motion probe.</summary>
        internal static string ProbeState(BotOwner z)
        {
            if (z == null || !Alive.ContainsKey(z))
                return "other";
            if (Rising.Contains(z))
                return "rising";
            if (ZombiesAltAmmo.IsTurned(z))
                return "turned";
            if (ZombiesShock.Stopped(z))
                return "shocked";
            if (Busy.Contains(z))
                return "busy";
            if (HeldUntil.ContainsKey(z))
                return "held";
            if (ZombiesWidow.Webbed(z))
                return "webbed";
            if (ZombiesCrawlers.Is(z.GetPlayer))
                return "crawler";
            return ClimbedIn.Contains(z) ? "hunting" : "outside";
        }

        internal static bool ProbeStanding(Player p) => Standing(p);

        /// <summary>One of this match's zombies (host).</summary>
        internal static bool IsOurs(BotOwner z) => z != null && Alive.ContainsKey(z);

        internal static bool IsRising(BotOwner z) => z != null && Rising.Contains(z);

        // Who each zombie is after. It keeps to them: the nearest player changed back and forth between two about as far
        // off, and it turned round and round between them. Another one has to be clearly nearer (a quarter nearer), or
        // right by it while its own is further off
        private static readonly Dictionary<BotOwner, string> LockedOn = new Dictionary<BotOwner, string>();
        private const float SwitchAt = 0.75f, SwitchClose = 2.5f, SwitchCloseBy = 1f;

        private static readonly List<Player> HuntStanding = new List<Player>();

        private static Player TargetFor(BotOwner z, Vector3 at, List<Player> standing)
        {
            // Loops, not OrderBy/FirstOrDefault: their closures and sort made garbage for every zombie (2026-12-16)
            Player nearest = null, mine = null;
            float best = float.MaxValue;
            bool locked = LockedOn.TryGetValue(z, out string id);
            foreach (Player p in standing)
            {
                float d = Vector3.Distance(p.Transform.position, at);
                if (d < best)
                {
                    best = d;
                    nearest = p;
                }
                if (locked && mine == null && p.ProfileId == id)
                    mine = p;
            }
            if (!ZombiesMover.LockOn)
                return nearest;
            if (mine != null && mine != nearest)
            {
                float far = Vector3.Distance(mine.Transform.position, at), near = Vector3.Distance(nearest.Transform.position, at);
                if (near >= far * SwitchAt && !(near < SwitchClose && far - near > SwitchCloseBy))
                    return mine;
            }
            LockedOn[z] = nearest.ProfileId;
            return nearest;
        }

        // Players away on a teleporter trip (Kino: up in the Pack-a-Punch room, user 2026-12-08: "zombies should gather at
        // the bottom of the stage for players in the pap room unless some players are not in there of which they will still
        // be chased by their own zombies or any that deem it worth a chase"). A zombie after a player still here keeps on
        // after them; one after an away player (or new, with an away player nearest) takes a player still here within
        // WorthChase, else waits at the teleporter's gather spot (BO3's teleporter_poi) for its player to come back.
        private const float WorthChase = 20f;
        private static readonly Dictionary<BotOwner, (Vector3 spot, float time)> Gathering = new Dictionary<BotOwner, (Vector3, float)>();

        private static Player TargetWhileAway(BotOwner z, Vector3 at, List<Player> standing, out Vector3? gather)
        {
            gather = null;
            var here = standing.Where(p => !ZombiesTeleporter.IsAway(p)).ToList();
            if (here.Count == standing.Count)
                return TargetFor(z, at, standing);
            Player locked = LockedOn.TryGetValue(z, out string id) ? standing.FirstOrDefault(p => p.ProfileId == id) : null;
            bool lockedAway = locked != null && ZombiesTeleporter.IsAway(locked);
            if (here.Count > 0)
            {
                if (locked != null && !lockedAway)
                    return TargetFor(z, at, here);
                Player nearHere = here.OrderBy(p => Vector3.Distance(p.Transform.position, at)).First();
                Player nearAll = standing.OrderBy(p => Vector3.Distance(p.Transform.position, at)).First();
                if (Vector3.Distance(nearHere.Transform.position, at) <= WorthChase || locked == null && nearAll == nearHere)
                    return TargetFor(z, at, here);
            }
            Player away = lockedAway ? locked : standing.Where(ZombiesTeleporter.IsAway).OrderBy(p => Vector3.Distance(p.Transform.position, at)).First();
            gather = ZombiesTeleporter.GatherSpot(away, z.GetInstanceID());
            // No teleporter to gather by: as ever
            if (!gather.HasValue)
                return TargetFor(z, at, standing);
            LockedOn[z] = away.ProfileId;
            return away;
        }

        // Off to its place at the gather spot, then it stands there looking up at where its player went
        private static void GatherAt(BotOwner z, Vector3 at, Vector3 spot, Player away)
        {
            if (!Gathering.TryGetValue(z, out var was) || Vector3.Distance(was.spot, spot) > 0.5f)
                ZombiesDebug.Log($"[ai] zombie at {at}: its player {away?.Profile?.Nickname} is away on a trip, gathers at {spot}");
            Gathering[z] = (spot, Time.time);
            NextSlap[z] = Time.time + SlapEvery;
            if (ZombiesCrawlers.Is(z.GetPlayer))
            {
                CrawlTo(z, spot, 0.6f);
                return;
            }
            if (FlatDistance(at, spot) <= 0.9f && Mathf.Abs(at.y - spot.y) < 1.5f)
            {
                Hold(z, 0.6f);
                if (away != null)
                    Face(z, away.Transform.position + Vector3.up * 1.4f);
                return;
            }
            Hunting(z, spot);
            FaceAlong(z);
        }

        // Waiting at its gather spot: not stuck
        private static bool GatheredNear(BotOwner z, Vector3 at) =>
            Gathering.TryGetValue(z, out var g) && Time.time - g.time < 3f && FlatDistance(at, g.spot) < 3f;

        // Near enough to swing: it stands and swings. Its route went on to the player's own spot, so a crowd kept
        // shoving into them, sliding and jittering round them. It walks again once they're out of its reach
        private static readonly HashSet<BotOwner> StoodInReach = new HashSet<BotOwner>();
        private const float StandWithin = SlapReach * 0.8f;

        private static bool StandsInReach(BotOwner z, Vector3 at, Vector3 player)
        {
            float flat = FlatDistance(at, player);
            bool stand = ZombiesMover.StopInReach && flat <= (StoodInReach.Contains(z) ? SlapReach : StandWithin)
                         && InSlapReach(at, player) && NoWallBetween(at, player);
            if (!stand)
            {
                // Off again: a fresh route at once
                if (StoodInReach.Remove(z))
                    LastGoal.Remove(z);
                return false;
            }
            if (StoodInReach.Add(z) || z.Mover?.HasPathAndNoComplete == true)
                try { z.Mover?.Stop(); } catch { }
            return true;
        }

        // How each zombie last headed for its player: straight, along their trail, or by a full route
        private static readonly Dictionary<BotOwner, ZombiesTrails.Kind> LastKind = new Dictionary<BotOwner, ZombiesTrails.Kind>();

        internal static string ProbeKind(BotOwner z) => z != null && LastKind.TryGetValue(z, out ZombiesTrails.Kind k) ? k.ToString() : "none";

        /// <summary>Why it might be standing there: its pace, its last route and how long it hasn't got anywhere.</summary>
        internal static string ProbeRoute(BotOwner z)
        {
            if (z == null)
                return "no bot";
            string goal = LastGoal.TryGetValue(z, out (Vector3 at, float time) g) ? $"goal {Vector3.Distance(g.at, z.Position):0.0} m off, routed {Time.time - g.time:0.0} s ago" : "no goal";
            string whole = LastPathComplete.TryGetValue(z, out bool w) ? (w ? "full route" : "no full route") : "no route yet";
            string stuck = Progress.TryGetValue(z, out var pr) ? $"no progress for {Time.time - pr.since:0.0} s" : "progress unknown";
            string on = "no path";
            try
            {
                AbstractBotPath path = z.Mover.ActualPathController.CurPath;
                if (path != null)
                    on = $"corner {path.CurIndex + 1} of {path.Length}, its point {FlatDistance(z.Mover.PositionOnWay, z.Position):0.00} m from it, spaced {z.Mover.LocalAvoidance.NotLinkedOffset.magnitude:0.00} m";
            }
            catch
            {
            }
            return $"{ProbeKind(z)}, pace {(Pace.TryGetValue(z, out float p) ? p : -1f):0.00}, {goal}, {whole}, {on}, {stuck}";
        }

        /// <summary>This zombie is the one at the front of its window: of those still outside it, the nearest its outside spot.</summary>
        private static bool FrontAt(ZombiesBarricade win, BotOwner z)
        {
            Vector3 o = OutsidePoint(win);
            float mine = Vector3.Distance(z.Position, o);
            foreach (KeyValuePair<BotOwner, ZombiesBarricade> kv in Feeds)
                if (kv.Value == win && kv.Key != null && kv.Key != z && !ClimbedIn.Contains(kv.Key) && Alive.ContainsKey(kv.Key)
                    && Vector3.Distance(kv.Key.Position, o) < mine - 0.05f)
                    return false;
            return true;
        }

        // The original's reach: across the ground, and up onto a low ledge, box or bonnet (the user's glitch spots: a player on
        // a tyre stack 1-1.5 m up was "out of reach" of the zombies pressed against it, as the reach was a straight line)
        private const float SlapReachUp = 2f, SlapReachDown = 1f;

        private static bool InSlapReach(Vector3 zombie, Vector3 player, float extra = 0f)
        {
            float up = player.y - zombie.y;
            if (up > SlapReachUp || up < -SlapReachDown)
                return false;
            Vector3 flat = player - zombie;
            flat.y = 0f;
            return flat.magnitude <= SlapReach + extra + Mathf.Max(0f, up) * 0.15f;
        }

        // ---------- Rubble thrown at a player they can't get to (a later game's answer to glitch spots) ----------

        // In with the players, in sight, close, and no way to them (up out of reach, or no full route) for a few seconds:
        // the zombie throws a chunk of rubble that counts as a slap. Each zombie now and then, and not a hail at once.
        private const bool ThrowRubble = false;
        private const float ThrowWithin = 9f, ThrowAfter = 3f, ThrowEvery = 6f, ThrowGapPerTarget = 2.5f;
        private static readonly Dictionary<BotOwner, float> Unreach = new Dictionary<BotOwner, float>();
        private static readonly Dictionary<BotOwner, float> NextThrow = new Dictionary<BotOwner, float>();
        private static readonly Dictionary<string, float> NextThrowAt = new Dictionary<string, float>();

        private static void MaybeThrow(BotOwner z, Vector3 at, Player target)
        {
            Vector3 p = target.Transform.position;
            Vector3 flat = p - at;
            flat.y = 0f;
            bool high = p.y - at.y > 1f;
            bool noRoute = LastPathComplete.TryGetValue(z, out bool whole) && !whole;
            bool stuckClose = Progress.TryGetValue(z, out var pr) && Time.time - pr.since > 3f && flat.magnitude < 4f;
            if (flat.magnitude > ThrowWithin || !(high || noRoute || stuckClose) || Busy.Contains(z) || !Sees(at, p))
            {
                Unreach.Remove(z);
                return;
            }
            if (!Unreach.TryGetValue(z, out float since))
            {
                Unreach[z] = Time.time;
                return;
            }
            if (Time.time - since < ThrowAfter || NextThrow.TryGetValue(z, out float mine) && Time.time < mine
                || NextThrowAt.TryGetValue(target.ProfileId, out float theirs) && Time.time < theirs)
                return;
            NextThrow[z] = Time.time + ThrowEvery;
            NextThrowAt[target.ProfileId] = Time.time + ThrowGapPerTarget;
            AiLog($"[ai] zombie at {at} throws rubble at a player it can't reach ({(high ? $"{p.y - at.y:0.0} m up" : noRoute ? "no route" : "stuck close")}, {flat.magnitude:0.0} m)");
            ZombiesPlugin.Instance.StartCoroutine(Throw(z, target));
        }

        private static Material _rubble;

        private static System.Collections.IEnumerator Throw(BotOwner z, Player target)
        {
            Player body = z?.GetPlayer;
            if (body == null || target == null)
                yield break;
            Busy.Add(z);
            try
            {
                z.Mover?.Stop();
                Hold(z, SlapHold);
                Face(z, target.Transform.position + Vector3.up * 1.4f);
                if (body.HandsController is Player.KnifeController arms)
                    OurKick(arms);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"zombie throw swing failed: {e.Message}");
            }
            yield return new WaitForSeconds(0.45f);
            if (body == null || !body.HealthController.IsAlive || target == null || !target.HealthController.IsAlive)
            {
                Busy.Remove(z);
                yield break;
            }
            // The chunk: a small dark lump in an arc from its hand to the player's chest
            var rock = GameObject.CreatePrimitive(PrimitiveType.Cube);
            UnityEngine.Object.Destroy(rock.GetComponent<Collider>());
            rock.transform.localScale = new Vector3(0.16f, 0.12f, 0.14f);
            if (_rubble == null)
                _rubble = new Material(Shader.Find("Standard")) { color = new Color(0.28f, 0.26f, 0.24f) };
            rock.GetComponent<Renderer>().sharedMaterial = _rubble;
            Vector3 from = body.Transform.position + Vector3.up * 1.6f + body.Transform.forward * 0.3f;
            float flight = 0.55f, t = 0f;
            Quaternion spin = UnityEngine.Random.rotation;
            while (t < flight && target != null)
            {
                t += Time.deltaTime;
                float k = Mathf.Clamp01(t / flight);
                Vector3 to = target.Transform.position + Vector3.up * 1.2f;
                rock.transform.position = Vector3.Lerp(from, to, k) + Vector3.up * (Mathf.Sin(k * Mathf.PI) * 0.8f);
                rock.transform.rotation = spin * Quaternion.Euler(k * 720f, k * 360f, 0f);
                yield return null;
            }
            Vector3 hitAt = rock.transform.position;
            UnityEngine.Object.Destroy(rock);
            ZombiesSounds.At("zm_debris_rock_#", hitAt, 0.6f, 20f);
            if (target != null && target.HealthController.IsAlive && Vector3.Distance(hitAt, target.Transform.position + Vector3.up * 1.2f) < 1.5f)
            {
                if (target.IsYourPlayer)
                    ZombiesSlaps.Hit(target);
                else
                    ZombiesNet.Slap(target.ProfileId);
            }
            yield return new WaitForSeconds(SlapRecover);
            LastGoal.Remove(z);
            Busy.Remove(z);
        }

        // A route to a fixed spot (the monkey), re-planned only when it moves or now and then
        private static void Hunting(BotOwner z, Vector3 goal)
        {
            try
            {
                float pace = Pace.TryGetValue(z, out float p) ? p : 1f;
                z.Sprint(pace > 1f);
                z.SetTargetMoveSpeed(Mathf.Min(1f, pace));
                if (LastGoal.TryGetValue(z, out (Vector3 at, float time) last) && Vector3.Distance(last.at, goal) < 0.5f && Time.time - last.time < 1f)
                    return;
                LastGoal[z] = (goal, Time.time);
                _ourMove = true;
                try
                {
                    z.GoToPoint(goal, false, 0.8f, false, false, true, false, false);
                }
                finally
                {
                    _ourMove = false;
                }
            }
            catch
            {
            }
        }

        // At a barricade's outside: a board every 1.5 s, then through it (the original's climb), once
        // A barricade's next climb-in time (one zombie at a time through a window) and the random pause a zombie takes
        // on arriving before it starts on the boards
        private static readonly Dictionary<ZombiesBarricade, float> ClimbFree = new Dictionary<ZombiesBarricade, float>();
        // ClimbGap 2.2 s (+ up to 0.6) left a queue standing at an open window (user, 2026-11-29: "let zombies jump over
        // more often behind each other"): the next one goes up as the one before lands
        private const float ClimbGap = 1.1f, ArrivePause = 1.2f;

        // Closer together while a crowd waits at the window (user, 2026-12-01: "some zombies are just sitting at the
        // barrier on one room"): this is only looked at every 0.5 s, so ClimbGap's 1.1-1.4 s came out as about 1.5, and
        // round 25 spawned them 2.5 times as fast as they climbed, with up to 19 waiting. 4 or more: one a second; 10 or
        // more: one every half second
        private static float ClimbGapNow(ZombiesBarricade b)
        {
            int waiting = Feeds.Count(kv => kv.Value == b && kv.Key != null && Alive.ContainsKey(kv.Key) && !ClimbedIn.Contains(kv.Key)
                                            && !Rising.Contains(kv.Key) && Vector3.Distance(kv.Key.Position, b.transform.position) < 5f);
            return waiting >= 10 ? 0.4f : waiting >= 4 ? 0.9f : ClimbGap + UnityEngine.Random.Range(0f, 0.3f);
        }

        private static void TryBarricade(BotOwner z)
        {
            if (ClimbedIn.Contains(z))
                return;
            Vector3 at = z.Position;
            ZombiesBarricade b = Feeds.TryGetValue(z, out ZombiesBarricade mine) && mine != null ? mine : ZombiesBarricade.Nearest(at, BarricadeReach + 1f);
            // At it: by the boards, or on its (grounded) outside spot, for a barricade up on a sill
            if (b == null || Vector3.Distance(at, b.transform.position) > BarricadeReach + 1f && Vector3.Distance(at, OutsidePoint(b)) > 1.2f
                || Vector3.Dot(at - b.transform.position, b.transform.forward) < 0f)
                return;
            // Webbed: slow at the window too, never stopped there
            if (WebWaits(z))
                return;
            if (b.BoardsUp > 0)
            {
                // A moment at the window first (each its own, so a crowd doesn't grab in step), then a board at a
                // time (the barricade paces it)
                if (!NextTear.TryGetValue(z, out float since))
                    NextTear[z] = Time.time + UnityEngine.Random.Range(0f, ArrivePause);
                else if (Time.time - since >= BoardTearSeconds && b.ClaimTear(BoardSeconds?.Value ?? 3f, out int place, out int places))
                    ZombiesPlugin.Instance.StartCoroutine(RipBoard(z, b, place, places));
                return;
            }
            // All boards off: up and over, into the room, one at a time (the original: they come through a window one by one,
            // the rest wait their turn behind)
            if (ClimbFree.TryGetValue(b, out float free) && Time.time < free)
                return;
            ClimbFree[b] = Time.time + (ZombiesExfil.Swarming ? 0.35f : ClimbGapNow(b));
            ClimbedIn.Add(z);
            ZombiesPlugin.Instance.StartCoroutine(Vault(z, b.transform.position + b.transform.forward * 0.6f, b.transform.position - b.transform.forward * 1.3f, b));
        }

        // The original's rise out of the ground (scripted for now; the original's own climb-out anim on the body to come): from under the
        // spawn up through the dirt, with its sound; no hunting, tearing or slapping until it's out
        private const float RiseDepth = 1.7f, RiseSeconds = 2.2f;
        private static readonly HashSet<BotOwner> Rising = new HashSet<BotOwner>();

        private static System.Collections.IEnumerator Rise(BotOwner z, Vector3 spot)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Rising.Add(z);
            ZombiesSounds.At("zm_rise_dirt_#", spot, 1f, 30f);
            float sway = UnityEngine.Random.Range(0f, 10f);
            // Something lifts it onto the floor from about 0.6 m under it on. Until 0.32 m the teleport below puts it back
            // before it's drawn; from there it stays up (not its collision nor its link to the navmesh: both tried)
            float put = spot.y;
            for (float t = 0f; t < RiseSeconds; t += Time.deltaTime)
            {
                if (body == null || !body.HealthController.IsAlive)
                    break;
                // Up for good in the last 0.4 m: it's out, off it goes (it stood there for the rest of its rise)
                if (ZombiesMover.EarlyOut && put > spot.y - 0.4f && body.Transform.position.y - put > 0.2f && body.Transform.position.y > spot.y - 0.1f)
                {
                    ZombiesDebug.Log($"[ai] rising zombie put up on the floor {t:0.00} s in, from {spot.y - put:0.00} m under it: out");
                    break;
                }
                float k = t / RiseSeconds;
                // Quick at first, slowing as the feet come out; a little side to side, clawing up
                float up = 1f - (1f - k) * (1f - k);
                Vector3 wobble = new Vector3(Mathf.Sin(sway + t * 7f), 0f, Mathf.Cos(sway + t * 6f)) * 0.04f * (1f - k);
                body.Teleport(spot - Vector3.up * RiseDepth * (1f - up) + wobble, false);
                put = body.Transform.position.y;
                yield return null;
            }
            if (body != null && body.HealthController.IsAlive)
            {
                body.Teleport(spot, false);
            }
            Rising.Remove(z);
        }


        // The climb through: about a second along an arc over the sill (the bot's own walking held off meanwhile)
        private const float VaultSeconds = 1.3f, VaultHeight = 0.9f;

        // The original's slap: the zombie stops, turns to you and swings (EFT's infected attack); the hit only counts if you're
        // still in reach when the swing lands, so stepping back dodges it and a crowd can't tag you down at once
        private const float SlapWindUp = 0.5f, SlapRecover = 0.55f, SlapLandsWithin = 0.6f;

        // A player a zombie outside can swing at through its window: the zombie at the window, the player inside it no
        // deeper than the original's arm reaches (~1 m past the window, its arms reach 1.6-1.8 m), within its width
        private static bool ThroughWindow(ZombiesBarricade win, Vector3 zombie, Vector3 player, float slack)
        {
            if (win == null)
                return false;
            Vector3 p = win.transform.position;
            bool atWindow = Vector3.Distance(zombie, OutsidePoint(win)) < 1.6f + slack || Vector3.Distance(zombie, p) < BarricadeReach + 1f + slack;
            float inside = Vector3.Dot(p - player, win.transform.forward);
            float across = Mathf.Abs(Vector3.Dot(player - p, win.transform.right));
            return atWindow && inside > -0.2f && inside < 1.0f + slack && across < win.HalfWidth + 0.3f + slack
                   && Mathf.Abs(player.y - zombie.y) < 2.2f;
        }

        // The original's reach-through swing (ZombiesTraverse.WindowAttack): the hit at its furthest reach, if the player
        // is still in reach then
        private static System.Collections.IEnumerator WindowSlap(BotOwner z, Player target, ZombiesBarricade win)
        {
            Player body = z?.GetPlayer;
            if (body == null || target == null)
                yield break;
            Busy.Add(z);
            Hold(z, 3.2f);
            ZombiesZombieVox.Swing(body, false);
            if (ZombiesNet.Online)
                ZombiesNet.ZombieSwing(body.ProfileId, false);
            yield return ZombiesTraverse.WindowAttack(z, target.Transform.position,
                () => body != null && body.HealthController.IsAlive && Standing(target)
                      && ThroughWindow(win, body.Transform.position, target.Transform.position, 0.3f),
                () =>
                {
                    if (target.IsYourPlayer)
                        ZombiesSlaps.Hit(target);
                    else
                        ZombiesNet.Slap(target.ProfileId);
                }, _ => { });
            Hold(z, 0.05f);
            LastGoal.Remove(z);
            Busy.Remove(z);
        }

        /// <summary>Up on their feet (down or dead players aren't hunted or hit: a teammate's state comes over the network).</summary>
        private static bool Standing(Player p) =>
            p != null && p.HealthController.IsAlive
            && (p.IsYourPlayer ? ZombiesDowned.Mine == ZombiesDowned.State.Up : ZombiesNet.StateOf(p.ProfileId) == ZombiesNet.State.Up);

        private static System.Collections.IEnumerator Slap(BotOwner z, Player target)
        {
            Player body = z?.GetPlayer;
            if (body == null || target == null)
                yield break;
            Busy.Add(z);
            try
            {
                z.Mover?.Stop();
                Hold(z, SlapHold);
                Face(z, target.Transform.position + Vector3.up * 1.4f);
                if (body.HandsController is Player.KnifeController arms)
                    OurKick(arms);
                else
                    ZombiesDebug.Log($"zombie slap: no knife hands ({body.HandsController?.GetType().Name ?? "none"}), no swing shown");
                // Its yell, whoosh and swing (the original's), here and on every other game
                ZombiesZombieVox.Swing(body, false);
                if (ZombiesNet.Online)
                    ZombiesNet.ZombieSwing(body.ProfileId, false);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"zombie slap swing failed: {e.Message}");
            }
            yield return new WaitForSeconds(SlapWindUp);
            // A monkey started playing during the swing: the swing is let go (no hit), off to the monkey
            bool lured = body != null && (ClimbedIn.Contains(z) && ZombiesMonkey.LureFor(body.Transform.position).HasValue || ZombiesAltAmmo.IsTurned(z));
            // Gone down during the wind-up: the swing misses (user, 2026-11-29: zombies went on slapping downed players)
            if (!lured && body != null && body.HealthController.IsAlive && Standing(target)
                && InSlapReach(body.Transform.position, target.Transform.position, SlapLandsWithin)
                && NoWallBetween(body.Transform.position, target.Transform.position))
            {
                // A teammate's slap is counted on their own game
                if (target.IsYourPlayer)
                    ZombiesSlaps.Hit(target);
                else
                    ZombiesNet.Slap(target.ProfileId);
            }
            yield return new WaitForSeconds(SlapRecover);
            // A fresh route once the swing is over (the stop cancelled the old one)
            LastGoal.Remove(z);
            Busy.Remove(z);
        }

        // A zombie busy at a barricade (ripping a board, climbing in): nothing else steers it meanwhile (the re-routing
        // and the slap check fighting the scripted move made it jitter)
        private static readonly BusySet Busy = new BusySet();

        /// <summary>
        /// Busy zombies, with when each became busy. A scripted move that stops half way (its coroutine threw, or was
        /// stopped) never took its zombie off the list, and a busy zombie is never hunted nor checked for being stuck: it
        /// stood there for the rest of the round. CheckZombies frees one busy longer than BusyMost (the longest real
        /// one, a high ledge jump-up, is held 16 s).
        /// </summary>
        private sealed class BusySet : HashSet<BotOwner>
        {
            private readonly Dictionary<BotOwner, float> _since = new Dictionary<BotOwner, float>();

            public new bool Add(BotOwner z)
            {
                if (z != null && !_since.ContainsKey(z))
                    _since[z] = Time.time;
                return base.Add(z);
            }

            public new bool Remove(BotOwner z)
            {
                if (z != null)
                    _since.Remove(z);
                return base.Remove(z);
            }

            public new void Clear()
            {
                _since.Clear();
                base.Clear();
            }

            public float For(BotOwner z) => z != null && _since.TryGetValue(z, out float t) ? Time.time - t : 0f;
        }

        private const float BusyMost = 20f;
        private const float SwingToHit = 0.35f, AfterRip = 0.45f, ToSillSeconds = 0.5f, SillHeight = 1f;

        // The original's rip: the zombie stops, faces the boards and swings (EFT's infected attack); the board comes off on the hit
        private static System.Collections.IEnumerator RipBoard(BotOwner z, ZombiesBarricade b, int place = 0, int places = 0)
        {
            Player body = z?.GetPlayer;
            if (body == null || b == null)
                yield break;
            Busy.Add(z);
            // The original's own tear (user, 2026-11-26): grab, hold, pull, the board off in the pull. A crawler, or no
            // clips: the swing below
            if (places > 0 && ZombiesTraverse.CanTear && !ZombiesCrawlers.Is(body))
            {
                Hold(z, 6f);
                bool torn = false;
                yield return ZombiesTraverse.Tear(z, b, place, places, spot => OutsideGround(b, spot),
                    index =>
                    {
                        if (b != null && body != null && body.HealthController.IsAlive)
                            b.TearBoard(index);
                        ZombiesZombieVox.Swing(body, true);
                        if (ZombiesNet.Online)
                            ZombiesNet.ZombieSwing(body.ProfileId, true);
                    }, ok => torn = ok);
                if (torn)
                {
                    Hold(z, 0.05f);
                    LastGoal.Remove(z);
                    Busy.Remove(z);
                    yield break;
                }
            }
            try
            {
                z.Mover?.Stop();
                Hold(z, RipHold);
                Face(z, b.transform.position + Vector3.up * 1.2f);
                if (TearSwing?.Value != false && body.HandsController is Player.KnifeController arms)
                    OurKick(arms);
                ZombiesZombieVox.Swing(body, true);
                if (ZombiesNet.Online)
                    ZombiesNet.ZombieSwing(body.ProfileId, true);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"zombie swing failed: {e.Message}");
            }
            yield return new WaitForSeconds(SwingToHit);
            if (b != null && body != null && body.HealthController.IsAlive)
                b.TearBoard();
            yield return new WaitForSeconds(AfterRip);
            LastGoal.Remove(z);
            Busy.Remove(z);
        }

        // Over the window: a step up to the sill, then over and down the far side on a smooth arc, the body playing
        // EFT's own vault animation (the animator's vault flags) as it goes, facing the way it climbs
        private static System.Collections.IEnumerator Vault(BotOwner z, Vector3 from, Vector3 to, ZombiesBarricade b = null)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                yield break;
            Busy.Add(z);
            ClimbingUntil[z] = Time.time + 4f;
            // Its own walking held off the whole way (it fought the climb and slid), eased back in after
            Hold(z, ToSillSeconds + VaultSeconds + 0.2f);
            Vector3 start = body.Transform.position;
            PlayerAnimator anim = body.MovementContext?.PlayerAnimator;
            bool animated = false;
            // To the sill (eased), facing the window
            for (float t = 0f; t < ToSillSeconds; t += Time.deltaTime)
            {
                if (body == null || !body.HealthController.IsAlive)
                {
                    Busy.Remove(z);
                    yield break;
                }
                // Shocked on its way to the sill: it stays where the lightning caught it
                if (ZombiesShock.Stopped(z))
                {
                    Busy.Remove(z);
                    yield break;
                }
                float k = Mathf.SmoothStep(0f, 1f, t / ToSillSeconds);
                body.Teleport(Vector3.Lerp(start, from, k), false);
                Face(z, to + Vector3.up * 1.2f);
                yield return null;
            }
            // The original's own climb-through (user, 2026-11-15): its clip, the body moved along it. The game's vault
            // and the arc below only if it can't run
            if (b != null && ZombiesTraverse.CanClimb)
            {
                Hold(z, 6f);
                bool climbed = false;
                bool sprinter = Pace.TryGetValue(z, out float climbPace) && climbPace > 1f;
                yield return ZombiesTraverse.Climb(z, b, from, to, sprinter, ok => climbed = ok);
                if (climbed)
                {
                    Hold(z, 0.05f);
                    LastGoal.Remove(z);
                    Busy.Remove(z);
                    yield break;
                }
            }
            // EFT's own vault over the sill (2026-11-08: the scripted arc read as floating); the arc below only when
            // EFT says no
            // Not for a crawler: EFT's vault (and its vault animation below) stand the body up, legless (the pack's crawl
            // fades out under them). It slides over on the arc, still crawling
            bool crawler = ZombiesCrawlers.Is(body);
            if (b != null && ZombiesVault.RealVault?.Value != false && !crawler)
            {
                Hold(z, 5f);
                bool vaulted = false;
                yield return ZombiesVault.Over(z, b, to, ok => vaulted = ok);
                if (vaulted)
                {
                    LastGoal.Remove(z);
                    ZombiesDebug.Log($"zombie vaulted in at {to}");
                    Busy.Remove(z);
                    yield break;
                }
                Hold(z, VaultSeconds + 0.2f);
            }
            if (VaultAnim?.Value != false && anim != null && !crawler)
            {
                try
                {
                    anim.SetVaultingHeight(SillHeight);
                    anim.SetVaultingLength(Vector3.Distance(from, to));
                    anim.SetVaultingSpeed(1f);
                    anim.SetDoVault(true);
                    anim.SetIsVaulting(true);
                    animated = true;
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"zombie vault animation failed: {e.Message}");
                }
            }
            // Over and down: eased along, lifted in the middle
            for (float t = 0f; t < VaultSeconds; t += Time.deltaTime)
            {
                if (body == null || !body.HealthController.IsAlive)
                    break;
                float k = Mathf.SmoothStep(0f, 1f, t / VaultSeconds);
                float lift = Mathf.Sin(Mathf.Clamp01(t / VaultSeconds) * Mathf.PI) * VaultHeight;
                body.Teleport(Vector3.Lerp(from, to, k) + Vector3.up * lift, false);
                Face(z, to + (to - from).normalized * 3f + Vector3.up * 1.2f);
                yield return null;
            }
            if (body != null && body.HealthController.IsAlive)
                body.Teleport(to, false);
            if (animated)
            {
                try
                {
                    anim.SetDoVault(false);
                    anim.SetIsVaulting(false);
                }
                catch
                {
                    // Left to the animator
                }
            }
            LastGoal.Remove(z);
            ZombiesDebug.Log($"zombie climbed in at {to}");
            Busy.Remove(z);
        }

        // Zombies never show a weapon: EFT's infected carry a melee item (its swing is the slap), so its model is hidden,
        // in the hands and on the body (and any gun a bot type came with)
        private static readonly EquipmentSlot[] WeaponSlots = { EquipmentSlot.Scabbard, EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };
        private static readonly HashSet<BotOwner> LoggedWeapons = new HashSet<BotOwner>();

        private static void HideWeapons(BotOwner z)
        {
            Player body = z?.GetPlayer;
            if (body == null)
                return;
            // Its first 15 s, then again only when its hands change, as a Fika client does below: two renderer searches
            // over every zombie's whole body twice a second made most of CheckZombies' garbage (2026-12-16)
            float now = Time.time;
            GameObject hands = body.HandsController?.ControllerGameObject;
            if (!HiddenSince.TryGetValue(body.ProfileId, out var seen))
                HiddenSince[body.ProfileId] = seen = (now, null);
            if (now - seen.first > 15f && hands == seen.hands)
                return;
            HideWeapons(body, z);
            HiddenSince[body.ProfileId] = (seen.first, hands);
        }

        private static readonly List<Renderer> FoundRenderers = new List<Renderer>();
        private static readonly List<MeshRenderer> FoundMeshes = new List<MeshRenderer>();

        private static float _nextHideAll;
        private static readonly HashSet<string> HiddenOnce = new HashSet<string>();

        /// <summary>
        /// Every game, host and Fika clients alike: no zombie it sees holds a weapon (only the host ran the hiding
        /// before, so a client saw the infected with their knives and guns). Once a second over every zombie.
        /// </summary>
        public static void HideAllZombieWeapons()
        {
            if (Time.time < _nextHideAll || !Comfort.Common.Singleton<GameWorld>.Instantiated)
                return;
            _nextHideAll = Time.time + 1f;
            // The host hides its own zombies' weapons as they spawn; only a Fika client needs this pass. A zombie can
            // arrive before Fika has given it its hands (a headless host: zombies came with melee weapons out, user
            // 2026-11-09), so each is looked at for its first 15 s and again whenever its hands change, not just once
            // (a full renderer walk on every zombie every second cost frames)
            if (ZombiesNet.IsHost)
                return;
            float now = Time.time;
            foreach (Player p in Comfort.Common.Singleton<GameWorld>.Instance.AllAlivePlayersList)
            {
                if (!ZombiesTeam.IsZombie(p))
                    continue;
                GameObject hands = p.HandsController?.ControllerGameObject;
                if (!HiddenSince.TryGetValue(p.ProfileId, out var seen))
                    HiddenSince[p.ProfileId] = seen = (now, null);
                if (now - seen.first > 15f && hands == seen.hands)
                    continue;
                HideWeapons(p, null);
                HiddenSince[p.ProfileId] = (seen.first, hands);
            }
        }

        // A Fika client: when it first saw each zombie, and the hands it last hid
        private static readonly Dictionary<string, (float first, GameObject hands)> HiddenSince = new Dictionary<string, (float, GameObject)>();

        private static void HideWeapons(Player body, BotOwner z)
        {
            if (body == null)
                return;
            int hidden = 0;
            try
            {
                GameObject hands = body.HandsController?.ControllerGameObject;
                if (hands != null)
                    hands.GetComponentsInChildren(true, FoundRenderers);
                else
                    FoundRenderers.Clear();
                foreach (Renderer r in FoundRenderers)
                        if (r.enabled)
                        {
                            r.enabled = false;
                            hidden++;
                        }
                // Anything else on the body that's a weapon (a melee model hung on a hand bone): by its own or a parent's name
                ((Component)body).GetComponentsInChildren(true, FoundMeshes);
                foreach (MeshRenderer r in FoundMeshes)
                    if (r.enabled && IsWeaponModel(r.transform))
                    {
                        r.enabled = false;
                        hidden++;
                    }
                foreach (PlayerBody.SlotView view in body.PlayerBody.SlotViews.GetValuesEnumerator())
                {
                    if (view == null || !WeaponSlots.Contains(view._equipmentSlot) || view.Model == null)
                        continue;
                    view.Model.GetComponentsInChildren(true, FoundRenderers);
                    foreach (Renderer r in FoundRenderers)
                        if (r.enabled)
                        {
                            r.enabled = false;
                            hidden++;
                        }
                }
            }
            catch (Exception e)
            {
                if (z == null || LoggedWeapons.Add(z))
                    ZombiesDebug.Log($"zombie weapon hiding failed: {e.Message}");
            }
            if (hidden > 0 && z != null && LoggedWeapons.Add(z))
                ZombiesDebug.Log($"zombie's weapon hidden ({hidden} meshes, hands: {body.HandsController?.Item?.LocalizedName() ?? "none"})");
        }

        private static bool IsWeaponModel(Transform t)
        {
            for (int i = 0; t != null && i < 6; i++, t = t.parent)
            {
                string n = t.name.ToLowerInvariant();
                if (n.StartsWith("weapon_") || n.Contains("knife") || n.Contains("melee") || n.Contains("axe") || n.Contains("machete") || n.Contains("sledge"))
                    return true;
            }
            return false;
        }

        private static void Despawn(BotOwner z)
        {
            try
            {
                if (z == null || z.IsDead)
                    return;
                // No LeaveData = a bot EFT never finished bringing in (or already took out): nothing to remove. It threw
                // a NullReferenceException warning each time (18 in one session)
                if (z.LeaveData == null)
                {
                    ZombiesDebug.Log("despawn skipped: the zombie has no LeaveData (not fully spawned, or already gone)");
                    return;
                }
                z.LeaveData.RemoveFromMap();
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies rounds: despawn failed: {e.Message} at {e.StackTrace?.Replace(System.Environment.NewLine, " | ")}");
            }
        }

        // The exfil swarm: who it brought, and how far the round had got before it
        private static readonly HashSet<BotOwner> SwarmSpawned = new HashSet<BotOwner>();
        private static int _swarmBase;
        private static bool _wasSwarm;

        /// <summary>
        /// The host: the exfil failed. The swarm's zombies still alive leave the map and the round goes back to its own
        /// count (as far as it had got when the lever was pulled).
        /// </summary>
        public static void EndSwarm()
        {
            int gone = 0;
            foreach (BotOwner z in SwarmSpawned.ToList())
            {
                if (z == null || !Alive.ContainsKey(z))
                    continue;
                Alive.Remove(z);
                Despawn(z);
                gone++;
            }
            SwarmSpawned.Clear();
            _spawnedThisRound = Math.Min(_spawnedThisRound, _swarmBase);
            _wasSwarm = false;
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: the exfil swarm's over: {gone} of its zombies left, back to round {Round}'s count ({_spawnedThisRound}/{_toSpawn} spawned)");
        }

        private static readonly Dictionary<BotOwner, float> SpawnedAt = new Dictionary<BotOwner, float>();
        private static float _fewSince = -1f;
        public static ConfigEntry<float> OutsideMost, LastFewMost, LeftBehind;

        // Left behind: no player within this (m), none sees it and none is in its zone
        private const float LeftBehindDistance = 35f, LeftBehindAfterSpawn = 6f, OutOfPlayDistance = 12f;
        private static readonly Dictionary<BotOwner, float> LeftSince = new Dictionary<BotOwner, float>();

        /// <summary>F12 / the host: straight to this round (the exfil's first, to test it).</summary>
        public static void JumpToRound(int round)
        {
            Round = Math.Max(0, round - 1);
            NextRound();
        }

        /// <summary>F12: every zombie gone now (the round counts them as killed).</summary>
        public static void KillAll()
        {
            foreach (BotOwner z in Alive.Keys.ToList())
                z?.GetPlayer?.ActiveHealthController?.Kill(EDamageType.Undefined);
        }

        // ---------- On screen: the round number (the original's red, Roman numerals to IX) ----------

        private static readonly string[] Roman = { "", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX" };

        /// <summary>the original's round number: Roman numerals up to IX, then the number.</summary>
        public static string RoundText(int round) => round > 0 && round < 10 ? Roman[round] : round.ToString();

        // The original's tally marks for rounds 1 to 10 (four strokes and the fifth across them), digits from 11
        private const int TallyUpTo = 10;
        private static Texture2D _stroke;

        public static void Draw()
        {
            if (Round <= 0 || Enabled?.Value != true)
                return;
            if (_style == null)
                _style = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Overflow };
                // EFT's own font when the game has it for IMGUI (user, 2026-11-11)
                if (ZombiesUi.DisplayImguiFont() != null)
                {
                    _style.font = ZombiesUi.DisplayImguiFont();
                    _style.fontStyle = FontStyle.Bold;
                }
            float baseK = Screen.height / 1080f * (CounterSize?.Value ?? 1f);
            // Round 1's intro: big in the middle, then gliding into the corner (ZombiesRoundFx)
            float middle = ZombiesRoundFx.Intro(out float scale);
            float k = baseK * scale;
            Vector2 size = CounterSize2(Round, k);
            Vector2 corner = CounterSize2(Round, baseK);
            // The corner: top right ("across" = gap from the right edge, "up" = how high, 1 = the top)
            var cornerPos = new Vector2(Screen.width * (1f - (CounterX?.Value ?? 0.02f)) - corner.x, Screen.height * (1f - (CounterY?.Value ?? 0.97f)));
            var middlePos = new Vector2((Screen.width - size.x) / 2f, (Screen.height - size.y) / 2f - Screen.height * 0.08f);
            float x = Mathf.Lerp(cornerPos.x, middlePos.x, middle), y = Mathf.Lerp(cornerPos.y, middlePos.y, middle);
            Color red = ZombiesRoundFx.Colour(new Color(0.75f, 0.05f, 0.05f)), shadow = new Color(0f, 0f, 0f, 0.7f);
            // Zombies left, under the round number in the corner (not while round 1's number is still in the middle)
            if (ShowLeft?.Value == true && middle <= 0.01f)
                DrawLeft(cornerPos.x + corner.x, cornerPos.y + corner.y, baseK, shadow);
            if (Round <= TallyUpTo)
            {
                DrawTally(Round, x + 3f * k, y + 3f * k, k, shadow);
                DrawTally(Round, x, y, k, red);
                return;
            }
            _style.fontSize = Mathf.RoundToInt(72f * k);
            string text = Round.ToString();
            _style.normal.textColor = shadow;
            GUI.Label(new Rect(x + 3f * k, y + 3f * k, size.x + 20f * k, 100f * k), text, _style);
            _style.normal.textColor = red;
            GUI.Label(new Rect(x, y, size.x + 20f * k, 100f * k), text, _style);
        }

        private static GUIStyle _leftStyle;
        private static int _leftShown = -1;
        private static readonly GUIContent LeftText = new GUIContent();

        // "N LEFT" right-aligned under the round counter's corner spot; nothing between rounds (0) or before a count
        private static void DrawLeft(float right, float top, float k, Color shadow)
        {
            int left = Left;
            if (left <= 0 || Event.current.type != EventType.Repaint)
                return;
            if (_leftStyle == null)
                _leftStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperRight, clipping = TextClipping.Overflow };
                // EFT's own font when the game has it for IMGUI (user, 2026-11-11)
                if (ZombiesUi.DisplayImguiFont() != null)
                {
                    _leftStyle.font = ZombiesUi.DisplayImguiFont();
                    _leftStyle.fontStyle = FontStyle.Bold;
                }
            if (left != _leftShown)
            {
                _leftShown = left;
                LeftText.text = left + (left == 1 ? " ZOMBIE LEFT" : " ZOMBIES LEFT");
            }
            _leftStyle.fontSize = Mathf.Max(10, Mathf.RoundToInt(22f * k));
            var r = new Rect(right - 400f * k, top - 6f * k, 400f * k, 30f * k);
            _leftStyle.normal.textColor = shadow;
            GUI.Label(new Rect(r.x + 2f * k, r.y + 2f * k, r.width, r.height), LeftText, _leftStyle);
            _leftStyle.normal.textColor = new Color(0.85f, 0.82f, 0.78f, 0.9f);
            GUI.Label(r, LeftText, _leftStyle);
        }

        // How much room the counter takes at this size (tally strokes, or digits)
        private static Vector2 CounterSize2(int round, float k)
        {
            if (round <= TallyUpTo)
            {
                float step = 17f * k, width = 8f * k, groupGap = 26f * k;
                int groups = (round - 1) / 5, inLast = (round - 1) % 5;
                float w = groups * (4 * step + groupGap) + (inLast >= 4 ? 3 * step + width + 10f * k : inLast * step + width);
                return new Vector2(w, 100f * k);
            }
            _style.fontSize = Mathf.RoundToInt(72f * k);
            Vector2 s = _style.CalcSize(new GUIContent(round.ToString()));
            return new Vector2(s.x, 100f * k);
        }

        private static void DrawTally(int count, float x, float y, float k, Color colour)
        {
            if (_stroke == null)
            {
                _stroke = new Texture2D(1, 1);
                _stroke.SetPixel(0, 0, Color.white);
                _stroke.Apply();
            }
            float height = 72f * k, width = 8f * k, step = 17f * k, groupGap = 26f * k;
            float top = y + 14f * k;
            Color before = GUI.color;
            GUI.color = colour;
            Matrix4x4 matrix = GUI.matrix;
            for (int i = 0; i < count; i++)
            {
                int group = i / 5, inGroup = i % 5;
                float gx = x + group * (4 * step + groupGap);
                if (inGroup < 4)
                {
                    // A stroke, a little crooked like it was painted (the same lean every frame)
                    float lean = Mathf.Sin(i * 12.9898f) * 4f;
                    float sx = gx + inGroup * step, cx = sx + width / 2f, cy = top + height / 2f;
                    GUIUtility.RotateAroundPivot(lean, new Vector2(cx, cy));
                    GUI.DrawTexture(new Rect(sx, top + Mathf.Sin(i * 7.31f) * 3f * k, width, height), _stroke);
                    GUI.matrix = matrix;
                }
                else
                {
                    // The fifth: across the four, corner to corner
                    float span = 3 * step + width, cx = gx + span / 2f, cy = top + height / 2f;
                    float length = Mathf.Sqrt(span * span + height * height) + 10f * k;
                    float angle = Mathf.Atan2(height, span + 10f * k) * Mathf.Rad2Deg;
                    GUIUtility.RotateAroundPivot(-angle - 10f, new Vector2(cx, cy));
                    GUI.DrawTexture(new Rect(cx - length / 2f, cy - width / 2f, length, width), _stroke);
                    GUI.matrix = matrix;
                }
            }
            GUI.color = before;
        }
    }
}
