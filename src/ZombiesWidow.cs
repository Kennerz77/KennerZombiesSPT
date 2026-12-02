using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Widow's Wine, as in the original (user, 2026-11-30, from the Widow's Wine videos in 2_References\Codz\widows_wine):
    /// - Slapped while you have a grenade (at most every 15 s): one of them spurts a web from you that holds every zombie
    ///   within 8 m (about 20 s as in the original, the Lab's Sticky Situation longer; slowed to a crawl but never stopped,
    ///   slow to swing), your screen flashing red with web wisps.
    /// - Your hand grenades (M67s only: never the monkey or shells) are Widow's grenades: the Semtex model with a glowing
    ///   see-through inside and a yellowish-white light (ZombiesSemtexLook), sticky, flashing without beeps, the Semtex's
    ///   indicator; they explode (a little harder than a Semtex) and web the zombies that live through it.
    /// - Your knife glows green and webs the zombie it hits (no grenade spent).
    /// - Every web is faint grey strands (a burst where it goes off, one floating round each zombie), shown on every game; a Widow's Kiss (ZombiesPowerUps) drops off
    ///   webbed kills more than others and gives a grenade back. Round starts give up to 2.
    /// </summary>
    internal static class ZombiesWidow
    {
        // A slap's web, then a long wait before the next (user, 2026-11-30: "zombies slapping you (with big delay) costs a
        // grenade to spurt web"; was 1.5 s)
        // The web holds as long as the original's, about 20 s, and all but freezes them (user, 2026-11-30: "slow zombies for
        // same amount of time as in bo3 ... slows their movement speed a lot like a lot a lot basically freezing them and
        // slows their slaps down massively"; was 5 s at 0.3 pace since 2026-11-27)
        private const float Reach = 8f, Hold = 20f, SlapGap = 15f;
        /// <summary>A webbed zombie's pace (of its own), as far as EFT goes down: it walks at no less than about 1.2 m/s
        /// whatever pace it's given, so on this alone webbed zombies weren't slowed at all (measured 2026-12-01).</summary>
        public const float Slow = 0.06f;
        // So each step of a webbed zombie's own walking is cut to this: about 0.27 m/s, always moving
        private const float StepShare = 0.22f;
        /// <summary>A webbed crawler's speed, of its own.</summary>
        public const float CrawlSlow = 0.3f;
        /// <summary>How fast a webbed zombie goes when our own code walks it (m/s).</summary>
        public const float WalkSpeed = 0.3f;
        /// <summary>How much longer a webbed zombie waits between swings.</summary>
        public const float SlapSlow = 4f;
        private static readonly Dictionary<BotOwner, float> Until = new Dictionary<BotOwner, float>();
        private static float _lastBurst = -100f;
        private static bool _patched;

        /// <summary>The host: out of its web (a zombie that has been Turned).</summary>
        internal static void Free(BotOwner z)
        {
            if (z != null)
                Until.Remove(z);
        }

        public static bool Webbed(BotOwner z) => z != null && Until.TryGetValue(z, out float t) && Time.time < t;

        // The host: how much likelier a Widow's Kiss is off this webbed zombie (Kiss of Death: the web's thrower's own pick)
        private static readonly Dictionary<BotOwner, float> KissBoost = new Dictionary<BotOwner, float>();

        /// <summary>The Widow's Kiss chance factor for this webbed zombie (2 when its web's thrower has Kiss of Death).</summary>
        public static float KissFactor(BotOwner z) => z != null && KissBoost.TryGetValue(z, out float k) ? k : 1f;

        /// <summary>Wrapped in a web on this game (every game sees the webs; only the host holds the zombies).</summary>
        public static bool Cocooned(Player body) => body != null && Cocoons.TryGetValue(body, out GameObject c) && c != null && c.activeInHierarchy;

        public static void Patch(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            harmony.Patch(AccessTools.Method(typeof(Grenade), nameof(Grenade.InvokeBlowUpEvent)),
                prefix: new HarmonyMethod(typeof(ZombiesWidow), nameof(GrenadeWeb)));
            harmony.Patch(AccessTools.Method(typeof(Grenade), nameof(Grenade.OnCollisionEnter)),
                postfix: new HarmonyMethod(typeof(ZombiesWidow), nameof(Semtex)));
            harmony.Patch(AccessTools.Method(typeof(MovementContext), nameof(MovementContext.DirectApplyMotion)),
                prefix: new HarmonyMethod(typeof(ZombiesWidow), nameof(ShortStep)));
            // Who has Widow's Wine on the other games: their M67s are Widow's grenades here too (no blast, the web comes
            // over from their game)
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                if (string.IsNullOrEmpty(from) || data == null || data.Length == 0)
                    return;
                if (data[0] == 1)
                    Others.Add(from);
                else
                    Others.Remove(from);
            });
            ZombiesPlugin.Instance.StartCoroutine(Announce());
        }

        // Every body's step as EFT is about to move it (the host's zombies; up and down is left alone, so they still fall)
        private static void ShortStep(Player ____player, ref Vector3 motion)
        {
            if (Until.Count == 0 || !ZombiesMatch.Active || !Webbed(____player?.AIData?.BotOwner))
                return;
            motion.x *= StepShare;
            motion.z *= StepShare;
        }

        // ---------- Who has it (user, 2026-11-26: only the hand grenades of a player with the perk turn into Widow's) ----------

        private const string Channel = "zm_widow";
        private static readonly HashSet<string> Others = new HashSet<string>();
        private static bool _toldHave;
        private static float _nextTell;

        // Every half second: our own perk told to the others when it changes (and again now and then, for late joiners)
        private static System.Collections.IEnumerator Announce()
        {
            var wait = new WaitForSeconds(0.5f);
            while (true)
            {
                yield return wait;
                try
                {
                    if (!ZombiesMatch.Active || !ZombiesNet.Online)
                    {
                        _toldHave = false;
                        continue;
                    }
                    bool have = ZombiesPerks.Has("widow");
                    if (have != _toldHave || (have && Time.time >= _nextTell))
                    {
                        _toldHave = have;
                        _nextTell = Time.time + 10f;
                        ZombiesNet.SendMod(Channel, new[] { (byte)(have ? 1 : 0) });
                    }
                }
                catch
                {
                }
            }
        }

        // A thrown M67 of a player with Widow's Wine (never the monkey or another throwable; shells aren't Grenades)
        /// <summary>A Widow's grenade (its thrower has Widow's Wine, or picked Semtex).</summary>
        internal static bool IsWidow(Grenade g) => g != null && IsWidowNade(g, out _);

        /// <summary>A teammate has Widow's Wine (their grenades are Widow's here).</summary>
        internal static bool HasWidow(string profileId) => profileId != null && Others.Contains(profileId);

        private static bool IsWidowNade(Grenade g, out bool mine)
        {
            mine = false;
            if (g == null || g.WeaponSource?.TemplateId.ToString() != ZombiesGrenades.M67)
                return false;
            string me = Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
            mine = g.ProfileId == me;
            return mine ? ZombiesPerks.Has("widow") : Others.Contains(g.ProfileId);
        }

        public static void Clear()
        {
            Until.Clear();
            KissBoost.Clear();
            Others.Clear();
            foreach (GameObject c in Cocoons.Values)
                if (c != null)
                    Object.Destroy(c);
            Cocoons.Clear();
        }

        /// <summary>A zombie's slap on the local player: with Widow's Wine and a grenade, the web.</summary>
        public static void Slapped(Player player)
        {
            if (!ZombiesMatch.Active || !ZombiesPerks.Has("widow") || Time.time - _lastBurst < SlapGap)
                return;
            InventoryController inventory = player?.InventoryController;
            EFT.InventoryLogic.Item nade = inventory?.Inventory.Equipment.GetAllItems().FirstOrDefault(i => i.TemplateId.ToString() == ZombiesGrenades.M67);
            if (nade == null)
            {
                // Black Widow: a web anyway, grenade or not (8 s between)
                if (ZombiesPerkTree.BlackWidow && Time.time - _lastBurst >= 8f && player != null)
                {
                    _lastBurst = Time.time;
                    ScreenWave();
                    Web(((Component)player).transform.position, "Black Widow");
                }
                return;
            }
            var removed = EFT.InventoryLogic.ItemManipulator.Remove(nade, inventory, false, true);
            if (!removed.Succeeded)
                return;
            ZombiesItems.Removed(inventory, removed, nade);
            _lastBurst = Time.time;
            ScreenWave();
            Web(((Component)player).transform.position, "slapped");
        }

        // A Widow's grenade going off: no explosion (user, 2026-11-26: "no actual explosion, just the web and the slowing,
        // less damaging than a regular one"). The thrower's game webs the zombies round it (sent to everyone) and lands a
        // light blast on them; every game skips EFT's own effect and damage and lets the grenade go
        private static bool GrenadeWeb(Grenade __instance)
        {
            try
            {
                if (!ZombiesMatch.Active)
                    return true;
                if (!IsWidowNade(__instance, out bool mine))
                {
                    // A flashbang (Utility's Lights Out): no blast, the zombies in the flash frozen
                    if (__instance.WeaponSource?.TemplateId.ToString() == ZombiesGrenades.M67 && ZombiesLethal.Of(__instance.ProfileId) == ZombiesLethal.Kind.Flash)
                    {
                        ZombiesLethal.Flash(__instance.transform.position);
                        __instance.OnExplosion();
                        return false;
                    }
                    // A Semtex: EFT's blast, but weaker than a frag's (it sticks: user, 2026-11-26) (ZombiesHealth)
                    if (__instance.WeaponSource?.TemplateId.ToString() == ZombiesGrenades.M67 && ZombiesLethal.Of(__instance.ProfileId) == ZombiesLethal.Kind.Semtex)
                        ZombiesGrenades.SemtexBlew(__instance.transform.position);
                    return true;
                }
                // It explodes (a Semtex's blast: EFT's own, weaker than a frag's, on every game), then the thrower's game
                // webs the zombies that lived through it, a beat later (sent to everyone). The original's Widow's grenade is
                // "a sticky explosive" whose survivors are webbed (user, 2026-11-30, the Widow's Wine video; it was web-only
                // with a quarter blast since 2026-11-26)
                Vector3 at = __instance.transform.position;
                ZombiesGrenades.SemtexBlew(at, widow: true);
                if (mine)
                    ZombiesPlugin.Instance.StartCoroutine(WebAfterBlast(at));
                return true;
            }
            catch
            {
                // Never in the way of the explosion
                return true;
            }
        }

        /// <summary>
        /// A thrown Widow's grenade shown as the original's (zombies.bundle zm_semtex: BO3's wpn_t7_grenade_zmb_semtex_world),
        /// the M67's own model hidden. Left as an M67 if the bundle has no Semtex yet.
        /// </summary>
        public static void Dress(Grenade g)
        {
            try
            {
                if (!ZombiesMatch.Active || g == null || g.WeaponSource?.TemplateId.ToString() != ZombiesGrenades.M67 || g.transform.Find("Zombies_Semtex") != null)
                    return;
                // Widow's Wine's own grenade: the original's Semtex (the one in the hand too: user, 2026-11-30 "not holding a
                // semtex in hand with widows wine?"; told apart from the Utility Semtex by its HUD icon); else the thrower's
                // Utility pick (Semtex, the flashbang; Frag stays an M67)
                bool widow = IsWidowNade(g, out _);
                GameObject prefab = widow ? ZombiesAssets.Model("zm_semtex") : ZombiesLethal.LookFor(ZombiesLethal.Of(g.ProfileId));
                if (prefab == null)
                    return;
                Renderer[] own = g.GetComponentsInChildren<Renderer>(true);
                // Measured on the grenade body only: the M67's model also holds a 19 cm mining kit peg and a 26 cm wire
                // (found 2026-11-30 in the hands), which made every size off
                Renderer[] body = own.Where(r =>
                {
                    string n = r.name.ToLowerInvariant();
                    return (n.Contains("m67") || n.Contains("grenade")) && !n.Contains("wire") && !n.Contains("ring");
                }).ToArray();
                if (body.Length == 0)
                    body = own;
                Bounds b = body.Length > 0 ? body[0].bounds : new Bounds(g.transform.position, Vector3.one * 0.1f);
                foreach (Renderer r in body)
                    b.Encapsulate(r.bounds);
                foreach (Renderer r in own)
                    r.forceRenderingOff = true;
                GameObject look = Object.Instantiate(prefab, g.transform, false);
                look.name = "Zombies_Semtex";
                look.SetActive(true);
                foreach (Collider c in look.GetComponentsInChildren<Collider>(true))
                    Object.Destroy(c);
                // Sized to the M67 it stands in for (its longest side), centred on it
                Renderer[] mine = look.GetComponentsInChildren<Renderer>(true);
                if (mine.Length > 0)
                {
                    Bounds m = mine[0].bounds;
                    foreach (Renderer r in mine)
                        m.Encapsulate(r.bounds);
                    // As big as a fist and glowing green, as in the original (user, 2026-11-30: at 0.6 of the M67 it "looked
                    // like an m67"; 2026-11-26 had asked for it "much smaller" than the old full-size stand-in)
                    bool sticky = widow || prefab == ZombiesAssets.Model("zm_semtex");
                    float want = Mathf.Min(Mathf.Max(b.size.x, b.size.y, b.size.z) * (sticky ? ZombiesSemtexLook.SizeOfM67 : 1f), 0.15f),
                        have = Mathf.Max(m.size.x, m.size.y, m.size.z);
                    if (want > 0.01f && have > 0.0001f)
                        look.transform.localScale *= want / have;
                    m = mine[0].bounds;
                    foreach (Renderer r in mine)
                        m.Encapsulate(r.bounds);
                    look.transform.position += b.center - m.center;
                    if (widow)
                        ZombiesSemtexLook.Widow(look, want);
                }
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"widow's grenade look: {e.Message}");
            }
        }

        // The web a beat after the blast: the zombies it killed aren't wrapped
        private static System.Collections.IEnumerator WebAfterBlast(Vector3 at)
        {
            yield return new WaitForSeconds(0.12f);
            if (ZombiesMatch.Active)
                Web(at, "grenade");
        }

        // Semtex: your grenade sticks where it first lands, blinking red till it goes
        private static void Semtex(Grenade __instance, Collision collision)
        {
            try
            {
                // Only a Widow's grenade (an M67 thrown with the perk), never the monkey or anything else thrown
                if (!ZombiesMatch.Active || collision?.collider == null || __instance.GetComponent<Stuck>() != null
                    || __instance.WeaponSource?.TemplateId.ToString() != ZombiesGrenades.M67)
                    return;
                bool widow = IsWidowNade(__instance, out bool mine);
                bool semtex = !widow && ZombiesLethal.Of(__instance.ProfileId) == ZombiesLethal.Kind.Semtex;
                if (!widow && !semtex)
                    return;
                __instance.SetKinematic(true);
                // A teammate's Widow's grenade sticks on this game too (it rolled on, looking like a loose M67: user,
                // 2026-11-30); only the thrower's game shortens its fuse, the web comes over from theirs
                __instance.gameObject.AddComponent<Stuck>().Init(collision.collider.transform, collision.GetContact(0).point, mine || semtex, widow);
            }
            catch
            {
            }
        }

        private class Stuck : MonoBehaviour
        {
            private Transform _on;
            private Vector3 _local;
            private Quaternion _turn;
            private Light _blink;
            // The blinking speeds up to the blast, a beep with each blink (the original's Semtex)
            private float _from, _until, _nextBlink;
            private bool _lit;

            // A Widow's grenade flashes yellowish white with no beeps; a Semtex flashes red and beeps (user, 2026-11-30)
            private bool _widow;

            public void Init(Transform on, Vector3 at, bool setFuse, bool widow)
            {
                _widow = widow;
                _on = on;
                transform.position = at;
                _local = on.InverseTransformPoint(at);
                _turn = Quaternion.Inverse(on.rotation) * transform.rotation;
                // No collider while it rides a zombie: carried inside its body, it shoved the zombie sideways (user,
                // 2026-11-26: "it sent the zombies gliding sideways")
                foreach (Collider c in GetComponentsInChildren<Collider>(true))
                    c.enabled = false;
                // Stuck: not long left
                Grenade g = GetComponent<Grenade>();
                float left = setFuse ? Mathf.Min(ZombiesGrenades.FuseLeft(g), ZombiesGrenades.SemtexStuck) : ZombiesGrenades.SemtexStuck;
                if (setFuse && g != null && left > 0f)
                    ZombiesGrenades.SetFuseLeft(g, left);
                _from = Time.time;
                _until = Time.time + Mathf.Max(0.3f, left);
                var go = new GameObject("Zombies_SemtexBlink");
                go.transform.SetParent(transform, false);
                _blink = go.AddComponent<Light>();
                _blink.type = LightType.Point;
                _blink.color = widow ? ZombiesSemtexLook.WidowLight : new Color(1f, 0.1f, 0.05f);
                _blink.range = 1.5f;
                ZombiesSounds.At("zm_ww_web_#", at, 0.5f, 15f);
            }

            private void LateUpdate()
            {
                if (_on != null)
                {
                    transform.position = _on.TransformPoint(_local);
                    transform.rotation = _on.rotation * _turn;
                }
                if (_blink != null && Time.time >= _nextBlink)
                {
                    float near = Mathf.Clamp01((Time.time - _from) / Mathf.Max(0.1f, _until - _from));
                    _lit = !_lit;
                    _blink.intensity = _lit ? 3.5f : 0f;
                    // Each blink on beeps; the gaps close in as it nears the blast
                    if (_lit && !_widow)
                        ZombiesSounds.At("zm_countdown_beep", transform.position, 0.55f, 18f);
                    _nextBlink = Time.time + Mathf.Lerp(0.22f, 0.04f, near) * (_lit ? 0.6f : 1f);
                }
            }

            // The pool takes the grenade back: no longer stuck
            private void OnDisable() => Destroy(this);

            private void OnDestroy()
            {
                if (_blink != null)
                    Destroy(_blink.gameObject);
            }
        }

        /// <summary>
        /// A teammate's web (ZombiesNet): the host holds the zombies, everyone sees the webs. Its reach, hold and Kiss of
        /// Death come from the thrower's own Lab picks (user, 2026-11-27: "perk upgrades to be individual not host based");
        /// a message without them (an older build) falls back to the plain web.
        /// </summary>
        public static void WebRemote(Vector3 at, float reach, float hold, float kiss) =>
            Web(at, "a teammate", reach > 0f ? reach : Reach, hold > 0f ? hold : Hold, kiss > 0f ? kiss : 1f);

        /// <summary>
        /// The knife with Widow's Wine (the original): the zombie it hit is webbed, alone (a 0.9 m web on it; costs no
        /// grenade). A beat after the hit, so a zombie the knife killed isn't wrapped.
        /// </summary>
        public static void KnifeWeb(Player zombie)
        {
            if (zombie == null)
                return;
            ZombiesPlugin.Instance.StartCoroutine(KnifeWebLater(zombie));
        }

        private static System.Collections.IEnumerator KnifeWebLater(Player zombie)
        {
            yield return new WaitForSeconds(0.15f);
            if (zombie == null || !zombie.HealthController.IsAlive || !ZombiesMatch.Active)
                yield break;
            Web(zombie.Transform.position, "knife", KnifeReach, ZombiesPerkTree.WebHold(Hold), ZombiesPerkTree.KissChance);
        }

        private const float KnifeReach = 0.9f;

        private static void Web(Vector3 at, string why) =>
            Web(at, why, ZombiesPerkTree.WebReach(Reach), ZombiesPerkTree.WebHold(Hold), ZombiesPerkTree.KissChance);

        private static void Web(Vector3 at, string why, float reach, float hold, float kiss)
        {
            int held = 0;
            ZombiesSounds.At("zm_ww_cocoon", at, 1f, 30f);
            if (!ZombiesNet.Headless)
                ZombiesPlugin.Instance.StartCoroutine(Burst(at, reach));
            // Only the host's game moves the zombies: it holds them, as long as the thrower's Sticky Situation says
            if (ZombiesNet.IsHost)
                foreach (BotOwner z in ZombiesRounds.Zombies.ToList())
                    if (z != null && !ZombiesAltAmmo.IsTurned(z) && Vector3.Distance(z.Position, at) <= reach)
                    {
                        Until[z] = Time.time + hold;
                        KissBoost[z] = kiss;
                        held++;
                    }
            // The webs on every zombie in reach, on everyone's game
            int webbed = 0;
            foreach (Player body in Singleton<GameWorld>.Instance.AllAlivePlayersList.Where(p => ZombiesTeam.IsZombie(p)).ToList())
                if (!ZombiesAltAmmo.Immune(body) && Vector3.Distance(body.Transform.position, at) <= reach)
                {
                    webbed++;
                    Cocoon(body, hold);
                    ZombiesSounds.At("zm_ww_web_#", body.Transform.position + Vector3.up, 0.9f, 25f);
                }
            // Your own web (a grenade or a slap, not a teammate's): the zombies it caught count for Spider's Web
            if (why != "a teammate" && ZombiesMatch.Active)
                ZombiesStats.Mine.WebFreezes += webbed;
            if (why != "a teammate")
                ZombiesNet.Web(at, reach, hold, kiss);
            ZombiesPlugin.Log.LogInfo($"Zombies: Widow's Wine web ({why}){(ZombiesNet.IsHost ? $", {held} zombie(s) held" : "")}");
        }

        // ---------- The burst: web flung out where it goes off (user, 2026-11-30: "widows wine nades arent firing out in a
        // cobweb blast"; only the caught zombies were wrapped) ----------

        // Two crossed web sheets thrown out flat over the ground and a dozen strands shooting out to the web's reach, all
        // in a quarter of a second, then fading over a second
        private static System.Collections.IEnumerator Burst(Vector3 at, float reach)
        {
            // The web left on the ground: a few metres at most, faint (at the web's full reach it lit the whole floor white)
            float size = Mathf.Clamp(reach * 0.45f, 1f, 3.5f);
            Vector3 ground = at;
            if (Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out RaycastHit floor, 2f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain"), QueryTriggerInteraction.Ignore))
                ground = floor.point;
            var root = new GameObject("Zombies_WebBurst");
            root.transform.position = ground + Vector3.up * 0.04f;
            var mats = new List<Material>();
            var sheets = new List<Transform>();
            for (int i = 0; i < 2; i++)
            {
                GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.Destroy(q.GetComponent<Collider>());
                q.transform.SetParent(root.transform, false);
                q.transform.localRotation = Quaternion.Euler(90f, i * 45f + Random.Range(0f, 30f), 0f);
                var m = new Material(Shader.Find("Sprites/Default")) { mainTexture = WebTexture, color = new Color(WebGrey.r, WebGrey.g, WebGrey.b, 0f) };
                m.mainTextureScale = new Vector2(0.25f, 1f);
                m.mainTextureOffset = new Vector2(Random.Range(0, 4) * 0.25f, 0f);
                var r = q.GetComponent<Renderer>();
                r.sharedMaterial = m;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mats.Add(m);
                sheets.Add(q.transform);
            }
            // The original's web strands (BO3 fxt_web_strands_02: four curly white wisps, one per quarter of the picture)
            // shooting out from the middle: each head flies out and slows, its tail follows a beat behind so the strand
            // stretches as it goes and trails, then they droop and fade (user, 2026-11-30: "the web should look like bo3s
            // with its anims like a web shooting out and spraying out in strands"; the video's grenade and slap waves)
            // Grey, see-through and fewer of them (user, 2026-12-01: "in bo3 the webs are more transparent and not as in
            // your face"; they were near white, solid, up to 30)
            int count = Mathf.Clamp(Mathf.RoundToInt(reach * 2.5f), 6, 18);
            var strandMats = new Material[4];
            for (int k = 0; k < 4; k++)
            {
                strandMats[k] = new Material(Shader.Find("Sprites/Default")) { mainTexture = StrandsTexture, mainTextureScale = new Vector2(0.25f, 1f), mainTextureOffset = new Vector2(k * 0.25f, 0f) };
                mats.Add(strandMats[k]);
            }
            var strands = new List<Strand>();
            Vector3 from = root.transform.position + Vector3.up * 0.3f;
            for (int i = 0; i < count; i++)
            {
                GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.Destroy(q.GetComponent<Collider>());
                q.name = "strand";
                q.transform.SetParent(root.transform, true);
                var r = q.GetComponent<Renderer>();
                r.sharedMaterial = strandMats[i % 4];
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                // Most go out low and wide, some climb (the original's sprays up over the zombies)
                float yaw = 360f * i / count + Random.Range(-8f, 8f);
                float pitch = Random.value < 0.6f ? Random.Range(0f, 15f) : Random.Range(15f, 55f);
                strands.Add(new Strand
                {
                    Quad = q.transform,
                    Dir = Quaternion.Euler(-pitch, yaw, 0f) * Vector3.forward,
                    Far = Mathf.Max(0.6f, reach * Random.Range(0.55f, 1f)),
                    Width = Mathf.Clamp(reach * 0.06f, 0.12f, 0.5f) * Random.Range(0.8f, 1.3f),
                    Lag = Random.Range(0.08f, 0.16f),
                    Long = Mathf.Clamp(reach * 0.16f, 0.45f, 1.4f) * Random.Range(0.8f, 1.2f),
                });
            }
            const float grow = 0.45f, stay = 0.35f, fade = 0.7f;
            for (float t = 0f; t < grow + stay + fade && root != null; t += Time.deltaTime)
            {
                float g = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / grow));
                float a = t < grow + stay ? 1f : 1f - (t - grow - stay) / fade;
                foreach (Transform s in sheets)
                    s.localScale = Vector3.one * Mathf.Max(0.05f, size * g);
                mats[0].color = mats[1].color = new Color(WebGrey.r, WebGrey.g, WebGrey.b, 0.15f * a);
                var strandColour = new Color(WebGrey.r, WebGrey.g, WebGrey.b, 0.4f * a);
                foreach (Material m in strandMats)
                    m.color = strandColour;
                Camera cam = Camera.main;
                foreach (Strand s in strands)
                {
                    float head = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / grow), 3f);
                    float tail = 1f - Mathf.Pow(1f - Mathf.Clamp01((t - s.Lag) / (grow + 0.25f)), 2f);
                    float droop = Mathf.Max(0f, t - grow) * 0.25f;
                    Vector3 h = from + s.Dir * (s.Far * head) + Vector3.down * droop;
                    Vector3 tl = from + s.Dir * (s.Far * 0.8f * tail) + Vector3.down * droop * 0.5f;
                    Vector3 along = h - tl;
                    float len = along.magnitude;
                    if (len < 0.02f)
                    {
                        s.Quad.localScale = Vector3.zero;
                        continue;
                    }
                    Vector3 axis = along / len;
                    // A wisp keeps its own shape (the picture's tiles are 1 wide by 2 tall): at most StrandLong, riding
                    // the head out; stretched over the whole reach it drew as long straight streaks (2026-11-30 test)
                    float drawn = Mathf.Min(len, s.Long);
                    Vector3 mid = h - axis * (drawn * 0.5f);
                    // Turned round its own line to face the camera
                    Vector3 toCam = cam != null ? cam.transform.position - mid : Vector3.up;
                    Vector3 face = Vector3.ProjectOnPlane(toCam, axis);
                    if (face.sqrMagnitude < 1e-6f)
                        face = Vector3.ProjectOnPlane(Vector3.up, axis);
                    s.Quad.SetPositionAndRotation(mid, Quaternion.LookRotation(-face.normalized, axis));
                    s.Quad.localScale = new Vector3(Mathf.Max(s.Width, drawn * 0.55f), drawn, 1f);
                }
                yield return null;
            }
            if (root != null)
                Object.Destroy(root);
            foreach (Material m in mats)
                Object.Destroy(m);
        }

        private class Strand
        {
            public Transform Quad;
            public Vector3 Dir;
            public float Far, Width, Lag, Long;
        }

        private static Texture2D _strandsTexture;

        // BO3's web strands (data\hud\ww_strands.png = fxt_web_strands_02 from the GrayWolf export): 4 tiles across
        private static Texture2D StrandsTexture
        {
            get
            {
                if (_strandsTexture != null)
                    return _strandsTexture;
                _strandsTexture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
                string file = System.IO.Path.Combine(ZombiesPlugin.Dir, "hud", "ww_strands.png");
                if (System.IO.File.Exists(file))
                    _strandsTexture.LoadImage(System.IO.File.ReadAllBytes(file));
                return _strandsTexture;
            }
        }

        // ---------- Slapped with Widow's Wine: the original's screen wave (the 2026-11-30 video: the screen flashes red and
        // white wisps sweep out from the middle across it, about a second) ----------

        private static float _waveAt = -100f;
        private static float[] _waveAngles;

        private static void ScreenWave()
        {
            _waveAt = Time.time;
            _waveAngles = new float[10];
            for (int i = 0; i < _waveAngles.Length; i++)
                _waveAngles[i] = 36f * i + Random.Range(-12f, 12f);
        }

        /// <summary>Drawn in the match's OnGUI: the slap wave over your screen while it plays.</summary>
        public static void DrawScreen()
        {
            float t = Time.time - _waveAt;
            const float all = 1.1f, out_ = 0.35f;
            if (t < 0f || t > all || _waveAngles == null || Event.current.type != EventType.Repaint)
                return;
            float w = Screen.width, h = Screen.height;
            Color before = GUI.color;
            Matrix4x4 matrix = GUI.matrix;
            // The red flash, gone by the end
            GUI.color = new Color(0.6f, 0.02f, 0.02f, 0.38f * (1f - t / all));
            GUI.DrawTexture(new Rect(0f, 0f, w, h), Texture2D.whiteTexture);
            // The wisps, each from near the middle out past the edge, turning a little as they go
            float go = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / out_), 3f);
            float a = t < out_ ? 1f : 1f - (t - out_) / (all - out_);
            GUI.color = new Color(WebGrey.r, WebGrey.g, WebGrey.b, 0.35f * a);
            var centre = new Vector2(w / 2f, h / 2f);
            float len = h * 0.6f, width = h * 0.28f;
            for (int i = 0; i < _waveAngles.Length; i++)
            {
                GUI.matrix = matrix;
                GUIUtility.RotateAroundPivot(_waveAngles[i] + 20f * go * (i % 2 == 0 ? 1f : -1f), centre);
                float from = h * 0.04f + h * 0.55f * go;
                GUI.DrawTextureWithTexCoords(new Rect(centre.x - width / 2f, centre.y - from - len, width, len),
                    StrandsTexture, new Rect((i % 4) * 0.25f, 0f, 0.25f, 1f));
            }
            GUI.matrix = matrix;
            GUI.color = before;
        }

        // ---------- The look: a strand of web floating round the zombie ----------

        private static readonly Color WebGrey = new Color(0.66f, 0.68f, 0.7f);
        private static readonly Dictionary<Player, GameObject> Cocoons = new Dictionary<Player, GameObject>();
        private static Texture2D _webTexture;
        private static Material _threadMat;

        // A loose tangle of fine grey see-through threads close round the body, spinning slowly and drifting up and down, with
        // a fainter one turning the other way. Compared with the reference videos on 2026-12-01: theirs are hair-fine, close
        // in and at all angles; the first version's three bands side by side, 0.5 m out and near level, read as hoops (user, 2026-12-01: "a spinning strand thats pretty grey and transparent floating
        // around the affected zombies"; it was two white sheets and six white wisps stuck on the body)
        private static void Cocoon(Player z, float hold)
        {
            Transform body = z != null ? ((Component)z).transform : null;
            if (body == null)
                return;
            if (Cocoons.TryGetValue(z, out GameObject old) && old != null)
                Object.Destroy(old);
            var root = new GameObject("Zombies_Web");
            root.transform.SetParent(body, false);
            var web = root.AddComponent<FloatingWeb>();
            web.Hold = hold;
            web.Main = Tangle(root.transform, 6, 0.34f);
            web.Faint = Tangle(root.transform, 4, 0.2f);
            Cocoons[z] = root;
            Object.Destroy(root, hold);
        }

        // Fine threads at all angles round the body, each part of a loop or a little more, wavering, both ends faded out.
        // Their shape never changes (only the tangle's turn and height: FloatingWeb)
        private static Transform Tangle(Transform root, int threads, float alpha)
        {
            if (_threadMat == null)
                _threadMat = new Material(Shader.Find("Sprites/Default"));
            var tangle = new GameObject("tangle").transform;
            tangle.SetParent(root, false);
            const int points = 26;
            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(WebGrey, 0f), new GradientColorKey(WebGrey, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(alpha, 0.3f), new GradientAlphaKey(alpha, 0.7f), new GradientAlphaKey(0f, 1f) });
            for (int n = 0; n < threads; n++)
            {
                var go = new GameObject("thread");
                go.transform.SetParent(tangle, false);
                LineRenderer line = go.AddComponent<LineRenderer>();
                line.useWorldSpace = false;
                line.sharedMaterial = _threadMat;
                line.colorGradient = fade;
                line.widthMultiplier = Random.Range(0.0025f, 0.005f);
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.positionCount = points;
                // Spread from the shins to the head; tighter round the legs than the shoulders and arms
                float height = Mathf.Lerp(0.35f, 1.55f, (n + Random.Range(0.2f, 0.8f)) / threads);
                float radius = Mathf.Lerp(0.25f, 0.35f, Mathf.InverseLerp(0.4f, 1.3f, height)) * Random.Range(0.92f, 1.12f);
                Quaternion tilt = Quaternion.Euler(Random.Range(-38f, 38f), Random.Range(0f, 360f), Random.Range(-38f, 38f));
                float turns = Random.Range(0.45f, 1.15f), wave = Random.Range(0f, 10f);
                for (int i = 0; i < points; i++)
                {
                    float k = i / (points - 1f);
                    float angle = k * turns * Mathf.PI * 2f;
                    float r = radius + 0.03f * Mathf.Sin(k * 11f + wave);
                    Vector3 p = tilt * new Vector3(Mathf.Cos(angle) * r, 0.04f * Mathf.Sin(k * 15f + wave), Mathf.Sin(angle) * r);
                    line.SetPosition(i, p + Vector3.up * height);
                }
            }
            return tangle;
        }

        // The strands' slow spin and drift; thin as the web lands and again as it goes
        private class FloatingWeb : MonoBehaviour
        {
            public float Hold;
            public Transform Main, Faint;
            private float _t, _drift;
            private LineRenderer[] _lines;
            private float[] _widths;

            private void Start()
            {
                _drift = Random.Range(0f, 10f);
                _lines = GetComponentsInChildren<LineRenderer>();
                _widths = _lines.Select(l => l.widthMultiplier).ToArray();
                Widen(0f);
            }

            private void Widen(float share)
            {
                for (int i = 0; i < _lines.Length; i++)
                    _lines[i].widthMultiplier = _widths[i] * share;
            }

            private void Update()
            {
                _t += Time.deltaTime;
                if (Main != null)
                {
                    Main.Rotate(0f, 70f * Time.deltaTime, 0f, Space.Self);
                    Main.localPosition = Vector3.up * (0.06f * Mathf.Sin(_t * 1.4f + _drift));
                }
                if (Faint != null)
                {
                    Faint.Rotate(0f, -45f * Time.deltaTime, 0f, Space.Self);
                    Faint.localPosition = Vector3.up * (0.08f * Mathf.Sin(_t * 1.1f + _drift + 2f));
                }
                float left = Hold - _t;
                if (_t < 0.6f || left < 1f)
                    Widen(Mathf.Min(Mathf.Clamp01(_t / 0.4f), Mathf.Clamp01(left / 0.8f)));
            }
        }

        private static Texture2D WebTexture
        {
            get
            {
                if (_webTexture != null)
                    return _webTexture;
                _webTexture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
                string file = System.IO.Path.Combine(ZombiesPlugin.Dir, "hud", "ww_web.png");
                if (System.IO.File.Exists(file))
                    _webTexture.LoadImage(System.IO.File.ReadAllBytes(file));
                return _webTexture;
            }
        }
    }
}
