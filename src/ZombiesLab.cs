using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Dr. K's Lab, the client's side (user, 2026-11-26): the upgrade trees and the shop from lab.json (made by
    /// tools/make_lab_data.py; the server checks every cost from its own copy) and this profile's state from the server
    /// (POST /kzm/lab: KennerzLabService). The Lab page (ZombiesLabPage) draws them; matches ask Active(...) for what
    /// the player has bought and switched on.
    /// Replies come back on a worker thread: they're handed to the main thread through <see cref="Pump"/>.
    /// </summary>
    internal static class ZombiesLab
    {
        public class Node
        {
            public string Id, Kind, Group, Icon, Name, Desc;
            public int Cost, Level;
            public float X, Y;
            public bool Capstone;
            /// <summary>A toggle that's on until it's switched off (the server keeps only which ones were switched).</summary>
            public bool StartsOn;
            public List<string> Requires = new List<string>();
            public Tree Tree;
        }

        public class Tree
        {
            public string Id, Name, Machine;
            public bool Perk;
            public List<Node> Nodes = new List<Node>();
        }

        public class ShopItem
        {
            public string Id, Kind, Tpl, Icon, Perk, Name, Desc;
            public int Amount, Cost, Limit, Period;
        }

        public class Stock
        {
            public int Left;
            public long Next;
            public float At;
        }

        public static readonly List<Tree> Trees = new List<Tree>();
        public static readonly List<ShopItem> Shop = new List<ShopItem>();
        private static bool _loaded;

        // This profile's state (from the server)
        public static long? Points { get; private set; }
        public static long Spent { get; private set; }
        private static HashSet<string> _unlocked = new HashSet<string>();
        private static Dictionary<string, string> _choices = new Dictionary<string, string>();
        private static HashSet<string> _toggles = new HashSet<string>();
        private static Dictionary<string, Stock> _stock = new Dictionary<string, Stock>();
        /// <summary>Goes up every time a new state arrives (the page redraws on a change).</summary>
        public static int Version { get; private set; }
        public static bool Busy { get; private set; }
        /// <summary>Dr. K points the last reply paid out (a mastery claim).</summary>
        public static int LastPaid { get; private set; }

        private static readonly ConcurrentQueue<Action> Main = new ConcurrentQueue<Action>();

        public static void Load()
        {
            if (_loaded)
                return;
            _loaded = true;
            string file = Path.Combine(ZombiesPlugin.Dir, "lab.json");
            try
            {
                JObject doc = JObject.Parse(File.ReadAllText(file));
                foreach (JObject t in doc["trees"].Cast<JObject>())
                {
                    var tree = new Tree { Id = (string)t["id"], Name = (string)t["name"], Machine = (string)t["machine"], Perk = (bool?)t["perk"] ?? false };
                    foreach (JObject n in t["nodes"].Cast<JObject>())
                        tree.Nodes.Add(new Node
                        {
                            Id = (string)n["id"], Kind = (string)n["kind"], Group = (string)n["group"], Icon = (string)n["icon"],
                            Name = (string)n["name"], Desc = (string)n["desc"], Cost = (int?)n["cost"] ?? 0, Level = (int?)n["level"] ?? 0,
                            X = (float?)n["x"] ?? 0f, Y = (float?)n["y"] ?? 0f, Capstone = (bool?)n["capstone"] ?? false, StartsOn = (bool?)n["on"] ?? false,
                            Requires = n["requires"]?.ToObject<List<string>>() ?? new List<string>(), Tree = tree,
                        });
                    Trees.Add(tree);
                }
                foreach (JObject s in doc["shop"].Cast<JObject>())
                    Shop.Add(new ShopItem
                    {
                        Id = (string)s["id"], Kind = (string)s["kind"], Tpl = (string)s["tpl"], Icon = (string)s["icon"], Perk = (string)s["perk"],
                        Name = (string)s["name"], Desc = (string)s["desc"], Amount = (int?)s["amount"] ?? 0, Cost = (int?)s["cost"] ?? 0,
                        Limit = (int?)s["limit"] ?? 0, Period = (int?)s["period"] ?? 0,
                    });
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: {Trees.Count} upgrade trees ({Trees.Sum(t => t.Nodes.Count)} upgrades), {Shop.Count} shop items");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: {file} not read ({e.Message})");
            }
        }

        public static Tree TreeOf(string id) => Trees.FirstOrDefault(t => t.Id == id);

        // Looked up by id from a table, not a LINQ search: Active() runs for every perk check, many times a frame, and
        // each search made garbage (EFT holds the collector off in a raid, 2026-12-16). Built again if the trees change.
        private static readonly Dictionary<string, Node> NodeIndex = new Dictionary<string, Node>();
        private static int _indexedNodes = -1;

        public static Node NodeOf(string id)
        {
            if (id == null)
                return null;
            int count = 0;
            foreach (Tree t in Trees)
                count += t.Nodes.Count;
            if (count != _indexedNodes)
            {
                NodeIndex.Clear();
                foreach (Tree t in Trees)
                    foreach (Node n in t.Nodes)
                        if (n.Id != null && !NodeIndex.ContainsKey(n.Id))
                            NodeIndex[n.Id] = n;
                _indexedNodes = count;
            }
            return NodeIndex.TryGetValue(id, out Node found) ? found : null;
        }

        // ---------- What the player has ----------

        public static bool Unlocked(string id) => _unlocked.Contains(id);

        /// <summary>A node's requirements are all bought.</summary>
        public static bool Reachable(Node n) => n.Requires.All(_unlocked.Contains);

        /// <summary>A choice node's group has been paid for (any pick).</summary>
        public static bool GroupOwned(Node n) => n.Kind == "choice" && n.Tree.Nodes.Any(o => o.Group == n.Group && _unlocked.Contains(o.Id));

        /// <summary>Owned: a bought node, a pick of a paid group, a toggle that can be used, a pick bought (or free).</summary>
        public static bool Owned(Node n) => n.Kind == "buy" || n.Kind == "buytoggle" ? _unlocked.Contains(n.Id) : n.Kind == "choice" ? GroupOwned(n)
            : n.Kind == "pick" ? n.Cost <= 0 || _unlocked.Contains(n.Id) : n.Kind == "wip" ? false : Reachable(n);

        /// <summary>
        /// In use: a bought node, the picked one of its group, a switched-on toggle (matches read this:
        /// Active("pap_bargain"), Active("pap_origins")...).
        /// </summary>
        public static bool Active(string id)
        {
            Node n = NodeOf(id);
            if (n == null)
                return false;
            if (n.Kind == "buy")
                return _unlocked.Contains(id);
            // Bought once, then switched on or off on the same node (the alternate ammo unlock); on by default (StartsOn)
            if (n.Kind == "buytoggle")
                return _unlocked.Contains(id) && (_toggles.Contains(id) != n.StartsOn);
            if (n.Kind == "choice")
                return _choices.TryGetValue(n.Group ?? "", out string pick) && pick == id;
            if (n.Kind == "pick")
            {
                // The one picked; none picked yet: the free one (Frag)
                if (_choices.TryGetValue(n.Group ?? "", out string picked))
                    return picked == id;
                return n.Cost <= 0;
            }
            if (n.Kind == "wip")
                return false;
            // Comes with its requirements, in use while its switch is on (the alternate ammo types)
            if (n.Kind == "included")
                return Reachable(n) && Active(n.Group);
            return _toggles.Contains(id) != n.StartsOn && Reachable(n);
        }

        public static Stock StockOf(string item) => _stock.TryGetValue(item, out Stock s) ? s : null;

        /// <summary>Seconds until a sold-out item frees up, counted down since the server said it.</summary>
        public static long WaitLeft(Stock s) => s == null ? 0 : Math.Max(0, s.Next - (long)(Time.unscaledTime - s.At));

        // ---------- The server ----------

        /// <summary>Runs replies' follow-ups on the main thread (called every frame by the Lab page and the plugin).</summary>
        public static void Pump()
        {
            while (Main.TryDequeue(out Action a))
            {
                try
                {
                    a();
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: {e.Message}");
                }
            }
        }

        private class Reply
        {
            [JsonProperty("ok")] public bool Ok;
            [JsonProperty("error")] public string Error;
            [JsonProperty("total")] public long Total;
            [JsonProperty("spent")] public long Spent;
            [JsonProperty("unlocked")] public List<string> Unlocked;
            [JsonProperty("choices")] public Dictionary<string, string> Choices;
            [JsonProperty("toggles")] public List<string> Toggles;
            [JsonProperty("shop")] public List<StockJson> Shop;
            [JsonProperty("mastery")] public Dictionary<string, ZombiesMastery.Progress> Mastery;
            [JsonProperty("masteryCamo")] public Dictionary<string, string> MasteryCamo;
            [JsonProperty("levelXp")] public long LevelXp;
            [JsonProperty("prestige")] public int Prestige;
            [JsonProperty("parts")] public Dictionary<string, Dictionary<string, string>> Parts;
            [JsonProperty("ownedParts")] public List<string> OwnedParts;
            [JsonProperty("keepCamo")] public List<string> KeepCamo;
            [JsonProperty("keepParts")] public List<string> KeepParts;
            [JsonProperty("challenges")] public List<ZombiesChallenges.Ch> Challenges;
            [JsonProperty("gunChallenges")] public List<ZombiesChallenges.GunCh> GunChallenges;
            [JsonProperty("paid")] public int Paid;
        }

        private class StockJson
        {
            [JsonProperty("id")] public string Id;
            [JsonProperty("left")] public int Left;
            [JsonProperty("next")] public long Next;
        }

        /// <summary>
        /// Asks the server (op: state, unlock, choose, toggle, buy). <paramref name="done"/> (main thread) gets whether it
        /// worked and the server's reason when it didn't.
        /// </summary>
        public static void Ask(string op, string node = null, string item = null, Action<bool, string> done = null, long amount = 0,
            Dictionary<string, int> basket = null)
        {
            Load();
            Busy = true;
            var body = new Dictionary<string, object> { ["op"] = op, ["node"] = node, ["item"] = item, ["amount"] = amount };
            // The shop's basket (op "basket"): shop item id -> how many
            if (basket != null)
                body["basket"] = basket;
            string json = JsonConvert.SerializeObject(body);
            Task.Run(() =>
            {
                Reply r = null;
                string error = null;
                try
                {
                    r = JsonConvert.DeserializeObject<Reply>(RequestHandler.PostJson("/kzm/lab", json));
                }
                catch (Exception e)
                {
                    error = "Dr. K's Lab can't be reached (is the server up?)";
                    ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: {op} {node ?? item} failed ({e.Message})");
                }
                Main.Enqueue(() =>
                {
                    Busy = false;
                    if (r != null)
                        Apply(r);
                    bool ok = r != null && r.Ok;
                    done?.Invoke(ok, ok ? null : r?.Error ?? error);
                });
            });
        }

        private static void Apply(Reply r)
        {
            Points = r.Total;
            Spent = r.Spent;
            _unlocked = new HashSet<string>(r.Unlocked ?? new List<string>());
            _choices = r.Choices ?? new Dictionary<string, string>();
            _toggles = new HashSet<string>(r.Toggles ?? new List<string>());
            float now = Time.unscaledTime;
            _stock = (r.Shop ?? new List<StockJson>()).ToDictionary(s => s.Id, s => new Stock { Left = s.Left, Next = s.Next, At = now });
            ZombiesXp.SetBalance(r.Total);
            ZombiesMastery.Set(r.Mastery, r.MasteryCamo);
            ZombiesLevel.Set(r.LevelXp, r.Prestige);
            ZombiesAttachments.Set(r.Parts, r.OwnedParts, r.KeepCamo, r.KeepParts);
            ZombiesChallenges.Set(r.Challenges);
            ZombiesChallenges.SetGun(r.GunChallenges);
            LastPaid = r.Paid;
            Version++;
        }
    }
}
