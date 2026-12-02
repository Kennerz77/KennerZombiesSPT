using System.Text.Json;
using System.Text.Json.Serialization;

namespace KennerZombiesServer;

/// <summary>
/// Challenges (user, 2026-11-26): lifetime goals that each unlock a camo for every gun (not wonder weapons). The client
/// counts what it did each match and sends the counts with the match (POST /kzm/points "ch"); a stat whose name starts
/// with "best_" keeps the best single match, any other adds up. Easy ones give plain camos, hard ones nicer ones, and
/// completing all the others gives Section 9 (animated). The camo ids ("ch_...") match the client's ZombiesMastery.Camos.
/// </summary>
public static class ChallengeRules
{
    public record Def(string Id, string Name, string Desc, string Stat, long Goal, string Camo, string CamoName, int Tier);

    // Tier: 0 easy, 1 medium, 2 hard, 3 the last one
    public static readonly List<Def> All = new()
    {
        new("slayer", "Zombie Slayer", "Kill 1,000 zombies.", "kills", 1000, "ch_integer", "Integer", 0),
        new("sidearm", "Sidearm", "Kill 500 zombies with pistols.", "k_pistol", 500, "ch_bliss", "Bliss", 0),
        new("boomstick", "Boomstick", "Kill 500 zombies with shotguns.", "k_shotgun", 500, "ch_burnt", "Burnt", 0),
        new("hose", "Bullet Hose", "Kill 1,000 zombies with SMGs.", "k_smg", 1000, "ch_violet", "Violet", 0),
        new("rifleman", "Rifleman", "Kill 1,000 zombies with assault rifles.", "k_ar", 1000, "ch_sunshine", "Sunshine", 0),
        new("demolition", "Demolition", "Kill 250 zombies with explosives.", "explosive", 250, "ch_heat", "Heat", 0),
        new("carpenter", "Carpenter", "Rebuild 500 barrier boards.", "boards", 500, "ch_inferno", "Inferno", 0),
        new("thirsty", "Thirsty", "Buy 100 perks.", "perks", 100, "ch_lavalamp", "Lavalamp", 0),

        new("headhunter", "Headhunter", "Get 500 headshot kills.", "heads", 500, "ch_ardent", "Ardent", 1),
        new("boxaddict", "Box Addict", "Spin the mystery box 100 times.", "box", 100, "ch_chameleon", "Chameleon", 1),
        new("medic", "Medic", "Revive teammates 50 times.", "revives", 50, "ch_mummy", "Mummy", 1),
        new("upgraded", "Upgraded", "Pack-a-Punch 25 guns.", "pap", 25, "ch_etching", "Etching", 1),
        new("handson", "Hands On", "Get 100 melee kills.", "melee", 100, "ch_artofwar", "Art of War", 1),
        new("bigspender", "Big Spender", "Spend 100,000 points.", "spent", 100_000, "ch_patricks", "Patricks", 1),
        new("spidersweb", "Spider's Web", "Freeze 500 zombies in Widow's Wine webs.", "webs", 500, "ch_ice", "Ice", 1),
        // Power-ups and perks (user, 2026-11-28: "some cool new challenges some relating to like power ups or perks ...
        // make the nicer skins harder to get"): the relief camos medium, the glass ones hard
        // Insta-Gib and Monkey Business swapped camos (user, 2026-11-28)
        new("instagib", "Insta-Gib", "Kill 1,000 zombies during Insta-Kill.", "insta_kills", 1000, "ch_ghost", "Ghost", 1),
        new("nuked", "Nuked", "Pick up 40 Nukes.", "nukes", 40, "ch_dragon", "Dragon", 1),
        // Future (BO3's Nuketown camo) in Barnacle's place (user, 2026-11-28)
        new("maxout", "Max Out", "Pick up 100 Max Ammos.", "maxammo", 100, "ch_future", "Future", 1),
        new("firesale", "Fire Sale Frenzy", "Spin the mystery box 25 times during Fire Sales.", "firesale_spins", 25, "ch_ocean", "Ocean", 1),
        // Kills by the Monkey Bomb itself now (user, 2026-11-28: "should just be kills with monkey bomb"; was any kill while one
        // was out). Its own stat, so kills counted the old way don't carry over; a blast kills a few at most, so fewer
        new("monkeybiz", "Monkey Business", "Kill 150 zombies with Monkey Bombs.", "monkey_bomb_kills", 150, "ch_bone", "Bone", 1),
        // The fabric camos (user, 2026-11-28: "halloween bride is cool, spandex if it can be sparkly, geist_cloth";
        // tools/make_fabric_camos.py), on stats already counted
        new("skulls", "Skull Collector", "Get 2,000 headshot kills.", "heads", 2000, "ch_geist", "Geist", 1),
        new("workout", "Workout", "Kill 400 zombies in one match.", "best_kills", 400, "ch_spandex", "Spandex", 1),

        new("survivor", "Survivor", "Reach round 50.", "best_round", 50, "ch_lightning", "Lightning", 2),
        new("untouchable", "Untouchable", "Reach round 30 without going down.", "best_round_nodown", 30, "ch_marble", "White Marble", 2),
        new("escapeartist", "Escape Artist", "Escape by the exfil 10 times.", "exfils", 10, "ch_pearl", "Pearl", 2),
        new("getaway", "Quick Getaway", "Escape by the exfil within 40 minutes of the match starting.", "fast_exfil", 1, "ch_papjungle", "Vines", 2),
        new("wonderstruck", "Wonder Struck", "Kill 5,000 zombies with wonder weapons.", "wonder", 5000, "ch_solar", "Solar", 2),
        new("powerhungry", "Power Hungry", "Pick up 250 power-ups.", "powerups", 250, "ch_biolum", "Biolum", 2),
        new("doubledown", "Double Down", "Earn 50,000 points during Double Points.", "double_points", 50_000, "ch_virus", "Virus", 2),
        new("fullhouse", "Full House", "Hold four perks at once in 25 matches.", "full_house", 25, "ch_115", "115", 2),
        // Diamond (user, 2026-11-28: "bling diamond camo ... faceted too and crystaline and reflective"): a cut stone, its
        // facets each catching the light (tools/make_diamond_camo.py); the big spender's camo, hard
        new("highroller", "High Roller", "Spend 500,000 points.", "spent", 500_000, "ch_diamond", "Diamond", 2),
        new("tilldeath", "Till Death", "Kill 10,000 zombies.", "kills", 10_000, "ch_bride", "Bride", 2),

        new("finest", "Dr. K's Finest", "Complete every other challenge.", "all", 0, "ch_section9", "Section 9", 3),

        // Weapon mastery (user, 2026-11-28: "for completing gun camo challenges for every base gun per category should be a
        // different colour dr ks prototype ... a camo for completing all camo challenges for all base guns ... dr ks
        // prototype but rainbow or colour changing with bullet rainbow affects and tracers"): Gun Champion (every gun
        // challenge of that gun) on every base gun of a class, then on every base gun. "class:<class>" / "class:all" are
        // worked out from the guns' mastery (BaseGuns), not counted; Dr. K's Finest leaves them out.
        new("m_pistol", "Pistol Master", "Get Gun Champion on every pistol.", "class:pistol", 0, "ch_proto_pistol", "Prototype Gold", 4),
        new("m_smg", "SMG Master", "Get Gun Champion on every SMG.", "class:smg", 0, "ch_proto_smg", "Prototype Green", 4),
        new("m_ar", "Rifle Master", "Get Gun Champion on every assault rifle.", "class:ar", 0, "ch_proto_ar", "Prototype Blue", 4),
        new("m_shotgun", "Shotgun Master", "Get Gun Champion on every shotgun.", "class:shotgun", 0, "ch_proto_shotgun", "Prototype Orange", 4),
        new("m_lmg", "LMG Master", "Get Gun Champion on every LMG.", "class:lmg", 0, "ch_proto_lmg", "Prototype Cyan", 4),
        new("m_sniper", "Marksman Master", "Get Gun Champion on every sniper and marksman rifle.", "class:sniper", 0, "ch_proto_sniper", "Prototype Silver", 4),
        new("m_launcher", "Launcher Master", "Get Gun Champion on every launcher.", "class:launcher", 0, "ch_proto_launcher", "Prototype Crimson", 4),
        new("m_all", "Dr. K's Masterpiece", "Get Gun Champion on every base gun.", "class:all", 0, "ch_prism", "Prism", 4),
    };

    private static bool IsClass(string stat) => stat.StartsWith("class:");

    private static long GoalOf(Def d) =>
        d.Stat == "all" ? All.Count(x => x.Stat != "all" && !IsClass(x.Stat)) : IsClass(d.Stat) ? ClassGuns(d.Stat).Count() : d.Goal;

    // ---------- The base guns (box_builds.json beside this DLL, as the client's list): mastery key -> class ----------

    private static Dictionary<string, string>? _baseGuns;

    /// <summary>Every base gun (not the wonder weapons) by its mastery key (the M16: "&lt;tpl&gt;~m16"), with its class.</summary>
    public static Dictionary<string, string> BaseGuns => _baseGuns ??= LoadBaseGuns();

    private static Dictionary<string, string> LoadBaseGuns()
    {
        var guns = new Dictionary<string, string>();
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(typeof(ChallengeRules).Assembly.Location) ?? ".", "box_builds.json");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (JsonElement g in doc.RootElement.EnumerateArray())
            {
                string? id = g.TryGetProperty("id", out JsonElement i) ? i.GetString() : null;
                string? cls = g.TryGetProperty("class", out JsonElement c) ? c.GetString() : null;
                string? tpl = g.TryGetProperty("base", out JsonElement b) && b.TryGetProperty("tpl", out JsonElement t) ? t.GetString() : null;
                if (string.IsNullOrEmpty(tpl) || string.IsNullOrEmpty(cls) || cls == "wonder")
                    continue;
                string key = id == "m16" ? tpl + "~m16" : tpl;
                guns.TryAdd(key, cls);
            }
        }
        catch (Exception)
        {
            // No list: the mastery challenges stay out of reach (never done with nothing to count)
        }
        return guns;
    }

    private static IEnumerable<string> ClassGuns(string stat)
    {
        string cls = stat.Substring("class:".Length);
        return BaseGuns.Where(g => cls == "all" || g.Value == cls).Select(g => g.Key);
    }

    private static long ClassProgress(KennerzPointsService.Account acc, string stat)
    {
        GunDef? champion = Gun.FirstOrDefault(d => d.Stat == "all");
        return champion == null ? 0 : ClassGuns(stat).Count(key => GunProgress(acc, key, champion) >= GunGoal(champion, key));
    }

    // ---------- Gun challenges (user, 2026-11-26: "challenges per gun like get x kills with x gun get x headshots ...
    // they unlock and are only usable per gun"): the same nine for every gun (not wonder weapons), counted from weapon
    // mastery's kills and headshots with that gun, each unlocking BO3's own gun camos for that gun only ----------

    public record GunDef(string Id, string Name, string Stat, long Goal, string Camo, string CamoName);

    public static readonly List<GunDef> Gun = new()
    {
        // About 40% fewer than before (user, 2026-11-28: "reduce zombie kills required in gun challenges by a fair bit")
        new("g_jungle", "Marksman I", "kills", 45, "gc_jungle", "Jungle"),
        new("g_huntsman", "Headhunter I", "heads", 25, "gc_huntsman", "Huntsman"),
        new("g_flectarn", "Marksman II", "kills", 120, "gc_flectarn", "Flectarn"),
        new("g_contagious", "Headhunter II", "heads", 60, "gc_contagious", "Contagious"),
        new("g_woodlums", "Marksman III", "kills", 240, "gc_woodlums", "Woodlums"),
        new("g_wmd", "Headhunter III", "heads", 120, "gc_wmd", "WMD"),
        new("g_fear", "Marksman IV", "kills", 450, "gc_fear", "Fear"),
        new("g_mindful", "Headhunter IV", "heads", 225, "gc_mindful", "Mindful"),
        new("g_dante", "Gun Master", "kills", 750, "gc_dante", "Dante"),
        // Every other challenge of this gun: Storm (user, 2026-11-28: "storm should be for completing all challenges of a
        // single gun each gun")
        new("g_storm", "Gun Champion", "all", 0, "gc_storm", "Storm"),
    };

    // Guns with no headshot challenges: the War Machine, a grenade launcher (user, 2026-11-28). Same list on the client
    // (ZombiesChallenges.NoHeadshots)
    private static readonly HashSet<string> NoHeadshots = new() { "6275303a9f372d6ea97f9ec7" };

    /// <summary>Whether a gun has this challenge (the War Machine: no headshot ones).</summary>
    public static bool GunApplies(string? tpl, GunDef d) => !(d.Stat == "heads" && tpl != null && NoHeadshots.Contains(tpl));

    /// <summary>A gun challenge's goal: its count, or for "all" how many other gun challenges there are (that gun has).</summary>
    public static long GunGoal(GunDef d, string? tpl = null) =>
        d.Stat == "all" ? Gun.Count(x => x.Stat != "all" && GunApplies(tpl, x)) : d.Goal;

    public static long GunProgress(KennerzPointsService.Account acc, string tpl, GunDef d) =>
        d.Stat == "all" ? Gun.Count(x => x.Stat != "all" && GunApplies(tpl, x) && GunProgress(acc, tpl, x) >= x.Goal)
        : acc.Mastery.TryGetValue(tpl, out MasteryRules.Gun? g) ? (d.Stat == "heads" ? g.Heads : g.Kills) : 0;

    public static GunDef? GunByCamo(string camo) => Gun.FirstOrDefault(d => d.Camo == camo);

    public class GunState
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("stat")] public string Stat { get; set; } = "";
        [JsonPropertyName("goal")] public long Goal { get; set; }
        [JsonPropertyName("camo")] public string Camo { get; set; } = "";
        [JsonPropertyName("camoName")] public string CamoName { get; set; } = "";
    }

    public static List<GunState> GunList() => Gun.Select(d => new GunState
        { Id = d.Id, Name = d.Name, Stat = d.Stat, Goal = GunGoal(d), Camo = d.Camo, CamoName = d.CamoName }).ToList();

    public static long Progress(KennerzPointsService.Account acc, Def d) =>
        d.Stat == "all" ? All.Count(x => x.Stat != "all" && !IsClass(x.Stat) && Done(acc, x))
        : IsClass(d.Stat) ? ClassProgress(acc, d.Stat)
        : acc.Challenges.TryGetValue(d.Stat, out long v) ? v : 0;

    public static bool Done(KennerzPointsService.Account acc, Def d) => GoalOf(d) > 0 && Progress(acc, d) >= GoalOf(d);

    public static Def? ByCamo(string camo) => All.FirstOrDefault(d => d.Camo == camo);

    /// <summary>A match's counts onto the account: "best_" stats keep the best, the rest add up.</summary>
    public static void Add(KennerzPointsService.Account acc, Dictionary<string, long>? counts)
    {
        if (counts == null)
            return;
        foreach (var (stat, value) in counts)
        {
            if (string.IsNullOrEmpty(stat) || value <= 0 || stat == "all")
                continue;
            acc.Challenges.TryGetValue(stat, out long had);
            acc.Challenges[stat] = stat.StartsWith("best_") ? Math.Max(had, value) : had + value;
        }
    }

    /// <summary>Dev: one challenge (or "*" every one) done, or "reset" for none.</summary>
    public static void Dev(KennerzPointsService.Account acc, string? id)
    {
        if (id == "reset")
        {
            acc.Challenges.Clear();
            return;
        }
        foreach (Def d in All.Where(d => d.Stat != "all" && !IsClass(d.Stat) && (id == "*" || d.Id == id)))
            acc.Challenges[d.Stat] = Math.Max(acc.Challenges.TryGetValue(d.Stat, out long v) ? v : 0, d.Goal);
    }

    public class State
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("stat")] public string Stat { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("desc")] public string Desc { get; set; } = "";
        [JsonPropertyName("goal")] public long Goal { get; set; }
        [JsonPropertyName("progress")] public long Progress { get; set; }
        [JsonPropertyName("camo")] public string Camo { get; set; } = "";
        [JsonPropertyName("camoName")] public string CamoName { get; set; } = "";
        [JsonPropertyName("tier")] public int Tier { get; set; }
        [JsonPropertyName("done")] public bool Done { get; set; }
    }

    public static List<State> StateOf(KennerzPointsService.Account acc) => All.Select(d => new State
    {
        Id = d.Id, Stat = d.Stat, Name = d.Name, Desc = d.Desc, Goal = GoalOf(d), Progress = Math.Min(Progress(acc, d), GoalOf(d)),
        Camo = d.Camo, CamoName = d.CamoName, Tier = d.Tier, Done = Done(acc, d),
    }).ToList();
}
