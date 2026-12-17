using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies map's teleporter, Kino der Toten's (user, 2026-12-05: "the teleporter should get electricity pooling around
    /// the top of it then you can link the teleporter to the pad then use the teleporter"). The map names its pieces:
    ///   "[Teleporter Pad]": the pad (a trigger BoxCollider is where you stand and what you look at). Its child AudioSources
    ///   by name: "activate" (the pad switched on), "warmup", "beam" (the trip), "cooldown";
    ///   "[Teleporter Mainframe]": where the pad is linked (a trigger BoxCollider to look at); child AudioSource "link";
    ///   "[Teleporter Arrive] n": where players land (Kino: the projection room, Pack-a-Punch);
    ///   "[Teleporter Return] n": where they come back to (Kino: by the mainframe, in the lobby);
    ///   "[Teleporter Room] n": the small rooms a trip back sometimes stops in first;
    ///   "[Teleporter Arc Power] name" (children A and B): lightning between A and B once the power is on (the electricity
    ///   pooling on top); "[Teleporter Arc Linked] name": the same once the pad is linked, wild while it warms up;
    ///   "[Teleporter Light] name": a Light that flickers with them;
    ///   "[Teleporter Glow Power r g b] name" / "[Teleporter Glow Linked r g b] name": its renderers glow that colour (an
    ///   unlit copy of the colour, flickering with the arcs) once the power is on / while the pad is linked, and show
    ///   their own materials otherwise (Kino: the mainframe's orange centre and blue ring, the cable to the stage, the
    ///   lamps under the dome, the three green dots); "[Teleporter Glow Unlinked r g b] name": glows while the power is on
    ///   and the pad is not linked (Kino: the indicator bulbs, red until linked, then a Linked copy shows green). A name holding "electric" is lightning in a tube: its material's
    ///   _SpecMap is the arc texture (with its alpha), which jumps and blinks (Kino: the glass tubes over the pad). A name
    ///   holding "swirl" gets lights chasing round it along its u (Kino: the mainframe's rings, purple once the power is on).
    /// A map can have several teleporters (user, 2026-12-07: "if we add the giant ... or want to add teleporters to the map kit
    /// for people to use and link them in unity"): a number after "Teleporter" says which one a piece belongs to,
    /// "[Teleporter 2 Pad]", "[Teleporter 2 Arrive] 0"; none is teleporter 1 (Kino's). The map kit's teleporter markers
    /// (layout TeleporterPad/Mainframe/Arrive/Return/Room entries, FromLayout) become such named pieces, with SPZombies'
    /// own BO3 pad sounds, and a pad or mainframe whose What is "kino" brings Kino's model with it from zombies.bundle
    /// (zm_teleporter_pad: Der Riese's teleporter as Kino's stage has it, with its glows, prong arcs and core light;
    /// zm_teleporter_mainframe: the lobby's ring; user, 2026-12-08: "can we add the teleporter models and pad models to the
    /// machines tab too"). Their "[Teleporter ...]" pieces take the marker's number; a glow piece whose renderer starts off
    /// is shown only while it glows. The markers carry each teleporter's settings: its stay at the far end (0: one way, no trip back, as the
    /// Giant's pads to its mainframe), its side-room chance, its cooldown, and whether it is linked at the mainframe before
    /// each use (else it's ready whenever the power is on; then it needs no mainframe).
    /// The way it goes, as Kino's: power on (the top crackles); switch the pad on; link it at the mainframe; then the pad,
    /// free (user, 2026-12-05: "use of the teleporter is meant to be free it just has a cooldown"): it warms up, everyone standing on it goes to the Pack-a-Punch room for 30 s, then comes back (one time in
    /// four by one of the small rooms); the pad cools down and has to be linked again. Every game runs the same steps from
    /// the same messages (the "kz_tele" channel); each moves only its own player.
    /// </summary>
    internal class ZombiesTeleporter : MonoBehaviour
    {
        private const string Channel = "kz_tele";
        // BO3's timings, measured at 0.1 s on the user's walkthrough with BO3's own teleporter sounds found in its audio by
        // cross-correlation (2026-12-07, user: "the sounds and whats happening are a touch off"):
        //   out: the screen's "3" (11:11.5), 4.1 s later the purple rain and the pad's warmup sound (Warmup; 7:42.6,
        //   11:15.6), the pad's cooldown half a second in (7:43.1, 11:16.1), the black frame and teleport sound 1.7 s in,
        //   the tube, the PaP room at 3.8 s with the landing sound (beam_fx, 11:19.5);
        //   the PaP room is seen 30.1 s (PapStay: 7:46.4-8:16.5, 11:19.4-11:49.5);
        //   home: the warmup sound with the screen's "3" (8:16.5), the burst and teleport sound 1.8 s later (HomeLead;
        //   8:18.3, 11:51.3), the cut 2.1 s after that;
        //   a side room is seen 4 s before its warmup sound (RoomStay: 11:53.4-11:57.4), then the same 1.8 s to the burst
        // The press itself no longer waits the 4.1 s from the screen's "3" (user, 2026-12-08: "starting teleport takes a
        // while? should be instant?"): the warmup sound and the rain start a moment after the press; the rest as measured.
        private const float UseDistance = 3f, Warmup = 0.15f, HomeLead = 1.8f, RoomStay = 4f, CooldownAt = 0.5f;

        /// <summary>A teleporter's settings (layout pad entries; Kino's are the defaults, BO3's own).</summary>
        internal class Settings
        {
            public float Stay = 30.1f;          // at the far end before the trip back (0: one way)
            public float RoomChance = 0.25f;    // a side room on the way back
            public float Cooldown = 10f;        // after the trip, before it can be used (or linked) again
            public bool NeedsLink = true;       // linked at the mainframe before each use
        }

        private static readonly Dictionary<int, Settings> _settings = new Dictionary<int, Settings>();
        private Settings _set = new Settings();

        // Cooling: back from a trip, waiting out the rounds (user, 2026-12-13: the rest of the round it was used in, the whole
        // next round and into the start of the round after)
        private enum Step : byte { Off, Idle, Activated, Linked, Warming, Busy, Cooling }
        private float _busySince;
        // Activate/Link/Use: a player's press. Away: [op, number, 1|0] a player left on a trip / is back (the host's zombies
        // gather while they're away). State: [op, number, step, seconds left] the host's teleporter now and then (a late
        // joiner's catches up). RoomDrop: [op, number, room] a player stopped in a side room (the host rolls its power-up).
        private enum Op : byte { Activate = 1, Link = 2, Use = 3, Away = 4, State = 5, RoomDrop = 6 }

        private class Spot
        {
            public Vector3 At;
            public float Yaw;
        }

        private class Glow
        {
            public bool Linked, Unlinked;   // on while the pad is linked / while the power is on and it is not
            public Color Colour;
            public Material Material;   // the flat glow, for a piece whose material carries no glow texture
            public readonly Dictionary<Material, Material> Overlays = new Dictionary<Material, Material>();
            public readonly List<(Renderer R, Material[] Own)> Renderers = new List<(Renderer, Material[])>();
            // Renderers that start off (a bundled model's glow pieces): shown only while it glows
            public readonly HashSet<Renderer> Hidden = new HashSet<Renderer>();
            public bool On;
            public bool Beam, Cable;   // a light's cone (faint); a cable (glows flat, no copy of its own black surface)
            public bool Pulsed;        // the link cable: small glows drift along it, spawn pad to stage teleporter
            public bool Electric;      // lightning in a glass tube: its arc texture jumps and flickers
            public bool Swirl;         // lights chasing round it (Kino: the mainframe's rings), faster once linked
            public string Name;
            public Transform Root;     // the marker: nudged toward the eye while lit (Lift)
            public Vector3 Home;
        }

        private class Arc
        {
            public Vector3 A, B;
            public bool Linked;
            public LineRenderer Line;
        }

        // The plugin's own component (the hub) finds the map's teleporters and makes one component per teleporter number
        private static ZombiesTeleporter _hub;
        private static readonly Dictionary<int, ZombiesTeleporter> _all = new Dictionary<int, ZombiesTeleporter>();
        private bool _isHub;
        private int _id = 1;
        // The layout's teleporter pieces (kit markers), made into named pieces in the map scene
        private static GameObject _fromLayout;
        // The pad and mainframe sounds made for them: SPZombies' own, at the map sounds' volume
        private static readonly Dictionary<AudioSource, (string Clip, float Volume)> _ourSounds = new Dictionary<AudioSource, (string, float)>();

        private string _location;
        private Transform _pad, _mainframe;
        private Bounds _padBox, _mainframeBox;
        private readonly List<Spot> _arrive = new List<Spot>(), _return = new List<Spot>(), _rooms = new List<Spot>();
        // "[Teleporter Gather] n": where zombies wait while their players are away on a trip (Kino: BO3's teleporter_poi1/2,
        // under the projection room and mid-theatre). None: round the pad.
        // "[Teleporter Powerup] n": where a side room's power-up appears (Kino: BO3's struct_random_powerup_post_teleport,
        // one per room). None: in front of the room's spot.
        private readonly List<Vector3> _gather = new List<Vector3>(), _powerupSpots = new List<Vector3>();
        private readonly List<Arc> _arcs = new List<Arc>();
        private readonly List<Glow> _glows = new List<Glow>();
        private readonly List<Light> _lights = new List<Light>();
        private readonly Dictionary<Light, float> _lightBase = new Dictionary<Light, float>();
        private readonly ZombiesInteraction _padMenu = new ZombiesInteraction(), _mainframeMenu = new ZombiesInteraction();
        private Material _arcMaterial;
        private Step _step;
        // This player is on a trip (any teleporter's): no prompts, the hum quiet
        private static bool _away;
        private static int _awayId = 1;   // by which teleporter
        private static float _nextAwaySend, _nextPrune;
        // The other players away on a trip (profile id: teleporter, until when; each game says so again every AwayResend
        // while away, so a lost message or a player who left mid-trip lapses after AwayHold)
        private static readonly Dictionary<string, (int Id, float Until)> _awayOthers = new Dictionary<string, (int, float)>();
        private const float AwayResend = 4f, AwayHold = 12f;
        // Onlookers (user, 2026-12-15: "the teleporter during teleporting doesnt have much visual lightning for a player
        // not in the teleporter seeing others teleport away"): a burst of lightning wherever another player vanishes or
        // lands on a trip. Each game watches the others' bodies while they're away (and a moment after they're back, as
        // the "back" message can beat the last jump here); a body that moved more than JumpFar within JumpWindow jumped.
        private static readonly Dictionary<string, float> _backAt = new Dictionary<string, float>();
        private static readonly Dictionary<string, (Vector3 At, float When, bool Settling)> _lastSeen = new Dictionary<string, (Vector3, float, bool)>();
        private const float JumpFar = 6f, JumpWindow = 0.3f, BackGrace = 3f, BurstSeen = 80f, BurstLength = 0.6f, LandAfter = 0.15f;
        private const int BurstBolts = 8;
        private static Material _burstMaterial;
        // The host's state for late joiners, every StateEvery; a client's own press wins over it for StateQuiet
        private const float StateEvery = 5f, StateQuiet = 3f;
        private float _nextState, _lastOpAt = -100f, _busyUntil;
        private bool _tripRunning;
        private int _coolRound;   // the round whose start ends the cooldown
        // A side room's power-up (BO3: "sometimes"; its struct_random_powerup_post_teleport, one per room)
        private const float RoomPowerUpChance = 0.5f;
        private static readonly System.Random Dice = new System.Random();
        private float _nextArc;
        private float _swirlPhase;

        // The electricity's sound (user, 2026-12-07: "the electricity on the teleporter isnt audible"; the map's only
        // sound for it was BO3's quiet 2 s current hum, 5 m off). BO3's teleporter arc loop (evt_power_loop) where the
        // lightning is, low while only the tubes crackle (power on), full once linked, loudest while it warms up; and a
        // crackle (amb_circuit_sparks' arcs) now and then where a bolt strikes. F12 "Map sounds".
        private AudioSource _hum;
        // How far a crackle of its arcs carries (was 48 m: heard across the map, user 2026-12-13)
        private const float ArcHear = 25f;
        private float _humLevel, _nextCrackle;
        private Vector3 _humAt;

        // Kino's teleporter lightning is violet (BO3 walkthrough, user's video 2026-12-05)
        // Deeper violet: 0.78 0.5 1 added up to plain white bolts in the lobby (user's SPT walkthrough, 2026-12-05)
        private static readonly Color ArcColour = new Color(0.55f, 0.3f, 1f);

        private void Awake()
        {
            if (_hub != null)
                return;
            _hub = this;
            _isHub = true;
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                // [op, teleporter number, ...]; an older game's [op] is teleporter 1
                if (data == null || data.Length == 0)
                    return;
                var op = (Op)data[0];
                int id = data.Length > 1 ? data[1] : 1;
                switch (op)
                {
                    case Op.Away:
                        AwayRemote(from, id, data.Length > 2 && data[2] != 0);
                        break;
                    case Op.State:
                        if (!ZombiesNet.IsHost)
                            TakeState(id, data);
                        break;
                    case Op.RoomDrop:
                        if (ZombiesNet.IsHost && data.Length > 2)
                            RoomPowerUp(id, data[2]);
                        break;
                    default:
                        Apply(op, id);
                        break;
                }
            });
        }

        private void Update()
        {
            if (_isHub)
            {
                // Fika's headless host has no main player but runs the teleporters too: the strike's kills, the zombies
                // gathering while players are away, the side rooms' power-ups (in-game check 2026-12-15: it had none).
                // Its ready sign is the match running.
                string location = Singleton<GameWorld>.Instantiated && (Singleton<GameWorld>.Instance.MainPlayer != null || ZombiesNet.Headless && ZombiesMatch.Active)
                    && !ZombiesPlugin.InHideout ? Singleton<GameWorld>.Instance.LocationId : null;
                if (location != _location)
                {
                    _location = location;
                    ScanAll(location);
                }
                // Still away: said again now and then (a lost message, a late joiner)
                if (_away && Time.time >= _nextAwaySend)
                    SendAway(true);
                if (Time.time >= _nextPrune)
                {
                    _nextPrune = Time.time + 1f;
                    foreach (string id in _awayOthers.Where(kv => kv.Value.Until <= Time.time).Select(kv => kv.Key).ToList())
                        _awayOthers.Remove(id);
                    foreach (string id in _backAt.Where(kv => Time.time - kv.Value > BackGrace).Select(kv => kv.Key).ToList())
                        _backAt.Remove(id);
                }
                WatchJumps();
                return;
            }
            if (_pad == null)
                return;
            if (_step == Step.Off && ZombiesMatch.PowerIsOn)
                _step = Step.Idle;
            // Cooled down (the round after next has started): ready again, and said so
            if (_step == Step.Cooling && ZombiesRounds.Round >= _coolRound)
            {
                _step = ZombiesMatch.PowerIsOn ? Step.Idle : Step.Off;
                ReadySound();
            }
            // The host's teleporter for the others now and then: a late joiner's would otherwise sit unlinked (or ready
            // while the host's cools down)
            if (ZombiesNet.IsHost && ZombiesNet.Online && Time.time >= _nextState)
            {
                _nextState = Time.time + StateEvery;
                byte left = (byte)Mathf.Clamp(Mathf.CeilToInt(_busyUntil - Time.time), 0, 255);
                ZombiesNet.SendMod(Channel, new[] { (byte)Op.State, (byte)_id, (byte)_step, left });
            }
            // One that isn't linked first is ready as soon as it's idle
            if (!_set.NeedsLink && _step == Step.Idle)
                _step = Step.Linked;
            Menus();
            if (Time.time >= _nextArc)
            {
                _nextArc = Time.time + 0.05f;
                DrawArcs();
            }
            Swirl();
            Lift();
            Hum();
        }

        private void MakeHum()
        {
            Vector3 at = Vector3.zero;
            int n = 0;
            foreach (Arc a in _arcs)
            {
                at += (a.A + a.B) * 0.5f;
                n++;
            }
            foreach (Glow g in _glows)
                if (g.Electric)
                {
                    at += g.Home;
                    n++;
                }
            if (n == 0)
                return;
            _humAt = at / n;
            var go = new GameObject("KZ teleporter hum");
            go.transform.position = _humAt;
            _hum = go.AddComponent<AudioSource>();
            _hum.clip = ZombiesSounds.Clip("zm_tele_arc_loop");
            _hum.loop = true;
            _hum.playOnAwake = false;
            _hum.spatialBlend = 1f;
            _hum.rolloffMode = AudioRolloffMode.Linear;
            // louder and further (user, 2026-12-07: "teleporter electricity sounds are quiet and range needs slightly extending"),
            // then pulled back in (user, 2026-12-13: "the range on the teleporters electric sound is too far": it was heard
            // across the map, walls and all, as the teleporter's sounds skip the occlusion)
            _hum.minDistance = 4f;
            _hum.maxDistance = 22f;
            _hum.dopplerLevel = 0f;
            _hum.priority = 64;
            _hum.volume = 0f;
        }

        private void Hum()
        {
            if (_hum == null)
                return;
            // The clips load in the background: the source may have been made before this one was in
            if (_hum.clip == null)
                _hum.clip = ZombiesSounds.Clip("zm_tele_arc_loop");
            float want = _step == Step.Off || _away ? 0f : _step == Step.Warming ? 1f : Linked ? 1f : 0.5f;
            _humLevel = Mathf.MoveTowards(_humLevel, want, Time.deltaTime * 0.8f);
            _hum.volume = _humLevel * ZombiesSounds.Volume(ZombiesSounds.Group.MapSounds);
            if (_humLevel > 0.01f && !_hum.isPlaying && _hum.clip != null)
                _hum.Play();
            else if (_humLevel <= 0.01f && _hum.isPlaying)
                _hum.Stop();
            if (!Linked || _away || Time.time < _nextCrackle)
                return;
            _nextCrackle = Time.time + (_step == Step.Warming ? UnityEngine.Random.Range(0.15f, 0.4f) : UnityEngine.Random.Range(0.5f, 1.6f));
            Vector3 at = _humAt;
            if (_arcs.Count > 0)
            {
                Arc a = _arcs[UnityEngine.Random.Range(0, _arcs.Count)];
                at = Vector3.Lerp(a.A, a.B, UnityEngine.Random.value);
            }
            ZombiesSounds.At("zm_tele_arc_#", at, UnityEngine.Random.Range(0.8f, 1f), ArcHear);
        }

        // The glows are copies lying on the surface they light, drawn with the particle shader that fades a pixel out as
        // it nears the surface behind it. Exactly on it they only showed where depth precision put a gap between the two,
        // from afar, and faded out on the way up to them (user, 2026-12-07: "lights on teleporter still fade away as you
        // move closer"). A lit glow sits a few millimetres toward the eye instead, so there is always that gap.
        private const float LiftBy = 0.006f;

        private void Lift()
        {
            Camera cam = Camera.main;
            if (cam == null)
                return;
            Vector3 eye = cam.transform.position;
            foreach (Glow g in _glows)
            {
                if (g.Root == null)
                    continue;
                Vector3 to = eye - g.Home;
                Vector3 want = g.On && to.sqrMagnitude > 1e-4f ? g.Home + to.normalized * LiftBy : g.Home;
                if (g.Root.position != want)
                    g.Root.position = want;
            }
        }

        private void OnDestroy()
        {
            _padMenu.Reset();
            _mainframeMenu.Reset();
            if (_isHub)
                return;
            foreach (Glow g in _glows)
                SetGlow(g, false);
            if (_hum != null)
                Destroy(_hum.gameObject);
            if (_all.TryGetValue(_id, out ZombiesTeleporter t) && t == this)
                _all.Remove(_id);
        }

        // ------------------------------------------------------------ the map's pieces

        /// <summary>The layout's teleporters (kit markers) were made into pieces, or taken away: find them all again.</summary>
        public static void Rescan()
        {
            if (_hub != null)
                _hub._location = "\0rescan";
        }

        // Every teleporter of the map: its pieces by number, one component each
        private static void ScanAll(string location)
        {
            foreach (ZombiesTeleporter t in _all.Values.ToList())
                if (t != null)
                    Destroy(t.gameObject);
            _all.Clear();
            _away = false;
            _awayOthers.Clear();
            _backAt.Clear();
            _lastSeen.Clear();
            RoomCulling(false);
            ZombiesControls.HandsLocked = false;
            if (location == null || !ZombiesMaps.Is(location))
                return;
            var pieces = new SortedDictionary<int, List<(Transform T, string Kind)>>();
            foreach (Transform t in FindObjectsOfType<Transform>(true))
            {
                string n = t.name;
                if (!n.StartsWith("[Teleporter ") || t.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                int close = n.IndexOf(']');
                if (close < 0)
                    continue;
                string kind = n.Substring(12, close - 12).Trim();
                int id = 1;
                int space = kind.IndexOf(' ');
                string first = space > 0 ? kind.Substring(0, space) : kind;
                if (int.TryParse(first, out int number))
                {
                    id = Mathf.Clamp(number, 1, 255);
                    kind = space > 0 ? kind.Substring(space + 1).Trim() : "";
                }
                if (!pieces.TryGetValue(id, out var list))
                    pieces[id] = list = new List<(Transform, string)>();
                list.Add((t, kind));
            }
            foreach (KeyValuePair<int, List<(Transform T, string Kind)>> kv in pieces)
            {
                var go = new GameObject($"KZ teleporter {kv.Key}");
                go.transform.SetParent(_hub.transform, false);
                var t = go.AddComponent<ZombiesTeleporter>();
                if (t.Setup(kv.Key, kv.Value))
                    _all[kv.Key] = t;
                else
                    Destroy(go);
            }
        }

        // This teleporter's pieces
        private bool Setup(int id, List<(Transform T, string Kind)> pieces)
        {
            _id = id;
            _set = _settings.TryGetValue(id, out Settings set) ? set : new Settings();
            _step = Step.Off;
            foreach (var (t, kind) in pieces)
            {
                string n = t.name;
                var spot = new Spot { At = t.position, Yaw = t.eulerAngles.y };
                switch (kind)
                {
                    case "Pad":
                        _pad = t;
                        _padBox = Box(t);
                        break;
                    case "Mainframe":
                        _mainframe = t;
                        _mainframeBox = Box(t);
                        break;
                    case "Arrive":
                        _arrive.Add(spot);
                        break;
                    case "Return":
                        _return.Add(spot);
                        break;
                    case "Room":
                        _rooms.Add(spot);
                        break;
                    case "Gather":
                        _gather.Add(t.position);
                        break;
                    case "Powerup":
                        _powerupSpots.Add(t.position);
                        break;
                    case "Arc Power":
                    case "Arc Linked":
                        Transform a = t.Find("A"), b = t.Find("B");
                        if (a != null && b != null)
                            _arcs.Add(new Arc { A = a.position, B = b.position, Linked = kind == "Arc Linked" });
                        break;
                    case var glow when glow.StartsWith("Glow "):
                        {
                            string[] w = glow.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                            string label = t.name.Substring(t.name.IndexOf(']') + 1).ToLowerInvariant();
                            var g = new Glow { Linked = w.Length > 1 && w[1] == "Linked", Unlinked = w.Length > 1 && w[1] == "Unlinked", Colour = Color.white,
                                Beam = label.Contains("beam"), Cable = label.Contains("cable"), Pulsed = label.Contains("link cable"), Electric = label.Contains("electric"), Swirl = label.Contains("swirl"), Name = t.name, Root = t, Home = t.position };
                            if (w.Length >= 5 && float.TryParse(w[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r)
                                && float.TryParse(w[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float gr)
                                && float.TryParse(w[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float b2))
                                g.Colour = new Color(r, gr, b2);
                            // A cable's colour is its pulse texture's own (Particles/Additive doubles the tint: grey is 1)
                            if (g.Pulsed)
                                g.Colour = new Color(0.5f, 0.5f, 0.5f);
                            foreach (Renderer rend in t.GetComponentsInChildren<Renderer>(true))
                            {
                                g.Renderers.Add((rend, rend.sharedMaterials));
                                if (!rend.enabled)
                                    g.Hidden.Add(rend);
                            }
                            if (g.Renderers.Count > 0)
                                _glows.Add(g);
                        }
                        break;
                    case "Light":
                        foreach (Light l in t.GetComponentsInChildren<Light>(true))
                        {
                            _lights.Add(l);
                            _lightBase[l] = l.intensity;
                            l.enabled = false;
                        }
                        break;
                }
            }
            // A one-way teleporter needs no return spots; one that's never linked needs no mainframe
            bool oneWay = _set.Stay <= 0f;
            if (_pad == null || (_set.NeedsLink && _mainframe == null) || _arrive.Count == 0 || (!oneWay && _return.Count == 0))
            {
                ZombiesPlugin.Log.LogWarning($"Teleporter {id}: needs a pad{(_set.NeedsLink ? ", a mainframe" : "")}, arrival{(oneWay ? "" : " and return")} spots; "
                    + $"has {(_pad != null ? "a pad" : "no pad")}, {(_mainframe != null ? "a mainframe" : "no mainframe")}, {_arrive.Count} arrival, {_return.Count} return: left out");
                _pad = _mainframe = null;
                return false;
            }
            if (!ZombiesNet.Headless)
            {
                MakeArcs();
                MakeHum();
            }
            ZombiesPlugin.Log.LogInfo($"Teleporter {id}: pad, {(_mainframe != null ? "mainframe" : "no mainframe")}, {_arrive.Count} arrival, {_return.Count} return, {_rooms.Count} room spot(s), "
                + $"{_gather.Count} gather spot(s), {_powerupSpots.Count} side-room power-up spot(s), "
                + $"{_arcs.Count} arc(s), {_glows.Count} glow(s), {_lights.Count} light(s); stay {(oneWay ? "none (one way)" : _set.Stay.ToString("0.#") + " s")}, "
                + $"side rooms {_set.RoomChance:0.##}, cooldown {_set.Cooldown:0.#} s{(_set.NeedsLink ? "" : ", no link")}");
            return true;
        }

        // ------------------------------------------------------------ teleporters from the layout (the map kit's markers)

        /// <summary>
        /// The layout's teleporter markers made into the named pieces the teleporters are read from: a pad's and a
        /// mainframe's look box (their marker's size, standing on the spot) and SPZombies' own BO3 sounds (Kino's: the
        /// pad's activate, warmup, beam and cooldown, the mainframe's link), the spots where players land, come back to and
        /// stop on the way. A map's own named pieces (Kino's) are read as they are.
        /// </summary>
        public static void FromLayout(List<MapEditor.Entry> entries)
        {
            ClearLayout();
            var mine = entries.Where(e => e.Type >= MapEditor.Kind.TeleporterPad && e.Type <= MapEditor.Kind.TeleporterRoom).ToList();
            if (mine.Count == 0)
                return;
            _fromLayout = new GameObject("KZ_Teleporters");
            var count = new Dictionary<string, int>();
            foreach (MapEditor.Entry e in mine)
            {
                int id = Mathf.Clamp(e.Teleporter, 1, 255);
                string kind = e.Type.ToString().Substring("Teleporter".Length);
                count.TryGetValue(id + kind, out int n);
                count[id + kind] = n + 1;
                var go = new GameObject($"[Teleporter {id} {kind}] {n}");
                go.transform.SetParent(_fromLayout.transform, false);
                go.transform.SetPositionAndRotation(MapEditor.Pos(e), MapEditor.Rotation(e));
                if (e.Type == MapEditor.Kind.TeleporterPad || e.Type == MapEditor.Kind.TeleporterMainframe)
                {
                    float[] size = e.Size ?? MapEditor.DefaultSize(e.Type);
                    var box = go.AddComponent<BoxCollider>();
                    box.isTrigger = true;
                    box.size = new Vector3(size[0], size[1], size[2]);
                    box.center = new Vector3(0f, size[1] * 0.5f, 0f);
                }
                if (e.Type == MapEditor.Kind.TeleporterPad)
                {
                    _settings[id] = new Settings
                    {
                        Stay = Mathf.Max(0f, e.TeleporterStay),
                        RoomChance = Mathf.Clamp01(e.TeleporterRoomChance),
                        Cooldown = Mathf.Max(0f, e.TeleporterCooldown),
                        NeedsLink = e.TeleporterNeedsLink,
                    };
                    PadSound(go.transform, "activate", "zm_tele_pad_activate");
                    PadSound(go.transform, "warmup", "zm_teleport_warmup");
                    PadSound(go.transform, "beam", "zm_teleport_beam");
                    PadSound(go.transform, "cooldown", "zm_tele_pad_cooldown");
                }
                else if (e.Type == MapEditor.Kind.TeleporterMainframe)
                    PadSound(go.transform, "link", "zm_tele_link");
                if ((e.Type == MapEditor.Kind.TeleporterPad || e.Type == MapEditor.Kind.TeleporterMainframe) && !string.IsNullOrEmpty(e.What))
                    AddModel(go.transform, e, id);
            }
            ZombiesPlugin.Log.LogInfo($"Teleporters from the layout: {mine.Count} piece(s) of {mine.Select(e => e.Teleporter).Distinct().Count()} teleporter(s)");
            Rescan();
        }

        /// <summary>The model name a teleporter pad or mainframe with a look ("kino") shows, else null.</summary>
        public static string ModelName(MapEditor.Entry e)
        {
            if (e == null || string.IsNullOrEmpty(e.What))
                return null;
            if (e.Type == MapEditor.Kind.TeleporterPad)
                return "zm_teleporter_pad";
            if (e.Type == MapEditor.Kind.TeleporterMainframe)
                return "zm_teleporter_mainframe";
            return null;
        }

        // Kino's model on a layout pad or mainframe: its pivot on the marker's spot, its pieces numbered as the marker,
        // solid where Kino's are (the steps up into the teleporter, the ring's cover)
        private static void AddModel(Transform piece, MapEditor.Entry e, int id)
        {
            string name = ModelName(e);
            GameObject prefab = name != null ? ZombiesAssets.Model(name) : null;
            if (prefab == null)
            {
                ZombiesPlugin.Log.LogWarning($"Teleporter {id}: no {name ?? e.What} model in zombies.bundle: the map's own look");
                return;
            }
            GameObject model = Instantiate(prefab, piece, false);
            model.name = name;
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            model.transform.localScale = Vector3.one * (e.Scale > 0f ? e.Scale : 1f);
            int layer = LayerMask.NameToLayer("LowPolyCollider");
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("[Teleporter "))
                    t.name = $"[Teleporter {id} " + t.name.Substring("[Teleporter ".Length);
                if (layer >= 0 && t.GetComponent<Collider>() != null)
                    t.gameObject.layer = layer;
            }
        }

        public static void ClearLayout()
        {
            _settings.Clear();
            _ourSounds.Clear();
            if (_fromLayout != null)
            {
                Destroy(_fromLayout);
                _fromLayout = null;
                Rescan();
            }
        }

        // BO3's pad sounds as Kino's map sets them: about half volume (its 77), heard from 4 m out to 40 m
        private static void PadSound(Transform parent, string name, string clip)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 1.5f, 0f);
            AudioSource a = go.AddComponent<AudioSource>();
            a.playOnAwake = false;
            a.loop = false;
            a.spatialBlend = 1f;
            a.rolloffMode = AudioRolloffMode.Linear;
            a.minDistance = 4f;
            a.maxDistance = 40f;
            a.dopplerLevel = 0f;
            _ourSounds[a] = (clip, 0.52f);
        }

        // A piece's look/stand box: its trigger collider, else a 2 m box round it
        private static Bounds Box(Transform t)
        {
            Collider c = t.GetComponentInChildren<Collider>(true);
            if (c == null)
                return new Bounds(t.position, Vector3.one * 2f);
            Bounds b = ZombiesTraps.ShapeBounds(c);
            c.enabled = false;   // only its shape is wanted (a trigger here would catch the game's own interaction casts)
            return b;
        }

        // ------------------------------------------------------------ the prompts

        private void Menus()
        {
            if (!ZombiesPlugin.CurrentPlayer(out GamePlayerOwner owner, out Player player) || _away)
            {
                _padMenu.Reset();
                _mainframeMenu.Reset();
                return;
            }
            Transform body = ((Component)player).transform;
            _padMenu.LookBox = _padBox;
            _mainframeMenu.LookBox = _mainframeBox;
            _padMenu.Tick(owner, body, _pad, UseDistance, PadOptions);
            if (_mainframe != null)
                _mainframeMenu.Tick(owner, body, _mainframe, UseDistance, MainframeOptions);
        }

        private IEnumerable<(string, Action)> PadOptions()
        {
            switch (_step)
            {
                case Step.Off:
                    yield return ("The teleporter needs the power", null);
                    break;
                case Step.Idle:
                    yield return ("Activate the teleporter pad", () => Do(Op.Activate));
                    break;
                case Step.Linked:
                    yield return ("Use the teleporter", () => Do(Op.Use));
                    break;
                // Greyed, no key (user, 2026-12-13: "until then it should prompt in grey Teleporter is cooling down")
                case Step.Busy:
                case Step.Cooling:
                    yield return ("Teleporter is cooling down", null);
                    break;
                // Nothing else: no notes saying the obvious (user, 2026-12-05: "there doesnt need to be pop up things for
                // linking and sorting the power or teleporter etc its just announcing the obvious")
            }
        }

        private IEnumerable<(string, Action)> MainframeOptions()
        {
            switch (_step)
            {
                case Step.Activated:
                    yield return ("Link the teleporter to the pad", () => Do(Op.Link));
                    break;
                case Step.Off:
                    yield return ("The mainframe needs the power", null);   // the one note kept (user, 2026-12-05)
                    break;
            }
        }

        // ------------------------------------------------------------ the steps (the same on every game)

        // This player's choice: here, then everyone else's game
        private void Do(Op op)
        {
            if (!Apply(op, _id))
                return;
            ZombiesNet.SendMod(Channel, new[] { (byte)op, (byte)_id });
        }

        private static bool Apply(Op op, int id)
        {
            if (!_all.TryGetValue(id, out ZombiesTeleporter t) || t == null || t._pad == null)
                return false;
            switch (op)
            {
                case Op.Activate when t._step == Step.Idle || t._step == Step.Off:
                    t._step = Step.Activated;
                    t._lastOpAt = Time.time;
                    t.PadSound("activate");
                    return true;
                case Op.Link when t._step == Step.Activated:
                    t._step = Step.Linked;
                    t._lastOpAt = Time.time;
                    t.Sound(t._mainframe, "link");
                    return true;
                case Op.Use when t._step == Step.Linked:
                    t._lastOpAt = Time.time;
                    t.StartCoroutine(t.Trip());
                    return true;
            }
            return false;
        }

        private IEnumerator Trip()
        {
            _tripRunning = true;
            _coolRound = ZombiesRounds.Round + 2;
            float rest = ZombiesTeleportFx.RainOut - CooldownAt + ZombiesTeleportFx.TripLength(false) + _set.Cooldown
                + (_set.Stay <= 0f ? 0f : _set.Stay + 2f * (HomeLead + ZombiesTeleportFx.TripLength(true)) + RoomStay);
            _busyUntil = Time.time + Warmup + CooldownAt + rest;
            _step = Step.Warming;
            ZombiesLiveCamera.Countdown(3);
            yield return new WaitForSeconds(Warmup);
            _step = Step.Busy;
            _busySince = Time.time;
            // The countdown's end: the pad's warmup sound, and whoever stands on the pad now goes (each game its own player)
            PadSound("warmup");
            // Real lightning down from the machinery onto the pad till the players are gone, seen by everyone, killing
            // the zombies inside (players untouched)
            StartCoroutine(Strike(ZombiesTeleportFx.RainOut + StrikeAfter));
            bool going = ZombiesPlugin.CurrentPlayer(out _, out Player player) && ZombiesDowned.Mine == ZombiesDowned.State.Up
                && OnPad(((Component)player).transform.position);
            if (going)
                StartCoroutine(Away(player));
            yield return new WaitForSeconds(CooldownAt);
            PadSound("cooldown");
            yield return new WaitForSeconds(rest);
            // Linked again before the next trip, as Kino's, once the rounds have passed
            _step = AfterTrip();
            _tripRunning = false;
        }

        // ------------------------------------------------------------ the strike: lightning inside the teleporter

        // User, 2026-12-08: "the electricity should be physically dropping from the machinery inside the teleporter that
        // doesnt dmg the players but will dmg / kill zombies inside the teleporter whilst the player(s) inside it teleport
        // away ... so its not just only a vfx on the individual players screens". From the press until a little after the
        // players are taken (the screen's purple rain is RainOut, then the black frame): bolts from the machinery up top
        // (the arcs' ends above the pad: Kino's prong tips and core) to the pad's floor and to any zombie standing in it,
        // a flickering purple light, crackles. The host kills each zombie inside after a moment's shock; nobody gets points.
        private const float StrikeAfter = 0.8f, StrikeKillAfterMax = 0.9f;
        private const int StrikeBolts = 7;
        private readonly List<LineRenderer> _bolts = new List<LineRenderer>();
        private Light _strikeLight;

        private IEnumerator Strike(float length)
        {
            float floorY = PadFloor();
            // Where it strikes: the pad's stand box a metre round it (as OnPad), from the floor to 3 m up
            Bounds zone = _padBox;
            zone.Expand(new Vector3(2f, 0f, 2f));
            zone.SetMinMax(new Vector3(zone.min.x, floorY - 0.5f, zone.min.z), new Vector3(zone.max.x, floorY + 3f, zone.max.z));
            // The tops: arc ends well above the floor; none, a point over the pad
            List<Vector3> tops = _arcs.SelectMany(a => new[] { a.A, a.B }).Where(p => p.y > floorY + 1.5f).Distinct().ToList();
            if (tops.Count == 0)
                tops.Add(new Vector3(_padBox.center.x, floorY + 4f, _padBox.center.z));
            bool draw = !ZombiesNet.Headless;
            bool kills = !ZombiesNet.Online || ZombiesNet.IsHost;
            if (draw)
                MakeBolts(floorY);
            var caught = new Dictionary<Player, float>();
            int killed = 0;
            float end = Time.time + length, nextSound = 0f;
            Player mine = Singleton<GameWorld>.Instance?.MainPlayer;
            while (Time.time < end)
            {
                var inside = new List<Player>();
                // The other players going (user, 2026-12-15): bolts onto them too, so whoever stays behind sees them struck
                // as they go (no harm; this player's own trip has the rain over the view instead)
                var going = new List<Player>();
                List<Player> all = Singleton<GameWorld>.Instance?.AllAlivePlayersList;
                if (all != null)
                    foreach (Player p in all)
                    {
                        if (p == null || p.HealthController == null || !p.HealthController.IsAlive
                            || !zone.Contains(((Component)p).transform.position + Vector3.up * 0.5f))
                            continue;
                        if (ZombiesTeam.IsZombie(p))
                            inside.Add(p);
                        else if (draw && p != mine && ZombiesTeam.IsHuman(p))
                            going.Add(p);
                    }
                if (kills)
                    foreach (Player p in inside)
                    {
                        if (!caught.TryGetValue(p, out float at))
                            caught[p] = Time.time + (float)Dice.NextDouble() * StrikeKillAfterMax + 0.1f;
                        else if (Time.time >= at)
                        {
                            p.ActiveHealthController?.Kill(EDamageType.Undefined);
                            caught.Remove(p);
                            killed++;
                        }
                    }
                if (draw)
                {
                    DrawBolts(tops, zone, floorY, going.Count == 0 ? inside : going.Concat(inside).ToList());
                    if (Time.time >= nextSound)
                    {
                        nextSound = Time.time + UnityEngine.Random.Range(0.1f, 0.22f);
                        Vector3 at = new Vector3(UnityEngine.Random.Range(zone.min.x, zone.max.x), floorY + 0.5f, UnityEngine.Random.Range(zone.min.z, zone.max.z));
                        ZombiesSounds.At("zm_tele_arc_#", at, UnityEngine.Random.Range(0.85f, 1f), ArcHear);
                    }
                }
                yield return new WaitForSeconds(0.05f);
            }
            foreach (LineRenderer l in _bolts)
                if (l != null)
                    l.enabled = false;
            if (_strikeLight != null)
                _strikeLight.enabled = false;
            if (killed > 0)
                ZombiesPlugin.Log.LogInfo($"Teleporter {_id}: the strike killed {killed} zombie(s) inside");
        }

        // The pad's floor: the first solid surface under the middle of its stand box
        private float PadFloor()
        {
            Vector3 from = new Vector3(_padBox.center.x, _padBox.max.y, _padBox.center.z);
            foreach (RaycastHit h in Physics.RaycastAll(from, Vector3.down, _padBox.size.y + 3f, Physics.DefaultRaycastLayers & ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
                if (h.collider != null && h.collider.GetComponentInParent<Player>() == null)
                    return h.point.y;
            return _padBox.min.y;
        }

        private void MakeBolts(float floorY)
        {
            if (_bolts.Count == 0)
            {
                Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (_arcMaterial == null && shader != null)
                    _arcMaterial = new Material(shader) { name = "KZ_Teleporter_Arc" };
                for (int i = 0; i < StrikeBolts; i++)
                {
                    var line = new GameObject("KZ teleporter strike").AddComponent<LineRenderer>();
                    line.transform.SetParent(transform, false);
                    line.useWorldSpace = true;
                    line.sharedMaterial = _arcMaterial;
                    line.positionCount = 14;
                    line.startColor = line.endColor = ArcColour;
                    line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    line.receiveShadows = false;
                    line.enabled = false;
                    _bolts.Add(line);
                }
            }
            if (_strikeLight == null)
            {
                var go = new GameObject("KZ teleporter strike light");
                go.transform.SetParent(transform, false);
                _strikeLight = go.AddComponent<Light>();
                _strikeLight.type = LightType.Point;
                _strikeLight.color = ArcColour;
                _strikeLight.range = 9f;
                _strikeLight.shadows = LightShadows.None;
            }
            _strikeLight.transform.position = new Vector3(_padBox.center.x, floorY + 2f, _padBox.center.z);
            _strikeLight.enabled = true;
        }

        // Each bolt redrawn every twentieth of a second: on or off at random, from a top to the floor, the first ones to
        // the zombies inside (to their chest), jagged most in the middle
        private void DrawBolts(List<Vector3> tops, Bounds zone, float floorY, List<Player> inside)
        {
            Bounds pad = _padBox;
            for (int i = 0; i < _bolts.Count; i++)
            {
                LineRenderer line = _bolts[i];
                if (line == null)
                    continue;
                line.enabled = UnityEngine.Random.value < 0.7f;
                if (!line.enabled)
                    continue;
                Vector3 a = tops[UnityEngine.Random.Range(0, tops.Count)];
                Vector3 b = i < inside.Count && inside[i] != null
                    ? ((Component)inside[i]).transform.position + Vector3.up * 1.2f
                    : new Vector3(UnityEngine.Random.Range(pad.min.x, pad.max.x), floorY + 0.03f, UnityEngine.Random.Range(pad.min.z, pad.max.z));
                float length = Vector3.Distance(a, b);
                float jitter = Mathf.Clamp(length * 0.07f, 0.08f, 0.4f);
                int n = line.positionCount;
                for (int k = 0; k < n; k++)
                {
                    float t = k / (n - 1f);
                    Vector3 p = Vector3.Lerp(a, b, t);
                    if (k > 0 && k < n - 1)
                        p += UnityEngine.Random.insideUnitSphere * jitter * Mathf.Sin(t * Mathf.PI) * 1.6f;
                    line.SetPosition(k, p);
                }
                line.widthMultiplier = UnityEngine.Random.Range(0.05f, 0.13f);
            }
            if (_strikeLight != null)
                _strikeLight.intensity = UnityEngine.Random.value < 0.15f ? 0.5f : UnityEngine.Random.Range(3f, 6f);
        }

        // ------------------------------------------------------------ onlookers: a burst where another player vanishes or lands

        // Every frame on the hub: the other players away on a trip (or just back), each body against where it was a moment
        // ago; a jump of more than JumpFar is a trip's leg: a burst where it left, and one where it lands (a moment later,
        // once a smoothed body has settled)
        private static void WatchJumps()
        {
            if (ZombiesNet.Headless || (_awayOthers.Count == 0 && _backAt.Count == 0) || !Singleton<GameWorld>.Instantiated)
            {
                if (_lastSeen.Count > 0)
                    _lastSeen.Clear();
                return;
            }
            Player me = Singleton<GameWorld>.Instance.MainPlayer;
            List<Player> all = Singleton<GameWorld>.Instance.AllAlivePlayersList;
            if (all == null)
                return;
            foreach (Player p in all)
            {
                string id = p != null ? p.ProfileId : null;
                if (id == null || p == me)
                    continue;
                bool watched = _awayOthers.ContainsKey(id) || (_backAt.TryGetValue(id, out float back) && Time.time - back < BackGrace);
                if (!watched)
                {
                    _lastSeen.Remove(id);
                    continue;
                }
                Vector3 now = ((Component)p).transform.position;
                if (!_lastSeen.TryGetValue(id, out var was))
                    _lastSeen[id] = (now, Time.time, false);
                // after a jump: left alone till a smoothed body has arrived, then watched from there
                else if (was.Settling)
                {
                    if (Time.time >= was.When)
                        _lastSeen[id] = (now, Time.time, false);
                }
                else if ((now - was.At).sqrMagnitude > JumpFar * JumpFar)
                {
                    Burst(was.At, null);
                    Burst(now, p);
                    _lastSeen[id] = (now, Time.time + LandAfter + 0.35f, true);
                }
                else if (Time.time - was.When >= JumpWindow)
                    _lastSeen[id] = (now, Time.time, false);
            }
        }

        // `follow`: the landing, drawn where that body is once it has settled (LandAfter)
        private static void Burst(Vector3 feet, Player follow)
        {
            if (_hub == null)
                return;
            Camera cam = Camera.main;
            if (cam != null && Vector3.Distance(cam.transform.position, feet) > BurstSeen + JumpFar * 10f)
                return;
            _hub.StartCoroutine(BurstRun(feet, follow));
        }

        // A purple flash, a bolt down from above onto the body and sparks out from it, flickering for BurstLength; crackles
        private static IEnumerator BurstRun(Vector3 feet, Player follow)
        {
            if (follow != null)
            {
                yield return new WaitForSeconds(LandAfter);
                if (follow != null)
                    feet = ((Component)follow).transform.position;
            }
            Camera cam = Camera.main;
            if (_hub == null || (cam != null && Vector3.Distance(cam.transform.position, feet) > BurstSeen))
                yield break;
            if (_burstMaterial == null)
            {
                Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (shader == null)
                    yield break;
                _burstMaterial = new Material(shader) { name = "KZ_Teleporter_Burst" };
            }
            var root = new GameObject("KZ teleporter burst");
            root.transform.SetParent(_hub.transform, false);
            root.transform.position = feet;
            var light = new GameObject("light").AddComponent<Light>();
            light.transform.SetParent(root.transform, false);
            light.transform.position = feet + Vector3.up * 1.2f;
            light.type = LightType.Point;
            light.color = ArcColour;
            light.range = 10f;
            light.shadows = LightShadows.None;
            var lines = new List<LineRenderer>();
            for (int i = 0; i < BurstBolts; i++)
            {
                var line = new GameObject("bolt").AddComponent<LineRenderer>();
                line.transform.SetParent(root.transform, false);
                line.useWorldSpace = true;
                line.sharedMaterial = _burstMaterial;
                line.positionCount = 10;
                line.startColor = line.endColor = ArcColour;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                lines.Add(line);
            }
            ZombiesSounds.At("zm_tele_arc_#", feet + Vector3.up, 1f, ArcHear);
            Vector3 chest = feet + Vector3.up * 1.1f;
            float start = Time.time, nextSound = start + 0.25f;
            while (Time.time - start < BurstLength && root != null)
            {
                float left = 1f - (Time.time - start) / BurstLength;
                for (int i = 0; i < lines.Count; i++)
                {
                    LineRenderer line = lines[i];
                    line.enabled = UnityEngine.Random.value < 0.8f;
                    if (!line.enabled)
                        continue;
                    Vector3 a, b;
                    if (i == 0)
                    {
                        // the column: down from above onto the body
                        a = feet + new Vector3(UnityEngine.Random.Range(-0.4f, 0.4f), 4f, UnityEngine.Random.Range(-0.4f, 0.4f));
                        b = chest;
                    }
                    else
                    {
                        a = chest + UnityEngine.Random.insideUnitSphere * 0.3f;
                        Vector3 dir = UnityEngine.Random.onUnitSphere;
                        dir.y *= 0.6f;
                        b = a + dir.normalized * UnityEngine.Random.Range(1.2f, 2.8f) * (0.5f + left * 0.5f);
                    }
                    Jag(line, a, b);
                    line.widthMultiplier = UnityEngine.Random.Range(0.03f, 0.1f) * (0.4f + left * 0.6f);
                }
                light.intensity = (UnityEngine.Random.value < 0.15f ? 2f : UnityEngine.Random.Range(6f, 9f)) * left;
                if (Time.time >= nextSound)
                {
                    nextSound = float.MaxValue;
                    ZombiesSounds.At("zm_tele_arc_#", chest, 0.9f, ArcHear);
                }
                yield return new WaitForSeconds(0.04f);
            }
            if (root != null)
                Destroy(root);
        }

        // A bolt from a to b, jagged most in the middle
        private static void Jag(LineRenderer line, Vector3 a, Vector3 b)
        {
            float jitter = Mathf.Clamp(Vector3.Distance(a, b) * 0.09f, 0.06f, 0.35f);
            int n = line.positionCount;
            for (int k = 0; k < n; k++)
            {
                float t = k / (n - 1f);
                Vector3 p = Vector3.Lerp(a, b, t);
                if (k > 0 && k < n - 1)
                    p += UnityEngine.Random.insideUnitSphere * jitter * Mathf.Sin(t * Mathf.PI) * 1.6f;
                line.SetPosition(k, p);
            }
        }

        // ------------------------------------------------------------ the host's state, for a late joiner

        // A client: the host's teleporter, taken when this game's differs and nobody here has just pressed anything (its own
        // press goes to the host too, which may not have it yet). Off is left to the power's own sync.
        private static void TakeState(int id, byte[] data)
        {
            if (data.Length < 4 || !_all.TryGetValue(id, out ZombiesTeleporter t) || t == null || t._pad == null)
                return;
            var s = (Step)data[2];
            float left = data[3];
            if (s == Step.Off || s == t._step || t._tripRunning || Time.time - t._lastOpAt < StateQuiet)
                return;
            // Mid-press or mid-trip there: this game waits it out, as if it had been here (no trip of its own)
            if (s == Step.Warming)
                s = Step.Busy;
            if (s == Step.Busy)
            {
                if (left <= 0f)
                    return;
                t._step = Step.Busy;
                t._busySince = Time.time - 5f;   // not "just linked": the cable and lightning stay quiet
                t.StartCoroutine(t.BusyFor(left));
            }
            else
            {
                // A late joiner: its own count starts from the host's (the host's Idle ends it if it ends sooner)
                if (s == Step.Cooling)
                    t._coolRound = Mathf.Max(t._coolRound, ZombiesRounds.Round + 1);
                t._step = s;
            }
            ZombiesPlugin.Log.LogInfo($"Teleporter {id}: took the host's state ({s}{(s == Step.Busy ? $", {left:0} s left" : "")})");
        }

        private IEnumerator BusyFor(float seconds)
        {
            _tripRunning = true;
            _busyUntil = Time.time + seconds;
            yield return new WaitForSeconds(seconds);
            if (_step == Step.Busy)
                _step = AfterTrip();
            _tripRunning = false;
        }

        private Step AfterTrip() =>
            ZombiesRounds.Round < _coolRound ? Step.Cooling : ZombiesMatch.PowerIsOn ? Step.Idle : Step.Off;

        // BO's own "teleporter activate finish" (zm_theater: evt_teleporter_activate_finish), heard round the map's middle
        private void ReadySound()
        {
            if (!ZombiesNet.Headless && _pad != null)
                ZombiesSounds.At("zm_tele_ready", _padBox.size.sqrMagnitude > 0f ? _padBox.center : _pad.position, 1f, 60f);
        }

        // ------------------------------------------------------------ players away (the zombies gather meanwhile)

        private void SetAway(bool on)
        {
            if (!on)
                RoomCulling(false);
            _away = on;
            _awayId = _id;
            SendAway(on);
        }

        // Kino's baked occlusion data culls most of the side rooms' props (in-game check 2026-12-15: the clocks, table and
        // consoles missing from a room with it on, all there with it off; the user saw a side room "phasing in and out of
        // existence not solid"). The Pack-a-Punch room and the return spots draw the same either way. So the camera draws
        // without it while this player stands in a side room, and gets it back on the way home.
        private static Camera _unculled;

        private static void RoomCulling(bool off)
        {
            if (off)
            {
                Camera cam = Camera.main;
                if (cam != null && cam.useOcclusionCulling)
                {
                    cam.useOcclusionCulling = false;
                    _unculled = cam;
                    ZombiesDebug.Log("Teleporter: side room, occlusion culling off for the camera");
                }
            }
            else if (_unculled != null)
            {
                _unculled.useOcclusionCulling = true;
                _unculled = null;
            }
        }

        private static void SendAway(bool on)
        {
            _nextAwaySend = Time.time + AwayResend;
            ZombiesNet.SendMod(Channel, new[] { (byte)Op.Away, (byte)_awayId, (byte)(on ? 1 : 0) });
        }

        private static void AwayRemote(string from, int id, bool on)
        {
            if (string.IsNullOrEmpty(from))
                return;
            bool was = _awayOthers.ContainsKey(from);
            if (on)
            {
                _awayOthers[from] = (id, Time.time + AwayHold);
                _backAt.Remove(from);
            }
            else
            {
                _awayOthers.Remove(from);
                if (was)
                    _backAt[from] = Time.time;
            }
            if (was != on)
                ZombiesDebug.Log($"Teleporter {id}: {from} {(on ? "left on a trip" : "is back")}");
        }

        /// <summary>Anyone away on a teleporter trip (this player or another).</summary>
        internal static bool AnyAway => _away || _awayOthers.Count > 0;

        /// <summary>This player is away on a teleporter trip (in the Pack-a-Punch room, a side room, or on the way).</summary>
        internal static bool IsAway(Player p)
        {
            if (p == null)
                return false;
            if (p == Singleton<GameWorld>.Instance?.MainPlayer)
                return _away;
            return p.ProfileId != null && _awayOthers.TryGetValue(p.ProfileId, out var a) && a.Until > Time.time;
        }

        /// <summary>
        /// Where a zombie waits while the player it's after is away on a trip (as BO3's teleporter_poi): one of that
        /// teleporter's gather spots, else round its pad, each zombie its own place in a loose crowd (key: the zombie's).
        /// On the navmesh where there's one near. Null: no teleporter to gather by.
        /// </summary>
        internal static Vector3? GatherSpot(Player away, int key)
        {
            int id = away != null && away == Singleton<GameWorld>.Instance?.MainPlayer ? _awayId
                : away?.ProfileId != null && _awayOthers.TryGetValue(away.ProfileId, out var a) ? a.Id : 1;
            if (!_all.TryGetValue(id, out ZombiesTeleporter t) || t == null || t._pad == null)
                t = _all.Values.FirstOrDefault(x => x != null && x._pad != null);
            if (t == null)
                return null;
            uint k = (uint)key;
            Vector3 centre = t._gather.Count > 0 ? t._gather[(int)(k % (uint)t._gather.Count)] : t._pad.position;
            float angle = (k * 137.5f) % 360f, radius = 0.8f + (k / 7u % 5u) * 0.7f;
            Vector3 p = centre + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * radius;
            // On the spot's own level only: Kino's spots by the stage front could snap onto the stage or into the pocket
            // baked under it (2026-12-08)
            if (UnityEngine.AI.NavMesh.SamplePosition(p, out UnityEngine.AI.NavMeshHit hit, 2f, UnityEngine.AI.NavMesh.AllAreas)
                && Mathf.Abs(hit.position.y - centre.y) < 0.8f)
                return hit.position;
            if (UnityEngine.AI.NavMesh.SamplePosition(centre, out hit, 4f, UnityEngine.AI.NavMesh.AllAreas))
                return hit.position;
            return centre;
        }

        // ------------------------------------------------------------ a side room's power-up

        // The host: a player stopped in side room `room` of teleporter `id`; sometimes a power-up waits there (BO3's
        // struct_random_powerup_post_teleport: the room's own spot, else a step in front of where they stand)
        private static void RoomPowerUp(int id, int room)
        {
            if (!ZombiesMatch.Active || !_all.TryGetValue(id, out ZombiesTeleporter t) || t == null || room < 0 || room >= t._rooms.Count)
                return;
            if (Dice.NextDouble() >= RoomPowerUpChance)
                return;
            Spot s = t._rooms[room];
            Vector3 at = s.At + Quaternion.Euler(0f, s.Yaw, 0f) * Vector3.forward * 1.5f;
            if (t._powerupSpots.Count > 0)
            {
                Vector3 near = t._powerupSpots.OrderBy(p => Vector3.Distance(p, s.At)).First();
                if (Vector3.Distance(near, s.At) < 15f)
                    at = near;
            }
            // On the floor under it (a drop floats itself over where it's put)
            if (Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out RaycastHit floor, 4f, Physics.DefaultRaycastLayers & ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore))
                at = floor.point;
            ZombiesPlugin.Log.LogInfo($"Teleporter {id}: a power-up in side room {room}");
            ZombiesPowerUps.DropAny(at);
        }

        private bool OnPad(Vector3 feet)
        {
            Bounds stand = _padBox;
            stand.Expand(new Vector3(2f, 2f, 2f));   // round the machine (its body is solid), a metre each side
            return stand.Contains(feet);
        }

        // This player's trip: up to the Pack-a-Punch room, then back (now and then by one of the small rooms)
        private IEnumerator Away(Player player)
        {
            SetAway(true);
            Spot there = _arrive[Index(player, _arrive.Count)];
            Preload(there, ZombiesTeleportFx.RainOut + ZombiesTeleportFx.TripLength(false) + 1f);
            // Out: lightning falls over the view as the purple builds (user, 2026-12-06: "you dont get the lightning
            // falling as you prepare to teleport"), then the black frame (moved under it), the tube, the room
            ZombiesTeleportFx.PlayWarm(ZombiesTeleportFx.RainOut, null);
            yield return new WaitForSeconds(ZombiesTeleportFx.RainOut);
            ZombiesTeleportFx.PlayTrip(false);
            yield return new WaitForSeconds(ZombiesTeleportFx.TripCover(false));
            if (player == null)
            {
                SetAway(false);
                yield break;
            }
            Move(player, there);
            yield return new WaitForSeconds(ZombiesTeleportFx.TripLength(false) - ZombiesTeleportFx.TripCover(false));
            ZombiesTeleportFx.ArriveSound();
            // One way (the Giant's pads to its mainframe): there to stay
            if (_set.Stay <= 0f)
            {
                SetAway(false);
                if (player != null && !(player.HandsController is Player.FirearmController))
                    Arm(player);
                yield break;
            }
            yield return new WaitForSeconds(_set.Stay);
            if (player == null)
            {
                SetAway(false);
                yield break;
            }
            // Where it goes next (a side room now and then), its textures loaded ahead under the warmup and tube
            bool room = _rooms.Count > 0 && UnityEngine.Random.value < _set.RoomChance;
            int r = room ? UnityEngine.Random.Range(0, _rooms.Count) : 0;
            Spot home = _return[Index(player, _return.Count)];
            Preload(room ? _rooms[r] : home, HomeLead + ZombiesTeleportFx.TripLength(true) + 1f);
            // Home: the warmup sound with the screen's "3" (seen through the projection room's window; user,
            // 2026-12-07: "you hear the noise before you see anything"), then the burst with the teleport sound
            ZombiesTeleportFx.WarmSound();
            ZombiesLiveCamera.Countdown(3);
            yield return new WaitForSeconds(HomeLead);
            // Straight home is a hard cut ("no blur because player was NOT sent to a mystery room")
            ZombiesTeleportFx.PlayTrip(true);
            yield return new WaitForSeconds(ZombiesTeleportFx.TripCover(true));
            if (player == null)
            {
                SetAway(false);
                yield break;
            }
            if (room)
            {
                // As in BO3: the side rooms take the gun out of the hands (no gun, no knife) till the trip home
                // (user, 2026-12-05)
                ZombiesControls.HandsLocked = true;
                StartCoroutine(ZombiesHands.PutAway(player, "a teleporter side room", new ZombiesHands.Outcome()));
                Move(player, _rooms[r]);
                RoomCulling(true);
                // Sometimes a power-up waits in the room (the host rolls and drops it, for everyone)
                if (ZombiesNet.IsHost)
                    RoomPowerUp(_id, r);
                else
                    ZombiesNet.SendMod(Channel, new[] { (byte)Op.RoomDrop, (byte)_id, (byte)r });
                yield return new WaitForSeconds(ZombiesTeleportFx.TripLength(true) - ZombiesTeleportFx.TripCover(true));
                ZombiesTeleportFx.ArriveSound();
                yield return new WaitForSeconds(Mathf.Max(0f, RoomStay - 1.5f));
                Preload(home, 1.5f + HomeLead + ZombiesTeleportFx.TripLength(true) + 1f);
                yield return new WaitForSeconds(Mathf.Min(1.5f, RoomStay));
                if (player == null)
                {
                    ZombiesControls.HandsLocked = false;
                    SetAway(false);
                    yield break;
                }
                ZombiesTeleportFx.WarmSound();
                yield return new WaitForSeconds(HomeLead);
                if (player == null)
                {
                    ZombiesControls.HandsLocked = false;
                    SetAway(false);
                    yield break;
                }
                // The last leg home from a side room lands in a blur ("back at spawn at 12:00 with a blur")
                ZombiesTeleportFx.PlayTrip(true, blur: true);
                yield return new WaitForSeconds(ZombiesTeleportFx.TripCover(true));
                if (player == null)
                {
                    ZombiesControls.HandsLocked = false;
                    SetAway(false);
                    yield break;
                }
            }
            Move(player, home);
            ZombiesControls.HandsLocked = false;
            SetAway(false);
            yield return new WaitForSeconds(ZombiesTeleportFx.TripLength(true) - ZombiesTeleportFx.TripCover(true));
            ZombiesTeleportFx.ArriveSound();
            // Back at spawn with empty hands (from a side room, or the gun left in Pack-a-Punch when the trip went):
            // another gun out (user, 2026-12-05)
            if (player != null && (room || !(player.HandsController is Player.FirearmController)))
                Arm(player);
        }

        // A gun back in the hands: the last one if it's still carried, else the first gun in a weapon slot
        private static void Arm(Player player)
        {
            if (player == null || player.HandsController is Player.FirearmController)
                return;
            Weapon gun = null;
            Item last = player.LastEquippedWeaponOrKnifeItem;
            foreach (EquipmentSlot s in new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster })
                if (player.Equipment.GetSlot(s)?.ContainedItem is Weapon w)
                {
                    if (w == last)
                    {
                        gun = w;
                        break;
                    }
                    gun = gun ?? w;
                }
            if (gun == null)
                return;
            try
            {
                player.SetInHands(gun, result =>
                {
                    if (result.Failed)
                        ZombiesPlugin.Log.LogWarning($"Zombies teleporter: the {gun.LocalizedName()} never came out: {result.Error}");
                });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies teleporter: couldn't put a gun in the hands: {e.Message}");
            }
        }

        // Each player their own spot of the set (the profile id spreads them)
        private static int Index(Player player, int count) => (int)((uint)(player.ProfileId ?? "").GetHashCode() % (uint)count);

        // Moves the player (the screen effect is played by the caller, which moves it while the screen is covered)
        // The place a trip lands, its textures streamed in ahead (user, 2026-12-13: "i teleported to a side room ... it took
        // about all the time i had there to load everything into it"): EFT streams texture mips by what the camera sees, so
        // a cut showed the new place at its lowest mips until the streaming caught up. A disabled camera there, set to
        // preload (Unity's StreamingController, made for camera cuts), loads them while the tube covers the screen
        private static void Preload(Spot spot, float seconds)
        {
            if (ZombiesNet.Headless || !QualitySettings.streamingMipmapsActive)
                return;
            try
            {
                Camera main = ZombiesInteraction.ActiveCamera;
                if (main == null)
                    return;
                var go = new GameObject("KZ teleporter preload");
                go.transform.SetPositionAndRotation(spot.At + Vector3.up * 1.6f, Quaternion.Euler(0f, spot.Yaw, 0f));
                Camera cam = go.AddComponent<Camera>();
                cam.CopyFrom(main);
                cam.enabled = false;
                cam.targetTexture = null;
                cam.fieldOfView = 100f;
                go.AddComponent<StreamingController>().SetPreloading(seconds, false, null);
                Destroy(go, seconds + 0.5f);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"teleporter: preload failed ({e.Message})");
            }
        }

        private static void Move(Player player, Spot spot)
        {
            player.Teleport(spot.At + Vector3.up * 0.1f, false);
            player.MovementContext.Rotation = new Vector2(spot.Yaw, 0f);
        }

        private void PadSound(string name) => Sound(_pad, name);

        private void Sound(Transform holder, string name)
        {
            if (holder == null || ZombiesNet.Headless)
                return;
            foreach (AudioSource a in holder.GetComponentsInChildren<AudioSource>(true))
                if (a.name == name)
                {
                    if (_ourSounds.TryGetValue(a, out var own))
                    {
                        if (a.clip == null)
                            a.clip = ZombiesSounds.Clip(own.Clip);
                        a.volume = own.Volume * ZombiesSounds.Volume(ZombiesSounds.Group.MapSounds);
                    }
                    a.Stop();
                    a.Play();
                    return;
                }
        }

        // ------------------------------------------------------------ the electricity

        private void MakeArcs()
        {
            Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
            if (_arcMaterial == null && shader != null)
                _arcMaterial = new Material(shader) { name = "KZ_Teleporter_Arc" };
            foreach (Arc a in _arcs)
            {
                var line = new GameObject("KZ teleporter arc").AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                line.useWorldSpace = true;
                line.sharedMaterial = _arcMaterial;
                line.positionCount = 10;
                line.widthMultiplier = 0.035f;
                line.startColor = line.endColor = ArcColour;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.enabled = false;
                a.Line = line;
            }
        }

        // A glow's renderers on their glow, or back on their own (hidden) materials. A piece whose own material carries a
        // texture in _SpecMap (Kino bakes a brightened copy of the surface's colour texture there) glows as an additive
        // overlay of that texture over the real surface: its detail shows through and, writing no depth, it cannot
        // z-fight the surface it copies (user, 2026-12-05 evening: "fighting on the texture level ... seems solid unlike
        // the video"). One without falls back to the flat unlit colour.
        private void SetGlow(Glow g, bool on)
        {
            if (g.On == on)
                return;
            g.On = on;
            int shown = 0;
            foreach (var (r, own) in g.Renderers)
            {
                if (r == null)
                    continue;
                if (!on)
                {
                    r.sharedMaterials = own;
                    if (g.Hidden.Contains(r))
                        r.enabled = false;
                    continue;
                }
                var glowing = new Material[own.Length];
                for (int i = 0; i < glowing.Length; i++)
                    glowing[i] = GlowMaterial(g, own[i]);
                if (Array.Exists(glowing, m => m == null))
                    continue;
                r.sharedMaterials = glowing;
                r.enabled = true;
                shown++;
            }
            if (on)
                ZombiesDebug.Log($"Teleporter glow on: {g.Name}, {shown} of {g.Renderers.Count} renderer(s), shader {(g.Overlays.Count > 0 ? "overlay " + g.Overlays.Values.First()?.shader?.name : g.Material?.shader?.name ?? "none")}");
            if (on)
                SetGlowLevel(g, 1f);
        }

        private static Material GlowMaterial(Glow g, Material own)
        {
            // A cable glows flat with its running pulse, not as a copy of its own (black) surface
            Texture tex = !g.Cable && own != null && own.HasProperty("_SpecMap") ? own.GetTexture("_SpecMap") : null;
            // A bundled model's glow piece carries its glow texture as its colour map
            if (tex == null && !g.Cable && own != null && own.name.StartsWith("zm_tele_glow"))
                tex = own.mainTexture;
            if (tex != null && g.Swirl)
                tex = SwirlTexture();
            if (tex != null)
            {
                if (g.Overlays.TryGetValue(own, out Material m))
                    return m;
                Shader add = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive");
                if (add != null)
                {
                    m = new Material(add) { name = "KZ_Teleporter_Glow_Overlay", mainTexture = tex };
                    m.SetFloat("_InvFade", HardEdge);
                    if (g.Swirl)
                        m.mainTextureScale = new Vector2(0.25f, 1f);
                    g.Overlays[own] = m;
                    return m;
                }
            }
            // Pieces with no texture of their own (the stage spots' and projector's beam cones): light added on top,
            // faded by the mesh's vertex alpha, a third strong. Drawn as a solid blend they were flat yellow and white
            // sheets across the stage (user, 2026-12-05 SPT walkthrough)
            if (g.Material == null)
            {
                Shader add = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive");
                Shader shader = add ?? Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    g.Material = new Material(shader) { name = "KZ_Teleporter_Glow", color = g.Colour, mainTexture = add != null ? Texture2D.whiteTexture : null };
                    g.Material.SetFloat("_InvFade", HardEdge);
                    // Only the link cable runs its length along u (about 1.5 a metre); the mainframe's cable runs along
                    // v and glows steady. 0.22 repeats a u: one glow every 3 m
                    if (add != null && g.Pulsed)
                    {
                        g.Material.mainTexture = Pulse();
                        g.Material.mainTextureScale = new Vector2(0.22f, 1f);
                    }
                }
            }
            return g.Material;
        }

        // The legacy particle shaders fade a soft particle out where it nears the surface behind it (soft particles,
        // _InvFade per metre). A glow lies 2 mm off the surface it lights, so it faded to nothing wherever the game draws
        // soft particles: the mainframe's rings and the pad's lamps never showed (user, 2026-12-06: "no swirling lights on
        // the pad", "pad lighting too and cable lighting"). A fade this steep only softens the last few hundredths of a mm.
        private const float HardEdge = 1000f;

        // The mainframe's swirl (BO3: lights chasing round its rings once the power is on): along u a bright band with a
        // soft tail over a dim glow, each ring (v) a little further round than the last so the bands read as a spiral.
        private static Texture2D _swirl;
        private static Texture2D SwirlTexture()
        {
            if (_swirl != null)
                return _swirl;
            const int w = 128, h = 32;
            _swirl = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "KZ_Teleporter_Swirl", wrapMode = TextureWrapMode.Repeat };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = Mathf.Repeat(x / (float)w + y / (float)h * 0.5f, 1f);
                    float band = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Abs(u - 0.15f) / 0.15f), 1.5f);
                    float tail = u > 0.15f ? Mathf.Clamp01(1f - (u - 0.15f) / 0.45f) * 0.35f : 0f;
                    float v = Mathf.Max(0.3f, band, tail + 0.3f);
                    _swirl.SetPixel(x, y, new Color(v, v, v, 1f));
                }
            _swirl.Apply();
            return _swirl;
        }

        // A light beam's cone (the stage spots', the projector's): a faint haze. A third strong, the cones were "absolutely
        // immense glow ... not smooth or natural" (user, 2026-12-05). Everything else (the pad's rings, the lamps, the
        // cable) glows full.
        private const float BeamStrength = 0.06f, PieceStrength = 0.5f;

        // The link cable's light runs along it in pulses, as BO3's (walkthrough, 7:16-7:24): a band texture scrolled
        private static Texture2D _pulse;
        private static Texture2D Pulse()
        {
            if (_pulse != null)
                return _pulse;
            // The cable stays black; small blue glows drift along it one after another, spaced apart (user, 2026-12-07:
            // "the cable going from the pad to portal should be black, with a drifting small blue glow going from the pad to
            // mainframe one after the other with spacing"; the pad is the spawn's, the mainframe the stage's teleporter).
            // Additive: black adds nothing, so the cable's own black shows.
            // One glow per repeat, with a short fading tail behind it. The colour is in the texture (the tint is grey)
            const int n = 128;
            _pulse = new Texture2D(n, 4, TextureFormat.RGBA32, false) { name = "KZ_Teleporter_Pulse", wrapMode = TextureWrapMode.Repeat };
            var blue = new Color(0.1f, 0.35f, 1f);
            var core = new Color(0.55f, 0.8f, 1f);
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n;
                float d = u - 0.5f;
                float glow = Mathf.Exp(-d * d / (2f * 0.027f * 0.027f));   // about 20 cm across on the cable
                float tail = d > 0f ? Mathf.Exp(-d / 0.1f) * 0.3f : 0f;   // fading about 45 cm behind it (higher u: it runs toward lower u)
                float level = Mathf.Max(glow, tail);
                Color c = Color.Lerp(blue, core, glow * glow) * level;
                for (int y = 0; y < 4; y++)
                    _pulse.SetPixel(x, y, c);
            }
            _pulse.Apply();
            return _pulse;
        }

        // Particles/Additive draws 2 x tint x texture: half the colour is the colour itself at level 1
        private static void SetGlowLevel(Glow g, float level)
        {
            if (g.Material != null)
            {
                g.Material.color = g.Colour * level;
                if (g.Material.HasProperty("_TintColor"))
                {
                    Color beam = g.Colour * (0.5f * level);
                    beam.a = g.Beam ? BeamStrength : PieceStrength;
                    g.Material.SetColor("_TintColor", beam);
                }
            }
            Color tint = g.Colour * (0.5f * level);
            tint.a = 1f;
            foreach (Material m in g.Overlays.Values)
                if (m != null)
                    m.SetColor("_TintColor", tint);
        }

        // A tube's lightning (Kino: the three glass tubes over the pad, user 2026-12-06: "animated electricity for when power
        // is on, then when the teleporter is on and linked you get the other electricity"). Its glow is the tube's own arc
        // texture added on top; the texture jumps to another stretch of arcs and flips now and then, and blinks out for a
        // moment: calm once the power is on, busier and brighter once linked, wild while the pad warms up.
        private void Crackle(Glow g, bool linked)
        {
            float jump = _step == Step.Warming ? 1f : linked ? 0.6f : 0.3f;
            float blank = _step == Step.Warming ? 0.03f : linked ? 0.08f : 0.18f;
            float lo = _step == Step.Warming ? 1.5f : linked ? 1.0f : 0.6f, hi = _step == Step.Warming ? 2.2f : linked ? 1.4f : 1.0f;
            SetGlowLevel(g, UnityEngine.Random.value < blank ? 0f : UnityEngine.Random.Range(lo, hi));
            foreach (Material m in g.Overlays.Values)
            {
                if (m == null || UnityEngine.Random.value >= jump)
                    continue;
                m.mainTextureScale = new Vector2(UnityEngine.Random.value < 0.5f ? 1f : -1f, 1f);
                m.mainTextureOffset = new Vector2(UnityEngine.Random.value, 0f);
            }
        }

        // The swirl's lights move every frame (the arcs' 20 a second would step them): slow once the power is on, faster
        // once linked, racing while the pad warms up
        private void Swirl()
        {
            bool linked = Linked;
            float speed = _step == Step.Warming ? 2.5f : linked ? 1f : 0.5f;
            _swirlPhase = Mathf.Repeat(_swirlPhase - Time.deltaTime * speed, 1f);
            foreach (Glow g in _glows)
                if (g.Swirl && g.On)
                    foreach (Material m in g.Overlays.Values)
                        if (m != null)
                            m.mainTextureOffset = new Vector2(_swirlPhase, 0f);
        }

        // Linked: from the mainframe's link through the warmup and the beam's moment; the trip itself unlinks the pad, so the
        // cable and lightning go quiet while the players are away (user, 2026-12-06: "the cable to the pad stays glowing
        // when returning from a teleport")
        private bool Linked => _step == Step.Linked || _step == Step.Warming || (_step == Step.Busy && Time.time - _busySince < 1.5f);

        // Every arc redrawn a few times a tenth of a second: jagged, flickering, wilder as the pad warms up
        private void DrawArcs()
        {
            bool power = _step != Step.Off;
            bool linked = Linked;
            float wild = _step == Step.Warming ? 2f : 1f;
            foreach (Arc a in _arcs)
            {
                if (a.Line == null)
                    continue;
                // No lightning before the link: linking at the mainframe is what starts it (user, 2026-12-05, from BO3's
                // walkthrough). Once linked the prongs crackle on and off, the strikes on the core hold, all of them while
                // it warms up
                bool on = linked;
                float chance = !on ? 0f : _step == Step.Warming ? 0.95f : a.Linked ? 0.6f : 0.45f;
                a.Line.enabled = UnityEngine.Random.value < chance;
                if (!a.Line.enabled)
                    continue;
                float length = Vector3.Distance(a.A, a.B);
                float jitter = Mathf.Clamp(length * 0.08f, 0.05f, 0.35f) * wild;
                int n = a.Line.positionCount;
                for (int i = 0; i < n; i++)
                {
                    float t = i / (n - 1f);
                    Vector3 p = Vector3.Lerp(a.A, a.B, t);
                    if (i > 0 && i < n - 1)
                        p += UnityEngine.Random.insideUnitSphere * jitter;
                    a.Line.SetPosition(i, p);
                }
                // Thick enough to read from the pad 5 m below, as BO3's do round the dome's top (user, 2026-12-07: "electricity
                // on inside uppper bit at 7:42")
                a.Line.widthMultiplier = UnityEngine.Random.Range(0.04f, 0.09f) * (wild > 1f ? 1.5f : 1f);
            }
            foreach (Glow g in _glows)
            {
                bool on = g.Unlinked ? power && !linked : g.Linked ? linked : power;
                SetGlow(g, on);
                if (on)
                {
                    SetGlowLevel(g, _step == Step.Warming ? UnityEngine.Random.Range(1.2f, 1.8f) : UnityEngine.Random.Range(0.85f, 1.05f));
                    // From the spawn pad in the lobby to the teleporter on the stage (user, 2026-12-07: "they should go
                    // from spawn to the teleporter"; they ran the other way). u rises toward the lobby pad, so a rising
                    // offset carries the glows toward lower u, the stage: 0.67 is about 2 m a second, twice that while
                    // the teleporter warms up
                    if (g.Pulsed && g.Material != null)
                        g.Material.mainTextureOffset = new Vector2(Time.time * (_step == Step.Warming ? 1.35f : 0.67f), 0f);
                    if (g.Electric)
                        Crackle(g, linked);

                }
            }
            foreach (Light l in _lights)
            {
                if (l == null)
                    continue;
                l.enabled = power;
                float level = _step == Step.Warming ? 2.5f : linked ? 1.4f : 0.7f;
                l.intensity = _lightBase[l] * level * UnityEngine.Random.Range(0.6f, 1.2f);
            }
        }
    }
}
