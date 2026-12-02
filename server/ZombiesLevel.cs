namespace KennerZombiesServer;

/// <summary>
/// The zombies player level (user, 2026-11-26: "our own zombies only lvl system so total score ends up giving you xp ...
/// lvl 1-25 then prestige 1-5 ... with their own icons"). A match's XP (the same XP its Dr. K points come from) is
/// banked onto the profile's level XP with the match (/kzm/points add). Level 25 is the top of each prestige; prestiging
/// (Lab op "prestige", the player's choice, as in BO) starts the levels again at 1, up to prestige 5. The client's
/// ZombiesLevel has the same numbers: change both.
/// </summary>
public static class LevelRules
{
    public const int MaxLevel = 25, MaxPrestige = 5, TopLevel = 1000;

    /// <summary>
    /// The top level of a prestige: 25, and on the last prestige on to 1000 (user, 2026-11-26: "let them continue levelling
    /// up to 999 with some k points per lvl"; 1000 since 2026-12-02, shown as MAX: "prestige 5 lvl 1000 it should say MAX").
    /// </summary>
    public static int MaxLevelFor(int prestige) => prestige >= MaxPrestige ? TopLevel : MaxLevel;

    /// <summary>XP from <paramref name="level"/> to the next: 1,200, 1,600, 2,000..., no more than 15,000 a level.</summary>
    public static long Step(int level) => Math.Min(1200 + 400L * (level - 1), 15_000);

    /// <summary>A match's XP as level XP: 1.25x (user, 2026-11-27: levelling was slow early; Dr. K points unchanged).</summary>
    public static long Gain(long matchXp) => matchXp * 5 / 4;

    /// <summary>Dr. K points for each level past 25 on the last prestige.</summary>
    public const int PointsPastTop = 25;

    public static long ToMax(int prestige = 0)
    {
        long sum = 0;
        for (int l = 1; l < MaxLevelFor(prestige); l++)
            sum += Step(l);
        return sum;
    }

    public static int LevelOf(long xp, int prestige = 0)
    {
        int level = 1, top = MaxLevelFor(prestige);
        while (level < top && xp >= Step(level))
        {
            xp -= Step(level);
            level++;
        }
        return level;
    }

    /// <summary>
    /// XP past level 1000 on the last prestige (user, 2026-12-02: "any level gained after the fact and level xp is a capped
    /// amount relatively easy to hit gives dr k points"): every this much pays <see cref="PointsPastTop"/>, a third of a
    /// level's 15,000 there. The client's ZombiesLevel has the same number.
    /// </summary>
    public const long OverflowStep = 5_000;

    /// <summary>XP banked past the top (last prestige only; the level itself stays at 1000).</summary>
    public static long Overflow(KennerzPointsService.Account acc) =>
        acc.Prestige >= MaxPrestige ? Math.Max(0, acc.LevelXp - ToMax(acc.Prestige)) : 0;

    /// <summary>
    /// A match's XP onto the level: no further than the top of this prestige, except on the last one, where it banks on
    /// past 1000 (each <see cref="OverflowStep"/> pays). Past 25 on the last prestige each level pays.
    /// </summary>
    public static void Add(KennerzPointsService.Account acc, long xp)
    {
        if (xp <= 0)
            return;
        int before = LevelOf(acc.LevelXp, acc.Prestige);
        long stepsBefore = Overflow(acc) / OverflowStep;
        long gained = Gain(Math.Min(xp, 200_000));
        acc.LevelXp = acc.Prestige >= MaxPrestige ? acc.LevelXp + gained : Math.Min(ToMax(acc.Prestige), acc.LevelXp + gained);
        int after = LevelOf(acc.LevelXp, acc.Prestige);
        long paid = Math.Max(0, after - Math.Max(before, MaxLevel)) + (Overflow(acc) / OverflowStep - stepsBefore);
        if (acc.Prestige >= MaxPrestige && paid > 0)
            acc.Total += paid * PointsPastTop;
    }

    /// <summary>Into the next prestige (only at level 25, up to prestige 5). Null when it worked, else why not.</summary>
    public static string? Prestige(KennerzPointsService.Account acc)
    {
        if (acc.Prestige >= MaxPrestige)
            return "You're at the last prestige already.";
        if (LevelOf(acc.LevelXp, acc.Prestige) < MaxLevel)
            return $"Reach level {MaxLevel} first.";
        acc.Prestige++;
        acc.LevelXp = 0;
        return null;
    }

    /// <summary>
    /// The level a Lab upgrade's level gate is checked against: anyone who has prestiged has been to the top
    /// (their gates stay open).
    /// </summary>
    public static int GateLevel(KennerzPointsService.Account acc) => acc.Prestige > 0 ? MaxLevel : LevelOf(acc.LevelXp, acc.Prestige);
}
