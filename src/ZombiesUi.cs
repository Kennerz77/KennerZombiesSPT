using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KennerZombies
{
    /// <summary>
    /// The look shared by the zombies menus (user, 2026-11-10: "more modern and lifelike, not dead flat squares"): EFT's
    /// own Bender font, panels of dark smoked glass (soft gradient, rounded corners, a faint edge and top light, film
    /// grain, a soft shadow under them), buttons that light up red from the left with an accent bar when hovered, and
    /// The original's front-end sounds (hover, select, back, denied, open, close, toggle, lobby join / leave, invites). All of it
    /// is made in code: the sprites are drawn into textures once, nothing ships but the sounds (data\sounds\zm_ui_*.wav).
    /// The IMGUI pages (statistics, zombies controls) use the same textures through Imgui*.
    /// </summary>
    internal static class ZombiesUi
    {
        public static readonly Color Red = new Color(0.82f, 0.10f, 0.07f);
        public static readonly Color RedDeep = new Color(0.42f, 0.03f, 0.02f);
        public static readonly Color Ink = new Color(0.93f, 0.91f, 0.86f);    // EFT's warm off-white
        public static readonly Color Dim = new Color(0.64f, 0.62f, 0.58f);
        public static readonly Color Faint = new Color(0.42f, 0.41f, 0.39f);
        public static readonly Color Ready = new Color(0.36f, 0.86f, 0.38f);
        public static readonly Color NotReady = new Color(0.90f, 0.20f, 0.16f);
        public static readonly Color Gold = new Color(0.95f, 0.78f, 0.32f);

        /// <summary>When an IMGUI page last closed on Esc (that same press isn't the menus' Esc too).</summary>
        public static float EscUsedAt = -10f;

        // ---------- Fonts: EFT's own ----------

        private static TMP_FontAsset _regular, _bold;
        private static bool _fontsLogged;

        /// <summary>The font for a text: EFT's own Bender (user, 2026-11-11: "use the game's fonts"); bold ones in its bold style.</summary>
        public static TMP_FontAsset Font(bool bold)
        {
            if (_regular == null || _bold == null)
                FindFonts();
            return bold ? _bold ?? _regular : _regular ?? _bold;
        }

        private static void FindFonts()
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().Where(f => f != null).ToList();
                // EFT marks its fallback-only assets "DON'T USE!": only real ones. Its real Bender is "Bender Normal SDF";
                // bold is TMP's own style on it
                TMP_FontAsset Pick(Func<string, bool> want) => all.FirstOrDefault(f => !f.name.ToLowerInvariant().Contains("don't use") && want(f.name.ToLowerInvariant()));
                _regular = Pick(n => n.Contains("bender") && n.Contains("normal")) ?? Pick(n => n.Contains("bender") && !n.Contains("italic"));
                _bold = Pick(n => n.Contains("bender") && n.Contains("bold") && !n.Contains("italic")) ?? _regular;
                if (_regular == null)
                {
                    TMP_Text any = ZombiesMainMenu.Menu != null ? ZombiesMainMenu.Menu.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault() : null;
                    _regular = any != null ? any.font : all.FirstOrDefault();
                }
                if (!_fontsLogged && _regular != null)
                {
                    _fontsLogged = true;
                    ZombiesPlugin.Log.LogInfo($"Zombies menus: font {_regular.name}");
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies menus: EFT's fonts weren't found ({e.Message})");
            }
        }

        // Crisper text (user, 2026-11-12): the same font, size and weight, with the SDF shader's edge sharpness raised a
        // little so small text ("Offline", "Nobody") isn't soft on 1440p / 4K screens. A copy of the font's material:
        // EFT's own menus keep theirs. Skipped if the shader has no sharpness setting.
        private const float TextSharpness = 0.25f;
        private static readonly Dictionary<TMP_FontAsset, Material> SharpMaterials = new Dictionary<TMP_FontAsset, Material>();

        private static Material SharpMaterial(TMP_FontAsset font)
        {
            if (font == null || font.material == null)
                return null;
            if (SharpMaterials.TryGetValue(font, out Material m))
                return m;
            m = null;
            try
            {
                if (font.material.HasProperty("_Sharpness"))
                {
                    m = new Material(font.material) { name = font.material.name + " (KennerZombies sharp)", hideFlags = HideFlags.HideAndDontSave };
                    m.SetFloat("_Sharpness", Mathf.Clamp(font.material.GetFloat("_Sharpness") + TextSharpness, -1f, 1f));
                    ZombiesPlugin.Log.LogInfo($"Zombies menus: text sharpness {m.GetFloat("_Sharpness"):0.00} on {font.name} ({font.material.shader?.name})");
                }
                else
                    ZombiesPlugin.Log.LogInfo($"Zombies menus: {font.name}'s shader ({font.material.shader?.name}) has no sharpness setting: text left as it is");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies menus: sharper text skipped ({e.Message})");
                m = null;
            }
            SharpMaterials[font] = m;
            return m;
        }

        /// <summary>No font of our own any more: the menus use EFT's (kept so callers read the same).</summary>
        public static TMP_FontAsset Display => null;

        /// <summary>The HUD's font (EFT's Bender for IMGUI when the game has it; else the default).</summary>
        public static Font DisplayImguiFont() => ImguiFont(false);

        // IMGUI can't draw a TMP font; its source font is used when the game ships it
        private static Font _imguiFont;
        private static bool _imguiLooked;

        public static Font ImguiFont(bool bold = false)
        {
            if (!_imguiLooked || _imguiFont == null)
            {
                _imguiLooked = true;
                TMP_FontAsset f = Font(bold);
                _imguiFont = f != null ? f.sourceFontFile : null;
                if (_imguiFont == null)
                    _imguiFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(x => x != null && x.name.ToLowerInvariant().Contains("bender"));
            }
            return _imguiFont;
        }

        // ---------- Sprites, drawn once ----------

        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();

        private static Sprite Cached(string key, Func<Sprite> make)
        {
            if (Sprites.TryGetValue(key, out Sprite s) && s != null)
                return s;
            s = make();
            Sprites[key] = s;
            return s;
        }

        // Signed distance to a rounded rectangle's edge (negative inside), for anti-aliased corners
        private static float RoundDist(float x, float y, float w, float h, float r)
        {
            float qx = Mathf.Abs(x - w / 2f) - (w / 2f - r), qy = Mathf.Abs(y - h / 2f) - (h / 2f - r);
            float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
            return outside + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        private static Texture2D NewTex(int w, int h, string name, bool repeat = false, bool mips = false) =>
            new Texture2D(w, h, TextureFormat.RGBA32, mips)
            {
                name = "KennerZombies " + name, wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
            };

        // ---------- Sharper menus (user, 2026-11-12: "nicer textures on the backgrounds", nothing else changed) ----------
        // The menus are laid out for 1080p and scaled up on bigger screens (1.33x at 1440p, 2x at 4K), and a 9-sliced
        // panel stretches the middle of its texture over the whole panel: the old 64 px glass stretched its grain into
        // soft blotches and its corners went soft. Now every glass panel is drawn 4x finer for the uGUI menus (with
        // mipmaps, so 1080p looks as before) and with a far bigger middle, so the grain stays fine film grain. Same
        // colours, corners, edges and sizes on screen: only sharper. IMGUI draws a 9-slice border in screen pixels, so
        // IMGUI (HUD, scoreboard, report, settings pages) gets its own twin at the old pixel scale but with the bigger
        // middle; Tex / Border / Style hand that twin out.
        private const int Fine = 4;          // texels per 1080p pixel in the menus' glass
        private const int GlassSize = 128;   // glass texture size in 1080p pixels (was 64): a bigger stretch-free middle
        private const int ImguiGlassSize = 256;
        private static readonly Dictionary<Sprite, Sprite> ImguiTwin = new Dictionary<Sprite, Sprite>();

        private static Sprite ForImgui(Sprite s) => s != null && ImguiTwin.TryGetValue(s, out Sprite twin) && twin != null ? twin : s;

        private static float Grain(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2246822519u);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xffff) / 65535f;
            }
        }

        /// <summary>
        /// A glass panel: a top-to-bottom gradient between two colours, rounded corners of radius r, a 1 px edge, a
        /// thin light along the top inside edge, and fine grain baked in. 9-sliced.
        /// </summary>
        public static Sprite Glass(Color top, Color bottom, Color edge, float r = 7f, float topLight = 0.07f, float grain = 0.035f)
        {
            string key = $"glass {top} {bottom} {edge} {r} {topLight} {grain}";
            return Cached(key, () =>
            {
                Sprite fine = MakeGlass(top, bottom, edge, r, topLight, grain, GlassSize, Fine);
                ImguiTwin[fine] = MakeGlass(top, bottom, edge, r, topLight, grain, ImguiGlassSize, 1);
                return fine;
            });
        }

        // One glass texture: size in 1080p pixels, k texels per pixel. At k = 1 and size 64 this is exactly the old one;
        // every shape (corner radius, the 1 px edge band, the 3 px top light) is measured in 1080p pixels, only drawn finer
        private static Sprite MakeGlass(Color top, Color bottom, Color edge, float r, float topLight, float grain, int size, int k)
        {
            int n = size * k;
            Texture2D tex = NewTex(n, n, k > 1 ? "glass fine" : "glass", false, k > 1);
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    // In 1080p pixels: distance to the outline (negative inside)
                    float d = RoundDist((x + 0.5f) / k, (y + 0.5f) / k, size, size, r);
                    // Anti-aliased over one texel (at k = 1: the old 0.5 - d)
                    float inside = Mathf.Clamp01((0.5f - d) * k);
                    Color c = Color.Lerp(bottom, top, y / (n - 1f));
                    // edge: 1 px band at the outline (at k = 1: the old 1 - |d + 1|)
                    float e = Mathf.Clamp01((0.5f - Mathf.Abs(d + 1f)) * k + 0.5f);
                    c = Color.Lerp(c, new Color(edge.r, edge.g, edge.b, Mathf.Max(c.a, edge.a)), e * edge.a);
                    // the top light just inside the top edge (its top 3 px)
                    if (y >= n - 3 * k && d < -1.5f)
                        c = new Color(Mathf.Min(1f, c.r + topLight), Mathf.Min(1f, c.g + topLight), Mathf.Min(1f, c.b + topLight), c.a);
                    float g = (Grain(x, y, 7) - 0.5f) * grain;
                    c = new Color(Mathf.Clamp01(c.r + g), Mathf.Clamp01(c.g + g), Mathf.Clamp01(c.b + g), c.a * inside);
                    px[y * n + x] = c;
                }
            tex.SetPixels(px);
            tex.Apply(k > 1, false);
            float b = Mathf.Max(r + 2f, 10f) * k;
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f * k, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        }

        /// <summary>The standard panel: smoked glass, near black with a little warmth.</summary>
        public static Sprite Panel => Glass(new Color(0.085f, 0.075f, 0.07f, 0.80f), new Color(0.03f, 0.025f, 0.025f, 0.90f), new Color(1f, 1f, 1f, 0.13f));

        /// <summary>A darker, nearly solid panel for pop-ups over everything.</summary>
        public static Sprite Window => Glass(new Color(0.10f, 0.085f, 0.08f, 0.97f), new Color(0.035f, 0.03f, 0.03f, 0.98f), new Color(1f, 1f, 1f, 0.16f), 9f, 0.09f);

        /// <summary>A button's resting face.</summary>
        public static Sprite ButtonFace => Glass(new Color(0.13f, 0.11f, 0.10f, 0.82f), new Color(0.05f, 0.04f, 0.04f, 0.88f), new Color(1f, 1f, 1f, 0.16f), 5f, 0.10f);

        /// <summary>A row in a list (lighter, thinner edge).</summary>
        public static Sprite RowFace => Glass(new Color(1f, 1f, 1f, 0.055f), new Color(1f, 1f, 1f, 0.025f), new Color(1f, 1f, 1f, 0.08f), 4f, 0.04f, 0.02f);

        /// <summary>Red light coming in from the left (a hovered button), white so it takes a colour.</summary>
        public static Sprite SweepLeft => Cached("sweep", () =>
        {
            const int w = 128, h = 8;
            Texture2D tex = NewTex(w, h, "sweep");
            var px = new Color[w * h];
            for (int x = 0; x < w; x++)
            {
                float t = x / (w - 1f);
                float a = Mathf.Pow(1f - t, 1.6f) * 0.95f + 0.12f;
                for (int y = 0; y < h; y++)
                    px[y * w + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
            }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        });

        /// <summary>The same light coming in from the right (the ammo counter's plate).</summary>
        public static Sprite SweepRight => Cached("sweepR", () =>
        {
            const int w = 128, h = 8;
            Texture2D tex = NewTex(w, h, "sweepR");
            var px = new Color[w * h];
            for (int x = 0; x < w; x++)
            {
                float t = 1f - x / (w - 1f);
                float a = Mathf.Pow(1f - t, 1.4f);
                for (int y = 0; y < h; y++)
                    px[y * w + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
            }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        });

        /// <summary>A soft blob, solid in the middle and fading out over its edge: shadows and glows (9-sliced).</summary>
        public static Sprite Soft => Cached("soft", () =>
        {
            const int n = 64, edge = 24;
            Texture2D tex = NewTex(n, n, "soft");
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Min(Mathf.Min(x, n - 1 - x), Mathf.Min(y, n - 1 - y));
                    px[y * n + x] = new Color(1f, 1f, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(d / edge)));
                }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(edge, edge, edge, edge));
        });

        /// <summary>An anti-aliased disc with a faint glow ring (ready lights).</summary>
        public static Sprite Dot => Cached("dot", () =>
        {
            // Drawn 4x finer (same size on screen); measured in the old 48 px dot's pixels
            const int size = 48, k = Fine, n = size * k;
            Texture2D tex = NewTex(n, n, "dot", false, true);
            var px = new Color[n * n];
            float c = (size - 1) / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float fx = (x + 0.5f) / k - 0.5f, fy = (y + 0.5f) / k - 0.5f;
                    float d = new Vector2(fx - c, fy - c).magnitude;
                    float core = Mathf.Clamp01((11f - d) * k * 0.5f + 0.5f);
                    float glow = Mathf.Clamp01(1f - (d - 10f) / 13f) * 0.35f;
                    float shine = Mathf.Clamp01(1f - new Vector2(fx - c + 3f, fy - c - 4f).magnitude / 6f) * 0.5f;
                    float a = Mathf.Max(core, glow);
                    float v = 0.8f + shine * core;
                    px[y * n + x] = new Color(Mathf.Min(1f, v), Mathf.Min(1f, v), Mathf.Min(1f, v), a);
                }
            tex.SetPixels(px);
            tex.Apply(true, false);
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f * k);
        });

        /// <summary>A line fading out at both ends (dividers under headings).</summary>
        public static Sprite Divider => Cached("divider", () =>
        {
            const int w = 128, h = 2;
            Texture2D tex = NewTex(w, h, "divider");
            var px = new Color[w * h];
            for (int x = 0; x < w; x++)
            {
                float t = x / (w - 1f);
                float a = Mathf.Clamp01(Mathf.Min(t, 1f - t) * 5f);
                px[x] = px[w + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        });

        /// <summary>Darker towards the screen's edges: the menu video sits back and the text stands out.</summary>
        public static Sprite Vignette => Cached("vignette", () =>
        {
            const int n = 128;
            Texture2D tex = NewTex(n, n, "vignette");
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x - n / 2f) / (n / 2f), dy = (y - n / 2f) / (n / 2f);
                    float d = Mathf.Sqrt(dx * dx * 0.8f + dy * dy);
                    px[y * n + x] = new Color(0f, 0f, 0f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((d - 0.45f) / 0.9f)));
                }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        });

        /// <summary>A fade from nothing at the top to solid at the bottom (under a picture's caption).</summary>
        public static Sprite FadeUp => Cached("fadeup", () =>
        {
            const int w = 4, h = 128;
            Texture2D tex = NewTex(w, h, "fadeup");
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float a = Mathf.SmoothStep(0f, 1f, 1f - y / (h - 1f));
                for (int x = 0; x < w; x++)
                    px[y * w + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        });

        // ---------- Building blocks ----------

        public static RectTransform Rect(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent != null ? parent.gameObject.layer : 5;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        /// <summary>Anchored at one point (0..1 of the parent), placed by its pivot at an offset, of a size.</summary>
        public static RectTransform Place(this RectTransform rt, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        /// <summary>Filling its parent, less an inset on each side (left, bottom, right, top).</summary>
        public static RectTransform Fill(this RectTransform rt, float l = 0f, float b = 0f, float r = 0f, float t = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(l, b);
            rt.offsetMax = new Vector2(-r, -t);
            return rt;
        }

        public static Image Img(Transform parent, string name, Sprite sprite, Color color, bool sliced = true, bool raycast = false)
        {
            RectTransform rt = Rect(parent, name);
            Image img = rt.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.type = sliced && sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        /// <summary>A panel with its soft shadow: the returned rect is the panel itself.</summary>
        public static RectTransform PanelWithShadow(Transform parent, string name, Sprite face = null, float shadow = 0.55f)
        {
            RectTransform holder = Rect(parent, name);
            Image sh = Img(holder, "Shadow", Soft, new Color(0f, 0f, 0f, shadow));
            sh.rectTransform.Fill(-22f, -30f, -22f, -14f);
            Image body = Img(holder, "Face", face ?? Panel, Color.white, true, true);
            body.rectTransform.Fill();
            return holder;
        }

        public static TextMeshProUGUI Text(Transform parent, string name, string text, float size, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.Left, bool bold = false, float spacing = 0f)
        {
            RectTransform rt = Rect(parent, name);
            TextMeshProUGUI t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset f = Font(bold);
            if (f != null)
            {
                t.font = f;
                Material sharp = SharpMaterial(f);
                if (sharp != null)
                    t.fontSharedMaterial = sharp;
            }
            t.text = text ?? "";
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.characterSpacing = spacing;
            // EFT's font made bold by TMP; the display font is heavy enough as it is
            if (bold && t.font != Display)
                t.fontStyle = FontStyles.Bold;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            t.richText = true;
            // Too long for its place: it scrolls to show the rest, then ticks back (user, 2026-12-02)
            rt.gameObject.AddComponent<ZMarquee>();
            return t;
        }

        /// <summary>A thin divider line.</summary>
        public static Image Line(Transform parent, Color color, float y, float inset = 0f)
        {
            Image line = Img(parent, "Divider", Divider, color, false);
            RectTransform rt = line.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(inset, 0f);
            rt.offsetMax = new Vector2(-inset, 0f);
            rt.anchoredPosition = new Vector2(0f, -y);
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, 1.5f);
            return line;
        }

        public static ZButton Button(Transform parent, string name, string label, float fontSize, Action click, bool big = false)
        {
            RectTransform rt = Rect(parent, name);
            ZButton b = rt.gameObject.AddComponent<ZButton>();
            b.Build(label, fontSize, big);
            b.Clicked = click;
            return b;
        }

        // ---------- Sounds (the original's front end) ----------

        private static AudioSource _ui;
        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        private static readonly Dictionary<string, float> LastPlayed = new Dictionary<string, float>();
        private static BepInEx.Configuration.ConfigEntry<float> _volume;

        public static void Bind(BepInEx.Configuration.ConfigFile config, string section)
        {
            _volume = config.Bind(section, "Menu button sounds", 0.6f, new BepInEx.Configuration.ConfigDescription(
                "The zombies menus' own sounds (hover, click, back, pop-ups, players joining and leaving, invites).",
                new BepInEx.Configuration.AcceptableValueRange<float>(0f, 1f)));
        }

        // Each sound's own level against the others (the hover is a tick; the join and the invite are big)
        private static readonly Dictionary<string, float> Level = new Dictionary<string, float>
        {
            ["hover"] = 0.45f, ["select"] = 0.8f, ["back"] = 0.8f, ["denied"] = 0.7f, ["open"] = 0.7f, ["close"] = 0.65f,
            ["toggle"] = 0.75f, ["join"] = 0.9f, ["leave"] = 0.9f, ["invite"] = 0.85f, ["invite_sent"] = 0.8f, ["all_ready"] = 0.85f,
        };

        /// <summary>A menu sound by its short name (zm_ui_&lt;name&gt;.wav); the same one at most every 50 ms.</summary>
        public static void Sound(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name))
                    return;
                if (LastPlayed.TryGetValue(name, out float at) && Time.unscaledTime - at < 0.05f)
                    return;
                LastPlayed[name] = Time.unscaledTime;
                if (!Clips.TryGetValue(name, out AudioClip clip) || clip == null)
                {
                    clip = ZombiesWav.Load(Path.Combine(ZombiesPlugin.Dir, "sounds"), "zm_ui_" + name);
                    Clips[name] = clip;
                }
                clip = ZombiesWav.Fresh(clip);
                if (clip == null)
                    return;
                if (_ui == null)
                {
                    var go = new GameObject("KennerZombies MenuSounds");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    _ui = go.AddComponent<AudioSource>();
                    _ui.playOnAwake = false;
                    _ui.spatialBlend = 0f;
                    _ui.ignoreListenerPause = true;
                }
                float v = (_volume?.Value ?? 0.6f) * (ZombiesSounds.Master?.Value ?? 1f) * (Level.TryGetValue(name, out float l) ? l : 0.8f);
                _ui.PlayOneShot(clip, v);
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies menus: sound {name} didn't play ({e.Message})");
            }
        }

        // ---------- The same look for the IMGUI pages ----------

        private static readonly Dictionary<string, Texture2D> ImguiTex = new Dictionary<string, Texture2D>();

        /// <summary>A sprite's texture for a GUIStyle (with Border() as its 9-slice border).</summary>
        // IMGUI's texture and 9-slice border for a sprite (a glass panel's IMGUI twin: see "Sharper menus")
        public static Texture2D Tex(Sprite s) => (s = ForImgui(s)) != null ? s.texture : Texture2D.whiteTexture;

        public static RectOffset Border(Sprite s) =>
            (s = ForImgui(s)) == null ? new RectOffset() : new RectOffset((int)s.border.x, (int)s.border.z, (int)s.border.w, (int)s.border.y);

        /// <summary>A rounded button face of one flat colour (IMGUI hover / active states).</summary>
        public static Sprite Flat(Color top, Color bottom, float r = 5f) => Glass(top, bottom, new Color(1f, 1f, 1f, 0.18f), r, 0.10f);

        /// <summary>An IMGUI button in the menus' look: glass at rest, red when hovered, darker red pressed.</summary>
        public static GUIStyle ImguiButton(int size)
        {
            var st = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = size,
                border = Border(ButtonFace), padding = new RectOffset(10, 10, 4, 4),
            };
            Font f = ImguiFont(true);
            if (f != null)
                st.font = f;
            st.normal.background = Tex(ButtonFace);
            st.hover.background = Tex(Flat(new Color(0.78f, 0.10f, 0.07f, 0.95f), new Color(0.45f, 0.04f, 0.03f, 0.95f)));
            st.active.background = Tex(Flat(new Color(0.50f, 0.05f, 0.03f, 1f), new Color(0.30f, 0.02f, 0.02f, 1f)));
            st.focused.background = st.normal.background;
            st.normal.textColor = Ink;
            st.hover.textColor = st.active.textColor = Color.white;
            return st;
        }

        public static GUIStyle ImguiLabel(int size, Color color, TextAnchor align = TextAnchor.MiddleLeft, bool bold = false)
        {
            var st = new GUIStyle(GUI.skin.label) { fontSize = size, alignment = align, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, wordWrap = true };
            Font f = ImguiFont(bold);
            if (f != null)
                st.font = f;
            st.normal.textColor = color;
            return st;
        }

        /// <summary>A glass panel drawn in IMGUI (with its soft shadow), Repaint only.</summary>
        public static void ImguiPanel(Rect r, bool window = true, float shadow = 0.6f)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            Color was = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, shadow);
            Sprite soft = Soft;
            GUI.Box(new Rect(r.x - 26f, r.y - 16f, r.width + 52f, r.height + 46f), GUIContent.none, Style(soft));
            GUI.color = was;
            GUI.Box(r, GUIContent.none, Style(window ? Window : Panel));
        }

        /// <summary>Screen-wide darkening under a page.</summary>
        public static void ImguiDim(float alpha = 0.55f)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            Color was = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, alpha);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = was;
        }

        private static readonly Dictionary<Sprite, GUIStyle> BoxStyles = new Dictionary<Sprite, GUIStyle>();

        public static GUIStyle Style(Sprite s)
        {
            if (BoxStyles.TryGetValue(s, out GUIStyle st) && st.normal.background != null)
                return st;
            st = new GUIStyle { border = Border(s) };
            st.normal.background = Tex(s);
            BoxStyles[s] = st;
            return st;
        }
    }

    /// <summary>
    /// A zombies menu button: glass face, EFT's font in capitals; hovered, a red light sweeps in from the left with an
    /// accent bar and a tick of sound; pressed, it dips. Off (greyed): dim, and a click gives the denied sound.
    /// </summary>
    /// <summary>
    /// A one-line text that doesn't fit (user, 2026-12-02: "text for the brackets moves left then ticks back to show the extra
    /// text"): it holds at its start, slides left until its end shows, holds, then ticks back, over and over. Its letters
    /// past either edge are faded out (by their own vertex colours, so no mask is needed). Only texts left to cut off with
    /// "..." and not wrapping; idle while the text fits (measured again when its text or width changes).
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class ZMarquee : MonoBehaviour
    {
        private const float Hold = 1.4f, Speed = 45f, Back = 0.3f, Fade = 10f;
        private TextMeshProUGUI _t;
        private string _text;
        private float _width = -1f, _over, _since;
        private bool _ours;

        private void Awake() => _t = GetComponent<TextMeshProUGUI>();

        private void OnDisable()
        {
            _width = -1f;
            Settle();
        }

        // Back to "..." (it fits again, or isn't shown)
        private void Settle()
        {
            if (_ours && _t != null)
                _t.overflowMode = TextOverflowModes.Ellipsis;
            _ours = false;
            _over = 0f;
        }

        private void LateUpdate()
        {
            if (_t == null)
                return;
            float width = _t.rectTransform.rect.width;
            if (!string.Equals(_t.text, _text, StringComparison.Ordinal) || Mathf.Abs(width - _width) > 0.5f)
            {
                _text = _t.text;
                _width = width;
                Settle();
                if (_t.enableWordWrapping || _t.overflowMode != TextOverflowModes.Ellipsis || width < 4f)
                    return;
                float wants = _t.GetPreferredValues(_text, float.PositiveInfinity, float.PositiveInfinity).x;
                if (wants <= width + 1f)
                    return;
                _over = wants - width;
                _ours = true;
                _t.overflowMode = TextOverflowModes.Overflow;
                _since = Time.unscaledTime;
            }
            if (!_ours)
                return;
            // Where it is in its cycle: hold, slide, hold, tick back
            float slide = _over / Speed, cycle = Hold + slide + Hold + Back;
            float c = (Time.unscaledTime - _since) % cycle;
            float offset = c < Hold ? 0f : c < Hold + slide ? (c - Hold) * Speed : c < Hold + slide + Hold ? _over
                : _over * (1f - Mathf.SmoothStep(0f, 1f, (c - Hold - slide - Hold) / Back));
            Shift(offset);
        }

        private void Shift(float offset)
        {
            _t.ForceMeshUpdate();
            TMP_TextInfo info = _t.textInfo;
            if (info == null || info.characterCount == 0)
                return;
            Rect r = _t.rectTransform.rect;
            float first = float.MaxValue;
            for (int i = 0; i < info.characterCount; i++)
                if (info.characterInfo[i].isVisible)
                    first = Mathf.Min(first, info.characterInfo[i].bottomLeft.x);
            if (first == float.MaxValue)
                return;
            // Its start on the left edge (a centred text spills both ways), then slid left
            float shift = r.xMin - first - offset;
            for (int i = 0; i < info.characterCount; i++)
            {
                TMP_CharacterInfo ch = info.characterInfo[i];
                if (!ch.isVisible)
                    continue;
                float left = ch.bottomLeft.x + shift, right = ch.topRight.x + shift;
                // Faded out past either edge (half in: half faded)
                float k = Mathf.Clamp01(Mathf.Min((right - r.xMin) / Fade, (r.xMax - left) / Fade));
                TMP_MeshInfo mesh = info.meshInfo[ch.materialReferenceIndex];
                for (int v = 0; v < 4; v++)
                {
                    mesh.vertices[ch.vertexIndex + v].x += shift;
                    Color32 col = mesh.colors32[ch.vertexIndex + v];
                    col.a = (byte)(col.a * k);
                    mesh.colors32[ch.vertexIndex + v] = col;
                }
            }
            _t.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices | TMP_VertexDataUpdateFlags.Colors32);
        }
    }

    /// <summary>
    /// A menu text in the moving rainbow (a player at prestige V level 1000: ZombiesLevel.IsMax). Each letter's own vertex
    /// colour, its alpha kept; only the first <see cref="Count"/> letters (a name before its "(YOU)" / host tags), or all.
    /// Runs after ZMarquee (which rebuilds the mesh and fades the edges), so both can be on one text.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    internal sealed class ZRainbow : MonoBehaviour
    {
        public int Count = -1;
        private TextMeshProUGUI _t;

        private void Awake() => _t = GetComponent<TextMeshProUGUI>();

        /// <summary>How many letters come before the text's first rich-text tag (a name with a host tag after it).</summary>
        public static int UpToTag(string text)
        {
            int at = text?.IndexOf('<') ?? -1;
            return at < 0 ? -1 : at;
        }

        /// <summary>The rainbow on (or off again) for this text.</summary>
        public static void Set(TextMeshProUGUI t, bool on, int count = -1)
        {
            if (t == null)
                return;
            ZRainbow r = t.GetComponent<ZRainbow>();
            if (on)
            {
                if (r == null)
                    r = t.gameObject.AddComponent<ZRainbow>();
                r.Count = count;
            }
            else if (r != null)
            {
                Destroy(r);
                t.SetAllDirty(); // its own colours back
            }
        }

        private void LateUpdate()
        {
            if (_t == null || !_t.isActiveAndEnabled)
                return;
            // A text changed this frame is rebuilt after LateUpdate: built now, so the colours aren't lost for a frame
            if (_t.havePropertiesChanged)
                _t.ForceMeshUpdate();
            TMP_TextInfo info = _t.textInfo;
            if (info == null || info.characterCount == 0)
                return;
            int n = 0;
            for (int i = 0; i < info.characterCount && (Count < 0 || i < Count); i++)
            {
                TMP_CharacterInfo ch = info.characterInfo[i];
                if (!ch.isVisible)
                    continue;
                Color c = ZombiesLevel.Rainbow(n++);
                TMP_MeshInfo mesh = info.meshInfo[ch.materialReferenceIndex];
                for (int v = 0; v < 4; v++)
                {
                    byte a = mesh.colors32[ch.vertexIndex + v].a;
                    mesh.colors32[ch.vertexIndex + v] = new Color32((byte)(c.r * 255f), (byte)(c.g * 255f), (byte)(c.b * 255f), a);
                }
            }
            _t.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32);
        }
    }

    internal class ZButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
    {
        public Action Clicked;
        /// <summary>The pointer came onto it (the map list shows that map's card).</summary>
        public Action Hovered;
        /// <summary>The pointer went off it again.</summary>
        public Action Left;
        public string ClickSound = "select";
        public bool Interactable = true;
        /// <summary>Lit as if hovered (the selected map in a list, a toggled choice).</summary>
        public bool Selected;
        public TextMeshProUGUI Label { get; private set; }

        private Image _face, _sweep, _accent, _edgeGlow;
        private float _h, _sel;
        private bool _over, _down;

        public void Build(string label, float fontSize, bool big)
        {
            var rt = (RectTransform)transform;
            _edgeGlow = ZombiesUi.Img(rt, "Glow", ZombiesUi.Soft, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0f));
            _edgeGlow.rectTransform.Fill(-14f, -14f, -14f, -14f);
            _face = ZombiesUi.Img(rt, "Face", ZombiesUi.ButtonFace, Color.white, true, true);
            _face.rectTransform.Fill();
            _sweep = ZombiesUi.Img(_face.transform, "Sweep", ZombiesUi.SweepLeft, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0f), false);
            _sweep.rectTransform.Fill(2f, 2f, 2f, 2f);
            _accent = ZombiesUi.Img(_face.transform, "Accent", null, ZombiesUi.Red, false);
            RectTransform a = _accent.rectTransform;
            a.anchorMin = new Vector2(0f, 0.5f);
            a.anchorMax = new Vector2(0f, 0.5f);
            a.pivot = new Vector2(0f, 0.5f);
            a.anchoredPosition = new Vector2(2f, 0f);
            a.sizeDelta = new Vector2(3f, 0f);
            // Every button in the zombies display font
            Label = ZombiesUi.Text(rt, "Label", (label ?? "").ToUpperInvariant(), fontSize, ZombiesUi.Ink, TextAlignmentOptions.Center, true, big ? 2f : 1f);
            Label.rectTransform.Fill(12f, 0f, 12f, 0f);
        }

        public void SetLabel(string text)
        {
            if (Label != null)
                Label.text = (text ?? "").ToUpperInvariant();
        }

        public void OnPointerEnter(PointerEventData e)
        {
            _over = true;
            if (Interactable)
                ZombiesUi.Sound("hover");
            try
            {
                Hovered?.Invoke();
            }
            catch (Exception ex)
            {
                ZombiesPlugin.Log.LogError($"Zombies menus: button hover '{Label?.text}': {ex}");
            }
        }

        public void OnPointerExit(PointerEventData e)
        {
            _over = false;
            _down = false;
            try
            {
                Left?.Invoke();
            }
            catch (Exception ex)
            {
                ZombiesPlugin.Log.LogError($"Zombies menus: button leave '{Label?.text}': {ex}");
            }
        }

        public void OnPointerDown(PointerEventData e) => _down = e.button == PointerEventData.InputButton.Left;

        public void OnPointerUp(PointerEventData e) => _down = false;

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left)
                return;
            if (!Interactable)
            {
                ZombiesUi.Sound("denied");
                return;
            }
            ZombiesUi.Sound(ClickSound);
            try
            {
                Clicked?.Invoke();
            }
            catch (Exception ex)
            {
                ZombiesPlugin.Log.LogError($"Zombies menus: button '{Label?.text}': {ex}");
            }
        }

        private void OnDisable()
        {
            _over = _down = false;
            _h = 0f;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _h = Mathf.MoveTowards(_h, _over && Interactable ? 1f : 0f, dt * 7f);
            _sel = Mathf.MoveTowards(_sel, Selected ? 1f : 0f, dt * 7f);
            float lit = Mathf.Max(_h, _sel * 0.7f);
            float ease = 1f - (1f - lit) * (1f - lit);
            Color red = ZombiesUi.Red;
            if (_sweep != null)
                _sweep.color = new Color(red.r, red.g, red.b, 0.72f * ease);
            if (_edgeGlow != null)
                _edgeGlow.color = new Color(red.r, red.g, red.b, 0.28f * ease);
            if (_accent != null)
            {
                float fullH = ((RectTransform)transform).rect.height - 8f;
                _accent.rectTransform.sizeDelta = new Vector2(3f + 2f * ease, Mathf.Lerp(fullH * 0.35f, fullH, ease));
                _accent.color = Interactable ? new Color(red.r, red.g, red.b, 0.45f + 0.55f * ease) : new Color(0.4f, 0.4f, 0.4f, 0.3f);
            }
            if (_face != null)
                _face.color = Interactable ? Color.white : new Color(1f, 1f, 1f, 0.55f);
            if (Label != null)
                Label.color = !Interactable ? new Color(ZombiesUi.Faint.r, ZombiesUi.Faint.g, ZombiesUi.Faint.b, 0.9f)
                    : Color.Lerp(ZombiesUi.Ink, Color.white, ease);
            float s = _down && Interactable ? 0.975f : 1f;
            transform.localScale = Vector3.Lerp(transform.localScale, new Vector3(s, s, 1f), dt * 20f);
        }
    }

    /// <summary>A plain clickable area (a player's row): hover tint, a click with the pointer's screen position.</summary>
    internal class ZClickable : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        public Action<Vector2> Clicked;
        public Image Tint;
        public Color Rest = new Color(1f, 1f, 1f, 0f), Hover = new Color(0.82f, 0.10f, 0.07f, 0.22f);
        private bool _over;
        private float _h;

        public void OnPointerEnter(PointerEventData e)
        {
            _over = true;
            if (Clicked != null)
                ZombiesUi.Sound("hover");
        }

        public void OnPointerExit(PointerEventData e) => _over = false;

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || Clicked == null)
                return;
            ZombiesUi.Sound("select");
            try
            {
                Clicked(e.position);
            }
            catch (Exception ex)
            {
                ZombiesPlugin.Log.LogError($"Zombies menus: row click: {ex}");
            }
        }

        private void OnDisable()
        {
            _over = false;
            _h = 0f;
        }

        private void Update()
        {
            _h = Mathf.MoveTowards(_h, _over && Clicked != null ? 1f : 0f, Time.unscaledDeltaTime * 8f);
            if (Tint != null)
                Tint.color = Color.Lerp(Rest, Hover, _h);
        }
    }
}
