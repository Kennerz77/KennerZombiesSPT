using System;
using System.Reflection;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Health in a zombies match, Cold War style (user, 2026-11-28: "cold war style health system dont bother with armour
    /// yet jug should add health"): a zombie's hit is not EFT damage (ZombiesRules catches it before EFT applies it) but a
    /// slap taking health off our own pool: 150, 250 with Jugger-Nog (Perk Beverages), more with its Lab upgrades. A slap
    /// hurts more each round (40 at round 1, +3 a round, at most 120: F12 "12. Debug: health and slaps"), so early rounds
    /// forgive and late ones down you in two or three. 4 s without a slap and health climbs back. Each slap reddens the
    /// screen's edges, deeper the closer you are to going down. Going down is the original's last stand (ZombiesDowned).
    /// Each Fika client keeps the health of its own player.
    /// </summary>
    internal static class ZombiesSlaps
    {
        private const float RegenAfter = 4f, MinGap = 0.8f; // slaps closer together than this count once (no gang-down)

        // Health lost
        private static float _lost;
        private static float _lastHit = -100f;
        private static bool _down;
        private static Texture2D _edge;
        private static MethodInfo _perkHas;
        private static bool _perkLooked;
        private static Func<string, bool> _perkHasCall;

        // ---------- Health (user, 2026-11-28: "we will convert slaps to like a player hp bar so the jug perk upgrade capstone
        // makes sense"; then Cold War style, the slap's damage growing with the round). The bar: ZombiesStance ----------

        /// <summary>A slap of your own blasts (PHD's self-damage, your Ray Gun bolt: half): fixed, whatever the round.</summary>
        public const float HpPerSlap = 50f;
        public const float BaseHealth = 150f, JuggHealth = 100f;
        // Seconds from empty back to full once the regen starts
        private const float RegenFill = 1.6f;

        private static ConfigEntry<float> _firstHit, _perRound, _hardestHit;

        public static void Bind(ConfigFile config, string section)
        {
            _firstHit = config.Bind(section, "Zombie hit at round 1 (health)", 40f, new ConfigDescription(
                "How much health a zombie's hit takes in round 1. You have 150, 250 with Jugger-Nog.",
                new AcceptableValueRange<float>(5f, 150f), new ZombiesPlugin.ConfigurationManagerAttributes { Order = 20 }));
            _perRound = config.Bind(section, "Zombie hit: more each round (health)", 3f, new ConfigDescription(
                "How much harder a zombie hits with every round after the first.",
                new AcceptableValueRange<float>(0f, 20f), new ZombiesPlugin.ConfigurationManagerAttributes { Order = 19 }));
            _hardestHit = config.Bind(section, "Zombie hit: hardest (health)", 120f, new ConfigDescription(
                "A zombie's hit never takes more than this, however late the round.",
                new AcceptableValueRange<float>(10f, 250f), new ZombiesPlugin.ConfigurationManagerAttributes { Order = 18 }));
        }

        /// <summary>What a zombie's hit takes this round.</summary>
        public static float ZombieHit
        {
            get
            {
                int round = Mathf.Max(1, ZombiesRounds.Round);
                float first = _firstHit?.Value ?? 40f, more = _perRound?.Value ?? 3f, hardest = _hardestHit?.Value ?? 120f;
                return Mathf.Min(hardest, first + more * (round - 1));
            }
        }

        /// <summary>Your most health: 150, Jugger-Nog +100, its Built Like a Tank +50.</summary>
        public static float MaxHealth => BaseHealth + (ZombiesPerks.Has("jugg") ? JuggHealth : 0f) + ZombiesPerkTree.ExtraHealth;

        public static float Health => _down ? 0f : Mathf.Max(0f, MaxHealth - _lost);

        /// <summary>Zombie hits from full health to down, this round (the trace log).</summary>
        public static int HitsToDown => Mathf.CeilToInt(MaxHealth / Mathf.Max(1f, ZombieHit));

        /// <summary>When the last slap landed (the bar's flash).</summary>
        public static float LastHitAt => _lastHit;

        public static bool IsDown => _down;

        // Seconds without a slap before it all comes back (Jugger-Nog's upgrades shorten it)
        private static float Regen => ZombiesPerkTree.RegenDelay(RegenAfter);

        /// <summary>Some health back (Jugger-Nog's Second Wind on a kill).</summary>
        public static void Heal(float health)
        {
            if (!_down && _lost > 0f)
                _lost = Mathf.Max(0f, _lost - health);
        }

        /// <summary>No slap lands before this time (a moment to move after the pause or a revive).</summary>
        public static float SafeUntil = -100f;

        public const float Grace = 1.5f;

        public static void Reset()
        {
            _lost = 0;
            _lastHit = -100f;
            _down = false;
        }

        /// <summary>A zombie hit the local player (forced: F12's "Take a slap", past god mode and the gap); damage: the
        /// health it takes (below 0: a zombie's hit at this round; your own blasts pass their fixed amount).</summary>
        public static void Hit(Player player, bool forced = false, float damage = -1f)
        {
            if (damage < 0f)
                damage = ZombieHit;
            if (_down || !forced && (ZombiesDebug.NoSlaps?.Value == true || Time.time - _lastHit < MinGap))
                return;
            // Paused (solo), or the grace after the pause's countdown / being revived: nothing lands (user, 2026-11-11)
            if (!forced && (ZombiesPause.Paused || Time.time < SafeUntil))
                return;
            // Jugger-Nog's Shrug It Off: the round's first slap does nothing
            if (!forced && ZombiesPerkTree.ShrugOff())
            {
                _lastHit = Time.time;
                return;
            }
            _lost += damage;
            _lastHit = Time.time;
            ZombiesDebug.Log($"slap -{damage:0} ({Health:0}/{MaxHealth:0} hp, round {ZombiesRounds.Round})");
            ZombiesWidow.Slapped(player);
            if (!forced)
            {
                ZombiesPhd.Slapped(player);
                ZombiesPerkTree.Slapped(player);
            }
            if (_lost < MaxHealth - 0.01f)
                return;
            // Jugger-Nog's Stone Wall: once a round the downing slap knocks the zombies back instead, a quarter of your
            // health left
            if (!forced && ZombiesPerkTree.StoneWall(player))
            {
                _lost = MaxHealth * 0.75f;
                return;
            }
            _down = true;
            ZombiesPlugin.Log.LogInfo($"Zombies: down (last slap {damage:0} at round {ZombiesRounds.Round}, {MaxHealth:0} max health)");
            // The original's last stand: crawl with the pistol until revived or bled out
            ZombiesDowned.GoDown(player);
        }

        public static void Clear()
        {
            _lost = 0;
            _lastHit = -100f;
        }

        public static void DownNow(Player player)
        {
            _lost = MaxHealth;
            _lastHit = -100f;
            Hit(player, true, 0f);
        }

        public static void Tick()
        {
            // Losing Jugger-Nog (going down) can't leave more lost than there is
            _lost = Mathf.Min(_lost, MaxHealth);
            // Back up gradually once the delay is up (it was all at once)
            if (_lost > 0 && !_down && Time.time - _lastHit > Regen)
                _lost = Mathf.Max(0f, _lost - MaxHealth * Time.deltaTime / RegenFill);
        }

        /// <summary>A Perk Beverages perk the player has drunk ("jugg", "revive"...), if that mod is in (its PerkDrink.Has).</summary>
        public static bool HasPerk(string perk)
        {
            if (!_perkLooked)
            {
                _perkLooked = true;
                Type drink = Type.GetType("PerkBeverages.PerkDrink, PerkBeverages") ?? FindType("PerkBeverages.PerkDrink");
                _perkHas = drink?.GetMethod("Has", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                // A direct call, not Invoke: Invoke made an argument array and a boxed answer on every perk check (2026-12-16)
                try
                {
                    if (_perkHas != null && _perkHas.ReturnType == typeof(bool))
                        _perkHasCall = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), _perkHas, false);
                }
                catch
                {
                    _perkHasCall = null;
                }
            }
            try
            {
                if (_perkHasCall != null)
                    return _perkHasCall(perk);
                return _perkHas != null && (bool)_perkHas.Invoke(null, new object[] { perk });
            }
            catch
            {
                return false;
            }
        }

        private static Type FindType(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = a.GetType(name, false);
                if (t != null)
                    return t;
            }
            return null;
        }

        // ---------- The red edges ----------

        public static void Draw()
        {
            // Down, the last stand draws its own deepening red
            if (_lost <= 0 || _down)
                return;
            float since = Time.time - _lastHit;
            // A flash on the slap, settling to how hurt you are; fading as the regen nears. Slight after one hit, redder as
            // the health goes (user, 2026-11-29: "slight and then more red when more hurt"; it was half red from the first
            // hit): the health lost as a share of all of it, on a curve, and deep red when one more hit puts you down
            float hurt = Mathf.Clamp01(_lost / Mathf.Max(1f, MaxHealth));
            float flash = Mathf.Clamp01(1f - since / 0.35f) * (0.1f + 0.25f * hurt);
            // Fading as the regen nears, and as the health climbs back
            float fade = _down ? 1f : Mathf.Clamp01(1f - Mathf.Max(0f, since - (Regen - 1f))) + hurt * 0.5f;
            fade = Mathf.Clamp01(fade);
            float level = 0.05f + 0.8f * Mathf.Pow(hurt, 1.6f);
            if (MaxHealth - _lost <= ZombieHit)
                level = Mathf.Max(level, 0.6f);
            float alpha = Mathf.Clamp01(level * fade + flash);
            GUI.color = new Color(0.7f, 0f, 0f, alpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Edge());
            GUI.color = Color.white;
        }

        /// <summary>The red edges at this strength (0-1): the last stand's bleed-out.</summary>
        public static void DrawRed(float alpha)
        {
            GUI.color = new Color(0.7f, 0f, 0f, Mathf.Clamp01(alpha));
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Edge());
            GUI.color = Color.white;
        }

        // Clear in the middle, red towards the edges
        private static Texture2D Edge()
        {
            if (_edge != null)
                return _edge;
            const int size = 128;
            _edge = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) / 1.4142f;
                    float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, d));
                    _edge.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            _edge.Apply();
            return _edge;
        }
    }
}
