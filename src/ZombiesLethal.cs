using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The lethal grenade picked in Dr. K's Lab's Utility (user, 2026-11-26: "make sure grenades chosen in utility change in
    /// game too and their bottom right icons"). The grenade stays an M67 underneath (its throw, its sync); what it is comes
    /// from its thrower's pick: Frag (the M67 as it is), Semtex (the original's Semtex, sticks where it lands, a full
    /// blast), Flash (EFT's Model 7290 flashbang look: no blast, every zombie in the flash frozen a few seconds; nobody is
    /// blinded). Widow's Wine always wins (its Widow's grenades: ZombiesWidow). Each game tells the others its pick
    /// (channel "zm_lethal").
    /// </summary>
    internal static class ZombiesLethal
    {
        public enum Kind : byte { Frag = 0, Semtex = 1, Flash = 2 }

        private const string Channel = "zm_lethal";
        public const string FlashTpl = "619256e5f8af2c1a4e1f5d92";
        // Wider and longer (user, 2026-11-27: "small radius and barely freeze the zombies"): was 9 m, 4.5 s; then 13 m, 6 s
        // was too much (user, 2026-11-27: "radius is way too big now the freeze works but lasts too long")
        // 10 m was still too wide (user, 2026-11-28: "flash nade affect area still too large")
        private const float FlashReach = 6f, FlashHold = 3.5f;

        private static readonly Dictionary<string, Kind> Others = new Dictionary<string, Kind>();
        private static Kind _told = (Kind)255;
        private static float _nextTell;
        private static GameObject _flashModel;
        private static bool _flashLoading;

        /// <summary>Our own pick (the Lab's Utility).</summary>
        public static Kind Mine => ZombiesLab.Active("util_semtex") ? Kind.Semtex : ZombiesLab.Active("util_flash") ? Kind.Flash : Kind.Frag;

        /// <summary>The thrower's pick.</summary>
        public static Kind Of(string profileId)
        {
            string me = Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
            if (profileId == null || profileId == me)
                return Mine;
            return Others.TryGetValue(profileId, out Kind k) ? k : Kind.Frag;
        }

        public static void Start()
        {
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                if (!string.IsNullOrEmpty(from) && data != null && data.Length > 0)
                    Others[from] = (Kind)data[0];
            });
            ZombiesPlugin.Instance.StartCoroutine(Announce());
        }

        public static void Clear() => Others.Clear();

        private static IEnumerator Announce()
        {
            var wait = new WaitForSeconds(0.5f);
            while (true)
            {
                yield return wait;
                if (!ZombiesMatch.Active)
                {
                    _told = (Kind)255;
                    continue;
                }
                bool wantFlash = Mine == Kind.Flash || Others.Values.Contains(Kind.Flash);
                if (wantFlash && _flashModel == null && !_flashLoading)
                    ZombiesPlugin.Instance.StartCoroutine(LoadFlash());
                if (!ZombiesNet.Online)
                    continue;
                Kind k = Mine;
                if (k == _told && Time.time < _nextTell)
                    continue;
                _told = k;
                _nextTell = Time.time + 10f;
                ZombiesNet.SendMod(Channel, new[] { (byte)k });
            }
        }

        // The flashbang's look: EFT's Model 7290, loaded once and kept switched off to copy from
        private static IEnumerator LoadFlash()
        {
            _flashLoading = true;
            Item item = Singleton<ItemFactory>.Instantiated ? Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), FlashTpl, null) : null;
            if (item == null)
                yield break;
            GameObject made = null;
            yield return BoxGuns.MakeItemModel(item, go => made = go);
            if (made != null)
            {
                made.SetActive(false);
                _flashModel = made;
            }
        }

        /// <summary>The look a thrown M67 takes: null to stay an M67.</summary>
        public static GameObject LookFor(Kind k) => k == Kind.Semtex ? ZombiesAssets.Model("zm_semtex") : k == Kind.Flash ? _flashModel : null;

        /// <summary>
        /// A flashbang going off (every game): a white burst and its bang; on the game that runs the zombies (the host, or
        /// solo), every zombie in the flash that can see it is frozen where it stands.
        /// </summary>
        public static void Flash(Vector3 at)
        {
            try
            {
                var go = new GameObject("Zombies_Flashbang");
                go.transform.position = at + Vector3.up * 0.3f;
                Light l = go.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, 0.97f, 0.9f);
                l.range = 14f;
                l.intensity = 9f;
                go.AddComponent<Fade>();
                ZombiesSounds.At("zm_lightning_flash_#", at, 1f, 60f);
            }
            catch
            {
                // The freeze matters more than the look
            }
            int held = 0;
            bool runs = !ZombiesNet.Online || ZombiesNet.IsHost;
            GameWorld world = Singleton<GameWorld>.Instance;
            Vector3 centre = at + Vector3.up * 0.4f;
            foreach (Player z in world?.AllAlivePlayersList.Where(p => ZombiesTeam.IsZombie(p)).ToList() ?? new List<Player>())
            {
                Vector3 head = z.Transform.position + Vector3.up * 1.5f, chest = z.Transform.position + Vector3.up * 1.0f;
                // In the flash: its head or its chest in sight of it (a sandbag or a sill hid the head alone)
                if (Vector3.Distance(centre, head) > FlashReach
                    || Physics.Linecast(centre, head, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore)
                    && Physics.Linecast(centre, chest, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                    continue;
                // Dazed where it stands (user, 2026-11-27: "stunning zombies in place with a freeze anim"): the pack's roar,
                // reeling, played over the hold on every game (the hold itself is the host's)
                ZombieAnimPlayer anim = z.GetComponent<ZombieAnimPlayer>();
                if (anim != null && !anim.Crawling)
                    anim.PlayOnce("Roar", 6.07f / FlashHold);
                if (!runs)
                    continue;
                if (z.AIData?.BotOwner is BotOwner bot)
                {
                    ZombiesShock.Daze(bot, FlashHold);
                    held++;
                }
            }
            ZombiesDebug.Log($"flashbang at {at}: {held} zombie(s) frozen {FlashHold} s");
        }

        private class Fade : MonoBehaviour
        {
            private float _t;

            private void Update()
            {
                _t += Time.deltaTime;
                Light l = GetComponent<Light>();
                if (l != null)
                    l.intensity = Mathf.Lerp(9f, 0f, _t / 0.45f);
                if (_t > 0.5f)
                    Destroy(gameObject);
            }
        }
    }
}
