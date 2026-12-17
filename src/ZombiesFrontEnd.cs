using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.UI;
using EFT.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KennerZombies
{
    /// <summary>
    /// The zombies main menu and lobby (user's mock-ups, 2026-11-10: "Zombies main menu.png", "lobby menu.png").
    ///
    /// Normal mode: one ZOMBIES MODE button at the main menu's top right (where the NORMAL / ZOMBIES switch was).
    ///
    /// Zombies mode, main menu: EFT's own buttons, its mode switch and the bottom task bar are gone; the zombies logo
    /// stays. On the left: PLAY (asks SOLO or CREATE LOBBY; in a party only the leader's OPEN LOBBY, which takes everyone
    /// in), WEAPON MASTERY (user, 2026-11-30); CURRENT PARTY beside them while in a party, Esc leaving it. Before: SOLO
    /// (EFT's map screen with only the zombies maps: pick one, PLAY SOLO or BACK), CREATE LOBBY,
    /// CUSTOMISE (the character screen), MATCH REPORT, STATISTICS, GAME SETTINGS (EFT's settings over the zombies video),
    /// ZOMBIES SETTINGS (the controls page, centred). EXIT ZOMBIES MODE at the bottom. On the right the SOCIAL list:
    /// IN GAME, ONLINE, OFFLINE; INVITE asks to make a lobby first; click a player for their statistics.
    ///
    /// The lobby (in a lobby): no logo; the map's card top left (picture, name, description, NO TIME / ROUND BASED /
    /// 1-4); CHANGE MAP (host only: the map list in its own window), ZOMBIES SETTINGS, GAME SETTINGS, START MATCH (the
    /// host's, lit once everyone else is ready; READY UP for the others). In the middle ZOMBIES LOBBY, the lobby type
    /// (the host switches PRIVATE / OPEN) and the players, host first, with a green / red light each: click one for INFO
    /// (their statistics) or, as the host, KICK. SOCIAL on the right. Esc asks before leaving (the host's leaving
    /// disbands the lobby).
    ///
    /// Everything is uGUI on our own canvases (the menus' look: ZombiesUi), over EFT's main menu, under the IMGUI pages
    /// (statistics, report, zombies settings). Pop-ups (invites, questions, the map list, a player's options) sit on a
    /// second canvas over everything at the menus, Esc closing them. The data and the server talk are ZombiesParty's.
    /// </summary>
    internal class ZombiesFrontEnd : MonoBehaviour
    {
        /// <summary>The zombies main menu or lobby is on screen.</summary>
        public static bool Showing { get; private set; }

        /// <summary>The lobby is on screen.</summary>
        public static bool InLobby { get; private set; }

        /// <summary>The zombies match's own Esc menu is on screen (LEAVE MATCH, settings, RESUME, social).</summary>
        public static bool InMatchMenu { get; private set; }

        /// <summary>Esc belongs to one of ours right now (a pop-up or an IMGUI page): EFT's menu mustn't close on it.</summary>
        public static bool BlockEsc => _modalUp || ZombiesControls.PageOpen || ZombiesStatsScreen.Open || ZombiesLabPage.Open;

        private static bool _modalUp;

        /// <summary>A window of ours (SOCIAL, a question...) is up over the menu: the match menu's level panel stands aside.</summary>
        public static bool ModalUp => _modalUp;

        private Canvas _main, _top;
        private CanvasScaler _mainScaler, _topScaler;
        private RectTransform _mainRoot, _topRoot;
        private CanvasGroup _menuGroup, _lobbyGroup, _normalGroup, _vignetteGroup, _matchGroup;
        private RectTransform _menu, _lobby, _normal, _match;
        private bool _built, _buildFailed, _wasVisible;
        private float _menuA, _lobbyA, _normalA, _matchA, _shownAt;
        private SocialPanel _matchSocial;
        private TextMeshProUGUI _pausedText;
        private string _inviteHeard;

        // Main menu
        private ZButton _play, _report;
        // In a party on the main menu (its players show in SOCIAL's PARTY; the CURRENT PARTY panel in the middle was taken
        // out: user, 2026-11-30)
        private bool _menuParty;
        // "No zombies map installed" beside SOLO when no map download is in (user, 2026-11-11)
        private TextMeshProUGUI _noMap;
        private SocialPanel _menuSocial, _lobbySocial;

        // Lobby
        private MapCard _lobbyCard;
        private ZButton _changeMap, _startButton, _typeButton, _fikaButton, _backButton;
        private TextMeshProUGUI _typeText, _fikaText, _footer, _countdown;
        private RectTransform _deploy;
        private CanvasGroup _deployGroup;
        private MapCard _deployCard;
        private float _deployA;
        // The wonder weapons in the box (user, 2026-11-16): under the lobby's map card, and on EFT's map screen for SOLO
        // (user, 2026-11-16: picked from the zombies main menu for SOLO, in the lobby by its host; shown while loading in)
        private WonderPanel _lobbyWonder, _deployWonder;
        private TextMeshProUGUI _menuWonder;
        private string _menuWonderShown;
        // The main menu's buttons' spacing, and the Dr. K points badge
        // Ten buttons now (CHALLENGES): a little closer together
        private const float MenuStep = 68f;
        private TextMeshProUGUI _menuPoints;
        private string _menuPointsShown;
        private readonly List<MemberRow> _rows = new List<MemberRow>();

        // Pop-ups
        private RectTransform _modal;
        private CanvasGroup _modalGroup;
        private string _modalKind;
        private Action _modalEsc;
        private string _inviteShown;

        // Toast, cover, banner
        private RectTransform _toast, _cover, _banner, _notice;
        private TextMeshProUGUI _noticeText;
        private CanvasGroup _noticeGroup;
        private float _noticeAt = -100f;
        private string _noticeParty;
        private bool _noticeLobby;
        // Clear of the main menu's EXIT ZOMBIES MODE button under it (it sat on it at 96)
        private const float NoticeSeconds = 4.5f, NoticeUp = 175f;
        private TextMeshProUGUI _toastText, _bannerText, _coverSub;
        private CanvasGroup _toastGroup, _coverGroup, _bannerGroup;
        private float _toastAt = -100f;
        private const float ToastSeconds = 3.6f;

        // Sounds as the lobby changes
        private string _partyId;
        private readonly HashSet<string> _members = new HashSet<string>();
        private bool _couldStart;

        private void Update()
        {
            try
            {
                Frame();
            }
            catch (Exception e)
            {
                if (Time.unscaledTime > _nextError)
                {
                    _nextError = Time.unscaledTime + 10f;
                    ZombiesPlugin.Log.LogError($"Zombies menus: {e}");
                }
            }
        }

        private float _nextError;

        private static EEftScreenType? Screen
        {
            get
            {
                try
                {
                    return Singleton<IScreenManager>.Instance?.CurrentScreenType is EEftScreenType t ? t : (EEftScreenType?)null;
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>An IMGUI page is up over the menus (they take the clicks and Esc).</summary>
        private static bool ImguiPage => ZombiesStatsScreen.Open || ZombiesControls.PageOpen || ZombiesReport.OnScreen || ZombiesLabPage.Open;

        private void Frame()
        {
            if (ZombiesNet.Headless)
                return;
            MenuScreen menu = ZombiesMainMenu.Menu;
            bool atMenus = ZombiesPlugin.AtMenus && !ZombiesMatch.Active;
            bool onMain = atMenus && !ZombiesPlugin.InRealRaid && Screen == EEftScreenType.MainMenu && menu != null
                          && menu.isActiveAndEnabled && !ZombiesReport.Waiting && !ZombiesGameOver.Black;
            bool zombies = ZombiesMapSelect.Zombies;
            bool show = onMain && zombies;
            // In a party on the main menu until its leader takes it into the lobby (user, 2026-11-30)
            if (ZombiesParty.Mine == null)
                ZombiesParty.MenuView = false;
            bool lobby = show && ZombiesParty.Mine != null && ZombiesParty.Mine.Lobby && !ZombiesParty.MenuView;
            _menuParty = show && !lobby && ZombiesParty.Mine != null;
            bool normalButton = onMain && !zombies;
            // In a zombies match: its Esc menu (EFT's raid menu, minimised) gets our own
            bool inMatch = ZombiesMatch.Active && ZombiesPlugin.InRealRaid;
            bool matchMenu = inMatch && !ZombiesGameOver.Active && Screen == EEftScreenType.MainMenu && menu != null && menu.isActiveAndEnabled;
            if (!_built && !_buildFailed && (show || normalButton || matchMenu || (atMenus || inMatch) && ZombiesParty.PendingInvite != null))
                Build();
            if (!_built)
                return;
            Showing = show;
            InLobby = lobby;
            InMatchMenu = matchMenu;
            // EFT's deploying screen (the player model, Fika's loading bars) in zombies mode: the map's card in place of
            // EFT's control tips (user, 2026-11-11)
            bool deploy = atMenus && zombies && Screen == EEftScreenType.TimeHasCome;
            DeployScreen(deploy);
            bool visible = show || matchMenu || deploy;
            if (visible && !_wasVisible)
                _shownAt = Time.unscaledTime;
            _wasVisible = visible;
            ZombiesMainMenu.FrontEnd(visible, lobby);

            // Fit the reference layout to the screen (narrower than 16:9: by width)
            float aspect = (float)UnityEngine.Screen.width / Mathf.Max(1, UnityEngine.Screen.height);
            _mainScaler.matchWidthOrHeight = _topScaler.matchWidthOrHeight = aspect < 1.76f ? 0f : 1f;

            float dt = Time.unscaledDeltaTime;
            _menuA = Mathf.MoveTowards(_menuA, show && !lobby ? 1f : 0f, dt * 4f);
            _lobbyA = Mathf.MoveTowards(_lobbyA, lobby ? 1f : 0f, dt * 4f);
            _normalA = Mathf.MoveTowards(_normalA, normalButton ? 1f : 0f, dt * 4f);
            _matchA = Mathf.MoveTowards(_matchA, matchMenu ? 1f : 0f, dt * 6f);
            _deployA = Mathf.MoveTowards(_deployA, deploy ? 1f : 0f, dt * 4f);
            Fade(_deployGroup, _deploy, _deployA, false);
            if (deploy)
                _deployWonder.Set(ZombiesWonder.ShownPicks, ZombiesWonder.ShownAny, false);
            if (deploy)
                _deployCard.Set(ZombiesParty.DeployMap ?? ZombiesParty.LobbyMap);
            Fade(_menuGroup, _menu, _menuA, show && !lobby);
            Fade(_lobbyGroup, _lobby, _lobbyA, lobby);
            Fade(_normalGroup, _normal, _normalA, normalButton);
            Fade(_matchGroup, _match, _matchA, matchMenu && !ImguiPage);
            _vignetteGroup.alpha = Mathf.Max(Mathf.Max(_menuA, _lobbyA), _matchA * 0.75f);
            _main.gameObject.SetActive(_menuA > 0f || _lobbyA > 0f || _normalA > 0f || _matchA > 0f || _deployA > 0f);
            _top.gameObject.SetActive(atMenus || inMatch);

            LobbySounds(atMenus);
            if (show && !lobby)
                UpdateMenu();
            if (lobby)
                UpdateLobby();
            if (matchMenu)
                UpdateMatch();
            if (atMenus || inMatch)
            {
                UpdateInvite(inMatch, matchMenu);
                if (atMenus)
                    UpdateRequests();
                UpdateToast();
                if (atMenus)
                {
                    UpdateNotice();
                    UpdateCover();
                    UpdateBanner(onMain);
                }
                if (atMenus || matchMenu)
                    Keys(lobby);
                // A pop-up in a match lives only on its menu
                if (inMatch && !matchMenu && _modal != null)
                    CloseModal(false);
            }
            else if (_modal != null)
                CloseModal(false);
        }

        private static void Fade(CanvasGroup g, RectTransform rt, float a, bool on)
        {
            g.alpha = a;
            g.interactable = g.blocksRaycasts = on && a > 0.5f;
            rt.gameObject.SetActive(a > 0f);
            // A small rise as it comes in
            rt.anchoredPosition = new Vector2(0f, (1f - a) * -14f);
        }

        // ---------- Esc ----------

        private void Keys(bool lobby)
        {
            if (!Input.GetKeyDown(KeyCode.Escape) || ImguiPage)
                return;
            // The same Esc that just closed a page of ours, or EFT's settings, isn't a new one (it asked to leave the
            // lobby: user, 2026-11-10)
            if (Time.unscaledTime - ZombiesUi.EscUsedAt < 0.4f || Time.unscaledTime - _shownAt < 0.4f)
                return;
            if (_modal != null)
            {
                Action esc = _modalEsc;
                CloseModal(true);
                esc?.Invoke();
                return;
            }
            if (lobby && !ZombiesParty.Starting && (ZombiesParty.Mine?.State == "open" || ZombiesParty.Playing))
                AskLeave();
            // On the main menu in a party: Esc leaves it (user, 2026-11-30)
            else if (_menuParty && (ZombiesParty.Mine?.State == "open" || ZombiesParty.Playing))
                AskLeaveParty();
        }

        // The lobby's BACK and Esc: the leader takes the party back to the main menu (kept together); a member leaves it
        private void AskLeave()
        {
            // A member (or anyone out of the party's running match): the main menu staying in the party, or leaving it
            // (user, 2026-11-30)
            if (!ZombiesParty.IsHost || ZombiesParty.Playing)
            {
                Choose("LEAVE THE LOBBY?", ZombiesParty.Playing ? "Your party's match is still on: REJOIN from PLAY or the social list." : "Go to the main menu and stay in the party, or leave it.",
                    new List<(string, Action, string)>
                    {
                        ("Main menu (stay in party)", () => ZombiesParty.MenuView = true, "back"),
                        ("Leave party", () => ZombiesParty.LeaveLobby(), "back"),
                        ("Cancel", null, "back"),
                    });
                return;
            }
            // The host: MENU takes the party back to the main menu; DISBAND leaves it (the rest stay in the lobby, the next
            // player leading); STAY stays (user, 2026-11-30)
            if (ZombiesParty.IsHost)
            {
                Choose("BACK TO MENU?", "MENU takes the whole party to the main menu. DISBAND leaves the party: the others stay in the lobby and the next player leads it.",
                    new List<(string, Action, string)>
                    {
                        ("Menu", () => ZombiesParty.BackToMenu(), "back"),
                        ("Disband", () => ZombiesParty.LeaveLobby(), "back"),
                        ("Stay", null, "back"),
                    });
                return;
            }
            AskLeaveParty();
        }

        // EXIT ZOMBIES MODE in a party leaves the party too, after a warning (user, 2026-12-02: it used to keep you in it)
        private void AskExitZombies()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            if (mine == null)
            {
                ZombiesMainMenu.LeaveZombies();
                return;
            }
            string next = mine.Members.FirstOrDefault(m => m.Id != mine.Id)?.Name;
            string lead = ZombiesParty.IsHost && next != null ? $" You lead it: {next} will lead it after you." : "";
            Confirm("EXIT ZOMBIES MODE?", $"You're in a party. Exiting zombies mode leaves the party.{lead} Are you sure?",
                "EXIT", "STAY", () =>
                {
                    ZombiesParty.LeaveLobby();
                    ZombiesMainMenu.LeaveZombies();
                }, null);
        }

        private void AskLeaveParty()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            string next = mine?.Members.FirstOrDefault(m => m.Id != mine.Id)?.Name;
            bool host = ZombiesParty.IsHost;
            Confirm("LEAVE PARTY?", host && next != null ? $"You lead the party: {next} will lead it after you. Are you sure?" : "Leave the party? Are you sure?",
                "LEAVE", "STAY", () => ZombiesParty.LeaveLobby(), null);
        }

        // PLAY: SOLO or a lobby, opened beside the button and level with it, each choice a full-size button with a line
        // saying what it does (user, 2026-11-30: "open to the right on level with the others larger ... better and
        // cleaner"). In a party only the lobby, and only its leader opens it
        private void OpenPlay()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            bool anyMap = ZombiesMaps.All.Any();
            bool leader = mine == null || ZombiesParty.IsHost;
            var choices = new List<(string label, string what, Action act, bool on)>
            {
                ("Solo", mine == null ? "Just you: pick a map and play." : "Not while you're in a party.", () => ZombiesParty.GoSolo(), anyMap && mine == null),
            };
            if (mine == null)
                choices.Add(("Create lobby", ZombiesParty.HasFika ? "Play together: invite players, ready up, start." : "Playing together needs Fika.",
                    () => ZombiesParty.OpenLobby(), anyMap && ZombiesParty.HasFika));
            else if (ZombiesParty.Playing)
                choices.Add(("Rejoin match", $"Back into your party's match on {ZombiesParty.MapName(mine.Map)}.", () => ZombiesParty.Rejoin(), ZombiesParty.CanRejoin));
            else if (mine.Lobby)
                choices.Add(("Back to the lobby", "Your party is in its lobby.", () => ZombiesParty.MenuView = false, true));
            else if (leader)
                choices.Add(("Open lobby", "Take your party into the lobby together.", () => ZombiesParty.OpenLobby(), anyMap && ZombiesParty.HasFika && mine.State == "open"));
            else
                choices.Add(("Lobby", "Your party's leader opens the lobby.", null, false));

            RectTransform m = OpenModal("play", null, 0.35f, true);
            ZombiesUi.Sound("open");
            // The PLAY button's top right corner, on the pop-ups' canvas
            var corners = new Vector3[4];
            ((RectTransform)_play.transform).GetWorldCorners(corners);
            Camera cam = _main.renderMode == RenderMode.ScreenSpaceOverlay ? null : _main.worldCamera;
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_topRoot, screen, null, out Vector2 at);
            const float w = 520f, row = 98f, pad = 14f;
            float h = pad * 2f + row * choices.Count - 8f;
            RectTransform panel = ZombiesUi.PanelWithShadow(m, "PlayChoices", ZombiesUi.Window, 0.6f);
            panel.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            panel.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, 1f), new Vector2(at.x + 16f, at.y + pad), new Vector2(w, h));
            for (int i = 0; i < choices.Count; i++)
            {
                var c = choices[i];
                ZButton b = ZombiesUi.Button(panel, "Button " + c.label, c.label, 30f, () =>
                {
                    CloseModal(false);
                    c.act?.Invoke();
                }, true);
                b.Interactable = c.on;
                ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(pad, -pad - i * row), new Vector2(w - 2f * pad, 60f));
                TextMeshProUGUI what = ZombiesUi.Text(panel, "What " + c.label, c.what, 18f, c.on ? ZombiesUi.Dim : ZombiesUi.Faint, TextAlignmentOptions.Left);
                what.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(pad + 8f, -pad - i * row - 63f), new Vector2(w - 2f * pad - 16f, 26f));
            }
        }

        // ---------- Building ----------

        private void Build()
        {
            try
            {
                _main = MakeCanvas("KennerZombies FrontEnd", MainOrder(), out _mainScaler, out _mainRoot);
                _top = MakeCanvas("KennerZombies FrontEnd Popups", 30500, out _topScaler, out _topRoot);

                // The vignette behind the zombies menus
                Image vig = ZombiesUi.Img(_mainRoot, "Vignette", ZombiesUi.Vignette, new Color(1f, 1f, 1f, 0.78f), false);
                vig.rectTransform.Fill();
                _vignetteGroup = vig.gameObject.AddComponent<CanvasGroup>();
                _vignetteGroup.blocksRaycasts = false;

                _menu = Layer(_mainRoot, "Menu", out _menuGroup);
                _lobby = Layer(_mainRoot, "Lobby", out _lobbyGroup);
                _normal = Layer(_mainRoot, "Normal", out _normalGroup);
                _match = Layer(_mainRoot, "Match", out _matchGroup);
                _deploy = Layer(_mainRoot, "Deploy", out _deployGroup);
                _deployCard = new MapCard(_deploy, new Vector2(620f, 530f));
                _deployCard.Root.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-90f, 40f), new Vector2(620f, 530f));
                _deployWonder = new WonderPanel(_deploy, new Vector2(620f, 140f), null);
                _deployWonder.Root.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-90f, -315f), new Vector2(620f, 140f));
                BuildMatch();
                BuildMenu();
                BuildLobby();
                BuildNormal();
                BuildOverlays();
                _built = true;
                ZombiesPlugin.Log.LogInfo($"Zombies menus: built (canvas order {_main.sortingOrder}, font {ZombiesUi.Font(false)?.name ?? "none"})");
            }
            catch (Exception e)
            {
                _buildFailed = true;
                ZombiesPlugin.Log.LogError($"Zombies menus: couldn't be built, EFT's menu stays: {e}");
            }
        }

        // Just over EFT's main menu canvas
        private static int MainOrder()
        {
            try
            {
                Canvas c = ZombiesMainMenu.Menu != null ? ZombiesMainMenu.Menu.GetComponentInParent<Canvas>() : null;
                c = c != null ? c.rootCanvas : null;
                if (c != null)
                {
                    ZombiesPlugin.Log.LogInfo($"Zombies menus: EFT's menu canvas '{c.name}' {c.renderMode}, order {c.sortingOrder}");
                    return Mathf.Clamp(c.sortingOrder + 5, 5, 29000);
                }
            }
            catch
            {
            }
            return 50;
        }

        private Canvas MakeCanvas(string name, int order, out CanvasScaler scaler, out RectTransform root)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(transform, false);
            go.layer = 5;
            Canvas c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = order;
            c.pixelPerfect = false;
            scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            scaler.referencePixelsPerUnit = 100f;
            go.AddComponent<GraphicRaycaster>();
            root = (RectTransform)go.transform;
            return c;
        }

        private static RectTransform Layer(RectTransform parent, string name, out CanvasGroup group)
        {
            RectTransform rt = ZombiesUi.Rect(parent, name).Fill();
            group = rt.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            rt.gameObject.SetActive(false);
            return rt;
        }

        // ----- The zombies main menu -----

        private void BuildMenu()
        {
            var items = new (string label, Action click)[]
            {
                // PLAY asks SOLO or a lobby (user, 2026-11-30), which freed a place for WEAPON MASTERY
                ("Play", OpenPlay),
                ("Weapon mastery", () => ZombiesStatsScreen.ShowMastery()),
                ("Weapons", OpenWeaponsWindow),
                // Dr. K's Lab (user, 2026-11-26): where Dr. K points are spent
                ("Dr. K's Lab", () => ZombiesLabPage.Show()),
                ("Customise", () => ZombiesStatsScreen.ShowCustomise()),
                ("Match report", () =>
                {
                    ZombiesReport.ShowLast();
                    ZombiesUi.Sound("open");
                }),
                ("Statistics", () => ZombiesStatsScreen.Show()),
                // The challenges on their own, pin one to track (user, 2026-11-26: "did we not add a challenges menu button")
                ("Challenges", () => ZombiesStatsScreen.ShowChallenges()),
                ("Game settings", () => ZombiesMainMenu.Menu?.Click(EMenuType.Settings)),
                ("Zombies settings", () => ZombiesControls.OpenPage()),
            };
            for (int i = 0; i < items.Length; i++)
            {
                ZButton b = ZombiesUi.Button(_menu, "Button " + items[i].label, items[i].label, 30f, items[i].click, true);
                // Nine buttons now (WEAPONS, DR. K'S LAB): closer together and a little smaller
                ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(70f, -340f - i * MenuStep), new Vector2(470f, 60f));
                if (i == 0)
                    _play = b;
                if (items[i].label == "Match report")
                    _report = b;
            }
            _noMap = ZombiesUi.Text(_menu, "NoMap", "No zombies map installed: get Dr K's SPZombies Stronghold Map", 24f, ZombiesUi.Red, TextAlignmentOptions.Left, true);
            ((RectTransform)_noMap.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(560f, -340f), new Vector2(620f, 68f));
            _noMap.gameObject.SetActive(false);
            _menuWonder = ZombiesUi.Text(_menu, "WonderPicks", "", 21f, ZombiesUi.Dim, TextAlignmentOptions.Left);
            _menuWonder.enableWordWrapping = true;
            ((RectTransform)_menuWonder.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(560f, -340f - 2 * MenuStep), new Vector2(620f, 64f));
            // The player's Dr. K points, top right over the social list (user, 2026-11-26)
            RectTransform badge = ZombiesUi.PanelWithShadow(_menu, "DrKPoints");
            badge.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-30f, -190f), new Vector2(445f, 96f));
            TextMeshProUGUI badgeName = ZombiesUi.Text(badge, "Name", "DR. K POINTS", 20f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 2f);
            badgeName.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -10f), new Vector2(420f, 28f));
            _menuPoints = ZombiesUi.Text(badge, "Value", "-", 38f, ZombiesUi.Gold, TextAlignmentOptions.Center, true, 2f);
            _menuPoints.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -40f), new Vector2(420f, 48f));
            // Your PMC's look for zombies (the game's character screen), a soldier's silhouette beside the points (user,
            // 2026-11-26: the CUSTOMISE button now opens weapon customisation)
            ZButton pmc = ZombiesUi.Button(_menu, "Button PMC", "", 18f, () => ZombiesMainMenu.Menu?.Click(EMenuType.Player));
            ((RectTransform)pmc.transform).Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-30f - 445f - 14f, -190f), new Vector2(96f, 96f));
            Image soldier = ZombiesUi.Img(pmc.transform, "Icon", ZombiesLabPage.Art("icons/soldier"), new Color(1f, 1f, 1f, 0.9f), false);
            soldier.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 8f), new Vector2(58f, 58f));
            TextMeshProUGUI pmcText = ZombiesUi.Text(pmc.transform, "Caption", "PMC", 15f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 2f);
            pmcText.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 4f), new Vector2(90f, 20f));
            ZButton exit = ZombiesUi.Button(_menu, "Button Exit", "Exit zombies mode", 28f, AskExitZombies, true);
            exit.ClickSound = "back";
            ((RectTransform)exit.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 56f), new Vector2(420f, 72f));
            // Down to the bottom of the screen (user, 2026-11-30: "should be able to go down to the end of the box")
            _menuSocial = new SocialPanel(this, _menu, new Vector2(445f, 756f), new Vector2(-30f, -300f));
        }



        // The pinned challenge over the Dr. K points on the zombies main menu, as in a match's menu (user, 2026-11-27: "would
        // be cool to mention the current pinned challenge somewhere on menus like above the points in the main menu")
        private void OnGUI()
        {
            if (_menuA > 0.95f && _lobbyA <= 0f && !ImguiPage && _modal == null)
            {
                // Fresh each time the menu comes back (after a match it still said 17/75 for a challenge done in it: user,
                // 2026-11-27): the Lab's state asked again (the gun counts are its weapon mastery)
                if (Event.current.type == EventType.Repaint)
                {
                    if (Time.unscaledTime - _pinnedSeenAt > 3f && !ZombiesLab.Busy && !ZombiesMatch.Active)
                        ZombiesLab.Ask("state");
                    _pinnedSeenAt = Time.unscaledTime;
                }
                ZombiesChallenges.DrawPinned();
            }
        }

        private static float _pinnedSeenAt = -10f;

        private void UpdateMenu()
        {
            // Without any zombies map (SPZombies on its own) SOLO opened an empty map screen and a lobby could never start
            bool anyMap = ZombiesMaps.All.Any();
            _play.Interactable = anyMap;
            if (_noMap.gameObject.activeSelf != !anyMap)
                _noMap.gameObject.SetActive(!anyMap);
            _report.Interactable = ZombiesReport.HasSaved;
            // Every 30 s (was 10): the balance only changes when a match banks or the Lab spends, and both already
            // bring the new total back with their reply
            ZombiesXp.RefreshBalance(30f);
            string points = ZombiesXp.Balance.HasValue ? ZombiesXp.Balance.Value.ToString("N0") : "-";
            if (points != _menuPointsShown)
            {
                _menuPointsShown = points;
                _menuPoints.text = points;
            }
            // What SOLO's box will hold (a lobby uses its host's)
            string picks = ZombiesWonder.Describe(ZombiesWonder.MyPicks, ZombiesWonder.MyAny).Replace(", ", "  ·  ")
                           + "\n" + ZombiesBoxPicks.Describe() + CutWords(ZombiesWonder.MyAny, ZombiesBoxPicks.MyCheat);
            if (picks != _menuWonderShown)
            {
                _menuWonderShown = picks;
                _menuWonder.text = picks;
            }
            _menuSocial.Refresh(false);
        }

        // ----- The lobby -----

        private void BuildLobby()
        {
            _lobbyCard = new MapCard(_lobby, new Vector2(630f, 545f));
            _lobbyCard.Root.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -40f), new Vector2(630f, 545f));

            _changeMap = LobbyButton(0, "Change map", OpenMapWindow);
            _lobbyWonder = new WonderPanel(_lobby, new Vector2(630f, 150f), OpenWeaponsWindow);
            _lobbyWonder.Root.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -765f), new Vector2(630f, 150f));
            LobbyButton(1, "Zombies settings", () => ZombiesControls.OpenPage());
            LobbyButton(2, "Game settings", () => ZombiesMainMenu.Menu?.Click(EMenuType.Settings));
            _startButton = LobbyButton(3, "Start match", StartPressed);

            // ZOMBIES LOBBY and the lobby type
            RectTransform head = ZombiesUi.PanelWithShadow(_lobby, "Title");
            head.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(50f, -140f), new Vector2(560f, 172f));
            TextMeshProUGUI title = ZombiesUi.Text(head, "Title", "ZOMBIES LOBBY", 40f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 4f);
            title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(520f, 52f));
            ZombiesUi.Line(head, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0.7f), 66f, 70f);
            _typeButton = ZombiesUi.Button(head, "Type", "Lobby type: private", 20f, () => ZombiesParty.TogglePrivate());
            _typeButton.ClickSound = "toggle";
            ((RectTransform)_typeButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 58f), new Vector2(360f, 40f));
            _typeText = ZombiesUi.Text(head, "TypeText", "LOBBY TYPE: PRIVATE", 20f, ZombiesUi.Ink, TextAlignmentOptions.Center, false, 1.5f);
            _typeText.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 58f), new Vector2(460f, 40f));
            // Fika mode: a free Fika headless hosts the match, or the host's own game (user, 2026-11-11)
            _fikaButton = ZombiesUi.Button(head, "Fika", "Fika mode: host", 20f, () =>
            {
                ZombiesParty.UseHeadless = !ZombiesParty.UseHeadless;
                if (ZombiesParty.UseHeadless)
                    ZombiesParty.Toast("Headless is used only if one is free when the match starts; otherwise your game hosts.");
            });
            _fikaButton.ClickSound = "toggle";
            ((RectTransform)_fikaButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(360f, 40f));
            _fikaText = ZombiesUi.Text(head, "FikaText", "FIKA MODE: HOST", 20f, ZombiesUi.Ink, TextAlignmentOptions.Center, false, 1.5f);
            _fikaText.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(460f, 40f));

            // The players
            RectTransform players = ZombiesUi.PanelWithShadow(_lobby, "Players");
            players.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(50f, -336f), new Vector2(640f, 524f));
            for (int i = 0; i < ZombiesPartyMax; i++)
                _rows.Add(new MemberRow(this, players, i));
            _countdown = ZombiesUi.Text(players, "Countdown", "", 40f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 3f);
            _countdown.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 64f), new Vector2(600f, 56f));
            _footer = ZombiesUi.Text(players, "Footer", "", 19f, ZombiesUi.Dim, TextAlignmentOptions.Center);
            _footer.enableWordWrapping = true;
            _footer.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(600f, 80f));
            Image fLine = ZombiesUi.Img(players, "FooterLine", ZombiesUi.Divider, new Color(1f, 1f, 1f, 0.14f), false);
            fLine.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 120f), new Vector2(560f, 1.5f));

            _lobbySocial = new SocialPanel(this, _lobby, new Vector2(525f, 790f), new Vector2(-26f, -266f));
            // BACK where the menu's EXIT ZOMBIES MODE is: the same question as Esc (user, 2026-11-11)
            _backButton = ZombiesUi.Button(_lobby, "Button Back", "Back", 28f, AskLeave, true);
            _backButton.ClickSound = "back";
            ((RectTransform)_backButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 56f), new Vector2(420f, 72f));
        }

        private const int ZombiesPartyMax = 4;

        // Two by two under the map card, together its width (four stacked left a dark gap beside them and pushed the
        // wonder weapons panel over the version text in the corner: user, 2026-11-26)
        private ZButton LobbyButton(int i, string label, Action click)
        {
            ZButton b = ZombiesUi.Button(_lobby, "Button " + label, label, 26f, click, true);
            ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f + (i % 2) * 321f, -603f - (i / 2) * 74f), new Vector2(309f, 64f));
            return b;
        }

        private void StartPressed()
        {
            if (ZombiesParty.Playing)
            {
                ZombiesParty.Rejoin();
                return;
            }
            if (ZombiesParty.IsHost)
            {
                if (ZombiesParty.Counting)
                    ZombiesParty.CancelCountdown();
                else
                    ZombiesParty.StartMatch();
            }
            else
                ZombiesParty.ToggleReady();
        }

        private void UpdateLobby()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            if (mine == null)
                return;
            bool host = ZombiesParty.IsHost;
            bool open = mine.State == "open";
            bool playing = ZombiesParty.Playing;
            bool starting = ZombiesParty.Starting || !open;
            _lobbyCard.Set(playing && !string.IsNullOrEmpty(mine.Map) ? mine.Map : ZombiesParty.LobbyMap);
            _lobbyWonder.Set(ZombiesWonder.ShownPicks, ZombiesWonder.ShownAny, host && open && !ZombiesParty.Counting);
            _changeMap.Interactable = host && open && !ZombiesParty.Counting;
            _backButton.Interactable = open && !starting || playing;
            // The party's match is on and this player is out of it: REJOIN where READY UP / START MATCH was
            if (playing)
            {
                _startButton.SetLabel(ZombiesParty.LeftOurMatch ? "Waiting for party" : "Rejoin match");
                _startButton.Interactable = ZombiesParty.CanRejoin;
            }
            else if (host)
            {
                _startButton.SetLabel(ZombiesParty.Counting ? "Cancel" : "Start match");
                _startButton.Interactable = !starting && (ZombiesParty.Counting || ZombiesParty.CanStart);
            }
            else
            {
                _startButton.SetLabel(ZombiesParty.WantReady ? "Not ready" : "Ready up");
                _startButton.Interactable = open && !starting;
            }
            _startButton.ClickSound = host || playing ? "select" : "toggle";
            string type = mine.Private ? "PRIVATE" : "OPEN";
            _typeButton.gameObject.SetActive(host && open);
            _typeButton.SetLabel("Lobby type: " + type);
            _typeText.gameObject.SetActive(!(host && open));
            _typeText.text = "LOBBY TYPE: <color=#" + ColorUtility.ToHtmlStringRGB(mine.Private ? ZombiesUi.Gold : ZombiesUi.Ready) + ">" + type + "</color>";
            // Fika mode: the host switches it only while a headless is free (locked to HOST otherwise)
            bool free = ZombiesParty.HeadlessFree > 0;
            bool headless = host ? ZombiesParty.UseHeadless && free : mine.Headless;
            string mode = headless ? "HEADLESS" : "HOST";
            _fikaButton.gameObject.SetActive(host && open);
            _fikaButton.Interactable = free && !ZombiesParty.Counting;
            _fikaButton.SetLabel(free ? "Fika mode: " + mode : "Fika mode: host (no headless free)");
            _fikaText.gameObject.SetActive(!(host && open));
            _fikaText.text = "FIKA MODE: <color=#" + ColorUtility.ToHtmlStringRGB(headless ? ZombiesUi.Ready : ZombiesUi.Gold) + ">" + mode + "</color>";
            for (int i = 0; i < _rows.Count; i++)
                _rows[i].Set(i < mine.Members.Count ? mine.Members[i] : null, mine, i);
            if (playing)
            {
                int inIt = mine.Members.Count(m => m.InMatch);
                _countdown.text = "MATCH IN PROGRESS";
                _footer.text = ZombiesParty.LeftOurMatch
                    ? $"{inIt} of {mine.Members.Count} still in the match on {ZombiesParty.MapName(mine.Map)}. A match you left can't be joined again: you'll all be back in this lobby when it's over."
                    : $"{inIt} of {mine.Members.Count} in the match on {ZombiesParty.MapName(mine.Map)}. Press REJOIN MATCH to get back in.";
            }
            else if (ZombiesParty.Counting)
            {
                int n = ZombiesParty.CountdownLeft;
                _countdown.text = n > 0 ? $"MATCH STARTS IN {n}" : "STARTING...";
                _footer.text = host ? "Press CANCEL to stop the countdown." : "Get ready...";
            }
            else if (starting)
            {
                _countdown.text = "STARTING MATCH";
                _footer.text = host ? "Hosting the match..." : $"{ZombiesParty.Name(mine.Id, mine)} is hosting the match...";
            }
            else
            {
                _countdown.text = "";
                string first = mine.Members.Count < 2 ? "Invite players from the social list to fill the lobby."
                    : host ? (ZombiesParty.AllOthersReady(mine) ? "Everyone's ready: press START MATCH." : "All players must be ready to start the match.")
                    : ZombiesParty.WantReady ? $"You're ready. {ZombiesParty.Name(mine.Id, mine)} starts the match." : "All players must be ready to start the match.";
                _footer.text = first + "\n<color=#8a8680>Click on players for options</color>";
            }
            _lobbySocial.Refresh(true);
        }

        // ----- The match's Esc menu: LEAVE MATCH, ZOMBIES SETTINGS, GAME SETTINGS, RESUME, and the social list -----
        // The match shows through behind it (EFT's menu scene is held off: ZombiesMainMenu), the HUD's round, portrait
        // and points stand aside while it's up (user, 2026-11-10)

        private void BuildMatch()
        {
            _pausedText = ZombiesUi.Text(_match, "Paused", "", 46f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 6f);
            _pausedText.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0f), new Vector2(72f, 200f), new Vector2(700f, 64f));
            // RESUME at the top, LEAVE MATCH at the bottom (user, 2026-11-11)
            var items = new (string label, Action click, string sound)[]
            {
                ("Resume", () => ZombiesMainMenu.Menu?._hideScreenButton?.OnClick?.Invoke(), "back"),
                // The challenges, mid-match (user, 2026-11-26): pin one to see its live count here
                ("Challenges", () => ZombiesStatsScreen.ShowChallenges(), "select"),
                ("Zombies settings", () => ZombiesControls.OpenPage(), "select"),
                ("Game settings", OpenGameSettingsInMatch, "select"),
                ("Leave match", AskLeaveMatch, "select"),
            };
            for (int i = 0; i < items.Length; i++)
            {
                ZButton b = ZombiesUi.Button(_match, "Button " + items[i].label, items[i].label, 30f, items[i].click, true);
                b.ClickSound = items[i].sound;
                ((RectTransform)b.transform).Place(new Vector2(0f, 0.5f), new Vector2(0f, 1f), new Vector2(70f, 180f - i * 87f), new Vector2(470f, 74f));
            }
            _matchSocial = new SocialPanel(this, _match, new Vector2(445f, 700f), new Vector2(-30f, -190f));
            // Solo only: whether Esc's menu pauses the match (user, 2026-11-27: "in solo allow players to turn off the game
            // pause in the bottom left in esc menu"); remembered
            _pauseToggle = ZombiesUi.Button(_match, "Button Pause Toggle", "", 22f, () => ZombiesPause.SoloPauses = !ZombiesPause.SoloPauses);
            _pauseToggle.ClickSound = "toggle";
            ((RectTransform)_pauseToggle.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(70f, 56f), new Vector2(380f, 60f));
        }

        private ZButton _pauseToggle;
        private string _pauseToggleShown;

        private void UpdateMatch()
        {
            bool solo = ZombiesPause.Solo;
            if (_pauseToggle.gameObject.activeSelf != solo)
                _pauseToggle.gameObject.SetActive(solo);
            string toggle = ZombiesPause.SoloPauses ? "GAME PAUSE: ON" : "GAME PAUSE: OFF";
            if (toggle != _pauseToggleShown)
            {
                _pauseToggleShown = toggle;
                _pauseToggle.Label.text = toggle;
            }
            _pausedText.text = ZombiesPause.Paused ? "PAUSED" : "";
            _matchSocial.Refresh(false);
        }

        /// <summary>
        /// EFT's settings from the match's menu. In a raid they open from the bottom task bar's settings button (its own
        /// event); the main menu's route (MenuScreen.Click) does nothing there (user, 2026-11-11: GAME SETTINGS didn't
        /// open). So the task bar's event is raised as its button would (the bar itself is hidden in zombies matches).
        /// </summary>
        private static void OpenGameSettingsInMatch()
        {
            try
            {
                MenuTaskBar bar = FindObjectOfType<MenuTaskBar>();
                if (bar != null && HarmonyLib.AccessTools.Field(typeof(MenuTaskBar), "OnTaskBarButtonPressed")?.GetValue(bar) is Action<EMenuType, bool> pressed)
                {
                    pressed(EMenuType.Settings, true);
                    ZombiesPlugin.Log.LogInfo("Zombies menus: game settings opened (task bar)");
                    return;
                }
                ZombiesPlugin.Log.LogWarning($"Zombies menus: no task bar to open the game settings from ({(bar == null ? "no bar" : "no listener")}): trying the menu's way");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies menus: game settings from the task bar failed ({e.Message}): trying the menu's way");
            }
            ZombiesMainMenu.Menu?.Click(EMenuType.Settings);
        }

        /// <summary>Out of the match the way EFT's own DISCONNECT goes (no rewards: ZombiesLeave).</summary>
        // LEAVE MATCH: in a party, the main menu staying in it (REJOIN from there) or leaving it too (user, 2026-11-30)
        private void AskLeaveMatch()
        {
            if (ZombiesParty.Mine == null)
            {
                Confirm("LEAVE MATCH?", "Leave the match now? Your points and stats so far are kept. Are you sure?", "LEAVE", "STAY", LeaveMatchNow, null);
                return;
            }
            Choose("LEAVE MATCH?", "Your points and stats so far are kept. A match you leave can't be joined again: stay in the party to be back in its lobby together when the match is over.",
                new List<(string, Action, string)>
                {
                    ("Main menu (stay in party)", LeaveMatchNow, "select"),
                    ("Main menu (leave party)", () =>
                    {
                        ZombiesParty.LeaveLobby();
                        LeaveMatchNow();
                    }, "select"),
                    ("Cancel", null, "back"),
                });
        }

        private static void LeaveMatchNow()
        {
            try
            {
                ZombiesPlugin.Log.LogInfo("Zombies menus: leaving the match from the menu");
                // Solo: the match ends as it would at the last down, with its game over (it ends the raid itself)
                // (user, 2026-11-27: "no game over cutscene for solo players leaving match": under Fika a solo raid is
                // Online too, so it went out by EFT's disconnect instead)
                if (ZombiesPause.Solo && ZombiesMatch.Active && !ZombiesGameOver.Active
                    && ZombiesPlugin.CurrentPlayer(out _, out EFT.Player me) && me != null)
                {
                    ZombiesGameOver.Begin(me, "left the match");
                    return;
                }
                ZombiesLeave.SkipNextReconnectScreen();
                ZombiesMainMenu.Menu?._disconnectButton?.OnClick?.Invoke();
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogError($"Zombies menus: couldn't leave the match: {e}");
            }
        }

        // EFT's own tips panel and location name off on the zombies deploying screen, back for normal raids
        private bool _deployHidden;

        private void DeployScreen(bool zombies)
        {
            var screen = ZombiesMapSelect.DeployScreen;
            if (screen == null)
                return;
            if (zombies)
            {
                if (screen._bannersPanel != null && screen._bannersPanel.gameObject.activeSelf)
                    screen._bannersPanel.gameObject.SetActive(false);
                if (screen._locationName != null && screen._locationName.gameObject.activeSelf)
                    screen._locationName.gameObject.SetActive(false);
                _deployHidden = true;
            }
            else if (_deployHidden && !ZombiesMapSelect.Zombies)
            {
                _deployHidden = false;
                screen._bannersPanel?.gameObject.SetActive(true);
                screen._locationName?.gameObject.SetActive(true);
            }
        }

        // ----- Normal mode: the ZOMBIES MODE button -----

        private void BuildNormal()
        {
            TextMeshProUGUI label = ZombiesUi.Text(_normal, "Label", "GAME MODE", 15f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 2f);
            label.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-60f, -82f), new Vector2(260f, 22f));
            ZButton b = ZombiesUi.Button(_normal, "Zombies mode", "Zombies mode", 24f, () => ZombiesMainMenu.EnterZombies(), true);
            ((RectTransform)b.transform).Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-60f, -106f), new Vector2(260f, 56f));
        }

        // ---------- Pop-ups ----------

        private void BuildOverlays()
        {
            // The toast (top middle)
            _toast = ZombiesUi.PanelWithShadow(_topRoot, "Toast", ZombiesUi.Window, 0.5f);
            _toast.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -64f), new Vector2(680f, 60f));
            _toastGroup = _toast.gameObject.AddComponent<CanvasGroup>();
            _toastGroup.blocksRaycasts = false;
            _toastGroup.alpha = 0f;
            Image accent = ZombiesUi.Img(_toast, "Accent", null, ZombiesUi.Red, false);
            accent.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(4f, 36f));
            _toastText = ZombiesUi.Text(_toast, "Text", "", 21f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            _toastText.enableWordWrapping = true;
            _toastText.rectTransform.Fill(20f, 4f, 20f, 4f);

            // A box rising from the bottom: the party's host went back to the main menu from the lobby
            _notice = ZombiesUi.PanelWithShadow(_topRoot, "Notice", ZombiesUi.Window, 0.5f);
            _notice.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, NoticeUp), new Vector2(700f, 64f));
            _noticeGroup = _notice.gameObject.AddComponent<CanvasGroup>();
            _noticeGroup.blocksRaycasts = false;
            _noticeGroup.alpha = 0f;
            Image noticeAccent = ZombiesUi.Img(_notice, "Accent", null, ZombiesUi.Red, false);
            noticeAccent.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(4f, 38f));
            _noticeText = ZombiesUi.Text(_notice, "Text", "", 21f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            _noticeText.rectTransform.Fill(20f, 4f, 20f, 4f);
            _notice.gameObject.SetActive(false);

            // In a lobby, away from the main menu: where to go
            _banner = ZombiesUi.PanelWithShadow(_topRoot, "Banner", ZombiesUi.Window, 0.4f);
            _banner.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(760f, 44f));
            _bannerGroup = _banner.gameObject.AddComponent<CanvasGroup>();
            _bannerGroup.blocksRaycasts = false;
            _bannerGroup.alpha = 0f;
            _bannerText = ZombiesUi.Text(_banner, "Text", "", 19f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            _bannerText.rectTransform.Fill(14f, 0f, 14f, 0f);

            // STARTING MATCH: over EFT's screens while the host's game walks them and everyone joins
            _cover = ZombiesUi.Rect(_topRoot, "Cover").Fill();
            Image black = _cover.gameObject.AddComponent<Image>();
            black.color = new Color(0f, 0f, 0f, 0.94f);
            black.raycastTarget = true;
            _coverGroup = _cover.gameObject.AddComponent<CanvasGroup>();
            _coverGroup.alpha = 0f;
            Image vig = ZombiesUi.Img(_cover, "Vignette", ZombiesUi.Vignette, Color.white, false);
            vig.rectTransform.Fill();
            TextMeshProUGUI big = ZombiesUi.Text(_cover, "Title", "STARTING MATCH", 54f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 6f);
            big.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 30f), new Vector2(1200f, 80f));
            _coverSub = ZombiesUi.Text(_cover, "Sub", "", 22f, ZombiesUi.Dim, TextAlignmentOptions.Center);
            _coverSub.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -30f), new Vector2(1200f, 40f));
            _cover.gameObject.SetActive(false);
        }

        private void UpdateToast()
        {
            float t = Time.unscaledTime - _toastAt;
            if (t > ToastSeconds)
            {
                string next = ZombiesParty.TakeToast();
                if (next != null)
                {
                    _toastText.text = next;
                    _toastAt = Time.unscaledTime;
                    t = 0f;
                    ZombiesUi.Sound("toggle");
                }
            }
            float a = t > ToastSeconds ? 0f : Mathf.Clamp01(Mathf.Min(t / 0.3f, (ToastSeconds - t) / 0.35f));
            _toastGroup.alpha = a;
            _toast.gameObject.SetActive(a > 0f);
        }

        // A member's game: the host took the party out of its lobby back to the main menu
        private void UpdateNotice()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            if (mine != null && mine.State == "open" && !ZombiesParty.IsHost)
            {
                if (_noticeLobby && !mine.Lobby && _noticeParty == mine.Id)
                {
                    _noticeText.text = $"The host ({ZombiesParty.Name(mine.Id, mine)}) went back to the main menu.";
                    _noticeAt = Time.unscaledTime;
                    ZombiesUi.Sound("toggle");
                }
                _noticeLobby = mine.Lobby;
                _noticeParty = mine.Id;
            }
            else
            {
                _noticeLobby = false;
                _noticeParty = mine?.Id;
            }
            float t = Time.unscaledTime - _noticeAt;
            float shown = t > NoticeSeconds ? 0f : Mathf.Clamp01(Mathf.Min(t / 0.3f, (NoticeSeconds - t) / 0.35f));
            // It rises into place and sinks away again
            float ease = 1f - (1f - shown) * (1f - shown);
            _notice.anchoredPosition = new Vector2(0f, NoticeUp - (1f - ease) * 120f);
            _noticeGroup.alpha = shown;
            _notice.gameObject.SetActive(shown > 0f);
        }

        private float _coverA, _coverSince = -1f;

        private void UpdateCover()
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            bool want = (ZombiesParty.Starting || mine != null && mine.State != "open")
                        && Screen != EEftScreenType.TimeHasCome && !ZombiesMatch.Active;
            if (want && _coverSince < 0f)
                _coverSince = Time.unscaledTime;
            if (!want)
                _coverSince = -1f;
            // Never longer than half a minute (an error of Fika's must be seen)
            if (want && Time.unscaledTime - _coverSince > 30f)
                want = false;
            _coverA = Mathf.MoveTowards(_coverA, want ? 1f : 0f, Time.unscaledDeltaTime * 3f);
            _coverGroup.alpha = _coverA;
            _coverGroup.blocksRaycasts = want;
            _cover.gameObject.SetActive(_coverA > 0f);
            if (_coverA > 0f)
                _coverSub.text = (ZombiesParty.IsHost ? "Hosting the match" : "Joining the match") + new string('.', (int)(Time.unscaledTime * 2.5f) % 4);
        }

        private void UpdateBanner(bool onMain)
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            EEftScreenType? s = Screen;
            bool want = mine != null && mine.State == "open" && !onMain && s != EEftScreenType.SelectLocation && s != EEftScreenType.SelectRaidSide;
            if (want)
                _bannerText.text = ZombiesParty.IsHost ? "You're hosting a zombies lobby: back to the main menu to start the match."
                    : $"You're in {ZombiesParty.Name(mine.Id, mine)}'s zombies lobby: back to the main menu to ready up.";
            _bannerGroup.alpha = Mathf.MoveTowards(_bannerGroup.alpha, want ? 1f : 0f, Time.unscaledDeltaTime * 4f);
            _banner.gameObject.SetActive(_bannerGroup.alpha > 0f);
        }

        // Players coming and going in the lobby, the lobby made or gone, everyone ready (the host's)
        private void LobbySounds(bool atMenus)
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            if (!atMenus)
            {
                _partyId = null;
                _members.Clear();
                return;
            }
            if (mine == null)
            {
                if (_partyId != null)
                {
                    ZombiesUi.Sound("leave");
                    if (_modalKind == "options" || _modalKind == "maps")
                        CloseModal(false);
                }
                _partyId = null;
                _members.Clear();
                _couldStart = false;
                return;
            }
            var now = new HashSet<string>(mine.Members.Select(m => m.Id));
            if (_partyId == null)
                ZombiesUi.Sound("join");
            else
            {
                string me = ZombiesParty.MyId;
                if (now.Any(id => id != me && !_members.Contains(id)))
                    ZombiesUi.Sound("join");
                else if (_members.Any(id => id != me && !now.Contains(id)))
                    ZombiesUi.Sound("leave");
            }
            _partyId = mine.Id;
            _members.Clear();
            _members.UnionWith(now);
            bool can = ZombiesParty.CanStart;
            if (can && !_couldStart)
                ZombiesUi.Sound("all_ready");
            _couldStart = can;
        }

        // ----- The modal layer: one pop-up at a time, Esc closes it -----

        private RectTransform OpenModal(string kind, Action esc, float dim = 0.6f, bool clickOutsideCloses = false)
        {
            CloseModal(false);
            _modalUp = true;
            _modalKind = kind;
            _modalEsc = esc;
            _modal = ZombiesUi.Rect(_topRoot, "Modal " + kind).Fill();
            _modal.SetSiblingIndex(Mathf.Max(0, _cover.GetSiblingIndex()));
            Image back = _modal.gameObject.AddComponent<Image>();
            back.color = new Color(0f, 0f, 0f, dim);
            back.raycastTarget = true;
            if (clickOutsideCloses)
            {
                ZClickable c = _modal.gameObject.AddComponent<ZClickable>();
                c.Clicked = _ => CloseModal(true);
            }
            _modalGroup = _modal.gameObject.AddComponent<CanvasGroup>();
            _modalGroup.alpha = 0f;
            StartCoroutine(FadeIn(_modalGroup));
            return _modal;
        }

        private static System.Collections.IEnumerator FadeIn(CanvasGroup g)
        {
            while (g != null && g.alpha < 1f)
            {
                g.alpha = Mathf.MoveTowards(g.alpha, 1f, Time.unscaledDeltaTime * 7f);
                yield return null;
            }
        }

        private void CloseModal(bool sound)
        {
            if (_modal == null)
                return;
            if (sound)
                ZombiesUi.Sound("close");
            Destroy(_modal.gameObject);
            _modalUp = false;
            _modal = null;
            _modalKind = null;
            _modalEsc = null;
            _inviteShown = null;
        }

        /// <summary>A window in the middle of the screen with its title; the returned rect is its body.</summary>
        private RectTransform Window(RectTransform modal, string title, Vector2 size)
        {
            RectTransform w = ZombiesUi.PanelWithShadow(modal, "Window", ZombiesUi.Window, 0.75f);
            w.Place(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size);
            // Clicks on the window don't fall through to the close-on-click-outside
            w.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            Image accent = ZombiesUi.Img(w, "TopAccent", ZombiesUi.Divider, ZombiesUi.Red, false);
            accent.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -1f), new Vector2(size.x - 30f, 2f));
            TextMeshProUGUI t = ZombiesUi.Text(w, "Title", title, 32f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 3f);
            t.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(size.x - 40f, 44f));
            ZombiesUi.Line(w, new Color(1f, 1f, 1f, 0.14f), 70f, 40f);
            return w;
        }

        private void Confirm(string title, string body, string yes, string no, Action onYes, Action onNo)
        {
            RectTransform m = OpenModal("confirm", onNo);
            ZombiesUi.Sound("open");
            RectTransform w = Window(m, title, new Vector2(680f, 260f));
            TextMeshProUGUI text = ZombiesUi.Text(w, "Body", body, 22f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            text.enableWordWrapping = true;
            text.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -86f), new Vector2(600f, 70f));
            ZButton y = ZombiesUi.Button(w, "Yes", yes, 22f, () =>
            {
                CloseModal(false);
                onYes?.Invoke();
            });
            ((RectTransform)y.transform).Place(new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 22f), new Vector2(240f, 54f));
            ZButton n = ZombiesUi.Button(w, "No", no, 22f, () =>
            {
                CloseModal(false);
                onNo?.Invoke();
            });
            n.ClickSound = "back";
            ((RectTransform)n.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(10f, 22f), new Vector2(240f, 54f));
        }

        /// <summary>A question with a few answers side by side (the last is the Esc answer).</summary>
        private void Choose(string title, string body, List<(string label, Action act, string sound)> answers)
        {
            Action esc = answers.Count > 0 ? answers[answers.Count - 1].act : null;
            RectTransform m = OpenModal("choose", esc);
            ZombiesUi.Sound("open");
            const float bw = 300f, gap = 16f;
            float width = Mathf.Max(680f, answers.Count * bw + (answers.Count - 1) * gap + 60f);
            RectTransform w = Window(m, title, new Vector2(width, 270f));
            TextMeshProUGUI text = ZombiesUi.Text(w, "Body", body, 22f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            text.enableWordWrapping = true;
            text.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -86f), new Vector2(width - 80f, 70f));
            for (int i = 0; i < answers.Count; i++)
            {
                var a = answers[i];
                ZButton b = ZombiesUi.Button(w, "Answer " + i, a.label, 20f, () =>
                {
                    CloseModal(false);
                    a.act?.Invoke();
                });
                b.ClickSound = a.sound;
                float x = -((answers.Count - 1) * (bw + gap)) / 2f + i * (bw + gap);
                ((RectTransform)b.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(x, 22f), new Vector2(bw, 54f));
            }
        }

        /// <summary>A small menu of choices where the player clicked (a player's options); a click outside closes it.</summary>
        private void Options(Vector2 screenPos, string heading, List<(string label, Action act, bool on)> items)
        {
            RectTransform m = OpenModal("options", null, 0.18f, true);
            ZombiesUi.Sound("open");
            float h = 52f + items.Count * 50f;
            RectTransform w = ZombiesUi.PanelWithShadow(m, "Options", ZombiesUi.Window, 0.6f);
            w.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_topRoot, screenPos, null, out Vector2 local);
            Vector2 size = _topRoot.rect.size;
            // Kept on the screen
            float x = Mathf.Clamp(local.x + 8f, -size.x / 2f + 10f, size.x / 2f - 290f);
            float y = Mathf.Clamp(local.y - 8f, -size.y / 2f + h + 10f, size.y / 2f - 10f);
            w.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, 1f), new Vector2(x, y), new Vector2(280f, h));
            TextMeshProUGUI t = ZombiesUi.Text(w, "Heading", heading, 18f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 1.5f);
            t.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -10f), new Vector2(250f, 30f));
            ZombiesUi.Line(w, new Color(1f, 1f, 1f, 0.14f), 42f, 10f);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                ZButton b = ZombiesUi.Button(w, item.label, item.label, 19f, () =>
                {
                    CloseModal(false);
                    item.act?.Invoke();
                });
                b.Interactable = item.on;
                ((RectTransform)b.transform).Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -50f - i * 50f), new Vector2(252f, 42f));
            }
        }

        // ----- The invite pop-up: centre screen, over everything, JOIN / DECLINE (Esc declines) -----

        private void UpdateInvite(bool inMatch, bool matchMenu)
        {
            ZombiesParty.Invite live = ZombiesParty.PendingInvite;
            ZombiesParty.Invite inv = ImguiPage ? null : live;
            string key = inv == null ? null : (inv.Id ?? inv.PartyId);
            // In a match, playing: a note at the top middle (press Esc to answer); the question on the Esc menu
            if (inMatch)
            {
                string liveKey = live == null ? null : (live.Id ?? live.PartyId);
                if (liveKey != null && liveKey != _inviteHeard)
                {
                    _inviteHeard = liveKey;
                    ZombiesUi.Sound("invite");
                }
                bool note = live != null && !matchMenu;
                if (note)
                    _bannerText.text = $"<b>{live.From}</b> invited you to their zombies lobby  -  press <color=#{ColorUtility.ToHtmlStringRGB(ZombiesUi.Red)}>ESC</color> to answer";
                _bannerGroup.alpha = Mathf.MoveTowards(_bannerGroup.alpha, note ? 1f : 0f, Time.unscaledDeltaTime * 4f);
                _banner.gameObject.SetActive(_bannerGroup.alpha > 0f);
                if (!matchMenu)
                    return;
            }
            if (inv == null)
            {
                if (_modalKind == "invite")
                    CloseModal(false);
                return;
            }
            if (_modalKind == "invite" && _inviteShown == key)
                return;
            // A question already up waits for its answer; options or the map list make way
            if (_modalKind == "confirm")
                return;
            bool missing = inv.Missing.Count > 0;
            if (inMatch && !missing)
            {
                // From inside a match: taking it means leaving the match
                RectTransform mm = OpenModal("invite", () => ZombiesParty.AnswerInvite(false), 0.65f);
                _inviteShown = key;
                ZombiesUi.Sound("open");
                RectTransform ww = Window(mm, "ZOMBIES INVITE", new Vector2(720f, 300f));
                TextMeshProUGUI body = ZombiesUi.Text(ww, "Body", $"<b>{inv.From}</b> has invited you to their lobby. Do you wish to leave?\n"
                    + "<size=80%><color=#8a8680>Note: progress from this match will not be saved.</color></size>", 23f, ZombiesUi.Ink, TextAlignmentOptions.Center);
                body.enableWordWrapping = true;
                body.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -86f), new Vector2(650f, 100f));
                ZButton yes = ZombiesUi.Button(ww, "Yes", "Yes", 22f, () =>
                {
                    CloseModal(false);
                    ZombiesParty.AnswerInvite(true);
                    LeaveMatchNow();
                });
                ((RectTransform)yes.transform).Place(new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 22f), new Vector2(240f, 54f));
                ZButton nope = ZombiesUi.Button(ww, "No", "No", 22f, () =>
                {
                    CloseModal(false);
                    ZombiesParty.AnswerInvite(false);
                });
                nope.ClickSound = "back";
                ((RectTransform)nope.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(10f, 22f), new Vector2(240f, 54f));
                return;
            }
            RectTransform m = OpenModal("invite", () => ZombiesParty.AnswerInvite(false), 0.65f);
            _inviteShown = key;
            if (!inMatch)
                ZombiesUi.Sound("invite");
            RectTransform w = Window(m, "ZOMBIES INVITE", new Vector2(700f, missing ? 400f : 280f));
            string where = string.IsNullOrEmpty(inv.Map) ? "" : " on <color=#" + ColorUtility.ToHtmlStringRGB(ZombiesUi.Red) + ">" + ZombiesParty.MapName(inv.Map) + "</color>";
            TextMeshProUGUI text = ZombiesUi.Text(w, "Body", $"<b>{inv.From}</b> invited you to play zombies{where}.", 24f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            text.enableWordWrapping = true;
            text.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -88f), new Vector2(620f, 70f));
            if (missing)
            {
                TextMeshProUGUI need = ZombiesUi.Text(w, "Missing", "You need these first (on SPT Forge):\n" + string.Join("\n", inv.Missing.Select(x => "- " + x)),
                    18f, ZombiesUi.Dim, TextAlignmentOptions.Top);
                need.enableWordWrapping = true;
                need.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -160f), new Vector2(600f, 150f));
                ZButton ok = ZombiesUi.Button(w, "OK", "OK", 22f, () =>
                {
                    CloseModal(false);
                    ZombiesParty.AnswerInvite(false);
                });
                ((RectTransform)ok.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 22f), new Vector2(240f, 54f));
                return;
            }
            ZButton join = ZombiesUi.Button(w, "Join", "Join", 22f, () =>
            {
                CloseModal(false);
                ZombiesParty.AnswerInvite(true);
            });
            ((RectTransform)join.transform).Place(new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 22f), new Vector2(240f, 54f));
            ZButton no = ZombiesUi.Button(w, "Decline", "Decline", 22f, () =>
            {
                CloseModal(false);
                ZombiesParty.AnswerInvite(false);
            });
            no.ClickSound = "back";
            ((RectTransform)no.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(10f, 22f), new Vector2(240f, 54f));
        }

        // ----- The host: someone asks to join the lobby (ACCEPT / DECLINE, Esc declines) -----

        private string _requestShown;

        private void UpdateRequests()
        {
            if (!ZombiesParty.IsHost || ImguiPage)
                return;
            ZombiesParty.JoinRequest r = ZombiesParty.Requests.FirstOrDefault();
            if (r == null)
            {
                if (_modalKind == "request")
                    CloseModal(false);
                _requestShown = null;
                return;
            }
            if (_modalKind == "request" && _requestShown == r.Id || _modal != null && _modalKind != "options")
                return;
            string id = r.Id;
            RectTransform m = OpenModal("request", () => ZombiesParty.AnswerRequest(id, false), 0.65f);
            _requestShown = id;
            ZombiesUi.Sound("invite");
            RectTransform w = Window(m, "JOIN REQUEST", new Vector2(680f, 260f));
            TextMeshProUGUI text = ZombiesUi.Text(w, "Body", $"<b>{r.Name}</b> wants to join your lobby.", 24f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            text.enableWordWrapping = true;
            text.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -90f), new Vector2(600f, 60f));
            ZButton yes = ZombiesUi.Button(w, "Accept", "Accept", 22f, () =>
            {
                CloseModal(false);
                ZombiesParty.AnswerRequest(id, true);
            });
            ((RectTransform)yes.transform).Place(new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(-10f, 22f), new Vector2(240f, 54f));
            ZButton no = ZombiesUi.Button(w, "Decline", "Decline", 22f, () =>
            {
                CloseModal(false);
                ZombiesParty.AnswerRequest(id, false);
            });
            no.ClickSound = "back";
            ((RectTransform)no.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(10f, 22f), new Vector2(240f, 54f));
        }

        // ----- CHANGE MAP: the maps on the left, the hovered one's card on the right -----

        private void OpenMapWindow()
        {
            if (!ZombiesParty.IsHost)
                return;
            RectTransform m = OpenModal("maps", null, 0.65f);
            ZombiesUi.Sound("open");
            RectTransform w = Window(m, "CHANGE MAP", new Vector2(1160f, 690f));
            var card = new MapCard(w, new Vector2(700f, 540f));
            card.Root.Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-28f, 28f), new Vector2(700f, 540f));
            string current = ZombiesParty.LobbyMap;
            card.Set(current);
            List<string> maps = ZombiesParty.MapIds;
            for (int i = 0; i < maps.Count; i++)
            {
                string id = maps[i];
                ZButton b = ZombiesUi.Button(w, "Map " + id, ZombiesParty.MapName(id), 24f, () =>
                {
                    ZombiesParty.SetMap(id);
                    CloseModal(false);
                });
                b.Selected = id == current;
                b.Hovered = () => card.Set(id);
                ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(28f, -96f - i * 64f), new Vector2(370f, 56f));
            }
            if (maps.Count < 2)
            {
                TextMeshProUGUI more = ZombiesUi.Text(w, "More", "More maps show here as they're installed.", 17f, ZombiesUi.Faint, TextAlignmentOptions.TopLeft);
                more.enableWordWrapping = true;
                more.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(34f, -96f - maps.Count * 64f - 6f), new Vector2(360f, 60f));
            }
            ZButton back = ZombiesUi.Button(w, "Back", "Back", 22f, () => CloseModal(true));
            back.ClickSound = "back";
            ((RectTransform)back.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(28f, 28f), new Vector2(370f, 56f));
        }

        // ---------- A player's options (social list and lobby) ----------

        internal void PlayerOptions(Vector2 at, string id, string name, bool lobbyMember)
        {
            var items = new List<(string, Action, bool)>();
            items.Add((lobbyMember ? "Info" : "View statistics", () => ZombiesParty.ShowStatsOf(id, name), true));
            if (lobbyMember)
            {
                if (ZombiesParty.IsHost && id != ZombiesParty.MyId)
                    items.Add(("Kick player", () => ZombiesParty.Kick(id), ZombiesParty.Mine?.State == "open"));
            }
            else
            {
                ZombiesParty.PlayerInfo p = ZombiesParty.Players.FirstOrDefault(x => x.Id == id);
                if (p != null && CanInvite(p))
                    items.Add(("Invite", () => Invite(p), true));
                if (p != null && !string.IsNullOrEmpty(p.JoinParty) && ZombiesParty.Mine == null && ZombiesParty.HasFika)
                    items.Add(("Join lobby", () => ZombiesParty.JoinParty(p.JoinParty), true));
                // A private lobby: ask its host (user, 2026-11-11)
                else if (p != null && !string.IsNullOrEmpty(p.RequestParty) && ZombiesParty.Mine == null && ZombiesParty.HasFika && !ZombiesMatch.Active)
                    items.Add((p.Requested ? "Request sent" : "Request to join", () => ZombiesParty.RequestJoin(p.RequestParty), !p.Requested));
            }
            Options(at, name.ToUpperInvariant(), items);
        }

        internal static bool CanInvite(ZombiesParty.PlayerInfo p)
        {
            ZombiesParty.Party mine = ZombiesParty.Mine;
            // Players in a zombies match can be invited (it pops up in their match); not from inside a match, and not
            // someone in a normal raid
            return ZombiesParty.HasFika && !ZombiesMatch.Active && !p.InParty && !p.Invited && !(p.Status == "normal" && p.InRaid)
                   && (mine == null || mine.State == "open" && mine.Members.Count < ZombiesPartyMax);
        }

        /// <summary>INVITE: in a lobby it's sent; on the menu a lobby is made first, if the player says so.</summary>
        internal void Invite(ZombiesParty.PlayerInfo p)
        {
            // No lobby needed first: an invite from the main menu makes a party there (user, 2026-11-30)
            ZombiesParty.InvitePlayer(p.Id);
        }

        // ---------- The social list ----------

        private class SocialPanel
        {
            private readonly ZombiesFrontEnd _fe;
            private readonly RectTransform _content;
            private string _sig;

            public SocialPanel(ZombiesFrontEnd fe, RectTransform parent, Vector2 size, Vector2 topRight)
            {
                _fe = fe;
                RectTransform root = ZombiesUi.PanelWithShadow(parent, "Social");
                root.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), topRight, size);
                // SOCIAL is a button: the wide window with everyone's profile, zombies statistics and PMC gear (user, 2026-11-30)
                ZButton title = ZombiesUi.Button(root, "Title", "Social  >", 26f, () => fe.OpenSocialWindow(), true);
                ((RectTransform)title.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -10f), new Vector2(200f, 44f));
                TextMeshProUGUI fika = ZombiesUi.Text(root, "Fika", "(Powered by Fika)", 14f, ZombiesUi.Faint, TextAlignmentOptions.Right);
                fika.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-20f, -24f), new Vector2(200f, 22f));
                ZombiesUi.Line(root, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0.6f), 58f, 14f);

                // The scrolling list
                RectTransform view = ZombiesUi.Rect(root, "View").Fill(12f, 12f, 18f, 68f);
                view.gameObject.AddComponent<RectMask2D>();
                Image hit = view.gameObject.AddComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);
                _content = ZombiesUi.Rect(view, "Content");
                _content.anchorMin = new Vector2(0f, 1f);
                _content.anchorMax = new Vector2(1f, 1f);
                _content.pivot = new Vector2(0.5f, 1f);
                _content.offsetMin = _content.offsetMax = Vector2.zero;
                var layout = _content.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.spacing = 5f;
                layout.childControlHeight = true;
                layout.childControlWidth = true;
                layout.childForceExpandHeight = false;
                layout.childForceExpandWidth = true;
                layout.padding = new RectOffset(2, 2, 2, 8);
                _content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                ScrollRect scroll = view.gameObject.AddComponent<ScrollRect>();
                scroll.content = _content;
                scroll.viewport = view;
                scroll.horizontal = false;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.scrollSensitivity = 32f;
                scroll.verticalScrollbar = Bar(root);
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }

            // A slim red scrollbar down the right
            private static Scrollbar Bar(RectTransform root)
            {
                RectTransform track = ZombiesUi.Rect(root, "Scrollbar");
                track.anchorMin = new Vector2(1f, 0f);
                track.anchorMax = new Vector2(1f, 1f);
                track.pivot = new Vector2(1f, 0.5f);
                track.offsetMin = new Vector2(-12f, 14f);
                track.offsetMax = new Vector2(-7f, -70f);
                Image bg = track.gameObject.AddComponent<Image>();
                bg.color = new Color(1f, 1f, 1f, 0.06f);
                RectTransform area = ZombiesUi.Rect(track, "Area").Fill();
                Image handle = ZombiesUi.Img(area, "Handle", null, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0.85f), false, true);
                handle.rectTransform.Fill();
                Scrollbar bar = track.gameObject.AddComponent<Scrollbar>();
                bar.handleRect = handle.rectTransform;
                bar.targetGraphic = handle;
                bar.direction = Scrollbar.Direction.BottomToTop;
                return bar;
            }

            public void Refresh(bool inLobby)
            {
                List<ZombiesParty.PlayerInfo> players = ZombiesParty.Players;
                ZombiesParty.Party mine = ZombiesParty.Mine;
                // Rebuilt only when something shown has changed
                string sig = (ZombiesParty.ListsLoaded ? "L" : "-") + (mine == null ? "" : mine.State + mine.Members.Count) + "|" + string.Join(";", players.Select(p =>
                    $"{p.Id},{p.Name},{p.Status},{p.Match},{p.Count},{p.Round},{p.InParty},{p.Invited},{p.JoinParty},{p.InRaid},{p.Missing.Count},{p.PartySize},{p.RaidMap},{p.RequestParty},{p.Requested},{ZombiesParty.Sending(p.Id)},{p.Level},{p.Prestige}")) + ZombiesMatch.Active
                    + ZombiesLevel.Level + "p" + ZombiesLevel.Prestige;
                if (sig == _sig)
                    return;
                _sig = sig;
                for (int i = _content.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.Destroy(_content.GetChild(i).gameObject);
                // Your party first (you at its top), then in zombies, then other game modes, then offline (user, 2026-11-30:
                // "in lobby < in game (zombies) < online (other game modes) < offline")
                var sections = new[]
                {
                    ("PARTY", players.Where(p => p.InParty).ToList()),
                    ("IN GAME", players.Where(p => !p.InParty && (p.Status == "match" || p.Status == "zombies")).ToList()),
                    ("ONLINE", players.Where(p => !p.InParty && p.Status == "normal").ToList()),
                    ("OFFLINE", players.Where(p => !p.InParty && p.Status == "offline").ToList()),
                };
                foreach (var (header, list) in sections)
                {
                    // You in your party (on your own: the party is you); its host always at the top (user, 2026-12-02)
                    bool you = header == "PARTY";
                    Header(header, list.Count + (you ? 1 : 0));
                    string host = ZombiesParty.Mine?.Id;
                    ZombiesParty.PlayerInfo hostRow = you ? list.FirstOrDefault(p => p.Id == host) : null;
                    if (hostRow != null)
                        Row(hostRow);
                    if (you)
                        SelfRow(inLobby);
                    if (list.Count == 0 && !you)
                        Empty(ZombiesParty.ListsLoaded ? "Nobody" : "LOADING...");
                    foreach (ZombiesParty.PlayerInfo p in list)
                        if (p != hostRow)
                            Row(p);
                }
            }

            // Your own row: your name and (YOU), where you are; click it for your statistics
            private void SelfRow(bool inLobby)
            {
                string name = SPT.Reflection.Utils.ClientAppUtils.GetMainApp()?.GetClientBackEndSession()?.Profile?.Info?.Nickname ?? "You";
                RectTransform rt = ZombiesUi.Rect(_content, "Player (you)");
                rt.gameObject.AddComponent<LayoutElement>().preferredHeight = 62f;
                Image face = rt.gameObject.AddComponent<Image>();
                face.sprite = ZombiesUi.RowFace;
                face.type = Image.Type.Sliced;
                face.raycastTarget = true;
                Image tint = ZombiesUi.Img(rt, "Tint", ZombiesUi.Glass(Color.white, Color.white, new Color(1f, 1f, 1f, 0f), 4f, 0f, 0f), new Color(1f, 1f, 1f, 0f));
                tint.rectTransform.Fill();
                ZClickable click = rt.gameObject.AddComponent<ZClickable>();
                click.Tint = tint;
                click.Clicked = _ => ZombiesStatsScreen.Show();
                Image dot = ZombiesUi.Img(rt, "Dot", ZombiesUi.Dot, ZombiesUi.Ready, false);
                dot.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(18f, 18f));
                TextMeshProUGUI n = ZombiesUi.Text(rt, "Name", $"{name}  <color=#8a8680>(YOU)</color>{HostTag(ZombiesParty.MyId)}", 20f,
                    ZombiesLevel.NameColour(ZombiesLevel.Prestige) ?? ZombiesUi.Ready, TextAlignmentOptions.Left);
                ZRainbow.Set(n, ZombiesLevel.MeMax, name.Length);
                n.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                n.rectTransform.anchorMax = new Vector2(1f, 1f);
                n.rectTransform.offsetMin = new Vector2(34f, 0f);
                n.rectTransform.offsetMax = new Vector2(-110f, -4f);
                // Your prestige and level (user, 2026-11-26: the prestige icon, then the level, on the right)
                LevelBadge(rt, ZombiesLevel.Level, ZombiesLevel.Prestige, -10f, true);
                ZombiesParty.Party mine = ZombiesParty.Mine;
                string where = ZombiesMatch.Active ? "Zombies - In game"
                    : mine != null ? (ZombiesParty.Solo ? "Zombies - Solo"
                        // In the lobby only while the party is in it; on the main menu a party, or alone "In menu"
                        : mine.Lobby ? $"Zombies - In lobby - {mine.Members.Count}/4"
                        : mine.Members.Count > 1 ? $"Zombies - In party - {mine.Members.Count}/4" : "Zombies - In menu")
                    : "Zombies - In menu";
                TextMeshProUGUI w = ZombiesUi.Text(rt, "Where", where, 14f, ZombiesUi.Dim, TextAlignmentOptions.Left, false, 1f);
                w.rectTransform.anchorMin = new Vector2(0f, 0f);
                w.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                w.rectTransform.offsetMin = new Vector2(34f, 4f);
                w.rectTransform.offsetMax = new Vector2(-10f, 0f);
            }

            /// <summary>" (HOST)" after the name of a party's host, while the party has someone else in it.</summary>
            internal static string HostTag(string id)
            {
                ZombiesParty.Party mine = ZombiesParty.Mine;
                return mine != null && mine.Id == id && mine.Members.Count > 1 ? "  <color=#8a8680>(HOST)</color>" : "";
            }

            // The prestige icon and the level number, right-aligned at <paramref name="right"/> from the row's right edge
            internal static void LevelBadge(RectTransform row, int level, int prestige, float right, bool bright)
            {
                Image icon = ZombiesUi.Img(row, "Prestige", ZombiesLevel.IconSprite(prestige), new Color(1f, 1f, 1f, bright ? 1f : 0.45f), false);
                icon.preserveAspect = true;
                icon.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(right - 56f, 0f), new Vector2(38f, 38f));
                TextMeshProUGUI lv = ZombiesUi.Text(row, "Level", ZombiesLevel.LevelLabel(level, prestige), 22f, bright ? ZombiesUi.Ink : ZombiesUi.Faint, TextAlignmentOptions.Right, true);
                ZRainbow.Set(lv, bright && ZombiesLevel.IsMax(level, prestige));
                lv.enableWordWrapping = false;
                lv.overflowMode = TextOverflowModes.Overflow;
                lv.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(right, 0f), new Vector2(54f, 34f));
            }

            private void Header(string text, int count)
            {
                RectTransform rt = ZombiesUi.Rect(_content, "Header " + text);
                rt.gameObject.AddComponent<LayoutElement>().preferredHeight = 36f;
                TextMeshProUGUI t = ZombiesUi.Text(rt, "Text", text + (count > 0 ? $"  <color=#8a8680>({count})</color>" : ""), 18f, ZombiesUi.Red, TextAlignmentOptions.BottomLeft, true, 2f);
                t.rectTransform.Fill(6f, 6f, 6f, 0f);
                Image line = ZombiesUi.Img(rt, "Line", ZombiesUi.Divider, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0.4f), false);
                line.rectTransform.anchorMin = new Vector2(0f, 0f);
                line.rectTransform.anchorMax = new Vector2(1f, 0f);
                line.rectTransform.pivot = new Vector2(0.5f, 0f);
                line.rectTransform.offsetMin = new Vector2(0f, 1f);
                line.rectTransform.offsetMax = new Vector2(0f, 2.5f);
            }

            private void Empty(string text)
            {
                RectTransform rt = ZombiesUi.Rect(_content, "Empty");
                rt.gameObject.AddComponent<LayoutElement>().preferredHeight = 38f;
                TextMeshProUGUI t = ZombiesUi.Text(rt, "Text", text, 16f, ZombiesUi.Faint, TextAlignmentOptions.Left);
                t.rectTransform.Fill(10f, 0f, 6f, 0f);
            }

            // Where they are (user, 2026-11-10): "Zombies - In party - 2/4", "Zombies - In menu", "Zombies - In game -
            // Stronghold", "Zombies - In solo - Stronghold", "Normal mode - In menu", "Normal mode - In raid - Customs"
            internal static string Where(ZombiesParty.PlayerInfo p)
            {
                switch (p.Status)
                {
                    case "match":
                        return $"Zombies - {(p.Count <= 1 ? "In solo" : "In game")} - {ZombiesParty.MapName(p.Match)}{(p.Round > 0 ? $" (round {p.Round})" : "")}";
                    case "zombies":
                        // Your own party's players: "In lobby" while the party is in it (their row's tag says the same)
                        string z = p.PartySize > 0
                            ? $"Zombies - {(p.InParty && ZombiesParty.Mine?.Lobby == true ? "In lobby" : "In party")} - {p.PartySize}/{p.Max}"
                            : "Zombies - In menu";
                        return p.Missing.Count > 0 ? z + $" (missing {p.Missing.Count})" : z;
                    case "normal":
                        return !p.InRaid ? "Normal mode - In menu"
                            : string.IsNullOrEmpty(p.RaidMap) ? "Normal mode - In raid" : $"Normal mode - In raid - {ZombiesParty.MapName(p.RaidMap)}";
                    default:
                        return "Offline";
                }
            }

            private void Row(ZombiesParty.PlayerInfo p)
            {
                RectTransform rt = ZombiesUi.Rect(_content, "Player " + p.Name);
                rt.gameObject.AddComponent<LayoutElement>().preferredHeight = 62f;
                Image face = rt.gameObject.AddComponent<Image>();
                face.sprite = ZombiesUi.RowFace;
                face.type = Image.Type.Sliced;
                face.raycastTarget = true;
                Image tint = ZombiesUi.Img(rt, "Tint", ZombiesUi.Glass(Color.white, Color.white, new Color(1f, 1f, 1f, 0f), 4f, 0f, 0f), new Color(1f, 1f, 1f, 0f));
                tint.rectTransform.Fill();
                ZClickable click = rt.gameObject.AddComponent<ZClickable>();
                click.Tint = tint;
                string id = p.Id, name = p.Name;
                // Your party's players: the host can kick them from here (user, 2026-11-30)
                bool partyMember = p.InParty;
                click.Clicked = pos => _fe.PlayerOptions(pos, id, name, partyMember);

                bool online = p.Status != "offline";
                // Their name in their prestige's colour (bronze, silver, gold, red, purple)
                Color nameColour = !online ? ZombiesUi.Faint : ZombiesLevel.NameColour(p.Prestige) ?? (p.Status == "normal" ? ZombiesUi.Ink
                    : p.Missing.Count == 0 ? ZombiesUi.Ready : ZombiesUi.Gold);
                // Your party's players have no tag or button (user, 2026-12-02: no "IN PARTY"): their prestige and level sit
                // where yours do. The others' clear the tag / button on the right (user, 2026-11-30)
                bool rejoin = p.InParty && ZombiesParty.CanRejoin && ZombiesParty.Mine?.Members.Any(m => m.Id == p.Id && m.InMatch) == true;
                bool plain = p.InParty && !rejoin;
                if (p.Zombies)
                    LevelBadge(rt, p.Level, p.Prestige, plain ? -10f : -142f, online);
                Image dot = ZombiesUi.Img(rt, "Dot", ZombiesUi.Dot, online ? nameColour : new Color(0.35f, 0.35f, 0.35f), false);
                dot.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(18f, 18f));
                TextMeshProUGUI n = ZombiesUi.Text(rt, "Name", p.Name + (p.InParty ? HostTag(p.Id) : ""), 20f, nameColour, TextAlignmentOptions.Left);
                ZRainbow.Set(n, online && p.Zombies && ZombiesLevel.IsMax(p.Level, p.Prestige), (p.Name ?? "").Length);
                n.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                n.rectTransform.anchorMax = new Vector2(1f, 1f);
                n.rectTransform.offsetMin = new Vector2(34f, 0f);
                n.rectTransform.offsetMax = new Vector2(plain ? -110f : p.Zombies ? -230f : -130f, -4f);
                string where = Where(p);
                TextMeshProUGUI w = ZombiesUi.Text(rt, "Where", where, 14f, online ? ZombiesUi.Dim : ZombiesUi.Faint, TextAlignmentOptions.Left, false, 1f);
                w.rectTransform.anchorMin = new Vector2(0f, 0f);
                w.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                w.rectTransform.offsetMin = new Vector2(34f, 4f);
                // Short of the level badge (its prestige icon), with room for the tag
                w.rectTransform.offsetMax = new Vector2(plain ? -110f : p.Zombies ? -240f : -130f, 0f);

                // The action on the right. Your party's match on without you: REJOIN on the rows of those in it
                if (rejoin)
                {
                    ZButton rj = ZombiesUi.Button(rt, "Rejoin", "Rejoin", 16f, () => ZombiesParty.Rejoin());
                    ((RectTransform)rj.transform).Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(112f, 36f));
                    return;
                }
                if (plain)
                    return;
                string tag = p.Invited ? "INVITED" : ZombiesParty.Sending(p.Id) ? "SENDING" : p.Requested ? "ASKED" : null;
                if (tag != null)
                {
                    TextMeshProUGUI tg = ZombiesUi.Text(rt, "Tag", tag, 15f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 1.5f);
                    tg.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(112f, 34f));
                    return;
                }
                if (!string.IsNullOrEmpty(p.JoinParty) && ZombiesParty.Mine == null && ZombiesParty.HasFika)
                {
                    ZButton j = ZombiesUi.Button(rt, "Join", "Join", 16f, () => ZombiesParty.JoinParty(p.JoinParty));
                    ((RectTransform)j.transform).Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(112f, 36f));
                    return;
                }
                if (ZombiesMatch.Active)
                    return;
                ZButton inv = ZombiesUi.Button(rt, "Invite", "Invite", 16f, () => _fe.Invite(p));
                inv.Interactable = CanInvite(p);
                ((RectTransform)inv.transform).Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(112f, 36f));
            }
        }

        // ---------- SOCIAL, wide: everyone on the left, the one picked on the right (user, 2026-11-30: "opens a wider menu
        // scroll list so you can view peoples profiles there ... their zombies stats"; their PMC loadout was shown too, then
        // taken out the same day) ----------

        internal void OpenSocialWindow()
        {
            RectTransform m = OpenModal("social", null, 0.7f);
            ZombiesUi.Sound("open");
            var size = new Vector2(1560f, 880f);
            RectTransform w = Window(m, "SOCIAL", size);
            RectTransform view = ZombiesUi.Rect(w, "List");
            view.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, -84f), new Vector2(580f, size.y - 84f - 104f));
            view.gameObject.AddComponent<RectMask2D>();
            view.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.25f);
            RectTransform content = ZombiesUi.Rect(view, "Content");
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = content.offsetMax = Vector2.zero;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 6f;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = true;
            layout.padding = new RectOffset(8, 8, 8, 8);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ScrollRect scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.viewport = view;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 36f;
            RectTransform detail = ZombiesUi.PanelWithShadow(w, "Detail");
            detail.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(640f, -84f), new Vector2(size.x - 670f, size.y - 84f - 104f));
            w.gameObject.AddComponent<SocialWindow>().Init(this, content, detail);
            ZButton done = ZombiesUi.Button(w, "Done", "Done", 24f, () => CloseModal(true));
            done.ClickSound = "back";
            ((RectTransform)done.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(320f, 56f));
        }

        private sealed class SocialWindow : MonoBehaviour
        {
            private ZombiesFrontEnd _fe;
            private RectTransform _list, _detail;
            private string _selected, _listSig, _detailSig;
            private float _next;

            public void Init(ZombiesFrontEnd fe, RectTransform list, RectTransform detail)
            {
                _fe = fe;
                _list = list;
                _detail = detail;
                _selected = ZombiesParty.MyId;
                ZombiesParty.AskProfile(_selected);
            }

            private void Update()
            {
                if (Time.unscaledTime < _next)
                    return;
                _next = Time.unscaledTime + 0.3f;
                List<ZombiesParty.PlayerInfo> players = ZombiesParty.Players;
                string listSig = _selected + "|" + string.Join(";", players.Select(p => p.Id + p.Status + p.InParty + p.Level + p.Prestige + p.Round));
                if (listSig != _listSig)
                {
                    _listSig = listSig;
                    BuildList(players);
                }
                ZombiesParty.Profiles.TryGetValue(_selected ?? "", out ZombiesParty.StatsReply prof);
                ZombiesParty.PlayerInfo info = players.FirstOrDefault(p => p.Id == _selected);
                string detailSig = _selected + "|" + (prof == null ? "-" : (prof.Matches?.Count ?? 0).ToString())
                                   + "|" + info?.Status + info?.Round + ZombiesParty.CanRejoin + ZombiesParty.Mine?.Members.Count;
                if (detailSig != _detailSig)
                {
                    _detailSig = detailSig;
                    BuildDetail(info, prof);
                }
            }

            private static void Clear(RectTransform rt)
            {
                for (int i = rt.childCount - 1; i >= 0; i--)
                    Destroy(rt.GetChild(i).gameObject);
            }

            private void BuildList(List<ZombiesParty.PlayerInfo> players)
            {
                Clear(_list);
                var sections = new[]
                {
                    ("PARTY", players.Where(p => p.InParty).ToList()),
                    ("IN GAME", players.Where(p => !p.InParty && (p.Status == "match" || p.Status == "zombies")).ToList()),
                    ("ONLINE", players.Where(p => !p.InParty && p.Status == "normal").ToList()),
                    ("OFFLINE", players.Where(p => !p.InParty && p.Status == "offline").ToList()),
                };
                foreach (var (header, list) in sections)
                {
                    bool you = header == "PARTY";
                    TextMeshProUGUI h = ZombiesUi.Text(_list, "Header " + header, $"{header}  <color=#8a8680>({list.Count + (you ? 1 : 0)})</color>", 20f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 2f);
                    h.gameObject.AddComponent<LayoutElement>().preferredHeight = 32f;
                    string host = ZombiesParty.Mine?.Id;
                    ZombiesParty.PlayerInfo hostRow = you ? list.FirstOrDefault(p => p.Id == host) : null;
                    if (hostRow != null)
                        Entry(hostRow.Id, hostRow.Name + Small(SocialPanel.HostTag(hostRow.Id)), hostRow.Level, hostRow.Prestige, SocialPanel.Where(hostRow), hostRow.Status != "offline");
                    if (you)
                        Entry(ZombiesParty.MyId, ZombiesParty.MyName + "  <color=#8a8680><size=70%>(YOU)</size></color>" + Small(SocialPanel.HostTag(ZombiesParty.MyId)),
                            ZombiesLevel.Level, ZombiesLevel.Prestige, "You", true);
                    foreach (ZombiesParty.PlayerInfo p in list)
                        if (p != hostRow)
                            Entry(p.Id, p.Name + (you ? Small(SocialPanel.HostTag(p.Id)) : ""), p.Level, p.Prestige, SocialPanel.Where(p), p.Status != "offline");
                }
            }

            private static string Small(string tag) => string.IsNullOrEmpty(tag) ? "" : tag.Replace("<color=", "<size=70%><color=").Replace("</color>", "</color></size>");

            private void Entry(string id, string name, int level, int prestige, string where, bool online)
            {
                bool picked = id == _selected;
                ZButton b = ZombiesUi.Button(_list, "Player " + id, "", 20f, () =>
                {
                    _selected = id;
                    _listSig = null;
                    ZombiesParty.AskProfile(id);
                });
                b.Selected = picked;
                b.gameObject.AddComponent<LayoutElement>().preferredHeight = 64f;
                Color colour = !online ? ZombiesUi.Faint : ZombiesLevel.NameColour(prestige) ?? ZombiesUi.Ink;
                TextMeshProUGUI n = ZombiesUi.Text(b.transform, "Name", name, 21f, colour, TextAlignmentOptions.Left);
                ZRainbow.Set(n, online && ZombiesLevel.IsMax(level, prestige), ZRainbow.UpToTag(name));
                n.raycastTarget = false;
                n.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -6f), new Vector2(420f, 30f));
                TextMeshProUGUI wh = ZombiesUi.Text(b.transform, "Where", where, 15f, online ? ZombiesUi.Dim : ZombiesUi.Faint, TextAlignmentOptions.Left, false, 1f);
                wh.raycastTarget = false;
                wh.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(18f, 6f), new Vector2(420f, 24f));
                SocialPanel.LevelBadge((RectTransform)b.transform, level, prestige, -16f, online);
            }

            private void BuildDetail(ZombiesParty.PlayerInfo info, ZombiesParty.StatsReply prof)
            {
                Clear(_detail);
                bool me = _selected == ZombiesParty.MyId;
                string name = me ? ZombiesParty.MyName : info?.Name ?? prof?.Name ?? "Player";
                int level = me ? ZombiesLevel.Level : info?.Level ?? 1, prestige = me ? ZombiesLevel.Prestige : info?.Prestige ?? 0;
                float width = _detail.rect.width > 10f ? _detail.rect.width : 860f;
                float y = -22f;
                TextMeshProUGUI title = ZombiesUi.Text(_detail, "Name", name.ToUpperInvariant(), 38f, ZombiesLevel.NameColour(prestige) ?? ZombiesUi.Ink, TextAlignmentOptions.Left, true, 3f);
                ZRainbow.Set(title, ZombiesLevel.IsMax(level, prestige));
                title.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, y), new Vector2(width - 60f, 48f));
                y -= 50f;
                string where = me ? (ZombiesMatch.Active ? "In a match" : "At the zombies menu") : info != null ? SocialPanel.Where(info) : "";
                Line($"LEVEL {ZombiesLevel.LevelLabel(level, prestige)}" + (prestige > 0 ? $"   PRESTIGE {prestige}" : "") + (string.IsNullOrEmpty(where) ? "" : "   ·   " + where), 20f, ZombiesUi.Dim);
                y -= 14f;

                // Zombies statistics, from their matches
                Header("ZOMBIES");
                List<ZombiesHistory.Match> matches = me ? ZombiesHistory.All.ToList() : prof?.Matches;
                if (matches == null)
                    Line(prof == null ? "LOADING..." : "No zombies matches shared yet.", 20f, ZombiesUi.Faint);
                else if (matches.Count == 0)
                    Line("No zombies matches yet.", 20f, ZombiesUi.Faint);
                else
                {
                    Pair("Matches", matches.Count.ToString("N0"), "Best round", matches.Max(x => x.Rounds).ToString("N0"));
                    Pair("Kills", matches.Sum(x => x.Kills).ToString("N0"), "Headshots", matches.Sum(x => x.Headshots).ToString("N0"));
                    Pair("Downs", matches.Sum(x => x.Downs).ToString("N0"), "Revives", matches.Sum(x => x.Revives).ToString("N0"));
                    Pair("Best score", matches.Max(x => x.Score).ToString("N0"), "Knife kills", matches.Sum(x => x.KnifeKills).ToString("N0"));
                }
                y -= 14f;

                // What can be done with them
                float bx = 30f;
                ZButton full = ZombiesUi.Button(_detail, "FullStats", "Full statistics", 20f, () =>
                {
                    _fe.CloseModal(false);
                    ZombiesParty.ShowStatsOf(_selected, name);
                });
                ((RectTransform)full.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(bx, 22f), new Vector2(260f, 52f));
                bx += 276f;
                if (!me && info != null)
                {
                    bool inMyMatch = ZombiesParty.CanRejoin && ZombiesParty.Mine?.Members.Any(x => x.Id == info.Id && x.InMatch) == true;
                    (string label, Action act, bool on) action =
                        inMyMatch ? ("Rejoin", (Action)(() => ZombiesParty.Rejoin()), true)
                        : !string.IsNullOrEmpty(info.JoinParty) && ZombiesParty.Mine == null && ZombiesParty.HasFika ? ("Join", () => ZombiesParty.JoinParty(info.JoinParty), true)
                        : info.InParty ? ("In your party", null, false)
                        : ("Invite", () => _fe.Invite(info), CanInvite(info) && !ZombiesMatch.Active);
                    ZButton act = ZombiesUi.Button(_detail, "Act", action.label, 20f, () => action.act?.Invoke());
                    act.Interactable = action.on;
                    ((RectTransform)act.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(bx, 22f), new Vector2(260f, 52f));
                }

                void Header(string text)
                {
                    TextMeshProUGUI h = ZombiesUi.Text(_detail, "H " + text, text, 22f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 2f);
                    h.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, y), new Vector2(width - 60f, 30f));
                    y -= 32f;
                    Image line = ZombiesUi.Img(_detail, "HL " + text, ZombiesUi.Divider, new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, 0.5f), false);
                    line.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, y), new Vector2(width - 60f, 1.5f));
                    y -= 8f;
                }

                void Line(string text, float sizePx, Color colour)
                {
                    TextMeshProUGUI t = ZombiesUi.Text(_detail, "L", text, sizePx, colour, TextAlignmentOptions.Left);
                    t.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, y), new Vector2(width - 60f, sizePx + 10f));
                    y -= sizePx + 10f;
                }

                // Two label / value pairs on a row (or one, the second null)
                void Pair(string a, string av, string b, string bv)
                {
                    float half = (width - 60f) / 2f;
                    string dim = ColorUtility.ToHtmlStringRGB(ZombiesUi.Dim);
                    TextMeshProUGUI t1 = ZombiesUi.Text(_detail, "P", $"<color=#{dim}>{a}</color>   {av}", 20f, ZombiesUi.Ink, TextAlignmentOptions.Left);
                    t1.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, y), new Vector2(b == null ? width - 60f : half, 30f));
                    if (b != null)
                    {
                        TextMeshProUGUI t2 = ZombiesUi.Text(_detail, "P", $"<color=#{dim}>{b}</color>   {bv}", 20f, ZombiesUi.Ink, TextAlignmentOptions.Left);
                        t2.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f + half, y), new Vector2(half, 30f));
                    }
                    y -= 32f;
                }
            }

        }

        // ---------- A lobby player's row ----------

        private class MemberRow
        {
            private readonly RectTransform _root;
            private readonly Image _dot, _tint;
            private readonly TextMeshProUGUI _slot, _name, _status;
            private readonly ZClickable _click;
            private string _id, _nameText;
            private string _shown;

            public MemberRow(ZombiesFrontEnd fe, RectTransform parent, int i)
            {
                _root = ZombiesUi.Rect(parent, "Row " + i);
                _root.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -22f - i * 84f), new Vector2(600f, 74f));
                Image face = _root.gameObject.AddComponent<Image>();
                face.sprite = ZombiesUi.RowFace;
                face.type = Image.Type.Sliced;
                face.raycastTarget = true;
                _tint = ZombiesUi.Img(_root, "Tint", ZombiesUi.Glass(Color.white, Color.white, new Color(1f, 1f, 1f, 0f), 4f, 0f, 0f), new Color(1f, 1f, 1f, 0f));
                _tint.rectTransform.Fill();
                _click = _root.gameObject.AddComponent<ZClickable>();
                _click.Tint = _tint;
                _click.Clicked = pos =>
                {
                    if (_id != null)
                        fe.PlayerOptions(pos, _id, _nameText, true);
                };
                _dot = ZombiesUi.Img(_root, "Dot", ZombiesUi.Dot, ZombiesUi.NotReady, false);
                _dot.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(16f, 0f), new Vector2(26f, 26f));
                _slot = ZombiesUi.Text(_root, "Slot", $"PLAYER {i + 1}", 15f, ZombiesUi.Faint, TextAlignmentOptions.Left, true, 2f);
                _slot.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(56f, -8f), new Vector2(200f, 20f));
                _name = ZombiesUi.Text(_root, "Name", "", 26f, ZombiesUi.Ink, TextAlignmentOptions.Left);
                _name.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(56f, 8f), new Vector2(360f, 40f));
                _status = ZombiesUi.Text(_root, "Status", "", 22f, ZombiesUi.NotReady, TextAlignmentOptions.Right, true, 2f);
                _status.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-18f, 0f), new Vector2(200f, 40f));
            }

            public void Set(ZombiesParty.Member m, ZombiesParty.Party p, int i)
            {
                string me = ZombiesParty.MyId;
                bool host = m != null && m.Id == p.Id;
                bool ready = host || m != null && m.Ready;
                bool playing = p.State == "playing";
                string shown = m == null ? "empty" : $"{m.Id}|{m.Name}|{ready}|{host}|{m.Id == me}|{playing}|{m.InMatch}";
                if (shown == _shown)
                    return;
                _shown = shown;
                _id = m?.Id;
                _nameText = m?.Name;
                if (m == null)
                {
                    _name.text = "Open slot";
                    _name.color = ZombiesUi.Faint;
                    _status.text = "";
                    _dot.color = new Color(0.3f, 0.3f, 0.3f, 0.6f);
                    _root.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.5f);
                    return;
                }
                _root.GetComponent<Image>().color = Color.white;
                Color colour = i < ScoresHud.PlayerColours.Length ? ScoresHud.PlayerColours[i] : ZombiesUi.Ink;
                _name.text = m.Name + (m.Id == me ? " <color=#8a8680><size=70%>(YOU)</size></color>" : "");
                _name.color = colour;
                // The party's match on: who's in it
                if (playing)
                {
                    _status.text = (host ? "HOST  " : "") + (m.InMatch ? "IN MATCH" : "NOT IN MATCH");
                    _status.color = m.InMatch ? ZombiesUi.Ready : ZombiesUi.Faint;
                    _dot.color = m.InMatch ? ZombiesUi.Ready : new Color(0.4f, 0.4f, 0.4f);
                    return;
                }
                _status.text = host ? "HOST" : ready ? "READY" : "NOT READY";
                _status.color = host ? ZombiesUi.Gold : ready ? ZombiesUi.Ready : ZombiesUi.NotReady;
                _dot.color = ready ? ZombiesUi.Ready : ZombiesUi.NotReady;
            }
        }

        // ----- WONDER WEAPONS: tick up to two special ones (the Ray Gun is always in), or ANY NUMBER for 30% less Dr. K points (user, 2026-11-16: never mistaken for the match points) -----

        // Each wonder weapon's look on its card (user, 2026-11-28: "make the wonder weapons select menu cooler show the actual
        // guns and stuff toggle selects"): its mod's own inventory pictures (plain, and Pack-a-Punched on hover), its
        // upgrade's name, a line on what it does
        private static readonly Dictionary<string, (string folder, string plain, string pap, string papName, string blurb)> WonderLooks =
            new Dictionary<string, (string, string, string, string, string)>
            {
                ["raygun"] = ("Raygun", "raygun.png", "raygun_pap.png", "Porter's X2 Ray Gun", "Always in the box."),
                ["thundergun"] = ("Thundergun", "thundergun.png", "zeus_cannon.png", "Zeus Cannon", "Blows every zombie in front of you away."),
                ["raygunmk2"] = ("RaygunMk2", "raygunmk2.png", "raygunmk2_pap.png", "Porter's Mark II Ray Gun", "Bursts of ray bolts."),
                ["wunderwaffe"] = ("Wunderwaffe", "wunderwaffe.png", "wunderwaffe_pap.png", "The Wunderwaffe DG-3 JZ", "Lightning that chains through a crowd."),
            };

        private static readonly Dictionary<string, Texture2D> WonderPics = new Dictionary<string, Texture2D>();

        private static Texture2D WonderPic(string folder, string file)
        {
            string key = folder + "/" + file;
            if (WonderPics.TryGetValue(key, out Texture2D t))
                return t;
            t = null;
            try
            {
                string path = System.IO.Path.Combine(BepInEx.Paths.PluginPath, folder, "icons", file);
                if (System.IO.File.Exists(path))
                {
                    t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "kz_wonder_" + file, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
                    t.LoadImage(System.IO.File.ReadAllBytes(path));
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Wonder weapons: {key} picture not loaded ({e.Message})");
            }
            WonderPics[key] = t;
            return t;
        }

        /// <summary>What a match with these costs, in red: "  CHEAT MODE: ..." or "  ANY NUMBER: ..."; nothing without either.</summary>
        private static string CutWords(bool any, bool cheat) =>
            !any && !cheat ? "" : $"  <color=#{ColorUtility.ToHtmlStringRGB(ZombiesUi.NotReady)}>"
                + (cheat ? $"CHEAT MODE: {ZombiesBoxPicks.CheatCut * 100f:0}% LESS DR. K POINTS" : $"ANY NUMBER: {ZombiesWonder.AnyNumberCut * 100f:0}% LESS DR. K POINTS") + "</color>";

        // The page the WEAPONS window was last on
        private static int _weaponsTab;

        /// <summary>
        /// WEAPONS (user, 2026-12-14: "change out the wonder weapons tab for Weapons - in there we need a tab for selected wonder
        /// weapons and one for detected modded guns excluding wonder weapons ... let players also in there choose their box
        /// weapons"): three pages, and CHEAT MODE under them all.
        /// </summary>
        private void OpenWeaponsWindow()
        {
            if (ZombiesParty.Mine != null && !ZombiesParty.IsHost)
                return;
            RectTransform m = OpenModal("wonder", null, 0.65f);
            ZombiesUi.Sound("open");
            const float viewH = 384f, top = 188f;
            const float width = 1350f;
            RectTransform w = Window(m, "WEAPONS", new Vector2(width, top + viewH + 190f));
            var tabs = new ZButton[3];
            TextMeshProUGUI head = ZombiesUi.Text(w, "Head", "", 21f, ZombiesUi.Dim, TextAlignmentOptions.Center);
            head.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -148f), new Vector2(width - 60f, 32f));
            RectTransform page = null;
            ZButton cheat = null;
            void Show(int tab)
            {
                _weaponsTab = tab;
                for (int i = 0; i < tabs.Length; i++)
                    tabs[i].Selected = i == tab;
                if (page != null)
                    Destroy(page.gameObject);
                page = ZombiesUi.Rect(w, "Page");
                page.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -top), new Vector2(width, viewH + 74f));
                if (tab == 0)
                    WonderPage(page, width, viewH, head);
                else
                    GunsPage(page, width, viewH, head, tab == 1);
            }
            string[] names = { "Wonder weapons", "Modded guns", "Box weapons" };
            for (int i = 0; i < names.Length; i++)
            {
                int n = i;
                tabs[i] = ZombiesUi.Button(w, "Tab " + names[i], names[i], 22f, () => Show(n));
                tabs[i].ClickSound = "toggle";
                ((RectTransform)tabs[i].transform).Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2((i - 1) * 400f, -84f), new Vector2(384f, 52f));
            }
            void CheatLabel()
            {
                cheat.Selected = ZombiesBoxPicks.MyCheat;
                cheat.SetLabel(ZombiesBoxPicks.MyCheat ? $"Cheat mode: ON  (no challenges, {ZombiesBoxPicks.CheatCut * 100f:0}% less Dr. K points)" : "Cheat mode: OFF");
            }
            cheat = ZombiesUi.Button(w, "Cheat mode", "", 22f, () =>
            {
                ZombiesBoxPicks.SetCheat(!ZombiesBoxPicks.MyCheat);
                if (ZombiesBoxPicks.MyCheat)
                    ZombiesParty.Toast($"Cheat mode: as few box weapons as you like. No challenge or weapon mastery progress, and everyone gets {ZombiesBoxPicks.CheatCut * 100f:0}% less Dr. K points.");
                CheatLabel();
                Show(_weaponsTab);
            });
            cheat.ClickSound = "toggle";
            ((RectTransform)cheat.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(34f, 24f), new Vector2(760f, 56f));
            ZButton done = ZombiesUi.Button(w, "Done", "Done", 24f, () => CloseModal(true));
            done.ClickSound = "back";
            ((RectTransform)done.transform).Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-34f, 24f), new Vector2(320f, 56f));
            CheatLabel();
            Show(Mathf.Clamp(_weaponsTab, 0, 2));
        }

        // The box that scrolls, with a grid of cards in it
        private static RectTransform CardGrid(RectTransform page, float width, float viewH, Vector2 cell, float gap, int perRow, out RectTransform view)
        {
            view = ZombiesUi.Rect(page, "Guns");
            view.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(width - 50f, viewH));
            view.gameObject.AddComponent<RectMask2D>();
            view.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            RectTransform grid = ZombiesUi.Rect(view, "Grid");
            grid.anchorMin = new Vector2(0f, 1f);
            grid.anchorMax = new Vector2(1f, 1f);
            grid.pivot = new Vector2(0.5f, 1f);
            grid.offsetMin = grid.offsetMax = Vector2.zero;
            var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
            layout.cellSize = cell;
            layout.spacing = new Vector2(gap, gap);
            layout.padding = new RectOffset(4, 4, 8, 8);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            layout.constraintCount = perRow;
            grid.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ScrollRect scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = grid;
            scroll.viewport = view;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 40f;
            return grid;
        }

        // ----- MODDED GUNS and BOX WEAPONS: a card a gun, click to put it in the box or take it out -----

        private void GunsPage(RectTransform page, float width, float viewH, TextMeshProUGUI head, bool modded)
        {
            List<BoxGuns.Gun> guns = modded ? ZombiesBoxPicks.Modded : ZombiesBoxPicks.Base;
            const float cw = 236f, ch = 172f;
            RectTransform grid = CardGrid(page, width, viewH, new Vector2(cw, ch), 18f, 5, out RectTransform view);
            var rows = new List<(BoxGuns.Gun gun, ZButton b, Image pic, TextMeshProUGUI state, Image tick)>();
            void Refresh()
            {
                int on = 0;
                foreach (var (gun, b, pic, state, tick) in rows)
                {
                    bool ticked = ZombiesBoxPicks.IsOn(gun);
                    if (ticked)
                        on++;
                    b.Selected = ticked;
                    tick.enabled = ticked;
                    state.text = ticked ? "IN THE BOX" : "CLICK TO ADD";
                    state.color = ticked ? ZombiesUi.Ready : ZombiesUi.Dim;
                    pic.color = ticked ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.9f);
                }
                int all = ZombiesBoxPicks.OnCount;
                string least = ZombiesBoxPicks.MyCheat ? "" : $" At least {ZombiesBoxPicks.MinGuns} stay in.";
                head.text = modded
                    ? guns.Count == 0 ? "No guns from other mods found." : $"Guns other mods add: {on} of {guns.Count} in the box. {all} weapons in all.{least}"
                    : $"{on} of {guns.Count} of the mode's own guns in the box. {all} weapons in all.{least}";
            }
            foreach (BoxGuns.Gun g in guns)
            {
                BoxGuns.Gun gun = g;
                ZButton b = ZombiesUi.Button(grid, "Gun " + gun.Id, "", 20f, () =>
                {
                    ZombiesUi.Sound(ZombiesBoxPicks.Toggle(gun) ? "toggle" : "denied");
                    Refresh();
                });
                b.ClickSound = null;
                Image pic = ZombiesUi.Img(b.transform, "Picture", null, Color.white, false);
                pic.raycastTarget = false;
                pic.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -10f), new Vector2(cw - 24f, 92f));
                b.gameObject.AddComponent<ZombiesGunCard>().Init(gun, view, pic);
                TextMeshProUGUI title = ZombiesUi.Text(b.transform, "Name", gun.Name.ToUpperInvariant(), 20f, ZombiesUi.Ink, TextAlignmentOptions.Center, true, 1f);
                title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -106f), new Vector2(cw - 16f, 28f));
                TextMeshProUGUI state = ZombiesUi.Text(b.transform, "State", "", 16f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 1f);
                state.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(cw - 16f, 24f));
                Image tick = ZombiesUi.Img(b.transform, "Tick", ZombiesUi.Dot, ZombiesUi.Ready, false);
                tick.raycastTarget = false;
                tick.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-10f, -10f), new Vector2(15f, 15f));
                rows.Add((gun, b, pic, state, tick));
            }
            if (guns.Count > 0)
                for (int i = 0; i < 2; i++)
                {
                    bool on = i == 0;
                    ZButton b = ZombiesUi.Button(page, on ? "All on" : "All off", on ? "All on" : "All off", 20f, () =>
                    {
                        ZombiesBoxPicks.SetAll(guns, on);
                        Refresh();
                    });
                    b.ClickSound = "toggle";
                    ((RectTransform)b.transform).Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(on ? -135f : 135f, -viewH - 14f), new Vector2(250f, 50f));
                }
            Refresh();
        }

        private void WonderPage(RectTransform w, float width, float viewH, TextMeshProUGUI head)
        {
            List<ZombiesWonder.Special> specials = ZombiesWonder.Installed;
            head.text = $"The Ray Gun is always in the box. Pick up to {ZombiesWonder.MaxPicks} more.";
            // A card a gun, the Ray Gun's first (always in), four to a row in a box that scrolls when there are more (user,
            // 2026-11-30: "this menu could be larger ... with more wonderweapons ... a scroll wheel if needed")
            const float cw = 300f, ch = 360f;
            RectTransform grid = CardGrid(w, width, viewH, new Vector2(cw, ch), 20f, 4, out _);
            var rows = new List<(ZombiesWonder.Special s, ZButton b, RawImage pic, TextMeshProUGUI state, Image tick)>();
            ZButton any = null;
            void Refresh()
            {
                List<string> picks = ZombiesWonder.MyPicks;
                bool on = ZombiesWonder.MyAny;
                bool full = !on && picks.Count >= ZombiesWonder.MaxPicks;
                foreach (var (s, b, pic, state, tick) in rows)
                {
                    bool ticked = on || picks.Contains(s.Key);
                    b.Selected = ticked;
                    state.text = ticked ? "IN THE BOX" : full ? "PICKS FULL" : "CLICK TO ADD";
                    state.color = ticked ? ZombiesUi.Ready : full ? ZombiesUi.Faint : ZombiesUi.Dim;
                    tick.enabled = ticked;
                    pic.color = ticked ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.9f);
                }
                any.Selected = on;
                any.SetLabel(on ? $"Any number: ON  ({ZombiesWonder.AnyNumberCut * 100f:0}% less Dr. K points)" : "Any number: OFF");
            }
            // One card: the button behind (its face lights red when picked), the gun's picture, name, state and a line about it
            // (no Pack-a-Punched look or name on hover any more: user, 2026-11-30 "no need to show the pap versions")
            (ZButton b, RawImage pic, TextMeshProUGUI state, Image tick) Card(string key, string name, int i, Action click)
            {
                WonderLooks.TryGetValue(key, out var look);
                ZButton b = ZombiesUi.Button(grid, "Wonder " + key, "", 22f, click);
                b.ClickSound = null;
                const float picH = 190f;
                RectTransform picRt = ZombiesUi.Rect(b.transform, "Picture");
                picRt.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -16f), new Vector2(cw - 32f, picH));
                RawImage pic = picRt.gameObject.AddComponent<RawImage>();
                pic.raycastTarget = false;
                Texture2D plain = look.folder != null ? WonderPic(look.folder, look.plain) : null;
                pic.texture = plain;
                pic.enabled = plain != null;
                if (plain != null)
                {
                    // The picture fitted inside the space, its own proportions kept
                    float aspect = plain.width / (float)Mathf.Max(1, plain.height);
                    float pw = cw - 32f, ph = picH;
                    if (pw / ph > aspect)
                        pw = ph * aspect;
                    else
                        ph = pw / aspect;
                    picRt.sizeDelta = new Vector2(pw, ph);
                    picRt.anchoredPosition = new Vector2(0f, -16f - (picH - ph) / 2f);
                }
                TextMeshProUGUI title = ZombiesUi.Text(b.transform, "Name", name.ToUpperInvariant(), 26f, ZombiesUi.Ink, TextAlignmentOptions.Center, true, 1f);
                title.raycastTarget = false;
                title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -216f), new Vector2(cw - 20f, 34f));
                TextMeshProUGUI blurb = ZombiesUi.Text(b.transform, "Blurb", look.blurb ?? "", 17f, ZombiesUi.Dim, TextAlignmentOptions.Center);
                blurb.enableWordWrapping = true;
                blurb.raycastTarget = false;
                blurb.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -254f), new Vector2(cw - 28f, 52f));
                TextMeshProUGUI state = ZombiesUi.Text(b.transform, "State", "", 19f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 1f);
                state.raycastTarget = false;
                state.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 16f), new Vector2(cw - 20f, 28f));
                // A green dot in the corner when it's in
                Image tick = ZombiesUi.Img(b.transform, "Tick", ZombiesUi.Dot, ZombiesUi.Ready, false);
                tick.raycastTarget = false;
                tick.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -14f), new Vector2(18f, 18f));
                return (b, pic, state, tick);
            }
            // The Ray Gun: always in, nothing to pick
            var ray = Card("raygun", "Ray Gun", 0, () => ZombiesUi.Sound("denied"));
            ray.b.Selected = true;
            ray.state.text = "ALWAYS IN";
            ray.state.color = ZombiesUi.Gold;
            ray.tick.color = ZombiesUi.Gold;
            for (int i = 0; i < specials.Count; i++)
            {
                ZombiesWonder.Special s = specials[i];
                var c = Card(s.Key, s.Name, i + 1, () =>
                {
                    // With ANY NUMBER on, every one is in: nothing to tick
                    if (ZombiesWonder.MyAny)
                    {
                        ZombiesUi.Sound("denied");
                        return;
                    }
                    ZombiesUi.Sound(ZombiesWonder.Toggle(s.Key) ? "toggle" : "denied");
                    Refresh();
                });
                rows.Add((s, c.b, c.pic, c.state, c.tick));
            }
            any = ZombiesUi.Button(w, "Wonder any", "Any number", 22f, () =>
            {
                ZombiesWonder.SetAny(!ZombiesWonder.MyAny);
                if (ZombiesWonder.MyAny)
                    ZombiesParty.Toast($"Every wonder weapon in the box: everyone gets {ZombiesWonder.AnyNumberCut * 100f:0}% less Dr. K points this match.");
                Refresh();
            });
            any.ClickSound = "toggle";
            ((RectTransform)any.transform).Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -viewH - 14f), new Vector2(620f, 50f));
            if (specials.Count == 0)
            {
                TextMeshProUGUI none = ZombiesUi.Text(w, "None", "No other wonder weapon mods are installed.", 20f, ZombiesUi.Faint, TextAlignmentOptions.Center);
                none.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -viewH - 14f), new Vector2(660f, 30f));
                any.gameObject.SetActive(false);
            }
            Refresh();
        }

        // ----- DR. K'S LAB (user, 2026-11-26): where Dr. K points will be spent. For now the balance and what's coming -----

        private void OpenLabWindow()
        {
            RectTransform m = OpenModal("lab", null, 0.75f);
            ZombiesUi.Sound("open");
            ZombiesXp.RefreshBalance(0f);
            RectTransform w = Window(m, "DR. K'S LAB", new Vector2(980f, 640f));
            TextMeshProUGUI name = ZombiesUi.Text(w, "PointsName", "YOUR DR. K POINTS", 22f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 2f);
            name.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -96f), new Vector2(900f, 30f));
            TextMeshProUGUI value = ZombiesUi.Text(w, "Points", ZombiesXp.Balance.HasValue ? ZombiesXp.Balance.Value.ToString("N0") : "-", 64f, ZombiesUi.Gold, TextAlignmentOptions.Center, true, 3f);
            value.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -128f), new Vector2(900f, 80f));
            TextMeshProUGUI banked = ZombiesUi.Text(w, "Banked", "", 20f, ZombiesUi.Faint, TextAlignmentOptions.Center);
            banked.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -210f), new Vector2(900f, 28f));
            ZombiesUi.Line(w, new Color(1f, 1f, 1f, 0.14f), 250f, 60f);
            TextMeshProUGUI soon = ZombiesUi.Text(w, "Soon",
                "Dr. K is still setting up his lab.\nEarn Dr. K points in every zombies match: rounds, kills, headshots, revives and escaping by the exfil all add up. Going down costs you.",
                22f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            soon.enableWordWrapping = true;
            soon.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -280f), new Vector2(860f, 200f));
            // The numbers fill in once the server answers
            w.gameObject.AddComponent<LabNumbers>().Init(value, banked);
            ZButton done = ZombiesUi.Button(w, "Done", "Back", 24f, () => CloseModal(true));
            done.ClickSound = "back";
            ((RectTransform)done.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 26f), new Vector2(300f, 56f));
        }

        private class LabNumbers : MonoBehaviour
        {
            private TextMeshProUGUI _value, _banked;
            private string _shown;

            public void Init(TextMeshProUGUI value, TextMeshProUGUI banked)
            {
                _value = value;
                _banked = banked;
            }

            private void Update()
            {
                string v = ZombiesXp.Balance.HasValue ? ZombiesXp.Balance.Value.ToString("N0") : "-";
                if (v == _shown || _value == null)
                    return;
                _shown = v;
                _value.text = v;
                _banked.text = ZombiesXp.Balance.HasValue ? $"from {ZombiesXp.BankedMatches:N0} match{(ZombiesXp.BankedMatches == 1 ? "" : "es")}" : "the server hasn't answered yet";
            }
        }

        // ---------- The weapons panel: which wonder weapons this match's box holds, and how many others ----------

        private class WonderPanel
        {
            public readonly RectTransform Root;
            private readonly TextMeshProUGUI _list, _note;
            private readonly ZButton _change;
            private string _shown;

            public WonderPanel(RectTransform parent, Vector2 size, Action change)
            {
                Root = ZombiesUi.PanelWithShadow(parent, "WonderWeapons");
                Root.sizeDelta = size;
                TextMeshProUGUI title = ZombiesUi.Text(Root, "Title", "WEAPONS", 20f, ZombiesUi.Gold, TextAlignmentOptions.Left, true, 2f);
                title.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(26f, -12f), new Vector2(size.x - 220f, 30f));
                _list = ZombiesUi.Text(Root, "List", "", 23f, ZombiesUi.Ink, TextAlignmentOptions.TopLeft);
                _list.enableWordWrapping = true;
                _list.enableAutoSizing = true;
                _list.fontSizeMin = 16f;
                _list.fontSizeMax = 23f;
                _list.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(26f, -46f), new Vector2(size.x - 220f, 56f));
                _note = ZombiesUi.Text(Root, "Note", "", 16f, ZombiesUi.Faint, TextAlignmentOptions.BottomLeft);
                _note.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(26f, 10f), new Vector2(size.x - 220f, 24f));
                if (change != null)
                {
                    _change = ZombiesUi.Button(Root, "Change", "Change", 22f, change);
                    ((RectTransform)_change.transform).Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-22f, 0f), new Vector2(170f, 54f));
                }
            }

            public void Set(List<string> picks, bool any, bool canChange)
            {
                bool others = ZombiesWonder.Installed.Count > 0, cheat = ZombiesBoxPicks.ShownCheat;
                _change?.gameObject.SetActive(canChange);
                string box = ZombiesBoxPicks.Describe();
                string key = string.Join(",", picks) + any + canChange + others + cheat + box;
                if (key == _shown)
                    return;
                _shown = key;
                _list.text = ZombiesWonder.Describe(picks, any).Replace(", ", "  ·  ") + "\n" + box;
                _note.text = cheat
                    ? $"<color=#{ColorUtility.ToHtmlStringRGB(ZombiesUi.NotReady)}>CHEAT MODE: NO CHALLENGES, {ZombiesBoxPicks.CheatCut * 100f:0}% LESS DR. K POINTS FOR EVERYONE</color>"
                    : any
                    ? $"<color=#{ColorUtility.ToHtmlStringRGB(ZombiesUi.NotReady)}>ANY NUMBER: {ZombiesWonder.AnyNumberCut * 100f:0}% LESS DR. K POINTS FOR EVERYONE</color>"
                    : others ? (canChange ? $"The Ray Gun is always in. Pick up to {ZombiesWonder.MaxPicks} more."
                        : ZombiesParty.Mine != null && !ZombiesParty.Solo ? "Chosen by the host. One of each per team (Ray Gun: one each)."
                        : "In this match's box.")
                    : "Install more wonder weapon mods to pick from them.";
            }
        }

        // ---------- A map's card (as on EFT's map screen: picture, name, description, the three facts) ----------

        private class MapCard
        {
            public readonly RectTransform Root;
            private readonly Image _picture;
            private readonly AspectRatioFitter _fit;
            private readonly TextMeshProUGUI _name, _desc, _time, _kind, _players;
            private string _shown;

            public MapCard(RectTransform parent, Vector2 size)
            {
                Root = ZombiesUi.PanelWithShadow(parent, "MapCard");
                Root.sizeDelta = size;
                float picH = size.y * 0.56f;
                RectTransform frame = ZombiesUi.Rect(Root, "Picture");
                frame.anchorMin = new Vector2(0f, 1f);
                frame.anchorMax = new Vector2(1f, 1f);
                frame.pivot = new Vector2(0.5f, 1f);
                frame.offsetMin = new Vector2(10f, -picH - 10f);
                frame.offsetMax = new Vector2(-10f, -10f);
                frame.gameObject.AddComponent<RectMask2D>();
                _picture = ZombiesUi.Img(frame, "Image", null, Color.white, false);
                RectTransform pr = _picture.rectTransform;
                pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0.5f);
                pr.pivot = new Vector2(0.5f, 0.5f);
                _fit = _picture.gameObject.AddComponent<AspectRatioFitter>();
                _fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                _fit.aspectRatio = 16f / 9f;
                Image fade = ZombiesUi.Img(frame, "Fade", ZombiesUi.FadeUp, new Color(0.035f, 0.03f, 0.028f, 0.95f), false);
                fade.rectTransform.anchorMin = new Vector2(0f, 0f);
                fade.rectTransform.anchorMax = new Vector2(1f, 0f);
                fade.rectTransform.pivot = new Vector2(0.5f, 0f);
                fade.rectTransform.offsetMin = Vector2.zero;
                fade.rectTransform.offsetMax = new Vector2(0f, picH * 0.45f);

                _name = ZombiesUi.Text(Root, "Name", "", 46f, ZombiesUi.Ink, TextAlignmentOptions.BottomLeft);
                _name.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(30f, -picH - 6f), new Vector2(size.x - 60f, 60f));
                _desc = ZombiesUi.Text(Root, "Description", "", 19f, ZombiesUi.Dim, TextAlignmentOptions.TopLeft);
                _desc.enableWordWrapping = true;
                _desc.enableAutoSizing = true;
                _desc.fontSizeMin = 14f;
                _desc.fontSizeMax = 19f;
                _desc.overflowMode = TextOverflowModes.Truncate;
                _desc.rectTransform.anchorMin = new Vector2(0f, 0f);
                _desc.rectTransform.anchorMax = new Vector2(1f, 1f);
                _desc.rectTransform.offsetMin = new Vector2(30f, 66f);
                _desc.rectTransform.offsetMax = new Vector2(-30f, -picH - 18f);

                Sprite[] icons = InfoIcons();
                _time = Fact(Root, 0, size.x, icons[0]);
                _kind = Fact(Root, 1, size.x, icons[1]);
                _players = Fact(Root, 2, size.x, icons[2]);
            }

            // The three facts spread evenly across the card: the first to the left edge, the middle centred, the last to
            // the right edge (icon + words sized to fit each)
            private static TextMeshProUGUI Fact(RectTransform root, int i, float width, Sprite icon)
            {
                float slot = (width - 60f) / 3f;
                RectTransform rt = ZombiesUi.Rect(root, "Fact " + i);
                rt.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(30f + i * slot, 18f), new Vector2(slot, 38f));
                var row = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
                row.childAlignment = i == 0 ? TextAnchor.MiddleLeft : i == 1 ? TextAnchor.MiddleCenter : TextAnchor.MiddleRight;
                row.spacing = 10f;
                row.childControlWidth = row.childControlHeight = true;
                row.childForceExpandWidth = row.childForceExpandHeight = false;
                if (icon != null)
                {
                    Image img = ZombiesUi.Img(rt, "Icon", icon, ZombiesUi.Ink, false);
                    img.preserveAspect = true;
                    var le = img.gameObject.AddComponent<LayoutElement>();
                    le.preferredWidth = le.preferredHeight = 32f;
                }
                TextMeshProUGUI t = ZombiesUi.Text(rt, "Text", "", 21f, ZombiesUi.Ink, TextAlignmentOptions.Left, false, 1f);
                t.overflowMode = TextOverflowModes.Overflow;
                return t;
            }

            public void Set(string map)
            {
                if (map == _shown)
                    return;
                _shown = map;
                JsonType.LocationSettings.Location loc = string.IsNullOrEmpty(map) ? null : ZombiesParty.Location(map);
                string name = ZombiesParty.MapName(map);
                string desc = "";
                try
                {
                    if (loc != null)
                    {
                        string d = (loc._Id + " Description").Localized();
                        if (!string.IsNullOrEmpty(d) && !d.EndsWith(" Description"))
                            desc = d;
                    }
                }
                catch
                {
                }
                _name.text = name;
                _desc.text = desc;
                _time.text = "EXFIL";
                _kind.text = "ROUND BASED";
                _players.text = "1-4";
                Sprite pic = string.IsNullOrEmpty(map) ? null : ZombiesMapSelect.Banner(map);
                _picture.sprite = pic;
                _picture.color = pic != null ? Color.white : new Color(0.12f, 0.1f, 0.1f, 1f);
                if (pic != null)
                    _fit.aspectRatio = pic.rect.width / Mathf.Max(1f, pic.rect.height);
            }

            // EFT's own little icons from its map screen's info panel (clock, fist, people), if it can be found
            private static Sprite[] _icons;

            private static Sprite[] InfoIcons()
            {
                if (_icons != null)
                    return _icons;
                _icons = new Sprite[3];
                try
                {
                    LocationInfoPanel panel = Resources.FindObjectsOfTypeAll<LocationInfoPanel>().FirstOrDefault(x => x != null);
                    if (panel == null)
                        return _icons;
                    TMP_Text[] texts = { panel._playTime, panel._difficulty, panel._players };
                    for (int i = 0; i < 3; i++)
                    {
                        if (texts[i] == null)
                            continue;
                        for (Transform t = texts[i].transform.parent; t != null && t != panel.transform && _icons[i] == null; t = t.parent)
                            _icons[i] = t.GetComponentsInChildren<Image>(true).FirstOrDefault(im => im != null && im.sprite != null
                                && !im.transform.IsChildOf(texts[i].transform) && im.rectTransform.rect.width < 80f)?.sprite;
                    }
                    ZombiesPlugin.Log.LogInfo($"Zombies menus: map card icons {string.Join(", ", _icons.Select(s => s?.name ?? "-"))}");
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies menus: EFT's map icons weren't found ({e.Message})");
                }
                return _icons;
            }
        }
    }
}
