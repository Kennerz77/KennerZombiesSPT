using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;

namespace KennerZombies
{
    /// <summary>
    /// Weapon attachments: optics only (user, 2026-11-27: "attachments should only let players do scopes on all guns ... if
    /// the gun doesnt have one then let them pick the attachments to add them unless it requires fully changing the gun.
    /// like the mp5 can just have a picatinny mount on it for a scope so if a player wants an optic they buy the optic and
    /// it comes with the mount"). Each gun's sights are data\gun_optics.json (tools\make_optic_setups.py): a sight with the
    /// mount(s) it needs on that gun, on its empty top rails only, nothing swapped out. Bought once for that gun with Dr. K
    /// points (mount included), then put on and taken off freely (server ZombiesParts.cs). The sight goes on every build
    /// of the gun: from the box, a wall, the start, and its Pack-a-Punch build where it fits there.
    /// </summary>
    internal static class ZombiesAttachments
    {
        public const int UnlockLevel = 5;

        /// <summary>
        /// Optics are parked (user, 2026-11-28: "scrap people being able to add optics to guns for now save how it works
        /// somewhere else and just add a wip to it in game"): no sight goes on any gun, the menu's OPTICS box says WIP. How
        /// it works and what's planned: 99_Tools\OPTICS_WIP.md. False brings it all back as it was.
        /// </summary>
        public const bool Wip = true;

        /// <summary>What every sight costs, its mount included, once for that gun.</summary>
        public const int PartCost = 500;

        /// <summary>One sight for one gun: the sight and what it sits on, in order (slot path, part).</summary>
        public class Setup
        {
            public string Optic, Name, Kind;
            public List<KeyValuePair<string, string>> Chain = new List<KeyValuePair<string, string>>();
            public bool NeedsMount => Chain.Count > 1;
            public Dictionary<string, string> Parts => Chain.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First().Value);
        }

        // The player's state (from the Lab's replies)
        private static Dictionary<string, Dictionary<string, string>> _chosen = new Dictionary<string, Dictionary<string, string>>();
        private static HashSet<string> _owned = new HashSet<string>();
        private static HashSet<string> _keepCamo = new HashSet<string>(), _keepParts = new HashSet<string>();

        public static void Set(Dictionary<string, Dictionary<string, string>> chosen, List<string> owned, List<string> keepCamo, List<string> keepParts = null)
        {
            if (keepParts != null)
                _keepParts = new HashSet<string>(keepParts);
            if (chosen != null)
                _chosen = chosen;
            if (owned != null)
                _owned = new HashSet<string>(owned);
            if (keepCamo != null)
                _keepCamo = new HashSet<string>(keepCamo);
        }

        public static bool KeepsCamo(string tpl) => tpl != null && _keepCamo.Contains(tpl);

        /// <summary>The gun's own sight goes on over Pack-a-Punch's build (user, 2026-11-26); off: it's upgraded as built.</summary>
        public static bool KeepsParts(string tpl) => tpl != null && _keepParts.Contains(tpl);

        public static void KeepParts(IEnumerable<string> tpls, bool keep, Action<bool, string> done) =>
            ZombiesLab.Ask("keep_parts", item: string.Join(",", tpls), amount: keep ? 1 : 0, done: done);

        public static IEnumerable<string> KeptCamo => _keepCamo;

        private static Dictionary<string, List<Setup>> _setups;

        private static void Load()
        {
            if (_setups != null)
                return;
            _setups = new Dictionary<string, List<Setup>>();
            try
            {
                JObject doc = JObject.Parse(File.ReadAllText(Path.Combine(ZombiesPlugin.Dir, "gun_optics.json")));
                foreach (JProperty gun in ((JObject)doc["guns"] ?? new JObject()).Properties())
                    _setups[gun.Name] = (gun.Value["setups"] as JArray ?? new JArray()).OfType<JObject>().Select(s => new Setup
                    {
                        Optic = (string)s["optic"], Name = (string)s["name"], Kind = (string)s["kind"],
                        Chain = (s["chain"] as JArray ?? new JArray()).OfType<JArray>().Where(c => c.Count == 2)
                            .Select(c => new KeyValuePair<string, string>((string)c[0], (string)c[1])).ToList(),
                    }).ToList();
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Attachments: gun_optics.json not read ({e.Message})");
            }
        }

        /// <summary>Every sight this gun (its box id) can take, red dots first.</summary>
        public static List<Setup> SetupsOf(string gunId)
        {
            Load();
            return gunId != null && _setups.TryGetValue(gunId, out List<Setup> found) ? found : new List<Setup>();
        }

        public static Setup SetupOf(string gunId, string optic) => SetupsOf(gunId).FirstOrDefault(s => s.Optic == optic);

        /// <summary>The kinds of part this gun can change: "Optic", or none.</summary>
        public static List<string> CategoriesOf(string gunId) => SetupsOf(gunId).Count > 0 ? new List<string> { "Optic" } : new List<string>();

        /// <summary>Kinds of part open to change (optics only).</summary>
        public static bool Open(string category) => category == "Optic";

        /// <summary>The sight on this gun now (its setup), or null: its own iron sights.</summary>
        public static Setup Equipped(string gunId)
        {
            if (gunId == null || !_chosen.TryGetValue(gunId, out var mine) || mine.Count == 0)
                return null;
            return SetupsOf(gunId).FirstOrDefault(s => s.Chain.Count == mine.Count && s.Chain.All(c => mine.TryGetValue(c.Key, out string v) && v == c.Value));
        }

        public static bool OwnsOptic(string gunId, string optic) => _owned.Contains($"{gunId}|optic|{optic}");

        /// <summary>The gun's chosen sight as one string (the viewer rebuilds the gun when it changes).</summary>
        public static string Signature(string gunId) => Equipped(gunId)?.Optic ?? "";

        /// <summary>A part's name in the game's own words.</summary>
        public static string NameOf(string tpl)
        {
            if (string.IsNullOrEmpty(tpl))
                return "None";
            try
            {
                string n = (tpl + " ShortName").Localized();
                string full = (tpl + " Name").Localized();
                return string.IsNullOrEmpty(full) || full.EndsWith(" Name") ? n : full;
            }
            catch
            {
                return tpl;
            }
        }

        /// <summary>
        /// The gun's build with the player's sight on it (or <paramref name="trying"/>: a sight being tried on; "" tries the
        /// iron sights): a copy, the original untouched. A slot missing from this build is skipped.
        /// </summary>
        public static JObject Apply(string gunId, JObject build, string trying = null)
        {
            if (build == null || gunId == null || Wip)
                return build;
            Setup s = trying != null ? (trying.Length == 0 ? null : SetupOf(gunId, trying)) : Equipped(gunId);
            if (s == null)
                return build;
            var copy = (JObject)build.DeepClone();
            foreach (var p in s.Chain)
                Put(copy, p.Key.Split('/'), p.Value);
            return copy;
        }

        /// <summary>
        /// The Pack-a-Punch build with the player's sight on it (user, 2026-11-26: "pap should still change them unless an
        /// optic is put on and works on the pap gun too"): every other part is the upgrade's own.
        /// </summary>
        public static JObject ApplyOptics(string gunId, JObject build) => Apply(gunId, build);

        // Down the slot path through the fitted parts, then the last slot's part swapped (or added to an empty slot)
        private static void Put(JObject node, string[] path, string part)
        {
            for (int i = 0; i < path.Length - 1; i++)
            {
                JObject next = (node["parts"] as JArray)?.OfType<JObject>().FirstOrDefault(p => (string)p["slot"] == path[i]);
                if (next == null)
                    return;
                node = next;
            }
            if (!(node["parts"] is JArray list))
                node["parts"] = list = new JArray();
            JObject old = list.OfType<JObject>().FirstOrDefault(p => (string)p["slot"] == path[path.Length - 1]);
            if (old != null)
                list.Remove(old);
            if (string.IsNullOrEmpty(part))
                return;
            list.Add(new JObject { ["slot"] = path[path.Length - 1], ["tpl"] = part, ["name"] = NameOf(part), ["parts"] = new JArray() });
        }

        /// <summary>Puts on (or buys and puts on) a sight; "" takes it off. <paramref name="done"/>: worked?, why not, Dr. K points it cost.</summary>
        public static void ChooseOptic(string gunId, string optic, Action<bool, string, int> done) =>
            ZombiesLab.Ask("optic", node: $"{gunId}|{optic ?? ""}", done: (ok, why) => done?.Invoke(ok, why, ZombiesLab.LastPaid));

        public static void KeepCamo(IEnumerable<string> tpls, bool keep, Action<bool, string> done) =>
            ZombiesLab.Ask("keep_camo", item: string.Join(",", tpls), amount: keep ? 1 : 0, done: done);
    }
}
