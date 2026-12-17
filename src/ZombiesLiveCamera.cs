using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;

namespace KennerZombies
{
    /// <summary>
    /// A live camera on a zombies map (user, 2026-12-05: "the camera in the pap room ... shows the players in the pap room
    /// as they are there ... see players in full shooting and their camos"). BO3's Kino films the Pack-a-Punch room and
    /// shows it on the theatre screen (its model is p7_zm_kin_screen_theater_extracam: BO3's live "extra camera") and on
    /// the TVs. The map names its pieces:
    ///   "[Live Camera fov]": where the camera stands and looks (fov in degrees, 50 if left out). A trigger BoxCollider in
    ///   it or under it is the room it films: the picture runs while a player (not a zombie) is inside;
    ///   "[Live Screen]": its renderers show the picture while it runs, and their own look otherwise;
    ///   "[Live Screen Static]": the same, but TV static (with the power on) while nobody is in the room;
    ///   "[Live Glow]": the camera's lens (Kino: the projection room's projector on its side, BO3's theater_extracam),
    ///   glowing while it films (user, 2026-12-07: "the projector on its side in pap should have a glow in the camera").
    /// Nothing before the power is on. The picture is old film (the user's choice, 2026-12-05): black and white, a little
    /// warm, grainy, flickering, with now and then a scratch, its exposure following the room so a dim room still reads.
    /// It is rendered small (320 x 180) twelve times a second, only while a screen is in view, and read back without
    /// stalling the game (an async GPU readback). Each game films the players it sees, so nothing is sent over the network.
    /// As the power comes on, the "[Live Screen]" screens first run a film leader counting down 5 to 1 (and 3 to 1 for the
    /// teleporter: Countdown) (BO3's Kino counts
    /// down on the theatre screen as it lowers, walkthrough 8:08), drawn here, then the camera takes over. With the power on
    /// and nobody filmed, the theatre screen loops a 3-2-1 leader (user, 2026-12-08: "the default cinema screen should
    /// have a classic old 3, 2, 1 countdown that just loops"; it showed an empty white film frame).
    /// </summary>
    internal class ZombiesLiveCamera : MonoBehaviour
    {
        // 480 x 270 with light grain (user 2026-12-08: "make it clearer too - too much grain"; was 320 x 180, grain 0.13)
        private const int W = 480, H = 270;
        private const float Interval = 1f / 12f, StaticInterval = 1f / 20f, SeeDistance = 80f;

        private class LiveScreen
        {
            public Renderer R;
            public Material[] Own;
            public bool Static;
        }

        private enum Show { Own, Static, Feed, Countdown }

        // The leader: its numbers, a second each, then a white flash. Five as the power comes on; three as the teleporter
        // fires and before a trip home (BO3's Kino: "3", "2", "1" on the theatre screen, walkthrough 11:11 and 8:16)
        private static ZombiesLiveCamera _inst;
        private int _countdownFrom = 5;
        private float CountdownLength => _countdownFrom + 0.3f;
        private bool _powerWas;
        private float _countdownStart = -100f, _nextLeader;
        private Texture2D _leader;
        private Material _leaderMat;
        private Color32[] _lpx;
        // The leader's fixed parts per pixel, worked out once: where the sweep reaches it (0..1 of a turn), how much of the
        // rings' dark line is on it (1 none, 0 all), and how much each number's ink covers it
        private float[] _lAngle, _lRing;
        private byte[][] _lInk;
        // The looping leader while nobody is filmed: 3, 2, 1, a short flash, again
        private const int LoopFrom = 3;
        private const float LoopLength = LoopFrom + 0.3f;
        private float _loopStart;
        // How long the screens take to come down as the power comes on (their "[Power Move ... seconds]" parent): nothing
        // on them till then (user, 2026-12-08: "the screen should not show anything until it is fully down then the
        // projector turns on")
        private float _lowerFor;


        private string _location;
        private Transform _at;
        private float _fov = 50f;
        private Bounds _room;
        private readonly List<LiveScreen> _screens = new List<LiveScreen>();
        private Show _showing = Show.Own;

        private Camera _cam;
        private RenderTexture _rt;
        private Transform _glowAt;
        private GameObject _glow;
        private Transform _glowCore, _glowHalo;
        private Light _glowLight;
        private Material _glowMat;
        private Texture2D _glowTex;
        private float _nextReport, _lastMean = -1f, _lastSpread = -1f;
        private Texture2D _feed, _noise;
        private Material _feedMat, _staticMat;
        private Color32[] _px;
        private float[] _vignette;
        private float _next, _nextStatic, _gain = 2f;
        private bool _pending;
        private uint _seed = 0x9E3779B9u;

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location != _location)
            {
                _location = location;
                Scan(location);
            }
            if (_at == null || ZombiesNet.Headless)
                return;

            bool power = ZombiesMatch.PowerIsOn;
            if (power && !_powerWas)
            {
                _countdownFrom = 5;
                _countdownStart = Time.time + _lowerFor;
            }
            _powerWas = power;
            Show want = !power || Time.time < _countdownStart ? Show.Own
                : Time.time < _countdownStart + CountdownLength ? Show.Countdown
                : AnyoneIn() ? Show.Feed : Show.Static;
            if (want != _showing)
            {
                Swap(want);
                if (want == Show.Static)
                {
                    _loopStart = Time.time;
                    _nextLeader = 0f;
                }
            }
            if (want == Show.Countdown && Time.time >= _nextLeader)
            {
                _nextLeader = Time.time + Interval;
                Leader(Time.time - _countdownStart, _countdownFrom);
            }
            if (want == Show.Static && Time.time >= _nextStatic)
            {
                _nextStatic = Time.time + StaticInterval;
                _staticMat.mainTextureOffset = new Vector2(Rand(), Rand());
            }
            // The theatre screen while nobody is filmed: an old leader counting 3, 2, 1 over and over
            if (want == Show.Static && Time.time >= _nextLeader && AnyScreenSeen())
            {
                _nextLeader = Time.time + Interval;
                Leader((Time.time - _loopStart) % LoopLength, LoopFrom);
            }
            if (want == Show.Feed && Time.time >= _next && !_pending && AnyScreenSeen())
            {
                _next = Time.time + Interval;
                Film();
            }
            Glow(want == Show.Feed);
            if (ZombiesDebug.On && Time.time >= _nextReport)
            {
                _nextReport = Time.time + 3f;
                Vector3 me = ZombiesPlugin.CurrentPlayer(out _, out Player p) ? ((Component)p).transform.position : Vector3.zero;
                ZombiesDebug.Log($"live camera: showing {want}, someone in the room {AnyoneIn()}, a screen seen {AnyScreenSeen()}, "
                    + $"frame pending {_pending}, last frame mean {_lastMean:0.000} spread {_lastSpread:0.000} gain {_gain:0.00}; me at {me}, in the room {_room.Contains(me + Vector3.up * 0.5f)}");
            }
        }

        // The lens glowing while the camera films: a warm core and halo facing the viewer, and a little light on the room
        private void Glow(bool on)
        {
            if (_glowAt == null)
                return;
            if (!on)
            {
                if (_glow != null && _glow.activeSelf)
                    _glow.SetActive(false);
                return;
            }
            if (_glow == null)
            {
                _glow = new GameObject("zm_live_glow");
                _glow.transform.SetPositionAndRotation(_glowAt.position, _glowAt.rotation);
                if (_glowTex == null)
                {
                    const int n = 64;
                    _glowTex = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "KZ_LiveGlow", wrapMode = TextureWrapMode.Clamp };
                    var px = new Color32[n * n];
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                        {
                            float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f, r = Mathf.Sqrt(dx * dx + dy * dy);
                            float v = Mathf.Clamp01(1f - r);
                            v = v * v * (0.35f + 0.65f * Mathf.Exp(-r * r * 18f));
                            byte b = (byte)(v * 255f);
                            px[y * n + x] = new Color32(b, b, b, b);
                        }
                    _glowTex.SetPixels32(px);
                    _glowTex.Apply(false);
                }
                Shader add = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (add != null && _glowMat == null)
                    _glowMat = new Material(add) { name = "KZ_LiveGlow", mainTexture = _glowTex };
                if (_glowMat != null && _glowMat.HasProperty("_TintColor"))
                    _glowMat.SetColor("_TintColor", new Color(1f, 0.92f, 0.78f, 0.85f));
                _glowCore = Quad("core", 0.3f);
                _glowHalo = Quad("halo", 1.1f);
                ZombiesDebug.Log($"live camera lens glow at {_glowAt.position}, shader {(_glowMat != null ? _glowMat.shader.name : "none")}");
                var lg = new GameObject("light");
                lg.transform.SetParent(_glow.transform, false);
                lg.transform.localPosition = new Vector3(0f, 0f, 0.15f);
                _glowLight = lg.AddComponent<Light>();
                _glowLight.type = LightType.Point;
                _glowLight.color = new Color(1f, 0.9f, 0.75f);
                _glowLight.range = 3.5f;
                _glowLight.intensity = 0.8f;
                _glowLight.shadows = LightShadows.None;
            }
            if (!_glow.activeSelf)
                _glow.SetActive(true);
            // facing whoever looks at it; a projector's flicker
            Camera cam = Camera.main;
            float flick = 0.88f + 0.12f * Mathf.PerlinNoise(Time.time * 9f, 0.3f);
            // facing the viewer and drawn a little towards them, out of the lens's recess and the body round it
            foreach (Transform q in new[] { _glowCore, _glowHalo })
                if (q != null && cam != null)
                {
                    Vector3 toEye = (cam.transform.position - _glowAt.position).normalized;
                    q.position = _glowAt.position + toEye * (q == _glowHalo ? 0.25f : 0.15f);
                    q.rotation = Quaternion.LookRotation(-toEye, Vector3.up);
                }
            if (_glowHalo != null)
                _glowHalo.localScale = Vector3.one * 0.9f * (0.95f + 0.05f * flick);
            if (_glowLight != null)
                _glowLight.intensity = 0.8f * flick;
        }

        // A quad with white vertex colours: the particle shaders multiply by them, and the built-in quad has none
        private static Mesh _glowQuad;

        private Transform Quad(string name, float size)
        {
            if (_glowQuad == null)
            {
                _glowQuad = new Mesh { name = "KZ_LiveGlowQuad" };
                _glowQuad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
                _glowQuad.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
                _glowQuad.colors = new[] { Color.white, Color.white, Color.white, Color.white };
                _glowQuad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
                _glowQuad.RecalculateBounds();
            }
            var q = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            q.GetComponent<MeshFilter>().sharedMesh = _glowQuad;
            q.transform.SetParent(_glow.transform, false);
            q.transform.localPosition = Vector3.zero;
            q.transform.localScale = Vector3.one * size;
            var r = q.GetComponent<Renderer>();
            r.sharedMaterial = _glowMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return q.transform;
        }

        private void Awake() => _inst = this;

        private void OnDestroy() => Clear();

        /// <summary>
        /// The leader counting down from <paramref name="from"/> (1-5) on the live screens now, then back to the camera (or
        /// static). Only with the power on (the screens are dark before). Each game runs its own, nothing is sent.
        /// </summary>
        public static void Countdown(int from)
        {
            ZombiesLiveCamera c = _inst;
            if (c == null || c._at == null || !ZombiesMatch.PowerIsOn)
                return;
            c._countdownFrom = Mathf.Clamp(from, 1, 5);
            c._countdownStart = Time.time;
            c._nextLeader = 0f;
        }

        // ------------------------------------------------------------ the map's pieces

        private void Scan(string location)
        {
            Clear();
            if (location == null || !ZombiesMaps.Is(location))
                return;
            bool roomFound = false;
            foreach (Transform t in FindObjectsOfType<Transform>(true))
            {
                string n = t.name;
                if (!n.StartsWith("[Live ") || t.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                int close = n.IndexOf(']');
                if (close < 0)
                    continue;
                string[] w = n.Substring(6, close - 6).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0)
                    continue;
                if (w[0] == "Camera")
                {
                    // "[Live Camera] room" under "[Live Camera 60]" is the room's box, not the camera: taken as the camera
                    // (found after its parent), the picture came from the room's middle looking at the back wall (2026-12-07)
                    if (t.parent != null && t.parent.name.StartsWith("[Live Camera"))
                        continue;
                    _at = t;
                    if (w.Length > 1 && float.TryParse(w[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fov))
                        _fov = Mathf.Clamp(fov, 10f, 120f);
                    Collider c = t.GetComponentInChildren<Collider>(true);
                    if (c != null)
                    {
                        _room = ZombiesTraps.ShapeBounds(c);
                        c.enabled = false;   // only its shape is wanted (a trigger here would catch the game's own casts)
                        roomFound = true;
                    }
                }
                else if (w[0] == "Glow")
                    _glowAt = t;
                else if (w[0] == "Screen")
                {
                    bool isStatic = w.Length > 1 && w[1] == "Static";
                    foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
                        _screens.Add(new LiveScreen { R = r, Own = r.sharedMaterials, Static = isStatic });
                    for (Transform up = t; up != null; up = up.parent)
                    {
                        // "[Power Move x y z seconds]": the screen comes down over the seconds
                        string[] m = up.name.StartsWith("[Power Move ") && up.name.IndexOf(']') > 0
                            ? up.name.Substring(12, up.name.IndexOf(']') - 12).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries) : null;
                        if (m != null && m.Length >= 4 && float.TryParse(m[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lower))
                            _lowerFor = Mathf.Max(_lowerFor, lower + 0.3f);
                    }
                }
            }
            if (_at == null)
                return;
            // a match that is already powered (a late join) skips the leader
            _powerWas = ZombiesMatch.PowerIsOn;
            if (!roomFound || _screens.Count == 0)
            {
                ZombiesPlugin.Log.LogWarning($"Live camera: {(roomFound ? "no [Live Screen]" : "no room box under [Live Camera]")}; no live camera");
                _at = null;
                _screens.Clear();
                return;
            }
            ZombiesPlugin.Log.LogInfo($"Live camera: {_screens.Count} screen part(s), room {_room.size.x:0.0} x {_room.size.y:0.0} x {_room.size.z:0.0} m{(_glowAt != null ? ", lens glow" : "")}");
            ZombiesDebug.Log($"live camera at {_at.position} looking {_at.forward}, room {_room.min} to {_room.max}");
        }

        private void Clear()
        {
            if (_showing != Show.Own)
                Swap(Show.Own);
            _showing = Show.Own;
            _screens.Clear();
            _at = null;
            _glowAt = null;
            if (_glow != null)
                Destroy(_glow);
            _glow = null;
            _fov = 50f;
            _pending = false;
            if (_cam != null)
                Destroy(_cam.gameObject);
            _cam = null;
            if (_rt != null)
            {
                _rt.Release();
                Destroy(_rt);
            }
            _rt = null;
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { _feed, _noise, _feedMat, _staticMat, _leader, _leaderMat, _glowMat, _glowTex })
                if (o != null)
                    Destroy(o);
            _feed = _noise = _leader = null;
            _feedMat = _staticMat = _leaderMat = _glowMat = null;
            _glowTex = null;
            _countdownStart = -100f;
            _lowerFor = 0f;
        }

        // ------------------------------------------------------------ what the screens show

        private void Swap(Show show)
        {
            if (show != Show.Own)
                Materials();
            foreach (LiveScreen s in _screens)
            {
                if (s.R == null)
                    continue;
                Material m = show == Show.Feed ? _feedMat
                    : show == Show.Countdown ? (s.Static ? _staticMat : _leaderMat)
                    : show == Show.Static ? (s.Static ? _staticMat : _leaderMat) : null;
                if (m == null)
                {
                    s.R.sharedMaterials = s.Own;
                    continue;
                }
                var mats = new Material[s.Own.Length];
                for (int i = 0; i < mats.Length; i++)
                    mats[i] = m;
                s.R.sharedMaterials = mats;
            }
            _showing = show;
        }

        private void Materials()
        {
            Shader unlit = Shader.Find("Sprites/Default");
            if (_feed == null)
            {
                _feed = new Texture2D(W, H, TextureFormat.RGBA32, false) { name = "KZ_LiveFeed", wrapMode = TextureWrapMode.Clamp };
                _px = new Color32[W * H];
                for (int i = 0; i < _px.Length; i++)
                    _px[i] = new Color32(0, 0, 0, 255);
                _feed.SetPixels32(_px);
                _feed.Apply(false);
            }
            if (_noise == null)
            {
                const int nw = 160, nh = 120;
                _noise = new Texture2D(nw, nh, TextureFormat.RGBA32, false) { name = "KZ_LiveStatic", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point };
                var n = new Color32[nw * nh];
                for (int i = 0; i < n.Length; i++)
                {
                    byte v = (byte)(40 + Rand() * 190f);
                    n[i] = new Color32(v, v, v, 255);
                }
                _noise.SetPixels32(n);
                _noise.Apply(false);
            }
            if (_feedMat == null && unlit != null)
                _feedMat = new Material(unlit) { name = "KZ_LiveFeed", mainTexture = _feed, color = new Color(0.9f, 0.9f, 0.9f) };
            if (_staticMat == null && unlit != null)
                _staticMat = new Material(unlit) { name = "KZ_LiveStatic", mainTexture = _noise, color = new Color(0.55f, 0.55f, 0.6f) };
            if (_leader == null)
            {
                _leader = new Texture2D(W, H, TextureFormat.RGBA32, false) { name = "KZ_LiveLeader", wrapMode = TextureWrapMode.Clamp };
                _lpx = new Color32[W * H];
            }
            if (_leaderMat == null && unlit != null)
                _leaderMat = new Material(unlit) { name = "KZ_LiveLeader", mainTexture = _leader, color = new Color(0.9f, 0.9f, 0.9f) };
        }

        // ------------------------------------------------------------ the countdown leader

        // One frame of an old film leader t seconds in, counting down from `from`, as BO3's Kino screen shows it
        // (walkthrough 11:11): a pale grey frame, two dark rings, the second's sweep darkening it clockwise from twelve, a
        // big dark serif number in the middle (hud\zm_leader_digits.png, Times bold 1-5); a white flash after the last;
        // grain, flicker, a scratch now and then. The old 5 x 7 block digits read as a computer font (user, 2026-12-06).
        // The rings, the sweep's angles and the numbers' ink are worked out once (LeaderBase): the leader now loops on the
        // theatre screen whenever nobody is filmed, so each frame is lookups only.
        private void Leader(float t, int from)
        {
            if (_lpx == null || _leader == null)
                return;
            if (_vignette == null)
                BuildVignette();
            if (_lAngle == null)
                LeaderBase();
            int second = Mathf.FloorToInt(t);
            bool flash = second >= from;
            int digit = Mathf.Clamp(from - second, 1, 5);
            float sweep = t - second;                       // 0..1 of this second
            byte[] ink = _lInk?[digit - 1];
            float flicker = 0.9f + Rand() * 0.12f;
            int scratch = Rand() < 0.35f ? (int)(Rand() * W) : -10;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    float v;
                    if (flash)
                        v = 0.95f;
                    else
                    {
                        v = _lAngle[i] < sweep ? 0.6f : 0.8f;
                        v = 0.22f + (v - 0.22f) * _lRing[i];
                        if (ink != null && ink[i] != 0)
                            v = Mathf.Lerp(v, 0.07f, ink[i] / 255f);
                    }
                    v = v * flicker * _vignette[i] + (Rand() - 0.5f) * 0.1f;
                    if (x == scratch || x == scratch + 1)
                        v = v * 0.4f + 0.5f;
                    v = Mathf.Clamp01(v);
                    _lpx[i] = new Color32((byte)(v * 255f), (byte)(v * 247f), (byte)(v * 232f), 255);
                }
            _leader.SetPixels32(_lpx);
            _leader.Apply(false);
        }

        // The leader's fixed parts, per pixel: the sweep's angle, the rings, and each number's ink (from the digits atlas)
        private void LeaderBase()
        {
            int n = W * H;
            _lAngle = new float[n];
            _lRing = new float[n];
            float cx = W * 0.5f, cy = H * 0.5f;
            float outer = H * 0.47f, inner = H * 0.38f;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    float dx = x + 0.5f - cx, dy = y + 0.5f - cy, r = Mathf.Sqrt(dx * dx + dy * dy);
                    // clockwise from twelve (texture y runs up, so twelve is +y), over the whole frame
                    float angle = Mathf.Atan2(dx, dy) / (Mathf.PI * 2f);
                    _lAngle[i] = angle < 0f ? angle + 1f : angle;
                    float ring = Mathf.Min(Mathf.Abs(r - outer), Mathf.Abs(r - inner));
                    _lRing[i] = ring < 2.2f ? Mathf.Clamp01(ring - 1.2f) : 1f;
                }
            Texture2D d = ZombiesDowned.LoadPng("zm_leader_digits.png");
            if (d == null)
            {
                ZombiesPlugin.Log.LogWarning("Live screens: hud\\zm_leader_digits.png is missing (leader drawn without numbers)");
                return;
            }
            Color32[] digits = d.GetPixels32();
            int dw = d.width, dh = d.height;
            Destroy(d);
            // a cell of the atlas (one fifth of its width) per number, drawn 62% of the frame high in the middle
            int cellW = dw / 5;
            float gh = H * 0.62f, gs = dh / gh, gw = cellW / gs;
            float gx0 = cx - gw * 0.5f, gy0 = cy - gh * 0.5f;
            _lInk = new byte[5][];
            for (int k = 0; k < 5; k++)
            {
                var ink = new byte[n];
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        float lx = x + 0.5f - gx0, ly = y + 0.5f - gy0;
                        if (lx < 0f || ly < 0f || lx >= gw || ly >= gh)
                            continue;
                        int ax = k * cellW + Mathf.Min(cellW - 1, (int)(lx * gs));
                        int ay = Mathf.Min(dh - 1, (int)(ly * gs));
                        ink[y * W + x] = digits[ay * dw + ax].a;
                    }
                _lInk[k] = ink;
            }
        }

        // ------------------------------------------------------------ filming

        // A player (not a zombie) in the filmed room
        private bool AnyoneIn()
        {
            List<Player> players = Singleton<GameWorld>.Instance?.AllAlivePlayersList;
            if (players == null)
                return false;
            foreach (Player p in players)
                if (p != null && !p.IsAI && _room.Contains(((Component)p).transform.position + Vector3.up * 0.5f))
                    return true;
            return false;
        }

        // Only worth filming while this game can see one of the screens
        private bool AnyScreenSeen()
        {
            if (!ZombiesPlugin.CurrentPlayer(out _, out Player me))
                return false;
            Vector3 eye = ((Component)me).transform.position;
            foreach (LiveScreen s in _screens)
                if (s.R != null && s.R.isVisible && s.R.bounds.SqrDistance(eye) < SeeDistance * SeeDistance)
                    return true;
            return false;
        }

        private void Film()
        {
            if (_cam == null)
            {
                var go = new GameObject("zm_live_camera");
                DontDestroyOnLoad(go);
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false;
                _cam.nearClipPlane = 0.05f;
                _cam.farClipPlane = 40f;
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = Color.black;
                // Forward, no HDR or MSAA: EFT's deferred set-up (its own lighting and image effects hang off the main
                // camera) left the theatre screen plain white (user, 2026-12-07)
                _cam.renderingPath = RenderingPath.Forward;
                _cam.allowHDR = false;
                _cam.allowMSAA = false;
                _cam.useOcclusionCulling = false;
                _rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { name = "KZ_LiveCamera" };
                _rt.Create();
                _cam.targetTexture = _rt;
                Camera main = Camera.main;
                _cam.cullingMask = (main != null ? main.cullingMask : ~0) & ~(1 << 5);   // not the UI
                BuildVignette();
            }
            _cam.fieldOfView = _fov;
            _cam.transform.SetPositionAndRotation(_at.position, _at.rotation);

            // Your own head and body parts your first-person view hides (shadows only), shown for the frame while you
            // are in the room, as the scores' portraits do
            List<Renderer> shown = null;
            if (ZombiesPlugin.CurrentPlayer(out _, out Player me) && _room.Contains(((Component)me).transform.position + Vector3.up * 0.5f))
            {
                shown = new List<Renderer>();
                foreach (Renderer r in me.GetComponentsInChildren<Renderer>(false))
                    if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    {
                        r.shadowCastingMode = ShadowCastingMode.On;
                        shown.Add(r);
                    }
            }
            var ambientMode = RenderSettings.ambientMode;
            Color ambient = RenderSettings.ambientLight;
            float ambientIntensity = RenderSettings.ambientIntensity;
            try
            {
                // A second camera misses the game's screen-space ambient, so the room gets a flat one for the frame
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.3f, 0.3f, 0.3f);
                RenderSettings.ambientIntensity = 1f;
                _cam.Render();
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"live camera frame failed: {e.Message}");
                return;
            }
            finally
            {
                RenderSettings.ambientMode = ambientMode;
                RenderSettings.ambientLight = ambient;
                RenderSettings.ambientIntensity = ambientIntensity;
                if (shown != null)
                    foreach (Renderer r in shown)
                        if (r != null)
                            r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                _pending = true;
                AsyncGPUReadback.Request(_rt, 0, TextureFormat.RGBA32, OnFrame);
                return;
            }
            // No async readback on this machine: read it straight back (a small stall, 12 times a second)
            RenderTexture before = RenderTexture.active;
            RenderTexture.active = _rt;
            _feed.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
            RenderTexture.active = before;
            _px = _feed.GetPixels32();
            Develop();
        }

        private void OnFrame(AsyncGPUReadbackRequest request)
        {
            _pending = false;
            if (request.hasError || _feed == null || _px == null)
                return;
            Unity.Collections.NativeArray<Color32> data = request.GetData<Color32>();
            if (data.Length != _px.Length)
                return;
            data.CopyTo(_px);
            Develop();
        }

        // The old-film look: grey from the colour, exposure following the room, a soft shoulder and a little contrast,
        // the frame's flicker, grain, a dark edge, now and then a scratch, and a warm tint
        private void Develop()
        {
            int n = _px.Length;
            double sum = 0;
            for (int i = 0; i < n; i += 7)
            {
                Color32 c = _px[i];
                sum += (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f;
            }
            float mean = (float)(sum / ((n + 6) / 7));
            double dev = 0;
            for (int i = 0; i < n; i += 7)
            {
                Color32 c = _px[i];
                float d = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f - mean;
                dev += d * d;
            }
            _lastMean = mean;
            _lastSpread = Mathf.Sqrt((float)(dev / ((n + 6) / 7)));
            _gain = Mathf.Lerp(_gain, Mathf.Clamp(0.4f / Mathf.Max(mean, 0.01f), 0.8f, 4f), 0.2f);
            float flicker = 0.92f + Rand() * 0.1f;
            int scratch = Rand() < 0.3f ? (int)(Rand() * W) : -10;
            for (int i = 0; i < n; i++)
            {
                Color32 c = _px[i];
                float v = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f * _gain;
                v = v / (1f + v * 0.4f) * 1.3f;
                v = (v - 0.5f) * 1.15f + 0.5f;
                v = v * flicker * _vignette[i] + (Rand() - 0.5f) * 0.05f;
                int x = i % W;
                if (x == scratch || x == scratch + 1)
                    v = v * 0.4f + 0.5f;
                v = Mathf.Clamp01(v);
                _px[i] = new Color32((byte)(v * 255f), (byte)(v * 243f), (byte)(v * 220f), 255);
            }
            _feed.SetPixels32(_px);
            _feed.Apply(false);
        }

        private void BuildVignette()
        {
            _vignette = new float[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float dx = (x + 0.5f) / W * 2f - 1f, dy = (y + 0.5f) / H * 2f - 1f;
                    _vignette[y * W + x] = Mathf.Clamp01(1.08f - 0.45f * (dx * dx + dy * dy));
                }
        }

        // A cheap random number (0..1) for the grain: thousands a frame, so not UnityEngine.Random
        private float Rand()
        {
            _seed ^= _seed << 13;
            _seed ^= _seed >> 17;
            _seed ^= _seed << 5;
            return (_seed & 0xFFFFFF) / 16777216f;
        }
    }
}
