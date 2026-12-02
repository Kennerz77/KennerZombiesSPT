using System.Text.Json.Serialization;

namespace KennerZombiesServer;

/// <summary>
/// Weapon mastery (user, 2026-11-26: "weapon mastery ... FOR ZOMBIES ONLY ... k points you claim per lvl ... every x tiers
/// you unlock a camo ... lvl 10 ... a sight or scope"). Each gun (by its weapon template) levels from your zombie kills
/// with it: 1 XP a kill, 1 more for a headshot. Each level reached is worth Dr. K points, claimed on the statistics
/// page (Lab op "claim"). The client's ZombiesMastery has the same numbers: change both.
/// </summary>
public static class MasteryRules
{
    public const int MaxLevel = 20;

    public class Gun
    {
        [JsonPropertyName("xp")] public int Xp { get; set; }
        [JsonPropertyName("kills")] public int Kills { get; set; }
        [JsonPropertyName("heads")] public int Heads { get; set; }
        // The highest level whose points have been claimed (1: none yet)
        [JsonPropertyName("claimed")] public int Claimed { get; set; } = 1;
    }

    /// <summary>XP from level <paramref name="level"/> to the next: 20, 35, 50... (2,945 XP to level 20 in all).</summary>
    public static int Step(int level) => 20 + 15 * (level - 1);

    public static int LevelOf(int xp)
    {
        int level = 1;
        while (level < MaxLevel && xp >= Step(level))
        {
            xp -= Step(level);
            level++;
        }
        return level;
    }

    /// <summary>Dr. K points for reaching <paramref name="level"/>: 35 at level 2 up to 125 at 20 (1,520 a gun in all).</summary>
    public static int Reward(int level) => level < 2 ? 0 : 25 + 5 * level;

    /// <summary>A wonder weapon's camo tiers (it has no camos) pay bonus points instead (user, 2026-11-27; client ZombiesMastery.WonderBonus).</summary>
    public static int WonderBonus(int level) => level == 5 ? 100 : level == 10 ? 200 : level == 15 ? 300 : level == 20 ? 500 : 0;

    public static int Reward(int level, string tpl) => Reward(level) + (WonderWeapons.Contains(tpl) ? WonderBonus(level) : 0);

    /// <summary>A match's kills with each gun ([kills, headshots] by template) added.</summary>
    public static void Add(KennerzPointsService.Account acc, Dictionary<string, int[]>? guns)
    {
        if (guns == null)
            return;
        foreach (var (tpl, v) in guns)
        {
            if (string.IsNullOrEmpty(tpl) || v == null || v.Length < 2 || v[0] <= 0)
                continue;
            if (!acc.Mastery.TryGetValue(tpl, out Gun? g))
                acc.Mastery[tpl] = g = new Gun();
            int kills = Math.Min(v[0], 5000), heads = Math.Clamp(v[1], 0, kills);
            g.Kills += kills;
            g.Heads += heads;
            g.Xp += kills + heads;
        }
    }

    /// <summary>The camos and the level whose claim unlocks each (the client's ZombiesMastery.Rewards).</summary>
    public static readonly Dictionary<string, int> Camos = new()
    {
        ["blue_chrome"] = 5, ["toxic_hex"] = 10, ["red_hex"] = 15, ["night_sky"] = 20,
    };

    /// <summary>The gun's camo picked (null or "" for none): only one its claimed levels have unlocked.</summary>
    // Wonder weapons keep their own look (user, 2026-11-26: "make it so people cant apply camos to wonder weapons"):
    // the Ray Gun, the Thundergun, the Ray Gun Mark II, the Wunderwaffe
    public static readonly HashSet<string> WonderWeapons = new()
    {
        "6a7e5a71d9a1160000000001", "6a7e5a71d9a1150000000001", "6a7f2b4e8d11530000000001", "6a7f4d6f1b11550000000001",
    };

    /// <summary>A gun key's ending for its Pack-a-Punch camo pick (user, 2026-11-28: "allow players to choose a standard camo
    /// and pack a punch camo"): "&lt;tpl&gt;|pap" holds the camo it wears once upgraded; none = the machine's own look.</summary>
    public const string PapSuffix = "|pap";

    public static string? PickCamo(KennerzPointsService.Account acc, string? tpl, string? camo)
    {
        if (string.IsNullOrEmpty(tpl))
            return "No gun given.";
        // The pick is kept under the key as given (the gun's own, or its Pack-a-Punch one); the unlocks are the gun's
        string key = tpl;
        if (tpl.EndsWith(PapSuffix))
            tpl = tpl.Substring(0, tpl.Length - PapSuffix.Length);
        if (string.IsNullOrEmpty(tpl))
            return "No gun given.";
        if (WonderWeapons.Contains(tpl) && !string.IsNullOrEmpty(camo))
            return "Wonder weapons keep their own look.";
        if (string.IsNullOrEmpty(camo))
        {
            acc.MasteryCamo.Remove(key);
            return null;
        }
        // A gun challenge's camo: this gun's only, once this gun has done it
        if (camo.StartsWith("gc_"))
        {
            ChallengeRules.GunDef? gd = ChallengeRules.GunByCamo(camo);
            if (gd == null || !ChallengeRules.GunApplies(tpl, gd))
                return "No such camo.";
            if (ChallengeRules.GunProgress(acc, tpl, gd) < ChallengeRules.GunGoal(gd, tpl))
                return $"Complete {gd.Name} with this gun first.";
            acc.MasteryCamo[key] = camo;
            return null;
        }
        // A challenge's camo: every gun's, once that challenge is done
        if (camo.StartsWith("ch_"))
        {
            ChallengeRules.Def? def = ChallengeRules.ByCamo(camo);
            if (def == null)
                return "No such camo.";
            if (!ChallengeRules.Done(acc, def))
                return $"Complete the {def.Name} challenge first.";
            acc.MasteryCamo[key] = camo;
            return null;
        }
        // A prestige's camo: every gun's, once that prestige is reached
        if (camo.StartsWith("prestige_") && int.TryParse(camo.Substring(9), out int prestige))
        {
            if (acc.Prestige < prestige)
                return $"Comes with prestige {prestige}.";
            acc.MasteryCamo[key] = camo;
            return null;
        }
        if (!Camos.TryGetValue(camo, out int level))
            return "No such camo.";
        // Reached is enough (user, 2026-11-27: camos "not unlocking for guns after completing them"); claiming pays the points
        if (!acc.Mastery.TryGetValue(tpl, out Gun? g) || Math.Max(g.Claimed, LevelOf(g.Xp)) < level)
            return $"Unlocks at mastery level {level}.";
        acc.MasteryCamo[key] = camo;
        return null;
    }

    /// <summary>Every gun's waiting levels paid out at once. Null when anything was paid.</summary>
    public static string? ClaimAll(KennerzPointsService.Account acc, out int paid)
    {
        paid = 0;
        foreach (string tpl in acc.Mastery.Keys.ToList())
            if (Claim(acc, tpl, out int one) == null)
                paid += one;
        return paid > 0 ? null : "Nothing to claim yet: level your guns up first.";
    }

    /// <summary>Every level reached and not yet claimed, paid out. Null when it worked, else why not.</summary>
    public static string? Claim(KennerzPointsService.Account acc, string? tpl, out int paid)
    {
        paid = 0;
        if (tpl == null || !acc.Mastery.TryGetValue(tpl, out Gun? g))
            return "No kills with that gun yet.";
        int level = LevelOf(g.Xp);
        if (level <= g.Claimed)
            return "Nothing to claim yet: level it up first.";
        for (int l = Math.Max(2, g.Claimed + 1); l <= level; l++)
            paid += Reward(l, tpl);
        g.Claimed = level;
        acc.Total += paid;
        return null;
    }
}
