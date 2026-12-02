using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The zombies player level (user, 2026-11-26: "our own zombies only lvl system so total score ends up giving you xp
    /// as well as you play meaning you can lvl up mid game too - lvl 1-25 then prestige 1-5 ... with their own icons").
    /// The XP is the match's own XP (ZombiesXp: the tally that makes its Dr. K points), counted live as you play: a
    /// level reached mid-match shows straight away (LEVEL UP!), and the match's XP is banked with its points. Level 25
    /// is the top of a prestige; prestiging (the PRESTIGE tab, the player's choice) starts the levels again. The
    /// server keeps it (server ZombiesLevel.cs: the same numbers there, change both).
    /// Each prestige: +5% Dr. K points from matches, a prestige camo (being designed), its icon; prestige 1 and 3 add
    /// 250 starting points each; prestige 5 shows your name in gold. The Lab's top tiers need a level (lab.json "level").
    /// </summary>
    internal static class ZombiesLevel
    {
        public const int MaxLevel = 25, MaxPrestige = 5, TopLevel = 1000;

        /// <summary>The top level of a prestige: 25, and on the last one on to 1000 (each level past 25 pays Dr. K points).</summary>
        public static int MaxLevelFor(int prestige) => prestige >= MaxPrestige ? TopLevel : MaxLevel;

        public const int PointsPastTop = 25;

        public static long Step(int level) => System.Math.Min(1200 + 400L * (level - 1), 15_000);

        /// <summary>A match's XP as level XP: 1.25x (the Dr. K points it pays are unchanged; server LevelRules.Gain).</summary>
        public static long Gain(long matchXp) => matchXp * 5 / 4;

        public static long ToMax() => ToMaxFor(Prestige);

        /// <summary>The XP from level 1 to the top of a prestige.</summary>
        public static long ToMaxFor(int prestige)
        {
            long sum = 0;
            for (int l = 1; l < MaxLevelFor(prestige); l++)
                sum += Step(l);
            return sum;
        }

        public static int LevelOf(long xp) => LevelOf(xp, out _);

        /// <summary>The level at some XP in a given prestige (the report's bar, from before a prestige change).</summary>
        public static int LevelAt(long xp, int prestige, out long into)
        {
            int level = 1, top = MaxLevelFor(prestige);
            while (level < top && xp >= Step(level))
            {
                xp -= Step(level);
                level++;
            }
            into = xp;
            return level;
        }

        public static int LevelOf(long xp, out long into)
        {
            int level = 1, top = MaxLevelFor(Prestige);
            while (level < top && xp >= Step(level))
            {
                xp -= Step(level);
                level++;
            }
            into = xp;
            return level;
        }

        // ---------- This profile's (from the server) ----------

        /// <summary>XP into this prestige, as banked on the server.</summary>
        public static long BankedXp { get; private set; }
        public static int Prestige { get; private set; }
        public static bool Known { get; private set; }

        // Which match this is, and the last one whose XP is in BankedXp (it was added again as live XP until the raid
        // closed: the exfil's end screen said 187, the menus 186)
        private static int _match, _bankedMatch = -1;

        public static int MatchNow => _match;

        /// <summary>A new match: its XP counts as live until it's banked.</summary>
        public static void NewMatch()
        {
            _match++;
            _liveAt = 0f;
        }

        /// <summary>The server's answer to banking this match: its XP is in the banked XP from here on.</summary>
        public static void SetBanked(long xp, int prestige, int match)
        {
            _bankedMatch = match;
            Set(xp, prestige);
        }

        public static void Set(long xp, int prestige)
        {
            if (!Known || xp != BankedXp || prestige != Prestige)
                ZombiesPlugin.Log.LogInfo($"Zombies level: banked {xp:N0} XP, prestige {prestige} (level {LevelAt(xp, prestige, out _)})");
            BankedXp = xp;
            Prestige = prestige;
            Known = true;
        }

        /// <summary>The XP now: banked plus this match's so far (live in a match), no further than the top.</summary>
        public static long Xp => System.Math.Min(ToMax(), BankedXp + LiveXp);

        public static int Level => LevelOf(Xp);

        /// <summary>The level the Lab's gates check: anyone who has prestiged has been to the top.</summary>
        public static int GateLevel => Prestige > 0 ? MaxLevel : Level;

        public static bool CanPrestige => Prestige < MaxPrestige && LevelOf(BankedXp) >= MaxLevel;

        /// <summary>This match's XP so far (0 outside a match).</summary>
        public static long LiveXp
        {
            get
            {
                if (!ZombiesMatch.Active || ZombiesStats.Mine == null || _bankedMatch == _match)
                    return 0;
                if (Time.unscaledTime < _liveAt)
                    return _live;
                _liveAt = Time.unscaledTime + 1f;
                _live = Gain(ZombiesXp.Work(ZombiesStats.Mine, ZombiesRounds.Round).Xp);
                return _live;
            }
        }

        private static long _live;
        private static float _liveAt;

        // ---------- Prestige rewards ----------

        /// <summary>Dr. K points from a match: +5% a prestige.</summary>
        public static float PointsBonus => 0.05f * Prestige;

        /// <summary>Starting points: never more than the usual (user, 2026-11-26).</summary>
        public static int StartBonus => 0;

        /// <summary>
        /// A player's name in their prestige's colour (user, 2026-11-26: bronze, silver, gold, red, purple) on the social
        /// list and the menus; no prestige: null (the menu's own colour). In a match players keep their player colour.
        /// </summary>
        public static Color? NameColour(int prestige) => prestige switch
        {
            1 => new Color(0.86f, 0.55f, 0.3f),
            2 => new Color(0.86f, 0.89f, 0.95f),
            3 => new Color(1f, 0.8f, 0.3f),
            4 => new Color(1f, 0.32f, 0.27f),
            5 => new Color(0.78f, 0.5f, 1f),
            _ => (Color?)null,
        };

        public static readonly string[] PrestigeNames = { "No prestige", "Prestige I", "Prestige II", "Prestige III", "Prestige IV", "Prestige V" };

        /// <summary>What each prestige brings (the PRESTIGE tab's list).</summary>
        public static readonly string[][] PrestigeRewards =
        {
            new[] { "Levels 1 to 25", "Level 10 opens every perk's fourth upgrade in Dr. K's Lab", "Level 20 opens the capstones" },
            new[] { "+5% Dr. K points from every match", "Your name in bronze", "Prestige I camo: Copper", "Prestige I icon" },
            new[] { "+10% Dr. K points from every match", "Your name in silver", "Prestige II camo: Silver Swirl", "Prestige II icon" },
            new[] { "+15% Dr. K points from every match", "Your name in gold", "Prestige III camo: Ember", "Prestige III icon" },
            new[] { "+20% Dr. K points from every match", "Your name in red", "Prestige IV camo: Ruby", "Prestige IV icon" },
            new[] { "+25% Dr. K points from every match", "Your name in purple", "Levels on past 25 to 1000, 25 Dr. K points each", "Level 1000: MAX, your name in rainbow", "+25 Dr. K points per level after MAX", "Prestige V camo: Dr. K's Prototype (animated)", "Prestige V icon" },
        };

        // ---------- The very top: prestige V, level 1000 (user, 2026-12-02: "when someone reaches prestige 5 lvl 1000 it
        // should say MAX and have a rainbow moving effect to the name and text") ----------

        /// <summary>Prestige V at level 1000: the level reads MAX, and the name and level go rainbow where the purple was.</summary>
        public static bool IsMax(int level, int prestige) => prestige >= MaxPrestige && level >= TopLevel;

        /// <summary>This player is at the very top.</summary>
        public static bool MeMax => Known && IsMax(Level, Prestige);

        /// <summary>
        /// XP past level 1000 (user, 2026-12-02: "any level gained after the fact and level xp is a capped amount relatively
        /// easy to hit gives dr k points"): every this much pays <see cref="PointsPastTop"/> (server LevelRules.OverflowStep).
        /// </summary>
        public const long OverflowStep = 5_000;

        /// <summary>XP past the top, banked plus this match's (last prestige only).</summary>
        public static long Overflow => Known && Prestige >= MaxPrestige ? System.Math.Max(0, BankedXp + LiveXp - ToMax()) : 0;

        /// <summary>How far along the next payout past MAX is (0-1).</summary>
        public static float OverflowFrac => (Overflow % OverflowStep) / (float)OverflowStep;

        /// <summary>The level as shown: "MAX" at the very top, else its number.</summary>
        public static string LevelLabel(int level, int prestige) => IsMax(level, prestige) ? "MAX" : level.ToString();

        // How fast the colours travel along the text, and how far apart two letters' colours are
        private const float RainbowSpeed = 0.35f, RainbowSpread = 0.07f;

        /// <summary>The moving rainbow's colour <paramref name="letter"/> letters along (the same on every screen at the same time).</summary>
        public static Color Rainbow(int letter) => Color.HSVToRGB(Mathf.Repeat(Time.unscaledTime * RainbowSpeed - letter * RainbowSpread, 1f), 0.55f, 1f);

        /// <summary>The text with each letter in the moving rainbow, for an IMGUI style with rich text on (build it every frame).</summary>
        public static string RainbowRich(string text)
        {
            var sb = new System.Text.StringBuilder(text.Length * 24);
            int n = 0;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    sb.Append(c);
                    continue;
                }
                sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(Rainbow(n++))).Append('>').Append(c).Append("</color>");
            }
            return sb.ToString();
        }

        /// <summary>An IMGUI label in the moving rainbow, over a plain dark shadow (<paramref name="shadow"/> pixels down-right; 0: none).</summary>
        public static void RainbowLabel(Rect r, string text, GUIStyle style, float shadow)
        {
            Color was = style.normal.textColor;
            bool rich = style.richText, wrap = style.wordWrap;
            // One line: "MAX" in a narrow cell broke onto two
            style.wordWrap = false;
            if (shadow > 0f)
            {
                style.richText = false;
                style.normal.textColor = new Color(0f, 0f, 0f, 0.75f);
                GUI.Label(new Rect(r.x + shadow, r.y + shadow, r.width, r.height), text, style);
            }
            style.richText = true;
            style.normal.textColor = Color.white;
            GUI.Label(r, RainbowRich(text), style);
            style.richText = rich;
            style.wordWrap = wrap;
            style.normal.textColor = was;
        }

        // ---------- Icons (data\lab\prestige\p0..p5.png: tools\make_prestige_art.py) ----------

        private static readonly Dictionary<int, Texture2D> Icons = new Dictionary<int, Texture2D>();
        private static readonly Dictionary<int, Sprite> Sprites = new Dictionary<int, Sprite>();

        public static Texture2D Icon(int prestige)
        {
            prestige = Mathf.Clamp(prestige, 0, MaxPrestige);
            if (Icons.TryGetValue(prestige, out Texture2D t) && t != null)
                return t;
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", "prestige", $"p{prestige}.png");
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "zm_prestige_" + prestige, wrapMode = TextureWrapMode.Clamp };
            if (File.Exists(file))
                t.LoadImage(File.ReadAllBytes(file));
            Icons[prestige] = t;
            return t;
        }

        private static readonly Dictionary<int, Texture2D> Swatches = new Dictionary<int, Texture2D>();

        /// <summary>A prestige's camo (data\lab\prestige\camo_p1..5.png; candidates while they're being decided); null for none.</summary>
        public static Texture2D CamoSwatch(int prestige)
        {
            if (prestige < 1 || prestige > MaxPrestige)
                return null;
            if (Swatches.TryGetValue(prestige, out Texture2D t))
                return t;
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", "prestige", $"camo_p{prestige}.png");
            t = null;
            if (File.Exists(file))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "zm_prestige_camo_" + prestige, wrapMode = TextureWrapMode.Repeat };
                t.LoadImage(File.ReadAllBytes(file));
            }
            Swatches[prestige] = t;
            return t;
        }

        public static Sprite IconSprite(int prestige)
        {
            prestige = Mathf.Clamp(prestige, 0, MaxPrestige);
            if (Sprites.TryGetValue(prestige, out Sprite s) && s != null)
                return s;
            Texture2D t = Icon(prestige);
            s = Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
            Sprites[prestige] = s;
            return s;
        }

        // ---------- LEVEL UP! mid-match ----------

        private static int _shownLevel = -1;
        private static long _shownSteps;
        private static float _bannerUntil;
        private static int _bannerLevel;

        /// <summary>Every frame in a match: a level crossed shows its banner.</summary>
        public static void Tick()
        {
            if (!ZombiesMatch.Active || !Known)
            {
                _shownLevel = -1;
                GunShown.Clear();
                return;
            }
            TickGuns();
            int now = Level;
            // Past MAX: each OverflowStep of XP pays, shown as it's reached
            long steps = Overflow / OverflowStep;
            if (_shownLevel < 0)
                _shownSteps = steps;
            if (steps > _shownSteps)
            {
                _shownSteps = steps;
                ZombiesAnnounce.MaxPayout(Icon(Prestige));
            }
            if (_shownLevel < 0)
                _shownLevel = now;
            if (now > _shownLevel)
            {
                _shownLevel = now;
                ZombiesAnnounce.PlayerLevel(now, Icon(Prestige), now > MaxLevel);
                ZombiesPlugin.Log.LogInfo($"Zombies level: level {now} reached mid-match (prestige {Prestige})");
            }
        }

        // ---------- WEAPON LEVEL UP! mid-match (user, 2026-11-26: "i dont think im dynamically getting weapon mastery xp") ----------

        private static readonly Dictionary<string, int> GunShown = new Dictionary<string, int>();
        private static string _gunBanner;
        private static float _gunBannerUntil;
        private static float _nextGunCheck;

        private static void TickGuns()
        {
            if (Time.unscaledTime < _nextGunCheck || !ZombiesMastery.Known)
                return;
            _nextGunCheck = Time.unscaledTime + 0.5f;
            ZombiesStats.Stats mine = ZombiesStats.Mine;
            if (mine == null)
                return;
            // The guns used this match, and the one in your hands (XP it got from elsewhere, the dev menu, shows too)
            var guns = mine.Guns.Select(g => (g.Key, g.Value[0] + g.Value[1])).ToList();
            string held = (Comfort.Common.Singleton<EFT.GameWorld>.Instance?.MainPlayer?.HandsController?.Item as EFT.InventoryLogic.Weapon)?.TemplateId.ToString();
            if (held != null && !mine.Guns.ContainsKey(held) && !ZombiesMastery.IsWonder(held))
                guns.Add((held, 0));
            foreach (var g in guns)
            {
                ZombiesMastery.Progress p = ZombiesMastery.Of(g.Item1);
                int lv = ZombiesMastery.LevelOf(p.Xp + g.Item2);
                if (!GunShown.TryGetValue(g.Item1, out int was))
                {
                    GunShown[g.Item1] = ZombiesMastery.LevelOf(p.Xp);
                    was = GunShown[g.Item1];
                }
                if (lv > was)
                {
                    GunShown[g.Item1] = lv;
                    string name = ZombiesMastery.Guns().FirstOrDefault(x => x.Tpl == g.Item1)?.Name ?? "WEAPON";
                    ZombiesAnnounce.WeaponLevel($"{name.ToUpperInvariant()}  LEVEL {lv}");
                    ZombiesPlugin.Log.LogInfo($"Weapon mastery: {name} reached level {lv} mid-match");
                }
            }
        }

        /// <summary>A slim live level bar on the match's HUD (bottom middle): the badge, the level, the XP filling as you play.</summary>
        public static void DrawHud()
        {
            if (!Known)
                return;
            float k = Screen.height / 1080f;
            LevelOf(Xp, out long into);
            int lv = Level;
            bool top = lv >= MaxLevelFor(Prestige);
            // At MAX the bar fills towards the next payout (every OverflowStep XP)
            float frac = IsMax(lv, Prestige) ? OverflowFrac : top ? 1f : into / (float)Step(lv);
            float w = 360f * k, h = 6f * k, x = (Screen.width - w) / 2f, y = Screen.height - 22f * k;
            Color was = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.5f);
            GUI.DrawTexture(new Rect(x - 1f * k, y - 1f * k, w + 2f * k, h + 2f * k), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.12f);
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 0.58f, 0.12f, 0.9f);
            GUI.DrawTexture(new Rect(x, y, w * frac, h), Texture2D.whiteTexture);
            GUI.color = Color.white;
            float icon = 26f * k;
            GUI.DrawTexture(new Rect(x - icon - 34f * k, y + h / 2f - icon / 2f, icon, icon), Icon(Prestige));
            GUI.color = was;
            if (_hudStyle == null)
                _hudStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            _hudStyle.fontSize = Mathf.RoundToInt(16f * k);
            _hudStyle.normal.textColor = NameColour(Prestige) ?? Color.white;
            if (IsMax(lv, Prestige))
            {
                // MAX in the badge's slot: a size smaller, so its three letters fit where the number was
                _hudStyle.fontSize = Mathf.RoundToInt(13f * k);
                RainbowLabel(new Rect(x - 34f * k, y + h / 2f - 12f * k, 30f * k, 24f * k), "MAX", _hudStyle, 0f);
            }
            else
                GUI.Label(new Rect(x - 34f * k, y + h / 2f - 12f * k, 30f * k, 24f * k), lv.ToString(), _hudStyle);
        }

        private static GUIStyle _hudStyle, _panelBig, _panelSmall;

        /// <summary>
        /// The level in the match's menu, large, top left (user, 2026-11-26: "remove the level icon and bar from the main
        /// screen and have it show larger in the pause menu like in bo3"): the prestige badge, the level, the bar.
        /// </summary>
        public static void DrawMenuPanel()
        {
            if (!Known || Event.current.type != EventType.Repaint)
                return;
            float k = Screen.height / 1080f;
            LevelOf(Xp, out long into);
            int lv = Level;
            bool top = lv >= MaxLevelFor(Prestige);
            // At MAX the bar fills towards the next payout (every OverflowStep XP)
            float frac = IsMax(lv, Prestige) ? OverflowFrac : top ? 1f : into / (float)Step(lv);
            float x = 72f * k, y = 64f * k, icon = 112f * k;
            Color was = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(x, y, icon, icon), Icon(Prestige));
            if (_panelBig == null)
            {
                _panelBig = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold };
                _panelSmall = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
            }
            float tx = x + icon + 18f * k;
            _panelBig.fontSize = Mathf.RoundToInt(44f * k);
            _panelBig.normal.textColor = NameColour(Prestige) ?? Color.white;
            if (IsMax(lv, Prestige))
                RainbowLabel(new Rect(tx, y + 6f * k, 420f * k, 52f * k), "MAX LEVEL", _panelBig, 0f);
            else
                GUI.Label(new Rect(tx, y + 6f * k, 420f * k, 52f * k), $"LEVEL {lv}", _panelBig);
            _panelSmall.fontSize = Mathf.RoundToInt(18f * k);
            _panelSmall.normal.textColor = new Color(0.8f, 0.78f, 0.74f);
            GUI.Label(new Rect(tx, y + 54f * k, 420f * k, 24f * k), PrestigeNames[Prestige].ToUpperInvariant() + (LiveXp > 0 ? $"   ·   +{LiveXp:N0} XP THIS MATCH" : ""), _panelSmall);
            float w = 360f * k, h = 10f * k, by = y + 86f * k;
            GUI.color = new Color(0f, 0f, 0f, 0.5f);
            GUI.DrawTexture(new Rect(tx - 1f * k, by - 1f * k, w + 2f * k, h + 2f * k), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.12f);
            GUI.DrawTexture(new Rect(tx, by, w, h), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 0.58f, 0.12f, 0.95f);
            GUI.DrawTexture(new Rect(tx, by, w * frac, h), Texture2D.whiteTexture);
            GUI.color = was;
        }

        /// <summary>The banner (drawn by the HUD's OnGUI).</summary>
        public static void DrawBanner()
        {
            if (Time.unscaledTime > _bannerUntil)
                return;
            float k = Screen.height / 1080f;
            float left = _bannerUntil - Time.unscaledTime;
            float a = Mathf.Clamp01(left / 0.6f) * Mathf.Clamp01((4f - left) / 0.25f);
            float size = 96f * k;
            Color was = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.DrawTexture(new Rect((Screen.width - size) / 2f, Screen.height * 0.16f, size, size), Icon(Prestige));
            GUI.color = was;
            ZombiesHud.Banner(0.16f + 100f / 1080f, $"LEVEL UP!  {_bannerLevel}", new Color(1f, 0.62f, 0.15f), k, 34f, a);
            if (_bannerLevel > MaxLevel)
                ZombiesHud.Banner(0.16f + 140f / 1080f, $"+{PointsPastTop} DR. K POINTS", ZombiesUi.Gold, k, 22f, a);
        }

        /// <summary>A gun's mastery level reached mid-match (drawn by the HUD's OnGUI).</summary>
        public static void DrawGunBanner()
        {
            if (_gunBanner == null || Time.unscaledTime > _gunBannerUntil)
                return;
            float k = Screen.height / 1080f;
            float left = _gunBannerUntil - Time.unscaledTime;
            float a = Mathf.Clamp01(left / 0.6f) * Mathf.Clamp01((3.5f - left) / 0.25f);
            ZombiesHud.Banner(0.31f, "WEAPON LEVEL UP!", new Color(1f, 0.85f, 0.35f), k, 22f, a);
            ZombiesHud.Banner(0.31f + 30f / 1080f, _gunBanner, Color.white, k, 26f, a);
        }
    }
}
