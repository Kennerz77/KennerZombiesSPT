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
    /// The perks' strength and Dr. K's Lab upgrade trees in a match (user, 2026-11-27: "properly nerf perks as they are
    /// normally then the upgrades would make them their strongest ... then also build the functionality of them into the
    /// game"). A perk on its own is the original's; each upgrade bought in the Lab (data\lab.json) adds to it, only while
    /// the perk is held. Wonder weapons never get a perk's gun bonuses (user, 2026-11-27: "mule kicks reserve filler or
    /// stuff like that shouldnt affect wonder weapons"), except Double Tap's All Guns Blazing.
    ///
    /// The base perks:
    /// - Jugger-Nog: 100 more health (250, 150 without; ZombiesSlaps: a zombie's hit grows with the round). Speed Cola: reloads twice as fast, swaps half as fast again.
    /// - Double Tap Root Beer: a third more fire rate (no damage: the double damage is its Double Tap 2.0 upgrade).
    /// - Stamin-Up: 7% quicker on foot, sprints twice as long. Deadshot: 35% less spread.
    /// - Mule Kick: a third gun. Widow's Wine: webs (5 s, 8 m). PHD Flopper: no harm from your own blasts or falls.
    /// - Quick Revive: as before (solo self-revives, quicker team revives).
    /// </summary>
    internal static class ZombiesPerkTree
    {
        // ---------- What's on ----------

        /// <summary>An upgrade at work: in a match, its perk held, the upgrade bought (a capstone: picked).</summary>
        public static bool On(string perk, string node) => ZombiesMatch.Active && ZombiesLab.Active(node)
            && (perk == "revive" ? ZombiesDowned.HasQuickRevive() : ZombiesPerks.Has(perk));

        /// <summary>A Lab upgrade bought (and picked), whether its perk is held or not (Quick Revive's, which going down uses up).</summary>
        public static bool Bought(string node) => ZombiesMatch.Active && ZombiesLab.Active(node);

        private static Player Me => Singleton<GameWorld>.Instance?.MainPlayer;
        private static int Round => ZombiesRounds.Round;

        // ---------- Jugger-Nog ----------

        /// <summary>Seconds without a slap before your health comes back (4 base).</summary>
        public static float RegenDelay(float baseSeconds)
        {
            float s = baseSeconds;
            if (On("jugg", "jugg_t1"))
                s -= 1f;                     // Thick Skin: a second sooner
            if (On("jugg", "jugg_t2"))
                s /= 1.25f;                  // Iron Gut: 25% faster
            if (Time.time < _patchedUntil)
                s *= 0.5f;                   // Quick Revive's Patch Up, a while after getting up
            return Mathf.Max(0.8f, s);
        }

        /// <summary>Built Like a Tank: 50 more health on top of Jugger-Nog's 100.</summary>
        public static float ExtraHealth => On("jugg", "jugg_t4") ? 50f : 0f;

        private static int _shrugRound = -1, _wallRound = -1;

        /// <summary>Shrug It Off: the first slap each round does nothing.</summary>
        public static bool ShrugOff()
        {
            if (!On("jugg", "jugg_t3") || _shrugRound == Round)
                return false;
            _shrugRound = Round;
            ZombiesDebug.Log("perk tree: Shrug It Off took the round's first slap");
            return true;
        }

        /// <summary>Stone Wall: once a round, the slap that would down you knocks back every zombie round you instead.</summary>
        public static bool StoneWall(Player me)
        {
            if (me == null || !On("jugg", "jugg_capa") || _wallRound == Round)
                return false;
            _wallRound = Round;
            Knock(me.Transform.position, 4.5f, 2.5f, true);
            ZombiesPlugin.Log.LogInfo("Zombies perk tree: Stone Wall held off the down");
            return true;
        }

        /// <summary>
        /// Zombies round a spot reel (the pack's roar, on this game) and are held a moment (on the host, which moves them):
        /// Stone Wall's knock-back, Black Widow without a grenade.
        /// </summary>
        public static void Knock(Vector3 at, float radius, float seconds, bool roar)
        {
            if (roar)
                foreach (Player z in Singleton<GameWorld>.Instance?.AllAlivePlayersList.Where(p => ZombiesTeam.IsZombie(p)).ToList() ?? new List<Player>())
                    if (Vector3.Distance(z.Transform.position, at) <= radius)
                    {
                        ZombieAnimPlayer anim = z.GetComponent<ZombieAnimPlayer>();
                        if (anim != null && !anim.Crawling)
                            anim.PlayOnce("Roar", 6.07f / Mathf.Max(0.5f, seconds));
                    }
            ZombiesNet.HostDoQuiet(string.Format(System.Globalization.CultureInfo.InvariantCulture, "daze:{0:0.##},{1:0.##},{2:0.##},{3:0.##},{4:0.##}",
                at.x, at.y, at.z, radius, seconds));
        }

        /// <summary>The host: holds every zombie within reach of the spot ("daze:x,y,z,radius,seconds").</summary>
        public static void DazeHere(string args)
        {
            string[] p = args.Split(',');
            if (p.Length < 5)
                return;
            float F(int i) => float.Parse(p[i], System.Globalization.CultureInfo.InvariantCulture);
            var at = new Vector3(F(0), F(1), F(2));
            float radius = F(3), seconds = F(4);
            foreach (BotOwner z in ZombiesRounds.Zombies.ToList())
                if (z != null && !ZombiesAltAmmo.IsTurned(z) && Vector3.Distance(z.Position, at) <= radius)
                    ZombiesShock.Daze(z, seconds);
        }

        // ---------- Speed Cola ----------

        public static float SpeedReload(bool wonder) => wonder ? 1.3f : 2f * (On("speed", "speed_t1") ? 1.1f : 1f);

        public static float SpeedDraw(bool wonder) => wonder ? 1.25f : 1.5f * (On("speed", "speed_t2") ? 1.25f : 1f);

        /// <summary>Speed Loader: reloads from an empty mag 30% faster.</summary>
        public static float EmptyReload(Item held)
        {
            if (!On("speed", "speed_capa") || !(held is Weapon w) || ZombiesAmmo.IsWonderWeapon(w))
                return 1f;
            Magazine mag = w.GetCurrentMagazine();
            bool chambered = w.Chambers.Length > 0 && w.Chambers[0].ContainedItem != null;
            return (mag == null || mag.Count == 0) && !chambered ? 1.3f : 1f;
        }

        /// <summary>Handyman: rebuilding boards and the box quicker (times: divide by this).</summary>
        public static float Handy => On("speed", "speed_t3") ? 1.5f : 1f;

        /// <summary>Reviving a teammate: Rapid Response and Steady Hands (times: divide by this).</summary>
        public static float TeamReviveSpeed => (On("speed", "speed_t4") ? 1.25f : 1f) * (On("revive", "revive_t1") ? 1.15f : 1f);

        // Hot Swap: a gun swapped away reloads itself after a few seconds
        private static Weapon _lastHeld;
        private static readonly Dictionary<Weapon, float> HotSwapAt = new Dictionary<Weapon, float>();

        private static void TickHotSwap(Player me)
        {
            Weapon held = me?.HandsController?.Item as Weapon;
            if (held != _lastHeld)
            {
                if (_lastHeld != null && On("speed", "speed_capb") && !ZombiesAmmo.IsWonderWeapon(_lastHeld))
                    HotSwapAt[_lastHeld] = Time.time + 3f;
                if (held != null)
                    HotSwapAt.Remove(held);
                _lastHeld = held;
            }
            if (HotSwapAt.Count == 0)
                return;
            foreach (Weapon w in HotSwapAt.Keys.ToList())
            {
                if (w == null || Time.time < HotSwapAt[w])
                    continue;
                HotSwapAt.Remove(w);
                if (w != held && ZombiesAmmo.ReloadFromReserve(w))
                    ZombiesDebug.Log($"perk tree: Hot Swap reloaded the {w.LocalizedName()}");
            }
        }

        // ---------- Double Tap ----------

        public const float DoubleTapRate = 1.33f;

        /// <summary>Double Tap's fire rate on this gun: a third more (Itchy Trigger 5% on top); wonder weapons only with All Guns Blazing.</summary>
        public static float FireRate(Item gun, float capped)
        {
            if (!ZombiesMatch.Active || !ZombiesPerks.Has("dtap"))
                return 1f;
            if (ZombiesAmmo.IsWonderWeapon(gun) && !On("dtap", "dtap_t4"))
                return 1f;
            return capped * (On("dtap", "dtap_t1") ? 1.05f : 1f);
        }

        /// <summary>Your hit's damage from the perks (the shooter's game, ZombiesRules): never on a wonder weapon.</summary>
        public static float Damage(DamageInfo hit, Player target)
        {
            if (!ZombiesMatch.Active || ZombiesAmmo.IsWonderWeapon(hit.Weapon as Item))
                return 1f;
            float f = 1f;
            bool gun = hit.DamageType == EDamageType.Bullet;
            if (gun && On("dtap", "dtap_capa"))
                f *= 2f;                     // Double Tap 2.0
            if (gun && On("dtap", "dtap_t3"))
                f *= 1.1f;                   // Heavy Rounds
            if (gun && Head(hit) && On("deadshot", "deadshot_t3"))
                f *= 1.15f;                  // Precision
            if (On("widow", "widow_t4") && ZombiesWidow.Cocooned(target))
                f *= 1.15f;                  // Venom
            return f;
        }

        private static bool Head(DamageInfo hit) =>
            hit.HittedBallisticCollider is BodyPartCollider part ? part.BodyPartType == EBodyPart.Head : ZombiesRules.HitPart == EBodyPart.Head;

        private static bool _passing;

        /// <summary>
        /// After your hit on a zombie (ZombiesRules, your own game): Punch Through (the bullet goes on into the zombie
        /// behind), Chain Shot (a headshot hurts the one behind too), Lucky Shot (a headshot may put a round back),
        /// Executioner (a headshot kill bursts) and Chain Reaction (an explosive kill may blow up).
        /// </summary>
        public static void AfterHit(Player target, DamageInfo hit)
        {
            if (_passing || !ZombiesMatch.Active || target == null)
                return;
            bool bullet = hit.DamageType == EDamageType.Bullet, head = bullet && Head(hit);
            bool blast = hit.DamageType == EDamageType.Explosion || hit.DamageType == EDamageType.GrenadeFragment;
            bool gunHit = bullet && !ZombiesAmmo.IsWonderWeapon(hit.Weapon as Item);
            if (gunHit)
            {
                if (On("dtap", "dtap_t2"))
                    Behind(target, hit, 0.75f);
                if (head && On("deadshot", "deadshot_capb") && Random.value < 0.25f && hit.Weapon is Weapon w)
                    ZombiesAmmo.AddToMag(w, 1);
                // Pack-a-Punch's Alternate Ammo, loaded by a re-pack
                ZombiesAltAmmo.OnHit(target, hit);
            }
            bool executioner = head && On("deadshot", "deadshot_capa"), chainShot = head && gunHit && On("dtap", "dtap_capb");
            bool chain = blast && On("phd", "phd_capb");
            if ((executioner || chainShot || chain) && ZombiesPlugin.Instance != null)
                ZombiesPlugin.Instance.StartCoroutine(IfKilled(target, hit, executioner, chainShot, chain));
        }

        /// <summary>A hit of the trees' own (or alternate ammo's) dealt without setting off the after-hit effects again.</summary>
        public static void Pass(System.Action hit)
        {
            bool was = _passing;
            _passing = true;
            try
            {
                hit();
            }
            finally
            {
                _passing = was;
            }
        }

        // The next zombie along the shot, within 4 m behind this one, takes a share of the hit
        private static void Behind(Player target, DamageInfo hit, float share)
        {
            Vector3 dir = hit.Direction.sqrMagnitude > 0.01f ? hit.Direction.normalized : target.Transform.forward;
            Vector3 from = hit.HitPoint != Vector3.zero ? hit.HitPoint : target.Transform.position + Vector3.up * 1.2f;
            Player best = null;
            float bestD = 4f;
            foreach (Player z in Singleton<GameWorld>.Instance.AllAlivePlayersList.Where(p => ZombiesTeam.IsZombie(p) && p != target).ToList())
            {
                Vector3 to = z.Transform.position + Vector3.up * 1.2f - from;
                float along = Vector3.Dot(to, dir);
                if (along <= 0f || along > bestD || Vector3.Cross(dir, to).magnitude > 0.6f)
                    continue;
                best = z;
                bestD = along;
            }
            if (best == null)
                return;
            DamageInfo next = hit;
            next.Damage = hit.Damage * share;
            next.HitPoint = best.Transform.position + Vector3.up * 1.2f;
            next.HittedBallisticCollider = null;
            _passing = true;
            try
            {
                ZombiesRules.HitZombie(best, next);
            }
            finally
            {
                _passing = false;
            }
        }

        private static IEnumerator IfKilled(Player target, DamageInfo hit, bool executioner, bool chainShot, bool chain)
        {
            Vector3 at = target.Transform.position + Vector3.up * 1.1f;
            // A Fika client hears of the death from the host: a little longer to wait
            for (float until = Time.time + (ZombiesNet.Online && !ZombiesNet.IsHost ? 0.6f : 0.15f); Time.time < until; )
            {
                yield return null;
                if (target == null || target.HealthController == null || !target.HealthController.IsAlive)
                    break;
            }
            if (target != null && target.HealthController != null && target.HealthController.IsAlive)
                yield break;
            // Chain Shot: a headshot kill hurts the zombie behind (half the hit)
            if (chainShot && target != null)
                Behind(target, hit, 0.5f);
            Player me = Me;
            if (me == null)
                yield break;
            if (executioner)
                ZombiesPhd.Burst(me, at, "Executioner", 0.6f, 2.5f);
            // Chain Reaction: a quarter of explosive kills blow up too, and that can chain
            if (chain && Random.value < 0.25f)
                ZombiesPhd.Burst(me, at, "Chain Reaction", 0.6f, 3f);
        }

        // ---------- Stamin-Up ----------

        // 1.07 -> 1.2 (user, 2026-12-14: "stamin up should make walking quicker too"): EFT's walk tops out at 1, a match's
        // own walk is 0.72 to 0.82 of that (by Strength), so this reaches nearly the top of it
        public static float Walk => ZombiesMatch.Active && ZombiesPerks.Has("stamin") ? 1.2f : 1f;

        public static float Sprint => !ZombiesMatch.Active || !ZombiesPerks.Has("stamin") ? 1f
            : 1.07f * (On("stamin", "stamin_t1") ? 1.05f : 1f) * (On("stamin", "stamin_capb") ? 1.12f : 1f);

        /// <summary>How fast sprinting drains (Stamin-Up: half; Marathon: never).</summary>
        public static float SprintDrain => !ZombiesMatch.Active || !ZombiesPerks.Has("stamin") ? 1f : On("stamin", "stamin_capa") ? 0f : 0.5f;

        /// <summary>
        /// Fight or Flight (was Sure Footed, whose "slaps don't slow you" did nothing: slaps never slow you here; user,
        /// 2026-11-27: "different affect"): a slap gives 2 s of 25% more speed and a full stamina bar, 10 s between.
        /// </summary>
        public static void Slapped(Player me)
        {
            if (me == null || !On("stamin", "stamin_t4") || Time.time - _flightAt < 10f)
                return;
            _flightAt = Time.time;
            _flightUntil = Time.time + 2f;
            var st = me.Physical?.Stamina;
            if (st != null)
                st.Current = st.TotalCapacity;
            ZombiesDebug.Log("perk tree: Fight or Flight");
        }

        /// <summary>Second Lungs: stamina back faster (times: divide the refill time by this).</summary>
        public static float StaminaBack => On("stamin", "stamin_t2") ? 1.6f : 1f;

        // ---------- Aiming: Deadshot's Snap Aim and Steady Aim, Stamin-Up's Slide Step ----------

        private static readonly AccessTools.FieldRef<EFT.Animations.ProceduralWeaponAnimation, float> AimSpeedRef =
            AccessTools.FieldRefAccess<EFT.Animations.ProceduralWeaponAnimation, float>("_aimingSpeed");
        private static readonly AccessTools.FieldRef<EFT.Animations.ProceduralWeaponAnimation, float> SwayRef =
            AccessTools.FieldRefAccess<EFT.Animations.ProceduralWeaponAnimation, float>("_aimSwayStrength");
        private static EFT.Animations.ProceduralWeaponAnimation _aimFor;
        private static float _aimBase = -1f, _swayBase = -1f, _aimSet = -1f, _sprintEnded = -100f;
        private static bool _wasSprinting;

        private static bool _patched;

        public static void PatchOnce(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            var m = AccessTools.Method(typeof(EFT.Animations.ProceduralWeaponAnimation), "UpdateWeaponVariables");
            if (m != null)
                harmony.Patch(m, postfix: new HarmonyMethod(typeof(ZombiesPerkTree), nameof(AimBase)));
        }

        // The game worked out the gun's aiming speed and sway: remembered as the base our factors go on
        private static void AimBase(EFT.Animations.ProceduralWeaponAnimation __instance)
        {
            if (Me == null || !ReferenceEquals(Me.ProceduralWeaponAnimation, __instance))
                return;
            try
            {
                _aimFor = __instance;
                _aimBase = AimSpeedRef(__instance);
                _swayBase = SwayRef(__instance);
                _aimSet = -1f;
            }
            catch
            {
            }
        }

        private static void TickAim(Player me)
        {
            bool sprinting = me.Physical != null && me.Physical.Sprinting;
            if (_wasSprinting && !sprinting)
                _sprintEnded = Time.time;
            _wasSprinting = sprinting;
            if (_aimFor == null || !ReferenceEquals(me.ProceduralWeaponAnimation, _aimFor) || _aimBase <= 0f)
                return;
            float aim = (On("deadshot", "deadshot_t4") ? 1.3f : 1f) * (On("stamin", "stamin_t3") && Time.time - _sprintEnded < 1f ? 1.6f : 1f);
            float sway = On("deadshot", "deadshot_t1") ? 0.5f : 1f;
            if (Mathf.Approximately(aim * 10f + sway, _aimSet))
                return;
            _aimSet = aim * 10f + sway;
            try
            {
                AimSpeedRef(_aimFor) = _aimBase * aim;
                SwayRef(_aimFor) = _swayBase * sway;
            }
            catch
            {
            }
        }

        // ---------- Quick Revive ----------

        private static float _patchedUntil = -100f;
        private static bool _phoenixUsed;

        /// <summary>Solo self-revives a match: 3, Second Chance one more.</summary>
        public static int SoloRevives => 3 + (Bought("revive_t3") ? 1 : 0);

        /// <summary>Solo: how long Quick Revive takes to get you up (Steady Hands: 15% sooner).</summary>
        public static float SelfReviveSeconds(float baseSeconds) => baseSeconds / (Bought("revive_t1") ? 1.15f : 1f);

        /// <summary>Phoenix, in co-op: once a match you get back up on your own (with Quick Revive when you went down).</summary>
        public static bool PhoenixNow(bool hadQuickRevive)
        {
            if (_phoenixUsed || !hadQuickRevive || !Bought("revive_capb"))
                return false;
            _phoenixUsed = true;
            return true;
        }

        /// <summary>Phoenix, solo: the last self-revive keeps your perks.</summary>
        public static bool KeepPerksOnLastSelfRevive => Bought("revive_capb");

        // A teammate's revive carries the reviver's own picks for the one getting up (each player's upgrades are their
        // own, never the host's: user, 2026-11-27)
        private const byte PickSecondChance = 1, PickFieldMedic = 2;
        private const string RallyChannel = "kz_rally";
        private static bool _listening;

        /// <summary>Your Quick Revive upgrades that work on the teammate you get up (with Quick Revive held): Second Chance, Field Medic.</summary>
        public static byte HelperPicks(bool haveQuickRevive)
        {
            if (!haveQuickRevive || !ZombiesMatch.Active)
                return 0;
            return (byte)((ZombiesLab.Active("revive_t3") ? PickSecondChance : 0) | (ZombiesLab.Active("revive_t4") ? PickFieldMedic : 0));
        }

        /// <summary>You got a teammate up: Patch Up works for you too ("after any revive").</summary>
        public static void RevivedSomeone(bool haveQuickRevive)
        {
            if (haveQuickRevive && Bought("revive_t2"))
                _patchedUntil = Time.time + 15f;
        }

        /// <summary>
        /// Up again from a revive (any): your own Patch Up, Field Medic and Rally if you had Quick Revive when you went down
        /// (Rally's burst to the teammate who got you up too); the reviver's Second Chance (one perk kept) and Field Medic.
        /// </summary>
        public static void GotUp(Player me, bool hadQuickRevive, byte helperPicks = 0, string helper = null)
        {
            if (me == null || !ZombiesMatch.Active)
                return;
            if ((helperPicks & PickSecondChance) != 0)
                ZombiesPerks.GiveBackOne();
            if ((helperPicks & PickFieldMedic) != 0 || hadQuickRevive && Bought("revive_t4"))
                ZombiesSlaps.SafeUntil = Mathf.Max(ZombiesSlaps.SafeUntil, Time.time + 3f);
            if (!hadQuickRevive)
                return;
            if (Bought("revive_t2"))
                _patchedUntil = Time.time + 15f;
            if (Bought("revive_capa"))
            {
                _rallyUntil = Time.time + 4f;
                if (!string.IsNullOrEmpty(helper))
                    try
                    {
                        ZombiesNet.SendMod(RallyChannel, System.Text.Encoding.UTF8.GetBytes(helper));
                    }
                    catch
                    {
                    }
            }
        }

        /// <summary>The teammates' messages for the trees (Rally's burst for the one who helped), heard once.</summary>
        public static void Listen()
        {
            ZombiesAltAmmo.Listen();
            ZombiesRules.ListenRelay();
            if (_listening)
                return;
            _listening = true;
            ZombiesNet.ListenMod(RallyChannel, (from, data) =>
            {
                string who = System.Text.Encoding.UTF8.GetString(data ?? new byte[0]);
                if (ZombiesMatch.Active && who == Me?.ProfileId)
                {
                    _rallyUntil = Time.time + 4f;
                    ZombiesDebug.Log("perk tree: a teammate's Rally (you got them up)");
                }
            });
        }

        private static float _rallyUntil = -100f, _flightUntil = -100f, _flightAt = -100f;

        /// <summary>The bursts of speed on foot: Rally after a revive, Fight or Flight after a slap.</summary>
        public static float BurstSpeed => !ZombiesMatch.Active ? 1f
            : (Time.time < _rallyUntil ? 1.3f : 1f) * (Time.time < _flightUntil ? 1.25f : 1f);

        // ---------- Deadshot ----------

        /// <summary>Bullseye: points on top for a headshot kill.</summary>
        public static int HeadshotPoints => On("deadshot", "deadshot_t2") ? 10 : 0;

        // ---------- Mule Kick (and Pack-a-Punch's Deep Pockets) ----------

        /// <summary>Extra mags in this gun's full reserve: Packrat (the third gun), Spare Mag (every gun), Deep Pockets (Pack-a-Punched). Never a wonder weapon.</summary>
        public static int ExtraMags(Weapon w)
        {
            if (w == null || !ZombiesMatch.Active || ZombiesAmmo.IsWonderWeapon(w))
                return 0;
            int n = 0;
            if (On("mule", "mule_t1") && InHolster(w))
                n++;
            if (On("mule", "mule_t4"))
                n++;
            if (Bought("pap_mag") && ZombiesPaP.Infused(w))
                n++;
            return n;
        }

        private static bool InHolster(Weapon w)
        {
            Player me = Me;
            return me != null && me.InventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Holster).ContainedItem == w;
        }

        /// <summary>Quick Draw: to and from the third gun quicker.</summary>
        public static float ThirdGunDraw(Item held) => held is Weapon w && On("mule", "mule_t2") && InHolster(w) ? 1.4f : 1f;

        /// <summary>Keep It: the third gun stays when you go down.</summary>
        public static bool KeepThirdGun => On("mule", "mule_t3");

        /// <summary>Lucky Pull: a gun from the box comes with a full extra reserve.</summary>
        public static bool LuckyPull => On("mule", "mule_capb");

        private static float _nextRefill;

        // Never Empty: the third gun slowly fills its reserve back (a twentieth of it every 3 s)
        private static void TickNeverEmpty(Player me)
        {
            if (Time.time < _nextRefill || !On("mule", "mule_capa"))
                return;
            _nextRefill = Time.time + 3f;
            if (me.InventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Holster).ContainedItem is Weapon third && !ZombiesAmmo.IsWonderWeapon(third))
                ZombiesAmmo.TrickleReserve(third, 0.05f);
        }

        // ---------- Widow's Wine ----------

        public static float WebHold(float baseSeconds) => baseSeconds + (On("widow", "widow_t1") ? 2f : 0f);

        public static float WebReach(float baseMetres) => baseMetres * (On("widow", "widow_t2") ? 1.25f : 1f);

        /// <summary>Widow's grenades a round brings you up to (2, Spare Silk 3).</summary>
        public static int WidowPerRound => On("widow", "widow_t3") ? 3 : 2;

        /// <summary>Black Widow: every slap webs the zombies round you, grenade or not (8 s between).</summary>
        public static bool BlackWidow => On("widow", "widow_capa");

        /// <summary>Kiss of Death: Widow's Kisses drop twice as often (the host's roll).</summary>
        public static float KissChance => On("widow", "widow_capb") ? 2f : 1f;

        // ---------- PHD Flopper ----------

        /// <summary>Demolitionist: one more grenade carried.</summary>
        public static int ExtraGrenades => On("phd", "phd_t3") ? 1 : 0;

        /// <summary>Demolitionist: points on top for an explosive kill.</summary>
        public static int ExplosivePoints => On("phd", "phd_t3") ? 10 : 0;

        /// <summary>Splash Zone: your explosions reach further.</summary>
        public static float BlastReach => On("phd", "phd_t4") ? 1.25f : 1f;

        // Shock Absorber: a landing from over 1.5 m sets off a blast round you
        private static float _airTop = float.NaN;

        private static void TickFall(Player me)
        {
            bool grounded = me.MovementContext != null && me.MovementContext.IsGrounded;
            float y = me.Transform.position.y;
            if (!grounded)
            {
                _airTop = float.IsNaN(_airTop) ? y : Mathf.Max(_airTop, y);
                return;
            }
            if (float.IsNaN(_airTop))
                return;
            float drop = _airTop - y;
            _airTop = float.NaN;
            if (drop > 1.5f && On("phd", "phd_t1") && ZombiesDowned.Mine == ZombiesDowned.State.Up)
                ZombiesPhd.Burst(me, me.Transform.position + Vector3.up * 0.4f, "Shock Absorber", Mathf.Clamp(drop / 3f, 0.6f, 1.4f), 3.5f);
        }

        // ---------- Pack-a-Punch ----------

        /// <summary>Bargain Bin: Pack-a-Punch for 4,000.</summary>
        public static int PapPrice(int basePrice) => Bought("pap_bargain") ? Mathf.Min(basePrice, 4000) : basePrice;

        // ---------- Every frame, and a new match ----------

        public static void Tick(Player me)
        {
            if (me == null || !ZombiesMatch.Active)
                return;
            try
            {
                ZombiesProfile.ProbeStart();
                TickAim(me);
                ZombiesProfile.Probe("Perk tree: aim");
                TickHotSwap(me);
                ZombiesProfile.Probe("Perk tree: hot swap");
                TickNeverEmpty(me);
                ZombiesProfile.Probe("Perk tree: never empty");
                TickFall(me);
                ZombiesProfile.Probe("Perk tree: fall");
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"perk tree tick: {e.Message}");
            }
        }

        public static void Reset()
        {
            _shrugRound = _wallRound = -1;
            _patchedUntil = _rallyUntil = _flightUntil = _flightAt = -100f;
            _phoenixUsed = false;
            _lastHeld = null;
            HotSwapAt.Clear();
            _airTop = float.NaN;
            ZombiesAltAmmo.Reset();
            _aimFor = null;
            _aimBase = _swayBase = _aimSet = -1f;
        }
    }
}
