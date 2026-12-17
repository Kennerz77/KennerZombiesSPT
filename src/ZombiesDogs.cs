using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Hellhound rounds, as in the original (user, 2026-12-09): round 5 and every 5th round after are dogs only.
    /// - The dog round starts with the original's dog-round music (the fog rolls in with it, eased, the sky's brightness
    ///   and the time of day untouched) and the announcer's "Fetch me their souls"; the dogs come as his voice ends
    ///   (user, 2026-12-09).
    /// - BO3's own numbers (scripts/zm/_zm_ai_dogs.gsc), a few more dogs (user, 2026-12-09: "a few more dogs per dog
    ///   round"): players x 8 dogs in the first two dog rounds, players x 10 after (BO3: 6 and 8);
    ///   at most players x 2 alive at once; 3 / 2.5 / 2 / 1.5 s between spawns (dog round 1 / 2 / 3 / 4+), less as the
    ///   round goes on; health 400 / 900 / 1300 / 1600. Each spawns at a map dog spot ("[Dog Spawn] ..." markers, Kino:
    ///   BO3's 84 dog_location structs) 10-25 m from the player it hunts, never at a barricade, in a lightning strike.
    /// - Dogs drop no power-ups; the last one killed drops a Max Ammo. The fog rolls out as the dog round ends, with the
    ///   original's dog-round end music.
    /// - Dogs among the zombies in normal rounds (user, 2026-12-09: from round 25) are off by default since 2026-12-12
    ///   (F12 "Dogs among zombies from round" 0): the Nova 6 crawlers take that place once the power is on.
    /// A dog is one of our zombie bots (the host's AI, health pool, points and Fika's sync all as for zombies) with the
    /// human body hidden and the original's hellhound (zombies.bundle zm_hellhound) drawn on it, its crawl pose under it
    /// (hit boxes low like the hound). The host says which bots are dogs (Msg.Dog); every game draws them.
    /// </summary>
    internal static class ZombiesDogs
    {
        private const string Section = "27. Hellhound rounds";
        private static ConfigEntry<bool> _on, _anywhere;
        private static ConfigEntry<int> _every, _mixFrom;
        private static ConfigEntry<float> _fog, _fogSeconds, _size, _turn, _blastDamage, _blastReach, _mist, _mistStart, _mixChance, _fogLead;
        private static ConfigEntry<Color> _mistColour;

        // Profile ids of this match's dogs (kept after death: the body stays hidden, its death isn't a zombie's)
        private static readonly HashSet<string> Ids = new HashSet<string>();

        public static void Bind(ConfigFile config)
        {
            _on = config.Bind(Section, "Dog rounds", true,
                "Hellhound rounds: every few rounds only dogs come (the original's dog rounds).");
            _anywhere = config.Bind(Section, "Dog rounds on maps without dog spots", false,
                "Dog rounds come only on maps with dog spawn spots (Kino's BO3 dog spots). On: every zombies map gets them (the dogs then come from the navmesh near the players).");
            _every = config.Bind(Section, "Dog round every (rounds)", 5, new ConfigDescription(
                "Round 5 and every 5th round after are dog rounds (the host's setting counts).", new AcceptableValueRange<int>(2, 20)));
            _fog = config.Bind(Section, "Dog round fog", 0.03f, new ConfigDescription(
                "How thick the fog that rolls in for a dog round gets (on top of the usual haze). 0 = no fog.", new AcceptableValueRange<float>(0f, 0.15f)));
            _mist = config.Bind(Section, "Dog round fog thickness", 0.06f, new ConfigDescription(
                "The dog round's fog through the whole map, inside and out (the camera's distance fog): about 20% at 5 m, 60% at 15 m at 0.06. 0 = none.",
                new AcceptableValueRange<float>(0f, 0.3f)));
            _mistColour = config.Bind(Section, "Dog round fog colour", new Color(0.3f, 0.31f, 0.34f, 1f),
                "The dog round fog's colour (a dim grey-blue keeps the map's darkness).");
            _mistStart = config.Bind(Section, "Dog round fog starts at (m)", 1.5f, new ConfigDescription(
                "No fog this close to you (your gun and hands stay clear).", new AcceptableValueRange<float>(0f, 10f)));
            _fogSeconds = config.Bind(Section, "Fog roll-in time (s)", 10f, new ConfigDescription(
                "How long the fog takes to roll in (from a few seconds before the dog round's music) and out (after the last dog).", new AcceptableValueRange<float>(1f, 30f)));
            _fogLead = config.Bind(Section, "Fog starts before the dog round (s)", 4f, new ConfigDescription(
                "The dog round's fog starts rolling in this long before the round (and its music) starts.", new AcceptableValueRange<float>(0f, 15f)));
            _size = config.Bind(Section, "Hound height (m)", 1.6f, new ConfigDescription(
                "How tall the hellhound stands, ears included (the model is fitted to this).", new AcceptableValueRange<float>(0.4f, 2f)));
            _blastDamage = config.Bind(Section, "Hound fire burst damage", 30f, new ConfigDescription(
                "A hellhound bursts into fire as it dies: the health it takes from a player right next to it (less further out; PHD Flopper: none). 0 = harmless.",
                new AcceptableValueRange<float>(0f, 150f)));
            _blastReach = config.Bind(Section, "Hound fire burst reach (m)", 2.2f, new ConfigDescription(
                "How close to a dying hellhound its fire burst reaches.", new AcceptableValueRange<float>(0.5f, 6f)));
            // Off by default (user, 2026-12-12: the Nova 6 crawlers join the rounds once the power is on, "which makes me
            // thing we should scratch adding dogs into the round mix later on"); a value still at the old default 25 moves
            _mixFrom = config.Bind(Section, "Dogs among zombies from round", 0, new ConfigDescription(
                "From this round on, a hellhound now and then comes with the zombies in a normal round (they drop power-ups as zombies do). 0 = never.",
                new AcceptableValueRange<int>(0, 100)));
            if (_mixFrom.Value == 25)
                _mixFrom.Value = 0;
            _mixChance = config.Bind(Section, "Dog chance among zombies", 0.08f, new ConfigDescription(
                "In those rounds, the chance that the next one to come is a hellhound (at most players x 2 dogs at once).",
                new AcceptableValueRange<float>(0f, 0.5f)));
            _turn = config.Bind(Section, "Hound turn (degrees)", 90f, new ConfigDescription(
                "Turns the hound model on its body, if it ever faces the wrong way.", new AcceptableValueRange<float>(-180f, 180f)));
        }

        private static bool _driver;

        public static void Clear()
        {
            if (!_driver && ZombiesPlugin.Instance != null)
            {
                _driver = true;
                ZombiesPlugin.Instance.gameObject.AddComponent<FogDriver>();
            }
            FogBack();
            Ids.Clear();
            _spots = null;
            _lastSpot = null;
            LastDeath = Vector3.zero;
            _fogMatch++;
            _fogFrom = _fogTo = 0f;
            _fogAt = -100f;
        }

        // ---------- Rules ----------

        private static int Every => Mathf.Max(2, _every?.Value ?? 5);

        /// <summary>This map has dog rounds: dog spawn spots placed (or F12 says every map).</summary>
        public static bool MapHasDogs => _on?.Value != false && (_anywhere?.Value == true || Spots().Count > 0);

        /// <summary>A dog round's place in the rounds (5, 10, 15...), whatever happens in it.</summary>
        public static bool IsDogSlot(int round) => round >= Every && round % Every == 0 && MapHasDogs;

        /// <summary>A hellhound round: a dog slot the exfil wasn't ordered for (the ordered exfil's round is zombies).</summary>
        public static bool IsDogRound(int round) => IsDogSlot(round) && ZombiesExfil.OrderedFor != round;

        /// <summary>The exfil was ordered for the coming round: no dog round, the fog goes.</summary>
        public static void NoDogsNext() => FogTo(0f);

        /// <summary>Which dog round this is: 1 for the first (round 5), 2 for the second...</summary>
        private static int DogRoundOf(int round) => Mathf.Max(1, round / Every);

        /// <summary>The dogs in a dog round (BO3: players x 6 in the first two, x 8 after; here a few more, 8 and 10).</summary>
        public static int Count(int round, int players) => Mathf.Max(1, players) * (DogRoundOf(round) <= 2 ? 8 : 10);

        /// <summary>A normal round late enough that a dog now and then comes with the zombies.</summary>
        public static bool Mixed(int round)
        {
            int from = _mixFrom?.Value ?? 0;
            return from > 0 && round >= from && MapHasDogs && !IsDogRound(round);
        }

        /// <summary>The chance the next one to come in a mixed round is a dog.</summary>
        public static float MixChance => _mixChance?.Value ?? 0.08f;

        /// <summary>The most dogs alive at once (BO3: valid players x 2).</summary>
        public static int AliveCap(int players) => Mathf.Max(1, players) * 2;

        /// <summary>The wait before the next dog (BO3's waiting_for_next_dog_spawn).</summary>
        public static float SpawnWait(int round, int spawned, int total)
        {
            int n = DogRoundOf(round);
            float wait = n == 1 ? 3f : n == 2 ? 2.5f : n == 3 ? 2f : 1.5f;
            wait -= total > 0 ? (float)spawned / total : 0f;
            return Mathf.Max(0.05f, wait);
        }

        /// <summary>A dog's health (BO3's dog_health_increase).</summary>
        public static float Health(int round)
        {
            int n = DogRoundOf(round);
            return n == 1 ? 400f : n == 2 ? 900f : n == 3 ? 1300f : 1600f;
        }

        public static bool Is(Player p) => p != null && Ids.Contains(p.ProfileId);

        public static bool Is(BotOwner z) => z != null && Is(z.GetPlayer);

        /// <summary>Where the last dog died (the host drops the round's Max Ammo there).</summary>
        public static Vector3 LastDeath { get; private set; }

        // ---------- The fog ----------

        private static float _fogFrom, _fogTo, _fogAt = -100f;

        /// <summary>How far the dog-round fog has rolled in right now: 0 none, 1 all the way.</summary>
        public static float FogAmount
        {
            get
            {
                float k = Mathf.Clamp01((Time.time - _fogAt) / Mathf.Max(0.1f, _fogSeconds?.Value ?? 10f));
                return Mathf.Lerp(_fogFrom, _fogTo, k * k * (3f - 2f * k));
            }
        }

        /// <summary>The dog-round fog's share of the world fog right now (added by ZombiesLook, where the camera has it).</summary>
        public static float Fog => FogAmount * (_fog?.Value ?? 0.03f);

        private static void FogTo(float target)
        {
            target = target > 0f ? 1f : 0f;
            if (Mathf.Approximately(target, _fogTo))
                return;
            _fogFrom = FogAmount;
            _fogTo = target;
            _fogAt = Time.time;
        }

        // ---------- The fog through the whole map (every game) ----------
        // Kino's camera has no world fog (TOD_Scattering) at all, so the dog round's fog never showed (user, 2026-12-09:
        // "the fog didnt roll in"). EFT's camera carries Unity's GlobalFog image effect, which fogs by depth from the
        // scene's fog settings: indoors and out, the sky too. While the dog fog is in, those settings are ours (exp2,
        // the thickness above, kept off the first metres for the gun), put back as it rolls out.
        private static Behaviour _globalFog;
        private static Camera _fogCam;
        private static bool _fogOurs, _rsFog, _gfEnabled, _gfDistance, _gfHeight, _gfRadial;
        private static FogMode _rsMode;
        private static float _rsDensity, _gfStart;
        private static Color _rsColour;

        [DefaultExecutionOrder(32050)]
        internal sealed class FogDriver : MonoBehaviour
        {
            private void LateUpdate() => CameraFog();

            private void OnDestroy() => FogBack();
        }

        private static void CameraFog()
        {
            float amount = ZombiesMatch.Active ? FogAmount : 0f;
            float thick = (_mist?.Value ?? 0.06f) * amount;
            if (thick <= 0.0005f)
            {
                FogBack();
                return;
            }
            Camera cam = Camera.main;
            if (cam == null)
                return;
            if (cam != _fogCam)
            {
                FogBack();
                _fogCam = cam;
                _globalFog = null;
                foreach (Behaviour b in cam.GetComponents<Behaviour>())
                    if (b != null && b.GetType().Name == "GlobalFog")
                        _globalFog = b;
                ZombiesDebug.Log($"dog fog: camera {cam.name}, {(_globalFog != null ? "its GlobalFog" : "no GlobalFog (scene fog only)")}");
            }
            if (!_fogOurs)
            {
                _fogOurs = true;
                _rsFog = RenderSettings.fog;
                _rsMode = RenderSettings.fogMode;
                _rsDensity = RenderSettings.fogDensity;
                _rsColour = RenderSettings.fogColor;
                if (_globalFog != null)
                {
                    _gfEnabled = _globalFog.enabled;
                    _gfDistance = GfGet("distanceFog", true);
                    _gfHeight = GfGet("heightFog", false);
                    _gfRadial = GfGet("useRadialDistance", false);
                    _gfStart = GfGet("startDistance", 0f);
                }
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = thick;
            RenderSettings.fogColor = _mistColour?.Value ?? new Color(0.3f, 0.31f, 0.34f, 1f);
            if (_globalFog != null)
            {
                _globalFog.enabled = true;
                GfSet("distanceFog", true);
                GfSet("heightFog", false);
                GfSet("useRadialDistance", true);
                GfSet("startDistance", _mistStart?.Value ?? 1.5f);
            }
        }

        private static void FogBack()
        {
            if (!_fogOurs)
                return;
            _fogOurs = false;
            RenderSettings.fog = _rsFog;
            RenderSettings.fogMode = _rsMode;
            RenderSettings.fogDensity = _rsDensity;
            RenderSettings.fogColor = _rsColour;
            if (_globalFog != null)
            {
                GfSet("distanceFog", _gfDistance);
                GfSet("heightFog", _gfHeight);
                GfSet("useRadialDistance", _gfRadial);
                GfSet("startDistance", _gfStart);
                _globalFog.enabled = _gfEnabled;
            }
        }

        private static T GfGet<T>(string field, T fallback)
        {
            try
            {
                var f = HarmonyLib.AccessTools.Field(_globalFog.GetType(), field);
                return f != null ? (T)f.GetValue(_globalFog) : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static void GfSet(string field, object value)
        {
            try
            {
                HarmonyLib.AccessTools.Field(_globalFog.GetType(), field)?.SetValue(_globalFog, value);
            }
            catch
            {
            }
        }

        /// <summary>
        /// A round has ended (every game): a dog round's end rolls the fog out. True when the round that ended was a dog
        /// round (its own end music then).
        /// </summary>
        public static bool RoundEnded(int round)
        {
            if (IsDogRound(round))
                FogTo(0f);
            return IsDogRound(round);
        }

        private static int _fogMatch;

        /// <summary>
        /// A round has ended with the next starting in `untilNext` s (every game): a dog round next starts its fog rolling
        /// a few seconds before it (user, 2026-12-09: with the music it came "a tad" late).
        /// </summary>
        public static void FogAhead(int round, float untilNext)
        {
            if (!IsDogRound(round + 1) || ZombiesPlugin.Instance == null)
                return;
            ZombiesPlugin.Instance.StartCoroutine(FogLater(round + 1, Mathf.Max(0f, untilNext - (_fogLead?.Value ?? 4f)), _fogMatch));
        }

        private static System.Collections.IEnumerator FogLater(int dogRound, float wait, int match)
        {
            yield return new WaitForSeconds(wait);
            // Still this match, and still a dog round coming (the exfil wasn't ordered for it meanwhile)
            if (match == _fogMatch && ZombiesRounds.Round == dogRound - 1 && IsDogRound(dogRound))
                FogTo(1f);
        }

        /// <summary>
        /// A round starts (every game): a dog round's fog rolls in with its music (if it hasn't started already) (user, 2026-12-09: "should roll in when
        /// the dog round guitar riff starts playing"; it used to start at the end of the round before); gone otherwise.
        /// </summary>
        public static void RoundStarted(int round) => FogTo(IsDogRound(round) ? _fog?.Value ?? 0.03f : 0f);

        // ---------- Where they spawn (host) ----------

        private static List<Vector3> _spots;
        private static Vector3? _lastSpot;
        private const float SpotNear = 10f, SpotFar = 25f;

        private static List<Vector3> Spots()
        {
            if (_spots != null)
                return _spots;
            _spots = new List<Vector3>();
            foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>())
                if (t != null && t.name.StartsWith("[Dog Spawn]"))
                    _spots.Add(t.position);
            ZombiesPlugin.Log.LogInfo($"Zombies dogs: {_spots.Count} dog spawn spot(s) on the map{(_spots.Count == 0 ? " (dogs come from the navmesh 10-25 m from a player)" : "")}");
            return _spots;
        }

        /// <summary>
        /// A dog's spawn spot for the player it hunts (BO3's dog_spawn_factory_logic): a random open dog spot 10-25 m
        /// away, not the last one used; else the nearest open one past 6 m; with none on the map, a navmesh point 10-25 m
        /// away out of the players' sight.
        /// </summary>
        public static Vector3? Spot(Vector3 target, List<Player> players)
        {
            var open = Spots().Where(s => ZombiesZones.IsOpenAt(s)).ToList();
            if (open.Count > 0)
            {
                var ring = open.Where(s => { float d = Vector3.Distance(s, target); return d > SpotNear && d < SpotFar; })
                    .Where(s => !_lastSpot.HasValue || Vector3.Distance(s, _lastSpot.Value) > 0.5f).ToList();
                Vector3 pick = ring.Count > 0 ? ring[UnityEngine.Random.Range(0, ring.Count)]
                    : open.Where(s => Vector3.Distance(s, target) > 6f).OrderBy(s => Vector3.Distance(s, target)).DefaultIfEmpty(open[0]).First();
                _lastSpot = pick;
                return pick;
            }
            for (int tries = 0; tries < 24; tries++)
            {
                Vector2 dir = UnityEngine.Random.insideUnitCircle.normalized * UnityEngine.Random.Range(SpotNear, SpotFar);
                Vector3 p = target + new Vector3(dir.x, 0f, dir.y);
                if (!UnityEngine.AI.NavMesh.SamplePosition(p, out UnityEngine.AI.NavMeshHit hit, 3f, UnityEngine.AI.NavMesh.AllAreas))
                    continue;
                if (!UnityEngine.AI.NavMesh.SamplePosition(target, out UnityEngine.AI.NavMeshHit at, 3f, UnityEngine.AI.NavMesh.AllAreas))
                    return hit.position;
                var path = new UnityEngine.AI.NavMeshPath();
                if (!UnityEngine.AI.NavMesh.CalculatePath(hit.position, at.position, UnityEngine.AI.NavMesh.AllAreas, path)
                    || path.status != UnityEngine.AI.NavMeshPathStatus.PathComplete)
                    continue;
                bool seen = players.Any(pl => pl != null && !Physics.Linecast(pl.Transform.position + Vector3.up * 1.5f, hit.position + Vector3.up * 0.6f,
                    LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"), QueryTriggerInteraction.Ignore));
                if (seen && tries < 16)
                    continue;
                return hit.position;
            }
            return null;
        }

        // ---------- The spawn's lightning ball (every game) ----------

        /// <summary>How long the lightning ball crackles before the dog drops out of it.</summary>
        // zm_dog_prespawn builds up to its loudest until ~2.0 s, then falls away: the strike lands there (user,
        // 2026-12-09: the spawn "should be a smidgen longer"; it was 1.4 s)
        public const float BallSeconds = 2f;

        /// <summary>The host: a dog is coming at this spot (the ball here and on every game), the dog itself just after.</summary>
        public static void Warn(Vector3 at)
        {
            Coming(at);
            if (ZombiesNet.Online)
                ZombiesNet.DogFx(at);
        }

        /// <summary>A dog is coming here: the original's ball of lightning in a cloud, with its build-up crackle.</summary>
        public static void Coming(Vector3 at)
        {
            try
            {
                ZombiesDogFx.Ball(at, BallSeconds);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"dog ball fx: {e.Message}");
            }
            ZombiesSounds.At("zm_dog_prespawn", at + Vector3.up * 0.7f, 1f, 45f);
        }

        // ---------- Marking (every game) ----------

        /// <summary>The host: a new bot is a dog. Its health, then every game draws it.</summary>
        public static void MadeOnHost(Player dog)
        {
            if (dog == null)
                return;
            Make(dog);
            ZombiesHealth.SetPool(dog, Health(ZombiesRounds.Round) * Mathf.Max(0.1f, ZombiesRounds.Toughness?.Value ?? 1f));
            if (ZombiesNet.Online)
                ZombiesNet.Dog(dog.ProfileId);
        }

        /// <summary>The host said this bot is a dog.</summary>
        public static void MakeRemote(string profileId)
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world == null || string.IsNullOrEmpty(profileId))
                return;
            foreach (Player p in world.AllAlivePlayersList)
                if (p != null && p.ProfileId == profileId)
                {
                    Make(p);
                    return;
                }
            // Not here yet (the message beat the bot): looked for again shortly
            ZombiesPlugin.Instance.StartCoroutine(MakeLater(profileId));
        }

        private static System.Collections.IEnumerator MakeLater(string profileId)
        {
            for (int i = 0; i < 20; i++)
            {
                yield return new WaitForSeconds(0.25f);
                Player p = Singleton<GameWorld>.Instance?.AllAlivePlayersList.FirstOrDefault(x => x != null && x.ProfileId == profileId);
                if (p != null)
                {
                    Make(p);
                    yield break;
                }
            }
        }

        private static void Make(Player dog)
        {
            if (!Ids.Add(dog.ProfileId))
                return;
            // Its hit boxes low like the hound: the zombie pack's crawl pose under it
            ZombiesAnim.SetCrawling(dog, true);
            if (dog.GetComponent<HoundLook>() == null)
                dog.gameObject.AddComponent<HoundLook>().Init(dog);
        }

        private static bool _hooked;

        public static void Start()
        {
            Clear();
            if (MapHasDogs)
                Warm();
            if (_hooked)
                return;
            _hooked = true;
            Player.OnPlayerDeadStatic += OnDead;
        }

        private static void OnDead(Player victim, IPlayer aggressor, DamageInfo damage, EBodyPart part)
        {
            if (Is(victim))
                LastDeath = victim.Transform.position;
        }

        /// <summary>A dog's bite (the host's slap, every game): its attack lunge and snarl in place of a zombie's swing.</summary>
        public static void Bite(Player dog) => dog?.GetComponent<HoundLook>()?.Bite();

        /// <summary>A dog round's start (every game, after its music starts): the announcer's "Fetch me their souls" 1 s in.</summary>
        public static void Souls() => ZombiesPlugin.Instance.StartCoroutine(SoulsLater());

        private static System.Collections.IEnumerator SoulsLater()
        {
            yield return new WaitForSeconds(1f);
            ZombiesSounds.Head("zm_dog_souls", 1f);
        }

        // When the announcer's voice in zm_dog_souls ends (measured: loud to ~4 s, then only its 6 s reverb tail)
        private const float SoulsVoiceEnds = 3.8f;

        /// <summary>
        /// How long a dog round's start takes (no dog before it's done): until the announcer's "Fetch me their souls" is
        /// just about done (user, 2026-12-09: "as soon as the voice finishes or is about to finish saying fetch me their
        /// souls is when dogs start spawning"). The first lightning ball then; the music plays on under it.
        /// </summary>
        public static float StartLength => 1f + SoulsVoiceEnds;

        /// <summary>
        /// The first dog death's fire burst cost a 40 ms frame (the game log, 2026-12-09; once, first use). One burst far
        /// under the map at the match start pays it then.
        /// </summary>
        private static void Warm()
        {
            try
            {
                Vector3 away = new Vector3(0f, -2000f, 0f);
                ZombiesDogFx.Fire(away);
                ZombiesAltAmmo.FlamesAt(away, 0.2f);
                ZombiesSounds.Clip("zm_dog_exp_0");
                ZombiesSounds.Clip("zm_dog_spirit_0");
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"dog fx warm-up: {e.Message}");
            }
        }

        public static float Height => _size?.Value ?? 1.6f;
        public static float Turn => _turn?.Value ?? 90f;

        /// <summary>
        /// The hellhound drawn on a dog bot (every game): the human body and its gear hidden, the hound at its feet facing
        /// its way, its run / trot / idle by its speed, its bite, a leap when it drops or climbs, its sounds; on death its
        /// death throw, then it bursts into fire and is gone.
        /// </summary>
        [DefaultExecutionOrder(32020)]
        internal sealed class HoundLook : MonoBehaviour
        {
            private Player _p;
            private GameObject _hound;
            private Animator _anim;
            private Transform _origin, _mainRoot;
            private Vector3 _originRest, _mainRootRest;
            private readonly List<Renderer> _hidden = new List<Renderer>();
            private HashSet<Renderer> _own = new HashSet<Renderer>();
            private float _nextHide, _nextStep, _nextVox, _busyUntil, _speed, _lastY;
            private Vector3 _lastPos;
            private string _state;
            private bool _dead;
            private AudioSource _loop;

            public void Init(Player p)
            {
                _p = p;
                _lastPos = p.Transform.position;
                _lastY = _lastPos.y;
                GameObject prefab = ZombiesAssets.Model("zm_hellhound");
                if (prefab == null)
                {
                    ZombiesPlugin.Log.LogWarning("Zombies dogs: zombies.bundle has no zm_hellhound: the dog shows as a crawling zombie");
                    return;
                }
                ZombiesBodyReset.Remember(p);
                _hound = Instantiate(prefab, p.Transform.Original, false);
                _hound.name = "zm_hellhound";
                _hound.transform.localPosition = Vector3.zero;
                _hound.transform.localRotation = Quaternion.Euler(0f, Turn, 0f);
                _own = new HashSet<Renderer>(_hound.GetComponentsInChildren<Renderer>(true));
                // Fitted to its height (the model comes in far bigger than the original's dog: 3.9 m tall as made)
                float made = 0f;
                foreach (Renderer r in _own)
                {
                    Mesh m = r is SkinnedMeshRenderer sk ? sk.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                    if (m != null)
                        made = Mathf.Max(made, m.bounds.max.y * r.transform.lossyScale.y / Mathf.Max(0.0001f, _hound.transform.lossyScale.y));
                }
                float k = made > 0.05f ? Height / made : 0.25f;
                _hound.transform.localScale = Vector3.one * k;
                foreach (Transform t in _hound.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name == "tag_origin")
                        _origin = t;
                    else if (t.name == "j_mainroot")
                        _mainRoot = t;
                }
                if (_origin != null)
                    _originRest = _origin.localPosition;
                if (_mainRoot != null)
                    _mainRootRest = _mainRoot.localPosition;
                _anim = _hound.GetComponentInChildren<Animator>();
                if (_anim != null)
                {
                    _anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    _anim.applyRootMotion = false;
                }
                MakeBoxes();
                Play("idle");
                Hide();
                // The original's spawn: a lightning strike where it appears, its crack and the hound's arrival
                Vector3 at = p.Transform.position;
                try { ZombiesDogFx.Strike(at); }
                catch (Exception e) { ZombiesDebug.Log($"dog spawn strike: {e.Message}"); }
                ZombiesSounds.At("zm_dog_strike", at, 1f, 60f);
                ZombiesSounds.At("zm_dog_spawn", at, 0.9f, 40f);
                // Its breathing, panting growl, riding with it
                AudioClip loop = ZombiesSounds.Clip("zm_dog_loop_#");
                if (loop != null)
                {
                    var go = new GameObject("zm_dog_loop");
                    go.transform.SetParent(p.Transform.Original, false);
                    go.transform.localPosition = Vector3.up * 0.6f;
                    _loop = go.AddComponent<AudioSource>();
                    _loop.clip = loop;
                    _loop.loop = true;
                    _loop.spatialBlend = 1f;
                    _loop.rolloffMode = AudioRolloffMode.Linear;
                    _loop.minDistance = 1.5f;
                    _loop.maxDistance = 18f;
                    _loop.volume = 0.45f * ZombiesSounds.Volume(ZombiesSounds.Group.Zombies);
                    _loop.time = UnityEngine.Random.Range(0f, Mathf.Max(0f, loop.length - 0.1f));
                    _loop.Play();
                }
                _nextVox = Time.time + UnityEngine.Random.Range(1f, 3f);
                ZombiesDebug.Log($"dog drawn on {p.ProfileId} at {at} (model {made:0.00} m tall as made, x{k:0.000})");
            }

            // Everything of the human body and its gear out of sight (the game can bring a renderer back, and gore adds new
            // ones: looked over again every half second)
            /// <summary>The human body put out again (EFT's culling turns it back on as the bot comes into view: ZombiesNova).</summary>
            internal void KeepHidden()
            {
                for (int i = 0; i < _hidden.Count; i++)
                    if (_hidden[i] != null)
                        _hidden[i].forceRenderingOff = true;
            }

            private void Hide()
            {
                if (_p == null)
                    return;
                _hidden.Clear();
                foreach (Renderer r in _p.GetComponentsInChildren<Renderer>(true))
                    if (r != null && !_own.Contains(r))
                        _hidden.Add(r);
                foreach (Renderer r in _hidden)
                    r.forceRenderingOff = true;
                if (!_dead)
                    Shorten();
            }

            // ---------- Its body: hit boxes and capsule the hound's shape ----------

            // The bot's own hit colliders (EFT's, so damage, head shots and Fika's hit sync stay as they are), each laid
            // along a stretch of the hound's skeleton and sized to it: head, neck, chest, belly, the four legs
            private struct HitBox
            {
                public BodyPartCollider Part;
                public Transform At;
                public Transform From, To;
                public float Radius;
            }

            private readonly List<HitBox> _boxes = new List<HitBox>();

            // Which stretch of the hound each of EFT's hit colliders takes, and its radius on a 0.95 m hound
            private static bool Stretch(EBodyPartColliderType type, out string from, out string to, out float radius)
            {
                radius = 0.05f;
                from = to = null;
                switch (type)
                {
                    case EBodyPartColliderType.HeadCommon: from = "j_head"; to = "j_nose"; radius = 0.12f; break;
                    case EBodyPartColliderType.ParietalHead:
                    case EBodyPartColliderType.BackHead:
                    case EBodyPartColliderType.Ears:
                    case EBodyPartColliderType.Eyes:
                    case EBodyPartColliderType.Jaw: from = "j_head"; to = "j_nose"; radius = 0.1f; break;
                    case EBodyPartColliderType.NeckFront:
                    case EBodyPartColliderType.NeckBack: from = "j_neck"; to = "j_head"; radius = 0.09f; break;
                    case EBodyPartColliderType.RibcageUp:
                    case EBodyPartColliderType.SpineTop:
                    case EBodyPartColliderType.RightSideChestUp:
                    case EBodyPartColliderType.LeftSideChestUp: from = "j_spine3"; to = "j_neck"; radius = 0.16f; break;
                    case EBodyPartColliderType.RibcageLow:
                    case EBodyPartColliderType.RightSideChestDown:
                    case EBodyPartColliderType.LeftSideChestDown: from = "j_spine2"; to = "j_spine3"; radius = 0.15f; break;
                    case EBodyPartColliderType.SpineDown:
                    case EBodyPartColliderType.Pelvis:
                    case EBodyPartColliderType.PelvisBack: from = "j_pelvis"; to = "j_spine2"; radius = 0.13f; break;
                    case EBodyPartColliderType.LeftUpperArm: from = "j_shoulder_le"; to = "j_elbow_le"; radius = 0.055f; break;
                    case EBodyPartColliderType.LeftForearm: from = "j_elbow_le"; to = "j_wrist_le"; radius = 0.045f; break;
                    case EBodyPartColliderType.RightUpperArm: from = "j_shoulder_ri"; to = "j_elbow_ri"; radius = 0.055f; break;
                    case EBodyPartColliderType.RightForearm: from = "j_elbow_ri"; to = "j_wrist_ri"; radius = 0.045f; break;
                    case EBodyPartColliderType.LeftThigh: from = "j_hip_le"; to = "j_knee_le"; radius = 0.065f; break;
                    case EBodyPartColliderType.LeftCalf: from = "j_knee_le"; to = "j_ankle_le"; radius = 0.045f; break;
                    case EBodyPartColliderType.RightThigh: from = "j_hip_ri"; to = "j_knee_ri"; radius = 0.065f; break;
                    case EBodyPartColliderType.RightCalf: from = "j_knee_ri"; to = "j_ankle_ri"; radius = 0.045f; break;
                    default: return false;
                }
                return true;
            }

            private void MakeBoxes()
            {
                _boxes.Clear();
                BodyPartCollider[] parts = _p.PlayerBones?.BodyPartColliders;
                if (parts == null || _hound == null)
                    return;
                var bones = new Dictionary<string, Transform>();
                foreach (Transform t in _hound.GetComponentsInChildren<Transform>(true))
                    if (!bones.ContainsKey(t.name))
                        bones[t.name] = t;
                float grow = Height / 0.95f;
                int made = 0, skipped = 0;
                foreach (BodyPartCollider part in parts)
                {
                    if (part == null || part.Collider == null)
                        continue;
                    if (!Stretch(part.BodyPartColliderType, out string from, out string to, out float radius)
                        || !bones.TryGetValue(from, out Transform a) || !bones.TryGetValue(to, out Transform b))
                    {
                        // No place on a dog: out of the way
                        part.Collider.enabled = false;
                        skipped++;
                        continue;
                    }
                    _boxes.Add(new HitBox { Part = part, At = part.Collider.transform, From = a, To = b, Radius = radius * grow });
                    made++;
                }
                // Parents first: a collider on a bone moves the colliders on the bones under it
                _boxes.Sort((x, y) => Depth(x.At).CompareTo(Depth(y.At)));
                Place(true);
                ZombiesDebug.Log($"dog hit boxes: {made} laid on the hound, {skipped} put away");
            }

            private static int Depth(Transform t)
            {
                int d = 0;
                for (; t != null; t = t.parent)
                    d++;
                return d;
            }

            // Each collider along its stretch (its long axis on the stretch), sized once to the stretch's length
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

            // The bot's movement capsule cut to the hound's height (a standing man's body otherwise: players bumped into
            // an invisible upright shape). Its feet stay where they were. Put back here if the game resets it
            private void Shorten()
            {
                ICharacterController cc = _p.CharacterController;
                if (cc == null)
                    return;
                float h = Mathf.Max(cc.radius * 2f + 0.02f, Height * 0.85f);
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

            public void Bite()
            {
                if (_dead)
                    return;
                Play(UnityEngine.Random.value < 0.5f ? "attack" : "attack_low", 0.08f);
                _busyUntil = Time.time + 0.9f;
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                if (me != null && Vector3.Distance(me.Transform.position, _p.Transform.position) < 30f)
                {
                    ZombiesSounds.At("zm_dog_attack_#", _p.Transform.position + Vector3.up * 0.6f, 0.95f, 25f);
                    ZombiesSounds.At("zm_dog_chomp_#", _p.Transform.position + Vector3.up * 0.6f, 0.8f, 15f);
                }
                _nextVox = Time.time + UnityEngine.Random.Range(1.5f, 3f);
            }

            private void Update()
            {
                if (_p == null)
                {
                    Destroy(this);
                    return;
                }
                if (Time.time >= _nextHide)
                {
                    _nextHide = Time.time + 0.5f;
                    Hide();
                }
                if (_dead || _hound == null)
                    return;
                if (_p.HealthController == null || !_p.HealthController.IsAlive)
                {
                    Die();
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
                // A big step up or down (a ledge, a link; steeper than any stairs): the original's jump up / down
                if (Time.time >= _busyUntil && Mathf.Abs(vy) > 2.5f && Mathf.Abs(vy) > 1.2f * flat.magnitude / dt)
                {
                    Play(vy > 0f ? "jump_up" : "jump_down", 0.05f);
                    _busyUntil = Time.time + 0.6f;
                }
                if (Time.time >= _busyUntil)
                {
                    if (_speed > 3f)
                        Play("run");
                    else if (_speed > 0.5f)
                        Play("trot");
                    else
                        Play("idle");
                }
                if (_anim != null)
                    // (the run's legs at 1x match 4.6 m/s: at 6 they lagged the ground, user 2026-12-13: "their running anim
                    // feels a bit slow for their speed")
                    _anim.speed = _state == "run" ? Mathf.Clamp(_speed / 4.6f, 0.8f, 2f)
                        : _state == "trot" ? Mathf.Clamp(_speed / 2f, 0.6f, 1.4f) : 1f;
                Sounds(pos);
            }

            private void Sounds(Vector3 pos)
            {
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                if (me == null)
                    return;
                float d = Vector3.Distance(me.Transform.position, pos);
                if (d > 35f)
                    return;
                if (_speed > 0.5f && Time.time >= _nextStep)
                {
                    _nextStep = Time.time + (_speed > 3f ? 0.24f : 0.42f);
                    ZombiesSounds.At("zm_dog_step_#", pos, 0.45f, 14f);
                }
                if (Time.time >= _nextVox)
                {
                    _nextVox = Time.time + UnityEngine.Random.Range(2.5f, 5f);
                    ZombiesSounds.At(d < 6f ? "zm_dog_close_#" : "zm_dog_move_#", pos + Vector3.up * 0.6f, 0.8f, 30f);
                }
            }

            // After the animator: the hound kept on its body (the original's anims carry their own travel forward, which
            // would walk the model away from the bot): its origin at rest, its main root only bobbing up and down
            private void LateUpdate()
            {
                if (_hound == null)
                    return;
                if (_origin != null)
                    _origin.localPosition = _originRest;
                if (_mainRoot != null && _mainRoot.parent != null)
                {
                    Vector3 delta = _mainRoot.parent.TransformVector(_mainRoot.localPosition - _mainRootRest);
                    Vector3 up = _hound.transform.up;
                    Vector3 keep = _dead ? Vector3.zero : up * Vector3.Dot(delta, up);
                    _mainRoot.localPosition = _mainRootRest + _mainRoot.parent.InverseTransformVector(keep);
                }
                if (!_dead)
                    Place(false);
            }

            // Shot dead: its death throw where it stands (the bot's own body falls hidden), then the original's fiery
            // burst and it's gone
            private void Die()
            {
                _dead = true;
                // The hidden body left behind takes no more bullets
                foreach (HitBox box in _boxes)
                    if (box.Part != null && box.Part.Collider != null)
                        box.Part.Collider.enabled = false;
                if (_loop != null)
                    Destroy(_loop.gameObject);
                Vector3 at = _p.Transform.position;
                _hound.transform.SetParent(null, true);
                string[] deaths = { "death_front", "death_back", "death_left", "death_right" };
                Play(deaths[UnityEngine.Random.Range(0, deaths.Length)], 0.05f);
                if (_anim != null)
                    _anim.speed = 1f;
                ZombiesSounds.At("zm_dog_death_#", at + Vector3.up * 0.6f, 0.9f, 30f);
                ZombiesPlugin.Instance.StartCoroutine(Burst(_hound, at));
                _hound = null;
            }

            // The original: a hellhound explodes as it dies (dog_explode_fx: the "dog_gib" fireball and
            // zmb_hellhound_explode), the fire dogs singeing anyone right next to them
            private static System.Collections.IEnumerator Burst(GameObject hound, Vector3 at)
            {
                yield return new WaitForSeconds(0.12f);
                Vector3 mid = at + Vector3.up * 0.5f;
                ZombiesSounds.At("zm_dog_exp_#", mid, 1f, 40f);
                ZombiesSounds.At("zm_dog_spirit_#", mid, 0.8f, 30f);
                Flash(mid, new Color(1f, 0.45f, 0.1f), 8f, 0.8f);
                try
                {
                    // Our own fireball (EFT's grenade effect cost a 35 ms frame on every death)
                    ZombiesDogFx.Fire(at);
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"hound burst fx: {e.Message}");
                }
                ZombiesAltAmmo.FlamesAt(at + Vector3.up * 0.25f, 1.6f);
                Singe(mid);
                // Gone in the flames
                float t = 0f;
                Vector3 scale = hound != null ? hound.transform.localScale : Vector3.one;
                while (hound != null && t < 0.15f)
                {
                    t += Time.deltaTime;
                    hound.transform.localScale = scale * (1f - t / 0.15f);
                    yield return null;
                }
                if (hound != null)
                    Destroy(hound);
            }

            // Each game burns its own player: close to the burst (and not behind a wall), the health it takes falls off from
            // the full amount next to it to a third at the edge. PHD Flopper shrugs it off
            private static void Singe(Vector3 mid)
            {
                float most = _blastDamage?.Value ?? 30f, reach = _blastReach?.Value ?? 2.2f;
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                if (most <= 0f || me == null || !me.HealthController.IsAlive || ZombiesPhd.Has)
                    return;
                Vector3 chest = me.Transform.position + Vector3.up * 1.1f;
                float d = Vector3.Distance(chest, mid);
                if (d > reach + 0.6f)
                    return;
                if (Physics.Linecast(mid, chest, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"), QueryTriggerInteraction.Ignore))
                    return;
                float damage = most * Mathf.Lerp(1f, 1f / 3f, Mathf.Clamp01((d - 0.6f) / reach));
                ZombiesPlugin.Log.LogInfo($"Zombies: singed by a hellhound's burst at {d:0.0} m (-{damage:0})");
                ZombiesSlaps.Hit(me, false, damage);
            }

            private void OnDestroy()
            {
                if (_hound != null)
                    Destroy(_hound);
                if (_loop != null)
                    Destroy(_loop.gameObject);
            }
        }

        // A short flash of light (the spawn strike's blue, the death burst's fire)
        private static void Flash(Vector3 at, Color colour, float range, float seconds)
        {
            var go = new GameObject("zm_dog_flash");
            go.transform.position = at;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = colour;
            l.range = range;
            l.intensity = 6f;
            l.shadows = LightShadows.None;
            ZombiesPlugin.Instance.StartCoroutine(FadeLight(l, seconds));
        }

        private static System.Collections.IEnumerator FadeLight(Light l, float seconds)
        {
            float start = Time.time;
            while (l != null && Time.time - start < seconds)
            {
                l.intensity = Mathf.Lerp(6f, 0f, (Time.time - start) / seconds);
                yield return null;
            }
            if (l != null)
                Destroy(l.gameObject);
        }

        private static void Destroy(UnityEngine.Object o) => UnityEngine.Object.Destroy(o);
    }
}
