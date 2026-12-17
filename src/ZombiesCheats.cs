using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The zombies cheat menu (user, 2026-11-26: "a separate menu to F12 just for zombies debugging, basically a full cheat
    /// menu"): its own window on F6 (F7 is Unity Explorer's) in a zombies match, dev builds only. Tabs: Player (god mode, points, ammo, health),
    /// Weapons (every gun by type: give, give Pack-a-Punched, next from the box), Perks and power-ups, Round and map
    /// (rounds, open every door, barricades), Box (teddy, wonder weapon odds, the pity rule) and Physics (the War
    /// Machine's M67s, the monkey and the grenades, live: ZombiesThrowTuning). Every action is written to the log.
    /// While it's open the player's own controls are off (no shooting while clicking) and the cursor shows.
    /// </summary>
    internal sealed class ZombiesCheats : MonoBehaviour
    {
        private const string Section = "0b. Cheat menu (dev)";
        private static ConfigEntry<KeyboardShortcut> _key;

        private bool _open, _cursorShown;
        private GamePlayerOwner _frozen;
        private Rect _rect = new Rect(60f, 60f, 620f, 720f);
        private int _tab;
        private Vector2 _scroll;
        private static readonly string[] Tabs = { "Player", "Weapons", "Perks / power-ups", "Round / map", "Box", "Physics", "Progress" };
        private const int ProgressTab = 6;

        // The weapon list, made once per match: (category, gun, is wonder)
        private List<(string cat, BoxGuns.Gun gun)> _guns;
        private string _search = "";
        private string _roundText = "10";
        private readonly HashSet<string> _shut = new HashSet<string>();

        public static void Bind(ConfigFile config)
        {
            _key = config.Bind(Section, "Open the cheat menu", new KeyboardShortcut(KeyCode.F3), new ConfigDescription(
                "Opens the zombies cheat menu in a zombies match (god mode, points, guns, perks, power-ups, rounds, doors, box odds, throwing physics)."));
        }

        private void Update()
        {
#if RELEASE
            return;
#endif
            bool inMatch = ZombiesMatch.Active && Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null;
            _inMatch = inMatch;
            if (!inMatch)
            {
                _guns = null;
                // At the menus only the Progress tab (level, mastery, Dr. K points: user, 2026-11-26 "to test all of this")
                if (!ZombiesPlugin.AtMenus)
                {
                    if (_open)
                        SetOpen(false);
                    return;
                }
            }
            if (_key != null && _key.Value.IsDown())
                SetOpen(!_open);
            if (_open && Input.GetKeyDown(KeyCode.Escape))
                SetOpen(false);
        }

        private void OnDestroy()
        {
            if (_open)
                SetOpen(false);
        }

        private void SetOpen(bool open)
        {
            _open = open;
            // The player's controls off while it's open (clicks would shoot), back on when it shuts
            try
            {
                if (open)
                {
                    if (ZombiesPlugin.CurrentPlayer(out GamePlayerOwner owner, out Player _) && owner != null && owner.enabled)
                    {
                        owner.enabled = false;
                        _frozen = owner;
                    }
                }
                else if (_frozen != null)
                {
                    _frozen.enabled = true;
                    _frozen = null;
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Cheat menu: player controls not switched ({e.Message})");
            }
            // EFT's own cursor event, once on each change (never Cursor.visible every frame: EFT fights it). Not at
            // the menus: the cursor's always there, and hiding it on close would lose it
            if (open != _cursorShown && _inMatch)
            {
                _cursorShown = open;
                try
                {
                    EFT.GlobalEvents.GlobalEventsController.Instance?.CreateCommonEvent<EFT.GlobalEvents.ToggleShowInGameCursorEvent>().Invoke(open);
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Cheat menu: couldn't {(open ? "show" : "hide")} the cursor: {e.Message}");
                }
            }
        }

        private void OnGUI()
        {
            if (!_open)
                return;
            float k = Mathf.Max(1f, Screen.height / 1080f);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(k, k, 1f));
            _rect = GUI.Window(0x5A43, _rect, Draw, $"Zombies cheat menu ({_key?.Value})  -  Esc closes");
            GUI.matrix = old;
        }

        private static bool _inMatch;

        private void Draw(int id)
        {
            _tab = GUILayout.Toolbar(_tab, Tabs);
            if (!_inMatch)
                _tab = ProgressTab;
            _scroll = GUILayout.BeginScrollView(_scroll);
            try
            {
                switch (_tab)
                {
                    case 0: PlayerTab(); break;
                    case 1: WeaponsTab(); break;
                    case 2: PerksTab(); break;
                    case 3: RoundTab(); break;
                    case 4: BoxTab(); break;
                    case 5: PhysicsTab(); break;
                    case ProgressTab: ProgressPage(); break;
                }
            }
            catch (Exception e)
            {
                GUILayout.Label("Error: " + e.Message);
            }
            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        // ---------- Tabs ----------

        private static string _devNote = "";
        private static int _devLevel = 25, _devPrestige;

        // The server's dev ops (KennerzLabService "dev_..."), the Lab's state comes back with the reply
        private static void Dev(string op, long amount, string item = null, string node = null) =>
            ZombiesLab.Ask(op, node: node, item: item, amount: amount, done: (ok, why) => _devNote = ok ? $"{op} {amount:N0}: done" : $"{op}: {why}");

        // Zombies level and prestige, weapon mastery and Dr. K points (user, 2026-11-26: "add cheats ... to unlock this
        // stuff and add xp in game etc so i can test all of this"). Works at the menus too.
        private void ProgressPage()
        {
            if (!ZombiesLevel.Known && !ZombiesLab.Busy)
                ZombiesLab.Ask("state");
            ZombiesLevel.LevelOf(ZombiesLevel.Xp, out long into);
            Head($"Zombies level: {ZombiesLevel.Level} ({ZombiesLevel.PrestigeNames[ZombiesLevel.Prestige]}), {into:N0} / {ZombiesLevel.Step(ZombiesLevel.Level):N0} XP"
                 + (ZombiesLevel.LiveXp > 0 ? $"  (+{ZombiesLevel.LiveXp:N0} this match)" : ""));
            GUILayout.BeginHorizontal();
            foreach (int add in new[] { 1000, 5000, 25000, 100000 })
                if (Btn($"+{add:N0} XP"))
                    Dev("dev_xp", add);
            if (Btn("Level XP to 0"))
                Dev("dev_xp", -10_000_000);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Level {_devLevel}", GUILayout.Width(80f));
            _devLevel = Mathf.RoundToInt(GUILayout.HorizontalSlider(_devLevel, 1f, ZombiesLevel.MaxLevelFor(_devPrestige), GUILayout.Width(220f)));
            GUILayout.Label($"Prestige {_devPrestige}", GUILayout.Width(90f));
            _devPrestige = Mathf.RoundToInt(GUILayout.HorizontalSlider(_devPrestige, 0f, ZombiesLevel.MaxPrestige, GUILayout.Width(140f)));
            if (Btn("Set"))
                Dev("dev_level", _devPrestige * 1000 + _devLevel);
            GUILayout.EndHorizontal();

            Head("Weapon mastery");
            string held = null;
            if (_inMatch && Me()?.HandsController?.Item is EFT.InventoryLogic.Weapon w)
                held = w.TemplateId.ToString();
            GUILayout.BeginHorizontal();
            GUI.enabled = held != null;
            foreach (int add in new[] { 20, 100, 500 })
                if (Btn($"Held gun +{add} XP"))
                    Dev("dev_mastery", add, held);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            string all = string.Join(",", ZombiesMastery.Guns().Select(g => g.Tpl));
            GUILayout.BeginHorizontal();
            foreach (int add in new[] { 100, 500 })
                if (Btn($"Every gun +{add} XP"))
                    Dev("dev_mastery", add, "*", all);
            if (Btn("Every gun to level 20 (then claim)"))
                Dev("dev_mastery", 3000, "*", all);
            if (Btn("Reset all mastery"))
                Dev("dev_mastery_reset", 0);
            GUILayout.EndHorizontal();
            // Every gun challenge done (Storm too): to see the gun camos without the kills (user, 2026-11-28)
            GUILayout.BeginHorizontal();
            GUI.enabled = held != null;
            if (Btn("Held gun: every gun challenge done"))
                Dev("dev_gun_challenges", 0, held);
            GUI.enabled = true;
            if (Btn("Every gun: every gun challenge done"))
                Dev("dev_gun_challenges", 0, "*", all);
            GUILayout.EndHorizontal();
            int waiting = ZombiesMastery.UnclaimedAll(out int guns);
            GUILayout.Label($"Waiting to be claimed: {waiting:N0} Dr. K points on {guns} gun(s). Claim them in STATISTICS > WEAPON MASTERY.");

            Head($"Challenges: {ZombiesChallenges.All.Count(c => c.Done)} of {ZombiesChallenges.All.Count} done");
            GUILayout.BeginHorizontal();
            if (Btn("Complete every challenge"))
                Dev("dev_challenge", 0, "*");
            if (Btn("Reset challenges"))
                Dev("dev_challenge", 0, "reset");
            GUILayout.EndHorizontal();

            Head($"Dr. K points: {ZombiesXp.Balance?.ToString("N0") ?? "-"}");
            GUILayout.BeginHorizontal();
            foreach (int add in new[] { 1000, 10000, 100000 })
                if (Btn($"+{add:N0}"))
                    Dev("dev_points", add);
            if (Btn("-10,000"))
                Dev("dev_points", -10000);
            GUILayout.EndHorizontal();
            if (_devNote != "")
                GUILayout.Label(_devNote);
        }

        private void PlayerTab()
        {
            Player me = Me();
            Head("Cheats");
            Toggle(ZombiesDebug.NoSlaps, "God mode (zombie hits do nothing)");
            Toggle(ZombiesDebug.InfiniteAmmo, "Infinite reserve ammo");

            Head($"Points: {ZombiesMatch.Points}");
            GUILayout.BeginHorizontal();
            foreach (int add in new[] { 500, 1000, 5000, 25000, 100000 })
                if (Btn("+" + add))
                    Do($"+{add} points", () => ZombiesMatch.AddPoints(add));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            foreach (int take in new[] { 500, 1000, 5000 })
                if (Btn("-" + take))
                    Do($"-{take} points", () => ZombiesMatch.Spend(Mathf.Min(take, ZombiesMatch.Points)));
            if (Btn("Set to 0"))
                Do("points to 0", () => ZombiesMatch.Spend(ZombiesMatch.Points));
            GUILayout.EndHorizontal();

            Head("Ammo and kit");
            GUILayout.BeginHorizontal();
            if (Btn("Fill reserve"))
                Do("fill reserve", () => ZombiesAmmo.Fill(me));
            if (Btn("Grenades to 4"))
                Do("grenades to 4", () => ZombiesGrenades.FillTo(me, ZombiesGrenades.Most));
            if (Btn("3 Cymbal Monkeys"))
                Do("3 monkeys", () => StartCoroutine(ZombiesMonkey.Give(me)));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Btn("Pack-a-Punch the gun in my hands"))
                Do("PaP hands gun", () => PaPHands(me));
            if (Btn("Starting loadout again"))
                Do("loadout", () => StartCoroutine(ZombiesLoadout.Apply(me)));
            GUILayout.EndHorizontal();

            Head("Health");
            GUILayout.BeginHorizontal();
            if (Btn("Take a slap"))
                Do("take a slap", () => ZombiesSlaps.Hit(me, true));
            if (Btn("Clear slaps"))
                Do("clear slaps", ZombiesSlaps.Clear);
            if (Btn("Go down"))
                Do("go down", () => ZombiesSlaps.DownNow(me));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Btn("Revive me"))
                Do("revive", () => ZombiesDowned.Revive(me, "cheat menu"));
            if (Btn("Respawn me"))
                Do("respawn", () => ZombiesDowned.Respawn(me));
            if (Btn("Bleed out"))
                Do("bleed out", () => ZombiesDowned.BleedOut(me));
            GUILayout.EndHorizontal();
        }

        private void WeaponsTab()
        {
            Player me = Me();
            if (_guns == null)
                _guns = MakeGunList();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", GUILayout.Width(60f));
            _search = GUILayout.TextField(_search ?? "");
            if (Btn("Clear", 60f))
                _search = "";
            GUILayout.EndHorizontal();
            GUILayout.Label("Give: into your hands, as from the box (replaces the gun in your hands when both slots are full). Box next: the next spin stops on it.");
            string filter = (_search ?? "").Trim().ToLowerInvariant();
            foreach (var group in _guns.GroupBy(g => g.cat))
            {
                var rows = group.Where(g => filter.Length == 0 || (g.gun.Name ?? g.gun.Id).ToLowerInvariant().Contains(filter)).ToList();
                if (rows.Count == 0)
                    continue;
                bool shut = _shut.Contains(group.Key) && filter.Length == 0;
                if (GUILayout.Button($"{(shut ? "+" : "-")} {group.Key} ({rows.Count})", GUI.skin.label))
                {
                    if (!_shut.Remove(group.Key))
                        _shut.Add(group.Key);
                }
                if (shut)
                    continue;
                foreach (var (_, gun) in rows)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("   " + (gun.Name ?? gun.Id), GUILayout.Width(250f));
                    if (Btn("Give", 70f))
                        Do($"give {gun.Id}", () => StartCoroutine(Give(gun, me, false)));
                    if (gun.Id != BoxGuns.MonkeyId && Btn("Give PaP'd", 90f))
                        Do($"give PaP'd {gun.Id}", () => StartCoroutine(Give(gun, me, true)));
                    if (Btn("Box next", 80f))
                        Do($"box next {gun.Id}", () =>
                        {
                            MysteryBox.ForceGun = gun.Id;
                            ZombiesPlugin.Notify($"The next spin brings the {gun.Name}.", false);
                        });
                    GUILayout.EndHorizontal();
                }
            }
        }

        private void PerksTab()
        {
            Head(ZombiesMatch.PowerIsOn ? "Power: on" : "Power: off");
            if (!ZombiesMatch.PowerIsOn && Btn("Turn the power on"))
                Do("power on", ZombiesMatch.PowerOn);

            Head("Perks (no drink, past the limit)");
            foreach (ZombiesPerks.Perk[] pair in ZombiesPerks.All.Select((p, i) => (p, i)).GroupBy(x => x.i / 3).Select(g => g.Select(x => x.p).ToArray()))
            {
                GUILayout.BeginHorizontal();
                foreach (ZombiesPerks.Perk perk in pair)
                {
                    string pid = perk.Id;
                    if (Btn(perk.Name))
                        Do("give " + perk.Name, () => ZombiesPerks.Give(pid));
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (Btn("Every perk"))
                Do("every perk", () =>
                {
                    foreach (ZombiesPerks.Perk perk in ZombiesPerks.All)
                        ZombiesPerks.Give(perk.Id);
                });
            if (Btn("Lose every perk"))
                Do("lose perks", ZombiesPerks.LoseAll);
            GUILayout.EndHorizontal();

            Head("Power-ups (dropped 3 m in front of you)");
            GUILayout.Label("In co-op, drop them from the host's game.");
            var kinds = (ZombiesPowerUps.Kind[])Enum.GetValues(typeof(ZombiesPowerUps.Kind));
            for (int i = 0; i < kinds.Length; i += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = i; j < Mathf.Min(i + 3, kinds.Length); j++)
                {
                    ZombiesPowerUps.Kind kind = kinds[j];
                    if (Btn(Nice(kind.ToString())))
                        Do("drop " + kind, () => ZombiesPowerUps.DropInFront(kind));
                }
                GUILayout.EndHorizontal();
            }
            if (Btn("A random one (the round's odds)"))
                Do("drop random", () => ZombiesPowerUps.DropInFront(null));
        }

        private void RoundTab()
        {
            Head($"Round {ZombiesRounds.Round}");
            GUILayout.BeginHorizontal();
            if (Btn("Next round"))
                Do("next round", () => ZombiesNet.HostDo("nextround"));
            if (Btn("+5 rounds"))
                Do("+5 rounds", () => ZombiesNet.HostDo("round:" + (ZombiesRounds.Round + 5)));
            if (Btn("Kill every zombie"))
                Do("kill all", () => ZombiesNet.HostDo("killall"));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Jump to round", GUILayout.Width(110f));
            _roundText = GUILayout.TextField(_roundText ?? "", GUILayout.Width(60f));
            if (Btn("Go", 50f) && int.TryParse(_roundText, out int r) && r >= 1)
                Do("round " + r, () => ZombiesNet.HostDo("round:" + r));
            if (Btn($"Exfil round ({ZombiesRounds.ExfilRound})"))
                Do("exfil round", () => ZombiesNet.HostDo("exfilround"));
            GUILayout.EndHorizontal();

            Head("Map");
            GUILayout.BeginHorizontal();
            if (Btn("Open every door and debris"))
                Do("open all", () =>
                {
                    int n = 0;
                    foreach (Buyable b in FindObjectsOfType<Buyable>())
                        if (b != null && b.OpenFree())
                            n++;
                    ZombiesPlugin.Notify($"{n} doors and debris opened.", false);
                });
            if (Btn("Turn the power on") && !ZombiesMatch.PowerIsOn)
                Do("power on", ZombiesMatch.PowerOn);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Btn("Tear down nearest barricade"))
                Do("tear nearest", () => ZombiesBarricade.TearNearest(Me()));
            if (Btn("Repair every barricade"))
                Do("repair all", ZombiesBarricade.RepairAll);
            if (Btn("Reset rebuild points"))
                Do("rebuild points", ZombiesBarricade.NewRound);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Btn("Every zombie a crawler (test)"))
                Do("all crawlers", () => ZombiesNet.HostDo("crawlall"));
            GUILayout.EndHorizontal();
        }

        private void BoxTab()
        {
            Head("Teddy bear");
            MysteryBox.CheatTeddy = GUILayout.Toolbar(MysteryBox.CheatTeddy, new[] { "Normal rules", "Never", "Every spin" });
            GUILayout.Label("Normal: none in the first 4 uses at a spot, then 15%, 30% past 8 (sure once if it hasn't moved yet), 50% past 13.");
            if (Btn("Teddy on the next spin"))
                Do("teddy next", () => MysteryBox.ForceTeddy = true);

            Head("Wonder weapon odds");
            bool custom = MysteryBox.CheatWonderWeight >= 0f;
            bool want = GUILayout.Toggle(custom, " Change the wonder weapons' weight (normal: 1, as likely as any gun)");
            if (want != custom)
                MysteryBox.CheatWonderWeight = want ? 1f : -1f;
            if (MysteryBox.CheatWonderWeight >= 0f)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"x{MysteryBox.CheatWonderWeight:0.00}", GUILayout.Width(60f));
                MysteryBox.CheatWonderWeight = GUILayout.HorizontalSlider(MysteryBox.CheatWonderWeight, 0f, 20f);
                GUILayout.EndHorizontal();
                GUILayout.Label("0 = never, 20 = nearly always (the one-each rules still apply).");
            }

            Head("Repeats");
            MysteryBox.CheatNoPity = GUILayout.Toggle(MysteryBox.CheatNoPity, " Pity rule off (normal: the gun you just had x0.25, any earlier one x0.6)");
            GUILayout.Label("A gun for the next spin: Weapons tab > Box next.");
        }

        private void PhysicsTab()
        {
            GUILayout.Label("Live: the next shot / throw uses them. Saved in the config; bake the good ones in as the defaults.");
            Head("War Machine (plain): its M67s");
            Slider(ZombiesThrowTuning.WmSpeed, "Launch speed (m/s)");
            Slider(ZombiesThrowTuning.WmLift, "Lift above the aim (deg)");
            Slider(ZombiesThrowTuning.WmGravity, "Gravity (x)");
            Slider(ZombiesThrowTuning.WmDrag, "Air drag (per s)");
            Slider(ZombiesThrowTuning.WmBounce, "Bounce");
            Slider(ZombiesThrowTuning.WmGrip, "Keep along a surface");
            Head("Cymbal Monkey");
            Slider(ZombiesThrowTuning.MonkeyBounce, "Bounce");
            Slider(ZombiesThrowTuning.MonkeyHopKeep, "Run kept after first hop");
            Slider(ZombiesThrowTuning.MonkeyFriction, "Friction");
            Head("Hand grenades (M67)");
            Slider(ZombiesThrowTuning.NadeBounce, "Bounce");
            Slider(ZombiesThrowTuning.NadeFriction, "Sliding friction");
            Slider(ZombiesThrowTuning.NadeStaticFriction, "Starting friction");
            Slider(ZombiesThrowTuning.NadeSpinDrag, "Spin damping");
            Head("Blasts (reach on zombies, and the explosion shown)");
            Slider(ZombiesThrowTuning.SallyReach, "Sally: reach (m)");
            LookPicker(ZombiesThrowTuning.SallyLook, "Sally: effect");
            Slider(ZombiesThrowTuning.WmPapReach, "War Machine PaP: reach (m)");
            LookPicker(ZombiesThrowTuning.WmPapLook, "War Machine PaP: effect");
            GUILayout.Label("An effect can't be scaled: pick a smaller-looking one. Test shows it 6 m in front of you (no damage).");
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (Btn("All back to defaults"))
                Do("physics defaults", () =>
                {
                    foreach (ConfigEntry<float> e in new[] { ZombiesThrowTuning.WmSpeed, ZombiesThrowTuning.WmLift, ZombiesThrowTuning.WmGravity,
                                 ZombiesThrowTuning.WmDrag, ZombiesThrowTuning.WmBounce, ZombiesThrowTuning.WmGrip, ZombiesThrowTuning.MonkeyBounce,
                                 ZombiesThrowTuning.MonkeyHopKeep, ZombiesThrowTuning.MonkeyFriction, ZombiesThrowTuning.NadeBounce,
                                 ZombiesThrowTuning.NadeFriction, ZombiesThrowTuning.NadeStaticFriction, ZombiesThrowTuning.NadeSpinDrag })
                        if (e != null)
                            e.Value = (float)e.DefaultValue;
                });
            if (Btn("Write the values to the log"))
                Do("physics log", () =>
                {
                    var parts = new List<string>();
                    foreach (ConfigDefinition d in ZombiesPlugin.Instance.Config.Keys.Where(d => d.Section == ZombiesThrowTuning.Section))
                        parts.Add($"{d.Key} = {ZombiesPlugin.Instance.Config[d].BoxedValue}");
                    ZombiesPlugin.Log.LogInfo("[physics] " + string.Join("; ", parts));
                    ZombiesPlugin.Notify("Physics values written to the log.", false);
                });
            GUILayout.EndHorizontal();
        }

        // ---------- Weapons ----------

        private static List<(string, BoxGuns.Gun)> MakeGunList()
        {
            var list = new List<(string, BoxGuns.Gun)>();
            var seen = new HashSet<string>();
            void Add(BoxGuns.Gun g)
            {
                string tpl = g == null ? null : BoxGuns.Template(g);
                if (g == null || (tpl == null && g.Id != BoxGuns.MonkeyId) || !seen.Add(g.Id))
                    return;
                list.Add((Category(g, tpl), g));
            }
            // Every gun in box_builds.json (box, wall and starting guns), then the box's own list (the monkey, guns other
            // mods registered), left out when their mod isn't installed
            var templates = Singleton<ItemFactory>.Instance?.ItemTemplates;
            try
            {
                string path = Path.Combine(ZombiesPlugin.Dir, "box_builds.json");
                foreach (JObject o in JArray.Parse(File.ReadAllText(path)).OfType<JObject>())
                {
                    var g = new BoxGuns.Gun { Id = (string)o["id"], Name = (string)o["name"], Role = (string)o["role"], Base = o["base"] as JObject, Pap = o["pap"] as JObject };
                    string tpl = BoxGuns.Template(g);
                    if (tpl != null && (templates == null || templates.ContainsKey(tpl)))
                        Add(g);
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Cheat menu: box_builds.json not read ({e.Message})");
            }
            foreach (BoxGuns.Gun g in BoxGuns.BoxGunList())
                Add(g);
            string[] order = { "Wonder weapons", "Pistols", "SMGs", "Rifles", "Shotguns", "Marksman / sniper", "Machine guns", "Launchers", "Tacticals", "Other" };
            return list.OrderBy(x => Array.IndexOf(order, x.Item1) < 0 ? 99 : Array.IndexOf(order, x.Item1)).ThenBy(x => x.Item2.Name).ToList();
        }

        private static string Category(BoxGuns.Gun g, string tpl)
        {
            if (g.Id == BoxGuns.MonkeyId)
                return "Tacticals";
            if (g.Role == "box_wonder" || tpl == ZombiesAmmo.RaygunId || ZombiesWonder.IsSpecial(tpl))
                return "Wonder weapons";
            string cls = null;
            if (tpl != null && Singleton<ItemFactory>.Instance?.ItemTemplates is var t && t != null && t.TryGetValue(tpl, out ItemTemplate it) && it is WeaponTemplate w)
                cls = w.weapClass;
            switch (cls)
            {
                case "pistol": return "Pistols";
                case "smg": return "SMGs";
                case "assaultRifle":
                case "assaultCarbine": return "Rifles";
                case "shotgun": return "Shotguns";
                case "marksmanRifle":
                case "sniperRifle": return "Marksman / sniper";
                case "machinegun": return "Machine guns";
                case "grenadeLauncher": return "Launchers";
                default: return "Other";
            }
        }

        private static IEnumerator Give(BoxGuns.Gun gun, Player me, bool pap)
        {
            if (me == null)
                yield break;
            if (gun.Id == BoxGuns.MonkeyId)
            {
                yield return ZombiesMonkey.Give(me);
                yield break;
            }
            // Pack-a-Punched: its upgrade build, as the machine makes it (the M16's carries the M203: the menu's PaP M16
            // came without its launcher, 2026-12-15 self test)
            if (pap && gun.PresetTemplate == null && gun.Pap?["tpl"] != null)
                gun = new BoxGuns.Gun { Id = gun.Id, Name = gun.Name, Role = gun.Role, Base = gun.Pap, Pap = gun.Pap };
            string tpl = BoxGuns.Template(gun);
            yield return BoxGive.Give(gun, me);
            if (!pap)
                yield break;
            // Upgraded once it's in the hands
            for (float t = 0f; t < 5f; t += 0.25f)
            {
                if (me.HandsController?.Item is Weapon w && w.TemplateId.ToString() == tpl)
                {
                    ZombiesPaP.Infuse(w);
                    ZombiesAmmo.FillGun(w);
                    yield break;
                }
                yield return new WaitForSeconds(0.25f);
            }
            ZombiesPlugin.Notify($"The {gun.Name} wasn't in your hands to upgrade.", true);
        }

        internal static void PaPHands(Player me)
        {
            if (me?.HandsController?.Item is Weapon w)
            {
                ZombiesPaP.Infuse(w);
                ZombiesAmmo.FillGun(w);
            }
            else
                ZombiesPlugin.Notify("No gun in your hands.", true);
        }

        // ---------- Bits ----------

        private static Player Me() => Singleton<GameWorld>.Instance?.MainPlayer;

        private static void Do(string what, Action action)
        {
            ZombiesPlugin.Log.LogInfo($"[cheat] {what}");
            try
            {
                action();
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"[cheat] {what} failed: {e}");
                ZombiesPlugin.Notify($"{what} failed: {e.Message}", true);
            }
        }

        private static void Head(string text)
        {
            GUILayout.Space(6f);
            GUILayout.Label($"<b>{text}</b>");
        }

        private static bool Btn(string text) => GUILayout.Button(text);

        private static bool Btn(string text, float width) => GUILayout.Button(text, GUILayout.Width(width));

        private static void Toggle(ConfigEntry<bool> e, string text)
        {
            if (e == null)
                return;
            bool v = GUILayout.Toggle(e.Value, " " + text);
            if (v != e.Value)
            {
                e.Value = v;
                ZombiesPlugin.Log.LogInfo($"[cheat] {text}: {(v ? "on" : "off")}");
            }
        }

        private static void Slider(ConfigEntry<float> e, string label)
        {
            if (e == null)
                return;
            float min = 0f, max = 1f;
            if (e.Description?.AcceptableValues is AcceptableValueRange<float> range)
            {
                min = range.MinValue;
                max = range.MaxValue;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(190f));
            GUILayout.Label(e.Value.ToString("0.00"), GUILayout.Width(50f));
            float v = GUILayout.HorizontalSlider(e.Value, min, max, GUILayout.Width(250f));
            if (GUILayout.Button("default", GUILayout.Width(65f)))
                v = (float)e.DefaultValue;
            GUILayout.EndHorizontal();
            if (!Mathf.Approximately(v, e.Value))
                e.Value = Mathf.Round(v * 100f) / 100f;
        }

        private static List<string> _effects;

        // One of the game's explosion effects: < and > step through them ("shell's own" first), Test shows it in front of you
        private static void LookPicker(ConfigEntry<string> e, string label)
        {
            if (e == null)
                return;
            if (_effects == null || _effects.Count == 0)
                _effects = ZombiesThrowTuning.EffectNames();
            var options = new List<string> { "" };
            options.AddRange(_effects);
            int at = Mathf.Max(0, options.IndexOf(e.Value ?? ""));
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(190f));
            if (GUILayout.Button("<", GUILayout.Width(28f)))
                e.Value = options[(at - 1 + options.Count) % options.Count];
            GUILayout.Label(string.IsNullOrEmpty(e.Value) ? "(the shell's own)" : e.Value, GUILayout.Width(210f));
            if (GUILayout.Button(">", GUILayout.Width(28f)))
                e.Value = options[(at + 1) % options.Count];
            if (GUILayout.Button("Test", GUILayout.Width(50f)))
            {
                Player me = Me();
                string name = string.IsNullOrEmpty(e.Value) ? "Grenade_new" : e.Value;
                if (me != null && Singleton<Systems.Effects.Effects>.Instantiated)
                {
                    Vector3 flat = Vector3.ProjectOnPlane(me.Transform.forward, Vector3.up).normalized;
                    Vector3 at6 = me.Transform.position + flat * 6f;
                    if (Physics.Raycast(at6 + Vector3.up * 2f, Vector3.down, out RaycastHit floor, 6f))
                        at6 = floor.point;
                    Singleton<Systems.Effects.Effects>.Instance.EmitGrenade(name, at6, Vector3.up, 1f);
                    ZombiesPlugin.Log.LogInfo($"[cheat] test explosion {name}");
                }
            }
            GUILayout.EndHorizontal();
        }

        private static string Nice(string name) =>
            System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
    }
}
