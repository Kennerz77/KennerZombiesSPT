using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace KennerZombiesServer;

/// <summary>
/// Dr. Kennerz points: what a zombies match is worth, kept per profile on the server for the rewards to come (the
/// user, 2026-11-08). The client works out the match's XP (its tally screen) and its points, and sends them once per
/// match; the server adds them to the profile's total and keeps the last matches. Saved as kennerz_points.json beside
/// this mod's DLL. POST /kzm/points {op: get | add, points, xp, map, rounds, match}: the reply is the profile's total.
/// A match id seen before is never added twice (a resend after a hiccup).
/// </summary>
[Injectable(InjectionType.Singleton)]
public class KennerzPointsService
{
    private readonly object _lock = new();
    private Dictionary<string, Account>? _accounts;
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public class Match
    {
        [JsonPropertyName("match")] public string Id { get; set; } = "";
        [JsonPropertyName("when")] public string When { get; set; } = "";
        [JsonPropertyName("map")] public string Map { get; set; } = "";
        [JsonPropertyName("rounds")] public int Rounds { get; set; }
        [JsonPropertyName("xp")] public int Xp { get; set; }
        [JsonPropertyName("points")] public int Points { get; set; }
    }

    public class Account
    {
        [JsonPropertyName("total")] public long Total { get; set; }
        [JsonPropertyName("matches")] public int Matches { get; set; }
        [JsonPropertyName("last")] public List<Match> Last { get; set; } = new();
        // Dr. K's Lab (ZombiesLab.cs): what's been bought, the picks of each choice group, the switched-on toggles,
        // every shop purchase's time (unix seconds) per item, and everything spent
        [JsonPropertyName("unlocked")] public List<string> Unlocked { get; set; } = new();
        [JsonPropertyName("choices")] public Dictionary<string, string> Choices { get; set; } = new();
        [JsonPropertyName("toggles")] public List<string> Toggles { get; set; } = new();
        [JsonPropertyName("buys")] public Dictionary<string, List<long>> Buys { get; set; } = new();
        [JsonPropertyName("spent")] public long Spent { get; set; }
        // Weapon mastery: each gun's kills by template (ZombiesMastery.cs)
        [JsonPropertyName("mastery")] public Dictionary<string, MasteryRules.Gun> Mastery { get; set; } = new();
        // The camo picked for each gun (template -> camo id)
        [JsonPropertyName("masteryCamo")] public Dictionary<string, string> MasteryCamo { get; set; } = new();
        // The zombies player level: XP into this prestige, and the prestige (ZombiesLevel.cs)
        [JsonPropertyName("levelXp")] public long LevelXp { get; set; }
        [JsonPropertyName("prestige")] public int Prestige { get; set; }
        // Attachments: each gun's chosen parts (gun id -> slot path -> part), and every part bought ("gun|path|part")
        [JsonPropertyName("parts")] public Dictionary<string, Dictionary<string, string>> Parts { get; set; } = new();
        [JsonPropertyName("ownedParts")] public HashSet<string> OwnedParts { get; set; } = new();
        // 2: attachments went optics-only, old part choices cleared (PartRules.Migrate)
        [JsonPropertyName("partsVersion")] public int PartsVersion { get; set; }
        // Guns whose camo stays on when Pack-a-Punched (template)
        [JsonPropertyName("keepCamo")] public HashSet<string> KeepCamo { get; set; } = new();
        // Guns whose own attachments go on over Pack-a-Punch's build (template)
        [JsonPropertyName("keepParts")] public HashSet<string> KeepParts { get; set; } = new();
        // Challenges: lifetime counts by stat ("best_" ones the best single match) (ZombiesChallenges.cs)
        [JsonPropertyName("challenges")] public Dictionary<string, long> Challenges { get; set; } = new();
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the profile's account under the lock; saves the file when it says so (Dr. K's Lab
    /// spending and unlocking, ZombiesLab.cs).
    /// </summary>
    public T WithAccount<T>(string profileId, Func<Account, (T result, bool save)> work)
    {
        lock (_lock)
        {
            var all = Accounts();
            if (!all.TryGetValue(profileId, out Account? acc))
                all[profileId] = acc = new Account();
            var (result, save) = work(acc);
            if (save)
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all, Pretty));
            return result;
        }
    }

    public class Reply
    {
        [JsonPropertyName("total")] public long Total { get; set; }
        [JsonPropertyName("added")] public int Added { get; set; }
        [JsonPropertyName("matches")] public int Matches { get; set; }
        [JsonPropertyName("levelXp")] public long LevelXp { get; set; }
        [JsonPropertyName("prestige")] public int Prestige { get; set; }
    }

    /// <summary>The most Dr. K points anyone holds (user, 2026-11-26: "cap dr k points at 999 999").</summary>
    public const long MaxPoints = 999_999;

    public static void Cap(Account acc) => acc.Total = Math.Clamp(acc.Total, 0, MaxPoints);

    /// <summary>A profile's level and prestige, read only (the players list): 1 and 0 for one with no account.</summary>
    public (int level, int prestige) LevelOf(string profileId)
    {
        lock (_lock)
        {
            return Accounts().TryGetValue(profileId, out Account? acc) ? (LevelRules.LevelOf(acc.LevelXp, acc.Prestige), acc.Prestige) : (1, 0);
        }
    }

    private static string FilePath => Path.Combine(Path.GetDirectoryName(typeof(KennerzPointsService).Assembly.Location) ?? ".", "kennerz_points.json");

    private Dictionary<string, Account> Accounts()
    {
        if (_accounts != null)
            return _accounts;
        try
        {
            _accounts = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, Account>>(File.ReadAllText(FilePath)) ?? new()
                : new();
            // Attachments went optics-only (2026-11-27): old part choices off, once (saved with the next change)
            foreach (Account a in _accounts.Values)
                PartRules.Migrate(a);
        }
        catch
        {
            // A broken file is kept aside, never thrown away
            if (File.Exists(FilePath))
                File.Copy(FilePath, FilePath + ".broken_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"), true);
            _accounts = new();
        }
        return _accounts;
    }

    public Reply Handle(string profileId, PointsRequest req)
    {
        lock (_lock)
        {
            var all = Accounts();
            if (!all.TryGetValue(profileId, out Account? acc))
                all[profileId] = acc = new Account();
            int added = 0;
            if (req.Op == "add" && req.Points > 0 && !string.IsNullOrEmpty(req.Match) && acc.Last.All(m => m.Id != req.Match))
            {
                added = req.Points;
                acc.Total += added;
                acc.Matches++;
                acc.Last.Add(new Match
                {
                    Id = req.Match!, When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Map = req.Map ?? "",
                    Rounds = req.Rounds, Xp = req.Xp, Points = added,
                });
                // Each gun's kills this match, for weapon mastery; the match's XP onto the player level
                MasteryRules.Add(acc, req.Guns);
                ChallengeRules.Add(acc, req.Ch);
                LevelRules.Add(acc, req.Xp);
                Cap(acc);
                if (acc.Last.Count > 30)
                    acc.Last.RemoveAt(0);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all, Pretty));
            }
            return new Reply { Total = acc.Total, Added = added, Matches = acc.Matches, LevelXp = acc.LevelXp, Prestige = acc.Prestige };
        }
    }
}

public record PointsRequest : IRequestData
{
    [JsonPropertyName("op")] public string Op { get; set; } = "get";
    [JsonPropertyName("points")] public int Points { get; set; }
    [JsonPropertyName("xp")] public int Xp { get; set; }
    [JsonPropertyName("map")] public string? Map { get; set; }
    [JsonPropertyName("rounds")] public int Rounds { get; set; }
    [JsonPropertyName("match")] public string? Match { get; set; }
    // [kills, headshots] by weapon template (weapon mastery)
    [JsonPropertyName("guns")] public Dictionary<string, int[]>? Guns { get; set; }
    // This match's challenge counts by stat (ZombiesChallenges.cs)
    [JsonPropertyName("ch")] public Dictionary<string, long>? Ch { get; set; }
}

[Injectable(TypePriority = OnLoadOrder.Routers)]
public class KennerzPointsRouter(JsonUtil jsonUtil, KennerzPointsService points, HttpResponseUtil httpResponseUtil) : SPTarkov.Server.Core.DI.StaticRouter(jsonUtil, [
    new SPTarkov.Server.Core.DI.RouteAction<PointsRequest>(
        "/kzm/points",
        (url, info, sessionId, output, cancellationToken) =>
            ValueTask.FromResult(httpResponseUtil.NoBody(points.Handle(sessionId.ToString(), info)))
    ),
]) { }
