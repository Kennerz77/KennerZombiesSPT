using System.Collections;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using HarmonyLib;
using Systems.Effects;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The War Machine (the Milkor M32A1 from the box) in a zombies match:
    /// - Pack-a-Punched: every shell goes off where it lands, however close (its arming time skipped), as the Sally.
    /// - Plain: it fires M67s on a 3 s fuse (M67 damage, ZombiesShells). The M67 leaves the muzzle (Fired), flies in a
    ///   lob, bounces off whatever it hits, rolls, blinks red faster as the fuse runs down, and goes off where it ends up
    ///   <see cref="FuseTime"/> after the shot, with EFT's own explosion (damage, points). The 40mm shell the game
    ///   fires with it does nothing anywhere (its hits are skipped).
    /// Hooked on ClientGameWorld.ShotDelegate (a projectile hitting something), before EFT checks the arming time.
    /// </summary>
    internal static class ZombiesWarMachine
    {
        private const string M32 = "6275303a9f372d6ea97f9ec7";
        // The plain War Machine's M67s: 3 s from the shot (user, 2026-11-13; was 4 s; hand grenades keep theirs)
        private const float FuseTime = 3f;
        // How much of its speed the grenade keeps bouncing off what it hit, and the fastest it leaves it
        private const float Bounce = 0.3f, MostBounceSpeed = 9f;

        private static int _depth, _depthFrame = -1;
        private static bool _inShot;
        private static float _armTime;
        private static AmmoTemplate _template;

        /// <summary>No arming time at all: under 0, as a shell that hits in its first frame can have flown a hair under 0 s.</summary>
        internal const float NoArming = -1f;

        // How fast the plain War Machine's M67 leaves the barrel (m/s): a lob, not a shell (user, 2026-11-15: "shoot M67s
        // which travel, roll, bounce and cook")
        private const float LaunchSpeed = 20f;

        public static void Patch(Harmony harmony)
        {
            foreach (var shot in ZombiesSally.ShotDelegates())
                harmony.Patch(shot, prefix: new HarmonyMethod(typeof(ZombiesWarMachine), nameof(Before)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(ZombiesWarMachine), nameof(After)) { priority = Priority.Last });
            // The shot itself: the plain War Machine's M67 leaves the muzzle here
            harmony.Patch(AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.InitiateShot)),
                postfix: new HarmonyMethod(typeof(ZombiesWarMachine), nameof(Fired)));
            PatchTrigger(harmony);
            // The PaP'd shell's explosion effect: the cheat menu's pick, if any (user, 2026-11-26: too big)
            harmony.Patch(AccessTools.Method(typeof(Systems.Effects.Effects), nameof(Systems.Effects.Effects.EmitGrenade)),
                prefix: new HarmonyMethod(typeof(ZombiesWarMachine), nameof(PapLook)) { priority = Priority.Last });
        }

        // ---------- A short wait between shots (user, 2026-12-01: "should be slight delay per shot on the war machine";
        // it fired as fast as it was clicked, about 0.2 s apart) ----------

        private const float ShotGap = 0.45f;
        private static float _nextShot;

        // SetTriggerPressed on every firearm controller (EFT's and Fika's overrides), as ZombiesSwipe's
        private static void PatchTrigger(Harmony harmony)
        {
            var prefix = new HarmonyMethod(typeof(ZombiesWarMachine), nameof(WaitForNextShot));
            foreach (System.Type t in AccessTools.AllTypes().Where(t =>
                         (t.Assembly.GetName().Name == "Assembly-CSharp" || t.Assembly.GetName().Name.StartsWith("Fika"))
                         && typeof(Player.FirearmController).IsAssignableFrom(t)))
                foreach (var m in AccessTools.GetDeclaredMethods(t).Where(m => m.Name == nameof(Player.FirearmController.SetTriggerPressed)
                             && !m.IsAbstract && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(bool)))
                    harmony.Patch(m, prefix: prefix);
        }

        private static bool WaitForNextShot(Player.FirearmController __instance, object[] __args)
        {
            if (!ZombiesMatch.Active || Time.time >= _nextShot || !(__args.Length > 0 && __args[0] is bool pressed && pressed)
                || __instance?.Item?.TemplateId.ToString() != M32)
                return true;
            return !ReferenceEquals(Singleton<GameWorld>.Instance?.MainPlayer?.HandsController, __instance);
        }

        /// <summary>
        /// The barrel is through the floor or a wall (aimed down at your feet, above all crouched or prone): what it went
        /// through, between the eyes and the muzzle. A shell fired from there starts past it and never hits it.
        /// </summary>
        internal static bool BarrelPast(Player me, Vector3 muzzle, out RaycastHit hit)
        {
            hit = default;
            return me?.CameraPosition != null && Physics.Linecast(me.CameraPosition.position, muzzle, out hit, HitMask, QueryTriggerInteraction.Ignore);
        }

        private static void PapLook(ref string ename)
        {
            if (!_inShot)
                return;
            string look = ZombiesThrowTuning.Look(ZombiesThrowTuning.WmPapLook);
            if (look != null)
                ename = look;
        }

        /// <summary>
        /// Your plain War Machine fired: an M67 leaves the muzzle (a real body: it flies, bounces, rolls) and goes off
        /// <see cref="FuseTime"/> after the shot. The game's own 40mm shell is let go and does nothing where it lands
        /// (<see cref="Before"/>). The other games get the same M67 (Msg.WarMachineM67) and fly their own copy; the
        /// damage is only ever the shooter's (ZombiesShells).
        /// </summary>
        private static void Fired(Player.FirearmController __instance, object[] __args)
        {
            try
            {
                if (!ZombiesMatch.Active || __instance == null)
                    return;
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                Item weapon = __instance.Item;
                if (me == null || !ReferenceEquals(me.HandsController, __instance) || weapon?.TemplateId.ToString() != M32)
                    return;
                // InitiateShot(weapon, ammo, shotPosition, shotDirection, fireportPosition, chamberIndex, overheat)
                Item ammo = __args.Length > 1 ? __args[1] as Item : null;
                if (__args.Length < 4 || !(__args[2] is Vector3 from) || !(__args[3] is Vector3 dir) || ammo == null)
                    return;
                // The launcher's thunk, plain or Pack-a-Punched (user, 2026-11-26: "obvious thunking sounds when shot")
                Thunk(from);
                _nextShot = Time.time + ShotGap;
                if (ZombiesPaP.Infused(weapon))
                {
                    // Its shell starts past the floor: set off on it (else it goes off where it lands, ShotDelegate)
                    if (BarrelPast(me, from, out RaycastHit through))
                    {
                        ExplosiveAmmoComponent shell = ammo.GetItemComponent<ExplosiveAmmoComponent>();
                        ZombiesDebug.Log($"war machine (PaP): the barrel is through {through.collider.name}, set off on it");
                        if (shell != null)
                            GoOff(shell, through.point, through.normal, me.ProfileId, Ballistics(), weapon, (shell.Template as AmmoTemplate)?.ExplosionType);
                    }
                    return;
                }
                Vector3 start = from + dir.normalized * 0.4f;
                // Never started past the floor or a wall (aimed down, above all crouched or prone, 0.4 m out of the muzzle
                // was already under the floor, so it fell away without ever hitting it): from the eyes to the start, whatever
                // is in the way is where it starts, and its first step hits it
                Vector3 eyes = me.CameraPosition != null ? me.CameraPosition.position : from;
                if (Physics.Linecast(eyes, start, out RaycastHit inTheWay, HitMask, QueryTriggerInteraction.Ignore))
                {
                    start = inTheWay.point + inTheWay.normal * (Radius + 0.02f);
                    ZombiesDebug.Log($"war machine: the barrel is against {inTheWay.collider.name}: the M67 starts on it");
                }
                // Tilted up a little from the aim (ZombiesThrowTuning: the arc comes down on where you aim)
                Vector3 aim = dir.normalized;
                Vector3 side = Vector3.Cross(Vector3.up, aim);
                if (side.sqrMagnitude > 0.0001f)
                    aim = Quaternion.AngleAxis(-ZombiesThrowTuning.Get(ZombiesThrowTuning.WmLift, 0f), side.normalized) * aim;
                Vector3 velocity = aim * ZombiesThrowTuning.Get(ZombiesThrowTuning.WmSpeed, LaunchSpeed);
                Launch(start, velocity, me.ProfileId, ammo.TemplateId.ToString(), weapon, FuseTime);
                if (ZombiesNet.Online)
                    ZombiesNet.WarMachineM67(start, velocity, me.ProfileId, ammo.TemplateId.ToString());
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies: the War Machine's M67 couldn't be fired ({e.Message})");
            }
        }

        /// <summary>Another player's plain War Machine fired: our own copy of their M67 (its blast does no damage here).</summary>
        public static void FiredRemote(Vector3 start, Vector3 velocity, string who, string ammoTpl)
        {
            try
            {
                if (!ZombiesMatch.Active)
                    return;
                Item weapon = Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), M32, null);
                Thunk(start);
                Launch(start, velocity, who, ammoTpl, weapon, FuseTime);
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"war machine remote M67: {e.Message}");
            }
        }

        // A 40mm launch: data\sounds\zm_wm_thunk_0-2.wav (made for us: a low dropping boom, the tube's pop, a puff of air)
        private static void Thunk(Vector3 at)
        {
            try
            {
                ZombiesSounds.At("zm_wm_thunk_#", at, 1f, 45f);
            }
            catch
            {
            }
        }

        private static void Launch(Vector3 start, Vector3 velocity, string who, string ammoTpl, Item weapon, float seconds)
        {
            Item ammo = Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), ammoTpl, null);
            ExplosiveAmmoComponent boom = ammo?.GetItemComponent<ExplosiveAmmoComponent>();
            string effect = (boom?.Template as AmmoTemplate)?.ExplosionType;
            IBallisticsCalculator calc = Ballistics();
            if (boom == null)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies: the War Machine's M67 has no blast ({ammoTpl}): not fired");
                return;
            }
            ZombiesPlugin.Instance.StartCoroutine(Fuse(boom, start, velocity, who, calc, weapon, effect, seconds));
        }

        private static IBallisticsCalculator Ballistics()
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            return world == null ? null : Traverse.Create(world).Property("SharedBallisticsCalculator").GetValue<IBallisticsCalculator>()
                   ?? Traverse.Create(world).Field("SharedBallisticsCalculator").GetValue<IBallisticsCalculator>();
        }

        private static void GoOff(ExplosiveAmmoComponent boom, Vector3 at, Vector3 normal, string who, IBallisticsCalculator calc, Item weapon, string effect)
        {
            if (Singleton<Effects>.Instantiated && !string.IsNullOrEmpty(effect))
                // Volume 1: the last argument is the bang's loudness (0 left it silent: user, 2026-11-26)
                Singleton<Effects>.Instance.EmitGrenade(effect, at, normal, 1f);
            if (calc != null)
                Grenade.Explosion(null, boom, at, who, calc, weapon, normal * 0.08f);
        }

        // Prefix: false skips the game's own handling of the hit (the plain War Machine's shell does nothing at all)
        private static bool Before(GameWorld __instance, Shot shotResult)
        {
            // A world calling its base ShotDelegate runs this twice: only the outer one counts (else the arming time
            // would be "restored" to the 0 set by the outer one and stay there)
            if (Time.frameCount != _depthFrame)
            {
                _depthFrame = Time.frameCount;
                _depth = 0;
            }
            if (_depth++ > 0)
                return true;
            _inShot = false;
            try
            {
                if (!ZombiesMatch.Active || shotResult?.Ammo == null || shotResult.Weapon?.TemplateId.ToString() != M32)
                    return true;
                // Plain: the M67 fired with it (Fired) is the War Machine's grenade; the shell itself never lands as anything
                if (!ZombiesPaP.Infused(shotResult.Weapon))
                    return false;
                ExplosiveAmmoComponent boom = shotResult.Ammo.GetItemComponent<ExplosiveAmmoComponent>();
                // Typed, so a wrong name can't compile: Template is a field, and asking for it as a property always gave
                // null, so the arming time (0.04 s, about 3 m) was never skipped (user, 2026-12-01: "still noob tubes")
                // (Its shrapnel comes through here too, with no blast of its own)
                if (!(boom?.Template is AmmoTemplate template))
                    return true;
                _inShot = true;
                _template = template;
                _armTime = template.FuzeArmTimeSec;
                // Papped: off on impact, however close
                template.FuzeArmTimeSec = NoArming;
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"war machine: {e.Message}");
            }
            return true;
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
        }

        // The M67 out of the barrel: it flies, bounces off what it hits and rolls (a real body, its own model), then the bang where it ended up (user, 2026-11-13 / 11-15: "fire M67s")
        // The flying M67: its size, what it hits (the map, not bodies), how much of a hit's speed it keeps
        private const float Radius = 0.035f, FlightBounce = 0.32f, Grip = 0.7f, PointBlank = 4f;
        private static readonly int HitMask = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain", "Default");

        private static Material _trailMat;

        private static void Trail(GameObject go)
        {
            try
            {
                if (_trailMat == null)
                    _trailMat = new Material(Shader.Find("Sprites/Default"));
                TrailRenderer t = go.AddComponent<TrailRenderer>();
                t.sharedMaterial = _trailMat;
                t.time = 0.45f;
                t.minVertexDistance = 0.05f;
                t.startWidth = 0.014f;
                t.endWidth = 0f;
                t.startColor = new Color(1f, 1f, 1f, 0.75f);
                t.endColor = new Color(1f, 1f, 1f, 0f);
                t.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                t.receiveShadows = false;
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"war machine trail: {e.Message}");
            }
        }

        private static IEnumerator Fuse(ExplosiveAmmoComponent boom, Vector3 at, Vector3 velocity, string who, IBallisticsCalculator calc,
            Item weapon, string effect, float seconds)
        {
            Vector3 normal = Vector3.up;
            var go = new GameObject("Zombies_WarMachineM67");
            go.transform.position = at;
            int layer = LayerMask.NameToLayer("Loot");
            go.layer = layer >= 0 ? layer : 0;
            // Moved here, not by a Rigidbody: the game doesn't step physics bodies we add, so the M67 hung where it was fired
            // and went off there (user, 2026-11-16: "they just float in the air"). Gravity, a sphere sweep for what it hits,
            // a bounce off it (a third of the speed into it), grip along it, and a roll to a stop
            Vector3 vel = velocity, spinAxis = Random.onUnitSphere;
            float spin = 720f;
            // No blinking light (user, 2026-11-30: "war machine nades dont need to flash")
            // A thin white trail behind it, so you can see where it goes (user, 2026-11-26), and it shows on the grenade
            // indicator like a thrown M67
            Trail(go);
            ZombiesGrenadeIndicator.Track(go.transform);
            // The M67's own model (loads in a moment; the body flies meanwhile)
            Item m67 = Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), ZombiesGrenades.M67, null);
            if (m67 != null)
                ZombiesPlugin.Instance.StartCoroutine(BoxGuns.MakeItemModel(m67, model =>
                {
                    if (model == null)
                        return;
                    if (go == null)
                    {
                        Object.Destroy(model);
                        return;
                    }
                    // Only its look: its own body and colliders off (the sphere above is the grenade's body)
                    foreach (Rigidbody r in model.GetComponentsInChildren<Rigidbody>(true))
                        Object.Destroy(r);
                    foreach (Collider c in model.GetComponentsInChildren<Collider>(true))
                        Object.Destroy(c);
                    model.transform.SetParent(go.transform, false);
                    model.transform.localRotation = Quaternion.identity;
                    Bounds b = BoxGuns.VisibleBounds(model);
                    model.transform.position += go.transform.position - b.center;
                }));
            float end = Time.time + seconds;
            bool resting = false, first = true;
            Vector3 firedFrom = at;
            while (Time.time < end && ZombiesMatch.Active && go != null)
            {
                float left = end - Time.time;
                float dt = Mathf.Min(Time.deltaTime, 0.05f);
                if (!resting)
                {
                    // Gravity and air drag from ZombiesThrowTuning (the cheat menu's Physics tab)
                    vel += Physics.gravity * (ZombiesThrowTuning.Get(ZombiesThrowTuning.WmGravity, 1f) * dt);
                    vel *= Mathf.Max(0f, 1f - ZombiesThrowTuning.Get(ZombiesThrowTuning.WmDrag, 0f) * dt);
                    Vector3 move = vel * dt;
                    float dist = move.magnitude;
                    if (dist > 0f && Physics.SphereCast(at, Radius, move / dist, out RaycastHit hit, dist, HitMask, QueryTriggerInteraction.Ignore))
                    {
                        at = at + move / dist * hit.distance + hit.normal * 0.002f;
                        // Fired into the ground at your feet (user, 2026-11-30: "shooting the war machine ... at the floor does
                        // not explode on impact"): the first thing it hits, within PointBlank of the barrel, sets it off there
                        if (first && Vector3.Distance(firedFrom, at) <= PointBlank)
                        {
                            normal = hit.normal;
                            ZombiesDebug.Log($"war machine: shell hit {Vector3.Distance(firedFrom, at):0.0} m from the barrel, set off at once");
                            break;
                        }
                        first = false;
                        Vector3 into = Vector3.Project(vel, hit.normal), along = vel - into;
                        vel = -into * ZombiesThrowTuning.Get(ZombiesThrowTuning.WmBounce, FlightBounce) + along * ZombiesThrowTuning.Get(ZombiesThrowTuning.WmGrip, Grip);
                        spin *= 0.6f;
                        // Slow on something it can lie on: it stops there
                        if (hit.normal.y > 0.6f && vel.magnitude < 0.6f)
                        {
                            resting = true;
                            vel = Vector3.zero;
                            normal = hit.normal;
                        }
                    }
                    else
                        at += move;
                    go.transform.position = at;
                    go.transform.rotation = Quaternion.AngleAxis(spin * dt, spinAxis) * go.transform.rotation;
                }
                yield return null;
            }
            if (go != null)
                Object.Destroy(go);
            if (!ZombiesMatch.Active)
                yield break;
            try
            {
                // The M67's own blast (the 40mm shell's effect name isn't one of the grenade effects: nothing showed)
                GoOff(boom, at, normal, who, calc, weapon, "Grenade_new");
                ZombiesDebug.Log($"war machine: shell went off at {at}");
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies: the War Machine shell's blast failed ({e.Message})");
            }
        }
    }
}
