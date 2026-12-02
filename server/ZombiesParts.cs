using System.Text.Json;
using System.Text.Json.Serialization;

namespace KennerZombiesServer;

/// <summary>
/// Weapon attachments: optics only (user, 2026-11-27: "attachments should only let players do scopes on all guns ... if
/// the gun doesnt have one then let them pick the attachments to add them unless it requires fully changing the gun. like
/// the mp5 can just have a picatinny mount on it for a scope so if a player wants an optic they buy the optic and it
/// comes with the mount"). Each gun's sights come from gun_optics.json (tools/make_optic_setups.py): a sight and the
/// mount(s) it needs on that gun, only on its empty top rails, nothing on the gun swapped out. A sight is bought once per
/// gun (Dr. K points, flat, mount included), then put on and taken off freely. Needs the gun's mastery level 5.
/// Lab op "optic": node = "gunId|sightTpl" (empty sight: the gun's own iron sights).
/// </summary>
public static class PartRules
{
    public const int UnlockLevel = 5;

    /// <summary>What every sight costs, its mount included (once, for that gun).</summary>
    public const int PartCost = 500;

    public class Setup
    {
        [JsonPropertyName("optic")] public string Optic { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("chain")] public List<List<string>> Chain { get; set; } = new();
    }

    public class OpticGun
    {
        [JsonPropertyName("tpl")] public string Tpl { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("setups")] public List<Setup> Setups { get; set; } = new();
    }

    public class OpticDoc
    {
        [JsonPropertyName("guns")] public Dictionary<string, OpticGun> Guns { get; set; } = new();
    }

    private static OpticDoc? _optics;

    private static OpticDoc Optics
    {
        get
        {
            if (_optics != null)
                return _optics;
            string file = Path.Combine(Path.GetDirectoryName(typeof(PartRules).Assembly.Location) ?? ".", "gun_optics.json");
            try
            {
                _optics = JsonSerializer.Deserialize<OpticDoc>(File.ReadAllText(file)) ?? new();
            }
            catch
            {
                _optics = new();
            }
            return _optics;
        }
    }

    public static Setup? SetupOf(string gunId, string sight) =>
        Optics.Guns.TryGetValue(gunId, out OpticGun? g) ? g.Setups.FirstOrDefault(s => s.Optic == sight) : null;

    private static Dictionary<string, string> ChainOf(Setup s) =>
        s.Chain.Where(c => c.Count == 2).GroupBy(c => c[0]).ToDictionary(g => g.Key, g => g.First()[1]);

    /// <summary>A gun's choice as it counts now: exactly one of its sight setups, else nothing (old choices of other parts never go on).</summary>
    public static Dictionary<string, string> Valid(string gunId, Dictionary<string, string> chosen)
    {
        if (Optics.Guns.TryGetValue(gunId, out OpticGun? g))
            foreach (Setup s in g.Setups)
            {
                Dictionary<string, string> chain = ChainOf(s);
                if (chain.Count == chosen.Count && chain.All(c => chosen.TryGetValue(c.Key, out string? v) && v == c.Value))
                    return chain;
            }
        return new Dictionary<string, string>();
    }

    /// <summary>
    /// Once per account: the old per-slot attachment choices (stocks, grips, muzzles, bare mounts) taken off for good (user,
    /// 2026-11-27: "you forgot to undo my attachment additions"); any sight bought the old way stays bought.
    /// </summary>
    public static void Migrate(KennerzPointsService.Account acc)
    {
        if (acc.PartsVersion >= 2)
            return;
        foreach (string owned in acc.OwnedParts.ToList())
        {
            string[] bits = owned.Split('|');
            if (bits.Length == 3 && bits[1] != "optic" && SetupOf(bits[0], bits[2]) != null)
                acc.OwnedParts.Add($"{bits[0]}|optic|{bits[2]}");
        }
        acc.Parts.Clear();
        acc.PartsVersion = 2;
    }

    /// <summary>Puts (or buys and puts) a sight on a gun; null when it worked, else why not. <paramref name="paid"/>: what it cost.</summary>
    public static string? SetOptic(KennerzPointsService.Account acc, string? node, out int paid)
    {
        paid = 0;
        string[] bits = (node ?? "").Split('|');
        if (bits.Length != 2)
            return "Bad request.";
        string gunId = bits[0], sight = bits[1];
        if (!Optics.Guns.TryGetValue(gunId, out OpticGun? gun) || gun.Setups.Count == 0)
            return "That gun takes no optics.";
        if (!acc.Mastery.TryGetValue(gun.Tpl, out MasteryRules.Gun? m) || Math.Max(m.Claimed, MasteryRules.LevelOf(m.Xp)) < UnlockLevel)
            return $"Optics unlock at {gun.Name} mastery level {UnlockLevel}.";
        if (string.IsNullOrEmpty(sight))
        {
            acc.Parts.Remove(gunId);
            return null;
        }
        Setup? setup = SetupOf(gunId, sight);
        if (setup == null)
            return "That sight doesn't fit this gun.";
        string owned = $"{gunId}|optic|{sight}";
        if (!acc.OwnedParts.Contains(owned))
        {
            if (acc.Total < PartCost)
                return $"Not enough Dr. K points: {PartCost:N0} needed, you have {acc.Total:N0}.";
            acc.Total -= PartCost;
            acc.Spent += PartCost;
            acc.OwnedParts.Add(owned);
            paid = PartCost;
        }
        acc.Parts[gunId] = ChainOf(setup);
        return null;
    }
}
