using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Which ordinary weapons a match's box holds (user, 2026-12-14): the base guns and the guns of other mods, each on or
    /// off, picked by the host in the menu's WEAPONS window (the wonder weapons beside them are ZombiesWonder's). At least
    /// <see cref="MinGuns"/> stay in. CHEAT MODE drops that to one; a match played with it counts for no challenge or weapon
    /// mastery and gives everyone <see cref="CheatCut"/> less Dr. K points.
    /// The base guns and those a mod registers (MP40, Peacekeeper) are in until switched off; a gun only found by its model
    /// (some mods add a hundred) is out until switched on, unless F12 "Other mods guns in the box" is on.
    /// </summary>
    internal static class ZombiesBoxPicks
    {
        public const int MinGuns = 15;
        public const float CheatCut = 0.6f;

        // What the player switched from its default, by the gun's id, kept between games
        private static HashSet<string> _off, _on;
        private static bool _cheat;

        private static string FilePath => Path.Combine(ZombiesPlugin.Dir, "stats", "box_picks.txt");

        private static void Load()
        {
            if (_off != null)
                return;
            _off = new HashSet<string>();
            _on = new HashSet<string>();
            try
            {
                if (!File.Exists(FilePath))
                    return;
                foreach (string line in File.ReadAllLines(FilePath).Select(l => l.Trim()))
                {
                    if (line == "cheat")
                        _cheat = true;
                    else if (line.StartsWith("off:"))
                        _off.Add(line.Substring(4));
                    else if (line.StartsWith("on:"))
                        _on.Add(line.Substring(3));
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Box weapons: couldn't read the picks ({e.Message})");
            }
        }

        private static void Save()
        {
            _counted = -1f;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, _off.Select(i => "off:" + i).Concat(_on.Select(i => "on:" + i)).Concat(_cheat ? new[] { "cheat" } : new string[0]));
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Box weapons: couldn't save the picks ({e.Message})");
            }
        }

        // ---------- The guns there are ----------

        /// <summary>One of the box's ordinary weapons (not a wonder weapon, not the monkeys).</summary>
        private static bool Ordinary(BoxGuns.Gun g)
        {
            string tpl = BoxGuns.Template(g);
            return g.Id != BoxGuns.MonkeyId && g.Role != "box_wonder" && tpl != null && tpl != ZombiesAmmo.RaygunId && !ZombiesWonder.IsSpecial(tpl);
        }

        /// <summary>The base guns.</summary>
        public static List<BoxGuns.Gun> Base => BoxGuns.AllGuns().Where(g => !g.Modded && Ordinary(g)).ToList();

        /// <summary>The guns other mods add, wonder weapons left out.</summary>
        public static List<BoxGuns.Gun> Modded => BoxGuns.AllGuns().Where(g => g.Modded && Ordinary(g)).ToList();

        // ---------- This player's own picks (used when solo or hosting) ----------

        /// <summary>Whether this player has it in the box.</summary>
        public static bool IsOn(BoxGuns.Gun g)
        {
            Load();
            return !_off.Contains(g.Id) && (!g.Found || ZombiesPlugin.OtherModsGuns.Value || _on.Contains(g.Id));
        }

        public static bool MyCheat
        {
            get
            {
                Load();
                return _cheat;
            }
        }

        private static int Least => _cheat ? 1 : MinGuns;

        /// <summary>How many ordinary weapons this player has in the box.</summary>
        public static int OnCount => BoxGuns.AllGuns().Count(g => Ordinary(g) && IsOn(g));

        private static void Put(BoxGuns.Gun g, bool on)
        {
            if (on)
            {
                _off.Remove(g.Id);
                if (g.Found)
                    _on.Add(g.Id);
            }
            else
            {
                _on.Remove(g.Id);
                // One that's out by default needs no line of its own
                if (!g.Found || ZombiesPlugin.OtherModsGuns.Value)
                    _off.Add(g.Id);
            }
        }

        /// <summary>Puts a gun in the box or takes it out; false (with a toast) when too few would be left.</summary>
        public static bool Toggle(BoxGuns.Gun g)
        {
            bool on = !IsOn(g);
            if (!on && OnCount <= Least)
            {
                ZombiesParty.Toast(_cheat ? "The box needs one weapon." : $"At least {MinGuns} weapons stay in the box. CHEAT MODE lifts that.");
                return false;
            }
            Put(g, on);
            Save();
            return true;
        }

        /// <summary>All of these in, or out as far as the least allows.</summary>
        public static void SetAll(List<BoxGuns.Gun> guns, bool on)
        {
            Load();
            int left = OnCount;
            foreach (BoxGuns.Gun g in guns)
            {
                if (IsOn(g) == on)
                    continue;
                if (!on && left <= Least)
                {
                    ZombiesParty.Toast(_cheat ? "The box needs one weapon." : $"At least {MinGuns} weapons stay in the box. CHEAT MODE lifts that.");
                    break;
                }
                Put(g, on);
                left += on ? 1 : -1;
            }
            Save();
        }

        public static void SetCheat(bool cheat)
        {
            Load();
            _cheat = cheat;
            // Back to the least: base guns come back in until there are enough
            if (!cheat)
            {
                int on = OnCount;
                foreach (BoxGuns.Gun g in Base)
                {
                    if (on >= MinGuns)
                        break;
                    if (IsOn(g))
                        continue;
                    Put(g, true);
                    on++;
                }
            }
            Save();
        }

        // ---------- What the host's picks say, for the party (ZombiesParty) ----------

        /// <summary>The guns switched off, and the found ones switched on, by id.</summary>
        public static List<string> MyOff => BoxGuns.AllGuns().Where(g => Ordinary(g) && !g.Found && !IsOn(g)).Select(g => g.Id).ToList();

        public static List<string> MyOn => BoxGuns.AllGuns().Where(g => Ordinary(g) && g.Found && IsOn(g)).Select(g => g.Id).ToList();

        private static bool FromHost => ZombiesParty.Mine != null && !ZombiesParty.IsHost && !ZombiesParty.Solo;

        /// <summary>CHEAT MODE as it counts now: the host's in someone else's lobby, else this player's own.</summary>
        public static bool ShownCheat => FromHost ? ZombiesParty.Mine.BoxCheat : MyCheat;

        // ---------- This match's: taken when it's built, so a party that changes later changes nothing ----------

        private static HashSet<string> _matchOff, _matchOn;
        private static bool _matchCheat;

        public static void NewMatch()
        {
            bool host = FromHost;
            _matchOff = new HashSet<string>((host ? ZombiesParty.Mine.BoxOff : MyOff) ?? new List<string>());
            _matchOn = new HashSet<string>((host ? ZombiesParty.Mine.BoxOn : MyOn) ?? new List<string>());
            _matchCheat = ShownCheat;
            ZombiesPlugin.Log.LogInfo($"Box weapons this match: {_matchOff.Count} switched off, {_matchOn.Count} found modded ones on{(_matchCheat ? $", CHEAT MODE (no challenges or mastery, -{CheatCut * 100f:0}% Dr. K points)" : "")}");
        }

        /// <summary>CHEAT MODE was on for this match.</summary>
        public static bool MatchCheat => _matchOff != null ? _matchCheat : ShownCheat;

        /// <summary>Whether this match's kills and counts go toward challenges and weapon mastery.</summary>
        public static bool Counts => ZombiesMatch.Active && !MatchCheat;

        /// <summary>An ordinary weapon the box doesn't hold now (in a match: that match's box; in the hideout: this player's picks).</summary>
        public static bool LeftOut(BoxGuns.Gun g)
        {
            if (!Ordinary(g))
                return false;
            if (!ZombiesMatch.Active || _matchOff == null)
                return !IsOn(g);
            return g.Found ? !_matchOn.Contains(g.Id) : _matchOff.Contains(g.Id);
        }

        // ---------- The words for the menu and the lobby card ----------

        private static float _counted = -1f;
        private static string _words = "";

        /// <summary>"29 box weapons, 2 modded" of the box as it would be now (worked out twice a second at most).</summary>
        public static string Describe()
        {
            if (_counted >= 0f && Time.unscaledTime - _counted < 0.5f)
                return _words;
            _counted = Time.unscaledTime;
            bool host = FromHost;
            List<string> off = host ? ZombiesParty.Mine.BoxOff : null, on = host ? ZombiesParty.Mine.BoxOn : null;
            List<BoxGuns.Gun> guns = BoxGuns.AllGuns().Where(g => Ordinary(g)
                && (!host ? IsOn(g) : g.Found ? on?.Contains(g.Id) == true : off?.Contains(g.Id) != true)).ToList();
            int modded = guns.Count(g => g.Modded);
            return _words = $"{guns.Count} box weapon{(guns.Count == 1 ? "" : "s")}{(modded > 0 ? $", {modded} modded" : "")}";
        }
    }
}
