using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KennerZombies
{
    /// <summary>
    /// Dr. K's Lab (user, 2026-11-26), full screen over the zombies main menu, the concrete room (ZombiesLabScene) behind:
    /// - The hub: PERKS, PACK-A-PUNCH, UTILITY, PMC REWARDS.
    /// - PERKS: the machines down the left; the one picked stands in the room (flickering, steam at its foot). Click the
    ///   machine (or UPGRADES) for its upgrade path: hexagons left to right, a choice of two at the end.
    /// - PACK-A-PUNCH: the machine idling (the Origins one with the Origins camo picked); its tree as the user drew it.
    /// - PMC REWARDS: the shop (PMC XP, roubles: limited per period; perk bottles: any number), what's picked on the right.
    /// A hexagon: locked (grey, a lock), within reach (a white edge breathing), bought (gold, glowing), a pick of a group
    /// (bright; the others dim), a switch (lit on, plain off). Hover shows it below the tree; click to unlock (asked
    /// first: what it costs and what you have), pick or switch. Unlocking: the cha-ching, the hexagon bursts and settles
    /// gold; too few points: the deny sound and a shake. Every cost is checked again by the server.
    /// </summary>
    internal sealed class ZombiesLabPage : MonoBehaviour
    {
        public static bool Open { get; private set; }
        private static ZombiesLabPage _me;
        private static bool _shopNoticeSeen;

        private enum Page { Hub, Perks, Pap, Utility, Shop }

        private Page _page;
        private Canvas _canvas;
        private RectTransform _root, _hub, _perks, _pap, _utility, _shop, _treePanel, _confirm, _notice;
        private RawImage _bg;
        private ZombiesLabScene _scene;
        private TextMeshProUGUI _pageName, _points, _prompt;
        private float _shownPoints = -1f;
        private int _seenVersion = -1;
        private string _perk = "jugg";
        private ZombiesLab.Tree _tree;
        private bool _treeOpen;
        private readonly List<HexNode> _nodes = new List<HexNode>();
        private readonly List<(Image line, ZombiesLab.Node from, ZombiesLab.Node to)> _links = new List<(Image, ZombiesLab.Node, ZombiesLab.Node)>();
        private RectTransform _treeArea;
        private TextMeshProUGUI _treeTitle, _dName, _dKind, _dDesc, _dCost;
        private ZButton _dAction, _upgrades;
        private ZombiesLab.Node _selected, _hovered;
        private readonly List<(ZButton b, string id)> _perkButtons = new List<(ZButton, string)>();
        // Shop
        private readonly List<(ZButton b, ZombiesLab.ShopItem item, TextMeshProUGUI stock)> _shopButtons = new List<(ZButton, ZombiesLab.ShopItem, TextMeshProUGUI)>();
        private ZombiesLab.ShopItem _item;
        private TextMeshProUGUI _sBig, _sAmount, _sName, _sDesc, _sStock;
        private ZButton _sBuy, _sAdd;
        // The basket (user, 2026-12-02: "add a basket in the dr k lab shop so people can add multiple items"): shop item id ->
        // how many, for this visit. Each row has - count +; the bar under the list buys it all at once (server op "basket")
        private readonly Dictionary<string, int> _basket = new Dictionary<string, int>();
        private readonly Dictionary<string, TextMeshProUGUI> _basketCounts = new Dictionary<string, TextMeshProUGUI>();
        private TextMeshProUGUI _basketSummary;
        private ZButton _basketBuy, _basketClear;

        private static readonly Dictionary<string, Sprite> ArtCache = new Dictionary<string, Sprite>();

        // Each machine's colour (Perk Beverages' own glow colours)
        private static readonly Dictionary<string, Color> Colours = new Dictionary<string, Color>
        {
            ["jugg"] = new Color(1f, 0.12f, 0.08f), ["speed"] = new Color(0.2f, 1f, 0.3f), ["dtap"] = new Color(1f, 0.6f, 0.05f),
            ["deadshot"] = new Color(0.8f, 0.85f, 0.8f), ["stamin"] = new Color(1f, 0.75f, 0.1f), ["revive"] = new Color(0.2f, 0.75f, 1f),
            ["mule"] = new Color(0.35f, 0.85f, 0.25f), ["widow"] = new Color(0.9f, 0.1f, 0.25f), ["phd"] = new Color(0.55f, 0.35f, 1f),
            ["pap"] = new Color(0.75f, 0.3f, 1f), ["pap_origins"] = new Color(0.3f, 0.75f, 1f),
        };

        private const string RoublesTpl = "5449016a4bdc2d6f028b456f";

        /// <summary>A machine's (or perk's) colour.</summary>
        public static Color ColourOf(string id) => id != null && Colours.TryGetValue(id, out Color c) ? c : ZombiesUi.Gold;

        // The perk machine standing in the showroom: a different one each time the Lab opens
        private string _hubPerk = "jugg";
        private static readonly Color Gold = ZombiesUi.Gold;

        public static void Show()
        {
            if (_me == null)
            {
                var go = new GameObject("KennerZombies DrKLabPage");
                DontDestroyOnLoad(go);
                _me = go.AddComponent<ZombiesLabPage>();
                _me.Build();
            }
            _me.OpenPage();
        }

        // ---------- Building ----------

        private void Build()
        {
            ZombiesLab.Load();
            var cgo = new GameObject("Canvas");
            cgo.transform.SetParent(transform, false);
            _canvas = cgo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 30000;
            var scaler = cgo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            cgo.AddComponent<GraphicRaycaster>();
            _root = (RectTransform)cgo.transform;

            _scene = ZombiesLabScene.Shared;
            _bg = ZombiesUi.Rect(_root, "Room").gameObject.AddComponent<RawImage>();
            _bg.rectTransform.Fill();
            _bg.raycastTarget = false;
            // Catches every click on the room (none fall through to EFT's menu); a click on the machine opens its upgrades
            Image catcher = ZombiesUi.Img(_root, "Catcher", null, new Color(0f, 0f, 0f, 0f), false, true);
            catcher.rectTransform.Fill();
            catcher.gameObject.AddComponent<Clickable>().Click = RoomClicked;
            Image vig = ZombiesUi.Img(_root, "Vignette", ZombiesUi.Vignette, new Color(1f, 1f, 1f, 0.7f), false);
            vig.rectTransform.Fill();

            // Title and points
            TextMeshProUGUI title = ZombiesUi.Text(_root, "Title", "DR. K'S LAB", 48f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 4f);
            title.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(60f, -36f), new Vector2(800f, 60f));
            _pageName = ZombiesUi.Text(_root, "Page", "", 22f, ZombiesUi.Dim, TextAlignmentOptions.Left, true, 3f);
            _pageName.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(62f, -96f), new Vector2(800f, 30f));
            RectTransform badge = ZombiesUi.PanelWithShadow(_root, "Points");
            badge.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-50f, -34f), new Vector2(380f, 92f));
            TextMeshProUGUI pn = ZombiesUi.Text(badge, "Name", "DR. K POINTS", 18f, ZombiesUi.Dim, TextAlignmentOptions.Center, true, 2f);
            pn.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(360f, 26f));
            _points = ZombiesUi.Text(badge, "Value", "-", 38f, Gold, TextAlignmentOptions.Center, true, 2f);
            _points.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(360f, 48f));

            ZButton back = ZombiesUi.Button(_root, "Back", "Back", 26f, Back, true);
            back.ClickSound = "back";
            ((RectTransform)back.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(60f, 50f), new Vector2(300f, 64f));
            // Clicking the box and machines in the hub on or off (user, 2026-11-26), remembered
            ZButton interact = null;
            interact = ZombiesUi.Button(_root, "Interactables", InteractText(), 20f, () =>
            {
                ZombiesLabScene.Interactive = !ZombiesLabScene.Interactive;
                interact.SetLabel(InteractText());
            });
            ((RectTransform)interact.transform).Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-60f, 50f), new Vector2(300f, 56f));

            _hub = Layer("Hub");
            _perks = Layer("Perks");
            _pap = Layer("Pap");
            _utility = Layer("Utility");
            _shop = Layer("Shop");
            BuildHub();
            BuildPerks();
            BuildShop();
            BuildTreePanel();
            _prompt = ZombiesUi.Text(_root, "Prompt", "CLICK THE MACHINE FOR ITS UPGRADES", 22f, ZombiesUi.Ink, TextAlignmentOptions.Center, true, 3f);
            _prompt.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 140f), new Vector2(900f, 34f));
            _upgrades = ZombiesUi.Button(_root, "Upgrades", "Upgrades", 22f, () => SetTree(true));
            ((RectTransform)_upgrades.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 70f), new Vector2(300f, 56f));
            _canvas.gameObject.SetActive(false);
            _scene.SetVisible(false);
        }

        // The PMC's experience in the game's own profile (its setter raises the level change, so the UI follows)
        private static void AddPmcXp(int amount)
        {
            try
            {
                EFT.Profile profile = SPT.Reflection.Utils.ClientAppUtils.GetMainApp()?.GetClientBackEndSession()?.Profile;
                if (profile?.Info == null || amount <= 0)
                    return;
                int before = profile.Info.Experience;
                profile.Info.Experience = before + amount;
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: PMC XP {before:N0} -> {profile.Info.Experience:N0} (level {profile.Info.Level})");
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: PMC XP not added in the game ({e.Message}); it shows after a restart");
            }
        }

        private static string InteractText() => "Interactables: " + (ZombiesLabScene.Interactive ? "on" : "off");

        private RectTransform Layer(string name)
        {
            RectTransform rt = ZombiesUi.Rect(_root, name).Fill();
            rt.gameObject.SetActive(false);
            return rt;
        }

        private void BuildHub()
        {
            var tiles = new (string label, string sub, string icon, Page page)[]
            {
                ("Perks", "Upgrade each Perk-a-Cola", "perk_machine", Page.Perks),
                ("Pack-a-Punch", "Cheaper, camos, special ammo", "pap_machine", Page.Pap),
                ("Utility", "Grenades, points and more", "grenade", Page.Utility),
                ("PMC Rewards", "XP, roubles and perk bottles for your PMC", "coin", Page.Shop),
            };
            for (int i = 0; i < tiles.Length; i++)
            {
                var t = tiles[i];
                // A strip of tiles along the bottom: the showroom (the machines, the box, the wall buys) stays in view
                RectTransform tile = ZombiesUi.PanelWithShadow(_hub, "Tile " + t.label);
                tile.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-480f + i * 320f, 130f), new Vector2(296f, 230f));
                HexNode hex = HexNode.Make(tile, t.icon, 84f);
                hex.Rect.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(84f, 84f));
                hex.SetLook(HexNode.Look.Owned, Gold);
                TextMeshProUGUI name = ZombiesUi.Text(tile, "Name", t.label.ToUpperInvariant(), 24f, ZombiesUi.Ink, TextAlignmentOptions.Center, true, 2f);
                name.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -100f), new Vector2(280f, 32f));
                TextMeshProUGUI sub = ZombiesUi.Text(tile, "Sub", t.sub, 16f, ZombiesUi.Dim, TextAlignmentOptions.Center);
                sub.enableWordWrapping = true;
                sub.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -134f), new Vector2(270f, 40f));
                ZButton open = ZombiesUi.Button(tile, "Open", "Enter", 20f, () => Go(t.page));
                ((RectTransform)open.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(220f, 44f));
            }
        }

        private void BuildPerks()
        {
            List<ZombiesLab.Tree> perks = ZombiesLab.Trees.Where(t => t.Perk).ToList();
            for (int i = 0; i < perks.Count; i++)
            {
                ZombiesLab.Tree t = perks[i];
                ZButton b = ZombiesUi.Button(_perks, "Perk " + t.Id, t.Name, 22f, () => PickPerk(t.Id));
                b.ClickSound = "toggle";
                ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(60f, -170f - i * 66f), new Vector2(400f, 56f));
                _perkButtons.Add((b, t.Id));
            }
        }

        private void BuildShop()
        {
            for (int i = 0; i < ZombiesLab.Shop.Count; i++)
            {
                ZombiesLab.ShopItem s = ZombiesLab.Shop[i];
                ZButton b = ZombiesUi.Button(_shop, "Item " + s.Id, "", 20f, () => PickItem(s));
                b.ClickSound = "toggle";
                ((RectTransform)b.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(60f, -160f - i * 58f), new Vector2(520f, 50f));
                b.Label.alignment = TextAlignmentOptions.Left;
                b.Label.rectTransform.Fill(22f, 0f, 170f, 0f);
                b.SetLabel(s.Name);
                TextMeshProUGUI cost = ZombiesUi.Text(b.transform, "Cost", $"{s.Cost:N0}", 20f, Gold, TextAlignmentOptions.Right, true);
                cost.rectTransform.Fill(0f, 0f, 18f, 0f);
                TextMeshProUGUI stock = ZombiesUi.Text(_shop, "Stock " + s.Id, "", 18f, new Color(0.86f, 0.84f, 0.8f), TextAlignmentOptions.Left, true);
                stock.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(590f, -170f - i * 58f), new Vector2(190f, 30f));
                _shopButtons.Add((b, s, stock));
                // In the basket: - count +
                ZButton less = ZombiesUi.Button(_shop, "Less " + s.Id, "-", 26f, () => AddToBasket(s, -1));
                less.ClickSound = "toggle";
                ((RectTransform)less.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(790f, -163f - i * 58f), new Vector2(44f, 44f));
                TextMeshProUGUI count = ZombiesUi.Text(_shop, "InBasket " + s.Id, "", 22f, Gold, TextAlignmentOptions.Center, true);
                count.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(838f, -170f - i * 58f), new Vector2(46f, 30f));
                _basketCounts[s.Id] = count;
                ZButton more = ZombiesUi.Button(_shop, "More " + s.Id, "+", 26f, () => AddToBasket(s, 1));
                more.ClickSound = "toggle";
                ((RectTransform)more.transform).Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(888f, -163f - i * 58f), new Vector2(44f, 44f));
            }
            // The basket bar under the list, right of the page's BACK button: what's in it, the total, BUY BASKET and CLEAR
            RectTransform bar = ZombiesUi.PanelWithShadow(_shop, "Basket");
            bar.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(390f, 34f), new Vector2(542f, 176f));
            TextMeshProUGUI barTitle = ZombiesUi.Text(bar, "Title", "BASKET", 24f, ZombiesUi.Red, TextAlignmentOptions.Left, true, 2f);
            barTitle.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -10f), new Vector2(200f, 32f));
            _basketSummary = ZombiesUi.Text(bar, "Summary", "", 18f, ZombiesUi.Ink, TextAlignmentOptions.TopLeft);
            _basketSummary.enableWordWrapping = true;
            _basketSummary.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -46f), new Vector2(276f, 122f));
            _basketBuy = ZombiesUi.Button(bar, "BuyBasket", "Buy basket", 20f, BuyBasketPressed, true);
            _basketBuy.ClickSound = null;
            ((RectTransform)_basketBuy.transform).Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-16f, -18f), new Vector2(226f, 60f));
            _basketClear = ZombiesUi.Button(bar, "ClearBasket", "Clear", 18f, ClearBasket);
            _basketClear.ClickSound = "back";
            ((RectTransform)_basketClear.transform).Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-16f, 18f), new Vector2(226f, 48f));
            // The PMC's level and XP, filling up as XP is bought (user, 2026-11-26: "show current pmc xp in a bar and add it
            // on dynamically"), top middle
            RectTransform pmc = ZombiesUi.PanelWithShadow(_shop, "Pmc");
            pmc.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -30f), new Vector2(620f, 92f));
            _pmcLevel = ZombiesUi.Text(pmc, "Level", "", 24f, ZombiesUi.Ink, TextAlignmentOptions.Left, true, 2f);
            _pmcLevel.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -10f), new Vector2(300f, 32f));
            _pmcXp = ZombiesUi.Text(pmc, "Xp", "", 18f, ZombiesUi.Dim, TextAlignmentOptions.Right, true, 1f);
            _pmcXp.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-20f, -12f), new Vector2(300f, 28f));
            Image barBack = ZombiesUi.Img(pmc, "BarBack", null, new Color(1f, 1f, 1f, 0.1f), false);
            barBack.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(20f, 18f), new Vector2(580f, 16f));
            _pmcFill = ZombiesUi.Img(pmc, "BarFill", null, new Color(1f, 0.58f, 0.12f), false);
            _pmcFill.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(20f, 18f), new Vector2(0f, 16f));
            RectTransform right = ZombiesUi.PanelWithShadow(_shop, "Right");
            right.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-60f, -40f), new Vector2(620f, 700f));
            _sBig = ZombiesUi.Text(right, "Big", "", 150f, Gold, TextAlignmentOptions.Center, true, 6f);
            _sBig.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -40f), new Vector2(600f, 190f));
            _sAmount = ZombiesUi.Text(right, "Amount", "", 40f, ZombiesUi.Ink, TextAlignmentOptions.Center, true, 2f);
            _sAmount.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -236f), new Vector2(600f, 54f));
            _sName = ZombiesUi.Text(right, "Name", "", 30f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 2f);
            _sName.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -320f), new Vector2(600f, 40f));
            _sDesc = ZombiesUi.Text(right, "Desc", "", 21f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            _sDesc.enableWordWrapping = true;
            _sDesc.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -372f), new Vector2(560f, 130f));
            _sStock = ZombiesUi.Text(right, "Stock", "", 19f, ZombiesUi.Dim, TextAlignmentOptions.Center);
            _sStock.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 110f), new Vector2(560f, 30f));
            _sAdd = ZombiesUi.Button(right, "Add", "Add to basket", 22f, () => AddToBasket(_item, 1), true);
            _sAdd.ClickSound = "toggle";
            ((RectTransform)_sAdd.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-148f, 34f), new Vector2(276f, 64f));
            _sBuy = ZombiesUi.Button(right, "Buy", "Buy", 26f, BuyPressed, true);
            _sBuy.ClickSound = null;
            ((RectTransform)_sBuy.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(148f, 34f), new Vector2(276f, 64f));
        }

        private void BuildTreePanel()
        {
            _treePanel = ZombiesUi.PanelWithShadow(_root, "TreePanel", ZombiesUi.Window, 0.7f);
            _treePanel.Place(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-40f, -30f), new Vector2(880f, 800f));
            _treePanel.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            _treeTitle = ZombiesUi.Text(_treePanel, "Title", "", 32f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 3f);
            _treeTitle.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(820f, 44f));
            ZombiesUi.Line(_treePanel, new Color(1f, 1f, 1f, 0.14f), 70f, 40f);
            ZButton close = ZombiesUi.Button(_treePanel, "Close", "X", 22f, () => SetTree(false));
            close.ClickSound = "back";
            ((RectTransform)close.transform).Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-18f, -16f), new Vector2(52f, 46f));
            _treeArea = ZombiesUi.Rect(_treePanel, "Area");
            _treeArea.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -86f), new Vector2(840f, 420f));
            // The card under the tree: what's hovered or picked
            RectTransform card = ZombiesUi.PanelWithShadow(_treePanel, "Card", ZombiesUi.Panel, 0.4f);
            _card = card;
            card.Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(820f, 250f));
            _dName = ZombiesUi.Text(card, "Name", "", 30f, Gold, TextAlignmentOptions.Left, true, 2f);
            _dName.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(26f, -16f), new Vector2(560f, 40f));
            _dKind = ZombiesUi.Text(card, "Kind", "", 16f, ZombiesUi.Dim, TextAlignmentOptions.Right, true, 2f);
            _dKind.rectTransform.Place(new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-26f, -24f), new Vector2(300f, 26f));
            _dDesc = ZombiesUi.Text(card, "Desc", "", 21f, ZombiesUi.Ink, TextAlignmentOptions.TopLeft);
            _dDesc.enableWordWrapping = true;
            _dDesc.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(26f, -64f), new Vector2(770f, 100f));
            _dCost = ZombiesUi.Text(card, "Cost", "", 22f, ZombiesUi.Ink, TextAlignmentOptions.Left, true);
            _dCost.rectTransform.Place(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(26f, 26f), new Vector2(440f, 40f));
            _dAction = ZombiesUi.Button(card, "Action", "Unlock", 24f, ActionPressed, true);
            _dAction.ClickSound = null;
            ((RectTransform)_dAction.transform).Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-24f, 20f), new Vector2(300f, 58f));
            _treePanel.gameObject.SetActive(false);
        }

        // ---------- Pages ----------

        private void OpenPage()
        {
            Open = true;
            _canvas.gameObject.SetActive(true);
            _scene.SetVisible(true);
            _bg.texture = _scene.Texture;
            ZombiesUi.Sound("open");
            List<string> perks = ZombiesLab.Trees.Where(t => t.Perk).Select(t => t.Id).Where(id => id != _hubPerk).ToList();
            if (perks.Count > 0)
                _hubPerk = perks[UnityEngine.Random.Range(0, perks.Count)];
            ZombiesLab.Ask("state");
            Go(Page.Hub);
        }

        /// <summary>Shut from outside (the ready-up banner's TAKE ME THERE).</summary>
        public static void CloseNow()
        {
            if (Open && _me != null)
                _me.ClosePage();
        }

        private void ClosePage()
        {
            Open = false;
            ZombiesUi.EscUsedAt = Time.unscaledTime;
            CloseConfirm();
            _canvas.gameObject.SetActive(false);
            _scene.SetVisible(false);
        }

        private void Back()
        {
            if (_confirm != null)
            {
                CloseConfirm();
                return;
            }
            if (_treeOpen && _page != Page.Utility)
            {
                SetTree(false);
                return;
            }
            if (_page != Page.Hub)
                Go(Page.Hub);
            else
                ClosePage();
        }

        private void Go(Page page)
        {
            _page = page;
            SetTree(false);
            _hub.gameObject.SetActive(page == Page.Hub);
            _perks.gameObject.SetActive(page == Page.Perks);
            _pap.gameObject.SetActive(page == Page.Pap);
            _utility.gameObject.SetActive(page == Page.Utility);
            _shop.gameObject.SetActive(page == Page.Shop);
            _pageName.text = page switch
            {
                Page.Perks => "PERKS", Page.Pap => "PACK-A-PUNCH", Page.Utility => "UTILITY", Page.Shop => "PMC REWARDS", _ => "CHOOSE A SECTION",
            };
            switch (page)
            {
                case Page.Hub:
                    // A different perk machine (and chalk) every time the hub comes back (user, 2026-11-26)
                    List<string> others = ZombiesLab.Trees.Where(t => t.Perk).Select(t => t.Id).Where(id => id != _hubPerk).ToList();
                    if (others.Count > 0)
                        _hubPerk = others[UnityEngine.Random.Range(0, others.Count)];
                    _scene.ShowHub(_hubPerk, ZombiesLab.Active("pap_origins"));
                    break;
                case Page.Perks:
                    PickPerk(_perk);
                    break;
                case Page.Pap:
                    ShowPap();
                    _tree = ZombiesLab.TreeOf("pap");
                    RebuildTree();
                    break;
                case Page.Utility:
                    _tree = ZombiesLab.TreeOf("utility");
                    ShowLethal();
                    break;
                case Page.Shop:
                    PickItem(_item ?? ZombiesLab.Shop.FirstOrDefault());
                    if (!_shopNoticeSeen)
                    {
                        _shopNoticeSeen = true;
                        Notice("PMC REWARDS", "These are for buying rewards that go to your PMC in normal mode.");
                    }
                    break;
            }
            bool machine = page == Page.Perks || page == Page.Pap;
            _prompt.gameObject.SetActive(machine);
            _upgrades.gameObject.SetActive(machine);
            // Utility has no machine: its options open at once, the picked grenade turning beside them
            if (page == Page.Utility)
            {
                if (_tree != null)
                {
                    RebuildTree();
                    SetTree(true);
                }
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: Utility opened (tree {(_tree == null ? "missing" : _tree.Nodes.Count + " options")}, panel {(_treeOpen ? "open" : "shut")})");
            }
        }

        // The lethal shown in the room (Utility): the one hovered or clicked in the tree, else the one carried
        private string _lethalShown;

        private void ShowLethal()
        {
            ZombiesLab.Node look = _hovered ?? _selected;
            string pick = look != null && look.Kind == "pick" ? look.Id
                : ZombiesLab.Active("util_semtex") ? "util_semtex" : ZombiesLab.Active("util_flash") ? "util_flash" : "util_frag";
            _lethalShown = pick;
            if (pick == "util_semtex")
                _scene.ShowPrefab("lethal:semtex", ZombiesAssets.Model("zm_semtex"), 0.45f, new Color(1f, 0.3f, 0.2f));
            else if (pick == "util_flash")
                _scene.ShowItem("lethal:flash", FlashTpl, new Color(0.85f, 0.9f, 1f));
            else
                _scene.ShowItem("lethal:frag", ZombiesGrenades.M67, new Color(0.7f, 0.85f, 0.5f));
        }

        // The flashbang's model as it is in a match (user, 2026-11-26: "the nade model is good")
        private const string FlashTpl = ZombiesLethal.FlashTpl;

        private void ShowPap()
        {
            bool origins = ZombiesLab.Active("pap_origins");
            _scene.ShowMachine(origins ? "pap_origins" : "pap", Colours[origins ? "pap_origins" : "pap"]);
        }

        private void PickPerk(string id)
        {
            _perk = id;
            foreach (var (b, pid) in _perkButtons)
                b.Selected = pid == id;
            _scene.ShowMachine(id, Colours.TryGetValue(id, out Color c) ? c : Gold);
            _tree = ZombiesLab.TreeOf(id);
            RebuildTree();
        }

        private void SetTree(bool open)
        {
            bool canOpen = _tree != null && (_page == Page.Perks || _page == Page.Pap || _page == Page.Utility);
            _treeOpen = open && canOpen;
            _treePanel.gameObject.SetActive(_treeOpen);
            _scene.ShiftTo = _treeOpen ? 1.45f : 0f;
            if (_treeOpen)
            {
                ZombiesUi.Sound("open");
                RebuildTree();
            }
            bool machine = _page == Page.Perks || _page == Page.Pap;
            _prompt.gameObject.SetActive(machine && !_treeOpen);
            _upgrades.gameObject.SetActive(machine && !_treeOpen);
            // The perk list stays, the panel covers the right
        }

        private void RoomClicked()
        {
            // The hub: the box, Pack-a-Punch and the perk machine do their thing when clicked
            if (_page == Page.Hub && _scene.HubClick(Input.mousePosition))
                return;
            if ((_page == Page.Perks || _page == Page.Pap) && !_treeOpen && _scene.Hovered(Input.mousePosition))
                SetTree(true);
        }

        // ---------- The tree ----------

        private void RebuildTree()
        {
            foreach (Transform c in _treeArea)
                Destroy(c.gameObject);
            _nodes.Clear();
            _links.Clear();
            _selected = _hovered = null;
            if (_tree == null)
                return;
            _treeTitle.text = _tree.Name.ToUpperInvariant() + " UPGRADES";
            float maxX = _tree.Nodes.Max(n => n.X);
            float colW = Mathf.Min(150f, 740f / Mathf.Max(1f, maxX)), rowH = 128f;
            float left = (840f - colW * maxX) / 2f;
            Vector2 Pos(ZombiesLab.Node n) => new Vector2(left + n.X * colW, -210f - n.Y * rowH);
            // The lines first (under the hexagons)
            foreach (ZombiesLab.Node n in _tree.Nodes)
                foreach (string r in n.Requires)
                {
                    ZombiesLab.Node from = _tree.Nodes.FirstOrDefault(o => o.Id == r);
                    if (from == null)
                        continue;
                    Vector2 a = Pos(from), b = Pos(n);
                    Image line = ZombiesUi.Img(_treeArea, "Line", null, Color.white, false);
                    RectTransform rt = line.rectTransform;
                    rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                    rt.pivot = new Vector2(0f, 0.5f);
                    rt.anchoredPosition = a;
                    rt.sizeDelta = new Vector2((b - a).magnitude, 5f);
                    rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg);
                    _links.Add((line, from, n));
                }
            foreach (ZombiesLab.Node n in _tree.Nodes)
            {
                float size = n.Capstone ? 118f : 100f;
                HexNode hex = HexNode.Make(_treeArea, n.Icon, size);
                hex.Rect.anchorMin = hex.Rect.anchorMax = new Vector2(0f, 1f);
                hex.Rect.pivot = new Vector2(0.5f, 0.5f);
                hex.Rect.anchoredPosition = Pos(n);
                hex.Node = n;
                hex.Clicked = () => NodeClicked(n);
                hex.Entered = () => _hovered = n;
                hex.Exited = () =>
                {
                    if (_hovered == n)
                        _hovered = null;
                };
                _nodes.Add(hex);
            }
            Refresh();
        }

        private Color TreeTint => Color.Lerp(TreeColour, Color.white, 0.18f);

        private Color TreeColour => _tree == null ? Gold : _tree.Id == "pap" ? Colours["pap"]
            : Colours.TryGetValue(_tree.Id, out Color c) ? c : Gold;

        // Every hexagon's look and the lines, from the state
        private void Refresh()
        {
            Color accent = TreeColour;
            // The tree in the perk's (or the machine's) own colour, a little lighter so the dark ones still read (user,
            // 2026-11-26: "the colour of the trees for these should depend on the perk drink selected")
            Color tint = TreeTint;
            foreach (HexNode h in _nodes)
            {
                ZombiesLab.Node n = h.Node;
                HexNode.Look look;
                if (n.Kind == "wip")
                    look = HexNode.Look.Locked;
                else if (n.Kind == "pick")
                    look = ZombiesLab.Active(n.Id) ? HexNode.Look.Owned : ZombiesLab.Owned(n) ? HexNode.Look.Dim
                        : ZombiesLab.Reachable(n) ? HexNode.Look.Reachable : HexNode.Look.Locked;
                else if (n.Kind == "buy")
                    look = ZombiesLab.Unlocked(n.Id) ? HexNode.Look.Owned : ZombiesLab.Reachable(n) ? HexNode.Look.Reachable : HexNode.Look.Locked;
                else if (n.Kind == "buytoggle")
                    // Not bought yet: like a buy node. Bought: a switch, lit on / plain off
                    look = !ZombiesLab.Unlocked(n.Id) ? (ZombiesLab.Reachable(n) ? HexNode.Look.Reachable : HexNode.Look.Locked)
                        : ZombiesLab.Active(n.Id) ? HexNode.Look.Owned : HexNode.Look.Off;
                else if (n.Kind == "choice")
                    look = !ZombiesLab.Reachable(n) ? HexNode.Look.Locked : !ZombiesLab.GroupOwned(n) ? HexNode.Look.Reachable
                        : ZombiesLab.Active(n.Id) ? HexNode.Look.Owned : HexNode.Look.Dim;
                else
                    look = !ZombiesLab.Reachable(n) ? HexNode.Look.Locked : ZombiesLab.Active(n.Id) ? HexNode.Look.Owned : HexNode.Look.Off;
                h.SetLook(look, n.Capstone ? Color.Lerp(tint, Color.white, 0.35f) : tint);
            }
            foreach (var (line, from, to) in _links)
            {
                bool a = ZombiesLab.Owned(from) || ZombiesLab.Unlocked(from.Id), b = ZombiesLab.Owned(to) && (to.Kind != "choice" || ZombiesLab.Active(to.Id));
                line.color = a && b ? new Color(tint.r, tint.g, tint.b, 0.85f) : a ? new Color(1f, 1f, 1f, 0.38f) : new Color(1f, 1f, 1f, 0.1f);
            }
            if (_page == Page.Pap)
                ShowPap();
            if (_page == Page.Utility)
                ShowLethal();
        }

        private RectTransform _card;

        // A click picks the hexagon (its card stays up with its button); the button switches, picks or buys (user,
        // 2026-11-26: "hover on it, then click on it, then select it on or off")
        private void NodeClicked(ZombiesLab.Node n)
        {
            _selected = n;
            if (n.Kind == "wip")
            {
                ZombiesUi.Sound("denied");
                HexOf(n)?.Shake();
                return;
            }
            ZombiesUi.Sound("select");
        }

        // The card's button on an owned pick, an owned choice or a switch: carried / used / on-off now
        private void UseNode(ZombiesLab.Node n)
        {
            // An owned pick: in use straight away
            if (n.Kind == "pick" && ZombiesLab.Owned(n))
            {
                if (ZombiesLab.Active(n.Id))
                    return;
                ZombiesUi.Sound("toggle");
                ZombiesLab.Ask("choose", n.Id, null, (ok, err) =>
                {
                    if (ok)
                        HexOf(n)?.Celebrate(false);
                    Done(n, ok, err, false);
                });
                return;
            }
            if (!ZombiesLab.Reachable(n))
            {
                ZombiesUi.Sound("denied");
                HexOf(n)?.Shake();
                return;
            }
            // A paid group's pick, and a switch: straight away
            if (n.Kind == "choice" && ZombiesLab.GroupOwned(n))
            {
                if (ZombiesLab.Active(n.Id))
                    return;
                ZombiesUi.Sound("toggle");
                ZombiesLab.Ask("choose", n.Id, null, (ok, err) => Done(n, ok, err, false));
                return;
            }
            if (n.Kind == "toggle" || (n.Kind == "buytoggle" && ZombiesLab.Unlocked(n.Id)))
            {
                ZombiesUi.Sound("toggle");
                ZombiesLab.Ask("toggle", n.Id, null, (ok, err) =>
                {
                    if (ok && ZombiesLab.Active(n.Id))
                        HexOf(n)?.Celebrate(false);
                    Done(n, ok, err, false);
                });
                return;
            }
        }

        private void ActionPressed()
        {
            ZombiesLab.Node n = _selected;
            if (n == null)
                return;
            if (n.Kind == "wip" || n.Kind == "included")
                return;
            if (n.Kind == "toggle" || (n.Kind == "buytoggle" && ZombiesLab.Unlocked(n.Id))
                || (n.Kind == "choice" && ZombiesLab.GroupOwned(n)) || (n.Kind == "pick" && ZombiesLab.Owned(n)))
            {
                UseNode(n);
                return;
            }
            if (n.Kind == "buy" && ZombiesLab.Unlocked(n.Id))
                return;
            if (!ZombiesLab.Reachable(n))
            {
                ZombiesUi.Sound("denied");
                HexOf(n)?.Shake();
                return;
            }
            long have = ZombiesLab.Points ?? 0;
            if (have < n.Cost)
            {
                NotEnough(n.Cost, have);
                HexOf(n)?.Shake();
                return;
            }
            string what = n.Kind == "choice" ? $"Pick {n.Name}?" : $"Unlock {n.Name}?";
            string extra = n.Kind == "choice" ? "\nYou can switch to the other one for free afterwards." : "";
            Confirm(what.ToUpperInvariant(), $"It costs {n.Cost:N0} Dr. K points. You have {have:N0}.{extra}", n.Kind == "choice" ? "Pick" : "Unlock", () =>
            {
                ZombiesLab.Ask(n.Kind == "choice" ? "choose" : "unlock", n.Id, null, (ok, err) =>
                {
                    if (ok)
                    {
                        ZombiesUi.Sound("purchase");
                        HexOf(n)?.Celebrate(true);
                        // A pick just bought goes straight into use
                        if (n.Kind == "pick")
                            ZombiesLab.Ask("choose", n.Id, null, (ok2, err2) => Refresh());
                    }
                    Done(n, ok, err, true);
                });
            });
        }

        private void Done(ZombiesLab.Node n, bool ok, string error, bool paid)
        {
            if (!ok)
            {
                ZombiesUi.Sound("nofunds");
                HexOf(n)?.Shake();
                Notice("NOT NOW", error ?? "That didn't work.");
            }
            Refresh();
        }

        private void NotEnough(long cost, long have)
        {
            ZombiesUi.Sound("nofunds");
            Notice("NOT ENOUGH DR. K POINTS", $"It costs {cost:N0} Dr. K points. You have {have:N0}.\nEarn more in zombies matches.");
        }

        private HexNode HexOf(ZombiesLab.Node n) => _nodes.FirstOrDefault(h => h.Node == n);

        private void UpdateCard()
        {
            ZombiesLab.Node n = _hovered ?? _selected;
            bool any = n != null;
            // Nothing hovered or picked: no card at all (user, 2026-11-26)
            if (_card != null && _card.gameObject.activeSelf != any)
                _card.gameObject.SetActive(any);
            _dName.text = any ? n.Name.ToUpperInvariant() : "PICK AN UPGRADE";
            _dName.color = TreeTint;
            _dKind.text = !any ? "" : n.Kind == "toggle" ? "SWITCH ON OR OFF"
                : n.Kind == "buytoggle" ? (ZombiesLab.Unlocked(n.Id) ? "SWITCH ON OR OFF" : "UPGRADE")
                : n.Kind == "choice" ? (n.Capstone ? "CAPSTONE: CHOOSE ONE" : "CHOOSE ONE")
                : n.Kind == "pick" ? "CARRY ONE" : n.Kind == "wip" ? "COMING SOON" : n.Kind == "included" ? "INCLUDED" : "UPGRADE";
            _dDesc.text = any ? n.Desc : "Hover over a hexagon to read about it, click it to pick it.";
            if (!any)
            {
                _dCost.text = "";
                _dAction.gameObject.SetActive(false);
                return;
            }
            bool reach = ZombiesLab.Reachable(n);
            string label;
            bool show = true, can = true;
            if (n.Kind == "wip")
            {
                _dCost.text = "<color=#888>COMING SOON</color>";
                _dAction.gameObject.SetActive(false);
                return;
            }
            if (n.Kind == "included")
            {
                _dCost.text = !reach ? "<color=#888>Comes with Alternate Ammo</color>"
                    : ZombiesLab.Active(n.Id) ? "<color=#7d7>ALWAYS IN THE MIX</color>" : "Alternate Ammo is switched off";
                _dAction.gameObject.SetActive(false);
                return;
            }
            if (n.Kind == "pick" && ZombiesLab.Owned(n))
            {
                bool inUse = ZombiesLab.Active(n.Id);
                _dCost.text = inUse ? "<color=#7d7>CARRIED</color>" : "Owned: switching is free";
                _dAction.gameObject.SetActive(n == _selected);
                _dAction.SetLabel(inUse ? "Carried" : "Carry this");
                _dAction.Interactable = !inUse;
                return;
            }
            if (n.Kind == "toggle")
            {
                bool on = ZombiesLab.Active(n.Id);
                _dCost.text = !reach ? "<color=#888>Unlock Alternate Ammo first</color>" : on ? "<color=#7d7>ON</color>" : "OFF";
                label = on ? "Switch off" : "Switch on";
                can = reach;
            }
            // Bought: the same hexagon is now the on/off switch
            else if (n.Kind == "buytoggle" && ZombiesLab.Unlocked(n.Id))
            {
                bool on = ZombiesLab.Active(n.Id);
                _dCost.text = on ? "<color=#7d7>ON</color>" : "OFF";
                label = on ? "Switch off" : "Switch on";
                can = true;
            }
            else if (n.Kind == "choice" && ZombiesLab.GroupOwned(n))
            {
                bool active = ZombiesLab.Active(n.Id);
                _dCost.text = active ? "<color=#7d7>IN USE</color>" : "Owned: switching is free";
                label = active ? "In use" : "Use this";
                can = !active;
            }
            else if (n.Kind == "buy" && ZombiesLab.Unlocked(n.Id))
            {
                _dCost.text = "<color=#7d7>UNLOCKED</color>";
                label = "Unlocked";
                show = false;
            }
            else
            {
                long have = ZombiesLab.Points ?? 0;
                // The zombies player level opens the top of the trees (ZombiesLevel)
                bool levelOk = n.Level <= 0 || ZombiesLevel.GateLevel >= n.Level;
                _dCost.text = !levelOk ? $"<color=#f0a040>NEEDS ZOMBIES LEVEL {n.Level}</color>   {n.Cost:N0} Dr. K points"
                    : !reach ? $"<color=#888>LOCKED</color>   {n.Cost:N0} Dr. K points"
                    : $"{n.Cost:N0} Dr. K points   <color=#{(have >= n.Cost ? "aaa" : "e55")}>(you have {have:N0})</color>";
                label = !levelOk ? $"Level {n.Level}" : n.Kind == "choice" ? "Pick" : "Unlock";
                can = reach && levelOk && n == _selected;
            }
            _dAction.gameObject.SetActive(show && (n == _selected));
            _dAction.SetLabel(label);
            _dAction.Interactable = can;
        }

        // ---------- The shop ----------

        private void PickItem(ZombiesLab.ShopItem s)
        {
            if (s == null)
                return;
            _item = s;
            foreach (var (b, it, _) in _shopButtons)
                b.Selected = it == s;
            Color glow = s.Perk != null && Colours.TryGetValue(s.Perk, out Color c) ? c : Gold;
            switch (s.Kind)
            {
                case "xp":
                    // The Double Points power-up's look, with the XP on it (user, 2026-11-26)
                    _scene.ShowGoldText("item:" + s.Id, $"x{s.Amount:N0}");
                    _sBig.text = "XP";
                    _sAmount.text = $"+{s.Amount:N0} PMC XP";
                    break;
                case "roubles":
                    _scene.ShowItem("item:" + s.Id, RoublesTpl, Gold);
                    _sBig.text = "₽";
                    _sAmount.text = $"{s.Amount:N0} ROUBLES";
                    break;
                default:
                    _scene.ShowItem("item:" + s.Id, s.Tpl, glow);
                    _sBig.text = "";
                    _sAmount.text = "";
                    break;
            }
            _sName.text = s.Name.ToUpperInvariant();
            _sDesc.text = s.Desc;
            _sBuy.SetLabel($"Buy   {s.Cost:N0}");
        }

        private void BuyPressed()
        {
            ZombiesLab.ShopItem s = _item;
            if (s == null)
                return;
            ZombiesLab.Stock stock = ZombiesLab.StockOf(s.Id);
            if (stock != null && stock.Left == 0)
            {
                ZombiesUi.Sound("nofunds");
                Notice("SOLD OUT", $"Dr. K restocks in {Wait(ZombiesLab.WaitLeft(stock))}.");
                return;
            }
            long have = ZombiesLab.Points ?? 0;
            if (have < s.Cost)
            {
                NotEnough(s.Cost, have);
                return;
            }
            Confirm($"BUY {s.Name.ToUpperInvariant()}?", $"It costs {s.Cost:N0} Dr. K points. You have {have:N0}.\n{(s.Kind == "xp" ? "The XP goes straight onto your PMC." : "It arrives in your PMC's messages.")}", "Buy", () =>
            {
                ZombiesLab.Ask("buy", null, s.Id, (ok, err) =>
                {
                    if (ok)
                    {
                        ZombiesUi.Sound(s.Kind == "item" ? "vend" : "purchase");
                        // The server added the XP to the saved profile; the game's own copy is put level with it, so it
                        // shows now and the next raid's end doesn't write the old figure back (user, 2026-11-26: "the xp
                        // gift doesnt work to the pmc character")
                        if (s.Kind == "xp")
                            AddPmcXp(s.Amount);
                    }
                    else
                    {
                        ZombiesUi.Sound("nofunds");
                        Notice("NOT NOW", err ?? "That didn't work.");
                    }
                });
            });
        }

        // ---------- The basket ----------

        /// <summary>One more (or one fewer) of a shop item in the basket; never more than its stock left this period.</summary>
        private void AddToBasket(ZombiesLab.ShopItem s, int change)
        {
            if (s == null)
                return;
            _basket.TryGetValue(s.Id, out int now);
            int want = Mathf.Max(0, now + change);
            ZombiesLab.Stock stock = ZombiesLab.StockOf(s.Id);
            if (change > 0 && s.Limit > 0 && stock != null && want > stock.Left)
            {
                ZombiesUi.Sound("nofunds");
                Notice(stock.Left == 0 ? "SOLD OUT" : "THAT'S ALL OF THEM",
                    stock.Left == 0 ? $"Dr. K restocks in {Wait(ZombiesLab.WaitLeft(stock))}." : $"Only {stock.Left} left for now: they're all in your basket.");
                return;
            }
            if (want == 0)
                _basket.Remove(s.Id);
            else
                _basket[s.Id] = want;
        }

        private void ClearBasket() => _basket.Clear();

        private long BasketCost() => _basket.Sum(p => (long)(ZombiesLab.Shop.FirstOrDefault(s => s.Id == p.Key)?.Cost ?? 0) * p.Value);

        private int BasketCount() => _basket.Values.Sum();

        private void BuyBasketPressed()
        {
            if (_basket.Count == 0)
            {
                ZombiesUi.Sound("nofunds");
                Notice("BASKET", "The basket is empty: add things with + or \"Add to basket\".");
                return;
            }
            long cost = BasketCost(), have = ZombiesLab.Points ?? 0;
            if (have < cost)
            {
                NotEnough(cost, have);
                return;
            }
            var lines = ZombiesLab.Shop.Where(s => _basket.ContainsKey(s.Id)).Select(s => (item: s, count: _basket[s.Id])).ToList();
            bool xp = lines.Any(l => l.item.Kind == "xp"), mail = lines.Any(l => l.item.Kind != "xp");
            string where = xp && mail ? "The XP goes straight onto your PMC; the rest arrives in your PMC's messages, all in one."
                : xp ? "The XP goes straight onto your PMC." : "It all arrives in your PMC's messages, in one message.";
            Confirm("BUY BASKET?", $"{BasketCount()} item{(BasketCount() == 1 ? "" : "s")} for {cost:N0} Dr. K points. You have {have:N0}.\n{where}", "Buy", () =>
            {
                var order = new Dictionary<string, int>(_basket);
                ZombiesLab.Ask("basket", done: (ok, err) =>
                {
                    if (ok)
                    {
                        ZombiesUi.Sound(mail ? "vend" : "purchase");
                        int addXp = lines.Where(l => l.item.Kind == "xp").Sum(l => l.item.Amount * l.count);
                        if (addXp > 0)
                            AddPmcXp(addXp);
                        _basket.Clear();
                    }
                    else
                    {
                        ZombiesUi.Sound("nofunds");
                        Notice("NOT NOW", err ?? "That didn't work.");
                    }
                }, basket: order);
            });
        }

        private void UpdateBasket()
        {
            foreach (ZombiesLab.ShopItem s in ZombiesLab.Shop)
                if (_basketCounts.TryGetValue(s.Id, out TextMeshProUGUI t))
                    t.text = _basket.TryGetValue(s.Id, out int n) ? n.ToString() : "";
            int count = BasketCount();
            long cost = BasketCost(), have = ZombiesLab.Points ?? 0;
            _basketSummary.text = count == 0
                ? "Empty. Add things with + beside them, or \"Add to basket\"."
                : string.Join(", ", ZombiesLab.Shop.Where(s => _basket.ContainsKey(s.Id)).Select(s => $"{_basket[s.Id]} x {s.Name}"))
                  + $"\n<color=#{ColorUtility.ToHtmlStringRGB(have >= cost ? Gold : ZombiesUi.Red)}>TOTAL {cost:N0}</color>";
            _basketBuy.Interactable = count > 0;
            _basketClear.Interactable = count > 0;
            _basketBuy.SetLabel(count > 0 ? $"Buy   {cost:N0}" : "Buy basket");
        }

        private static string Wait(long seconds) =>
            seconds >= 3600 ? $"{seconds / 3600}h {seconds % 3600 / 60}m" : seconds >= 60 ? $"{seconds / 60}m {seconds % 60}s" : $"{seconds}s";

        private TextMeshProUGUI _pmcLevel, _pmcXp;
        private Image _pmcFill;
        private float _pmcShown = -1f;

        // The bar eases up to the PMC's XP (a buy shows as the bar filling, a level gone up as it wraps round)
        private void UpdatePmc()
        {
            if (_pmcFill == null)
                return;
            EFT.Profile profile = SPT.Reflection.Utils.ClientAppUtils.GetMainApp()?.GetClientBackEndSession()?.Profile;
            if (profile?.Info == null)
                return;
            float target = profile.Info.Experience;
            if (_pmcShown < 0f || _pmcShown > target)
                _pmcShown = target;
            _pmcShown = Mathf.MoveTowards(_pmcShown, target, Mathf.Max(800f, (target - _pmcShown) * 2.5f) * Time.unscaledDeltaTime);
            int exp = Mathf.RoundToInt(_pmcShown);
            int level = EFT.ProfileInfo.GetLevel(exp);
            int from = EFT.ProfileInfo.GetExperience(level), to = EFT.ProfileInfo.GetExperience(level + 1);
            bool top = to <= from;
            float frac = top ? 1f : Mathf.Clamp01((exp - from) / (float)(to - from));
            _pmcLevel.text = $"PMC LEVEL {level}";
            _pmcXp.text = top ? $"{exp:N0} XP" : $"{exp - from:N0} / {to - from:N0} XP";
            _pmcFill.rectTransform.sizeDelta = new Vector2(580f * frac, 16f);
        }

        private void UpdateShop()
        {
            UpdatePmc();
            UpdateBasket();
            foreach (var (b, s, stockText) in _shopButtons)
            {
                ZombiesLab.Stock st = ZombiesLab.StockOf(s.Id);
                stockText.text = s.Limit <= 0 ? "any number" : st == null ? "" : st.Left > 0 ? $"{st.Left} of {s.Limit} left" : $"back in {Wait(ZombiesLab.WaitLeft(st))}";
            }
            if (_item == null)
                return;
            ZombiesLab.Stock now = ZombiesLab.StockOf(_item.Id);
            _sStock.text = _item.Limit <= 0 ? "Buy as many as you like" : now == null ? "" : now.Left > 0
                ? $"{now.Left} of {_item.Limit} left · Dr. K restocks every {(_item.Period >= 60 ? $"{_item.Period / 60}h" : $"{_item.Period}m")}"
                : $"Sold out · back in {Wait(ZombiesLab.WaitLeft(now))}";
        }

        // ---------- Pop-ups ----------

        private void Confirm(string title, string body, string yes, Action onYes)
        {
            CloseConfirm();
            _confirm = Popup(title, body);
            ZButton y = ZombiesUi.Button(_confirm.Find("Window"), "Yes", yes, 24f, () =>
            {
                CloseConfirm();
                onYes();
            });
            y.ClickSound = "select";
            ((RectTransform)y.transform).Place(new Vector2(0.5f, 0f), new Vector2(1f, 0f), new Vector2(-12f, 24f), new Vector2(240f, 56f));
            ZButton n = ZombiesUi.Button(_confirm.Find("Window"), "No", "Cancel", 24f, CloseConfirm);
            n.ClickSound = "back";
            ((RectTransform)n.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(12f, 24f), new Vector2(240f, 56f));
        }

        private void Notice(string title, string body)
        {
            CloseConfirm();
            _confirm = Popup(title, body);
            ZButton ok = ZombiesUi.Button(_confirm.Find("Window"), "Ok", "OK", 24f, CloseConfirm);
            ok.ClickSound = "back";
            ((RectTransform)ok.transform).Place(new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(240f, 56f));
        }

        private RectTransform Popup(string title, string body)
        {
            RectTransform dim = ZombiesUi.Img(_root, "Popup", null, new Color(0f, 0f, 0f, 0.6f), false, true).rectTransform.Fill();
            RectTransform w = ZombiesUi.PanelWithShadow(dim, "Window", ZombiesUi.Window, 0.75f);
            w.Place(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700f, 300f));
            TextMeshProUGUI t = ZombiesUi.Text(w, "Title", title, 30f, ZombiesUi.Red, TextAlignmentOptions.Center, true, 3f);
            t.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -20f), new Vector2(660f, 42f));
            TextMeshProUGUI b = ZombiesUi.Text(w, "Body", body, 22f, ZombiesUi.Ink, TextAlignmentOptions.Center);
            b.enableWordWrapping = true;
            b.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -80f), new Vector2(640f, 120f));
            ZombiesUi.Sound("open");
            return dim;
        }

        private void CloseConfirm()
        {
            if (_confirm != null)
                Destroy(_confirm.gameObject);
            _confirm = null;
        }

        // ---------- Every frame ----------

        private void Update()
        {
            ZombiesLab.Pump();
            if (!Open)
                return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                ZombiesUi.EscUsedAt = Time.unscaledTime;
                Back();
            }
            if (_bg.texture != _scene.Texture)
                _bg.texture = _scene.Texture;
            // The points count to their new value
            long target = ZombiesLab.Points ?? ZombiesXp.Balance ?? -1;
            if (target >= 0)
            {
                _shownPoints = _shownPoints < 0f ? target : Mathf.MoveTowards(_shownPoints, target, Mathf.Max(30f, Mathf.Abs(target - _shownPoints) * 4f) * Time.unscaledDeltaTime);
                _points.text = Mathf.RoundToInt(_shownPoints).ToString("N0");
            }
            if (ZombiesLab.Version != _seenVersion)
            {
                _seenVersion = ZombiesLab.Version;
                Refresh();
            }
            bool overMachine = (_page == Page.Perks || _page == Page.Pap) && !_treeOpen && _confirm == null && _scene.Hovered(Input.mousePosition);
            _prompt.color = overMachine ? Gold : ZombiesUi.Ink;
            if (_treeOpen)
                UpdateCard();
            // Utility: hovering or picking another grenade shows it
            if (_page == Page.Utility)
            {
                ZombiesLab.Node look = _hovered ?? _selected;
                string want = look != null && look.Kind == "pick" ? look.Id
                    : ZombiesLab.Active("util_semtex") ? "util_semtex" : ZombiesLab.Active("util_flash") ? "util_flash" : "util_frag";
                if (want != _lethalShown)
                    ShowLethal();
            }
            if (_page == Page.Shop)
                UpdateShop();
        }

        // ---------- Art ----------

        public static Sprite Art(string name)
        {
            if (ArtCache.TryGetValue(name, out Sprite s) && s != null)
                return s;
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", name + ".png");
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            if (File.Exists(file))
                tex.LoadImage(File.ReadAllBytes(file));
            s = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            ArtCache[name] = s;
            return s;
        }

        /// <summary>A click on something that isn't a button (the room).</summary>
        private sealed class Clickable : MonoBehaviour, IPointerClickHandler
        {
            public Action Click;

            public void OnPointerClick(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Left)
                    Click?.Invoke();
            }
        }

        /// <summary>
        /// One hexagon: its glow, its face, its edge, its icon, and a lock over it while locked. It breathes when within
        /// reach, bursts gold when unlocked, shakes when refused.
        /// </summary>
        private sealed class HexNode : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
        {
            public enum Look { Locked, Reachable, Owned, Dim, Off }

            public RectTransform Rect;
            public ZombiesLab.Node Node;
            public Action Clicked, Entered, Exited;
            private Image _glow, _face, _ring, _icon, _lock;
            private Look _look;
            private Color _accent = Color.white;
            private bool _over;
            private float _burst = -10f, _shake = -10f, _hover;
            private readonly List<(RectTransform rt, Vector2 dir, float speed)> _sparks = new List<(RectTransform, Vector2, float)>();

            public static HexNode Make(Transform parent, string icon, float size)
            {
                RectTransform rt = ZombiesUi.Rect(parent, "Hex " + icon);
                rt.sizeDelta = new Vector2(size, size);
                HexNode h = rt.gameObject.AddComponent<HexNode>();
                h.Rect = rt;
                h._glow = ZombiesUi.Img(rt, "Glow", Art("hex_glow"), new Color(1f, 1f, 1f, 0f), false);
                h._glow.rectTransform.Fill(-size * 0.18f, -size * 0.18f, -size * 0.18f, -size * 0.18f);
                h._face = ZombiesUi.Img(rt, "Face", Art("hex_fill"), Color.white, false, true);
                h._face.rectTransform.Fill();
                h._face.alphaHitTestMinimumThreshold = 0f;
                h._ring = ZombiesUi.Img(rt, "Ring", Art("hex_ring"), Color.white, false);
                h._ring.rectTransform.Fill();
                h._icon = ZombiesUi.Img(rt, "Icon", Art("icons/" + (icon ?? "star")), Color.white, false);
                h._icon.rectTransform.Fill(size * 0.28f, size * 0.28f, size * 0.28f, size * 0.28f);
                h._lock = ZombiesUi.Img(rt, "Lock", Art("icons/lock"), Color.white, false);
                h._lock.rectTransform.Place(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-size * 0.12f, size * 0.1f), new Vector2(size * 0.26f, size * 0.26f));
                return h;
            }

            public void SetLook(Look look, Color accent)
            {
                _look = look;
                _accent = accent;
            }

            public void Celebrate(bool big)
            {
                _burst = Time.unscaledTime;
                if (!big)
                    return;
                // Sparks flying out
                for (int i = 0; i < 16; i++)
                {
                    float a = i * Mathf.PI * 2f / 16f + UnityEngine.Random.Range(-0.15f, 0.15f);
                    Image s = ZombiesUi.Img(transform.parent, "Spark", Art("dot"), _accent, false);
                    s.rectTransform.anchorMin = s.rectTransform.anchorMax = Rect.anchorMin;
                    s.rectTransform.anchoredPosition = Rect.anchoredPosition;
                    s.rectTransform.sizeDelta = Vector2.one * UnityEngine.Random.Range(8f, 16f);
                    _sparks.Add((s.rectTransform, new Vector2(Mathf.Cos(a), Mathf.Sin(a)), UnityEngine.Random.Range(160f, 320f)));
                }
            }

            public void Shake() => _shake = Time.unscaledTime;

            public void OnPointerClick(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Left)
                    Clicked?.Invoke();
            }

            public void OnPointerEnter(PointerEventData e)
            {
                _over = true;
                ZombiesUi.Sound("hover");
                Entered?.Invoke();
            }

            public void OnPointerExit(PointerEventData e)
            {
                _over = false;
                Exited?.Invoke();
            }

            private void OnDestroy()
            {
                foreach (var (rt, _, _) in _sparks)
                    if (rt != null)
                        Destroy(rt.gameObject);
            }

            private void Update()
            {
                float t = Time.unscaledTime, dt = Time.unscaledDeltaTime;
                _hover = Mathf.MoveTowards(_hover, _over ? 1f : 0f, dt * 8f);
                float since = t - _burst;
                float pop = since < 0.6f ? Mathf.Sin(since / 0.6f * Mathf.PI) * (1f - since / 0.6f) : 0f;
                float shake = t - _shake < 0.35f ? Mathf.Sin((t - _shake) * 70f) * 7f * (1f - (t - _shake) / 0.35f) : 0f;
                transform.localScale = Vector3.one * (1f + 0.07f * _hover + 0.45f * pop);
                Rect.localRotation = Quaternion.Euler(0f, 0f, shake);
                float breathe = 0.5f + 0.5f * Mathf.Sin(t * 2.6f);
                Color face, ring, icon, glow;
                bool locked = false;
                switch (_look)
                {
                    case Look.Locked:
                        face = new Color(0.09f, 0.09f, 0.1f, 0.92f);
                        ring = new Color(0.35f, 0.35f, 0.36f, 0.7f);
                        icon = new Color(0.4f, 0.4f, 0.42f, 0.7f);
                        glow = Color.clear;
                        locked = true;
                        break;
                    case Look.Reachable:
                        face = new Color(0.13f, 0.12f, 0.12f, 0.95f);
                        ring = Color.Lerp(new Color(0.75f, 0.75f, 0.75f), Color.white, breathe);
                        icon = new Color(0.82f, 0.82f, 0.82f);
                        glow = new Color(1f, 1f, 1f, 0.12f + 0.18f * breathe);
                        locked = true;
                        break;
                    case Look.Owned:
                        face = Color.Lerp(new Color(0.12f, 0.1f, 0.07f, 0.97f), _accent * 0.35f + new Color(0f, 0f, 0f, 0.97f), 0.5f);
                        ring = _accent;
                        icon = Color.white;
                        glow = new Color(_accent.r, _accent.g, _accent.b, 0.35f + 0.15f * breathe);
                        break;
                    case Look.Dim:
                        face = new Color(0.1f, 0.09f, 0.08f, 0.9f);
                        ring = new Color(_accent.r, _accent.g, _accent.b, 0.35f);
                        icon = new Color(0.55f, 0.55f, 0.55f, 0.7f);
                        glow = Color.clear;
                        break;
                    default:
                        face = new Color(0.12f, 0.12f, 0.13f, 0.95f);
                        ring = new Color(0.8f, 0.8f, 0.8f, 0.8f);
                        icon = new Color(0.75f, 0.75f, 0.75f);
                        glow = Color.clear;
                        break;
                }
                // The burst: a white flash fading to the settled look
                float flash = since < 0.8f ? 1f - since / 0.8f : 0f;
                _face.color = Color.Lerp(face, new Color(1f, 1f, 1f, face.a), flash * 0.6f);
                _ring.color = Color.Lerp(ring, Color.white, flash);
                _icon.color = icon;
                _glow.color = new Color(glow.r, glow.g, glow.b, Mathf.Max(glow.a, flash * 0.9f) + 0.15f * _hover);
                _lock.gameObject.SetActive(locked);
                for (int i = _sparks.Count - 1; i >= 0; i--)
                {
                    var (rt, dir, speed) = _sparks[i];
                    if (rt == null || since > 0.9f)
                    {
                        if (rt != null)
                            Destroy(rt.gameObject);
                        _sparks.RemoveAt(i);
                        continue;
                    }
                    rt.anchoredPosition += dir * speed * dt;
                    Image img = rt.GetComponent<Image>();
                    img.color = new Color(_accent.r, _accent.g, _accent.b, 1f - since / 0.9f);
                }
            }
        }
    }
}
