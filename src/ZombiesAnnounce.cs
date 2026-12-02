using System.Collections.Generic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The match's announcements (LEVEL UP!, WEAPON LEVEL UP!, CHALLENGE COMPLETE!) one after another at the top middle,
    /// over the rest of the HUD (user, 2026-11-27: "level up announcements or challenge completion announcements should
    /// appear one by one if queued too at the top middle over anything else since they dont last long"). Each plays its
    /// own sound as it comes up: the player's level its stinger, a weapon level the old level-up, a challenge its own.
    /// </summary>
    internal static class ZombiesAnnounce
    {
        private sealed class Item
        {
            public Texture Icon;
            public string Title, Line, Sub, Sound;
            public Color TitleColour, SubColour = ZombiesUi.Gold;
            public float Length, TitleSize = 32f;
        }

        private static readonly Queue<Item> Waiting = new Queue<Item>();
        private static Item _now;
        private static float _until;

        // Where the stack starts: just under the top edge, the icon first
        private const float Top = 0.035f;

        public static void Clear()
        {
            Waiting.Clear();
            _now = null;
        }

        public static void PlayerLevel(int level, Texture icon, bool pastTop) => Waiting.Enqueue(new Item
        {
            // Level 1000 on prestige V: "MAX LEVEL!" (user, 2026-12-02)
            Icon = icon, Title = ZombiesLevel.IsMax(level, ZombiesLevel.Prestige) ? "MAX LEVEL!" : $"LEVEL UP!  {level}", TitleColour = new Color(1f, 0.62f, 0.15f),
            Sub = pastTop ? $"+{ZombiesLevel.PointsPastTop} DR. K POINTS" : null, Sound = "player_levelup", Length = 3.6f, TitleSize = 34f,
        });

        /// <summary>Another <see cref="ZombiesLevel.OverflowStep"/> of XP past MAX: its Dr. K points (user, 2026-12-02).</summary>
        public static void MaxPayout(Texture icon) => Waiting.Enqueue(new Item
        {
            Icon = icon, Title = "MAX LEVEL", TitleColour = new Color(1f, 0.62f, 0.15f),
            Sub = $"+{ZombiesLevel.PointsPastTop} DR. K POINTS", Sound = "player_levelup", Length = 3f, TitleSize = 34f,
        });

        public static void WeaponLevel(string gunAndLevel) => Waiting.Enqueue(new Item
        {
            Title = "WEAPON LEVEL UP!", TitleColour = new Color(1f, 0.85f, 0.35f), Line = gunAndLevel, Sound = "levelup",
            Length = 2.6f, TitleSize = 24f,
        });

        public static void Challenge(string name, string camoId, string camoName, bool gun)
        {
            ZombiesMastery.Camo camo = ZombiesMastery.CamoById(camoId);
            Waiting.Enqueue(new Item
            {
                Icon = camo != null ? ZombiesMastery.Picture(camo, true) : null,
                Title = gun ? "WEAPON CHALLENGE COMPLETE!" : "CHALLENGE COMPLETE!", TitleColour = new Color(0.36f, 0.86f, 0.38f),
                Line = name.ToUpperInvariant(),
                Sub = string.IsNullOrEmpty(camoName) ? null : $"{camoName.ToUpperInvariant()} CAMO UNLOCKED{(gun ? "  (THIS GUN)" : "")}",
                Sound = gun ? "gun_challenge" : "challenge", Length = 4f, TitleSize = 30f,
            });
        }

        /// <summary>Draws the one up now (the paint pass; the match's OnGUI calls it last, over the HUD).</summary>
        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint)
                return;
            if (_now == null || Time.unscaledTime > _until)
            {
                _now = null;
                if (Waiting.Count == 0)
                    return;
                _now = Waiting.Dequeue();
                _until = Time.unscaledTime + _now.Length;
                ZombiesUi.Sound(_now.Sound);
            }
            float k = Screen.height / 1080f;
            float left = _until - Time.unscaledTime;
            float a = Mathf.Clamp01(left / 0.5f) * Mathf.Clamp01((_now.Length - left) / 0.2f);
            int depth = GUI.depth;
            GUI.depth = -1500;
            float y = Screen.height * Top;
            if (_now.Icon != null)
            {
                float size = 76f * k;
                Color was = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, a);
                GUI.DrawTexture(new Rect((Screen.width - size) / 2f, y, size, size), _now.Icon, ScaleMode.ScaleToFit);
                GUI.color = was;
                y += size + 6f * k;
            }
            ZombiesHud.Banner(y / Screen.height, _now.Title, _now.TitleColour, k, _now.TitleSize, a);
            y += _now.TitleSize * 1.7f * k + 6f * k;
            if (!string.IsNullOrEmpty(_now.Line))
            {
                ZombiesHud.Banner(y / Screen.height, _now.Line, Color.white, k, 24f, a);
                y += 24f * 1.7f * k + 6f * k;
            }
            if (!string.IsNullOrEmpty(_now.Sub))
                ZombiesHud.Banner(y / Screen.height, _now.Sub, _now.SubColour, k, 20f, a);
            GUI.depth = depth;
        }
    }
}
