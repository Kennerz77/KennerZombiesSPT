using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Every finished match, kept for good: your own numbers (rounds, kills, headshots, knife kills, downs, revives,
    /// doors, boards, points, score, XP, Dr. Kennerz points), one line per match in stats\history.json beside the plugin
    /// (the user, 2026-11-08). The zombies main menu's STATISTICS page (ZombiesStatsScreen) reads it back.
    /// </summary>
    internal static class ZombiesHistory
    {
        public class Match
        {
            public string When, Map, Time;
            public int Rounds, Kills, Headshots, KnifeKills, Downs, Revives, Doors, Boards, Earned, Spent, Score, Xp, Kp;
            public float Seconds;
        }

        private static List<Match> _all;
        private static string _allFor;

        // One file per profile (stats\history_<profile id>.json): two players on one install (Fika testers) kept one
        // shared file, and everyone's statistics page showed the same matches (user, 2026-11-11)
        private static string ProfileId => SPT.Reflection.Utils.ClientAppUtils.GetMainApp()?.GetClientBackEndSession()?.Profile?.ProfileId;

        private static string FilePath => Path.Combine(ZombiesPlugin.Dir, "stats", $"history_{ProfileId ?? "unknown"}.json");

        // The old shared file: the first profile to start takes it over (a player's own PC has just the one profile)
        private static string OldFile => Path.Combine(ZombiesPlugin.Dir, "stats", "history.json");

        public static IReadOnlyList<Match> All
        {
            get
            {
                string id = ProfileId;
                if (_all != null && _allFor == id)
                    return _all;
                _all = null;
                _allFor = id;
                try
                {
                    if (id != null && !File.Exists(FilePath) && File.Exists(OldFile))
                    {
                        File.Move(OldFile, FilePath);
                        ZombiesPlugin.Log.LogInfo($"Zombies statistics: the old shared history is now profile {id}'s");
                    }
                    _all = File.Exists(FilePath) ? JsonConvert.DeserializeObject<List<Match>>(File.ReadAllText(FilePath)) : null;
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies statistics: history couldn't be read ({e.Message})");
                }
                if (_all == null)
                    _all = new List<Match>();
                return _all;
            }
        }

        /// <summary>The match that just ended, added (the report keeps it, once per match).</summary>
        public static void Add(Match m)
        {
            try
            {
                var list = (List<Match>)All;
                list.Add(m);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(list, Formatting.Indented));
                ZombiesPlugin.Log.LogInfo($"Zombies statistics: match {list.Count} kept ({m.Rounds} rounds, {m.Kills} kills)");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies statistics: the match couldn't be kept ({e.Message})");
            }
        }

        /// <summary>Your numbers in this match.</summary>
        public static Match Now(int rounds, ZombiesXp.Result xp)
        {
            ZombiesStats.Stats s = ZombiesStats.Mine ?? new ZombiesStats.Stats();
            return new Match
            {
                When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Map = ZombiesMatch.LocationHere ?? "",
                Time = ZombiesStats.SessionTime(),
                Seconds = ZombiesStats.SessionSeconds(),
                Rounds = rounds,
                Kills = s.Kills,
                Headshots = s.Headshots,
                KnifeKills = s.KnifeKills,
                Downs = s.Downs,
                Revives = s.Revives,
                Doors = s.Doors,
                Boards = s.Boards,
                Earned = s.Earned,
                Spent = s.Spent,
                Score = ZombiesStats.Score(s, rounds),
                Xp = xp?.Xp ?? 0,
                Kp = xp?.Points ?? 0,
            };
        }
    }

    /// <summary>
    /// The zombies main menu's STATISTICS page: lifetime totals and bests from ZombiesHistory, and a bar chart of the
    /// last matches (three bars each: rounds, kills, headshots). Centred over everything on the menus' glass panel;
    /// BACK or Esc closes it. The same page shows another player's statistics (their game sent them to the server):
    /// "NAME'S STATISTICS", LOADING until they arrive.
    /// Two tabs on your own page (user, 2026-11-26: "under statistics make it a multi menu"): OVERVIEW (the above) and
    /// WEAPON MASTERY (every zombies gun's level from your kills, its points to claim, its rewards, the gun turning in Dr.
    /// K's concrete room: ZombiesMastery, ZombiesLabScene).
    /// </summary>
    internal class ZombiesStatsScreen : MonoBehaviour
    {
        private static bool _open;
        private GUIStyle _title, _label, _value, _small, _button;
        private Texture2D _tile, _white;
        private int _styledAt;

        // Someone else's page: their id and name, and their matches once the server's answered (null: still loading)
        private static string _otherId, _otherName;
        private static List<ZombiesHistory.Match> _other;
        private static bool _otherLoading;

        public static bool Open => _open;

        public static void Show()
        {
            _challengesOnly = false;
            _otherId = null;
            _other = null;
            _otherLoading = false;
            _open = true;
            _tab = 0;
            ResetWindows();
            ZombiesXp.RefreshBalance(0f);
            // The guns' mastery comes with the Lab's state
            ZombiesLab.Ask("state");
            ZombiesUi.Sound("open");
        }

        /// <summary>
        /// Straight into weapon customisation (the main menu's CUSTOMISE, user 2026-11-26: it opened the character
        /// screen): the mastery tab's Customise window, on the gun last looked at or the first one.
        /// </summary>
        public static void ShowCustomise()
        {
            Show();
            OpenCustomise();
            _customiseFromMenu = true;
        }

        // The Customise window over the mastery tab, on the gun last looked at or the first one
        private static void OpenCustomise()
        {
            _customiseFromMenu = false;
            _tab = 1;
            _customise = true;
            _picked.Clear();
            string tpl = _selected ?? ZombiesMastery.Guns().FirstOrDefault(g => !ZombiesMastery.IsWonder(g.Tpl))?.Tpl;
            if (tpl != null)
            {
                _selected = tpl;
                _picked.Add(tpl);
            }
            _tryCamo = null;
            _showPap = false;
        }

        // Opened as the challenges alone (no other tabs): the match's menu and the main menu's CHALLENGES
        private static bool _challengesOnly;

        /// <summary>The challenges on their own (user, 2026-11-26: "the challenges button in match should only bring up the
        /// challenges for zombies and the gun"): the zombies and gun challenges, pin one to track it.</summary>
        public static void ShowChallenges()
        {
            Show();
            _challengesOnly = true;
            _tab = 3;
            _challengeNew.Clear();
            foreach (ZombiesChallenges.Ch c in ZombiesChallenges.All.Where(ZombiesChallenges.IsNew))
                _challengeNew.Add(c.Id);
            ZombiesChallenges.SeeAll();
        }

        /// <summary>Straight to the weapon mastery tab (the main menu's WEAPON MASTERY, user 2026-11-30: one less step
        /// than STATISTICS then its tab).</summary>
        public static void ShowMastery()
        {
            Show();
            _tab = 1;
        }

        /// <summary>Another player's page, LOADING until SetOther brings their matches.</summary>
        public static void ShowOther(string id, string name)
        {
            _challengesOnly = false;
            _otherId = id;
            _otherName = string.IsNullOrEmpty(name) ? "Player" : name;
            _other = null;
            _otherLoading = true;
            _open = true;
            _tab = 0;
            ZombiesUi.Sound("open");
        }

        public static void SetOther(string id, string name, List<ZombiesHistory.Match> matches)
        {
            if (id != _otherId)
                return;
            if (!string.IsNullOrEmpty(name))
                _otherName = name;
            _other = matches ?? new List<ZombiesHistory.Match>();
            _otherLoading = false;
        }

        /// <summary>Shut from outside (the ready-up banner's TAKE ME THERE).</summary>
        public static void CloseNow()
        {
            if (_open)
                Close();
        }

        private static void Close()
        {
            _open = false;
            ResetWindows();
            _otherId = null;
            _other = null;
            ZombiesUi.Sound("back");
        }

        private static readonly Color Red = new Color(0.75f, 0.05f, 0.05f);
        private static readonly Color[] BarColours =
        {
            new Color(0.78f, 0.08f, 0.06f), // rounds
            new Color(0.85f, 0.7f, 0.2f),   // kills
            new Color(0.85f, 0.85f, 0.85f), // headshots
        };
        private static readonly string[] BarNames = { "ROUNDS", "KILLS", "HEADSHOTS" };

        private static Texture2D Pixel(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private void Update()
        {
            if (_open && !ZombiesReport.InMenuNow() && !ZombiesFrontEnd.InMatchMenu)
                _open = false;
            ZombiesLab.Pump();
            // The room draws only while weapon mastery shows (and the Lab page isn't using it)
            bool want = _open && _tab == 1 && _otherId == null && !ZombiesLabPage.Open;
            if (want != _roomOn)
            {
                _roomOn = want;
                ZombiesLabScene.Shared.SetVisible(want);
                ZombiesLabScene.Shared.SetGunView(want);
                if (want)
                    _shownKey = null;
            }
            if (!_roomOn)
                return;
            ZombiesMastery.Gun g = Selected();
            if (g == null)
                return;
            // What the viewer shows: the gun, plain or Pack-a-Punched (Classic or Origins), in its camo
            // Customise's PACK-A-PUNCH camo side: the gun upgraded, in the PaP camo tried or picked (none: the machine's look).
            // NO CAMO / PAP DEFAULT chosen shows that, not the camo on it now
            bool papSlot = _customise && _papSlot && g.Build.Pap != null;
            ZombiesMastery.Camo camo = ZombiesMastery.IsWonder(g.Tpl) ? null
                : papSlot ? (_custNone ? _tryCamo : _tryCamo ?? ZombiesMastery.PapCamo(g.Tpl))
                : _showPap && !_customise ? ZombiesMastery.PapCamo(g.Tpl)
                : _custNone && _customise ? _tryCamo : _tryCamo ?? ZombiesMastery.PickedCamo(g.Tpl);
            bool pap = (_showPap || papSlot) && g.Build.Pap != null;
            bool origins = pap && _papOrigins && OriginsOwned;
            string trying = _tryOptic != null && _customise ? _tryOptic : null;
            string key = $"{g.Tpl}|{(pap ? (origins ? "origins" : "pap") : "base")}|{camo?.Id ?? "none"}|{ZombiesAttachments.Signature(g.Build.Id)}|{trying ?? "-"}";
            if (key != _shownKey)
            {
                _shownKey = key;
                // A camo on the upgraded gun: painted as on a plain one (the upgrade's model, our camo over it)
                ZombiesLabScene.Shared.ShowGun(key, g.Build, pap, pap && camo != null ? ZombiesMastery.PainterFor(false, false, camo)
                    : ZombiesMastery.PainterFor(pap, origins, camo), trying);
            }
        }

        // ---------- Weapon mastery ----------

        private static int _tab;
        private static bool _roomOn, _toldZombiesOnly, _showPap, _papOrigins;
        private static string _selected, _shownKey, _note;
        private static float _noteAt;
        private static bool _noteBad;
        private static bool _popup, _dropOpen;
        private static int _detailLevel = -1, _hoverLevel = -1;
        private static int _drag = -1;
        // The claim's window: the camos it unlocked, one at a time, then the points (null: closed)
        private static List<ZombiesMastery.Reveal> _reveals;
        private static int _revealAt, _revealPoints;
        private Vector2 _scroll;

        private static bool Modal => _popup || _reveals != null || _askPrestige || _customise || _prestigeShowAt > 0f;

        // Attachments in the Customise window: the category open, a sight being tried on ("": the iron sights), one waiting
        // to be bought
        private static string _partCat;
        private static string _tryOptic;
        private static (string path, string part, int cost) _buyPart;
        private Vector2 _partScroll;
        // The prestige unlock show: when it started, and the prestige it shows (0: not showing)
        private static float _prestigeShowAt;
        private static int _prestigeShown;

        private static void CloseCustomise()
        {
            _customise = false;
            _tryCamo = null;
            _partCat = null;
            _tryOptic = null;
            if (_customiseFromMenu)
            {
                _customiseFromMenu = false;
                Close();
                return;
            }
            ZombiesUi.Sound("back");
        }

        private static void ResetWindows()
        {
            _popup = false;
            _reveals = null;
            _askPrestige = false;
            _customise = false;
            _dropOpen = false;
            _tryCamo = null;
            _viewPrestige = -1;
            _drag = -1;
            _partCat = null;
            _tryOptic = null;
            _buyPart = (null, null, 0);
            _prestigeShowAt = 0f;
        }

        // Folded categories in the gun list; a camo tried on in the viewer (a tier clicked, or hovered in Customise)
        private static readonly HashSet<string> Folded = new HashSet<string>();
        private static ZombiesMastery.Camo _tryCamo;
        private GUIStyle _headStyle;
        // The Customise window, and the guns picked in it (click one, shift-click more)
        private static bool _customise;
        // Opened by the main menu's CUSTOMISE: closing it closes the whole screen, back to the menu
        private static bool _customiseFromMenu;
        // Customise's camo category (0 mastery & prestige, 1 challenges) and the challenge row's scroll
        private static int _camoCat;
        private static Vector2 _camoScroll, _challengeScroll;
        // Challenges done and not looked at when the tab was opened (their NEW! stays while it's open)
        private static readonly HashSet<string> _challengeNew = new HashSet<string>();
        private static float _nextChallengeAsk;
        private static readonly HashSet<string> _picked = new HashSet<string>();
        private Vector2 _pickScroll;

        // The Origins Pack-a-Punch look is the player's once Dr. K's Lab's camo choice is bought
        private static bool OriginsOwned => ZombiesLab.NodeOf("pap_origins") is ZombiesLab.Node n && ZombiesLab.GroupOwned(n);

        private static ZombiesMastery.Gun Selected()
        {
            List<ZombiesMastery.Gun> guns = ZombiesMastery.Guns();
            return guns.FirstOrDefault(g => g.Tpl == _selected) ?? guns.FirstOrDefault();
        }

        private static void Note(string text, bool bad = false)
        {
            _note = text;
            _noteBad = bad;
            _noteAt = Time.unscaledTime;
        }

        private void DrawTabs(Rect box, float k)
        {
            // CUSTOMISE (4) is the mastery tab's Customise window; CHALLENGES (3) its own page (user, 2026-11-26)
            (string name, int id)[] tabs = { ("OVERVIEW", 0), ("WEAPON MASTERY", 1), ("CHALLENGES", 3), ("PRESTIGE", 2) };
            float tw = 300f * k, th = 42f * k, x0 = box.x + (box.width - tabs.Length * tw - (tabs.Length - 1) * 10f * k) / 2f, y = box.y + 128f * k;
            for (int i = 0; i < tabs.Length; i++)
            {
                int id = tabs[i].id;
                bool on = _tab == id;
                var r = new Rect(x0 + i * (tw + 10f * k), y, tw, th);
                Color was = GUI.color;
                if (on)
                    GUI.color = new Color(1f, 0.55f, 0.5f);
                if (GUI.Button(r, tabs[i].name, _button) && !on)
                {
                    _dropOpen = false;
                    ZombiesUi.Sound("select");
                    {
                        _tab = id;
                        _customise = false;
                        if (id == 1 && !_toldZombiesOnly)
                            _popup = true;
                        if (id == 3)
                        {
                            _challengeNew.Clear();
                            foreach (ZombiesChallenges.Ch c in ZombiesChallenges.All.Where(ZombiesChallenges.IsNew))
                                _challengeNew.Add(c.Id);
                            ZombiesChallenges.SeeAll();
                        }
                    }
                }
                GUI.color = was;
                if (on && Event.current.type == EventType.Repaint)
                {
                    GUI.color = Red;
                    GUI.DrawTexture(new Rect(r.x + 12f * k, r.yMax - 3f * k, r.width - 24f * k, 3f * k), _white);
                    GUI.color = was;
                }
                // Something new on the mastery side
                if ((id == 1 && ZombiesMastery.AnyNew) || (id == 2 && ZombiesLevel.CanPrestige) || (id == 3 && ZombiesChallenges.AnyNew))
                    NewTag(new Rect(r.xMax - 50f * k, r.y - 10f * k, 56f * k, 22f * k), k);
            }
        }

        private void NewTag(Rect r, float k)
        {
            Color was = _label.normal.textColor;
            TextAnchor a = _label.alignment;
            int size = _label.fontSize;
            // A pill the size of the word, in the middle of the space given (user, 2026-11-26: "slight clean ups on the new!")
            float pw = Mathf.Min(r.width, 52f * k), ph = Mathf.Min(r.height, 20f * k);
            var pill = new Rect(r.center.x - pw / 2f, r.center.y - ph / 2f, pw, ph);
            Fill(pill, new Color(0.05f, 0.2f, 0.07f, 0.95f));
            Outline(pill, ZombiesUi.Ready, 1.5f * k);
            _label.fontSize = Mathf.RoundToInt(13f * k);
            _label.alignment = TextAnchor.MiddleCenter;
            _label.normal.textColor = ZombiesUi.Ready;
            GUI.Label(pill, "NEW!", _label);
            _label.normal.textColor = was;
            _label.alignment = a;
            _label.fontSize = size;
        }

        /// <summary>
        /// A one-line label shrunk (down to 60% of its size) until it fits the rect's width, never past its edge (user,
        /// 2026-11-27: "some text is reaching edges too much").
        /// </summary>
        private static void FitLabel(Rect r, string text, GUIStyle st)
        {
            int size = st.fontSize, min = Mathf.Max(9, Mathf.RoundToInt(size * 0.6f));
            bool wrap = st.wordWrap;
            st.wordWrap = false;
            var c = new GUIContent(text);
            while (st.fontSize > min && st.CalcSize(c).x > r.width)
                st.fontSize--;
            TextClipping was = st.clipping;
            st.clipping = TextClipping.Clip;
            GUI.Label(r, text, st);
            st.clipping = was;
            st.fontSize = size;
            st.wordWrap = wrap;
        }

        private void Fill(Rect r, Color c)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            Color was = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = was;
        }

        private void DrawMastery(Rect box, float k)
        {
            List<ZombiesMastery.Gun> guns = ZombiesMastery.Guns();
            ZombiesMastery.Gun sel = Selected();
            if (sel != null)
                _selected = sel.Tpl;
            float top = box.y + 188f * k, bottom = box.yMax - 84f * k;

            // ---- The list, by class
            // The list leaves room under it for MARK ALL READ
            var list = new Rect(box.x + 24f * k, top, 400f * k, bottom - top - 52f * k);
            if (Event.current.type == EventType.Repaint)
                GUI.Box(list, GUIContent.none, ZombiesUi.Style(ZombiesUi.RowFace));
            float rowH = 46f * k, headH = 40f * k, inner = 0f;
            string cls = null;
            foreach (ZombiesMastery.Gun g in guns)
            {
                if (g.Class != cls)
                {
                    cls = g.Class;
                    inner += headH;
                }
                if (!Folded.Contains(g.Class))
                    inner += rowH;
            }
            if (_headStyle == null || _headStyle.fontSize != Mathf.RoundToInt(18f * k))
            {
                _headStyle = ZombiesUi.ImguiLabel(Mathf.RoundToInt(18f * k), Red, TextAnchor.MiddleLeft, true);
                _headStyle.richText = true;
            }
            _scroll = GUI.BeginScrollView(list, _scroll, new Rect(0f, 0f, list.width - 20f * k, inner + 8f * k), false, false);
            float y = 4f * k;
            cls = null;
            foreach (ZombiesMastery.Gun g in guns)
            {
                if (g.Class != cls)
                {
                    cls = g.Class;
                    // A category: bold, with how many guns and whether any has something new; click to fold it away
                    var hr = new Rect(4f * k, y + 2f * k, list.width - 28f * k, headH - 4f * k);
                    bool folded = Folded.Contains(cls);
                    Fill(hr, hr.Contains(Event.current.mousePosition) ? new Color(0.8f, 0.1f, 0.06f, 0.22f) : new Color(0.8f, 0.1f, 0.06f, 0.1f));
                    Fill(new Rect(hr.x, hr.y, 3f * k, hr.height), Red);
                    int count = guns.Count(x => x.Class == cls);
                    string clsNow = cls;
                    GUI.Label(new Rect(hr.x + 12f * k, hr.y, hr.width, hr.height),
                        $"{(folded ? "\u25B8" : "\u25BE")}  {ZombiesMastery.ClassName(cls)}  <size={Mathf.RoundToInt(14f * k)}><color=#9a948c>({count})</color></size>", _headStyle);
                    if (guns.Any(x => x.Class == clsNow && ZombiesMastery.RowNew(x)))
                        NewTag(new Rect(hr.xMax - 70f * k, hr.y, 60f * k, hr.height), k);
                    if (GUI.Button(hr, GUIContent.none, GUIStyle.none))
                    {
                        if (!Folded.Remove(cls))
                            Folded.Add(cls);
                        ZombiesUi.Sound("toggle");
                    }
                    y += headH;
                }
                if (Folded.Contains(g.Class))
                    continue;
                ZombiesMastery.Progress p = ZombiesMastery.Of(g.Tpl);
                int level = ZombiesMastery.LevelOf(p.Xp, out int into);
                var r = new Rect(6f * k, y, list.width - 32f * k, rowH - 4f * k);
                bool isSel = g.Tpl == _selected;
                Fill(r, isSel ? new Color(0.75f, 0.12f, 0.08f, 0.85f) : r.Contains(Event.current.mousePosition) ? new Color(1f, 1f, 1f, 0.08f) : new Color(1f, 1f, 1f, 0.03f));
                float frac = level >= ZombiesMastery.MaxLevel ? 1f : into / (float)ZombiesMastery.Step(level);
                Color tier = ZombiesMastery.TierColor(level);
                Fill(new Rect(r.x, r.y, 4f * k, r.height), tier);
                Fill(new Rect(r.x, r.yMax - 3f * k, r.width, 3f * k), new Color(1f, 1f, 1f, 0.12f));
                Fill(new Rect(r.x, r.yMax - 3f * k, r.width * frac, 3f * k), tier);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    if (!isSel)
                        ZombiesUi.Sound("select");
                    if (_selected != g.Tpl)
                    {
                        _showPap = false;
                        _tryCamo = null;
                    }
                    _selected = g.Tpl;
                    _detailLevel = -1;
                    _dropOpen = false;
                    ZombiesMastery.SeeRow(g);
                }
                bool isNew = ZombiesMastery.RowNew(g);
                _label.fontSize = Mathf.RoundToInt(18f * k);
                _label.normal.textColor = isSel ? Color.white : ZombiesUi.Ink;
                _label.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(r.x + 12f * k, r.y, r.width - 170f * k, r.height), g.Name.ToUpperInvariant(), _label);
                if (isNew)
                    NewTag(new Rect(r.xMax - 166f * k, r.y, 56f * k, r.height), k);
                bool claim = ZombiesMastery.Unclaimed(g.Tpl) > 0;
                _label.alignment = TextAnchor.MiddleRight;
                _label.normal.textColor = tier;
                bool rich = _label.richText;
                _label.richText = true;
                GUI.Label(new Rect(r.xMax - 110f * k, r.y, 100f * k, r.height), (claim ? "<color=#f2c752>●</color>  " : "") + "LV " + level, _label);
                _label.richText = rich;
                y += rowH;
            }
            GUI.EndScrollView();
            // MARK ALL READ (user, 2026-11-27): clears every gun's NEW! without claiming
            bool anyNew = ZombiesMastery.AnyNew;
            GUI.enabled = !Modal && anyNew;
            if (GUI.Button(new Rect(list.x, list.yMax + 8f * k, list.width, 44f * k), "MARK ALL READ", _button))
            {
                ZombiesMastery.SeeAll();
                ZombiesUi.Sound("select");
            }
            GUI.enabled = !Modal;
            _label.alignment = TextAnchor.MiddleCenter;
            if (sel == null)
                return;

            // ---- The viewer: the gun in Dr. K's room
            float rx = list.xMax + 20f * k, rw = box.xMax - 24f * k - rx;
            var view = new Rect(rx, top, rw, 360f * k);
            ZombiesLabScene scene = ZombiesLabScene.Shared;
            if (Event.current.type == EventType.Repaint && scene.Texture != null)
            {
                GUI.DrawTexture(view, scene.Texture, ScaleMode.ScaleAndCrop);
                Fill(new Rect(view.x, view.y, view.width, 2f * k), new Color(0f, 0f, 0f, 0.6f));
                Fill(new Rect(view.x, view.yMax - 2f * k, view.width, 2f * k), new Color(0f, 0f, 0f, 0.6f));
            }
            // Its controls over the top of it: base or Pack-a-Punched, the PaP look, the camo
            float bh = 34f * k, bx = view.x + 10f * k, by = view.y + 10f * k;
            bool hasPap = sel.Build.Pap != null && ZombiesMastery.CanPaint;
            if (Toggle(new Rect(bx, by, 120f * k, bh), "BASE", !_showPap, k))
                _showPap = false;
            // A camo being tried on: said over the viewer, with a way back
            if (_tryCamo != null && !_showPap)
            {
                var tr = new Rect(view.center.x - 200f * k, view.yMax - 66f * k, 400f * k, 30f * k);
                Fill(tr, new Color(0f, 0f, 0f, 0.55f));
                _label.fontSize = Mathf.RoundToInt(16f * k);
                _label.alignment = TextAnchor.MiddleCenter;
                _label.normal.textColor = ZombiesUi.Gold;
                GUI.Label(tr, $"PREVIEW: {_tryCamo.Name.ToUpperInvariant()}   (CLICK HERE TO STOP)", _label);
                if (GUI.Button(tr, GUIContent.none, GUIStyle.none))
                    _tryCamo = null;
            }
            GUI.enabled = !Modal && hasPap;
            if (Toggle(new Rect(bx + 124f * k, by, 200f * k, bh), "PACK-A-PUNCHED", _showPap && hasPap, k))
            {
                _showPap = true;
                _tryCamo = null;
            }
            GUI.enabled = !Modal;
            if (_showPap && hasPap)
            {
                if (Toggle(new Rect(bx, by + bh + 6f * k, 150f * k, bh), "CLASSIC", !_papOrigins || !OriginsOwned, k))
                    _papOrigins = false;
                bool owned = OriginsOwned;
                if (Toggle(new Rect(bx + 154f * k, by + bh + 6f * k, 170f * k, bh), owned ? "ORIGINS" : "ORIGINS (LOCKED)", _papOrigins && owned, k))
                {
                    if (owned)
                        _papOrigins = true;
                    else
                        Note("The Origins look comes with Dr. K's Lab: Pack-a-Punch's camo choice.", true);
                }
            }
            // No camo drop-down here any more (user, 2026-11-26): camos are picked in CUSTOMISE WEAPONS
            _dropOpen = false;
            GUI.enabled = !Modal;
            // Hints, bottom left of the viewer
            _small.fontSize = Mathf.RoundToInt(14f * k);
            _small.alignment = TextAnchor.LowerLeft;
            _small.normal.textColor = new Color(1f, 1f, 1f, 0.45f);
            GUI.Label(new Rect(view.x + 12f * k, view.yMax - 30f * k, view.width, 24f * k), "DRAG: TURN   ·   RIGHT-DRAG: MOVE   ·   SCROLL: ZOOM   ·   DOUBLE-CLICK: RESET", _small);
            _small.alignment = TextAnchor.MiddleCenter;
            if (!Modal && !_dropOpen)
                ViewerInput(view, scene);

            // ---- Name, level, progress
            ZombiesMastery.Progress pr = ZombiesMastery.Of(sel.Tpl);
            int lv = ZombiesMastery.LevelOf(pr.Xp, out int intoLv);
            bool max = lv >= ZombiesMastery.MaxLevel;
            float ty = view.yMax + 10f * k;
            _value.fontSize = Mathf.RoundToInt(34f * k);
            _value.alignment = TextAnchor.MiddleLeft;
            _value.normal.textColor = Color.white;
            GUI.Label(new Rect(rx, ty, rw * 0.65f, 44f * k), sel.Name.ToUpperInvariant(), _value);
            _value.alignment = TextAnchor.MiddleRight;
            _value.normal.textColor = ZombiesMastery.TierColor(lv);
            GUI.Label(new Rect(rx + rw * 0.5f, ty, rw * 0.5f, 44f * k), max ? "MAX LEVEL" : $"LEVEL {lv}", _value);
            _value.alignment = TextAnchor.MiddleCenter;
            ty += 48f * k;
            float frac2 = max ? 1f : intoLv / (float)ZombiesMastery.Step(lv);
            Fill(new Rect(rx, ty, rw, 10f * k), new Color(1f, 1f, 1f, 0.1f));
            Fill(new Rect(rx, ty, rw * frac2, 10f * k), ZombiesMastery.TierColor(lv));
            ty += 14f * k;
            _small.fontSize = Mathf.RoundToInt(17f * k);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Dim;
            string killsLine = (max ? "MASTERED" : $"{Mathf.FloorToInt(frac2 * 100f)}% TO LEVEL {lv + 1}") + $"   ·   {pr.Kills:N0} KILLS  ·  {pr.Heads:N0} HEADSHOTS";
            float killsW = _small.CalcSize(new GUIContent(killsLine)).x;
            GUI.Label(new Rect(rx, ty, killsW + 4f * k, 26f * k), killsLine, _small);
            _small.alignment = TextAnchor.MiddleRight;
            FitLabel(new Rect(rx + killsW + 30f * k, ty, rw - killsW - 30f * k, 26f * k), "Kills with this weapon earn weapon XP, with a bonus for headshots.", _small);
            _small.alignment = TextAnchor.MiddleCenter;
            ty += 34f * k;

            // ---- The track: hover or click a tier to see what it gives
            float cell = (rw - 19f * 4f * k) / 20f;
            _hoverLevel = -1;
            for (int l = 1; l <= ZombiesMastery.MaxLevel; l++)
            {
                var c = new Rect(rx + (l - 1) * (cell + 4f * k), ty, cell, 34f * k);
                bool bonus = ZombiesMastery.BonusOf(l) != null;
                bool shown = l == (_detailLevel > 0 ? _detailLevel : Mathf.Min(lv + 1, ZombiesMastery.MaxLevel));
                if (c.Contains(Event.current.mousePosition))
                    _hoverLevel = l;
                Color tc = ZombiesMastery.TierColor(l);
                Fill(c, l <= lv ? tc : new Color(tc.r, tc.g, tc.b, bonus ? 0.22f : 0.08f));
                if (shown || _hoverLevel == l)
                {
                    Fill(new Rect(c.x, c.yMax + 2f * k, c.width, 3f * k), Color.white);
                }
                _small.fontSize = Mathf.RoundToInt(14f * k);
                _small.normal.textColor = l <= lv ? (l >= 5 && l < 20 ? Color.black : Color.white) : bonus ? tc : ZombiesUi.Faint;
                GUI.Label(c, bonus ? l + "★" : l.ToString(), _small);
                if (GUI.Button(c, GUIContent.none, GUIStyle.none))
                {
                    _detailLevel = l;
                    // A camo's tier: tried on the gun in the viewer (user, 2026-11-26: "camo previews ... when you click on the levels")
                    _tryCamo = ZombiesMastery.IsWonder(sel.Tpl) ? null : ZombiesMastery.Camos.FirstOrDefault(cm => cm.Level == l);
                    if (_tryCamo != null)
                        _showPap = false;
                    ZombiesUi.Sound("select");
                }
            }
            ty += 46f * k;
            int d = _hoverLevel > 0 ? _hoverLevel : _detailLevel > 0 ? _detailLevel : Mathf.Min(lv + 1, ZombiesMastery.MaxLevel);
            string bonusText = ZombiesMastery.IsWonder(sel.Tpl) ? null : ZombiesMastery.BonusOf(d);
            string state = d <= pr.Claimed ? "CLAIMED" : d <= lv ? "READY TO CLAIM" : "LOCKED";
            _small.fontSize = Mathf.RoundToInt(19f * k);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Ink;
            _small.richText = true;
            bool wonderTrack = ZombiesMastery.IsWonder(sel.Tpl);
            int wonderBonus = wonderTrack ? ZombiesMastery.WonderBonus(d) : 0;
            string pointsText = d < 2 ? "Where every gun starts" : $"+{ZombiesMastery.PointsFor(d, sel.Tpl)} DR. K POINTS"
                + (wonderBonus > 0 ? $" <color=#f2c752>(+{wonderBonus} WONDER WEAPON BONUS)</color>" : "");
            // Wonder weapons: no camos, their camo tiers pay a points bonus instead
            ZombiesMastery.Camo tierCamo = wonderTrack ? null : ZombiesMastery.Camos.FirstOrDefault(cm => cm.Level == d);
            float swatch = tierCamo != null ? 44f * k : 0f;
            if (tierCamo != null && Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(new Rect(rx, ty - 8f * k, swatch, swatch), ZombiesMastery.Picture(tierCamo, true));
                Fill(new Rect(rx, ty - 8f * k + swatch - 2f * k, swatch, 2f * k), ZombiesUi.Gold);
            }
            _small.wordWrap = false;
            _small.fontSize = Mathf.RoundToInt(17f * k);
            float tierX = rx + (swatch > 0f ? swatch + 10f * k : 0f);
            FitLabel(new Rect(tierX, ty, rx + rw * 0.8f - tierX, 28f * k), $"LEVEL {d}   ·   {pointsText}" + (bonusText != null ? $"   ·   <color=#f2c752>BONUS: {bonusText.ToUpperInvariant()}</color>" : "")
                + (tierCamo != null ? "   <color=#8a8680>(click to try it on)</color>" : ""), _small);
            _small.alignment = TextAnchor.MiddleRight;
            _small.normal.textColor = state == "LOCKED" ? ZombiesUi.Faint : state == "CLAIMED" ? ZombiesUi.Dim : ZombiesUi.Gold;
            GUI.Label(new Rect(rx + rw * 0.8f, ty, rw * 0.2f, 28f * k), state, _small);
            ty += 44f * k;
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Gold;
            _small.fontSize = Mathf.RoundToInt(17f * k);
            GUI.Label(new Rect(rx, ty, rw, 26f * k), wonderTrack ? "★  Every 5 levels brings bonus Dr. K points!" : "★  Every 5 levels brings a bonus!", _small);
            _small.alignment = TextAnchor.MiddleCenter;

            // ---- Customise, and claiming
            float rowY = bottom - 52f * k;
            bool canCustomise = ZombiesMastery.CanCustomise(sel.Tpl);
            Color wasC = GUI.color;
            if (!canCustomise)
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
            GUI.color = wasC;
            if (GUI.Button(new Rect(rx, rowY, 290f * k, 52f * k), "CUSTOMISE WEAPONS", _button))
            {
                ZombiesUi.Sound("open");
                _customise = true;
                _picked.Clear();
                _picked.Add(sel.Tpl);
                _tryCamo = null;
                _showPap = false;
            }
            GUI.color = wasC;
            int total = ZombiesMastery.UnclaimedAll(out int gunsWaiting);
            var claimR = new Rect(rx + rw - 380f * k, rowY, 380f * k, 52f * k);
            GUI.enabled = !Modal && total > 0 && !ZombiesLab.Busy;
            if (total > 0)
                GUI.color = new Color(1f, 0.85f, 0.4f);
            if (GUI.Button(claimR, total <= 0 ? "NOTHING TO CLAIM" : gunsWaiting > 1 ? $"CLAIM ALL  (+{total:N0})" : $"CLAIM +{total:N0} DR. K POINTS", _button))
            {
                ZombiesMastery.Claim(null, (ok, why, paid, reveals) =>
                {
                    if (!ok)
                    {
                        ZombiesUi.Sound("nofunds");
                        Note(why, true);
                        return;
                    }
                    ZombiesUi.Sound("purchase");
                    // Claiming marks every NEW! as read (user, 2026-11-27)
                    ZombiesMastery.SeeAll();
                    _reveals = reveals;
                    _revealAt = 0;
                    _revealPoints = paid;
                });
            }
            GUI.color = wasC;
            GUI.enabled = !Modal;
            // The note between the two
            bool showNote = _note != null && Time.unscaledTime - _noteAt < 6f;
            _small.fontSize = Mathf.RoundToInt(16f * k);
            _small.alignment = TextAnchor.MiddleCenter;
            _small.normal.textColor = showNote ? (_noteBad ? new Color(1f, 0.45f, 0.4f) : ZombiesUi.Gold) : ZombiesUi.Faint;
            _small.wordWrap = true;
            _small.fontSize = Mathf.RoundToInt(14f * k);
            GUI.Label(new Rect(rx + 300f * k, rowY, rw - 690f * k, 52f * k),
                showNote ? _note : !ZombiesMastery.Known ? "Asking Dr. K for your guns' records..." : "Each tier shows the Dr. K points it earns.", _small);
            _small.wordWrap = false;

        }

        private GUIStyle _toggleStyle, _toggleOn;

        // A small two-state button (on: red)
        private bool Toggle(Rect r, string text, bool on, float k)
        {
            if (_toggleStyle == null || _toggleStyle.fontSize != Mathf.RoundToInt(16f * k))
            {
                _toggleStyle = ZombiesUi.ImguiButton(Mathf.RoundToInt(16f * k));
                _toggleOn = new GUIStyle(_toggleStyle);
                _toggleOn.normal.background = _toggleOn.hover.background;
                _toggleOn.normal.textColor = Color.white;
            }
            bool clicked = GUI.Button(r, text, on ? _toggleOn : _toggleStyle);
            if (clicked && !on)
                ZombiesUi.Sound("toggle");
            return clicked && !on;
        }

        private void DrawCamoList(ZombiesMastery.Gun gun, Rect under, List<ZombiesMastery.Camo> unlocked, float k)
        {
            float rh = 40f * k;
            var items = new List<ZombiesMastery.Camo> { null };
            items.AddRange(ZombiesMastery.Camos.Where(c => c.Challenge == null && c.GunChallenge == null || unlocked.Contains(c)));
            var panel = new Rect(under.x, under.yMax + 4f * k, under.width, rh * items.Count + 8f * k);
            Fill(panel, new Color(0.05f, 0.045f, 0.04f, 0.97f));
            ZombiesMastery.Camo picked = ZombiesMastery.PickedCamo(gun.Tpl);
            for (int i = 0; i < items.Count; i++)
            {
                ZombiesMastery.Camo c = items[i];
                var r = new Rect(panel.x + 4f * k, panel.y + 4f * k + i * rh, panel.width - 8f * k, rh - 2f * k);
                bool open = c == null || unlocked.Contains(c);
                bool isPicked = c == picked;
                if (r.Contains(Event.current.mousePosition) && open)
                    Fill(r, new Color(1f, 1f, 1f, 0.08f));
                if (isPicked)
                    Fill(r, new Color(0.75f, 0.12f, 0.08f, 0.7f));
                // Its swatch
                if (c != null && Event.current.type == EventType.Repaint)
                {
                    Color was = GUI.color;
                    GUI.color = open ? Color.white : new Color(1f, 1f, 1f, 0.3f);
                    GUI.DrawTexture(new Rect(r.x + 6f * k, r.y + 5f * k, r.height - 10f * k, r.height - 10f * k), ZombiesMastery.Picture(c, true));
                    GUI.color = was;
                }
                _label.fontSize = Mathf.RoundToInt(16f * k);
                _label.alignment = TextAnchor.MiddleLeft;
                _label.normal.textColor = open ? ZombiesUi.Ink : ZombiesUi.Faint;
                GUI.Label(new Rect(r.x + r.height + 4f * k, r.y, r.width - 120f * k, r.height), c == null ? "NONE" : c.Name.ToUpperInvariant(), _label);
                _label.alignment = TextAnchor.MiddleRight;
                if (c != null && !open)
                {
                    _label.normal.textColor = ZombiesUi.Faint;
                    GUI.Label(new Rect(r.xMax - 150f * k, r.y, 140f * k, r.height), c.Prestige > 0 ? ZombiesLevel.PrestigeNames[c.Prestige].ToUpperInvariant() : $"LV {c.Level}", _label);
                }
                else if (c != null && ZombiesMastery.CamoNew(gun, c))
                {
                    NewTag(new Rect(r.xMax - 70f * k, r.y, 60f * k, r.height), k);
                }
                _label.alignment = TextAnchor.MiddleCenter;
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    if (!open)
                    {
                        ZombiesUi.Sound("denied");
                        Note(c.Prestige > 0 ? $"{c.Name} comes with {ZombiesLevel.PrestigeNames[c.Prestige]}." : $"{c.Name} unlocks at {gun.Name} mastery level {c.Level}.", true);
                        continue;
                    }
                    if (c != null)
                        ZombiesMastery.See($"camo:{gun.Tpl}:{c.Id}");
                    _dropOpen = false;
                    if (isPicked)
                        continue;
                    ZombiesUi.Sound("select");
                    ZombiesMastery.PickCamo(gun, c, (ok, why) =>
                    {
                        if (!ok)
                            Note(why, true);
                    });
                }
            }
            // A click anywhere else closes it
            if (Event.current.type == EventType.MouseDown && !panel.Contains(Event.current.mousePosition) && !under.Contains(Event.current.mousePosition))
                _dropOpen = false;
        }

        // Turning, moving and zooming the gun in the viewer (user, 2026-11-26)
        private void ViewerInput(Rect view, ZombiesLabScene scene)
        {
            Event e = Event.current;
            bool inside = view.Contains(e.mousePosition);
            switch (e.type)
            {
                case EventType.MouseDown when inside:
                    if (e.clickCount == 2)
                        scene.ResetView();
                    _drag = e.button;
                    e.Use();
                    break;
                case EventType.MouseDrag when _drag >= 0:
                    if (_drag == 0)
                        scene.ViewInput(-e.delta.x * 0.45f, -e.delta.y * 0.35f, 1f, Vector2.zero);
                    else
                        scene.ViewInput(0f, 0f, 1f, new Vector2(-e.delta.x / view.width, e.delta.y / view.width));
                    e.Use();
                    break;
                case EventType.MouseUp:
                    _drag = -1;
                    break;
                case EventType.ScrollWheel when inside:
                    scene.ViewInput(0f, 0f, e.delta.y > 0f ? 1f / 1.15f : 1.15f, Vector2.zero);
                    e.Use();
                    break;
            }
        }

        // ---------- Prestige (user, 2026-11-26: "prestige window shows xp bar at bottom in orange their current prestige
        // and the next prestige icon greyed to the right and the previous glowing to the left, show rewards list per
        // prestige") ----------

        private static bool _askPrestige;
        private static readonly Color Orange = new Color(1f, 0.58f, 0.12f);

        // Each prestige's own colour (its badge's metal): steel, bronze, silver, gold, blood, violet
        private static readonly Color[] PrestigeColour =
        {
            new Color(0.72f, 0.76f, 0.82f), new Color(0.95f, 0.6f, 0.32f), new Color(0.9f, 0.93f, 1f),
            new Color(1f, 0.8f, 0.32f), new Color(1f, 0.3f, 0.26f), new Color(0.78f, 0.5f, 1f),
        };

        private static float _shownXpFrac = -1f;

        // The prestige the screen is showing (the player's own, or one they've paged to: ◀ ▶)
        private static int _viewPrestige = -1;

        /// <summary>
        /// The PRESTIGE tab (user, 2026-11-26): a wash and rising embers in the prestige's own colour, the badges, a card per
        /// prestige with its rewards and camo, a smooth XP bar. Page across the prestiges (◀ ▶, or click the badges); at
        /// level 25 the next prestige says NEW! and can be entered there (weapon mastery stays; the level starts at 1).
        /// </summary>
        /// <summary>
        /// The CHALLENGES tab (user, 2026-11-26): every challenge by tier, its goal and progress, and the camo it unlocks
        /// for every gun. Counted from your matches (ZombiesChallenges); the server keeps the totals.
        /// </summary>
        private void DrawChallenges(Rect box, float k)
        {
            List<ZombiesChallenges.Ch> all = ZombiesChallenges.All;
            if (all.Count == 0 && !ZombiesLab.Busy && Time.unscaledTime > _nextChallengeAsk)
            {
                _nextChallengeAsk = Time.unscaledTime + 5f;
                ZombiesLab.Ask("state");
            }
            float top = box.y + (_challengesOnly ? 140f : 186f) * k;
            // The zombies challenges, or each gun's own (user, 2026-11-26)
            float tabW = 260f * k;
            if (Toggle(new Rect(box.x + box.width / 2f - tabW - 6f * k, top, tabW, 36f * k), "ZOMBIES", !_gunPage, k))
                _gunPage = false;
            if (Toggle(new Rect(box.x + box.width / 2f + 6f * k, top, tabW, 36f * k), "GUNS", _gunPage, k))
                _gunPage = true;
            top += 46f * k;
            if (_gunPage)
            {
                DrawGunChallenges(new Rect(box.x + 40f * k, top, box.width - 80f * k, box.yMax - 84f * k - top), k);
                return;
            }
            _small.fontSize = Mathf.RoundToInt(17f * k);
            _small.alignment = TextAnchor.MiddleCenter;
            _small.normal.textColor = ZombiesUi.Dim;
            GUI.Label(new Rect(box.x, top, box.width, 26f * k), all.Count == 0 ? "LOADING..."
                : $"{all.Count(c => c.Done)} OF {all.Count} DONE  ·  each one unlocks a camo for every gun (not wonder weapons): pick it in CUSTOMISE", _small);
            var area = new Rect(box.x + 40f * k, top + 36f * k, box.width - 80f * k, box.yMax - 84f * k - (top + 36f * k));
            const int cols = 3;
            float gap = 14f * k, cw = (area.width - 20f * k - (cols - 1) * gap) / cols, ch = 118f * k, headH = 40f * k;
            // Laid out first (tier headings, then the cards), so the scroll knows the height
            var rows = new List<(int tier, List<ZombiesChallenges.Ch> list)>();
            foreach (var g in all.GroupBy(c => c.Tier).OrderBy(g => g.Key))
                rows.Add((g.Key, g.ToList()));
            float innerH = rows.Sum(r => headH + Mathf.Ceil(r.list.Count / (float)cols) * (ch + gap));
            var inner = new Rect(0f, 0f, area.width - 20f * k, innerH);
            _challengeScroll = GUI.BeginScrollView(area, _challengeScroll, inner, false, true);
            Event e = Event.current;
            float y = 0f;
            foreach (var (tier, list) in rows)
            {
                _label.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(0f, y + 6f * k, inner.width, 30f * k), ZombiesChallenges.TierNames[Mathf.Clamp(tier, 0, ZombiesChallenges.TierNames.Length - 1)], _headStyle ?? _label);
                y += headH;
                for (int i = 0; i < list.Count; i++)
                {
                    ZombiesChallenges.Ch c = list[i];
                    var r = new Rect((i % cols) * (cw + gap), y + (i / cols) * (ch + gap), cw, ch);
                    bool over = r.Contains(e.mousePosition);
                    Fill(r, c.Done ? new Color(0.25f, 0.55f, 0.25f, over ? 0.22f : 0.14f) : new Color(1f, 1f, 1f, over ? 0.08f : 0.04f));
                    if (c.Done)
                        Outline(r, ZombiesUi.Ready, 2f * k);
                    // The camo it gives
                    ZombiesMastery.Camo camo = ZombiesMastery.CamoById(c.Camo);
                    var pic = new Rect(r.x + 10f * k, r.y + 10f * k, ch - 20f * k, ch - 20f * k);
                    if (camo != null && e.type == EventType.Repaint)
                    {
                        Color was = GUI.color;
                        GUI.color = c.Done ? Color.white : new Color(0.55f, 0.55f, 0.55f, 1f);
                        GUI.DrawTexture(pic, ZombiesMastery.Picture(camo, true));
                        GUI.color = was;
                    }
                    float tx = pic.xMax + 12f * k, tw2 = r.xMax - 10f * k - tx;
                    _label.fontSize = Mathf.RoundToInt(19f * k);
                    _label.alignment = TextAnchor.UpperLeft;
                    _label.normal.textColor = c.Done ? ZombiesUi.Ready : ZombiesUi.Ink;
                    // Tall enough for the whole line (the bottom of the letters was cut off: user, 2026-12-02), shrunk to fit beside PIN
                    FitLabel(new Rect(tx, r.y + 5f * k, tw2 - 80f * k, 30f * k), c.Name.ToUpperInvariant(), _label);
                    _small.fontSize = Mathf.RoundToInt(14f * k);
                    _small.alignment = TextAnchor.UpperLeft;
                    _small.wordWrap = true;
                    _small.normal.textColor = ZombiesUi.Dim;
                    GUI.Label(new Rect(tx, r.y + 34f * k, tw2, 36f * k), c.Desc, _small);
                    _small.wordWrap = false;
                    // Progress
                    var bar = new Rect(tx, r.yMax - 42f * k, tw2, 10f * k);
                    Fill(bar, new Color(1f, 1f, 1f, 0.08f));
                    long live = ZombiesChallenges.Live(c, out _);
                    float f = c.Goal > 0 ? Mathf.Clamp01(live / (float)c.Goal) : 0f;
                    Fill(new Rect(bar.x, bar.y, bar.width * f, bar.height), c.Done ? ZombiesUi.Ready : ZombiesUi.Red);
                    _small.fontSize = Mathf.RoundToInt(13f * k);
                    _small.alignment = TextAnchor.MiddleLeft;
                    _small.normal.textColor = c.Done ? ZombiesUi.Ready : ZombiesUi.Gold;
                    GUI.Label(new Rect(tx, r.yMax - 28f * k, tw2, 20f * k), "CAMO: " + (c.CamoName ?? camo?.Name ?? "").ToUpperInvariant(), _small);
                    _small.alignment = TextAnchor.MiddleRight;
                    _small.normal.textColor = c.Done ? ZombiesUi.Ready : ZombiesUi.Ink;
                    GUI.Label(new Rect(tx, r.yMax - 28f * k, tw2, 20f * k), c.Done ? "DONE" : $"{live:N0} / {c.Goal:N0}", _small);
                    if (_challengeNew.Contains(c.Id))
                        NewTag(new Rect(r.xMax - 140f * k, r.y + 6f * k, 60f * k, 20f * k), k);
                    // Pin it: shown with its live count in the match's menu (one at a time)
                    if (!c.Done)
                    {
                        bool pinned = ZombiesChallenges.Pinned == c.Id;
                        if (pinned)
                            Outline(r, ZombiesUi.Gold, 2f * k);
                        if (GUI.Button(new Rect(r.xMax - 74f * k, r.y + 6f * k, 66f * k, 24f * k), pinned ? "PINNED" : "PIN", pinned ? (_toggleOn ?? _button) : (_toggleStyle ?? _button)))
                        {
                            ZombiesChallenges.Pinned = pinned ? "" : c.Id;
                            ZombiesUi.Sound(pinned ? "back" : "toggle");
                        }
                    }
                }
                y += Mathf.Ceil(list.Count / (float)cols) * (ch + gap);
            }
            GUI.EndScrollView();
            _label.alignment = TextAnchor.MiddleCenter;
            _small.alignment = TextAnchor.MiddleCenter;
        }

        private static bool _gunPage;
        private static string _gunPageTpl;
        private static int _gunBackFrame = -10;
        private static Vector2 _gunListScroll, _gunCardScroll;

        // Each gun's own nine (the same nine for every gun, counted from its kills and headshots): the guns on the left with
        // how many they've done, the picked gun's challenges as cards on the right
        private static readonly (string id, string label)[] GunClassNames =
        {
            ("pistol", "PISTOLS"), ("smg", "SMGS"), ("ar", "RIFLES"), ("shotgun", "SHOTGUNS"), ("sniper", "SNIPERS"), ("lmg", "LMGS"), ("launcher", "LAUNCHERS"),
        };

        private static string _gunPageClass = "";

        // Each gun's chalk outline (data\chalk\<box id>.png, ZombiesChalk.Sheet), loaded once
        private static readonly Dictionary<string, Texture2D> Chalks = new Dictionary<string, Texture2D>();

        private static Texture2D ChalkOf(ZombiesMastery.Gun g)
        {
            string id = g?.Build?.Id;
            if (id == null)
                return null;
            if (Chalks.TryGetValue(id, out Texture2D t))
                return t;
            t = null;
            string file = System.IO.Path.Combine(ZombiesPlugin.Dir, "chalk", id + ".png");
            if (System.IO.File.Exists(file))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "KZ_Chalk_" + id, anisoLevel = 4 };
                t.LoadImage(System.IO.File.ReadAllBytes(file));
            }
            Chalks[id] = t;
            return t;
        }

        /// <summary>
        /// The GUNS page (user, 2026-11-27: "no in progress or not started or complete bars just the categories at the top. the
        /// weapons in those categories are not on the left side, but actually images of the guns or their chalk outlines with
        /// the name and progress x/x then you click into that gun and see the challenges ... clean and modern and easy to
        /// navigate"): the class tabs, every gun as a card with its chalk outline; a gun clicked opens its nine.
        /// </summary>
        private void DrawGunChallenges(Rect area, float k)
        {
            List<ZombiesMastery.Gun> guns = ZombiesMastery.Guns().Where(g => g.Class != "wonder" && !ZombiesMastery.IsWonder(g.Tpl)).ToList();
            List<ZombiesChallenges.GunCh> defs = ZombiesChallenges.Gun;
            if (guns.Count == 0 || defs.Count == 0)
            {
                _small.normal.textColor = ZombiesUi.Dim;
                GUI.Label(new Rect(area.x, area.y, area.width, 30f * k), "LOADING...", _small);
                return;
            }
            int DoneOf(ZombiesMastery.Gun g) => ZombiesChallenges.GunDefs(g.Tpl).Count(d => ZombiesChallenges.GunLive(g.Tpl, d, out _) >= d.Goal);
            ZombiesMastery.Gun open = _gunPageTpl != null ? guns.FirstOrDefault(g => g.Tpl == _gunPageTpl) : null;
            if (open != null)
            {
                DrawGunOpen(area, open, ZombiesChallenges.GunDefs(open.Tpl), DoneOf(open), k);
                return;
            }
            Event e = Event.current;
            // The classes across the top
            var classes = new List<(string id, string label)> { ("", "ALL") };
            foreach (var c in GunClassNames)
                if (guns.Any(g => g.Class == c.id))
                    classes.Add(c);
            if (guns.Any(g => !GunClassNames.Any(c => c.id == g.Class)))
                classes.Add(("other", "OTHER"));
            float tabX = area.x, tabW = Mathf.Min(150f * k, (area.width - (classes.Count - 1) * 8f * k) / classes.Count);
            foreach (var c in classes)
            {
                if (Toggle(new Rect(tabX, area.y, tabW, 34f * k), c.label, _gunPageClass == c.id, k))
                {
                    _gunPageClass = c.id;
                    _gunListScroll = Vector2.zero;
                }
                tabX += tabW + 8f * k;
            }
            guns = guns.Where(g => _gunPageClass == "" || (_gunPageClass == "other" ? !GunClassNames.Any(c => c.id == g.Class) : g.Class == _gunPageClass)).ToList();
            // The guns: a card each, its chalk outline, its name and how many of its nine are done
            var grid = new Rect(area.x, area.y + 48f * k, area.width, area.height - 48f * k);
            const int cols = 4;
            float gap = 14f * k, cw = (grid.width - 20f * k - (cols - 1) * gap) / cols, ch = 168f * k;
            int rows = (guns.Count + cols - 1) / cols;
            _gunListScroll = GUI.BeginScrollView(grid, _gunListScroll, new Rect(0f, 0f, grid.width - 20f * k, rows * (ch + gap)), false, true);
            for (int i = 0; i < guns.Count; i++)
            {
                ZombiesMastery.Gun g = guns[i];
                var r = new Rect((i % cols) * (cw + gap), (i / cols) * (ch + gap), cw, ch);
                int done = DoneOf(g);
                // This gun's own (the War Machine has no headshot ones)
                List<ZombiesChallenges.GunCh> gd = ZombiesChallenges.GunDefs(g.Tpl);
                bool all = done == gd.Count, over = r.Contains(e.mousePosition);
                Fill(r, over ? new Color(1f, 1f, 1f, 0.09f) : new Color(1f, 1f, 1f, 0.035f));
                Fill(new Rect(r.x, r.y, r.width, 3f * k), all ? ZombiesUi.Ready : over ? ZombiesUi.Red : new Color(1f, 1f, 1f, 0.12f));
                if (all)
                    Outline(r, ZombiesUi.Ready, 2f * k);
                else if (over)
                    Outline(r, new Color(0.8f, 0.1f, 0.06f, 0.7f), 1.5f * k);
                // The chalk outline, the gun's name under it
                Texture2D chalk = ChalkOf(g);
                var pic = new Rect(r.x + 16f * k, r.y + 14f * k, r.width - 32f * k, ch - 72f * k);
                if (chalk != null && e.type == EventType.Repaint)
                {
                    Color was = GUI.color;
                    GUI.color = all ? new Color(0.75f, 1f, 0.75f, 1f) : new Color(1f, 1f, 1f, over ? 1f : 0.85f);
                    GUI.DrawTexture(pic, chalk, ScaleMode.ScaleToFit);
                    GUI.color = was;
                }
                _label.fontSize = Mathf.RoundToInt(18f * k);
                _label.alignment = TextAnchor.MiddleLeft;
                _label.normal.textColor = all ? ZombiesUi.Ready : Color.white;
                FitLabel(new Rect(r.x + 14f * k, r.yMax - 52f * k, r.width - 90f * k, 26f * k), g.Name.ToUpperInvariant(), _label);
                _label.alignment = TextAnchor.MiddleRight;
                _label.normal.textColor = all ? ZombiesUi.Ready : done > 0 ? ZombiesUi.Gold : ZombiesUi.Dim;
                GUI.Label(new Rect(r.xMax - 84f * k, r.yMax - 52f * k, 70f * k, 26f * k), $"{done}/{gd.Count}", _label);
                // Its nine as pips
                float pipW = (r.width - 28f * k - (gd.Count - 1) * 3f * k) / gd.Count;
                for (int d = 0; d < gd.Count; d++)
                {
                    long live = ZombiesChallenges.GunLive(g.Tpl, gd[d], out _);
                    var pip = new Rect(r.x + 14f * k + d * (pipW + 3f * k), r.yMax - 18f * k, pipW, 6f * k);
                    Fill(pip, new Color(1f, 1f, 1f, 0.1f));
                    float f = Mathf.Clamp01(live / (float)Mathf.Max(1, gd[d].Goal));
                    Fill(new Rect(pip.x, pip.y, pip.width * f, pip.height), f >= 1f ? ZombiesUi.Ready : ZombiesUi.Red);
                }
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    _gunPageTpl = g.Tpl;
                    _gunCardScroll = Vector2.zero;
                    ZombiesUi.Sound("select");
                }
            }
            GUI.EndScrollView();
            _label.alignment = TextAnchor.MiddleCenter;
            _small.alignment = TextAnchor.MiddleCenter;
        }

        // One gun opened: back to the guns, its chalk outline and progress, its nine challenges
        private void DrawGunOpen(Rect area, ZombiesMastery.Gun sel, List<ZombiesChallenges.GunCh> defs, int doneCount, float k)
        {
            Event e = Event.current;
            if (GUI.Button(new Rect(area.x, area.y, 200f * k, 36f * k), "\u25C2  ALL GUNS", _toggleStyle ?? _button)
                || e.type == EventType.KeyDown && (e.keyCode == KeyCode.Backspace))
            {
                _gunPageTpl = null;
                ZombiesUi.Sound("back");
                if (e.type == EventType.KeyDown)
                    e.Use();
                return;
            }
            // The header: chalk, name, n of 9 and a bar
            var head = new Rect(area.x, area.y + 46f * k, area.width, 110f * k);
            Fill(head, new Color(1f, 1f, 1f, 0.035f));
            Texture2D chalk = ChalkOf(sel);
            var pic = new Rect(head.x + 16f * k, head.y + 10f * k, 420f * k, head.height - 20f * k);
            if (chalk != null && e.type == EventType.Repaint)
                GUI.DrawTexture(pic, chalk, ScaleMode.ScaleToFit);
            float hx = pic.xMax + 30f * k, hw = head.xMax - 20f * k - hx;
            _value.fontSize = Mathf.RoundToInt(34f * k);
            _value.alignment = TextAnchor.MiddleLeft;
            _value.normal.textColor = Color.white;
            FitLabel(new Rect(hx, head.y + 12f * k, hw * 0.7f, 44f * k), sel.Name.ToUpperInvariant(), _value);
            _value.alignment = TextAnchor.MiddleRight;
            _value.normal.textColor = doneCount == defs.Count ? ZombiesUi.Ready : ZombiesUi.Gold;
            GUI.Label(new Rect(hx + hw * 0.6f, head.y + 12f * k, hw * 0.4f, 44f * k), $"{doneCount} / {defs.Count}", _value);
            _value.alignment = TextAnchor.MiddleCenter;
            var hb = new Rect(hx, head.y + 64f * k, hw, 10f * k);
            Fill(hb, new Color(1f, 1f, 1f, 0.1f));
            Fill(new Rect(hb.x, hb.y, hb.width * doneCount / Mathf.Max(1, defs.Count), hb.height), doneCount == defs.Count ? ZombiesUi.Ready : ZombiesUi.Red);
            _small.fontSize = Mathf.RoundToInt(14f * k);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Dim;
            FitLabel(new Rect(hx, head.y + 78f * k, hw, 24f * k), "Each one unlocks a camo for this gun only  ·  kills and headshots with it count, in every match", _small);
            _small.alignment = TextAnchor.MiddleCenter;

            // Its nine
            var cards = new Rect(area.x, head.yMax + 14f * k, area.width, area.yMax - head.yMax - 14f * k);
            const int cols = 3;
            float gap = 12f * k, cw = (cards.width - 20f * k - (cols - 1) * gap) / cols, ch = 112f * k;
            int rows = (defs.Count + cols - 1) / cols;
            _gunCardScroll = GUI.BeginScrollView(cards, _gunCardScroll, new Rect(0f, 0f, cards.width - 20f * k, rows * (ch + gap)), false, true);
            for (int i = 0; i < defs.Count; i++)
            {
                ZombiesChallenges.GunCh d = defs[i];
                var r = new Rect((i % cols) * (cw + gap), (i / cols) * (ch + gap), cw, ch);
                long live = ZombiesChallenges.GunLive(sel.Tpl, d, out _);
                bool done = live >= d.Goal;
                Fill(r, done ? new Color(0.25f, 0.55f, 0.25f, 0.16f) : new Color(1f, 1f, 1f, 0.04f));
                if (done)
                    Outline(r, ZombiesUi.Ready, 2f * k);
                ZombiesMastery.Camo camo = ZombiesMastery.CamoById(d.Camo);
                var cpic = new Rect(r.x + 10f * k, r.y + 10f * k, ch - 20f * k, ch - 20f * k);
                if (camo != null && e.type == EventType.Repaint)
                {
                    Color was = GUI.color;
                    GUI.color = done ? Color.white : new Color(0.55f, 0.55f, 0.55f, 1f);
                    GUI.DrawTexture(cpic, ZombiesMastery.Picture(camo, true));
                    GUI.color = was;
                }
                float tx = cpic.xMax + 12f * k, tw2 = r.xMax - 10f * k - tx;
                _label.fontSize = Mathf.RoundToInt(18f * k);
                _label.alignment = TextAnchor.UpperLeft;
                _label.normal.textColor = done ? ZombiesUi.Ready : ZombiesUi.Ink;
                // Shrunk to fit beside PIN (MARKSMAN III's numeral was cut off: user, 2026-11-27)
                FitLabel(new Rect(tx, r.y + 5f * k, tw2 - 80f * k, 30f * k), d.Name.ToUpperInvariant(), _label);
                _small.fontSize = Mathf.RoundToInt(13f * k);
                _small.alignment = TextAnchor.UpperLeft;
                _small.wordWrap = true;
                _small.normal.textColor = ZombiesUi.Dim;
                GUI.Label(new Rect(tx, r.y + 32f * k, tw2, 34f * k), d.Desc(sel.Name), _small);
                _small.wordWrap = false;
                var bar = new Rect(tx, r.yMax - 40f * k, tw2, 9f * k);
                Fill(bar, new Color(1f, 1f, 1f, 0.08f));
                Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(live / (float)d.Goal), bar.height), done ? ZombiesUi.Ready : ZombiesUi.Red);
                _small.alignment = TextAnchor.MiddleLeft;
                _small.normal.textColor = done ? ZombiesUi.Ready : ZombiesUi.Gold;
                FitLabel(new Rect(tx, r.yMax - 27f * k, tw2 - 90f * k, 20f * k), "CAMO: " + (d.CamoName ?? "").ToUpperInvariant(), _small);
                _small.alignment = TextAnchor.MiddleRight;
                _small.normal.textColor = done ? ZombiesUi.Ready : ZombiesUi.Ink;
                GUI.Label(new Rect(tx, r.yMax - 27f * k, tw2, 20f * k), done ? "DONE" : $"{live:N0} / {d.Goal:N0}", _small);
                if (!done)
                {
                    string key = ZombiesChallenges.GunPinKey(sel.Tpl, d.Id);
                    bool pinned = ZombiesChallenges.Pinned == key;
                    if (pinned)
                        Outline(r, ZombiesUi.Gold, 2f * k);
                    if (GUI.Button(new Rect(r.xMax - 74f * k, r.y + 6f * k, 66f * k, 24f * k), pinned ? "PINNED" : "PIN", pinned ? (_toggleOn ?? _button) : (_toggleStyle ?? _button)))
                    {
                        ZombiesChallenges.Pinned = pinned ? "" : key;
                        ZombiesUi.Sound(pinned ? "back" : "toggle");
                    }
                }
            }
            GUI.EndScrollView();
            _label.alignment = TextAnchor.MiddleCenter;
            _small.alignment = TextAnchor.MiddleCenter;
        }

        private void DrawPrestige(Rect box, float k)
        {
            if (!ZombiesLevel.Known && !ZombiesLab.Busy && Time.unscaledTime > _nextLevelAsk)
            {
                _nextLevelAsk = Time.unscaledTime + 5f;
                ZombiesLab.Ask("state");
            }
            float t = Time.unscaledTime;
            int p = ZombiesLevel.Prestige, lv = ZombiesLevel.Level;
            if (_viewPrestige < 0)
                _viewPrestige = p;
            int v = Mathf.Clamp(_viewPrestige, 0, ZombiesLevel.MaxPrestige);
            ZombiesLevel.LevelOf(ZombiesLevel.Xp, out long into);
            Color accent = PrestigeColour[v];
            bool paint = Event.current.type == EventType.Repaint;

            // ---- The panel's own life: a wash and embers in the shown prestige's colour (clipped to the panel)
            var area = new Rect(box.x + 8f * k, box.y + 180f * k, box.width - 16f * k, box.height - 260f * k);
            GUI.BeginGroup(area);
            if (paint)
            {
                Color was = GUI.color;
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.1f);
                GUI.Box(new Rect(-area.width * 0.2f, -area.height * 0.4f, area.width * 1.4f, area.height * 1.3f), GUIContent.none, ZombiesUi.Style(ZombiesUi.Soft));
                for (int i = 0; i < 46; i++)
                {
                    float fx = Mathf.Repeat(i * 0.6180339f, 1f), speed = 0.035f + 0.04f * Mathf.Repeat(i * 0.377f, 1f);
                    float fy = Mathf.Repeat(t * speed + i * 0.271f, 1f);
                    float x = fx * area.width + Mathf.Sin(t * 0.7f + i) * 14f * k, y = area.height * (1f - fy);
                    float size = (2f + 3f * Mathf.Repeat(i * 0.913f, 1f)) * k;
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.6f * Mathf.Sin(fy * Mathf.PI));
                    GUI.DrawTexture(new Rect(x, y, size, size), _white);
                }
                GUI.color = was;
            }
            GUI.EndGroup();

            // ---- The badges: the one before (click to page back), the one shown, the one after (click to page on)
            float top = box.y + 196f * k, cx = box.center.x;
            float big = 170f * k, small = 104f * k, gap = 300f * k;
            var cur = new Rect(cx - big / 2f, top, big, big);
            Glow(cur, new Color(accent.r, accent.g, accent.b, 0.4f), k);
            Draw(cur, ZombiesLevel.Icon(v), v <= p ? 1f : 0.45f);
            if (v > 0)
            {
                var prev = new Rect(cx - gap - small / 2f, top + (big - small) / 2f, small, small);
                Glow(prev, new Color(PrestigeColour[v - 1].r, PrestigeColour[v - 1].g, PrestigeColour[v - 1].b, v - 1 <= p ? 0.35f : 0.1f), k);
                Draw(prev, ZombiesLevel.Icon(v - 1), v - 1 <= p ? 1f : 0.3f);
                Caption(new Rect(prev.x - 60f * k, prev.yMax + 8f * k, prev.width + 120f * k, 24f * k), "◀  " + ZombiesLevel.PrestigeNames[v - 1].ToUpperInvariant(), PrestigeColour[v - 1], 15f, k);
                if (GUI.Button(new Rect(prev.x - 60f * k, prev.y, prev.width + 120f * k, prev.height + 34f * k), GUIContent.none, GUIStyle.none))
                {
                    _viewPrestige = v - 1;
                    ZombiesUi.Sound("select");
                }
            }
            if (v < ZombiesLevel.MaxPrestige)
            {
                var next = new Rect(cx + gap - small / 2f, top + (big - small) / 2f, small, small);
                bool open = v + 1 <= p;
                bool ready = v + 1 == p + 1 && ZombiesLevel.CanPrestige;
                if (ready)
                    Glow(next, new Color(PrestigeColour[v + 1].r, PrestigeColour[v + 1].g, PrestigeColour[v + 1].b, 0.3f + 0.15f * Mathf.Sin(t * 3f)), k);
                Draw(next, ZombiesLevel.Icon(v + 1), open || ready ? 1f : 0.25f);
                Caption(new Rect(next.x - 60f * k, next.yMax + 8f * k, next.width + 120f * k, 24f * k), ZombiesLevel.PrestigeNames[v + 1].ToUpperInvariant() + "  ▶",
                    open || ready ? PrestigeColour[v + 1] : ZombiesUi.Faint, 15f, k);
                if (ready)
                    NewTag(new Rect(next.xMax - 30f * k, next.y - 6f * k, 60f * k, 22f * k), k);
                if (GUI.Button(new Rect(next.x - 60f * k, next.y, next.width + 120f * k, next.height + 34f * k), GUIContent.none, GUIStyle.none))
                {
                    _viewPrestige = v + 1;
                    ZombiesUi.Sound("select");
                }
            }
            Caption(new Rect(cx - 300f * k, top + big + 8f * k, 600f * k, 34f * k), ZombiesLevel.PrestigeNames[v].ToUpperInvariant(), accent, 24f, k);
            // What the shown prestige is to the player
            _value.fontSize = Mathf.RoundToInt(44f * k);
            _value.normal.textColor = Color.white;
            string state = v == p && ZombiesLevel.IsMax(lv, p) ? "LEVEL " + ZombiesLevel.RainbowRich("MAX")
                : v == p ? $"LEVEL <color=#{ColorUtility.ToHtmlStringRGB(accent)}>{lv}</color>"
                : v < p ? "<color=#9a948c>COMPLETED</color>"
                : v == p + 1 && ZombiesLevel.CanPrestige ? $"<color=#{ColorUtility.ToHtmlStringRGB(accent)}>READY TO ENTER</color>"
                : "<color=#6a665f>LOCKED</color>";
            GUI.Label(new Rect(box.x, top + big + 40f * k, box.width, 56f * k), state, _value);
            _value.fontSize = Mathf.RoundToInt(34f * k);
            // Entering the next prestige: on its own page, once level 25 is reached
            if (v == p + 1 && ZombiesLevel.CanPrestige)
            {
                var enter = new Rect(cx - 170f * k, top + big + 100f * k, 340f * k, 50f * k);
                Glow(enter, new Color(accent.r, accent.g, accent.b, 0.3f + 0.2f * Mathf.Sin(t * 3f)), k * 0.5f);
                if (GUI.Button(enter, $"ENTER {ZombiesLevel.PrestigeNames[v].ToUpperInvariant()}", _button))
                {
                    _askPrestige = true;
                    ZombiesUi.Sound("select");
                }
            }
            else if (v > p)
            {
                _small.fontSize = Mathf.RoundToInt(17f * k);
                _small.normal.textColor = ZombiesUi.Faint;
                GUI.Label(new Rect(box.x, top + big + 100f * k, box.width, 26f * k),
                    v == p + 1 ? $"Reach level {ZombiesLevel.MaxLevel} in {ZombiesLevel.PrestigeNames[p]} to enter it." : $"Enter {ZombiesLevel.PrestigeNames[v - 1]} first.", _small);
            }

            // ---- A card per prestige: its colour along the top, its rewards, its camo
            float listTop = top + big + 150f * k, colW = (box.width - 48f * k) / (ZombiesLevel.MaxPrestige + 1), cardH = box.yMax - 200f * k - listTop;
            for (int i = 0; i <= ZombiesLevel.MaxPrestige; i++)
            {
                bool reached = i <= p, shown = i == v;
                Color c = PrestigeColour[i];
                var col = new Rect(box.x + 24f * k + i * colW, listTop, colW - 10f * k, cardH);
                bool hover = col.Contains(Event.current.mousePosition);
                if (hover || shown)
                    col.y -= 4f * k;
                if (shown)
                    Glow(col, new Color(c.r, c.g, c.b, 0.22f), k * 0.4f);
                Fill(col, new Color(0.06f, 0.055f, 0.05f, 0.92f));
                Fill(col, new Color(c.r, c.g, c.b, shown ? 0.14f : reached ? 0.06f : 0.02f));
                Fill(new Rect(col.x, col.y, col.width, 4f * k), new Color(c.r, c.g, c.b, reached ? 1f : 0.35f));
                if (shown)
                {
                    // An outline round the shown one
                    Fill(new Rect(col.x, col.y, 2f * k, col.height), c);
                    Fill(new Rect(col.xMax - 2f * k, col.y, 2f * k, col.height), c);
                    Fill(new Rect(col.x, col.yMax - 2f * k, col.width, 2f * k), c);
                }
                Draw(new Rect(col.x + 10f * k, col.y + 14f * k, 42f * k, 42f * k), ZombiesLevel.Icon(i), reached ? 1f : 0.35f);
                _label.fontSize = Mathf.RoundToInt(16f * k);
                _label.alignment = TextAnchor.MiddleLeft;
                _label.normal.textColor = reached ? c : ZombiesUi.Faint;
                GUI.Label(new Rect(col.x + 58f * k, col.y + 14f * k, col.width - 60f * k, 42f * k), ZombiesLevel.PrestigeNames[i].ToUpperInvariant(), _label);
                _small.fontSize = Mathf.RoundToInt(15f * k);
                _small.alignment = TextAnchor.UpperLeft;
                _small.wordWrap = true;
                _small.normal.textColor = reached ? ZombiesUi.Ink : ZombiesUi.Faint;
                float ry = col.y + 66f * k;
                Texture2D camo = ZombiesLevel.CamoSwatch(i);
                // The camo strip at the card's foot says the camo; the levels past 25 go without saying (user,
                // 2026-11-28: the text ran onto the camo strip)
                var rewards = ZombiesLevel.PrestigeRewards[i].Where(reward =>
                    !(reward.EndsWith(" camo") || reward.Contains("camo (") || reward.Contains(" camo: ") || reward.StartsWith("Levels on past"))).ToList();
                // Smaller text until it all fits above the camo strip (user, 2026-12-02: prestige V's last line ran under it)
                float room = (camo != null ? col.yMax - 62f * k - 6f * k : col.yMax - 8f * k) - ry;
                for (int size = Mathf.RoundToInt(15f * k); size >= Mathf.RoundToInt(11f * k); size--)
                {
                    _small.fontSize = size;
                    if (rewards.Sum(reward => _small.CalcHeight(new GUIContent("• " + reward), col.width - 20f * k) + 4f * k) <= room)
                        break;
                }
                foreach (string reward in rewards)
                {
                    float h = _small.CalcHeight(new GUIContent("• " + reward), col.width - 20f * k);
                    GUI.Label(new Rect(col.x + 10f * k, ry, col.width - 20f * k, h), "• " + reward, _small);
                    ry += h + 4f * k;
                }
                if (camo != null)
                {
                    var sw = new Rect(col.x + 8f * k, col.yMax - 62f * k, col.width - 16f * k, 54f * k);
                    if (paint)
                    {
                        Color was = GUI.color;
                        GUI.color = reached ? Color.white : new Color(1f, 1f, 1f, 0.35f);
                        GUI.DrawTextureWithTexCoords(sw, camo, new Rect(0f, 0f, sw.width / sw.height * 0.5f, 0.5f));
                        GUI.color = was;
                    }
                    Fill(new Rect(sw.x, sw.y, sw.width, 18f * k), new Color(0f, 0f, 0f, 0.55f));
                    _small.fontSize = Mathf.RoundToInt(12f * k);
                    _small.alignment = TextAnchor.MiddleLeft;
                    _small.normal.textColor = reached ? Color.white : ZombiesUi.Faint;
                    GUI.Label(new Rect(sw.x + 6f * k, sw.y, sw.width, 18f * k), "PRESTIGE CAMO: " + (ZombiesMastery.PrestigeCamo(i)?.Name.ToUpperInvariant() ?? ""), _small);
                }
                _small.alignment = TextAnchor.MiddleCenter;
                if (GUI.Button(col, GUIContent.none, GUIStyle.none) && i != v)
                {
                    _viewPrestige = i;
                    ZombiesUi.Sound("select");
                }
            }
            _label.alignment = TextAnchor.MiddleCenter;

            // ---- The XP bar: orange, fills smoothly, a tick every 10%
            float barY = box.yMax - 132f * k;
            bool top25 = lv >= ZombiesLevel.MaxLevelFor(p);
            bool atMax = ZombiesLevel.IsMax(lv, p);
            float frac = atMax ? ZombiesLevel.OverflowFrac : top25 ? 1f : into / (float)ZombiesLevel.Step(lv);
            _shownXpFrac = _shownXpFrac < 0f ? frac : Mathf.Lerp(_shownXpFrac, frac, 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
            var bar = new Rect(box.x + 60f * k, barY, box.width - 120f * k, 18f * k);
            Fill(new Rect(bar.x - 2f * k, bar.y - 2f * k, bar.width + 4f * k, bar.height + 4f * k), new Color(0f, 0f, 0f, 0.6f));
            Fill(bar, new Color(1f, 1f, 1f, 0.08f));
            var filled = new Rect(bar.x, bar.y, bar.width * _shownXpFrac, bar.height);
            Fill(filled, Orange);
            Fill(new Rect(filled.x, filled.y, filled.width, filled.height * 0.4f), new Color(1f, 0.85f, 0.5f, 0.35f));
            for (int i = 1; i < 10; i++)
                Fill(new Rect(bar.x + bar.width * i / 10f, bar.y, 1.5f * k, bar.height), new Color(0f, 0f, 0f, 0.35f));
            _small.fontSize = Mathf.RoundToInt(19f * k);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = Color.white;
            GUI.Label(new Rect(bar.x, bar.y - 32f * k, bar.width * 0.6f, 28f * k),
                ZombiesLevel.IsMax(lv, p) ? ZombiesLevel.RainbowRich("MAX LEVEL") + ": THE VERY TOP"
                : top25 ? $"LEVEL {lv}: THE TOP OF {ZombiesLevel.PrestigeNames[p].ToUpperInvariant()}"
                    : $"LEVEL {lv}  →  {lv + 1}" + (p >= ZombiesLevel.MaxPrestige && lv >= ZombiesLevel.MaxLevel ? $"   (+{ZombiesLevel.PointsPastTop} DR. K POINTS)" : ""), _small);
            _small.alignment = TextAnchor.MiddleRight;
            _small.normal.textColor = Orange;
            GUI.Label(new Rect(bar.x + bar.width * 0.4f, bar.y - 32f * k, bar.width * 0.6f, 28f * k),
                atMax ? $"{ZombiesLevel.Overflow % ZombiesLevel.OverflowStep:N0} / {ZombiesLevel.OverflowStep:N0} XP   (+{ZombiesLevel.PointsPastTop} DR. K POINTS PER LEVEL)"
                : top25 ? (ZombiesLevel.CanPrestige ? $"{ZombiesLevel.PrestigeNames[p + 1].ToUpperInvariant()} IS READY ▶" : "") : $"{into:N0} / {ZombiesLevel.Step(lv):N0} XP   ({ZombiesLevel.Step(lv) - into:N0} to go)", _small);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Faint;
            _small.fontSize = Mathf.RoundToInt(16f * k);
            GUI.Label(new Rect(bar.x, bar.yMax + 6f * k, bar.width, 24f * k), "XP earned in zombies matches counts towards levelling up.", _small);
            _small.alignment = TextAnchor.MiddleCenter;
        }

        // ---------- Customise (user, 2026-11-26: "in the customise menu ... shift click guns to apply camos to certain ones") ----------

        private static ZombiesMastery.Camo _custCamo;
        private static bool _custNone;
        // Customise's camos: false = the standard camo, true = the one worn once Pack-a-Punched (user, 2026-11-28)
        private static bool _papSlot;

        // Picked camo: an outline round its tile (not the whole tile filled red: user, 2026-11-26)
        private void Outline(Rect r, Color c, float w)
        {
            Fill(new Rect(r.x, r.y, r.width, w), c);
            Fill(new Rect(r.x, r.yMax - w, r.width, w), c);
            Fill(new Rect(r.x, r.y, w, r.height), c);
            Fill(new Rect(r.xMax - w, r.y, w, r.height), c);
        }

        private void DrawCustomise(float k)
        {
            bool buying = _buyPart.path != null;
            GUI.enabled = !buying;
            ZombiesUi.ImguiDim(0.6f);
            float w = 1500f * k, h = 990f * k;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(r);
            _title.fontSize = Mathf.RoundToInt(38f * k);
            GUI.Label(new Rect(r.x, r.y + 16f * k, w, 50f * k), "CUSTOMISE WEAPONS", _title);
            _title.fontSize = Mathf.RoundToInt(48f * k);
            _small.fontSize = Mathf.RoundToInt(17f * k);
            _small.alignment = TextAnchor.MiddleCenter;
            _small.normal.textColor = ZombiesUi.Dim;
            GUI.Label(new Rect(r.x, r.y + 64f * k, w, 26f * k), "Click a gun to pick it, shift-click to pick more. A camo goes on every picked gun that has unlocked it.", _small);
            List<ZombiesMastery.Gun> guns = ZombiesMastery.Guns();
            Event e = Event.current;

            // ---- The guns
            var list = new Rect(r.x + 24f * k, r.y + 140f * k, 400f * k, h - 230f * k);
            if (GUI.Button(new Rect(list.x, r.y + 100f * k, 196f * k, 34f * k), "PICK ALL", _toggleStyle ?? _button))
            {
                _picked.Clear();
                // Never the wonder weapons: nothing to put on them (user, 2026-11-27)
                foreach (ZombiesMastery.Gun g in guns)
                    if (g.Class != "wonder" && !ZombiesMastery.IsWonder(g.Tpl))
                        _picked.Add(g.Tpl);
                if (_selected != null && ZombiesMastery.IsWonder(_selected))
                    _selected = _picked.FirstOrDefault();
            }
            if (GUI.Button(new Rect(list.x + 204f * k, r.y + 100f * k, 196f * k, 34f * k), "PICK NONE", _toggleStyle ?? _button))
                _picked.Clear();
            Fill(list, new Color(1f, 1f, 1f, 0.03f));
            float rowH = 40f * k, headH = 32f * k, inner = 0f;
            string cls = null;
            foreach (ZombiesMastery.Gun g in guns)
            {
                if (g.Class != cls)
                {
                    cls = g.Class;
                    inner += headH;
                }
                inner += rowH;
            }
            _pickScroll = GUI.BeginScrollView(list, _pickScroll, new Rect(0f, 0f, list.width - 20f * k, inner), false, false);
            float y = 0f;
            cls = null;
            foreach (ZombiesMastery.Gun g in guns)
            {
                if (g.Class != cls)
                {
                    cls = g.Class;
                    GUI.Label(new Rect(8f * k, y, list.width, headH), ZombiesMastery.ClassName(cls), _headStyle ?? _label);
                    y += headH;
                }
                var row = new Rect(4f * k, y, list.width - 28f * k, rowH - 4f * k);
                bool on = _picked.Contains(g.Tpl);
                Fill(row, on ? new Color(0.75f, 0.12f, 0.08f, 0.8f) : row.Contains(e.mousePosition) ? new Color(1f, 1f, 1f, 0.08f) : new Color(1f, 1f, 1f, 0.03f));
                Fill(new Rect(row.x + 8f * k, row.y + row.height / 2f - 8f * k, 16f * k, 16f * k), on ? Color.white : new Color(1f, 1f, 1f, 0.2f));
                _label.fontSize = Mathf.RoundToInt(16f * k);
                _label.alignment = TextAnchor.MiddleLeft;
                _label.normal.textColor = on ? Color.white : ZombiesUi.Ink;
                GUI.Label(new Rect(row.x + 34f * k, row.y, row.width - 120f * k, row.height), g.Name.ToUpperInvariant(), _label);
                ZombiesMastery.Camo worn = ZombiesMastery.PickedCamo(g.Tpl), wornPap = ZombiesMastery.PapCamo(g.Tpl);
                if (worn != null && e.type == EventType.Repaint)
                    GUI.DrawTexture(new Rect(row.xMax - 34f * k, row.y + 4f * k, row.height - 8f * k, row.height - 8f * k), ZombiesMastery.Picture(worn, true));
                // Its Pack-a-Punch camo beside it, with a gold edge
                if (wornPap != null && e.type == EventType.Repaint)
                {
                    var pr = new Rect(row.xMax - 34f * k - row.height, row.y + 4f * k, row.height - 8f * k, row.height - 8f * k);
                    Fill(new Rect(pr.x - 2f * k, pr.y - 2f * k, pr.width + 4f * k, pr.height + 4f * k), ZombiesUi.Gold);
                    GUI.DrawTexture(pr, ZombiesMastery.Picture(wornPap, true));
                }
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    // A wonder weapon is only ever looked at on its own: never part of a pick of several
                    bool wonderRow = g.Class == "wonder" || ZombiesMastery.IsWonder(g.Tpl);
                    if (e.shift && !wonderRow && !_picked.Any(ZombiesMastery.IsWonder))
                    {
                        if (!_picked.Remove(g.Tpl))
                            _picked.Add(g.Tpl);
                    }
                    else
                    {
                        _picked.Clear();
                        _picked.Add(g.Tpl);
                        // Another gun on its own: shown as it is, no camo picked (user, 2026-11-26)
                        _custCamo = null;
                        _custNone = false;
                        _tryCamo = null;
                    }
                    _selected = g.Tpl;
                    ZombiesUi.Sound("select");
                }
                y += rowH;
            }
            GUI.EndScrollView();
            _label.alignment = TextAnchor.MiddleCenter;

            // ---- The gun (the last one clicked) wearing the camo pointed at
            float rx = list.xMax + 24f * k, rw = r.xMax - 24f * k - rx;
            var view = new Rect(rx, r.y + 100f * k, rw, 330f * k);
            if (e.type == EventType.Repaint && ZombiesLabScene.Shared.Texture != null)
                GUI.DrawTexture(view, ZombiesLabScene.Shared.Texture, ScaleMode.ScaleAndCrop);
            ViewerInput(view, ZombiesLabScene.Shared);
            _small.fontSize = Mathf.RoundToInt(14f * k);
            _small.alignment = TextAnchor.LowerLeft;
            _small.normal.textColor = new Color(1f, 1f, 1f, 0.45f);
            GUI.Label(new Rect(view.x + 12f * k, view.yMax - 30f * k, view.width, 24f * k), "DRAG: TURN   ·   RIGHT-DRAG: MOVE   ·   SCROLL: ZOOM   ·   DOUBLE-CLICK: RESET", _small);
            _small.alignment = TextAnchor.MiddleCenter;

            // ---- Two boxes under the gun: CAMOS and ATTACHMENTS; the one picked opens below them (user, 2026-11-26:
            // "clicking on a gun should have boxes to pick attachments or camos ... that bottom bit below the gun cleaner")
            ZombiesMastery.Gun focus = guns.FirstOrDefault(g => g.Tpl == _selected);
            List<string> cats = focus == null ? new List<string>() : ZombiesMastery.AttachmentCategories(focus);
            bool canParts = focus != null && ZombiesMastery.CanCustomise(focus.Tpl);
            bool wonderGun = focus != null && (focus.Class == "wonder" || ZombiesMastery.IsWonder(focus.Tpl));
            float boxY = view.yMax + 12f * k, boxH = 64f * k, half = (rw - 12f * k) / 2f;
            float bottom = r.yMax - 76f * k - 30f * k;
            if (wonderGun)
            {
                // Wonder weapons: no camos, challenges or optics (user, 2026-11-27: "just needs text in the area below the
                // previewer saying not available on this weapon"); nothing half drawn under it
                _tryCamo = null;
                _custCamo = null;
                _custNone = false;
                var na = new Rect(rx, boxY, rw, bottom - boxY);
                Fill(na, new Color(1f, 1f, 1f, 0.03f));
                Outline(na, new Color(1f, 1f, 1f, 0.12f), 1.5f * k);
                _label.fontSize = Mathf.RoundToInt(26f * k);
                _label.alignment = TextAnchor.MiddleCenter;
                _label.normal.textColor = ZombiesUi.Ink;
                GUI.Label(new Rect(na.x, na.y + na.height / 2f - 40f * k, na.width, 40f * k), "NOT AVAILABLE ON THIS WEAPON", _label);
                _small.fontSize = Mathf.RoundToInt(16f * k);
                _small.alignment = TextAnchor.MiddleCenter;
                _small.normal.textColor = ZombiesUi.Dim;
                GUI.Label(new Rect(na.x, na.y + na.height / 2f + 4f * k, na.width, 30f * k),
                    "Wonder weapons keep their own look: no camos, challenges or optics. Their mastery pays bonus Dr. K points.", _small);
            }
            else
            {
            var camoBox = new Rect(rx, boxY, half, boxH);
            var partBox = new Rect(rx + half + 12f * k, boxY, half, boxH);
            ZombiesMastery.Camo wearing = focus != null ? ZombiesMastery.PickedCamo(focus.Tpl) : null;
            ZombiesMastery.Camo wearingPap = focus != null ? ZombiesMastery.PapCamo(focus.Tpl) : null;
            SectionBox(camoBox, "CAMOS", focus == null ? "Pick a gun" : wonderGun ? "Wonder weapons keep their own look"
                : $"On it: {wearing?.Name ?? "none"}   ·   Pack-a-Punched: {wearingPap?.Name ?? "PaP default"}", _custSection == 0,
                (_papSlot ? wearingPap : wearing) is ZombiesMastery.Camo sw ? ZombiesMastery.Picture(sw, true) : null, k, () =>
            {
                _custSection = 0;
                _partCat = null;
                _tryOptic = null;
            });
            // Optics only (user, 2026-11-27: "under attachments only mention scopes")
            ZombiesAttachments.Setup onGun = focus != null ? ZombiesAttachments.Equipped(focus.Build?.Id) : null;
            SectionBox(partBox, "OPTICS", ZombiesAttachments.Wip ? "WIP: coming in a later update" : focus == null ? "Pick a gun" : wonderGun ? "Wonder weapons take none"
                : cats.Count == 0 ? "No optic fits this gun without changing it" : !canParts ? $"Unlocks at mastery level {ZombiesMastery.CustomiseLevel}"
                : "On it: " + (onGun != null ? ZombiesAttachments.NameOf(onGun.Optic) : "iron sights"), _custSection == 1, null, k, () =>
            {
                // Parked for now (ZombiesAttachments.Wip)
                if (ZombiesAttachments.Wip)
                {
                    ZombiesUi.Sound("denied");
                    Note("Optics are a work in progress: coming in a later update.", true);
                    return;
                }
                if (focus != null && !wonderGun && cats.Count > 0 && !canParts)
                {
                    ZombiesUi.Sound("denied");
                    Note($"Unlocks at {focus.Name} mastery level {ZombiesMastery.CustomiseLevel}.", true);
                    return;
                }
                _custSection = 1;
                if (_partCat == null && cats.Count > 0)
                    _partCat = cats[0];
            });
            float cy = boxY + boxH + 14f * k;
            if (ZombiesAttachments.Wip)
                _custSection = 0;
            if (_custSection == 0)
            {
                ZombiesMastery.Camo hovered = null;
                bool hoveredAny = false;
                // Which camo is being picked: the gun's standard one, or the one it wears once Pack-a-Punched (user,
                // 2026-11-28: "allow players to choose a standard camo and pack a punch camo if they so wish")
                if (Toggle(new Rect(rx, cy, 200f * k, 36f * k), "STANDARD", !_papSlot, k) && _papSlot)
                {
                    _papSlot = false;
                    _custCamo = null;
                    _custNone = false;
                }
                if (Toggle(new Rect(rx + 210f * k, cy, 240f * k, 36f * k), "PACK-A-PUNCHED", _papSlot, k) && !_papSlot)
                {
                    _papSlot = true;
                    _custCamo = null;
                    _custNone = false;
                }
                _small.fontSize = Mathf.RoundToInt(14f * k);
                _small.alignment = TextAnchor.MiddleLeft;
                _small.normal.textColor = ZombiesUi.Dim;
                FitLabel(new Rect(rx + 464f * k, cy, rw - 470f * k, 36f * k), _papSlot
                    ? "the camo the gun wears once Pack-a-Punched  ·  PAP DEFAULT: the machine's own look"
                    : "the camo the gun wears before it's Pack-a-Punched", _small);
                _small.alignment = TextAnchor.MiddleCenter;
                cy += 46f * k;
                // No camo: its own button (user, 2026-11-26: "make no camo its own thing"); on the Pack-a-Punch side, the
                // machine's own look
                var noneR = new Rect(rx, cy, 220f * k, 40f * k);
                if (noneR.Contains(e.mousePosition))
                    hoveredAny = true;
                if (GUI.Button(noneR, _papSlot ? "PAP DEFAULT" : "NO CAMO", _toggleStyle ?? _button))
                {
                    _custNone = true;
                    _custCamo = null;
                    ZombiesUi.Sound("select");
                }
                if (_custNone)
                    Outline(noneR, ZombiesUi.Red, 3f * k);
                cy += 50f * k;
                // The camo categories (user, 2026-11-26: challenges bring many more camos)
                if (Toggle(new Rect(noneR.xMax + 20f * k, noneR.y, 260f * k, 40f * k), "MASTERY & PRESTIGE", _camoCat == 0, k))
                    _camoCat = 0;
                if (Toggle(new Rect(noneR.xMax + 290f * k, noneR.y, 200f * k, 40f * k), "CHALLENGES", _camoCat == 1, k))
                    _camoCat = 1;
                cy += 50f * k;
                float gx = rx, rowTop = cy, tw = 100f * k, th = tw + 40f * k;
                // The part of the scrolling grid on screen, in its own coordinates: IMGUI hands the scroll view the mouse
                // wherever it is, so tiles scrolled out of sight lit up (and tried themselves on the gun) under the mouse
                // while it turned the gun in the preview (user, 2026-11-28)
                var tileView = new Rect(-1e5f, -1e5f, 2e5f, 2e5f);
                // One camo's tile: its card, its name, and where the picked guns stand with it
                void Tile(ZombiesMastery.Camo c, Rect tr)
                {
                    bool chosen = c == _custCamo;
                    int have = _picked.Count(tpl => !ZombiesMastery.IsWonder(tpl) && ZombiesMastery.HasCamo(tpl, c));
                    bool seen = tileView.Contains(e.mousePosition);
                    bool over = seen && tr.Contains(e.mousePosition);
                    if (over)
                    {
                        hovered = c;
                        hoveredAny = true;
                    }
                    Fill(tr, over ? new Color(1f, 1f, 1f, 0.1f) : new Color(1f, 1f, 1f, 0.04f));
                    var pic = new Rect(tr.x + 6f * k, tr.y + 6f * k, tw - 12f * k, tw - 12f * k);
                    if (e.type == EventType.Repaint)
                    {
                        Color was = GUI.color;
                        GUI.color = have > 0 ? Color.white : new Color(0.45f, 0.45f, 0.45f, 1f);
                        GUI.DrawTexture(pic, ZombiesMastery.Picture(c, true));
                        GUI.color = was;
                    }
                    if (chosen)
                        Outline(tr, ZombiesUi.Red, 3f * k);
                    _small.fontSize = Mathf.RoundToInt(12f * k);
                    _small.alignment = TextAnchor.MiddleCenter;
                    // With no gun ticked: a zombies challenge's camo is every gun's once it's done (the Glitter Blue tile said
                    // CHALLENGE in red though Quick Getaway was done: user, 2026-11-27)
                    bool everyGun = _picked.Count == 0 && (c.Challenge != null ? ZombiesChallenges.Done(c.Challenge) : c.Prestige > 0 && ZombiesLevel.Prestige >= c.Prestige);
                    _small.normal.textColor = have > 0 || everyGun ? ZombiesUi.Ink : ZombiesUi.Faint;
                    // Fitted inside the tile (RED ANODIZED HEX / DR. K'S PROTOTYPE ran over its edges: user, 2026-11-27)
                    FitLabel(new Rect(tr.x + 4f * k, pic.yMax + 2f * k, tw - 8f * k, 18f * k), c.Name.ToUpperInvariant(), _small);
                    _small.normal.textColor = everyGun || have == _picked.Count && have > 0 ? ZombiesUi.Ready : have > 0 ? ZombiesUi.Gold : ZombiesUi.Faint;
                    string unlockAt = c.Challenge != null ? (everyGun ? "UNLOCKED" : "CHALLENGE") : c.GunChallenge != null ? "GUN CHALLENGE"
                        : c.Prestige > 0 ? (everyGun ? "UNLOCKED" : ZombiesLevel.PrestigeNames[c.Prestige].ToUpperInvariant()) : $"MASTERY LV {c.Level}";
                    FitLabel(new Rect(tr.x + 4f * k, pic.yMax + 18f * k, tw - 8f * k, 18f * k),
                        _picked.Count == 0 ? unlockAt : have == 0 ? "NOT UNLOCKED" : _picked.Count == 1 ? "UNLOCKED" : $"{have} OF {_picked.Count}", _small);
                    // Out of sight under the mouse: an empty button (the same controls every event, nothing to press)
                    if (GUI.Button(seen ? tr : Rect.zero, GUIContent.none, GUIStyle.none))
                    {
                        if (have == 0 && (c.Challenge != null || c.GunChallenge != null))
                            Note(ChallengeOf(c), !(c.Challenge != null && ZombiesChallenges.Done(c.Challenge)));
                        _custCamo = c;
                        _custNone = false;
                        ZombiesUi.Sound("select");
                    }
                }
                if (_camoCat == 0)
                {
                    // Mastery's then prestige's, nine to a row, scrolling down; only theirs (user, 2026-11-27: they ran off
                    // the page, and the gun challenges' camos had got in with them)
                    var sections = new List<(string head, List<ZombiesMastery.Camo> tiles)>();
                    foreach (bool prestige in new[] { false, true })
                        sections.Add((prestige ? "PRESTIGE CAMOS" : "MASTERY CAMOS",
                            ZombiesMastery.Camos.Where(c => c.Challenge == null && c.GunChallenge == null && (c.Prestige > 0) == prestige).ToList()));
                    const int perRow = 9;
                    float gw = Mathf.Min(tw, (rw - 18f * k - (perRow - 1) * 10f * k) / perRow);
                    float gh = gw + 40f * k, secHeadH = 32f * k;
                    float contentH = sections.Sum(sec => secHeadH + ((sec.tiles.Count + perRow - 1) / perRow) * (gh + 10f * k) + 8f * k);
                    var area = new Rect(rx, cy, rw, Mathf.Max(gh, bottom - cy - 4f * k));
                    _masteryScroll = GUI.BeginScrollView(area, _masteryScroll, new Rect(0f, 0f, rw - 18f * k, contentH), false, true);
                    tileView = new Rect(_masteryScroll.x, _masteryScroll.y, area.width - 18f * k, area.height);
                    float twWas = tw, thWas = th, sy = 0f;
                    tw = gw;
                    th = gh;
                    foreach (var sec in sections)
                    {
                        _label.alignment = TextAnchor.MiddleLeft;
                        GUI.Label(new Rect(0f, sy, 400f * k, 26f * k), sec.head, _headStyle ?? _label);
                        sy += secHeadH;
                        for (int i = 0; i < sec.tiles.Count; i++)
                            Tile(sec.tiles[i], new Rect((i % perRow) * (gw + 10f * k), sy + (i / perRow) * (gh + 10f * k), gw, gh));
                        sy += ((sec.tiles.Count + perRow - 1) / perRow) * (gh + 10f * k) + 8f * k;
                    }
                    tw = twWas;
                    th = thWas;
                    GUI.EndScrollView();
                }
                else
                {
                    // Zombies challenges' camos (every gun) or the gun's own (that gun only), nine to a row, scrolling down
                    // (user, 2026-11-26)
                    if (Toggle(new Rect(gx, rowTop - 4f * k, 240f * k, 32f * k), "ZOMBIES CHALLENGES", !_gunCamos, k))
                        _gunCamos = false;
                    if (Toggle(new Rect(gx + 250f * k, rowTop - 4f * k, 220f * k, 32f * k), "GUN CHALLENGES", _gunCamos, k))
                        _gunCamos = true;
                    _small.fontSize = Mathf.RoundToInt(14f * k);
                    _small.alignment = TextAnchor.MiddleLeft;
                    _small.normal.textColor = ZombiesUi.Dim;
                    FitLabel(new Rect(gx + 490f * k, rowTop - 4f * k, rw - 500f * k, 32f * k),
                        _gunCamos ? "this gun only, from kills and headshots with it  ·  click one to see its challenge" : "every gun, once its challenge is done  ·  click one to see its challenge", _small);
                    _small.alignment = TextAnchor.MiddleCenter;
                    List<ZombiesMastery.Camo> tiles = ZombiesMastery.Camos.Where(c => _gunCamos ? c.GunChallenge != null && (_selected == null || ZombiesChallenges.GunById(_selected, c.GunChallenge) != null) : c.Challenge != null).ToList();
                    cy = rowTop + 36f * k;
                    const int perRow = 9;
                    float gw = Mathf.Min(tw, (rw - 18f * k - (perRow - 1) * 10f * k) / perRow);
                    float gh = gw + 40f * k;
                    var area = new Rect(rx, cy, rw, Mathf.Max(gh, bottom - cy - 4f * k));
                    int rowsN = (tiles.Count + perRow - 1) / perRow;
                    var grid = new Rect(0f, 0f, rw - 18f * k, rowsN * (gh + 10f * k));
                    _camoScroll = GUI.BeginScrollView(area, _camoScroll, grid, false, true);
                    tileView = new Rect(_camoScroll.x, _camoScroll.y, area.width - 18f * k, area.height);
                    float twWas = tw, thWas = th;
                    tw = gw;
                    th = gh;
                    for (int i = 0; i < tiles.Count; i++)
                        Tile(tiles[i], new Rect((i % perRow) * (gw + 10f * k), (i / perRow) * (gh + 10f * k), gw, gh));
                    tw = twWas;
                    th = thWas;
                    GUI.EndScrollView();
                }
                cy = rowTop + 30f * k + th + 12f * k;
                // Pointed at: tried on the gun; else the chosen one (never on a wonder weapon)
                _tryCamo = ZombiesMastery.IsWonder(_selected) ? null : hoveredAny ? hovered : _custCamo;
            }
            else
            {
                // Its kinds of part across the top; the picked kind's slots and parts under them
                _tryCamo = ZombiesMastery.IsWonder(_selected) ? null : _custCamo;
                if (cats.Count == 0 || !canParts || wonderGun)
                {
                    _small.fontSize = Mathf.RoundToInt(16f * k);
                    _small.alignment = TextAnchor.MiddleLeft;
                    _small.normal.textColor = ZombiesUi.Faint;
                    GUI.Label(new Rect(rx, cy, rw, 44f * k), focus == null ? "Pick a gun to see what it can take." : wonderGun ? "Wonder weapons don't take optics."
                        : cats.Count == 0 ? "No optic fits this gun without changing the gun itself." : $"Optics unlock at {focus.Name} mastery level {ZombiesMastery.CustomiseLevel}.", _small);
                    _small.alignment = TextAnchor.MiddleCenter;
                }
                else
                {
                    _partCat = "Optic";
                    DrawOptics(new Rect(rx, cy, rw, bottom - cy), k);
                }
            }
            }
            // A note (what just happened, or why not) just above the bottom row
            bool showNote = _note != null && Time.unscaledTime - _noteAt < 6f;
            if (showNote)
            {
                _small.fontSize = Mathf.RoundToInt(16f * k);
                _small.alignment = TextAnchor.MiddleLeft;
                _small.normal.textColor = _noteBad ? new Color(1f, 0.45f, 0.4f) : ZombiesUi.Gold;
                GUI.Label(new Rect(rx, bottom + 2f * k, rw, 26f * k), _note, _small);
                _small.alignment = TextAnchor.MiddleCenter;
            }

            // ---- Keep the camo when Pack-a-Punched (each picked gun; others see the gun as its owner chose)
            if (_picked.Count > 0 && !_picked.Any(ZombiesMastery.IsWonder))
            {
                bool allKeep = _picked.All(ZombiesAttachments.KeepsCamo);
                var kr = new Rect(r.x + 280f * k, r.yMax - 76f * k, 380f * k, 54f * k);
                if (GUI.Button(kr, $"PAP KEEPS MY CAMO: {(allKeep ? "ON" : "OFF")}", allKeep ? (_toggleOn ?? _button) : (_toggleStyle ?? _button)))
                {
                    ZombiesUi.Sound("toggle");
                    ZombiesAttachments.KeepCamo(_picked.ToList(), !allKeep, (ok, why) =>
                        Note(ok ? (allKeep ? "Pack-a-Punch's look will replace the camo." : "The camo stays on when Pack-a-Punched.") : why, !ok));
                }
            }

            // ---- Apply, close
            int applyTo = _picked.Count(tpl => !ZombiesMastery.IsWonder(tpl) && (_custNone || _custCamo != null && ZombiesMastery.HasCamo(tpl, _custCamo)));
            GUI.enabled = applyTo > 0 && !ZombiesLab.Busy;
            Color wasA = GUI.color;
            if (applyTo > 0)
                GUI.color = new Color(1f, 0.85f, 0.4f);
            bool onlyWonder = _picked.Count > 0 && _picked.All(ZombiesMastery.IsWonder);
            string applyText = applyTo > 0 ? $"APPLY TO {applyTo} GUN{(applyTo == 1 ? "" : "S")}"
                : _picked.Count == 0 ? "PICK A GUN" : onlyWonder ? "WONDER WEAPONS KEEP THEIR LOOK" : _custCamo == null && !_custNone ? "PICK A CAMO" : "NOT UNLOCKED";
            if (GUI.Button(new Rect(r.xMax - 404f * k, r.yMax - 76f * k, 380f * k, 54f * k), applyText, _button))
            {
                string camoId = _custNone ? "" : _custCamo.Id;
                string tpls = string.Join(",", _picked.Where(tpl => !ZombiesMastery.IsWonder(tpl) && (_custNone || ZombiesMastery.HasCamo(tpl, _custCamo))));
                foreach (string tpl in tpls.Split(','))
                    if (!string.IsNullOrEmpty(camoId))
                        ZombiesMastery.See($"camo:{tpl}:{camoId}");
                // The Pack-a-Punch side: each gun's "|pap" pick (server MasteryRules.PapSuffix)
                bool papSide = _papSlot;
                string items = papSide ? string.Join(",", tpls.Split(',').Where(t => t.Length > 0).Select(t => t + ZombiesMastery.PapSuffix)) : tpls;
                string camoName = _custNone ? null : _custCamo.Name;
                ZombiesLab.Ask("camo", node: camoId, item: items, done: (ok, why) =>
                {
                    ZombiesUi.Sound(ok ? "toggle" : "denied");
                    string guns = $"{ZombiesLab.LastPaid} gun{(ZombiesLab.LastPaid == 1 ? "" : "s")}";
                    Note(!ok ? why : papSide ? (camoName == null ? $"Pack-a-Punch's own look back on {guns}." : $"{camoName} on {guns} once Pack-a-Punched.")
                        : $"{(camoName == null ? "Camo taken off" : camoName + " on")} {guns}.", !ok);
                });
            }
            GUI.color = wasA;
            GUI.enabled = true;
            if (GUI.Button(new Rect(r.x + 24f * k, r.yMax - 76f * k, 240f * k, 54f * k), "CLOSE", _button))
                CloseCustomise();
            GUI.enabled = true;
            if (buying)
                DrawBuyPart(k);
        }

        // The attachments of one category (user, 2026-11-26: "neaten and properly do the attachments menus ... a dovetail mount
        // with a rail on it then i cant put a scope on that rail"): on the left the slots, the gun's own and, under each part
        // put on, that part's own (a mount's optic, a buffer tube's stock, a thread adapter's muzzle device); on the right
        // what fits the slot picked, searchable, as tiles. Hover to try one on, click to put it on (or unlock it first:
        // Dr. K points, once for this gun and slot)
        private static string _partSearch = "";

        // Customise's challenge camos: the gun's own challenges (else the zombies ones)
        private static bool _gunCamos;
        private static Vector2 _masteryScroll;

        // A challenge camo's challenge, and how far along the picked gun (or you) are with it
        private static string ChallengeOf(ZombiesMastery.Camo c)
        {
            if (c.GunChallenge != null)
            {
                ZombiesMastery.Gun gun = ZombiesMastery.Guns().FirstOrDefault(g => g.Tpl == _selected);
                ZombiesChallenges.GunCh gc = gun != null ? ZombiesChallenges.GunById(gun.Tpl, c.GunChallenge) : null;
                if (gc == null || gun == null)
                    return $"{c.Name}: a gun challenge.";
                long live = ZombiesChallenges.GunLive(gun.Tpl, gc, out _);
                return $"{c.Name}: {gc.Name}. {gc.Desc(gun.Name)} ({Mathf.Min(live, gc.Goal):N0} / {gc.Goal:N0})";
            }
            ZombiesChallenges.Ch ch = ZombiesChallenges.All.FirstOrDefault(x => x.Id == c.Challenge);
            if (ch == null)
                return $"{c.Name}: a challenge camo.";
            return $"{c.Name}: {ch.Name}. {ch.Desc} ({Mathf.Min(ZombiesChallenges.Live(ch, out _), ch.Goal):N0} / {ch.Goal:N0})";
        }

        // Customise's open section under the gun: 0 the camos, 1 the attachments
        private static int _custSection;

        // One of the two boxes under the gun: its title, a line on what's there now, a swatch; picked: outlined in red
        private void SectionBox(Rect r, string title, string line, bool on, Texture2D swatch, float k, Action click)
        {
            Event e = Event.current;
            bool over = r.Contains(e.mousePosition);
            Fill(r, on ? new Color(0.6f, 0.08f, 0.05f, 0.45f) : over ? new Color(1f, 1f, 1f, 0.09f) : new Color(1f, 1f, 1f, 0.04f));
            Outline(r, on ? ZombiesUi.Red : new Color(1f, 1f, 1f, 0.15f), (on ? 3f : 1.5f) * k);
            float tx = r.x + 16f * k;
            if (swatch != null && e.type == EventType.Repaint)
            {
                GUI.DrawTexture(new Rect(r.xMax - r.height + 8f * k, r.y + 8f * k, r.height - 16f * k, r.height - 16f * k), swatch);
            }
            _label.fontSize = Mathf.RoundToInt(20f * k);
            _label.alignment = TextAnchor.UpperLeft;
            _label.normal.textColor = on ? Color.white : ZombiesUi.Ink;
            GUI.Label(new Rect(tx, r.y + 8f * k, r.width - 40f * k - r.height, 26f * k), title, _label);
            _small.fontSize = Mathf.RoundToInt(14f * k);
            _small.alignment = TextAnchor.UpperLeft;
            _small.normal.textColor = on ? ZombiesUi.Gold : ZombiesUi.Dim;
            GUI.Label(new Rect(tx, r.y + 36f * k, r.width - 40f * k - r.height, 22f * k), line, _small);
            _label.alignment = TextAnchor.MiddleCenter;
            _small.alignment = TextAnchor.MiddleCenter;
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && !on)
            {
                ZombiesUi.Sound("select");
                click?.Invoke();
            }
        }

        // The gun's sights (user, 2026-11-27): its iron sights, then every sight that fits it, red dots first, the mount it
        // needs included in the price. Pointed at: tried on in the viewer; click: put on, or buy
        private void DrawOptics(Rect area, float k)
        {
            ZombiesMastery.Gun gun = ZombiesMastery.Guns().FirstOrDefault(g => g.Tpl == _selected);
            Fill(area, new Color(0.04f, 0.035f, 0.03f, 0.95f));
            Outline(area, new Color(0.8f, 0.1f, 0.06f, 0.6f), 2f * k);
            if (gun == null)
                return;
            string gunId = gun.Build.Id;
            Event e = Event.current;
            List<ZombiesAttachments.Setup> setups = ZombiesAttachments.SetupsOf(gunId);
            ZombiesAttachments.Setup on = ZombiesAttachments.Equipped(gunId);
            _small.fontSize = Mathf.RoundToInt(14f * k);
            _small.alignment = TextAnchor.MiddleLeft;
            _small.normal.textColor = ZombiesUi.Dim;
            GUI.Label(new Rect(area.x + 12f * k, area.y + 8f * k, 80f * k, 30f * k), "SEARCH", _small);
            _partSearch = GUI.TextField(new Rect(area.x + 86f * k, area.y + 10f * k, 260f * k, 26f * k), _partSearch ?? "", 40);
            string q = (_partSearch ?? "").Trim().ToLowerInvariant();
            var entries = new List<ZombiesAttachments.Setup> { null };
            entries.AddRange(setups.Where(st => q.Length == 0 || (st.Name ?? "").ToLowerInvariant().Contains(q))
                .OrderBy(st => ZombiesAttachments.OwnsOptic(gunId, st.Optic) ? 0 : 1));
            FitLabel(new Rect(area.x + 360f * k, area.y + 8f * k, area.width - 372f * k, 30f * k),
                $"{setups.Count} SIGHT{(setups.Count == 1 ? "" : "S")}  ·  {ZombiesAttachments.PartCost:N0} DR. K POINTS EACH, ONCE, ANY MOUNT INCLUDED", _small);
            var grid = new Rect(area.x + 8f * k, area.y + 44f * k, area.width - 16f * k, area.height - 52f * k);
            const int cols = 4;
            float gap = 6f * k, tw = (grid.width - 18f * k - (cols - 1) * gap) / cols, th = 58f * k;
            int rows = (entries.Count + cols - 1) / cols;
            _partScroll = GUI.BeginScrollView(grid, _partScroll, new Rect(0f, 0f, grid.width - 18f * k, rows * (th + gap)), false, true);
            // Only what's on screen answers the mouse (as the camo grid: hidden rows lit up under it)
            bool partSeen = new Rect(_partScroll.x, _partScroll.y, grid.width - 18f * k, grid.height).Contains(e.mousePosition);
            string hover = null;
            for (int i = 0; i < entries.Count; i++)
            {
                ZombiesAttachments.Setup st = entries[i];
                var tr = new Rect((i % cols) * (tw + gap), (i / cols) * (th + gap), tw, th);
                bool isOn = st == null ? on == null : on != null && on.Optic == st.Optic;
                bool owned = st == null || ZombiesAttachments.OwnsOptic(gunId, st.Optic);
                bool over = partSeen && tr.Contains(e.mousePosition);
                if (over)
                    hover = st?.Optic ?? "";
                bool bought = st != null && owned;
                Fill(tr, isOn ? new Color(0.75f, 0.12f, 0.08f, 0.6f) : over ? new Color(1f, 1f, 1f, 0.1f) : bought ? new Color(0.2f, 0.6f, 0.25f, 0.18f) : new Color(1f, 1f, 1f, 0.04f));
                if (bought && !isOn)
                    Outline(tr, new Color(0.36f, 0.86f, 0.38f, 0.7f), 1.5f * k);
                _small.fontSize = Mathf.RoundToInt(13f * k);
                _small.alignment = TextAnchor.UpperLeft;
                _small.wordWrap = true;
                _small.normal.textColor = isOn ? Color.white : owned ? ZombiesUi.Ink : ZombiesUi.Dim;
                GUI.Label(new Rect(tr.x + 8f * k, tr.y + 4f * k, tr.width - 14f * k, 34f * k), st == null ? "IRON SIGHTS (THE GUN'S OWN)" : st.Name, _small);
                _small.wordWrap = false;
                _small.alignment = TextAnchor.LowerLeft;
                _small.fontSize = Mathf.RoundToInt(11f * k);
                _small.normal.textColor = ZombiesUi.Faint;
                if (st != null)
                    GUI.Label(new Rect(tr.x + 8f * k, tr.yMax - 20f * k, tr.width * 0.55f, 18f * k), (st.Kind ?? "").ToUpperInvariant() + (st.NeedsMount ? " + MOUNT" : ""), _small);
                _small.alignment = TextAnchor.LowerRight;
                _small.fontSize = Mathf.RoundToInt(12f * k);
                _small.normal.textColor = isOn || bought ? ZombiesUi.Ready : owned ? ZombiesUi.Dim : ZombiesUi.Gold;
                GUI.Label(new Rect(tr.x + 8f * k, tr.yMax - 20f * k, tr.width - 14f * k, 18f * k), isOn ? "EQUIPPED" : owned ? "OWNED" : $"{ZombiesAttachments.PartCost:N0}", _small);
                if (GUI.Button(partSeen ? tr : Rect.zero, GUIContent.none, GUIStyle.none) && !isOn)
                {
                    if (owned)
                    {
                        ZombiesUi.Sound("toggle");
                        ZombiesAttachments.ChooseOptic(gunId, st?.Optic ?? "", (ok, why, paid) => Note(ok ? (st == null ? "Back to its iron sights." : "Equipped.") : why, !ok));
                    }
                    else
                    {
                        _buyPart = ("optic", st.Optic, ZombiesAttachments.PartCost);
                        ZombiesUi.Sound("select");
                    }
                }
            }
            GUI.EndScrollView();
            _small.alignment = TextAnchor.MiddleCenter;
            _tryOptic = hover ?? (_buyPart.path != null ? _buyPart.part : null);
        }

        private void DrawBuyPart(float k)
        {
            ZombiesMastery.Gun gun = ZombiesMastery.Guns().FirstOrDefault(g => g.Tpl == _selected);
            float w = 700f * k, h = 260f * k;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(r);
            long have = ZombiesXp.Balance ?? 0;
            _value.fontSize = Mathf.RoundToInt(26f * k);
            _value.normal.textColor = Color.white;
            ZombiesAttachments.Setup buying = gun != null ? ZombiesAttachments.SetupOf(gun.Build.Id, _buyPart.part) : null;
            FitLabel(new Rect(r.x + 20f * k, r.y + 20f * k, w - 40f * k, 70f * k), $"UNLOCK {ZombiesAttachments.NameOf(_buyPart.part).ToUpperInvariant()}?", _value);
            _small.fontSize = Mathf.RoundToInt(18f * k);
            _small.normal.textColor = ZombiesUi.Ink;
            GUI.Label(new Rect(r.x + 30f * k, r.y + 96f * k, w - 60f * k, 60f * k),
                $"For the {gun?.Name}: {_buyPart.cost:N0} Dr. K points, once{(buying != null && buying.NeedsMount ? ", the mount it needs included" : "")}. You have {have:N0}. After that you can put it on and take it off for free.", _small);
            GUI.enabled = !ZombiesLab.Busy;
            if (GUI.Button(new Rect(r.x + w / 2f - 250f * k, r.yMax - 70f * k, 240f * k, 50f * k), "UNLOCK", _button) && gun != null)
            {
                var (_, part, _) = _buyPart;
                ZombiesAttachments.ChooseOptic(gun.Build.Id, part, (ok, why, paid) =>
                {
                    ZombiesUi.Sound(ok ? "purchase" : "nofunds");
                    Note(ok ? $"Unlocked and equipped ({paid:N0} Dr. K points)." : why, !ok);
                });
                _buyPart = (null, null, 0);
            }
            GUI.enabled = true;
            if (GUI.Button(new Rect(r.x + w / 2f + 10f * k, r.yMax - 70f * k, 240f * k, 50f * k), "CANCEL", _button))
            {
                _buyPart = (null, null, 0);
                ZombiesUi.Sound("back");
            }
        }

        private static float _nextLevelAsk;

        /// <summary>
        /// Entering a prestige (user, 2026-11-26: "a nice animation for unlocking the prestige and says new camo!"): a flash,
        /// the badge growing in with its glow, its name, then NEW CAMO! with the camo, then what it brings. Click to go on.
        /// </summary>
        private void DrawPrestigeShow(float k)
        {
            float t = Time.unscaledTime - _prestigeShowAt;
            int p = Mathf.Clamp(_prestigeShown, 0, ZombiesLevel.MaxPrestige);
            Color c = PrestigeColour[p];
            ZombiesUi.ImguiDim(Mathf.Clamp01(t / 0.3f) * 0.85f);
            // The flash
            if (t < 0.6f)
                Fill(new Rect(0f, 0f, Screen.width, Screen.height), new Color(c.r, c.g, c.b, (1f - t / 0.6f) * 0.55f));
            float cx = Screen.width / 2f, cy = Screen.height * 0.36f;
            // The badge: grows in with a little overshoot, then breathes
            float grow = Mathf.Clamp01((t - 0.15f) / 0.55f);
            float scale = grow < 1f ? Mathf.Sin(grow * Mathf.PI * 0.62f) / Mathf.Sin(Mathf.PI * 0.62f) * 1.08f : 1f + 0.03f * Mathf.Sin(t * 2f);
            float size = 260f * k * scale;
            var badge = new Rect(cx - size / 2f, cy - size / 2f, size, size);
            if (grow > 0f)
            {
                Glow(badge, new Color(c.r, c.g, c.b, 0.6f * grow + 0.15f * Mathf.Sin(t * 3f)), k * 1.6f);
                Draw(badge, ZombiesLevel.Icon(p), grow);
            }
            if (t > 0.7f)
            {
                float a = Mathf.Clamp01((t - 0.7f) / 0.4f);
                _title.fontSize = Mathf.RoundToInt(56f * k);
                _title.normal.textColor = new Color(c.r, c.g, c.b, a);
                GUI.Label(new Rect(0f, cy + 150f * k, Screen.width, 70f * k), ZombiesLevel.PrestigeNames[p].ToUpperInvariant(), _title);
                _title.fontSize = Mathf.RoundToInt(48f * k);
                _title.normal.textColor = Red;
            }
            ZombiesMastery.Camo camo = ZombiesMastery.PrestigeCamo(p);
            if (t > 1.5f && camo != null)
            {
                float a = Mathf.Clamp01((t - 1.5f) / 0.4f);
                float pulse = 1f + 0.06f * Mathf.Sin(t * 5f);
                _value.fontSize = Mathf.RoundToInt(34f * k * pulse);
                _value.normal.textColor = new Color(0.4f, 1f, 0.45f, a);
                GUI.Label(new Rect(0f, cy + 226f * k, Screen.width, 46f * k), "NEW CAMO!", _value);
                var sw = new Rect(cx - 150f * k, cy + 278f * k, 300f * k, 90f * k);
                if (Event.current.type == EventType.Repaint)
                {
                    Color was = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, a);
                    GUI.DrawTextureWithTexCoords(sw, ZombiesMastery.Picture(camo, true), new Rect(0f, 0f, 1f, 0.3f));
                    GUI.color = was;
                }
                _small.fontSize = Mathf.RoundToInt(20f * k);
                _small.normal.textColor = new Color(1f, 1f, 1f, a);
                GUI.Label(new Rect(0f, sw.yMax + 6f * k, Screen.width, 28f * k), camo.Name.ToUpperInvariant() + "  " + DOT_ + "  ON EVERY GUN", _small);
                _value.fontSize = Mathf.RoundToInt(34f * k);
            }
            if (t > 2.4f)
            {
                float a = Mathf.Clamp01((t - 2.4f) / 0.5f);
                _small.fontSize = Mathf.RoundToInt(18f * k);
                _small.normal.textColor = new Color(0.85f, 0.83f, 0.8f, a);
                string list = string.Join("   " + DOT_ + "   ", ZombiesLevel.PrestigeRewards[p].Where(x => !x.Contains("camo") && !x.Contains("icon")));
                GUI.Label(new Rect(0f, cy + 410f * k, Screen.width, 28f * k), list, _small);
                _small.normal.textColor = new Color(0.6f, 0.58f, 0.55f, a * (0.6f + 0.4f * Mathf.Sin(t * 3f)));
                GUI.Label(new Rect(0f, cy + 450f * k, Screen.width, 26f * k), "CLICK TO CONTINUE", _small);
            }
            if (t > 0.8f && Event.current.type == EventType.MouseDown)
            {
                Event.current.Use();
                _prestigeShowAt = 0f;
                ZombiesUi.Sound("select");
            }
        }

        private const string DOT_ = "·";

        private void DrawPrestigeAsk(float k)
        {
            ZombiesUi.ImguiDim(0.55f);
            float w = 760f * k, h = 330f * k;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(r);
            int next = ZombiesLevel.Prestige + 1;
            _title.fontSize = Mathf.RoundToInt(34f * k);
            _title.normal.textColor = Orange;
            GUI.Label(new Rect(r.x, r.y + 20f * k, w, 50f * k), $"ENTER {ZombiesLevel.PrestigeNames[next].ToUpperInvariant()}?", _title);
            _title.normal.textColor = Red;
            _title.fontSize = Mathf.RoundToInt(48f * k);
            _small.fontSize = Mathf.RoundToInt(19f * k);
            _small.normal.textColor = ZombiesUi.Ink;
            GUI.Label(new Rect(r.x + 40f * k, r.y + 80f * k, w - 80f * k, 140f * k),
                "Your level starts again at 1. You keep everything else: Dr. K points, the Lab, weapon mastery, and every prestige reward so far.\n\n"
                + "You get: " + string.Join(", ", ZombiesLevel.PrestigeRewards[next]) + ".", _small);
            GUI.enabled = !ZombiesLab.Busy;
            if (GUI.Button(new Rect(r.x + w / 2f - 250f * k, r.yMax - 72f * k, 240f * k, 50f * k), "PRESTIGE", _button))
            {
                ZombiesLab.Ask("prestige", done: (ok, why) =>
                {
                    _askPrestige = false;
                    _viewPrestige = -1;
                    if (ok)
                    {
                        _prestigeShowAt = Time.unscaledTime;
                        _prestigeShown = ZombiesLevel.Prestige;
                        // Its own sound (user, 2026-11-28: "prestige up mp4 ... make it the sound that plays when
                        // prestiging": data\sounds\zm_ui_prestige.wav), alone
                        ZombiesUi.Sound("prestige");
                    }
                    else
                        ZombiesUi.Sound("nofunds");
                    if (!ok)
                        Note(why, true);
                });
            }
            GUI.enabled = true;
            if (GUI.Button(new Rect(r.x + w / 2f + 10f * k, r.yMax - 72f * k, 240f * k, 50f * k), "CANCEL", _button))
            {
                _askPrestige = false;
                ZombiesUi.Sound("back");
            }
        }

        private void Draw(Rect r, Texture2D t, float alpha)
        {
            if (Event.current.type != EventType.Repaint || t == null)
                return;
            Color was = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(r, t, ScaleMode.ScaleToFit);
            GUI.color = was;
        }

        // A soft glow behind a badge
        private void Glow(Rect r, Color c, float k)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            Color was = GUI.color;
            GUI.color = c;
            GUI.Box(new Rect(r.x - 30f * k, r.y - 30f * k, r.width + 60f * k, r.height + 60f * k), GUIContent.none, ZombiesUi.Style(ZombiesUi.Soft));
            GUI.color = was;
        }

        private void Caption(Rect r, string text, Color c, float size, float k)
        {
            _label.fontSize = Mathf.RoundToInt(size * k);
            _label.alignment = TextAnchor.MiddleCenter;
            _label.normal.textColor = c;
            GUI.Label(r, text, _label);
        }

        // Once a session, the first time the tab opens: mastery is zombies only (user, 2026-11-26)
        private void DrawPopup(float k)
        {
            ZombiesUi.ImguiDim(0.5f);
            const string note = "This is for zombies only. Your kills in zombies matches level up these guns, and their rewards are zombies rewards. Kills in normal raids don't count.";
            _small.fontSize = Mathf.RoundToInt(20f * k);
            // The panel grows to the text's real height: a fixed 120 px box cut the last lines off in the wide UI font
            float w = 760f * k, textW = w - 80f * k;
            float textH = Mathf.Max(60f * k, _small.CalcHeight(new GUIContent(note), textW) + 8f * k);
            float h = 80f * k + textH + 100f * k;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(r);
            _title.fontSize = Mathf.RoundToInt(34f * k);
            GUI.Label(new Rect(r.x, r.y + 20f * k, w, 50f * k), "WEAPON MASTERY", _title);
            _title.fontSize = Mathf.RoundToInt(48f * k);
            _small.normal.textColor = ZombiesUi.Ink;
            GUI.Label(new Rect(r.x + 40f * k, r.y + 80f * k, textW, textH), note, _small);
            _small.normal.textColor = ZombiesUi.Dim;
            if (GUI.Button(new Rect(r.x + (w - 200f * k) / 2f, r.yMax - 72f * k, 200f * k, 48f * k), "OK", _button))
            {
                _popup = false;
                _toldZombiesOnly = true;
                ZombiesUi.Sound("select");
            }
        }

        // After a claim: each camo it unlocked (its picture, the gun), then the points; closable any time
        private void DrawReveals(float k)
        {
            ZombiesUi.ImguiDim(0.55f);
            float w = 720f * k, h = 600f * k;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(r);
            bool summary = _revealAt >= _reveals.Count;
            _title.fontSize = Mathf.RoundToInt(38f * k);
            _title.normal.textColor = summary ? ZombiesUi.Gold : Red;
            GUI.Label(new Rect(r.x, r.y + 24f * k, w, 50f * k), summary ? "CLAIMED" : "CAMO UNLOCKED!", _title);
            _title.normal.textColor = Red;
            _title.fontSize = Mathf.RoundToInt(48f * k);
            if (!summary)
            {
                ZombiesMastery.Reveal rv = _reveals[_revealAt];
                float pic = 300f * k;
                var pr = new Rect(r.x + (w - pic) / 2f, r.y + 96f * k, pic, pic);
                if (Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(pr, ZombiesMastery.Picture(rv.Camo, true));
                Fill(new Rect(pr.x, pr.yMax, pr.width, 3f * k), ZombiesUi.Gold);
                _value.fontSize = Mathf.RoundToInt(32f * k);
                _value.normal.textColor = Color.white;
                GUI.Label(new Rect(r.x, pr.yMax + 14f * k, w, 40f * k), rv.Camo.Name.ToUpperInvariant(), _value);
                _small.fontSize = Mathf.RoundToInt(19f * k);
                _small.normal.textColor = ZombiesUi.Dim;
                GUI.Label(new Rect(r.x, pr.yMax + 56f * k, w, 28f * k), $"for the {rv.Gun.Name}  ·  mastery level {rv.Camo.Level}", _small);
                _small.normal.textColor = ZombiesUi.Faint;
                GUI.Label(new Rect(r.x, pr.yMax + 84f * k, w, 26f * k), $"{_revealAt + 1} of {_reveals.Count}", _small);
                // Seen here: it's in the gun's camo list as NEW! until picked there
                if (GUI.Button(new Rect(r.x + w / 2f - 250f * k, r.yMax - 72f * k, 240f * k, 50f * k), "NEXT", _button))
                {
                    _revealAt++;
                    ZombiesUi.Sound("select");
                }
                if (GUI.Button(new Rect(r.x + w / 2f + 10f * k, r.yMax - 72f * k, 240f * k, 50f * k), "SKIP", _button))
                {
                    _revealAt = _reveals.Count;
                    ZombiesUi.Sound("select");
                }
                return;
            }
            _value.fontSize = Mathf.RoundToInt(64f * k);
            _value.normal.textColor = ZombiesUi.Gold;
            GUI.Label(new Rect(r.x, r.y + 170f * k, w, 90f * k), $"+{_revealPoints:N0}", _value);
            _small.fontSize = Mathf.RoundToInt(22f * k);
            _small.normal.textColor = ZombiesUi.Ink;
            GUI.Label(new Rect(r.x, r.y + 262f * k, w, 34f * k), "DR. K POINTS", _small);
            _small.normal.textColor = ZombiesUi.Dim;
            GUI.Label(new Rect(r.x + 40f * k, r.y + 320f * k, w - 80f * k, 60f * k),
                _reveals.Count > 0 ? $"and {_reveals.Count} new camo{(_reveals.Count == 1 ? "" : "s")}: pick them in each gun's camo list." : "Spend them in Dr. K's Lab.", _small);
            if (GUI.Button(new Rect(r.x + (w - 240f * k) / 2f, r.yMax - 72f * k, 240f * k, 50f * k), "CLOSE", _button))
            {
                _reveals = null;
                ZombiesUi.Sound("back");
            }
        }

        private void OnGUI()
        {
            if (!_open)
                return;
            float k = Screen.height / 1080f;
            if (_title == null || _styledAt != Screen.height)
            {
                _styledAt = Screen.height;
                _title = ZombiesUi.ImguiLabel(Mathf.RoundToInt(48f * k), Red, TextAnchor.MiddleCenter, true);
                _label = ZombiesUi.ImguiLabel(Mathf.RoundToInt(16f * k), ZombiesUi.Dim, TextAnchor.MiddleCenter);
                _value = ZombiesUi.ImguiLabel(Mathf.RoundToInt(34f * k), Color.white, TextAnchor.MiddleCenter, true);
                _small = ZombiesUi.ImguiLabel(Mathf.RoundToInt(20f * k), ZombiesUi.Dim, TextAnchor.MiddleCenter);
                _tile = ZombiesUi.Tex(ZombiesUi.RowFace);
                _white = Pixel(Color.white);
                _button = ZombiesUi.ImguiButton(Mathf.RoundToInt(24f * k));
            }
            // Esc closes it (as BACK)
            Event ev = Event.current;
            if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
            {
                ev.Use();
                ZombiesUi.EscUsedAt = Time.unscaledTime;
                if (_customise && !_customiseFromMenu && _buyPart.path == null)
                    CloseCustomise();
                // A gun opened on the GUNS challenges page: back to the guns first (user, 2026-11-27: Esc on a gun still
                // closed the whole page). The same Esc can come in twice in a frame (key and character events): the
                // second one, just after going back, is not a new Esc
                else if (_gunPageTpl != null && (_challengesOnly || _tab == 3) || Time.frameCount - _gunBackFrame <= 1)
                {
                    if (_gunPageTpl != null)
                        ZombiesUi.Sound("back");
                    _gunPageTpl = null;
                    _gunBackFrame = Time.frameCount;
                }
                else
                    Close();
                return;
            }
            GUI.depth = -1000;
            ZombiesUi.ImguiDim(0.6f);
            bool other = _otherId != null;
            IReadOnlyList<ZombiesHistory.Match> all = other ? (IReadOnlyList<ZombiesHistory.Match>)_other ?? new List<ZombiesHistory.Match>() : ZombiesHistory.All;
            float w = 1400f * k, h = 960f * k;
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            ZombiesUi.ImguiPanel(box);
            // A thin red line under the title
            GUI.color = new Color(Red.r, Red.g, Red.b, 0.8f);
            GUI.DrawTexture(new Rect(box.x + w / 2f - 160f * k, box.y + 84f * k, 320f * k, 2f * k), ZombiesUi.Tex(ZombiesUi.Divider));
            GUI.color = Color.white;
            _title.normal.textColor = Red;
            GUI.Label(new Rect(box.x, box.y + 18f * k, w, 64f * k), other ? $"{_otherName.ToUpperInvariant()}'S STATISTICS" : _challengesOnly ? "CHALLENGES" : "STATISTICS", _title);
            _small.normal.textColor = ZombiesUi.Dim;
            string sub = other && _otherLoading ? "LOADING" + new string('.', (int)(Time.unscaledTime * 2.5f) % 4)
                : all.Count == 0 ? (other ? $"{_otherName} hasn't played a zombies match yet" : "No matches played yet")
                : $"{all.Count} match{(all.Count == 1 ? "" : "es")} played";
            if (_challengesOnly)
                sub = "Pin one to track it in a match";
            GUI.Label(new Rect(box.x, box.y + 92f * k, w, 30f * k), sub, _small);

            // A window (the zombies-only note, a claim's unlocks) blocks what's under it while it's up
            GUI.enabled = !Modal;
            if (!other && !_challengesOnly)
                DrawTabs(box, k);
            if (!other && _tab == 1)
            {
                DrawMastery(box, k);
                GUI.enabled = !Modal;
                if (GUI.Button(new Rect(box.x + (w - 240f * k) / 2f, box.yMax - 66f * k, 240f * k, 48f * k), "BACK", _button))
                    Close();
                GUI.enabled = true;
                if (_popup)
                    DrawPopup(k);
                else if (_reveals != null)
                    DrawReveals(k);
                else if (_customise)
                    DrawCustomise(k);
                return;
            }
            if (!other && _tab == 3)
            {
                DrawChallenges(box, k);
                GUI.enabled = !Modal;
                if (GUI.Button(new Rect(box.x + (w - 240f * k) / 2f, box.yMax - 66f * k, 240f * k, 48f * k), "BACK", _button))
                    Close();
                GUI.enabled = true;
                return;
            }
            if (!other && _tab == 2)
            {
                DrawPrestige(box, k);
                GUI.enabled = !Modal;
                if (GUI.Button(new Rect(box.x + (w - 240f * k) / 2f, box.yMax - 66f * k, 240f * k, 48f * k), "BACK", _button))
                    Close();
                GUI.enabled = true;
                if (_askPrestige)
                    DrawPrestigeAsk(k);
                else if (_prestigeShowAt > 0f)
                    DrawPrestigeShow(k);
                return;
            }
            GUI.enabled = true;

            // Lifetime tiles: two rows of six
            var tiles = new List<(string name, string value)>
            {
                ("MATCHES", all.Count.ToString("N0")),
                ("HIGHEST ROUND", all.Count == 0 ? "-" : all.Max(m => m.Rounds).ToString()),
                ("KILLS", all.Sum(m => m.Kills).ToString("N0")),
                ("HEADSHOTS", all.Sum(m => m.Headshots).ToString("N0")),
                ("KNIFE KILLS", all.Sum(m => m.KnifeKills).ToString("N0")),
                ("BEST SCORE", all.Count == 0 ? "-" : all.Max(m => m.Score).ToString("N0")),
                ("DOWNS", all.Sum(m => m.Downs).ToString("N0")),
                ("REVIVES", all.Sum(m => m.Revives).ToString("N0")),
                ("DOORS OPENED", all.Sum(m => m.Doors).ToString("N0")),
                ("BOARDS REBUILT", all.Sum(m => m.Boards).ToString("N0")),
                ("TIME PLAYED", Played(all.Sum(m => m.Seconds))),
                // Your balance on the server (what you have to spend in Dr. K's Lab); a teammate's: what they earned
                ("DR. K POINTS", !other && ZombiesXp.Balance.HasValue ? ZombiesXp.Balance.Value.ToString("N0") : all.Sum(m => m.Kp).ToString("N0")),
            };
            float tileW = (w - 70f * k) / 6f, tileH = 96f * k, ty = box.y + (other ? 134f : 188f) * k;
            for (int i = 0; i < tiles.Count; i++)
            {
                var r = new Rect(box.x + 20f * k + (i % 6) * (tileW + 6f * k), ty + (i / 6) * (tileH + 8f * k), tileW, tileH);
                if (Event.current.type == EventType.Repaint)
                    GUI.Box(r, GUIContent.none, ZombiesUi.Style(ZombiesUi.RowFace));
                _value.fontSize = Mathf.RoundToInt(34f * k);
                _value.normal.textColor = i == tiles.Count - 1 ? Red : Color.white;
                GUI.Label(new Rect(r.x, r.y + 10f * k, r.width, 46f * k), tiles[i].value, _value);
                _label.fontSize = Mathf.RoundToInt(16f * k);
                _label.normal.textColor = new Color(0.7f, 0.7f, 0.7f);
                GUI.Label(new Rect(r.x, r.y + 58f * k, r.width, 28f * k), tiles[i].name, _label);
            }

            // The chart: the last matches, three bars each
            float cy = ty + 2f * (tileH + 8f * k) + 24f * k;
            _value.fontSize = Mathf.RoundToInt(24f * k);
            _value.normal.textColor = Color.white;
            List<ZombiesHistory.Match> last = all.Skip(Mathf.Max(0, all.Count - 12)).ToList();
            GUI.Label(new Rect(box.x, cy, w, 34f * k), last.Count == 0 ? "" : $"LAST {last.Count} MATCH{(last.Count == 1 ? "" : "ES")}", _value);
            // Legend
            float lx = box.x + w / 2f - 270f * k;
            for (int b = 0; b < 3; b++)
            {
                GUI.color = BarColours[b];
                GUI.DrawTexture(new Rect(lx + b * 190f * k, cy + 44f * k, 18f * k, 18f * k), _white);
                GUI.color = Color.white;
                _small.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(lx + b * 190f * k + 26f * k, cy + 38f * k, 160f * k, 30f * k), BarNames[b], _small);
                _small.alignment = TextAnchor.MiddleCenter;
            }
            float chartTop = cy + 84f * k, chartBottom = box.yMax - 110f * k, chartH = chartBottom - chartTop;
            float chartX = box.x + 40f * k, chartW = w - 80f * k;
            GUI.DrawTexture(new Rect(chartX, chartBottom, chartW, 2f * k), _tile);
            if (last.Count > 0)
            {
                int[] most =
                {
                    Mathf.Max(1, last.Max(m => m.Rounds)), Mathf.Max(1, last.Max(m => m.Kills)), Mathf.Max(1, last.Max(m => m.Headshots)),
                };
                float slot = chartW / 12f, barW = Mathf.Min(26f * k, slot / 4.2f);
                for (int i = 0; i < last.Count; i++)
                {
                    ZombiesHistory.Match m = last[i];
                    int[] v = { m.Rounds, m.Kills, m.Headshots };
                    float sx = chartX + i * slot + (slot - 3f * barW - 8f * k) / 2f;
                    for (int b = 0; b < 3; b++)
                    {
                        float bh = Mathf.Max(2f * k, (chartH - 30f * k) * v[b] / most[b]);
                        var r = new Rect(sx + b * (barW + 4f * k), chartBottom - bh, barW, bh);
                        GUI.color = BarColours[b];
                        GUI.DrawTexture(r, _white);
                        GUI.color = Color.white;
                        _small.fontSize = Mathf.RoundToInt(14f * k);
                        GUI.Label(new Rect(r.x - 10f * k, r.y - 22f * k, barW + 20f * k, 20f * k), v[b].ToString(), _small);
                    }
                    _small.fontSize = Mathf.RoundToInt(14f * k);
                    string day = m.When != null && m.When.Length >= 10 ? m.When.Substring(5, 5) : "";
                    GUI.Label(new Rect(chartX + i * slot, chartBottom + 6f * k, slot, 20f * k), day, _small);
                }
                _small.fontSize = Mathf.RoundToInt(20f * k);
            }
            if (GUI.Button(new Rect(box.x + (w - 240f * k) / 2f, box.yMax - 66f * k, 240f * k, 48f * k), "BACK", _button))
                Close();
        }

        private static string Played(float seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m {t.Seconds:00}s";
        }
    }
}
