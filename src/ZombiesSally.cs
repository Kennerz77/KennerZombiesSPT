using System;
using System.Linq;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The Pack-a-Punched M1911 (Mustang &amp; Sally, from the PaP mod) in a zombies match: its grenade goes off wherever
    /// it lands, however close (the 40mm round's arming time is skipped), and the blast is smaller (F12 "Sally blast x":
    /// its reach and its explosion graphic, the launcher's own instead of the hand grenade's). Outside zombies, the PaP
    /// mod's Sally is as it was.
    /// </summary>
    internal static class ZombiesSally
    {
        private const string M1911A1 = "5e81c3cbac2bb513793cdc75";
        private const string M381Grenade = "5ede474b0c226a66f5402622";
        private const float BlastScale = 0.6f;

        private static int _depth, _depthFrame = -1;
        private static float _nextTeamLog;
        private static bool _inShot, _sally;
        private const string M32 = "6275303a9f372d6ea97f9ec7";
        private static float _armTime;
        private static AmmoTemplate _template;
        private static string _ownEffect;

        public static void Patch(Harmony harmony)
        {
            // Every game world's own ShotDelegate: Fika's client and host worlds override EFT's (no base call), so a
            // patch on EFT's alone never ran in a Fika match: other players' Sally shells landed as duds (user 2026-11-09)
            foreach (var shot in ShotDelegates())
                harmony.Patch(shot, prefix: new HarmonyMethod(typeof(ZombiesSally), nameof(Before)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(ZombiesSally), nameof(After)) { priority = Priority.Last });
            // After the PaP mod's own swaps (they widen the blast and pick the hand grenade's graphic)
            harmony.Patch(AccessTools.GetDeclaredMethods(typeof(Grenade)).First(m => m.Name == nameof(Grenade.Explosion) && m.IsStatic
                    && m.GetParameters().Any(p => p.Name == "grenadeItem")),
                prefix: new HarmonyMethod(typeof(ZombiesSally), nameof(Smaller)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(Systems.Effects.Effects), nameof(Systems.Effects.Effects.EmitGrenade)),
                prefix: new HarmonyMethod(typeof(ZombiesSally), nameof(OwnEffect)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.InitiateShot)),
                postfix: new HarmonyMethod(typeof(ZombiesSally), nameof(Fired)));
        }

        // ---------- Point blank (user, 2026-11-27: "nades from it should explode even if shot at the floor beneath the player
        // on impact"): a shell fired at something within reach that hasn't gone off a moment later is set off there ----------

        private const float PointBlank = 4f;
        private static float _lastBoom = -10f;

        private static void Fired(Player.FirearmController __instance, object[] __args)
        {
            try
            {
                if (!ZombiesMatch.Active || __instance == null)
                    return;
                Player me = Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer;
                Item weapon = __instance.Item;
                if (me == null || !ReferenceEquals(me.HandsController, __instance) || weapon?.TemplateId.ToString() != M1911A1 || !ZombiesPaP.Infused(weapon))
                    return;
                Item ammo = __args.Length > 1 ? __args[1] as Item : null;
                // Sally's grenade round is only swapped in when the shot is built (the PaP mod's CreateShot): here the gun
                // still fires its .45, so the check is the gun (this test of the ammo kept the backstop from ever running:
                // user, 2026-11-30, shells fired straight down never went off)
                if (__args.Length < 4 || !(__args[2] is Vector3 from) || !(__args[3] is Vector3 dir) || !ZombiesPaP.IsSally(weapon))
                {
                    ZombiesDebug.Log($"Sally point blank: not a Sally shot (args {__args.Length}, ammo {ammo?.TemplateId}, sally {ZombiesPaP.IsSally(weapon)})");
                    return;
                }
                // The barrel through the floor: the shell starts past it, so it's set off on it
                if (!ZombiesWarMachine.BarrelPast(me, from, out RaycastHit hit)
                    && !Physics.Raycast(from, dir.normalized, out hit, PointBlank, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                {
                    ZombiesDebug.Log($"Sally point blank: nothing within {PointBlank} m of {from} along {dir.normalized}");
                    return;
                }
                ZombiesDebug.Log($"Sally point blank: aimed at {hit.collider?.name} {hit.distance:0.0} m away, backstop armed");
                ZombiesPlugin.Instance.StartCoroutine(Backstop(Time.time, hit.point, hit.normal, weapon));
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"Sally point blank: {e.Message}");
            }
        }

        private static Vector3 _hitAt, _hitNormal;
        private static Item _hitWeapon;
        private static object _hitShot, _settledShot;
        private static bool _mine;

        private static System.Collections.IEnumerator Backstop(float firedAt, Vector3 at, Vector3 normal, Item weapon, float wait = 0.25f)
        {
            yield return new WaitForSeconds(wait);
            if (!ZombiesMatch.Active || _lastBoom >= firedAt)
            {
                ZombiesDebug.Log($"Sally backstop: not needed (a blast at {_lastBoom:0.00}, fired {firedAt:0.00})");
                yield break;
            }
            _lastBoom = Time.time;
            // A dud at point blank: its small blast here
            try
            {
                string look = SmallLook();
                if (Comfort.Common.Singleton<Systems.Effects.Effects>.Instantiated && look != null)
                    Comfort.Common.Singleton<Systems.Effects.Effects>.Instance.EmitGrenade(look, at + normal * 0.05f, normal, 1f);
                ZombiesShells.SallyBlast(at, weapon);
                Bang(at);
                ZombiesDebug.Log($"Sally: point-blank shell set off at {at} (it hadn't gone off)");
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"Sally backstop: {e.Message}");
            }
        }

        // Its bang (user, 2026-12-07: "explosive sally makes no explosion sound now???"): the small effect it shows
        // (big_round_impact_explosive, the 12.7 explosive round's) was silent in game, so BO3's grenade
        // explosion plays there, F12 "Zombies"; once per shell (the game's explosion and the point-blank backstop)
        private static float _lastBang = -10f;

        private static void Bang(Vector3 at)
        {
            if (ZombiesNet.Headless || Time.time - _lastBang < 0.1f)
                return;
            _lastBang = Time.time;
            ZombiesSounds.At("zm_sally_blast_#", at, 1f, 60f);
        }

        // The small explosion Sally shows (user, 2026-11-27: "sally explosions too big visibly"): the F12 pick, else the
        // 12.7 explosive round's pop, else the 40mm shell's own; only an effect the game has
        private const string DefaultLook = "big_round_impact_explosive";
        private static System.Collections.Generic.HashSet<string> _known;

        private static string SmallLook()
        {
            if (_known == null || _known.Count == 0)
                _known = new System.Collections.Generic.HashSet<string>(ZombiesThrowTuning.EffectNames());
            string pick = ZombiesThrowTuning.Look(ZombiesThrowTuning.SallyLook);
            foreach (string look in new[] { pick, DefaultLook, "smallgrenade_expl", _ownEffect })
                if (!string.IsNullOrEmpty(look) && (_known.Count == 0 || _known.Contains(look)))
                    return look;
            return null;
        }

        /// <summary>Every game world type's own ShotDelegate (EFT's and any mod's subclasses, Fika's included).</summary>
        internal static System.Collections.Generic.List<System.Reflection.MethodInfo> ShotDelegates()
        {
            var found = new System.Collections.Generic.List<System.Reflection.MethodInfo>();
            foreach (Type t in AccessTools.AllTypes().Where(t => typeof(GameWorld).IsAssignableFrom(t)))
            {
                var m = AccessTools.DeclaredMethod(t, nameof(ClientGameWorld.ShotDelegate), new[] { typeof(Shot) });
                if (m != null && !m.IsAbstract && m.GetMethodBody() != null)
                    found.Add(m);
            }
            ZombiesPlugin.Log.LogInfo($"Zombies shells: shot handling hooked in {found.Count} game world(s): {string.Join(", ", found.Select(m => m.DeclaringType?.Name))}");
            return found;
        }

        private static void Before(Shot shotResult)
        {
            if (Time.frameCount != _depthFrame)
            {
                _depthFrame = Time.frameCount;
                _depth = 0;
            }
            if (_depth++ > 0)
                return;
            _inShot = false;
            try
            {
                // Every 40mm M381 shell in zombies goes off where it lands, however close: Sally (PaP M1911) and the PaP'd
                // M16's M203 alike (user 2026-11-09). The War Machine (M32) has its own rule (ZombiesWarMachine).
                if (!ZombiesMatch.Active || shotResult?.Ammo == null || shotResult.Ammo.TemplateId.ToString() != M381Grenade
                    || shotResult.Weapon?.TemplateId.ToString() == M32)
                    return;
                _sally = shotResult.Weapon?.TemplateId.ToString() == M1911A1;
                // Where it hit, whoever fired it: a Sally shell of ours that the game doesn't set off here (a glancing hit
                // on the floor ricochets; user, 2026-11-28: "should explode regardless of distance i shoot at the floor no
                // explosion") is set off at this point once the shot is done (After)
                _hitAt = shotResult.HitPoint;
                _hitNormal = shotResult.HitNormal;
                _hitWeapon = shotResult.Weapon;
                _hitShot = shotResult;
                _mine = shotResult.Player?.iPlayer?.ProfileId is string who && who == Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
                ExplosiveAmmoComponent boom = shotResult.Ammo.GetItemComponent<ExplosiveAmmoComponent>();
                // Typed, so a wrong name can't compile: Template is a field, and asking for it as a property always gave
                // null, so the arming time was never skipped (user, 2026-12-01: shells at your feet never went off)
                if (!(boom?.Template is AmmoTemplate template))
                    return;
                _inShot = true;
                _template = template;
                _armTime = template.FuzeArmTimeSec;
                _ownEffect = template.ExplosionType;
                template.FuzeArmTimeSec = ZombiesWarMachine.NoArming;
                // A teammate's shell landing here (their Fika copy): logged now and then, to see it's handled
                string by = shotResult.Player?.iPlayer?.ProfileId;
                if (by != null && by != Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId && Time.time > _nextTeamLog)
                {
                    _nextTeamLog = Time.time + 5f;
                    ZombiesDebug.Log($"shells: a teammate's 40mm shell landed here, set off on impact ({(_sally ? "Sally" : shotResult.Weapon?.TemplateId.ToString() ?? "no gun")})");
                }
            }
            catch
            {
            }
        }

        private static void After()
        {
            if (_depth > 0 && --_depth > 0)
                return;
            if (!_inShot)
                return;
            _inShot = false;
            try
            {
                _template.FuzeArmTimeSec = _armTime;
            }
            catch
            {
            }
            _template = null;
            // Once a shell: a ricochet comes through here again for the same shell
            if (_sally && _mine && _hitWeapon != null && _hitAt != Vector3.zero && Time.time > _lastBoom && !ReferenceEquals(_hitShot, _settledShot))
            {
                _settledShot = _hitShot;
                ZombiesPlugin.Instance.StartCoroutine(Backstop(Time.time, _hitAt, _hitNormal == Vector3.zero ? Vector3.up : _hitNormal, _hitWeapon, 0.05f));
            }
            _hitWeapon = null;
        }

        private static void Smaller(ref IExplosiveItem grenadeItem, object[] __args)
        {
            if (_inShot && _sally)
            {
                _lastBoom = Time.time;
                foreach (object a in __args)
                    if (a is Vector3 at)
                    {
                        Bang(at);
                        break;
                    }
            }
            if (_inShot && _sally && grenadeItem != null && !(grenadeItem is Scaled))
                grenadeItem = new Scaled(grenadeItem, BlastScale);
        }

        private static void OwnEffect(ref string ename)
        {
            if (_inShot && _sally)
            {
                // The cheat menu's pick, else a small explosion (not the hand grenade's the PaP mod swaps in)
                string look = SmallLook();
                if (!string.IsNullOrEmpty(look))
                    ename = look;
            }
        }

        private sealed class Scaled : IExplosiveItem
        {
            private readonly IExplosiveItem _inner;
            private readonly float _k;

            public Scaled(IExplosiveItem inner, float k)
            {
                _inner = inner;
                _k = k;
            }

            public Vector3 Blindness => _inner.Blindness;
            public Vector3 Contusion => _inner.Contusion;
            public Vector3 ArmorDistanceDistanceDamage => _inner.ArmorDistanceDistanceDamage;
            public float MinExplosionDistance => _inner.MinExplosionDistance * _k;
            public float MaxExplosionDistance => _inner.MaxExplosionDistance * _k;
            public int FragmentsCount => 0;
            public float GetStrength => _inner.GetStrength;
            public bool IsDummy => _inner.IsDummy;
            public Ammo CreateFragment() => _inner.CreateFragment();
        }
    }
}
