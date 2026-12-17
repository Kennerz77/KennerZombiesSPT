using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original's frag grenades, as M67s in the rig (G throws one, EFT's own throw). Everyone starts with 2. Each new round
    /// adds 2, up to 4 (user, 2026-11-11: was back up to 2), the wall buy and Max Ammo fill to 4. In a zombies
    /// match the M67 goes off 2 s after it leaves the hand (EFT's own fuse is 5 s from the pin). Never Pack-a-Punched.
    /// Their icons sit left of the ammo counter, one per grenade.
    /// </summary>
    internal static class ZombiesGrenades
    {
        public const string M67 = "58d3db5386f77426186285a0";
        // Compared as an id, not as text: TemplateId.ToString() made a new string for every item looked at (2026-12-16)
        private static readonly MongoID M67Id = new MongoID(M67);
        public static bool IsM67(Item item) => item != null && item.TemplateId == M67Id;
        /// <summary>The wall buy's What for grenades (in the editor's wall buy list).</summary>
        public const string WallId = "m67_grenades";
        public const int Start = 2, PerRound = 2;

        /// <summary>Grenades carried at most: 4, PHD Flopper's Demolitionist one more.</summary>
        public static int Most => 4 + ZombiesPerkTree.ExtraGrenades;
        /// <summary>the original's fuse: 5 s from the pin coming out (held in the hand it cooks; ZombiesQuickGrenade).</summary>
        public const float FuseSeconds = 5f;

        /// <summary>A flashbang's fuse from leaving the hand (it never cooks).</summary>
        public const float FlashFuse = 2f;

        /// <summary>A Semtex's (and a Widow's grenade's) fuse from the hand, and what's left once it sticks (user, 2026-11-26: "the fuse time was so long").</summary>
        public const float SemtexFuse = 3f, SemtexStuck = 1.5f;

        // The last Semtex blasts (where, when): their damage is cut (ZombiesHealth.BoDamage)
        private static readonly List<(Vector3 at, float time, float k)> SemtexBlasts = new List<(Vector3, float, float)>();

        /// <summary>A Semtex (or Widow's grenade: <paramref name="widow"/>) went off here: its blast's damage is cut.</summary>
        public static void SemtexBlew(Vector3 at, bool widow = false)
        {
            SemtexBlasts.RemoveAll(b => Time.time - b.time > 1f);
            SemtexBlasts.Add((at, Time.time, widow ? WidowDamage : SemtexDamage));
        }

        /// <summary>The damage share of a sticky grenade's blast that hit here just now (within 10 m, the last half second), or 1.</summary>
        public static float StickyShare(Vector3 hitPoint)
        {
            foreach (var b in SemtexBlasts)
                if (Time.time - b.time < 0.5f && (b.at - hitPoint).sqrMagnitude < 100f)
                    return b.k;
            return 1f;
        }

        /// <summary>A Semtex's blast against a frag's (user, 2026-11-26: "weaker than m67s since they ... stick").</summary>
        public const float SemtexDamage = 0.6f;

        /// <summary>A Widow's grenade's blast (user, 2026-11-30: "widows wine nades can do a bit more dmg from the explosion").</summary>
        public const float WidowDamage = 0.85f;

        public static float FuseLeft(Grenade g) => g?.WeaponSource == null ? 0f : g.WeaponSource.GetExplDelay - TimeSpent(g);

        public static void SetFuseLeft(Grenade g, float left)
        {
            if (g?.WeaponSource != null)
                TimeSpent(g) = Mathf.Max(0f, g.WeaponSource.GetExplDelay - left);
        }

        /// <summary>A thrown M67 that's its thrower's flashbang (not a Widow's grenade, which wins).</summary>
        public static bool IsFlash(Grenade g) =>
            g?.WeaponSource != null && IsM67(g.WeaponSource) && !ZombiesWidow.IsWidow(g)
            && ZombiesLethal.Of(g.ProfileId) == ZombiesLethal.Kind.Flash;

        /// <summary>The picture a thrown grenade shows (the indicator): Widow's, the flashbang's, or the M67's.</summary>
        public static Texture2D PictureOf(Grenade g)
        {
            // Widow's grenade and Semtex: the same sticky grenade (user, 2026-11-30: "indicator for widows wine grenade should
            // be the semtex one we have")
            if (g != null && ZombiesWidow.IsWidow(g) && WidowPicture != null)
                return WidowPicture;
            if (g != null && IsM67(g.WeaponSource) && ZombiesLethal.Of(g.ProfileId) == ZombiesLethal.Kind.Semtex && SemtexPicture != null)
                return SemtexPicture;
            if (IsFlash(g))
            {
                if (_flashPicture == null && !_flashIconLoading)
                    ZombiesPlugin.Instance.StartCoroutine(MakeIcons(ZombiesLethal.FlashTpl, true));
                return _flashPicture ?? _picture;
            }
            return _picture;
        }

        private static bool _patched;
        private static bool _iconLoading;

        public static void Patch(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            harmony.Patch(AccessTools.Method(typeof(Grenade), nameof(Grenade.StartTimer)),
                prefix: new HarmonyMethod(typeof(ZombiesGrenades), nameof(ShortFuse)));
            harmony.Patch(AccessTools.PropertyGetter(typeof(ThrowWeap), nameof(ThrowWeap.FragmentsCount)),
                postfix: new HarmonyMethod(typeof(ZombiesGrenades), nameof(NoShrapnel)));
            harmony.Patch(AccessTools.Method(typeof(Grenade), nameof(Grenade.InvokeBlowUpEvent)),
                prefix: new HarmonyMethod(typeof(ZombiesGrenades), nameof(Blast)));
        }

        // No shrapnel in a zombies match: EFT's explosion reads the fragment count off the grenade (ThrowWeap) for its
        // fragments, so none fly. The bang, the flash, the smoke and the shake stay.
        private static void NoShrapnel(ref int __result)
        {
            if (ZombiesMatch.Active)
                __result = 0;
        }

        // The original's frag instead (an M67's damage is all shrapnel, it has no blast of its own): on the thrower's own game,
        // every zombie within the radius with nothing solid in between takes the original damage, full close in, less to the edge
        // (ZombiesHealth's "Grenade damage" settings). Only zombies: no friendly fire. The hits and kills are the
        // thrower's (EFT damage from them, through ZombiesRules/ZombiesHealth like a shot: 10 points a zombie hit).
        private static void Blast(Grenade __instance)
        {
            try
            {
                if (!ZombiesMatch.Active || __instance?.WeaponSource == null)
                    return;
                // Frag grenades only (by their template's own count: the item's reads 0 here); flashes and smokes do nothing.
                // A flashbang and a Widow's grenade are M67s underneath: never this blast (the flashbang did a frag's damage
                // instead of stunning: user, 2026-11-27; the Widow's has its own light blast)
                if (!(__instance.WeaponSource.Template is ThrowWeapTemplate template) || template.FragmentsCount <= 0
                    || IsFlash(__instance) || ZombiesWidow.IsWidow(__instance))
                    return;
                GameWorld world = Singleton<GameWorld>.Instance;
                Player me = world?.MainPlayer;
                if (me == null || __instance.ProfileId != me.ProfileId)
                    return;
                IObserverToPlayerBridge thrower = world.GetAlivePlayerBridgeByProfileID(me.ProfileId);
                Vector3 at = __instance.transform.position + Vector3.up * 0.3f;
                // The monkey's blast reaches half as far again (it's meant to take the crowd round it)
                bool monkey = ZombiesMonkey.Is(__instance.WeaponSource);
                float radius = ZombiesHealth.GrenadeRadius * (monkey ? 1.5f : 1f) * ZombiesPerkTree.BlastReach;
                int hit = 0;
                // The monkey draws the whole horde onto itself, so its blast took every zombie at once (round 55, user
                // 2026-11-27: "it should do some damage kill maybe a few but not all ... make some crawlers"). Past the
                // rounds where a grenade kills outright anyway, only the few nearest it die; the rest are hurt (at most
                // three quarters of a fresh zombie, less further out), and the blast's survivors may lose their legs
                int monkeyKills = monkey ? Random.Range(2, 5) : int.MaxValue;
                float full = ZombiesHealth.Full;
                var targets = world.AllAlivePlayersList.Where(p => ZombiesTeam.IsZombie(p)).ToList()
                    .OrderBy(p => Vector3.Distance(at, p.Transform.position)).ToList();
                foreach (Player zombie in targets)
                {
                    if (zombie.HealthController == null || !zombie.HealthController.IsAlive)
                        continue;
                    Vector3 chest = zombie.Transform.position + Vector3.up * 1.1f;
                    float d = Vector3.Distance(at, chest);
                    if (d > radius || Physics.Linecast(at, chest, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                        continue;
                    float bo = Mathf.Lerp(ZombiesHealth.GrenadeNear, ZombiesHealth.GrenadeFar, Mathf.InverseLerp(1f, radius, d));
                    if (monkey)
                    {
                        if (monkeyKills > 0)
                        {
                            monkeyKills--;
                            bo = Mathf.Max(bo, full * 1.1f);
                        }
                        else
                            bo = Mathf.Min(bo, full * Mathf.Lerp(0.75f, 0.2f, Mathf.InverseLerp(1f, radius, d)));
                    }
                    var info = new DamageInfo
                    {
                        DamageType = EDamageType.Explosion,
                        Damage = ZombiesHealth.ExplosionEft(bo),
                        Direction = (chest - at).normalized,
                        HitPoint = chest,
                        HitNormal = (at - chest).normalized,
                        MasterOrigin = at,
                        Player = thrower,
                        Weapon = __instance.WeaponSource,
                        BodyPartColliderType = EBodyPartColliderType.RibcageUp,
                    };
                    ZombiesRules.HitZombie(zombie, info);
                    hit++;
                }
                ZombiesDebug.Log($"grenade blast at {at}: {hit} zombie(s) hit");
                // Too close to your own grenade: a slap without PHD Flopper
                ZombiesPhd.SelfBlast(me, at, "grenade");
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies grenades: the blast failed ({e.Message})");
            }
        }

        private static readonly AccessTools.FieldRef<Grenade, float> TimeSpent = AccessTools.FieldRefAccess<Grenade, float>("_timeSpent");

        /// <summary>This thrown grenade goes off now (EFT's own blow-up: the explosion, then it's gone).</summary>
        public static void Detonate(Grenade g)
        {
            if (g == null)
                return;
            try
            {
                g.InvokeBlowUpEvent();
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies: a grenade wouldn't go off ({e.Message})");
            }
            // Gone after the bang, whatever EFT does with it
            if (g != null)
                Object.Destroy(g.gameObject, 0.1f);
        }

        // The thrown grenade's timer runs what's left of the fuse after the time held: set so 2 s are left
        private static void ShortFuse(Grenade __instance)
        {
            if (!ZombiesMatch.Active || __instance?.WeaponSource == null)
                return;
            // The Cymbal Monkey: its own look, sounds and lure, and a fuse as long as its song (it may run past the
            // M67's own delay, so the time spent starts below zero)
            string thrower = __instance.ProfileId;
            bool mine = thrower == null || thrower == Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
            if (ZombiesMonkey.Is(__instance.WeaponSource))
            {
                // No fuse of its own: it goes off when its song ends (ZombiesMonkey.Detonate); held in the hand it never cooks
                if (mine)
                    ZombiesQuickGrenade.TakeCooked();
                ZombiesMonkey.Thrown(__instance);
                TimeSpent(__instance) = -100000f;
                return;
            }
            if (__instance.WeaponSource.TemplateId.ToString() != M67)
                return;
            ZombiesGrenadeIndicator.Thrown(__instance);
            // A Widow's grenade looks like the original's (its Semtex)
            ZombiesWidow.Dress(__instance);
            // A flashbang (Utility's Lights Out): 2 s after it leaves the hand, never cooked (user, 2026-11-26)
            if (IsFlash(__instance))
            {
                if (mine)
                    ZombiesQuickGrenade.TakeCooked();
                TimeSpent(__instance) = Mathf.Max(0f, __instance.WeaponSource.GetExplDelay - FlashFuse);
                return;
            }
            // A Semtex or a Widow's grenade: its own short fuse, never cooked; shorter again once it sticks (ZombiesWidow)
            if (ZombiesWidow.IsWidow(__instance) || ZombiesLethal.Of(thrower) == ZombiesLethal.Kind.Semtex)
            {
                if (mine)
                    ZombiesQuickGrenade.TakeCooked();
                TimeSpent(__instance) = Mathf.Max(0f, __instance.WeaponSource.GetExplDelay - SemtexFuse);
                return;
            }
            // What's left of the 5 s: all of it from a tap, less what it cooked in the hand (thrown on 4: it goes off a
            // second after leaving the hand)
            // Fika: every game runs its own copy of a throw, the host's included; the thrower sends how long it was
            // held (a teammate's cooked grenade ran the whole fuse on the host: user, 2026-11-09)
            float cooked = 0f;
            // Held until the key was let go, plus the throw's own swing since then (it burns fuse too: without it a
            // cooked grenade went off a little late, user 2026-11-09)
            if (thrower != null && Cooks.TryGetValue(thrower, out var c) && Time.time - c.at < 2.5f)
                cooked = c.cooked + (Time.time - c.at);
            if (mine)
            {
                float here = ZombiesQuickGrenade.TakeCooked();
                if (cooked <= 0f)
                    cooked = here;
            }
            float left = Mathf.Max(0.05f, FuseSeconds - cooked);
            TimeSpent(__instance) = Mathf.Max(0f, __instance.WeaponSource.GetExplDelay - left);
        }

        // How long each player's last grenade was held before it left the hand (theirs from ZombiesNet)
        private static readonly System.Collections.Generic.Dictionary<string, (float cooked, float at)> Cooks =
            new System.Collections.Generic.Dictionary<string, (float, float)>();

        /// <summary>This player let a cooked grenade go: kept for its throw here, and sent to the others' copies.</summary>
        public static void Released(float cooked)
        {
            string me = Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
            if (me == null || cooked <= 0f)
                return;
            Cooks[me] = (cooked, Time.time);
            ZombiesNet.Cook(cooked);
        }

        public static void CookRemote(string from, float cooked) => Cooks[from] = (cooked, Time.time);

        // The HUD's grenade and monkey counts, read again 5 times a second (only what's drawn: the rules count fresh)
        private static int _hudGrenades, _hudMonkeys;
        private static float _hudCountedAt = -1f;
        private static Player _hudCountedFor;

        private static void HudCounts(Player player)
        {
            if (player == _hudCountedFor && Time.unscaledTime < _hudCountedAt + 0.2f)
                return;
            _hudCountedFor = player;
            _hudCountedAt = Time.unscaledTime;
            // One pass for both counts, no LINQ (two LINQ passes made about 70 KB of garbage 5 times a second, 2026-12-16)
            _hudGrenades = _hudMonkeys = 0;
            var equipment = player?.InventoryController?.Inventory?.Equipment;
            if (equipment == null)
                return;
            foreach (Item item in equipment.GetAllItems())
            {
                if (IsM67(item))
                    _hudGrenades++;
                else if (ZombiesMonkey.Is(item))
                    _hudMonkeys++;
            }
        }

        public static int Count(Player player)
        {
            var equipment = player?.InventoryController?.Inventory?.Equipment;
            if (equipment == null)
                return 0;
            int count = 0;
            foreach (Item item in equipment.GetAllItems())
                if (IsM67(item))
                    count++;
            return count;
        }

        /// <summary>M67s taken away until the player has at most <paramref name="most"/>, then filled up to it.</summary>
        public static void TrimTo(Player player, int most)
        {
            if (player?.InventoryController == null)
                return;
            foreach (Item g in player.InventoryController.Inventory.Equipment.GetAllItems().Where(IsM67).Skip(most).ToList())
            {
                try
                {
                    var removed = ItemManipulator.Remove(g, player.InventoryController, false, true);
                    if (removed.Succeeded)
                        ZombiesItems.Removed(player.InventoryController, removed, g);
                }
                catch (System.Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies: a grenade wasn't taken back ({e.Message})");
                }
            }
            FillTo(player, most);
        }

        /// <summary>Grenades given until the player has <paramref name="upTo"/> (none taken away).</summary>
        public static void FillTo(Player player, int upTo)
        {
            if (player?.InventoryController != null)
                ZombiesPlugin.Instance.StartCoroutine(Fill(player, upTo));
        }

        private static IEnumerator Fill(Player player, int upTo)
        {
            int need = upTo - Count(player);
            if (need <= 0)
                yield break;
            Item[] nades = Enumerable.Range(0, need).Select(_ => Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), M67, null)).Where(i => i != null).ToArray();
            // The model loaded first, or the throw has nothing to show
            yield return ZombiesItems.LoadModels(nades);
            InventoryController inventory = player.InventoryController;
            int given = 0;
            foreach (Item nade in nades)
            {
                ItemAddress place = ZombiesItems.FindGrid(inventory, nade);
                if (place == null || !ZombiesItems.Add(inventory, nade, place, out _))
                    break;
                given++;
            }
            ZombiesDebug.Log($"grenades: +{given} = {Count(player)}");
        }

        /// <summary>
        /// The M67's models loaded on every game at match start, so a teammate's grenade can be added here (and its
        /// quick throw shown) the moment it arrives: they used to arrive only after their models had loaded, and a throw
        /// in that gap gave Fika's "Could not find item" on the others (ZombiesNet.AddWhenLoaded).
        /// </summary>
        public static void Preload()
        {
            Item sample = Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), M67, null);
            if (sample != null)
                ZombiesPlugin.Instance.StartCoroutine(ZombiesItems.LoadModels(sample));
        }

        /// <summary>
        /// A new round: 2 more, up to 4. With Widow's Wine: up to 2 Widow's grenades only (more come only from Widow's
        /// Kisses: user, 2026-11-26)
        /// </summary>
        public static void NewRound()
        {
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                return;
            if (ZombiesPerks.Has("widow"))
                FillTo(me, Mathf.Max(Count(me), WidowPerRound));
            else
                FillTo(me, Mathf.Min(Most, Count(me) + PerRound));
        }

        private static int WidowPerRound => ZombiesPerkTree.WidowPerRound;
        private static Texture2D _widowPicture;
        private static bool _widowLooked;

        /// <summary>
        /// Widow's Wine's grenade icon: BO3's sticky grenade (data\hud\ww_grenade.png, hud_icon_sticky_grenade), or null.
        /// The Semtex shares it (user, 2026-11-30, later: "the semtex and widows can share the same icon and model").
        /// </summary>
        public static Texture2D WidowPicture
        {
            get
            {
                if (!_widowLooked)
                {
                    _widowLooked = true;
                    _widowPicture = HudPicture("ww_grenade.png");
                }
                return _widowPicture;
            }
        }

        /// <summary>The Semtex's icon: Widow's Wine's sticky grenade (one icon for both).</summary>
        public static Texture2D SemtexPicture
        {
            get
            {
                // One icon and one model for the Semtex and Widow's grenade (user, 2026-11-30: "the semtex and widows can
                // share the same icon and model"); zm_semtex_icon.png is no longer used
                return WidowPicture;
            }
        }

        private static Texture2D HudPicture(string name)
        {
            string file = System.IO.Path.Combine(ZombiesPlugin.Dir, "hud", name);
            if (!System.IO.File.Exists(file))
                return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            return t.LoadImage(System.IO.File.ReadAllBytes(file)) ? t : null;
        }

        // ---------- Their icons ----------

        /// <summary>
        /// The original's grenade slots left of the ammo count: 4 outlines, and in each slot filled, the M67 itself (its model,
        /// photographed once).
        /// </summary>
        public static void Draw(Player player, float right, float bottom, float s)
        {
            if (_picture == null || _outline == null)
            {
                if (!_iconLoading)
                    ZombiesPlugin.Instance.StartCoroutine(MakeIcons(M67, false));
                return;
            }
            HudCounts(player);
            int n = _hudGrenades;
            // With Widow's Wine they're the original's Widow's Wine grenades: its sticky grenade icon (user, 2026-11-26);
            // else the Utility pick's: Semtex the same sticky icon, the flashbang its own
            ZombiesLethal.Kind kind = ZombiesLethal.Mine;
            Texture2D sticky = ZombiesPerks.Has("widow") ? WidowPicture : kind == ZombiesLethal.Kind.Semtex ? SemtexPicture : null;
            bool widow = sticky != null;
            bool flash = !widow && kind == ZombiesLethal.Kind.Flash && _flashPicture != null;
            if (!widow && kind == ZombiesLethal.Kind.Flash && _flashPicture == null && !_flashIconLoading)
                ZombiesPlugin.Instance.StartCoroutine(MakeIcons(ZombiesLethal.FlashTpl, true));
            Texture2D picture = widow ? sticky : flash ? _flashPicture : _picture, outline = widow ? sticky : flash ? _flashOutline : _outline;
            float h = 46f * s, w = widow ? h : h * picture.width / Mathf.Max(1f, picture.height), gap = 3f * s;
            Color before = GUI.color;
            for (int i = 0; i < Most; i++)
            {
                // Filled from the count outwards
                var r = new Rect(right - (i + 1) * (w + gap), bottom - h, w, h);
                bool full = i < n;
                GUI.color = new Color(0f, 0f, 0f, full ? 0.6f : widow ? 0.15f : 0.35f);
                GUI.DrawTexture(new Rect(r.x + 2f * s, r.y + 2f * s, r.width, r.height), full ? picture : outline);
                GUI.color = full ? Color.white : new Color(1f, 1f, 1f, widow ? 0.2f : 0.55f);
                GUI.DrawTexture(r, full ? picture : outline);
            }
            // The tactical (Cymbal Monkeys) left of the grenades: its three slots, each the monkey's picture or outline
            // Kept once you've had them this life, an outline for each one thrown 
            int monkeys = _hudMonkeys;
            if (monkeys > 0 || ZombiesMonkey.HadThisLife)
            {
                if (_monkeyPicture == null && !_monkeyLoading)
                    MakeMonkeyIcons();
                if (_monkeyPicture != null)
                {
                    float mh = h * 1.05f, mw = mh * _monkeyPicture.width / Mathf.Max(1f, _monkeyPicture.height);
                    float left = right - Most * (w + gap) - 10f * s;
                    for (int i = 0; i < ZombiesMonkey.Carry; i++)
                    {
                        var r = new Rect(left - (i + 1) * (mw + gap), bottom - mh, mw, mh);
                        bool full = i < monkeys;
                        GUI.color = new Color(0f, 0f, 0f, full ? 0.6f : 0.35f);
                        GUI.DrawTexture(new Rect(r.x + 2f * s, r.y + 2f * s, r.width, r.height), full ? _monkeyPicture : _monkeyOutline);
                        GUI.color = full ? Color.white : new Color(1f, 1f, 1f, 0.55f);
                        GUI.DrawTexture(r, full ? _monkeyPicture : _monkeyOutline);
                    }
                }
            }
            GUI.color = before;
        }

        private static Texture2D _monkeyPicture, _monkeyOutline;
        private static bool _monkeyLoading;

        // The original's own HUD icon for the monkey (hud/zm_monkey_icon.png) and an outline cut
        // from its shape; without the file, the monkey's model (zombies.bundle) photographed front on, as the M67's
        private static void MakeMonkeyIcons()
        {
            _monkeyLoading = true;
            try
            {
                string file = System.IO.Path.Combine(ZombiesPlugin.Dir, "hud", "zm_monkey_icon.png");
                if (System.IO.File.Exists(file))
                {
                    var icon = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (ImageConversion.LoadImage(icon, System.IO.File.ReadAllBytes(file)))
                    {
                        icon.filterMode = FilterMode.Bilinear;
                        // White, not the original's cyan (user 2026-11-09): each pixel's brightest channel as grey, lifted, so
                        // the monkey's shading stays and it sits with the white grenade pictures
                        Color32[] px = icon.GetPixels32();
                        for (int i = 0; i < px.Length; i++)
                        {
                            byte v = (byte)Mathf.Min(255, Mathf.Max(px[i].r, Mathf.Max(px[i].g, px[i].b)) * 1.15f + 20f);
                            px[i] = new Color32(v, v, v, px[i].a);
                        }
                        icon.SetPixels32(px);
                        icon.Apply();
                        _monkeyPicture = icon;
                        // An empty slot: the picture itself, dark and faint (user, 2026-11-16: the outline was "a weird
                        // shape"; the monkey's own edge, backpack and cymbals and all, is a round blob at this size)
                        _monkeyOutline = Ghost(icon, 0.4f, 0.32f);
                        return;
                    }
                    Object.Destroy(icon);
                }
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies: monkey HUD icon unread ({e.Message})");
            }
            GameObject prefab = ZombiesAssets.Model("zm_monkey");
            if (prefab == null)
                return;
            GameObject model = Object.Instantiate(prefab);
            model.transform.SetPositionAndRotation(new Vector3(0f, -500f, 0f), Quaternion.identity);
            model.GetComponentInChildren<Animator>()?.Play("rest", 0, 0f);
            Texture2D shot = ZombiesChalk.Silhouette(model, Vector3.forward, Vector3.up, 96);
            Object.Destroy(model);
            if (shot == null)
                return;
            (_monkeyPicture, _monkeyOutline) = PictureAndOutline(shot);
            Object.Destroy(shot);
        }

        /// <summary>A picture darkened (<paramref name="light"/>) and faded (<paramref name="opacity"/>), the same size.</summary>
        private static Texture2D Ghost(Texture2D picture, float light, float opacity)
        {
            Color32[] px = picture.GetPixels32();
            for (int i = 0; i < px.Length; i++)
                px[i] = new Color32((byte)(px[i].r * light), (byte)(px[i].g * light), (byte)(px[i].b * light), (byte)(px[i].a * opacity));
            Texture2D t = Make(picture.width, picture.height, px);
            t.filterMode = FilterMode.Bilinear;
            return t;
        }

        private static (Texture2D picture, Texture2D outline) PictureAndOutline(Texture2D shot)
        {
            Color32[] src = CropToSolid(shot.GetPixels32(), shot.width, shot.height, 2, out int w, out int h);
            var solid = new bool[src.Length];
            var picture = new Color32[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                solid[i] = src[i].a > 5;
                float k = solid[i] ? 1.25f / Mathf.Sqrt(src[i].a / 255f) : 0f;
                picture[i] = new Color32((byte)Mathf.Min(255f, src[i].r * k), (byte)Mathf.Min(255f, src[i].g * k), (byte)Mathf.Min(255f, src[i].b * k), (byte)(solid[i] ? 255 : 0));
            }
            var outline = new Color32[src.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool any = false, all = true;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            bool on = xx >= 0 && yy >= 0 && xx < w && yy < h && solid[yy * w + xx];
                            any |= on;
                            all &= on;
                        }
                    outline[y * w + x] = new Color32(255, 255, 255, (byte)(any && !all ? 255 : 0));
                }
            return (Make(w, h, picture), Make(w, h, outline));
        }

        private static Texture2D _picture, _outline;

        /// <summary>The M67's picture (the HUD's filled grenade), once it's made; null until then.</summary>
        public static Texture2D Picture => _picture;

        // The M67's own model, side on: its picture (textured, unlit) and its outline
        private static Texture2D _flashPicture, _flashOutline;
        private static bool _flashIconLoading;

        private static IEnumerator MakeIcons(string tpl, bool flash)
        {
            if (flash)
                _flashIconLoading = true;
            else
                _iconLoading = true;
            Item nade = Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), tpl, null);
            if (nade == null)
                yield break;
            GameObject model = null;
            yield return BoxGuns.MakeItemModel(nade, go => model = go);
            if (model == null)
                yield break;
            model.transform.SetPositionAndRotation(new Vector3(0f, -500f, 0f), Quaternion.identity);
            Texture2D shot = ZombiesChalk.Silhouette(model, Vector3.right, Vector3.up, 96);
            Object.Destroy(model);
            if (shot == null)
                yield break;
            Color32[] src = CropToSolid(shot.GetPixels32(), shot.width, shot.height, 2, out int w, out int h);
            var solid = new bool[src.Length];
            var picture = new Color32[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                solid[i] = src[i].a > 5;
                // Blended onto clear, the colour came out times its alpha: undone, a touch brighter for the HUD
                float k = solid[i] ? 1.25f / Mathf.Sqrt(src[i].a / 255f) : 0f;
                picture[i] = new Color32((byte)Mathf.Min(255f, src[i].r * k), (byte)Mathf.Min(255f, src[i].g * k), (byte)Mathf.Min(255f, src[i].b * k), (byte)(solid[i] ? 255 : 0));
            }
            var outline = new Color32[src.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool any = false, all = true;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            bool on = xx >= 0 && yy >= 0 && xx < w && yy < h && solid[yy * w + xx];
                            any |= on;
                            all &= on;
                        }
                    outline[y * w + x] = new Color32(255, 255, 255, (byte)(any && !all ? 255 : 0));
                }
            if (flash)
            {
                _flashPicture = Make(w, h, picture);
                _flashOutline = Make(w, h, outline);
            }
            else
            {
                _picture = Make(w, h, picture);
                _outline = Make(w, h, outline);
            }
            Object.Destroy(shot);
        }

        /// <summary>
        /// The photo cut down to the grenade's own pixels plus a small border, so the icon fills its HUD slot whatever
        /// the photo's framing (the chalk framing change of 2026-11-13 left the M67 tiny in a mostly empty picture:
        /// user, 2026-11-15).
        /// </summary>
        private static Color32[] CropToSolid(Color32[] px, int w, int h, int pad, out int cw, out int ch)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[y * w + x].a > 5)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < 0)
            {
                cw = w;
                ch = h;
                return px;
            }
            // A clear border all round (the outline needs a pixel outside the shape)
            cw = maxX - minX + 1 + pad * 2;
            ch = maxY - minY + 1 + pad * 2;
            var outPx = new Color32[cw * ch];
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                    outPx[(y - minY + pad) * cw + (x - minX + pad)] = px[y * w + x];
            return outPx;
        }

        private static Texture2D Make(int w, int h, Color32[] px)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }
    }
}
