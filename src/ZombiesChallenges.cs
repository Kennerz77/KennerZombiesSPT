using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Challenges (user, 2026-11-26): lifetime goals that unlock camos for every gun (not wonder weapons). The server
    /// keeps the list and the counts (server/ZombiesChallenges.cs) and sends both with the Lab's state; each match sends
    /// what it did (ThisMatch, with the points: ZombiesXp.Send). Shown on the STATISTICS > CHALLENGES tab.
    /// </summary>
    internal static class ZombiesChallenges
    {
        public class Ch
        {
            [JsonProperty("id")] public string Id;
            [JsonProperty("stat")] public string Stat;
            [JsonProperty("name")] public string Name;
            [JsonProperty("desc")] public string Desc;
            [JsonProperty("goal")] public long Goal;
            [JsonProperty("progress")] public long Progress;
            [JsonProperty("camo")] public string Camo;
            [JsonProperty("camoName")] public string CamoName;
            [JsonProperty("tier")] public int Tier;
            [JsonProperty("done")] public bool Done;
        }

        public static readonly string[] TierNames = { "EASY", "MEDIUM", "HARD", "DR. K'S FINEST", "WEAPON MASTERY" };

        /// <summary>Every challenge as the server last sent it (empty until the Lab's state has come once).</summary>
        public static List<Ch> All { get; private set; } = new List<Ch>();

        public static void Set(List<Ch> list)
        {
            if (list != null)
                All = list;
        }

        public static bool Done(string id) => All.Any(c => c.Id == id && c.Done);

        // ---------- Gun challenges: the same nine for every gun, counted from its weapon mastery kills and headshots ----------

        public class GunCh
        {
            [JsonProperty("id")] public string Id;
            [JsonProperty("name")] public string Name;
            [JsonProperty("stat")] public string Stat;
            [JsonProperty("goal")] public long Goal;
            [JsonProperty("camo")] public string Camo;
            [JsonProperty("camoName")] public string CamoName;

            public string Desc(string gunName) => Stat == "all" ? $"Complete every other challenge with the {gunName}."
                : $"{(Stat == "heads" ? "Get" : "Kill")} {Goal:N0} {(Stat == "heads" ? "headshot kills" : "zombies")} with the {gunName}.";
        }

        public static List<GunCh> Gun { get; private set; } = new List<GunCh>();

        public static void SetGun(List<GunCh> list)
        {
            if (list != null)
                Gun = list;
        }

        public static GunCh GunById(string id) => Gun.FirstOrDefault(g => g.Id == id);

        // Guns with no headshot challenges: the War Machine, a grenade launcher (user, 2026-11-28). Same list on the
        // server (ChallengeRules.NoHeadshots)
        private static readonly HashSet<string> NoHeadshots = new HashSet<string> { "6275303a9f372d6ea97f9ec7" };

        /// <summary>Whether a gun challenge is one this gun has (the War Machine: no headshot ones).</summary>
        public static bool GunApplies(string tpl, GunCh c) => c != null && !(c.Stat == "heads" && tpl != null && NoHeadshots.Contains(tpl));

        private static readonly Dictionary<string, List<GunCh>> GunDefsCache = new Dictionary<string, List<GunCh>>();
        private static List<GunCh> _gunDefsOf;

        /// <summary>This gun's own challenges: the ones it has, its "every other" goal counting only those.</summary>
        public static List<GunCh> GunDefs(string tpl)
        {
            if (!ReferenceEquals(_gunDefsOf, Gun))
            {
                GunDefsCache.Clear();
                _gunDefsOf = Gun;
            }
            string key = tpl ?? "";
            if (GunDefsCache.TryGetValue(key, out List<GunCh> list))
                return list;
            list = Gun.Where(c => GunApplies(tpl, c)).ToList();
            int others = list.Count(c => c.Stat != "all");
            for (int i = 0; i < list.Count; i++)
                if (list[i].Stat == "all" && list[i].Goal != others)
                    list[i] = new GunCh { Id = list[i].Id, Name = list[i].Name, Stat = "all", Goal = others, Camo = list[i].Camo, CamoName = list[i].CamoName };
            GunDefsCache[key] = list;
            return list;
        }

        /// <summary>This gun's version of a challenge (null if the gun hasn't got it).</summary>
        public static GunCh GunById(string tpl, string id) => GunDefs(tpl).FirstOrDefault(g => g.Id == id);

        /// <summary>A gun's count for one of its challenges: banked (weapon mastery) plus this match's.</summary>
        public static long GunLive(string tpl, GunCh c, out long thisMatch)
        {
            thisMatch = 0;
            if (tpl == null || c == null)
                return 0;
            // Storm's: how many of this gun's other challenges are done
            if (c.Stat == "all")
                return GunDefs(tpl).Count(x => x.Stat != "all" && GunLive(tpl, x, out _) >= x.Goal);
            ZombiesMastery.Progress p = ZombiesMastery.Of(tpl);
            long banked = c.Stat == "heads" ? p.Heads : p.Kills;
            if (ZombiesBoxPicks.Counts && ZombiesStats.Mine.Guns.TryGetValue(tpl, out int[] g))
                thisMatch = c.Stat == "heads" ? g[1] : g[0];
            return banked + thisMatch;
        }

        public static bool GunDone(string tpl, string id)
        {
            GunCh c = GunById(tpl, id);
            return c != null && GunLive(tpl, c, out _) >= c.Goal;
        }

        // ---------- Pinned: one challenge shown in the match's menu with its live count (user, 2026-11-26) ----------

        private const string PinKey = "KZ_PinnedChallenge";

        public static string Pinned
        {
            get => PlayerPrefs.GetString(PinKey, "");
            set
            {
                PlayerPrefs.SetString(PinKey, value ?? "");
                PlayerPrefs.Save();
            }
        }

        public static Ch PinnedChallenge => All.FirstOrDefault(c => c.Id == Pinned);

        public static string GunPinKey(string tpl, string id) => $"g:{tpl}:{id}";

        // A pinned gun challenge (its gun and challenge), if that's what's pinned
        private static bool PinnedGun(out string tpl, out GunCh c)
        {
            tpl = null;
            c = null;
            string[] bits = (Pinned ?? "").Split(':');
            if (bits.Length != 3 || bits[0] != "g")
                return false;
            tpl = bits[1];
            c = GunById(bits[2]);
            return c != null;
        }

        // ---------- Live: the server's count plus this match's (refreshed twice a second in a match) ----------

        private static Dictionary<string, long> _match = new Dictionary<string, long>();
        private static float _nextCount;
        private static readonly HashSet<string> Popped = new HashSet<string>();
        private static readonly Queue<Ch> ToPop = new Queue<Ch>();
        private static Ch _popping;
        private static float _popUntil;

        /// <summary>A challenge's count right now: banked + this match ("best_": the better of the two). <paramref name="thisMatch"/>: this match's part.</summary>
        public static long Live(Ch c, out long thisMatch)
        {
            thisMatch = 0;
            if (c == null)
                return 0;
            if (c.Done)
                return c.Goal;
            if (c.Stat == "all")
                return All.Count(x => x.Stat != "all" && !x.Stat.StartsWith("class:") && (x.Done || Live(x, out _) >= x.Goal));
            // Weapon mastery: how many base guns of the class (or all) have Gun Champion, banked plus this match
            if (c.Stat.StartsWith("class:"))
            {
                string cls = c.Stat.Substring("class:".Length);
                GunCh champion = Gun.FirstOrDefault(g => g.Stat == "all");
                return champion == null ? c.Progress : ZombiesMastery.Guns().Count(g => g.Class != "wonder" && g.Class != "other"
                    && (cls == "all" || g.Class == cls) && GunDone(g.Tpl, champion.Id));
            }
            if (string.IsNullOrEmpty(c.Stat))
                return c.Progress;
            if (c.Stat.StartsWith("gun:"))
            {
                // A pinned gun challenge's stand-in: "gun:<tpl>:<kills|heads>"
                string[] g = c.Stat.Split(':');
                thisMatch = ZombiesBoxPicks.Counts && g.Length == 3 && ZombiesStats.Mine.Guns.TryGetValue(g[1], out int[] kh) ? (g[2] == "heads" ? kh[1] : kh[0]) : 0;
                return c.Progress + thisMatch;
            }
            thisMatch = ZombiesBoxPicks.Counts && _match.TryGetValue(c.Stat, out long v) ? v : 0;
            return c.Stat.StartsWith("best_") ? System.Math.Max(c.Progress, thisMatch) : c.Progress + thisMatch;
        }

        /// <summary>A new match: nothing popped yet.</summary>
        // Challenges already done when the match began (null until the challenges are known): one done since pops even when
        // the server marked it (the dev menu's cheats; user, 2026-11-29: "no challenge pop ups either")
        private static HashSet<string> _doneAtStart;

        public static void NewMatch()
        {
            _doneAtStart = null;
            Popped.Clear();
            ToPop.Clear();
            ZombiesAnnounce.Clear();
            _popping = null;
            _match = new Dictionary<string, long>();
        }

        /// <summary>In a match: this match's counts kept fresh, and a challenge finished mid-match pops up.</summary>
        public static void Tick()
        {
            // CHEAT MODE (ZombiesBoxPicks): this match counts for none of them
            if (!ZombiesBoxPicks.Counts || All.Count == 0 || Time.unscaledTime < _nextCount)
                return;
            _nextCount = Time.unscaledTime + 0.5f;
            _match = ThisMatch(ZombiesStats.Mine);
            if (_doneAtStart == null)
                _doneAtStart = new HashSet<string>(All.Where(x => x.Done).Select(x => x.Id));
            foreach (Ch c in All)
                if (!Popped.Contains(c.Id) && (!c.Done && Live(c, out _) >= c.Goal || c.Done && !_doneAtStart.Contains(c.Id)))
                {
                    Popped.Add(c.Id);
                    ZombiesAnnounce.Challenge(c.Name, c.Camo, c.CamoName, false);
                }
            // A gun's own challenge done this match (the guns used this match only)
            foreach (var g in ZombiesStats.Mine.Guns)
                foreach (GunCh gc in Gun)
                {
                    string key = "g:" + g.Key + ":" + gc.Id;
                    if (Popped.Contains(key))
                        continue;
                    long total = GunLive(g.Key, gc, out long now);
                    // Storm (every other challenge of the gun): done this match if one of them was
                    if (gc.Stat == "all")
                        now = total - Gun.Count(x => x.Stat != "all" && GunLive(g.Key, x, out long xNow) - xNow >= x.Goal);
                    if (total >= gc.Goal && total - now < gc.Goal)
                    {
                        Popped.Add(key);
                        string gunName = ZombiesMastery.Guns().FirstOrDefault(x => x.Tpl == g.Key)?.Name ?? "gun";
                        ZombiesAnnounce.Challenge($"{gc.Name}: {gunName}", gc.Camo, gc.CamoName, true);
                    }
                    else if (total < gc.Goal)
                        break; // the rest are further off (they're in order, kills and headshots alternating) for now
                }
        }

        /// <summary>CHALLENGE COMPLETE: its name and the camo it unlocks, with the level-up sound (the HUD's OnGUI).</summary>
        public static void DrawBanner()
        {
            if (_popping == null || Time.unscaledTime > _popUntil)
            {
                _popping = null;
                if (ToPop.Count == 0)
                    return;
                _popping = ToPop.Dequeue();
                _popUntil = Time.unscaledTime + 4.5f;
                ZombiesUi.Sound("levelup");
            }
            float k = Screen.height / 1080f;
            float left = _popUntil - Time.unscaledTime;
            float a = Mathf.Clamp01(left / 0.6f) * Mathf.Clamp01((4.5f - left) / 0.25f);
            ZombisCamo(k, a);
            ZombiesHud.Banner(0.28f, "CHALLENGE COMPLETE!", new Color(0.36f, 0.86f, 0.38f), k, 30f, a);
            ZombiesHud.Banner(0.28f + 40f / 1080f, _popping.Name.ToUpperInvariant(), Color.white, k, 24f, a);
            ZombiesHud.Banner(0.28f + 72f / 1080f, $"{(_popping.CamoName ?? "").ToUpperInvariant()} CAMO UNLOCKED", ZombiesUi.Gold, k, 20f, a);
        }

        // The camo's card over the banner
        private static void ZombisCamo(float k, float a)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            ZombiesMastery.Camo camo = ZombiesMastery.CamoById(_popping.Camo);
            if (camo == null)
                return;
            float size = 72f * k;
            Color was = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.DrawTexture(new Rect((Screen.width - size) / 2f, Screen.height * 0.28f - size - 8f * k, size, size), ZombiesMastery.Picture(camo, true));
            GUI.color = was;
        }

        private static GUIStyle _small, _name;

        /// <summary>
        /// The pinned challenge, its count live: top right of the match's menu and the zombies main menu, or at
        /// (<paramref name="x"/>, <paramref name="y"/>) (top left, pixels: under the Tab scoreboard).
        /// </summary>
        public static void DrawPinned(float x = -1f, float y = -1f)
        {
            Ch c = PinnedChallenge;
            if (c == null && PinnedGun(out string gtpl, out GunCh gch))
            {
                // A gun challenge shown the same way: its own count, the gun's name on it
                string gunName = ZombiesMastery.Guns().FirstOrDefault(x => x.Tpl == gtpl)?.Name ?? "gun";
                long gunLive = GunLive(gtpl, gch, out long now);
                c = new Ch { Id = Pinned, Name = $"{gch.Name}: {gunName}", Desc = gch.Desc(gunName), Goal = gch.Goal, Progress = gunLive - now,
                    Camo = gch.Camo, CamoName = gch.CamoName, Stat = "gun:" + gtpl + ":" + gch.Stat };
            }
            if (c == null || Event.current.type != EventType.Repaint)
                return;
            float k = Screen.height / 1080f;
            var r = x >= 0f ? new Rect(x, y, 445f * k, 112f * k) : new Rect(Screen.width - (30f + 445f) * k, 70f * k, 445f * k, 112f * k);
            Color was = GUI.color;
            GUI.color = new Color(0.06f, 0.05f, 0.05f, 0.88f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = ZombiesUi.Red;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 3f * k), Texture2D.whiteTexture);
            if (_small == null)
            {
                _small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, wordWrap = true };
                _name = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, fontStyle = FontStyle.Bold };
            }
            ZombiesMastery.Camo camo = ZombiesMastery.CamoById(c.Camo);
            float pic = 84f * k;
            GUI.color = Color.white;
            if (camo != null)
                GUI.DrawTexture(new Rect(r.x + 12f * k, r.y + 16f * k, pic, pic), ZombiesMastery.Picture(camo, true));
            float tx = r.x + 12f * k + pic + 12f * k, tw = r.xMax - 12f * k - tx;
            _small.fontSize = Mathf.RoundToInt(13f * k);
            _small.normal.textColor = ZombiesUi.Dim;
            GUI.Label(new Rect(tx, r.y + 8f * k, tw, 18f * k), "PINNED CHALLENGE", _small);
            _name.fontSize = Mathf.RoundToInt(19f * k);
            _name.normal.textColor = Color.white;
            GUI.Label(new Rect(tx, r.y + 24f * k, tw, 26f * k), c.Name.ToUpperInvariant(), _name);
            _small.fontSize = Mathf.RoundToInt(14f * k);
            GUI.Label(new Rect(tx, r.y + 48f * k, tw, 22f * k), c.Desc, _small);
            long live = Live(c, out long thisMatch);
            float f = c.Goal > 0 ? Mathf.Clamp01(live / (float)c.Goal) : 0f;
            var bar = new Rect(tx, r.y + 76f * k, tw, 8f * k);
            GUI.color = new Color(1f, 1f, 1f, 0.1f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = live >= c.Goal ? ZombiesUi.Ready : ZombiesUi.Red;
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * f, bar.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
            _small.fontSize = Mathf.RoundToInt(13f * k);
            _small.normal.textColor = live >= c.Goal ? ZombiesUi.Ready : ZombiesUi.Ink;
            GUI.Label(new Rect(tx, r.y + 88f * k, tw, 20f * k), live >= c.Goal ? "DONE: " + (c.CamoName ?? "").ToUpperInvariant() + " CAMO" : $"{live:N0} / {c.Goal:N0}", _small);
            if (thisMatch > 0 && live < c.Goal && !c.Stat.StartsWith("best_"))
            {
                _small.alignment = TextAnchor.UpperRight;
                _small.normal.textColor = ZombiesUi.Gold;
                GUI.Label(new Rect(tx, r.y + 88f * k, tw, 20f * k), $"+{thisMatch:N0} THIS MATCH", _small);
                _small.alignment = TextAnchor.UpperLeft;
            }
            GUI.color = was;
        }

        /// <summary>A challenge done and not looked at yet (the tab's NEW!).</summary>
        public static bool IsNew(Ch c) => c.Done && ZombiesMastery.IsNew("ch:" + c.Id);

        public static bool AnyNew => All.Any(IsNew);

        public static void SeeAll()
        {
            foreach (Ch c in All.Where(c => c.Done))
                ZombiesMastery.See("ch:" + c.Id);
        }

        /// <summary>
        /// This match's counts by stat (your own play only). "best_" stats are the match's own figure (the server keeps
        /// the best); the rest add up.
        /// </summary>
        public static Dictionary<string, long> ThisMatch(ZombiesStats.Stats s)
        {
            var d = new Dictionary<string, long>();
            if (s == null)
                return d;
            void Put(string stat, long v)
            {
                if (v > 0)
                    d[stat] = v;
            }
            Put("kills", s.Kills);
            Put("heads", s.Headshots);
            Put("melee", s.KnifeKills);
            Put("revives", s.Revives);
            Put("boards", s.Boards);
            Put("spent", s.Spent);
            Put("box", s.BoxSpins);
            Put("pap", s.PaPs);
            Put("perks", s.PerksBought);
            Put("webs", s.WebFreezes);
            Put("wonder", s.WonderKills);
            Put("explosive", s.ExplosiveKills);
            Put("powerups", s.PowerUps);
            Put("nukes", s.Nukes);
            Put("maxammo", s.MaxAmmos);
            Put("insta_kills", s.InstaKills);
            Put("double_points", s.DoubleEarned);
            Put("firesale_spins", s.FireSaleSpins);
            // Kills by Monkey Bombs themselves (server Monkey Business; was "monkey_kills", any kill while one was out)
            Put("monkey_bomb_kills", s.MonkeyKills);
            Put("full_house", s.FullHouse);
            // Kills by kind of gun (the gun list's classes)
            foreach (var g in s.Guns)
            {
                string cls = ZombiesMastery.Guns().FirstOrDefault(x => x.Tpl == g.Key)?.Class;
                if (cls == "pistol" || cls == "shotgun" || cls == "smg" || cls == "ar" || cls == "sniper" || cls == "lmg")
                    d["k_" + cls] = (d.TryGetValue("k_" + cls, out long had) ? had : 0) + g.Value[0];
            }
            int round = ZombiesRounds.Round;
            Put("best_round", round);
            Put("best_round_nodown", s.Downs == 0 ? round : 0);
            Put("best_kills", s.Kills);
            if (ZombiesExfil.Escaped)
            {
                Put("exfils", 1);
                Put("fast_exfil", ZombiesStats.SessionSeconds() <= 40f * 60f ? 1 : 0);
            }
            return d;
        }
    }
}
