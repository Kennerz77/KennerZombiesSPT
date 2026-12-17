using System;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Kino der Toten's teleporter on the screen, timed frame by frame from the user's BO3 walkthrough (trip out 11:14.5-
    /// 11:19.5 at 4 frames a second; trip home 8:18-8:20) and the user's own account (2026-12-06: "blue/purple lightning
    /// falls down the screen and gets denser, main tp sound has you going through a spiralling tube of purple and light
    /// until you eventually teleport to the location with a slight quick screen blurring"):
    ///   out: the view under the dome tints purple (1 s, the lamps glowing); then the screen is purple, lightning streaks
    ///   falling down it, thin and few at first, thicker and denser, with orbs drifting and a few full bolts (1.75 s); then
    ///   straight into the tube, purple and light spiralling round a white-violet core, rings rushing past, streaks flying
    ///   out (1.9 s); a cut to the new place, seen through a quick blur that clears in under half a second.
    ///   home: a quick burst of orbs (0.25 s), the tube (1.6 s), the cut and the blur.
    /// The player is moved while the screen is covered (TripCover), so the cut lands on the new place. The teleporter's 2D
    /// sound (BO3 teleport_2d_fnt, sounds\zm_teleport_in.wav) starts as the purple fills the screen. Lightning is BO3's
    /// fxt_lightning_beam_trail (hud\zm_teleport_streak.png); the tube, rings and orbs are drawn here once.
    /// Reworked from the user's next pass (2026-12-06: "you dont get the lightning falling as you prepare to teleport, the
    /// teleporting is late, the teleport tunnel effect plays late and you dont zap out of it with a slight screen blur and
    /// it turns the screen upside down"): the falling lightning now plays over the live view through the pad's warmup
    /// (PlayWarm, thin and few at first, denser and more purple to the end); at the warmup's end a white-violet flash, the
    /// player moved under it, straight into the tube; then the cut, a zap of light and the blur clearing (drawn the right
    /// way up). The tint and rain no longer come before the trip out.
    /// Retimed to the walkthrough measured at 0.1 s with the BO3 sounds found in its audio (2026-12-07): the rain runs only
    /// the 1.7 s after the countdown (not through it), then a black frame, the tube, the cut; no white flash.
    /// A match on a TeleportIn map starts with the sound alone: BO3's Kino fades in from black with no screen effect
    /// (walkthrough 0:40-0:42).
    /// </summary>
    internal static class ZombiesTeleportFx
    {
        // The trip out: a black frame, the tube; home: a burst of orbs, the tube; then the new place. Measured frame by
        // frame (0.1 s) on the user's walkthrough, both trips (2026-12-07, user: "the sounds and whats happening are a
        // touch off"): out, the purple rain runs 1.7 s (PlayWarm), the screen goes black 0.2 s (7:44.4, 11:17.4), the
        // tube 1.8-1.9 s, the cut at 3.8 s; home, the orbs burst 0.2 s (8:18.2), the tube 1.9 s, the cut at 2.1 s. The cut
        // is hard, except the last leg home from a side room, which lands in a clearing blur
        private const float Black = 0.2f, TubeOut = 1.9f, BurstHome = 0.2f, TubeHome = 1.9f, Arrive = 0.6f;

        /// <summary>How long the purple rain over the view runs before the trip out (BO3: 7:42.6-7:44.3).</summary>
        public const float RainOut = 1.7f;

        /// <summary>Seconds from PlayTrip until the screen is fully covered and the player can be moved.</summary>
        public static float TripCover(bool home) => home ? BurstHome : Black * 0.5f;

        /// <summary>Seconds from PlayTrip until the cut to the new place.</summary>
        public static float TripLength(bool home) => home ? BurstHome + TubeHome : Black + TubeOut;

        // The warmup's lightning over the live view: when it started, how long it runs, whether this player is still on the pad
        private static float _warmStart = -1f, _warmLength;
        private static Func<bool> _warmStill;

        /// <summary>
        /// The pad warming up under this player: lightning falls over the view, building for the warmup's length, while
        /// still() holds (stepping off the pad ends it).
        /// </summary>
        public static void PlayWarm(float length, Func<bool> still)
        {
            if (ZombiesNet.Headless)
                return;
            Load();
            _warmStart = Time.realtimeSinceStartup;
            _warmLength = Mathf.Max(0.5f, length);
            _warmStill = still;
            Scatter();
        }

        private static bool Warming => _warmStart >= 0f && Time.realtimeSinceStartup - _warmStart < _warmLength;

        private static readonly Color Purple = new Color(0.36f, 0.25f, 0.64f), Orb = new Color(1f, 0.62f, 1f), Bolt = new Color(0.9f, 0.82f, 1f);
        private static readonly Color Light = new Color(0.82f, 0.72f, 1f);
        private static readonly System.Random Rng = new System.Random();

        private static float _tripStart = -1f;
        private static bool _home, _blur;

        // The arrival's clock: from the first frame seen after the cut, not the trip's start (user, 2026-12-13: "when i
        // returned to spawn from that side room i have no screen blur": the jump's hitch outlasted the 0.4 s blur)
        private static float _arriveAt = -1f;

        // How far into the arrival now (seconds), or -1 before the cut
        private static float SinceArrival()
        {
            if (_tripStart < 0f)
                return -1f;
            float now = Time.realtimeSinceStartup;
            if (now - _tripStart < TripLength(_home))
                return -1f;
            if (_arriveAt < 0f)
                _arriveAt = now;
            return now - _arriveAt;
        }
        private static Texture2D _bolt, _white, _vortex, _orb, _ring;
        private static bool _tried;

        private const int Orbs = 48, Streaks = 26, Drops = 150, Rings = 7;
        private static readonly float[] _orbX = new float[Orbs], _orbY = new float[Orbs], _orbSize = new float[Orbs], _orbSpeed = new float[Orbs];
        private static readonly float[] _streakAngle = new float[Streaks], _streakPhase = new float[Streaks], _streakSpeed = new float[Streaks];
        // the falling lightning: each drop its x, when it starts (0..1 of the rain), its speed, length and width
        private static readonly float[] _dropX = new float[Drops], _dropAt = new float[Drops], _dropSpeed = new float[Drops], _dropLength = new float[Drops], _dropWidth = new float[Drops];
        private static float _nextBolts;
        private static readonly float[] _boltX = new float[3], _boltV = new float[3];

        /// <summary>Whether a trip's effect is on the screen now (the arrival blur included).</summary>
        public static bool TripPlaying
        {
            get
            {
                if (_tripStart < 0f)
                    return false;
                float after = SinceArrival();
                return after < 0f || (_blur && after < Arrive);
            }
        }

        /// <summary>Kept for callers: a trip's effect is playing.</summary>
        public static bool Playing => TripPlaying;

        /// <summary>How much of the arrival blur is on the view now, 0..1 (TeleportBlur on the camera reads it).</summary>
        internal static float BlurAmount
        {
            get
            {
                if (_tripStart < 0f || !_blur)
                    return 0f;
                float after = SinceArrival();
                if (after < 0f || after >= Arrive)
                    return 0f;
                float k = 1f - after / Arrive;
                return k * k;
            }
        }

        /// <summary>
        /// A teleporter trip out (to the Pack-a-Punch room) or home. sound: the teleport sound with it (a trip home plays
        /// it ahead, with Sound()); blur: the new place clears out of a blur rather than a hard cut.
        /// </summary>
        public static void PlayTrip(bool home = false, bool sound = true, bool blur = false)
        {
            if (ZombiesNet.Headless)
                return;
            Load();
            _home = home;
            _blur = blur;
            _tripStart = Time.realtimeSinceStartup;
            _arriveAt = -1f;
            _warmStart = -1f;
            Scatter();
            if (sound)
                Sound();
            if (blur)
            ZombiesDebug.Log($"Teleport effect: trip {(home ? "home" : "out")}{(blur ? ", blurred arrival" : "")}");
        }

        /// <summary>The teleport sound alone (BO3 teleport_2d_fnt): with the black frame out, with the burst home.</summary>
        public static void Sound()
        {
            if (!ZombiesNet.Headless)
                ZombiesSounds.Head("zm_teleport_in", 1f);
        }

        /// <summary>
        /// The pad's warmup (BO3 warmup.wav) on this player's head: what is heard first on a trip home, 1.8 s before the
        /// burst, as the screen shows its "3" (8:16.5, 11:49.5, 11:57.4: "you hear the noise before you see anything").
        /// </summary>
        public static void WarmSound()
        {
            if (!ZombiesNet.Headless)
                ZombiesSounds.Head("zm_teleport_warmup", 1f);
        }

        /// <summary>The landing (BO3 beam_fx), heard on each arrival: 11:19.5 in the PaP room, 11:53.4 in a side room, 12:01.3 home.</summary>
        public static void ArriveSound()
        {
            if (!ZombiesNet.Headless)
                ZombiesSounds.Head("zm_teleport_beam", 1f);
        }

        // Where this play's orbs, streaks and drops are
        private static void Scatter()
        {
            for (int i = 0; i < Orbs; i++)
            {
                _orbX[i] = (float)Rng.NextDouble();
                _orbY[i] = (float)Rng.NextDouble() * 1.2f;
                _orbSize[i] = 0.012f + 0.05f * (float)(Rng.NextDouble() * Rng.NextDouble());
                _orbSpeed[i] = 0.1f + 0.35f * (float)Rng.NextDouble();
            }
            for (int i = 0; i < Streaks; i++)
            {
                _streakAngle[i] = (float)Rng.NextDouble() * 360f;
                _streakPhase[i] = (float)Rng.NextDouble();
                _streakSpeed[i] = 0.8f + 1.2f * (float)Rng.NextDouble();
            }
            for (int i = 0; i < Drops; i++)
            {
                _dropX[i] = (float)Rng.NextDouble();
                // more and more of them as the rain goes on, but plenty from the start (user, 2026-12-07: "there wasnt much
                // of falling lightning when i initiated the teleport"): BO3's is heavy by 0.4 s of its 1.7
                _dropAt[i] = (float)Rng.NextDouble() * 0.7f;
                _dropSpeed[i] = 2.2f + 2.5f * (float)Rng.NextDouble();
                _dropLength[i] = 0.08f + 0.3f * (float)Rng.NextDouble();
                _dropWidth[i] = (float)Rng.NextDouble();
            }
            _nextBolts = 0f;
        }

        /// <summary>A match fading in on a TeleportIn map: BO3's Kino has no screen effect there, only the sound.</summary>
        public static void Play()
        {
            if (ZombiesNet.Headless)
                return;
            ZombiesSounds.Head("zm_teleport_in", 1f);
            ZombiesDebug.Log("Teleport effect: match start (sound only)");
        }

        /// <summary>Over everything (call on Repaint).</summary>
        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint || _white == null)
                return;
            if (!TripPlaying)
            {
                if (!Warming)
                    return;
                if (_warmStill != null && !_warmStill())
                {
                    _warmStart = -1f;
                    return;
                }
                Color was = GUI.color;
                DrawRain(Time.realtimeSinceStartup - _warmStart, _warmLength, false, true);
                GUI.color = was;
                return;
            }
            float t = Time.realtimeSinceStartup - _tripStart;
            Color old = GUI.color;
            Matrix4x4 m = GUI.matrix;
            float cut = TripLength(_home);
            if (t >= cut)
            {
                if (_blur)
                    DrawArrive(Mathf.Max(0f, SinceArrival()) / Arrive);
            }
            else if (_home)
            {
                if (t < BurstHome)
                    DrawRain(t, BurstHome, true);
                else
                    DrawTube(t - BurstHome);
            }
            else if (t < Black)
                DrawBlack();
            else
                DrawTube(t - Black);
            GUI.matrix = m;
            GUI.color = old;
        }

        // The black frame between the rain and the tube (the player is moved under it)
        private static void DrawBlack()
        {
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _white);
        }

        // The purple screen with lightning falling down it, sparse and thin at first, thicker and denser to the end; orbs
        // drifting and a full bolt now and then. A home trip's burst: orbs flying out from the middle instead
        // over: the warmup's rain over the live view, its purple thin and building rather than filling the screen
        private static void DrawRain(float t, float length, bool burst, bool over = false)
        {
            float sw = Screen.width, sh = Screen.height;
            float p = Mathf.Clamp01(t / length);
            // over: BO3 tints the view at once (7:42.6, purple +0.2 the first frame), then thickens
            float a = burst ? 0.6f + 0.3f * p : over ? 0.3f + 0.35f * p : 0.5f + 0.4f * p;
            GUI.color = new Color(Purple.r, Purple.g, Purple.b, a);
            GUI.DrawTexture(new Rect(0, 0, sw, sh), _white);
            if (!burst)
            {
                // the falling streaks
                for (int i = 0; i < Drops; i++)
                {
                    float age = p - _dropAt[i];
                    if (age < 0f)
                        continue;
                    float y = (age * _dropSpeed[i] * 1.6f % 1.4f - 0.3f) * sh;
                    float len = _dropLength[i] * sh * (0.6f + 0.8f * p);
                    float w = Mathf.Max(1.5f, sh / 720f * (1f + 2.5f * _dropWidth[i] * p));
                    float fade = Mathf.Clamp01(age / 0.08f);
                    GUI.color = new Color(Light.r, Light.g, Light.b, 0.25f * fade);
                    GUI.DrawTexture(new Rect(_dropX[i] * sw - w * 2f, y, w * 5f, len), _white);
                    GUI.color = new Color(1f, 0.97f, 1f, 0.85f * fade);
                    GUI.DrawTexture(new Rect(_dropX[i] * sw - w / 2f, y, w, len), _white);
                }
                // a full bolt or two cracking down, more often as it builds
                if (_bolt != null)
                {
                    float now = Time.realtimeSinceStartup;
                    if (now >= _nextBolts)
                    {
                        _nextBolts = now + Mathf.Lerp(0.15f, 0.06f, p) + 0.06f * (float)Rng.NextDouble();
                        for (int i = 0; i < _boltX.Length; i++)
                        {
                            _boltX[i] = Rng.NextDouble() < 0.55 + 0.4 * p ? (float)Rng.NextDouble() : -1f;
                            _boltV[i] = (float)Rng.NextDouble();
                        }
                    }
                    for (int i = 0; i < _boltX.Length; i++)
                    {
                        if (_boltX[i] < 0f)
                            continue;
                        float w = sh * 0.08f;
                        var r = new Rect(_boltX[i] * sw - w / 2f, 0f, w, sh);
                        GUI.color = new Color(Bolt.r, Bolt.g, Bolt.b, 0.3f);
                        GUI.DrawTextureWithTexCoords(new Rect(r.x - w, r.y, w * 3f, r.height), _bolt, new Rect(0f, _boltV[i], 1f, 0.6f));
                        GUI.color = new Color(1f, 1f, 1f, 0.85f);
                        GUI.DrawTextureWithTexCoords(r, _bolt, new Rect(0f, _boltV[i], 1f, 0.6f));
                    }
                }
            }
            // orbs: drifting down and swelling as the rain ends (BO3: big soft orbs just before the tube); a home burst
            // flies them out from the middle
            if (_orb != null)
            {
                int shown = burst ? Orbs : Mathf.Clamp((int)(Orbs * (0.35f + 0.65f * p)), 0, Orbs);
                for (int i = 0; i < shown; i++)
                {
                    float size = _orbSize[i] * sh * (burst ? 2.2f : 1f + 1.6f * p * p);
                    float x, y;
                    if (burst)
                    {
                        float ang = _orbX[i] * Mathf.PI * 2f, dist = (0.1f + _orbY[i]) * p * 0.6f * sh;
                        x = sw / 2f + Mathf.Cos(ang) * dist;
                        y = sh / 2f + Mathf.Sin(ang) * dist;
                    }
                    else
                    {
                        x = (_orbX[i] + 0.03f * Mathf.Sin(t * 2f + i)) * sw;
                        y = ((_orbY[i] + t * _orbSpeed[i]) % 1.2f - 0.1f) * sh;
                    }
                    float fa = 0.55f + 0.45f * Mathf.Sin(t * 9f + i);
                    GUI.color = new Color(Orb.r, Orb.g, Orb.b, fa * Mathf.Clamp01(t / 0.15f));
                    GUI.DrawTexture(new Rect(x - size / 2f, y - size / 2f, size, size), _orb);
                }
            }
        }

        // The tube: purple and light spiralling round a white-violet core (the rays turning, a counter-turning copy over
        // them), rings of light rushing out past the view, streaks flying out from the core
        private static void DrawTube(float t)
        {
            float sw = Screen.width, sh = Screen.height;
            var centre = new Vector2(sw / 2f, sh / 2f);
            float big = Mathf.Max(sw, sh) * 1.7f;
            float pulse = 1f + 0.06f * Mathf.Sin(t * 7f);
            GUI.color = Purple;
            GUI.DrawTexture(new Rect(0, 0, sw, sh), _white);
            Matrix4x4 m = GUI.matrix;
            if (_vortex != null)
            {
                GUIUtility.RotateAroundPivot(t * 70f, centre);
                float s = big * pulse;
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(centre.x - s / 2f, centre.y - s / 2f, s, s), _vortex);
                GUI.matrix = m;
                GUIUtility.RotateAroundPivot(-t * 45f + 17f, centre);
                s = big * 1.15f;
                GUI.color = new Color(1f, 1f, 1f, 0.35f);
                GUI.DrawTexture(new Rect(centre.x - s / 2f, centre.y - s / 2f, s, s), _vortex);
                GUI.matrix = m;
            }
            // the tube's rings: each grows from the core out past the view, turning as it comes (the spiral)
            if (_ring != null)
                for (int i = 0; i < Rings; i++)
                {
                    float q = (t * 0.9f + i / (float)Rings) % 1f;
                    float s = Mathf.Lerp(0.05f, 2.2f, q * q * q) * Mathf.Max(sw, sh);
                    GUIUtility.RotateAroundPivot(q * 160f + i * 51f, centre);
                    GUI.color = new Color(Light.r, Light.g, Light.b, 0.55f * Mathf.Sin(q * Mathf.PI));
                    GUI.DrawTexture(new Rect(centre.x - s / 2f, centre.y - s / 2f, s, s), _ring);
                    GUI.matrix = m;
                }
            // streaks: thin white lines flying out past the view
            for (int i = 0; i < Streaks; i++)
            {
                float q = (_streakPhase[i] + t * _streakSpeed[i]) % 1f;
                float dist = Mathf.Lerp(0.08f, 0.9f, q * q) * big * 0.5f;
                float len = (0.03f + 0.12f * q) * sh;
                GUIUtility.RotateAroundPivot(_streakAngle[i] + t * 40f, centre);
                GUI.color = new Color(1f, 0.95f, 1f, 0.75f * Mathf.Sin(q * Mathf.PI));
                GUI.DrawTexture(new Rect(centre.x + dist, centre.y - 1f, len, Mathf.Max(2f, sh / 540f)), _white);
                GUI.matrix = m;
            }
            // a few orbs drifting out from the core
            if (_orb != null)
                for (int i = 0; i < Orbs; i += 3)
                {
                    float ang = _orbX[i] * Mathf.PI * 2f + t * 1.2f, q = (_orbY[i] + t * _orbSpeed[i] * 1.5f) % 1f;
                    float dist = q * sh * 0.6f, size = _orbSize[i] * sh * (0.6f + q);
                    GUI.color = new Color(Orb.r, Orb.g, Orb.b, 0.6f * Mathf.Sin(q * Mathf.PI));
                    GUI.DrawTexture(new Rect(centre.x + Mathf.Cos(ang) * dist - size / 2f, centre.y + Mathf.Sin(ang) * dist - size / 2f, size, size), _orb);
                }
            // the core's glow breathing
            if (_orb != null)
            {
                float c = sh * (0.12f + 0.02f * Mathf.Sin(t * 11f));
                GUI.color = new Color(1f, 0.92f, 1f, 0.9f);
                GUI.DrawTexture(new Rect(centre.x - c / 2f, centre.y - c / 2f, c, c), _orb);
            }
        }

        // The new place: a zap of light out of the tube, then the blur clearing (TeleportBlur's blurred copy of the view,
        // drawn here so it is the right way up) under a last violet-white haze
        private static void DrawArrive(float p)
        {
            float k = 1f - Mathf.Clamp01(p);
            var all = new Rect(0, 0, Screen.width, Screen.height);
            // (the blur itself is the game's own double vision and radial blur: ZombiesTrapFeel.ScreenBlur)
            float zap = p < 0.08f ? 1f - p / 0.08f : 0f;
            GUI.color = new Color(0.85f, 0.78f, 1f, Mathf.Max(0.45f * k * k * k, 0.85f * zap));
            GUI.DrawTexture(all, _white);
        }

        private static void Load()
        {
            if (_tried)
                return;
            _tried = true;
            _white = Texture2D.whiteTexture;
            _bolt = ZombiesDowned.LoadPng("zm_teleport_streak.png");
            if (_bolt != null)
                _bolt.wrapMode = TextureWrapMode.Repeat;
            else
                ZombiesPlugin.Log.LogWarning("Teleport effect: hud\\zm_teleport_streak.png is missing");
            _orb = MakeOrb(64);
            _vortex = MakeVortex(512);
            _ring = MakeRing(256);
        }

        // A soft round glow, white (tinted when drawn)
        private static Texture2D MakeOrb(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "KZ_TeleportOrb", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * (0.6f + 0.4f * a);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        // A ring of light for the tube, uneven round its edge (a spiral arm brighter on one side), white (tinted when drawn)
        private static Texture2D MakeRing(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "KZ_TeleportRing", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy), ang = Mathf.Atan2(dy, dx);
                    float band = Mathf.Exp(-Mathf.Pow((r - 0.82f) / 0.06f, 2f));
                    float arm = 0.35f + 0.65f * Mathf.Pow(0.5f + 0.5f * Mathf.Sin(ang * 2f + r * 6f), 2f);
                    float a = Mathf.Clamp01(band * arm);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        // The tunnel: violet rays of uneven brightness round a white-violet core, deeper purple at the rim, see-through at the
        // corners so the square never shows as it turns. The rays curve (a spiral), so turning the texture spirals it
        private static Texture2D MakeVortex(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "KZ_TeleportVortex", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            var rng = new System.Random(1935);
            const int waves = 7;
            var freq = new int[waves];
            var phase = new float[waves];
            var amp = new float[waves];
            for (int i = 0; i < waves; i++)
            {
                freq[i] = 9 + rng.Next(40);
                phase[i] = (float)rng.NextDouble() * Mathf.PI * 2f;
                amp[i] = 0.4f + (float)rng.NextDouble();
            }
            var deep = new Color(0.24f, 0.14f, 0.5f);
            var light = new Color(0.72f, 0.6f, 0.98f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy), ang = Mathf.Atan2(dy, dx);
                    float rays = 0f;
                    for (int i = 0; i < waves; i++)
                        rays += amp[i] * Mathf.Sin((ang + r * 2.2f) * freq[i] + phase[i]);
                    rays = Mathf.Clamp01(0.5f + rays * 0.12f);
                    rays = Mathf.Pow(rays, 1.6f);
                    Color c = Color.Lerp(deep, light, rays * Mathf.Clamp01(r * 2.2f));
                    float core = Mathf.Exp(-r / 0.07f);
                    c = Color.Lerp(c, new Color(1f, 0.95f, 1f), core);
                    c += new Color(0.4f, 0.32f, 0.5f) * Mathf.Exp(-r / 0.16f);   // the hazy cloud round the core
                    float a = Mathf.Clamp01((1f - r) / 0.25f);
                    px[y * n + x] = new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), a);
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }
    }

    /// <summary>
    /// The quick blur a teleport lands in (user, 2026-12-06: "a slight quick screen blurring"): on the main camera, the view
    /// shrunk to an eighth and grown back, laid over the sharp view by ZombiesTeleportFx.BlurAmount. Switched on by a trip,
    /// it switches itself off once the trip is over, so it costs nothing the rest of the time.
    /// </summary>
    internal class TeleportBlur : MonoBehaviour
    {
        /// <summary>The view, blurred, as the last frame left it (ZombiesTeleportFx draws it over the screen).</summary>
        public static RenderTexture Blurred { get; private set; }

        public static void Attach()
        {
            Camera cam = Camera.main;
            if (cam == null)
                return;
            if (!cam.TryGetComponent(out TeleportBlur blur))
                blur = cam.gameObject.AddComponent<TeleportBlur>();
            blur.enabled = true;
        }

        private void Update()
        {
            // A trap's shock blurs the view too (ZombiesTrapFeel)
            if (!ZombiesTeleportFx.TripPlaying && ZombiesTrapFeel.Blur <= 0f)
                enabled = false;
        }

        private void OnDisable()
        {
            if (Blurred != null)
            {
                Blurred.Release();
                Destroy(Blurred);
                Blurred = null;
            }
        }

        // The view passes through untouched; a blurred copy is kept beside it. Laid over the view with a material blit
        // it came out upside down (the sprite shader doesn't undo Direct3D's flipped render textures), so the overlay is
        // drawn on the GUI instead
        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            Graphics.Blit(src, dst);
            if (src == null || Mathf.Max(ZombiesTeleportFx.BlurAmount, ZombiesTrapFeel.Blur) <= 0.01f)
                return;
            int w = Mathf.Max(8, src.width), h = Mathf.Max(8, src.height);
            if (Blurred == null || Blurred.width != w / 2 || Blurred.height != h / 2)
            {
                if (Blurred != null)
                {
                    Blurred.Release();
                    Destroy(Blurred);
                }
                Blurred = new RenderTexture(w / 2, h / 2, 0, src.format) { name = "KZ_TeleportBlur", filterMode = FilterMode.Bilinear };
            }
            RenderTexture b = RenderTexture.GetTemporary(w / 4, h / 4, 0, src.format);
            RenderTexture c = RenderTexture.GetTemporary(w / 8, h / 8, 0, src.format);
            b.filterMode = c.filterMode = FilterMode.Bilinear;
            Graphics.Blit(src, Blurred);
            Graphics.Blit(Blurred, b);
            Graphics.Blit(b, c);
            Graphics.Blit(c, b);
            Graphics.Blit(b, Blurred);
            RenderTexture.ReleaseTemporary(b);
            RenderTexture.ReleaseTemporary(c);
        }
    }
}
