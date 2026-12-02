using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace KennerZombiesServer;

/// <summary>
/// Dr. K's Lab on the server (user, 2026-11-26): where Dr. K points are spent. Upgrade trees (Pack-a-Punch, each perk)
/// and a shop of PMC rewards. Every cost, requirement and limit is checked here against lab.json (beside this DLL,
/// made by tools/make_lab_data.py), never taken from the client. POST /kzm/lab {op, node, item}:
///   state            the profile's points, unlocks, picks, toggles and the shop's stock
///   unlock  node     a "buy" node: its requirements bought, enough points
///   choose  node     a "choice" node: the first pick of its group costs the node's cost, switching is free
///   toggle  node     a "toggle" node: on / off, once its requirements are bought
///   buy     item     a shop item: PMC XP onto the profile, roubles and items by mail; PMC rewards limited per period
/// Lab data saved with the points (kennerz_points.json).
/// </summary>
[Injectable(InjectionType.Singleton)]
public class KennerzLabService(KennerzPointsService points, ProfileHelper profileHelper, MailSendService mail, ISptLogger<KennerzLabService> logger)
{
    private const string Roubles = "5449016a4bdc2d6f028b456f";
    private const string Therapist = "54cb57776803fa99248b456e";

    public class Node
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("kind")] public string Kind { get; set; } = "buy";
        [JsonPropertyName("group")] public string? Group { get; set; }
        [JsonPropertyName("cost")] public int Cost { get; set; }
        [JsonPropertyName("requires")] public List<string>? Requires { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        // The zombies player level it needs (0: none)
        [JsonPropertyName("level")] public int Level { get; set; }
    }

    public class Tree
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("nodes")] public List<Node> Nodes { get; set; } = new();
    }

    public class ShopItem
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
        [JsonPropertyName("tpl")] public string? Tpl { get; set; }
        [JsonPropertyName("amount")] public int Amount { get; set; }
        [JsonPropertyName("cost")] public int Cost { get; set; }
        [JsonPropertyName("limit")] public int Limit { get; set; }
        [JsonPropertyName("period")] public int Period { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
    }

    public class LabData
    {
        [JsonPropertyName("trees")] public List<Tree> Trees { get; set; } = new();
        [JsonPropertyName("shop")] public List<ShopItem> Shop { get; set; } = new();
    }

    public class Stock
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        // Buys left this period (-1: no limit) and seconds until the next one frees up (0: none waiting)
        [JsonPropertyName("left")] public int Left { get; set; }
        [JsonPropertyName("next")] public long Next { get; set; }
    }

    public class Reply
    {
        [JsonPropertyName("ok")] public bool Ok { get; set; } = true;
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("total")] public long Total { get; set; }
        [JsonPropertyName("spent")] public long Spent { get; set; }
        [JsonPropertyName("unlocked")] public List<string> Unlocked { get; set; } = new();
        [JsonPropertyName("choices")] public Dictionary<string, string> Choices { get; set; } = new();
        [JsonPropertyName("toggles")] public List<string> Toggles { get; set; } = new();
        [JsonPropertyName("shop")] public List<Stock> Shop { get; set; } = new();
        [JsonPropertyName("mastery")] public Dictionary<string, MasteryRules.Gun> Mastery { get; set; } = new();
        [JsonPropertyName("masteryCamo")] public Dictionary<string, string> MasteryCamo { get; set; } = new();
        [JsonPropertyName("levelXp")] public long LevelXp { get; set; }
        [JsonPropertyName("prestige")] public int Prestige { get; set; }
        [JsonPropertyName("parts")] public Dictionary<string, Dictionary<string, string>> Parts { get; set; } = new();
        [JsonPropertyName("ownedParts")] public List<string> OwnedParts { get; set; } = new();
        [JsonPropertyName("keepCamo")] public List<string> KeepCamo { get; set; } = new();
        [JsonPropertyName("keepParts")] public List<string> KeepParts { get; set; } = new();
        [JsonPropertyName("challenges")] public List<ChallengeRules.State> Challenges { get; set; } = new();
        [JsonPropertyName("gunChallenges")] public List<ChallengeRules.GunState> GunChallenges { get; set; } = new();
        // Points a claim just paid
        [JsonPropertyName("paid")] public int Paid { get; set; }
    }

    private LabData? _data;

    private LabData Data
    {
        get
        {
            if (_data != null)
                return _data;
            string file = Path.Combine(Path.GetDirectoryName(typeof(KennerzLabService).Assembly.Location) ?? ".", "lab.json");
            try
            {
                _data = JsonSerializer.Deserialize<LabData>(File.ReadAllText(file)) ?? new LabData();
                logger.Info($"[Zombies] Dr. K's Lab: {_data.Trees.Sum(t => t.Nodes.Count)} upgrades, {_data.Shop.Count} shop items");
            }
            catch (Exception e)
            {
                logger.Error($"[Zombies] Dr. K's Lab: {file} not read ({e.Message}): the Lab sells nothing");
                _data = new LabData();
            }
            return _data;
        }
    }

    private Node? FindNode(string? id) => id == null ? null : Data.Trees.SelectMany(t => t.Nodes).FirstOrDefault(n => n.Id == id);

    public Reply Handle(MongoId sessionId, LabRequest req)
    {
        string pid = sessionId.ToString();
        // A shop reward is handed over outside the lock (mail / profile), once the points are taken
        ShopItem? deliver = null;
        List<(ShopItem item, int count)>? basket = null;
        Reply reply = points.WithAccount(pid, acc =>
        {
            string? error = null;
            bool save = false;
            int paid = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            switch (req.Op)
            {
                case "unlock":
                    error = Unlock(acc, FindNode(req.Node), ref save);
                    break;
                case "choose":
                    error = Choose(acc, FindNode(req.Node), ref save);
                    break;
                case "toggle":
                    error = Toggle(acc, FindNode(req.Node), ref save);
                    break;
                case "buy":
                    error = Buy(acc, Data.Shop.FirstOrDefault(s => s.Id == req.Item), now, ref save, out deliver);
                    break;
                // The shop's basket (user, 2026-12-02): everything in it or nothing, paid at once
                case "basket":
                    error = BuyBasket(acc, req.Basket, now, ref save, out basket);
                    break;
                // Weapon mastery: a gun's levels paid out (item = its template)
                case "claim":
                    error = req.Item == "*" ? MasteryRules.ClaimAll(acc, out paid) : MasteryRules.Claim(acc, req.Item, out paid);
                    if (error == null)
                    {
                        save = true;
                        logger.Info($"[Zombies] Weapon mastery: {paid:N0} Dr. K points claimed for {req.Item} ({acc.Total:N0} now)");
                    }
                    break;
                // Into the next prestige (at level 25)
                case "prestige":
                    error = LevelRules.Prestige(acc);
                    if (error == null)
                    {
                        save = true;
                        logger.Info($"[Zombies] Player level: prestige {acc.Prestige} reached");
                    }
                    break;
                // The dev cheat menu's (F6/F7, dev builds only): player XP, level and prestige, mastery XP, points
                // Attachments (PartRules): optics only, a sight with its mount put on (or bought and put on)
                case "optic":
                    error = PartRules.SetOptic(acc, req.Node, out paid);
                    save = error == null;
                    break;
                case "part":
                    error = "Only optics can be changed: pick one from the list.";
                    break;
                // A gun's camo kept when Pack-a-Punched (item = templates, amount 1 keep / 0 not)
                case "keep_camo":
                    foreach (string tpl in (req.Item ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        if (req.Amount != 0)
                            acc.KeepCamo.Add(tpl);
                        else
                            acc.KeepCamo.Remove(tpl);
                    save = true;
                    break;
                // A gun's own attachments kept over Pack-a-Punch's build (item = templates, amount 1 keep / 0 not)
                case "keep_parts":
                    foreach (string tpl in (req.Item ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        if (req.Amount != 0)
                            acc.KeepParts.Add(tpl);
                        else
                            acc.KeepParts.Remove(tpl);
                    save = true;
                    break;
                case "dev_xp":
                    acc.LevelXp = Math.Clamp(acc.LevelXp + req.Amount, 0, LevelRules.ToMax(acc.Prestige));
                    save = true;
                    break;
                case "dev_level":
                    acc.Prestige = Math.Clamp((int)(req.Amount / 1000), 0, LevelRules.MaxPrestige);
                    acc.LevelXp = 0;
                    for (int l = 1; l < Math.Clamp((int)(req.Amount % 1000), 1, LevelRules.MaxLevelFor(acc.Prestige)); l++)
                        acc.LevelXp += LevelRules.Step(l);
                    save = true;
                    break;
                case "dev_mastery":
                    foreach (string tpl in req.Item == "*" ? acc.Mastery.Keys.Concat(req.Node?.Split(',') ?? new string[0]).Distinct().ToList() : new List<string> { req.Item ?? "" })
                    {
                        if (string.IsNullOrEmpty(tpl))
                            continue;
                        if (!acc.Mastery.TryGetValue(tpl, out MasteryRules.Gun? g))
                            acc.Mastery[tpl] = g = new MasteryRules.Gun();
                        g.Xp = (int)Math.Max(0, g.Xp + req.Amount);
                    }
                    save = true;
                    break;
                // Dev: every gun challenge of these guns done (item = a template or "*" with node = templates): their kills
                // and headshots up to the hardest goals (Storm comes with them)
                case "dev_gun_challenges":
                    foreach (string tpl in req.Item == "*" ? (req.Node?.Split(',') ?? new string[0]).ToList() : new List<string> { req.Item ?? "" })
                    {
                        if (string.IsNullOrEmpty(tpl))
                            continue;
                        if (!acc.Mastery.TryGetValue(tpl, out MasteryRules.Gun? g))
                            acc.Mastery[tpl] = g = new MasteryRules.Gun();
                        g.Kills = (int)Math.Max(g.Kills, ChallengeRules.Gun.Where(d => d.Stat == "kills").Max(d => d.Goal));
                        g.Heads = (int)Math.Max(g.Heads, ChallengeRules.Gun.Where(d => d.Stat == "heads").Max(d => d.Goal));
                    }
                    save = true;
                    break;
                case "dev_mastery_reset":
                    acc.Mastery.Clear();
                    acc.MasteryCamo.Clear();
                    save = true;
                    break;
                // Dev: item = a challenge id, "*" for every one, "reset" for none
                case "dev_challenge":
                    ChallengeRules.Dev(acc, req.Item);
                    save = true;
                    break;
                case "dev_points":
                    acc.Total = Math.Max(0, acc.Total + req.Amount);
                    save = true;
                    break;
                // A gun's camo picked (item = its template, node = the camo id or "" for none)
                // Several guns at once (item = their templates, comma separated: the Customise window's shift-click):
                // each gets it where it's unlocked; an error only when none could
                case "camo":
                {
                    string[] tpls = (req.Item ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                    int done = 0;
                    string? last = null;
                    foreach (string tpl in tpls)
                    {
                        last = MasteryRules.PickCamo(acc, tpl, req.Node);
                        if (last == null)
                            done++;
                    }
                    error = done > 0 ? null : last ?? "No gun given.";
                    paid = done;
                    save = done > 0;
                    break;
                }
            }
            KennerzPointsService.Cap(acc);
            Reply state = State(acc, now, error);
            state.Paid = paid;
            return (state, save);
        });
        if (deliver != null)
            Deliver(sessionId, deliver);
        if (basket != null)
            DeliverBasket(sessionId, basket);
        return reply;
    }

    private static bool Has(KennerzPointsService.Account acc, Node n) => (n.Requires ?? new List<string>()).All(acc.Unlocked.Contains);

    // The zombies player level a node needs, if it isn't reached
    private static string? LevelGate(KennerzPointsService.Account acc, Node n) =>
        n.Level > 0 && LevelRules.GateLevel(acc) < n.Level ? $"Reach zombies level {n.Level} first." : null;

    private static string? Spend(KennerzPointsService.Account acc, int cost)
    {
        if (acc.Total < cost)
            return $"Not enough Dr. K points: {cost:N0} needed, you have {acc.Total:N0}.";
        acc.Total -= cost;
        acc.Spent += cost;
        return null;
    }

    private string? Unlock(KennerzPointsService.Account acc, Node? n, ref bool save)
    {
        // A "pick" (Utility's lethal) is bought on its own too; its use is picked after (Choose). A "buytoggle" (the
        // alternate ammo unlock) is bought here, then switched on or off with Toggle on the same node.
        if (n == null || (n.Kind != "buy" && n.Kind != "pick" && n.Kind != "buytoggle"))
            return "That can't be unlocked.";
        if (acc.Unlocked.Contains(n.Id))
            return "Already unlocked.";
        if (!Has(acc, n))
            return "Unlock the one before it first.";
        if (LevelGate(acc, n) is string gate)
            return gate;
        string? error = Spend(acc, n.Cost);
        if (error != null)
            return error;
        acc.Unlocked.Add(n.Id);
        save = true;
        logger.Info($"[Zombies] Dr. K's Lab: {n.Name} unlocked for {n.Cost:N0} points ({acc.Total:N0} left)");
        return null;
    }

    // A choice group: owned once any of its nodes is (the first pick pays); the pick is the active one
    private string? Choose(KennerzPointsService.Account acc, Node? n, ref bool save)
    {
        if (n == null || (n.Kind != "choice" && n.Kind != "pick") || string.IsNullOrEmpty(n.Group))
            return "That can't be picked.";
        if (!Has(acc, n))
            return "Unlock the one before it first.";
        if (LevelGate(acc, n) is string gate)
            return gate;
        // A pick: only one owned (free from the start, or bought with unlock)
        if (n.Kind == "pick")
        {
            if (n.Cost > 0 && !acc.Unlocked.Contains(n.Id))
                return "Unlock it first.";
            acc.Choices[n.Group] = n.Id;
            save = true;
            return null;
        }
        bool owned = Data.Trees.SelectMany(t => t.Nodes).Any(o => o.Group == n.Group && acc.Unlocked.Contains(o.Id));
        if (!owned)
        {
            string? error = Spend(acc, n.Cost);
            if (error != null)
                return error;
            acc.Unlocked.Add(n.Id);
            logger.Info($"[Zombies] Dr. K's Lab: {n.Name} unlocked for {n.Cost:N0} points ({acc.Total:N0} left)");
        }
        acc.Choices[n.Group] = n.Id;
        save = true;
        return null;
    }

    private static string? Toggle(KennerzPointsService.Account acc, Node? n, ref bool save)
    {
        if (n == null || (n.Kind != "toggle" && n.Kind != "buytoggle"))
            return "That can't be switched.";
        // A buy-and-toggle node must be bought before it can be switched
        if (n.Kind == "buytoggle" && !acc.Unlocked.Contains(n.Id))
            return "Unlock it first.";
        if (!Has(acc, n))
            return "Unlock the one before it first.";
        if (LevelGate(acc, n) is string gate)
            return gate;
        if (!acc.Toggles.Remove(n.Id))
            acc.Toggles.Add(n.Id);
        save = true;
        return null;
    }

    private string? Buy(KennerzPointsService.Account acc, ShopItem? s, long now, ref bool save, out ShopItem? deliver)
    {
        deliver = null;
        if (s == null)
            return "That isn't for sale.";
        Stock stock = StockOf(acc, s, now);
        if (stock.Left == 0)
            return $"Sold out for now: back in {Wait(stock.Next)}.";
        string? error = Spend(acc, s.Cost);
        if (error != null)
            return error;
        if (!acc.Buys.TryGetValue(s.Id, out List<long>? times))
            acc.Buys[s.Id] = times = new List<long>();
        times.Add(now);
        // Only what the limit needs is kept
        times.RemoveAll(t => s.Period <= 0 || now - t > s.Period * 60L);
        save = true;
        deliver = s;
        logger.Info($"[Zombies] Dr. K's Lab shop: {s.Name} for {s.Cost:N0} points ({acc.Total:N0} left)");
        return null;
    }

    /// <summary>
    /// The basket (shop item id -> how many): every line checked against its stock and the whole cost against the points
    /// first, so it's all bought or none of it.
    /// </summary>
    private string? BuyBasket(KennerzPointsService.Account acc, Dictionary<string, int>? wanted, long now, ref bool save,
        out List<(ShopItem item, int count)>? deliver)
    {
        deliver = null;
        var lines = new List<(ShopItem item, int count)>();
        long cost = 0;
        foreach (var (id, count) in wanted ?? new Dictionary<string, int>())
        {
            if (count <= 0)
                continue;
            ShopItem? s = Data.Shop.FirstOrDefault(x => x.Id == id);
            if (s == null)
                return "Something in the basket isn't for sale any more.";
            Stock stock = StockOf(acc, s, now);
            if (stock.Left >= 0 && count > stock.Left)
                return stock.Left == 0 ? $"{s.Name} is sold out: back in {Wait(stock.Next)}." : $"Only {stock.Left} x {s.Name} left for now.";
            lines.Add((s, count));
            cost += (long)s.Cost * count;
        }
        if (lines.Count == 0)
            return "The basket is empty.";
        if (acc.Total < cost)
            return $"Not enough Dr. K points: {cost:N0} needed, you have {acc.Total:N0}.";
        acc.Total -= cost;
        acc.Spent += cost;
        foreach (var (s, count) in lines)
        {
            if (!acc.Buys.TryGetValue(s.Id, out List<long>? times))
                acc.Buys[s.Id] = times = new List<long>();
            times.AddRange(Enumerable.Repeat(now, count));
            times.RemoveAll(t => s.Period <= 0 || now - t > s.Period * 60L);
        }
        save = true;
        deliver = lines;
        logger.Info($"[Zombies] Dr. K's Lab shop: basket of {string.Join(", ", lines.Select(l => $"{l.count} x {l.item.Name}"))} for {cost:N0} points ({acc.Total:N0} left)");
        return null;
    }

    // The basket's XP onto the profile at once, and everything else in one message from Therapist
    private void DeliverBasket(MongoId sessionId, List<(ShopItem item, int count)> lines)
    {
        try
        {
            long xp = lines.Where(l => l.item.Kind == "xp").Sum(l => (long)l.item.Amount * l.count);
            if (xp > 0)
            {
                profileHelper.AddExperienceToPmc(sessionId, (int)Math.Min(int.MaxValue, xp));
                logger.Info($"[Zombies] Dr. K's Lab: {xp:N0} PMC XP added");
            }
            var items = new List<Item>();
            foreach (var (s, count) in lines)
                for (int i = 0; i < count; i++)
                {
                    if (s.Kind == "roubles")
                        items.Add(new Item { Id = new MongoId(), Template = new MongoId(Roubles), Upd = new Upd { StackObjectsCount = s.Amount } });
                    else if (s.Kind == "item" && !string.IsNullOrEmpty(s.Tpl))
                        for (int k = 0; k < Math.Max(1, s.Amount); k++)
                            items.Add(new Item { Id = new MongoId(), Template = new MongoId(s.Tpl), Upd = new Upd { StackObjectsCount = 1 } });
                }
            if (items.Count > 0)
                mail.SendDirectNpcMessageToPlayer(sessionId, Therapist, MessageType.MessageWithItems,
                    "A strange shipment came in today with your name on it, young man.", items, 604_800, null, null);
        }
        catch (Exception e)
        {
            logger.Error($"[Zombies] Dr. K's Lab: the basket wasn't delivered ({e.Message})");
        }
    }

    private static string Wait(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}h {seconds % 3600 / 60}m" : seconds >= 60 ? $"{seconds / 60}m" : $"{seconds}s";

    private static Stock StockOf(KennerzPointsService.Account acc, ShopItem s, long now)
    {
        if (s.Limit <= 0 || s.Period <= 0)
            return new Stock { Id = s.Id, Left = -1 };
        List<long> recent = acc.Buys.TryGetValue(s.Id, out List<long>? times)
            ? times.Where(t => now - t < s.Period * 60L).OrderBy(t => t).ToList() : new List<long>();
        int left = Math.Max(0, s.Limit - recent.Count);
        long next = recent.Count > 0 ? Math.Max(0, recent[0] + s.Period * 60L - now) : 0;
        return new Stock { Id = s.Id, Left = left, Next = next };
    }

    private Reply State(KennerzPointsService.Account acc, long now, string? error) => new()
    {
        Ok = error == null,
        Error = error,
        Total = acc.Total,
        Spent = acc.Spent,
        Unlocked = acc.Unlocked.ToList(),
        Choices = new Dictionary<string, string>(acc.Choices),
        Toggles = acc.Toggles.ToList(),
        Shop = Data.Shop.Select(s => StockOf(acc, s, now)).ToList(),
        Mastery = new Dictionary<string, MasteryRules.Gun>(acc.Mastery),
        MasteryCamo = new Dictionary<string, string>(acc.MasteryCamo),
        LevelXp = acc.LevelXp,
        Prestige = acc.Prestige,
        Parts = acc.Parts.ToDictionary(p => p.Key, p => PartRules.Valid(p.Key, p.Value)),
        OwnedParts = acc.OwnedParts.ToList(),
        KeepCamo = acc.KeepCamo.ToList(),
        KeepParts = acc.KeepParts.ToList(),
        Challenges = ChallengeRules.StateOf(acc),
        GunChallenges = ChallengeRules.GunList(),
    };

    // PMC XP straight onto the profile; roubles and items by mail (Therapist brings them: she sells the perk bottles)
    private void Deliver(MongoId sessionId, ShopItem s)
    {
        try
        {
            switch (s.Kind)
            {
                case "xp":
                    profileHelper.AddExperienceToPmc(sessionId, s.Amount);
                    logger.Info($"[Zombies] Dr. K's Lab: {s.Amount:N0} PMC XP added");
                    break;
                case "roubles":
                    mail.SendDirectNpcMessageToPlayer(sessionId, Therapist, MessageType.MessageWithItems,
                        "A strange shipment came in today with your name on it, young man.",
                        [new Item { Id = new MongoId(), Template = new MongoId(Roubles), Upd = new Upd { StackObjectsCount = s.Amount } }], 604_800, null, null);
                    break;
                case "item" when !string.IsNullOrEmpty(s.Tpl):
                    mail.SendDirectNpcMessageToPlayer(sessionId, Therapist, MessageType.MessageWithItems,
                        "A strange shipment came in today with your name on it, young man.",
                        Enumerable.Range(0, Math.Max(1, s.Amount)).Select(_ => new Item { Id = new MongoId(), Template = new MongoId(s.Tpl), Upd = new Upd { StackObjectsCount = 1 } }).ToList(),
                        604_800, null, null);
                    break;
            }
        }
        catch (Exception e)
        {
            logger.Error($"[Zombies] Dr. K's Lab: {s.Name} not delivered ({e.Message})");
        }
    }
}

public record LabRequest : IRequestData
{
    [JsonPropertyName("op")] public string Op { get; set; } = "state";
    [JsonPropertyName("node")] public string? Node { get; set; }
    [JsonPropertyName("item")] public string? Item { get; set; }
    // An amount (the dev cheats)
    [JsonPropertyName("amount")] public long Amount { get; set; }
    // The shop's basket: shop item id -> how many (op "basket")
    [JsonPropertyName("basket")] public Dictionary<string, int>? Basket { get; set; }
}

[Injectable(TypePriority = OnLoadOrder.Routers)]
public class KennerzLabRouter(JsonUtil jsonUtil, KennerzLabService lab, HttpResponseUtil httpResponseUtil) : StaticRouter(jsonUtil, [
    new RouteAction<LabRequest>(
        "/kzm/lab",
        (url, info, sessionId, output, cancellationToken) =>
            ValueTask.FromResult(httpResponseUtil.NoBody(lab.Handle(sessionId, info)))
    ),
]) { }
