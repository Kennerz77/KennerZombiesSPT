using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// What a running electric or fire trap does to the local player standing in it (user, 2026-12-08). Electric: without
    /// Jugger-Nog one shock downs you; with it you can walk through, each shock (one on stepping in, another every
    /// <see cref="ShockEvery"/> s while you stay) takes <see cref="JuggShock"/> health, with arcs crackling in front of you,
    /// a slight blur after and a second of slower walking. Fire: flames over the bottom of the view and health burning
    /// away for as long as you stand in it. Each game hurts its own player only (ZombiesSlaps), as a zombie's hit does;
    /// god mode, the pause and the grace after a revive keep you safe, as they do from slaps.
    /// </summary>
    internal static class ZombiesTrapFeel
    {
        private const float ShockEvery = 2f, JuggShock = 170f, ZapFor = 0.55f, BlurFor = 1.3f, SlowFor = 1f, SlowTo = 0.45f;
        private const float BurnPerSecond = 30f, BurnTick = 0.25f, BurnFade = 1.2f;
        private static readonly Color ArcColour = new Color(0.75f, 0.5f, 1f);

        private static float _nextShock = -100f, _zapStart = -100f, _slowUntil = -100f, _lastBurn = -100f, _nextBurn;
        private static readonly List<LineRenderer> Arcs = new List<LineRenderer>();
        private static Transform _arcRoot;
        private static Material _arcMaterial;
        private static float _nextJitter;
        private static Texture2D _flames;

        /// <summary>Walking speed while shocked (ZombiesPerks multiplies the walk and the sprint by it).</summary>
        public static float MoveFactor => Mathf.Min(ZombiesMatch.Active && Time.time < _slowUntil ? SlowTo : 1f, ZombiesNova.GasSlow);

        /// <summary>How much of the after-shock blur is on the view, 0..1 (ScreenBlur draws it).</summary>
        public static float Blur
        {
            get
            {
                // The Nova 6 gas blurs the view too, as long as you stand in it
                float gas = ZombiesNova.GasBlur;
                float after = Time.time - _zapStart - ZapFor * 0.5f;
                if (after < 0f || after >= BlurFor)
                    return gas;
                float k = 1f - after / BlurFor;
                return Mathf.Max(gas, k * k);
            }
        }

        public static void Reset()
        {
            _nextShock = _zapStart = _slowUntil = _lastBurn = -100f;
            ShowArcs(false);
            GiveBlurBack();
        }

        /// <summary>The local player is standing in this running trap this frame.</summary>
        public static void Touch(Player me, bool fire)
        {
            if (me == null || ZombiesSlaps.IsDown || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                return;
            bool safe = ZombiesDebug.NoSlaps?.Value == true || ZombiesPause.Paused || Time.time < ZombiesSlaps.SafeUntil;
            if (fire)
            {
                if (Time.time - _lastBurn > BurnFade)
                    ZombiesSounds.At("zm_trap_fire_ignite_#", me.Transform.position + Vector3.up, 0.8f, 20f);
                _lastBurn = Time.time;
                if (!safe && Time.time >= _nextBurn)
                {
                    _nextBurn = Time.time + BurnTick;
                    ZombiesSlaps.Hit(me, true, BurnPerSecond * BurnTick);
                }
                return;
            }
            if (Time.time < _nextShock)
                return;
            _nextShock = Time.time + ShockEvery;
            _zapStart = Time.time;
            _slowUntil = Time.time + SlowFor;
            ZombiesSounds.At("zm_trap_zap_#", me.Transform.position + Vector3.up * 1.4f, 1f, 20f);
            if (safe)
                return;
            if (ZombiesPerks.Has("jugg"))
                ZombiesSlaps.Hit(me, true, JuggShock);
            else
                ZombiesSlaps.DownNow(me);
            ZombiesPlugin.Log.LogInfo($"Zombies: shocked by a trap ({(ZombiesPerks.Has("jugg") ? $"-{JuggShock:0}" : "down, no Jugger-Nog")})");
        }

        /// <summary>Every frame in a match: the arcs in front of the view while a shock lasts.</summary>
        public static void Tick()
        {
            ScreenBlur(Mathf.Max(Blur, ZombiesTeleportFx.BlurAmount));
            bool zapping = Time.time - _zapStart < ZapFor;
            if (!zapping)
            {
                ShowArcs(false);
                return;
            }
            Camera cam = Camera.main;
            if (cam == null)
                return;
            if (_arcRoot == null || _arcRoot.parent != cam.transform)
                MakeArcs(cam.transform);
            ShowArcs(true);
            if (Time.time < _nextJitter)
                return;
            _nextJitter = Time.time + 0.04f;
            float k = 1f - (Time.time - _zapStart) / ZapFor;
            foreach (LineRenderer line in Arcs)
            {
                line.enabled = Random.value < 0.8f;
                if (!line.enabled)
                    continue;
                // Across the view at arm's length, each from a side towards the middle, jagged
                Vector3 from = new Vector3(Random.Range(-0.32f, 0.32f), Random.Range(-0.22f, 0.18f), Random.Range(0.3f, 0.45f));
                Vector3 to = new Vector3(Random.Range(-0.32f, 0.32f), Random.Range(-0.22f, 0.18f), Random.Range(0.3f, 0.45f));
                int n = line.positionCount;
                for (int i = 0; i < n; i++)
                {
                    Vector3 p = Vector3.Lerp(from, to, i / (n - 1f));
                    if (i > 0 && i < n - 1)
                        p += Random.insideUnitSphere * 0.03f;
                    line.SetPosition(i, p);
                }
                line.widthMultiplier = Random.Range(0.002f, 0.006f) * (0.5f + k);
            }
        }

        /// <summary>The view's overlays (GUI repaint): the violet flash and blur of a shock, the flames of a fire trap.</summary>
        public static void Draw()
        {
            var all = new Rect(0, 0, Screen.width, Screen.height);
            float tint = ZombiesNova.GasTint;
            if (tint > 0.01f)
            {
                GUI.color = new Color(0.35f, 0.8f, 0.15f, 0.18f * tint);
                GUI.DrawTexture(all, Texture2D.whiteTexture);
            }
            float zap = Time.time - _zapStart;
            if (zap < ZapFor)
            {
                float flick = Random.Range(0.5f, 1f);
                GUI.color = new Color(ArcColour.r, ArcColour.g, ArcColour.b, 0.22f * (1f - zap / ZapFor) * flick);
                GUI.DrawTexture(all, Texture2D.whiteTexture);
            }
            float burn = 1f - (Time.time - _lastBurn) / BurnFade;
            if (burn > 0f)
            {
                Texture2D flames = Flames();
                float h = Screen.height * (0.42f + 0.06f * Mathf.Sin(Time.time * 9f));
                float shift = Mathf.Sin(Time.time * 3.1f) * Screen.width * 0.03f;
                GUI.color = new Color(1f, 0.55f + 0.1f * Mathf.Sin(Time.time * 13f), 0.2f, 0.75f * burn);
                GUI.DrawTexture(new Rect(-Screen.width * 0.05f + shift, Screen.height - h, Screen.width * 1.1f, h), flames, ScaleMode.StretchToFill, true);
                GUI.color = new Color(1f, 0.35f, 0.05f, 0.12f * burn);
                GUI.DrawTexture(all, Texture2D.whiteTexture);
            }
            GUI.color = Color.white;
        }

        // The view blurred with the game's own camera effects, the ones its pain and contusion use (double vision and a
        // radial blur): a copy of the view of our own laid over it on the GUI came out upside down on some setups (user,
        // 2026-12-12: "the screen blur puts my screen upside down???"). They're taken over while there's blur and put
        // back as they were after
        private static Camera _blurCam;
        private static CC_DoubleVision _double;
        private static CC_RadialBlur _radial;
        private static bool _blurOwned, _doubleWas, _radialWas;
        private static float _doubleAmountWas, _radialAmountWas;
        private static Vector2 _displaceWas;

        private static void ScreenBlur(float k)
        {
            try
            {
                Camera cam = Camera.main;
                if (cam != _blurCam)
                {
                    GiveBlurBack();
                    _blurCam = cam;
                    _double = cam != null ? cam.GetComponent<CC_DoubleVision>() : null;
                    _radial = cam != null ? cam.GetComponent<CC_RadialBlur>() : null;
                }
                if (!ZombiesMatch.Active || k <= 0.01f || _double == null && _radial == null)
                {
                    GiveBlurBack();
                    return;
                }
                if (!_blurOwned)
                {
                    _blurOwned = true;
                    if (_double != null)
                    {
                        _doubleWas = _double.enabled;
                        _doubleAmountWas = _double.amount;
                        _displaceWas = _double.displace;
                    }
                    if (_radial != null)
                    {
                        _radialWas = _radial.enabled;
                        _radialAmountWas = _radial.amount;
                    }
                }
                float t = Time.time;
                if (_double != null)
                {
                    _double.enabled = true;
                    _double.amount = Mathf.Clamp01(k);
                    // In pixels: a slow sway of the doubled view
                    _double.displace = new Vector2((10f + 6f * Mathf.Sin(t * 2.3f)) * k, 5f * Mathf.Cos(t * 1.7f) * k);
                }
                if (_radial != null)
                {
                    _radial.enabled = true;
                    _radial.amount = Mathf.Max(_radialWas ? _radialAmountWas : 0f, 0.07f * k);
                }
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"screen blur: {e.Message}");
                _double = null;
                _radial = null;
            }
        }

        private static void GiveBlurBack()
        {
            if (!_blurOwned)
                return;
            _blurOwned = false;
            if (_double != null)
            {
                _double.amount = _doubleAmountWas;
                _double.displace = _displaceWas;
                _double.enabled = _doubleWas;
            }
            if (_radial != null)
            {
                _radial.amount = _radialAmountWas;
                _radial.enabled = _radialWas;
            }
        }

        private static void MakeArcs(Transform cam)
        {
            if (_arcRoot != null)
                Object.Destroy(_arcRoot.gameObject);
            Arcs.Clear();
            if (_arcMaterial == null)
            {
                Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                    _arcMaterial = new Material(shader) { name = "KZ_TrapShock_Arc" };
            }
            _arcRoot = new GameObject("KZ_TrapShock").transform;
            _arcRoot.SetParent(cam, false);
            for (int i = 0; i < 5; i++)
            {
                var line = new GameObject("arc " + i).AddComponent<LineRenderer>();
                line.transform.SetParent(_arcRoot, false);
                line.useWorldSpace = false;
                line.positionCount = 9;
                line.sharedMaterial = _arcMaterial;
                line.startColor = line.endColor = ArcColour;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.enabled = false;
                Arcs.Add(line);
            }
        }

        private static void ShowArcs(bool on)
        {
            if (on)
                return;
            foreach (LineRenderer line in Arcs)
                if (line != null && line.enabled)
                    line.enabled = false;
        }

        // Flame tongues rising from the bottom: white, tinted when drawn; solid at the foot, fading upwards
        private static Texture2D Flames()
        {
            if (_flames != null)
                return _flames;
            const int w = 256, h = 128;
            _flames = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "KZ_TrapFlames", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[w * h];
            for (int x = 0; x < w; x++)
            {
                float u = x / (float)w;
                // Tongue heights from a few waves: 0.35-1 of the height
                float top = 0.62f + 0.18f * Mathf.Sin(u * 23f) + 0.12f * Mathf.Sin(u * 57f + 1.3f) + 0.08f * Mathf.Sin(u * 131f + 0.4f);
                top = Mathf.Clamp(top, 0.3f, 1f);
                for (int y = 0; y < h; y++)
                {
                    float v = y / (float)h;
                    float a = Mathf.Clamp01(1f - v / top);
                    a = a * a * (3f - 2f * a);
                    px[y * w + x] = new Color(1f, 1f, 1f, a);
                }
            }
            _flames.SetPixels32(px);
            _flames.Apply(false, true);
            return _flames;
        }
    }
}
