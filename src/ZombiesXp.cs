using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SPT.Common.Http;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies match's XP and Dr. K points (the user, 2026-11-08: "our own screen that tallies up xp based on
    /// the players actions ... downs take away xp ... the total converts to Dr Kennerz points ... for the future rewards
    /// system"). Your own match only (each player's game sends its own). The XP per thing is in Rates: balance there.
    /// Points = XP / XpPerPoint, rounded down. Sent once per match to the server (POST /kzm/points), which keeps the
    /// profile's total; the reply (the new total) shows on the tally screen (ZombiesReport).
    /// </summary>
    internal static class ZombiesXp
    {
        // What each thing is worth (first pass, to balance later)
        private static readonly (string what, Func<ZombiesStats.Stats, int, int> count, int xp)[] Rates =
        {
            ("Rounds survived", (s, r) => r, 100),
            ("Zombies killed", (s, r) => s.Kills, 10),
            ("Headshot kills", (s, r) => s.Headshots, 5),
            ("Knife kills", (s, r) => s.KnifeKills, 10),
            ("Barrier boards rebuilt", (s, r) => s.Boards, 3),
            ("Doors and debris opened", (s, r) => s.Doors, 40),
            ("Points spent (per 1,000)", (s, r) => s.Spent / 1000, 25),
            ("Teammates revived", (s, r) => s.Revives, 75),
            ("Times downed", (s, r) => s.Downs, -150),
        };

        public const int XpPerPoint = 10;

        public class Line
        {
            public string What;
            public int Count, Each, Xp;
        }

        public class Result
        {
            public List<Line> Lines = new List<Line>();
            public int Xp, Points;
            public string MatchId;
            // [kills, headshots] by gun (weapon mastery), copied when the match is worked out
            public Dictionary<string, int[]> Guns;
            // This match's challenge counts (ZombiesChallenges.ThisMatch)
            public Dictionary<string, long> Ch;
            // The zombies level before this match's XP (the report's level bar): banked XP and prestige; -1 unknown
            public long LevelXpBefore = -1;
            public int PrestigeBefore;
            // From the server (null until it answers, or if it couldn't be reached)
            public long? Total;
            public string Error;
        }

        /// <summary>Your match worked out (every rate, even the zero ones, so the screen shows the whole tally).</summary>
        public static Result Work(ZombiesStats.Stats s, int rounds)
        {
            var r = new Result { MatchId = Guid.NewGuid().ToString("N") };
            if (s == null)
                s = new ZombiesStats.Stats();
            r.Guns = new Dictionary<string, int[]>();
            foreach (var g in s.Guns)
                r.Guns[g.Key] = new[] { g.Value[0], g.Value[1] };
            r.Ch = ZombiesChallenges.ThisMatch(s);
            foreach (var (what, count, xp) in Rates)
            {
                int n = Mathf.Max(0, count(s, rounds));
                r.Lines.Add(new Line { What = what, Count = n, Each = xp, Xp = n * xp });
                r.Xp += n * xp;
            }
            // Out by the exfil: the bonus on everything above (ZombiesExfil, F12 "23. Exfil")
            if (ZombiesExfil.Escaped && r.Xp > 0)
            {
                int bonus = Mathf.RoundToInt(r.Xp * ZombiesExfil.BonusFactor);
                r.Lines.Add(new Line { What = $"EXFIL BONUS (+{ZombiesExfil.BonusFactor * 100f:0}%)", Count = 1, Each = bonus, Xp = bonus });
                r.Xp += bonus;
            }
            // CHEAT MODE: more off than ANY NUMBER (which it stands in for), and nothing toward challenges or weapon mastery
            // (user, 2026-12-14)
            if (ZombiesBoxPicks.MatchCheat)
            {
                r.Guns = new Dictionary<string, int[]>();
                r.Ch = new Dictionary<string, long>();
                int cut = -Mathf.RoundToInt(Mathf.Max(0, r.Xp) * ZombiesBoxPicks.CheatCut);
                r.Lines.Add(new Line { What = $"CHEAT MODE: NO CHALLENGES OR MASTERY (-{ZombiesBoxPicks.CheatCut * 100f:0}%)", Count = 1, Each = cut, Xp = cut });
                r.Xp += cut;
            }
            // The host let ANY NUMBER of wonder weapons into the box: 30% off everything above (user, 2026-11-16)
            else if (ZombiesWonder.MatchAny && r.Xp > 0)
            {
                int cut = -Mathf.RoundToInt(r.Xp * ZombiesWonder.AnyNumberCut);
                r.Lines.Add(new Line { What = $"ANY NUMBER OF WONDER WEAPONS (-{ZombiesWonder.AnyNumberCut * 100f:0}%)", Count = 1, Each = cut, Xp = cut });
                r.Xp += cut;
            }
            r.Xp = Mathf.Max(0, r.Xp);
            r.Points = r.Xp / XpPerPoint;
            // Prestige: more Dr. K points from the same XP (ZombiesLevel: +5% a prestige)
            if (ZombiesLevel.Prestige > 0 && r.Points > 0)
            {
                int bonus = Mathf.RoundToInt(r.Points * ZombiesLevel.PointsBonus);
                r.Lines.Add(new Line { What = $"{ZombiesLevel.PrestigeNames[ZombiesLevel.Prestige].ToUpperInvariant()}: +{bonus:N0} DR. K POINTS (+{ZombiesLevel.PointsBonus * 100f:0}%)", Count = 1, Each = 0, Xp = 0 });
                r.Points += bonus;
            }
            return r;
        }

        private class Reply
        {
            [JsonProperty("total")] public long Total;
            [JsonProperty("added")] public int Added;
            [JsonProperty("matches")] public int Matches;
            [JsonProperty("levelXp")] public long LevelXp;
            [JsonProperty("prestige")] public int Prestige;
        }

        // ---------- The balance (user, 2026-11-26: "put Dr K points somewhere for the player to see them") ----------

        /// <summary>The profile's Dr. K points on the server (null until it has answered once).</summary>
        public static long? Balance { get; private set; }

        /// <summary>The Lab's own replies carry the balance too (spending lowers it).</summary>
        public static void SetBalance(long total) => Balance = total;

        /// <summary>Matches banked on the server.</summary>
        public static int BankedMatches { get; private set; }

        private static float _nextAsk;
        private static bool _asking;

        /// <summary>Asks the server for the balance (at most every <paramref name="every"/> seconds; never twice at once).</summary>
        public static void RefreshBalance(float every = 10f)
        {
            if (_asking || Time.unscaledTime < _nextAsk)
                return;
            _asking = true;
            _nextAsk = Time.unscaledTime + every;
            Task.Run(() =>
            {
                try
                {
                    // SPT's own client, not RequestHandler.PostJson: that writes two client log lines per call, and the zombies
                    // main menu asks every 30 s (quiet-logs rule; the server skips this route's request line too)
                    byte[] raw = RequestHandler.HttpClient.PostAsync("/kzm/points", System.Text.Encoding.UTF8.GetBytes("{\"op\":\"get\"}")).GetAwaiter().GetResult();
                    Reply reply = raw == null ? null : JsonConvert.DeserializeObject<Reply>(System.Text.Encoding.UTF8.GetString(raw));
                    if (reply != null)
                    {
                        Balance = reply.Total;
                        BankedMatches = reply.Matches;
                        ZombiesLevel.Set(reply.LevelXp, reply.Prestige);
                    }
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"Dr. K points: balance not read ({e.Message})");
                }
                finally
                {
                    _asking = false;
                }
            });
        }

        /// <summary>Banked on the server (once; the server ignores a match id it already has).</summary>
        public static void Send(Result r, string map, int rounds)
        {
            if (r == null)
                return;
            int match = ZombiesLevel.MatchNow;
            string json = JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                ["op"] = "add", ["points"] = r.Points, ["xp"] = r.Xp, ["map"] = map ?? "", ["rounds"] = rounds, ["match"] = r.MatchId,
                // Each gun's kills, for weapon mastery
                ["guns"] = r.Guns ?? new Dictionary<string, int[]>(),
                // What this match did toward the challenges
                ["ch"] = r.Ch ?? new Dictionary<string, long>(),
            });
            Task.Run(() =>
            {
                try
                {
                    Reply reply = JsonConvert.DeserializeObject<Reply>(RequestHandler.PostJson("/kzm/points", json));
                    r.Total = reply?.Total;
                    if (reply != null)
                    {
                        Balance = reply.Total;
                        BankedMatches = reply.Matches;
                        ZombiesLevel.SetBanked(reply.LevelXp, reply.Prestige, match);
                    }
                    ZombiesPlugin.Log.LogInfo($"Zombies XP: {r.Xp} XP = {r.Points} Dr. K points banked (total {reply?.Total})");
                }
                catch (Exception e)
                {
                    r.Error = "Points not banked: server not reachable";
                    ZombiesPlugin.Log.LogWarning($"Zombies XP: couldn't bank the points ({e.Message})");
                }
            });
        }
    }
}
