using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.CameraControl;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace KennerZombies
{
    /// <summary>
    /// The original's knife (the user, 2026-11-08: "instant, swipes the screen, good enough range to avoid slaps"): the melee key
    /// lands its hit the moment it's pressed, on the nearest zombie in a cone in front out to <see cref="Range"/>, with
    /// The original's knife damage and points (a Melee hit through the same damage rules as any other). EFT's quick knife still
    /// plays (sped up) as the swing you see, and its own hit, which comes later in the swing, is dropped
    /// (<see cref="DropEftHit"/>) so nothing counts twice. F12 "18. Zombie health and damage" > "Knife: ...".
    /// </summary>
    internal static class ZombiesSwipe
    {
        private static ConfigEntry<float> _range, _angle;
        private static bool _ours;
        private static float _blockEftUntil;

        public static float Range => _range?.Value ?? 2.4f;

        public static void Bind(ConfigFile config, string section)
        {
            _range = config.Bind(section, "Knife: instant reach (m)", 2.4f, new ConfigDescription(
                "The knife: the hit lands the moment you press melee, on the nearest zombie this close in front of you (a zombie's slap reaches 1.3 m).",
                new AcceptableValueRange<float>(1f, 4f)));
            _angle = config.Bind(section, "Knife: swipe width (degrees)", 70f, new ConfigDescription(
                "How wide the knife's swipe is, across the middle of the screen.", new AcceptableValueRange<float>(20f, 150f)));
            _animSpeed = config.Bind(section, "Knife: swing animation speed", 1.7f, new ConfigDescription(
                "How fast the knife's swing plays (1 = EFT's own speed). Higher is a quicker slash.", new AcceptableValueRange<float>(0.8f, 3f)));
            // 0.85 -> 0.5 (user, 2026-11-15: more repeatable; the swing's own animation still has to end first). Key renamed
            // so the saved 0.85 doesn't stay
            _every = config.Bind(section, "Knife: shortest time between swings (s)", 0.5f, new ConfigDescription(
                "The shortest time from one knife swing to the next (holding or spamming melee can't go faster).", new AcceptableValueRange<float>(0.3f, 2f)));
            // The gun-bash didn't look right (user, 2026-11-26: "we need it to be like a proper gun away melee knife slash with a
            // proper sound"): EFT's own knife slash is the melee again; the bash stays as an option. New key so a saved "on"
            // doesn't carry over
            // Then (user, 2026-11-27: "make it so melee key makes hands and gun disappear it plays a quick swipe then unhides
            // them ... and make it make sense in co op too"): the Swipe, the default
            _style = config.Bind(section, "Knife: melee style", MeleeStyle.Swipe, new ConfigDescription(
                "Swipe: the arms and gun drop out of sight, a knife swipes across, they come back (instant, nothing in the hands changes). " +
                "EftKnife: EFT's own quick knife. GunBash: the gun swung across the screen."));
            // [side] then the swinger's knife template (UTF-8); an older game sends only the side (the 6Kh5 then)
            ZombiesNet.ListenMod(SwipeChannel, (from, data) =>
            {
                // "knife|milliseconds": how long the swiper's own slash lasts
                string[] parts = data != null && data.Length > 1 ? System.Text.Encoding.UTF8.GetString(data, 1, data.Length - 1).Split('|') : new string[0];
                int ms = 0;
                if (parts.Length > 1)
                    int.TryParse(parts[1], out ms);
                RemoteSwipe(from, data != null && data.Length > 0 && data[0] == 1 ? 1 : -1, parts.Length > 0 ? parts[0] : null,
                    ms > 0 ? Mathf.Clamp(ms / 1000f, 0.3f, 1.5f) : PlainSwipeTime);
            });
            // (no ' in a key: BepInEx throws, and the rest of the zombies settings were never made: the 2026-11-28 match
            // never loaded in, its loading music playing on)
            _gameAnim = config.Bind(section, "Knife: game knife animation", true, new ConfigDescription(
                "Swipe style: your arms do the game's own quick knife slash (sped up by \"Knife: swing animation speed\"). Off: a knife floats across the screen."));
            _lunge = config.Bind(section, "Knife: lunge (m)", 1.2f, new ConfigDescription(
                "How far the arcade melee lunges at a zombie just out of reach (0: no lunge).", new AcceptableValueRange<float>(0f, 2f)));
            Headset = config.Bind(section, "Headset sound (everyone)", HeadsetSound.None, new ConfigDescription(
                "What you hear through in a zombies match, whatever headset you wear (it's only a look): None = no headset " +
                "effect at all (the game's plain hearing), ComTac = the ComTac VI's, ComTac2 = the Peltor ComTac II's (louder " +
                "steps, quieter guns). Changes at once, mid-match too."));
            // Mid-match: EFT works the headset sound out again (user, 2026-12-11: "can be toggled on or off anytime even mid game")
            Headset.SettingChanged += (s, e) => ZombiesGearFree.HeadsetChanged();
        }

        public enum HeadsetSound { None, ComTac, ComTac2 }

        public static ConfigEntry<HeadsetSound> Headset;
        private static ConfigEntry<float> _animSpeed, _every, _lunge;
        public enum MeleeStyle { Swipe, EftKnife, GunBash }

        private static ConfigEntry<MeleeStyle> _style;

        public static MeleeStyle Style => _style?.Value ?? MeleeStyle.Swipe;

        /// <summary>The melee key bashes with the gun (no knife).</summary>
        public static bool Arcade => Style == MeleeStyle.GunBash;

        /// <summary>The knife's swing animation speed (ZombiesKnife).</summary>
        public static float AnimSpeed => _animSpeed?.Value ?? 1.7f;

        // The hit lands as the blade crosses the screen: 0.12 s at the old 2.8 speed, later as the swing slows
        private static float HitAfter => 0.12f * 2.8f / Mathf.Max(0.5f, AnimSpeed);
        private static float SwingEvery => _every?.Value ?? 0.5f;

        // One swing per swing animation (spamming F hit faster than the knife was seen to move, the user 2026-11-08);
        // the hit lands as the blade crosses the screen, a beat after the key
        private static float _nextSwing;

        /// <summary>The melee key: false while a swing is still going (no new stab sent then).</summary>
        public static bool TrySwing(Player me)
        {
            if (!ZombiesMatch.Active || me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                return true;
            // One swing at a time: the next only once the last one's animation is over (user, 2026-11-09: knifing
            // could be spammed with no animation)
            if (Time.time < _nextSwing || _pending || ZombiesKnife.Busy
                || me.HandsController != null && me.HandsController.GetType().Name.Contains("QuickKnife"))
                return false;
            _nextSwing = Time.time + SwingEvery;
            _pending = true;
            _swingId++;
            ZombiesPlugin.Instance.StartCoroutine(HitSoon(me, _swingId));
            return true;
        }

        // The hit waits for the blade: EFT's knife animation fires its own "hit now" event as the blade crosses the screen
        // (BaseKnifeController.IEventsConsumerOnFiringBullet). The old fixed 0.2 s landed the damage before the swing was
        // seen (the quick knife first draws), user 2026-11-09. Fallback: no event in time -> the hit lands anyway.
        private static bool _pending;
        private static int _swingId;

        private static System.Collections.IEnumerator HitSoon(Player me, int id)
        {
            yield return new WaitForSeconds(0.45f * 1.7f / Mathf.Max(0.8f, AnimSpeed));
            // With Fika the knife can come into the hands late (the host answers first): up to 1.5 s more for it
            float until = Time.time + 1.5f;
            while (_pending && id == _swingId && !ZombiesKnife.SwingSeen && Time.time < until)
                yield return null;
            if (_pending && id == _swingId)
            {
                _pending = false;
                // Only a swing that's really happening hits (EFT's knife in the hands): a swing that never started
                // lands nothing (it killed zombies with no animation at all)
                if (ZombiesKnife.SwingSeen)
                {
                    ZombiesDebug.Log("knife: no swing event from EFT's knife in time, hit landed anyway");
                    LandSound(me, Swing(me));
                }
                else
                    ZombiesDebug.Log("knife: the swing never started, no hit");
            }
        }

        /// <summary>EFT's knife animation event for the blade crossing: our swipe's hit lands now.</summary>
        public static void Patch(HarmonyLib.Harmony harmony)
        {
            PatchFire(harmony);
            var m = HarmonyLib.AccessTools.Method(typeof(Player.BaseKnifeController), nameof(Player.BaseKnifeController.IEventsConsumerOnFiringBullet));
            if (m == null)
            {
                ZombiesPlugin.Log.LogWarning("Zombies knife: EFT's swing event wasn't found; the hit lands on a timer");
                return;
            }
            harmony.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(ZombiesSwipe), nameof(BladeCrossed)));
        }

        private static void BladeCrossed(Player.BaseKnifeController __instance)
        {
            if (!_pending || !ZombiesMatch.Active)
                return;
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (me == null || !ReferenceEquals(me.HandsController, __instance))
                return;
            _pending = false;
            LandSound(me, Swing(me));
        }

        // ---------- No shooting while knifing (user, 2026-11-27: "people cant shoot whilst knifing") ----------

        /// <summary>A swipe or a bash is under way (the trigger can't be pulled).</summary>
        public static bool Knifing => ZombiesMatch.Active && (Time.time - _swipeAt < SwipeTime || Time.time - _bashAt < BashTime);

        // SetTriggerPressed on every firearm controller (EFT's and Fika's overrides): a pull refused while knifing
        private static void PatchFire(HarmonyLib.Harmony harmony)
        {
            int n = 0;
            var prefix = new HarmonyLib.HarmonyMethod(typeof(ZombiesSwipe), nameof(NoFireWhileKnifing));
            foreach (System.Type t in HarmonyLib.AccessTools.AllTypes().Where(t =>
                         (t.Assembly.GetName().Name == "Assembly-CSharp" || t.Assembly.GetName().Name.StartsWith("Fika"))
                         && typeof(Player.FirearmController).IsAssignableFrom(t)))
                foreach (var m in HarmonyLib.AccessTools.GetDeclaredMethods(t).Where(m => m.Name == nameof(Player.FirearmController.SetTriggerPressed)
                             && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(bool)))
                {
                    harmony.Patch(m, prefix: prefix);
                    n++;
                }
            ZombiesPlugin.Log.LogInfo($"Zombies melee: no shooting while knifing ({n} trigger method(s))");
        }

        private static bool NoFireWhileKnifing(Player.FirearmController __instance, object[] __args)
        {
            // Not while knifing, nor while reviving a teammate (the gun stays in hand for a revive now)
            if (!(__args.Length > 0 && __args[0] is bool pressed && pressed) || !Knifing && !ZombiesDowned.GunIsAway)
                return true;
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            return me == null || !ReferenceEquals(me.HandsController, __instance);
        }

        // A trigger held when the knife comes out is let go (pull again after the swing to fire)
        private static void LetGoOfTrigger(Player me)
        {
            try
            {
                if (me?.HandsController is Player.FirearmController fc && fc.IsTriggerPressed)
                    fc.SetTriggerPressed(false);
            }
            catch
            {
            }
        }

        // The swing's whoosh: only the first take (user, 2026-11-27: "needs to be the first swipe not the second higher one")
        private const string SwingSound = "zm_melee_swing_0";

        /// <summary>
        /// The blade landing (EFT's own knife hit is dropped, and its sound with it). User, 2026-11-27: "a fleshy sound when
        /// hitting a zombie the clunk can be when hitting anything but a zombie and just a swipe sound for air only":
        /// a zombie = the original's zombie knife cuts (zm_melee_flesh_#, BO3 zmb_knife_cut), a wall or a thing in reach =
        /// the blade clunk (zm_melee_hit_#), air = nothing more than the whoosh already played.
        /// </summary>
        private static void LandSound(Player me, Player hit)
        {
            if (hit != null)
            {
                ZombiesSounds.At("zm_melee_flesh_#", hit.Transform.position + Vector3.up * 1.1f, 0.9f, 25f);
                return;
            }
            if (me == null)
                return;
            Transform eye = me.CameraPosition != null ? me.CameraPosition : me.Transform.Original;
            if (Physics.Raycast(eye.position, eye.forward, out RaycastHit wall, Mathf.Min(Range, 1.8f),
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                ZombiesSounds.At("zm_melee_hit_#", wall.point, 0.8f, 20f);
        }

        // ---------- Moving while knifing (user, 2026-11-27: "unless lunging (of which you are stuck until the knife
        // animation is done) you can move slightly whilst knifing in air like in codz the method to not get stuck in a
        // lunge knife is to walk back and knife") ----------

        private static float _slowUntil = -10f, _lockUntil = -10f;
        // Full walk speed through a swing (user, 2026-12-01: "keep full walk speed when meleeing"); only a lunge locks you
        private const float SwingMove = 1f;

        /// <summary>Your walk and sprint speed now (ZombiesPerks): full through a swing, all but stopped through a lunge's.</summary>
        public static float MoveFactor => !ZombiesMatch.Active ? 1f : Time.time < _lockUntil ? 0.02f : Time.time < _slowUntil ? SwingMove : 1f;

        // Walking back: no lunge (the original's way out of being stuck in one)
        private static bool BackingOff => Input.GetKey(ZombiesControls.Key(ZombiesControls.Act.Back)) && !Input.GetKey(ZombiesControls.Key(ZombiesControls.Act.Forward));

        // ---------- The arcade melee (user, 2026-11-26: "i dont like how much pause we need to add to current melee so it
        // wont break weapon drawing and cause hand bugs") ----------

        private static float _bashAt = -10f, _nextBash;
        // One swing only, always the same way: the first one (user, 2026-11-27: "the knife should only do the one swing";
        // it went one way then the other, press by press)
        private static int _bashSide = -1;
        private const float BashTime = 0.28f, BashEvery = 0.45f;

        /// <summary>
        /// The melee key, arcade style: the hit lands at once on the nearest zombie in reach (a short lunge first at one
        /// just out of it), the arms and gun swipe across the screen, nothing in the hands changes. False: too soon.
        /// </summary>
        public static bool TryBash(Player me)
        {
            if (!ZombiesMatch.Active || me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up || Time.time < _nextBash)
                return false;
            string hands = me.HandsController?.GetType().Name ?? "";
            if (hands.Contains("QuickGrenade") || hands.Contains("QuickKnife") || hands.Contains("Grenade") || ZombiesQuickGrenade.Busy)
                return false;
            _nextBash = Time.time + BashEvery;
            _bashAt = Time.time;
            LetGoOfTrigger(me);
            // (no longer alternates: one swing, _bashSide fixed)
            ZombiesSounds.Head(SwingSound, 0.75f);
            _slowUntil = Time.time + BashTime;
            Player target = Nearest(me, Range + (_lunge?.Value ?? 1.2f), out float d);
            ZombiesPlugin.Instance.StartCoroutine(Bash(me, target, d, 0.05f, Time.time + BashTime));
            return true;
        }

        private static System.Collections.IEnumerator Bash(Player me, Player target, float d, float hitAfter, float swingEnds)
        {
            // Just out of reach: a quick lunge at it first (never into a wall); walking back never lunges
            float lunge = Mathf.Min(_lunge?.Value ?? 1.2f, Mathf.Max(0f, d - 1.1f));
            if (target != null && lunge > 0.05f && d > Range * 0.6f && !BackingOff)
            {
                Vector3 dir = target.Transform.position - me.Transform.position;
                dir.y = 0f;
                dir.Normalize();
                Vector3 chest = me.Transform.position + Vector3.up * 1.0f;
                if (!Physics.Raycast(chest, dir, lunge + 0.4f, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                {
                    // Stuck only while the lunge carries you (user, 2026-12-08: "knife lunge movement freeze up is long":
                    // the lock held you until the swing ended, about 0.3 s at 2% speed, then the walk had to build up again)
                    _lockUntil = Time.time + 0.22f;
                    float moved = 0f, start = Time.time;
                    while (moved < lunge && Time.time - start < 0.2f && me != null)
                    {
                        float step = Mathf.Min(lunge - moved, lunge * Time.deltaTime / 0.1f);
                        // Through the character's own collision, as walking is (a bug report, 2026-12-04: spamming the
                        // knife put players through barricades and walls: the lunge set the position straight, and its one
                        // chest-high ray let it slip through a window over the sill or under a rail). The speed limit is
                        // lifted for the step, as EFT does for a moving platform; blocked: the lunge ends there.
                        if (!LungeStep(me, dir * step))
                            break;
                        moved += step;
                        yield return null;
                    }
                    // The lunge is over (arrived or blocked): you walk again at once
                    _lockUntil = Time.time;
                }
            }
            else
                yield return new WaitForSeconds(hitAfter);
            if (me == null || !ZombiesMatch.Active || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                yield break;
            LandSound(me, Swing(me));
        }

        // One step of a lunge through the player's character controller: false when something stopped most of it
        private static bool LungeStep(Player me, Vector3 step)
        {
            var cc = me.CharacterController;
            if (cc == null)
                return false;
            Vector3 before = me.Transform.position;
            float limit = cc.SpeedLimit;
            cc.SpeedLimit = -1f;
            try
            {
                cc.Move(step, Mathf.Max(Time.deltaTime, 0.001f));
            }
            finally
            {
                cc.SpeedLimit = limit;
            }
            Vector3 went = me.Transform.position - before;
            went.y = 0f;
            return went.magnitude >= step.magnitude * 0.5f;
        }

        // ---------- The Swipe (the default melee): arms and gun drop away, a knife swipes, they come back ----------

        private const string SwipeChannel = "kz_swipe";
        // One swipe, then a short pause before the next (user, 2026-11-27: "one slash ... slight pause till next melee").
        // With the game's own knife animation (KnifeView) the swipe lasts that clip's played part
        // The pause after the slash ends before the next can start: 0.5 s (user, 2026-11-29: "give like a half second delay
        // after end of a melee to be able to do the next one"; was 0.25)
        private const float PlainSwipeTime = 0.4f, SwipeGap = 0.5f;
        private static float SwipeTime => _viewOn && _view != null ? _view.Duration : PlainSwipeTime;
        private static float SwipeEvery => SwipeTime + SwipeGap;
        // The hands and gun hidden from the swipe's start to here (a fraction of it), back after: the whole swipe while the
        // game's knife animation plays (its own hands are on screen)
        private static float HiddenUntil => _viewOn ? 1f : 0.82f;
        // EFT's 6Kh5 bayonet: the knife seen swiping
        private const string KnifeTpl = "5bffdc370db834001d23eca8";
        private static float _swipeAt = -10f;
        private static GameObject _knife;
        private static Vector3 _knifeAxis = Vector3.forward, _knifeFlat = Vector3.right;
        private static bool _knifeLoading;

        /// <summary>The melee key, Swipe style: false when too soon.</summary>
        public static bool TrySwipe(Player me)
        {
            if (!ZombiesMatch.Active || me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up || Time.time < _nextBash)
                return false;
            string hands = me.HandsController?.GetType().Name ?? "";
            if (hands.Contains("QuickGrenade") || hands.Contains("QuickKnife") || hands.Contains("Grenade") || ZombiesQuickGrenade.Busy)
                return false;
            LoadKnife();
            // The game's own knife slash, arms and all (user, 2026-11-28: "the melee still looks clunky too. can use the
            // games melee anim for it so it looks right we just make it arcade like ours"), else the knife floated across
            _viewOn = false;
            if (_view != null && (_gameAnim?.Value ?? true))
                _viewOn = _view.Play(me);
            _nextBash = Time.time + SwipeEvery;
            _swipeAt = Time.time;
            LetGoOfTrigger(me);
            _streakAt = _viewOn ? -10f : Time.time + 0.07f;
            // (no longer alternates: one swing, _bashSide fixed)
            ZombiesSounds.Head(SwingSound, 0.8f);
            // The arms, gun and ammo counter gone for the swipe (user, 2026-11-27: "the hands stay visible"): this game's
            // own drawing only, the team sees this player as ever
            HideHands(me);
            // The team hears it and sees the knife go by on this player
            try
            {
                ZombiesNet.SendMod(SwipeChannel, new[] { (byte)(_bashSide > 0 ? 1 : 0) }.Concat(System.Text.Encoding.UTF8.GetBytes(
                    (_knifeTpl ?? KnifeTpl) + "|" + Mathf.RoundToInt(SwipeTime * 1000f))).ToArray());
            }
            catch
            {
            }
            _slowUntil = Time.time + SwipeTime;
            Player target = Nearest(me, Range + (_lunge?.Value ?? 1.2f), out float d);
            // The hit lands as the blade crosses the middle of the screen
            ZombiesPlugin.Instance.StartCoroutine(Bash(me, target, d, _viewOn ? _view.HitAfter : 0.12f, Time.time + SwipeTime));
            return true;
        }

        private static KnifeView _view;
        private static bool _viewOn;
        private static ConfigEntry<bool> _gameAnim;

        /// <summary>
        /// EFT's own quick-knife slash in first person (its clip knife_fire_quick on the 6Kh5's hands rig, your own arms skinned
        /// onto that rig), played sped up as the arcade swipe: nothing in your hands changes (EFT's real quick knife swapped
        /// the hands and broke weapon drawing, user 2026-11-26), the rig is put where EFT puts any hands rig (the hands
        /// controller's object: at the ribcage, turned to the hands), so it frames as the game's own knife does. Posed after
        /// the game each frame, before skinning; hidden between swipes.
        /// </summary>
        [DefaultExecutionOrder(32030)]
        internal sealed class KnifeView : MonoBehaviour
        {
            // The part of the clip played: from the hand coming up into view to it dropping out of it; the blade crosses
            // the middle at Cross (measured offline on the clip: palm right of the view at 0.35, centre ahead at 0.40)
            private const float From = 0.12f, To = 0.9f, Cross = 0.37f;
            private const string ClipName = "knife_fire_quick", FallbackClip = "knife_fire1";
            private AnimationClip _clip;
            private Animator _anim;
            private UnityEngine.Playables.PlayableGraph _graph;
            private UnityEngine.Animations.AnimationClipPlayable _play;
            private Dictionary<string, Transform> _bones;
            private Transform _rig;
            private GameObject _arms;
            private Player _armsOf, _me;
            private float _start = -10f;

            private float Speed => Mathf.Max(0.5f, AnimSpeed);

            /// <summary>How long the swipe's animation runs (s).</summary>
            public float Duration => _clip != null ? _clip.length * (To - From) / Speed : PlainSwipeTime;

            /// <summary>When the blade crosses the middle of the screen (s after the press): the hit lands then.</summary>
            public float HitAfter => _clip != null ? _clip.length * (Cross - From) / Speed : 0.12f;

            /// <summary>The view, from the 6Kh5's model (its hands rig is in it); null when it hasn't got one.</summary>
            public static KnifeView Make(GameObject model)
            {
                GameObject go = Instantiate(model);
                go.name = "kz_knife_view";
                go.SetActive(false);
                DontDestroyOnLoad(go);
                go.transform.localScale = Vector3.one;
                Transform cam = go.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Camera_animated");
                Animator anim = cam != null ? cam.parent.GetComponent<Animator>() : null;
                if (anim == null)
                {
                    Destroy(go);
                    ZombiesPlugin.Log.LogWarning("Zombies melee: the knife has no hands rig; the swipe floats the knife instead");
                    return null;
                }
                AnimationClip clip = Find(anim);
                if (clip == null)
                {
                    string had = string.Join(", ", anim.runtimeAnimatorController?.animationClips?.Where(x => x != null).Select(x => x.name).Distinct().Take(30)
                                                   ?? Enumerable.Empty<string>());
                    Destroy(go);
                    ZombiesPlugin.Log.LogWarning($"Zombies melee: no slash animation in this knife's own animator ({anim.runtimeAnimatorController?.name ?? "none"}: {had}); the swipe floats the knife instead");
                    return null;
                }
                string controller = anim.runtimeAnimatorController?.name ?? "none";
                var v = go.AddComponent<KnifeView>();
                v._clip = clip;
                v._anim = anim;
                v._rig = anim.transform;
                v._bones = new Dictionary<string, Transform>();
                foreach (Transform t in v._rig.GetComponentsInChildren<Transform>(true))
                    if (!v._bones.ContainsKey(t.name))
                        v._bones[t.name] = t;
                // The rig's own controller off: only our clip moves it
                anim.runtimeAnimatorController = null;
                anim.applyRootMotion = false;
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.enabled = true;
                foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                v._graph = UnityEngine.Playables.PlayableGraph.Create("kz_knife_view");
                v._graph.SetTimeUpdateMode(UnityEngine.Playables.DirectorUpdateMode.Manual);
                v._play = UnityEngine.Animations.AnimationClipPlayable.Create(v._graph, clip);
                v._play.SetApplyFootIK(false);
                var output = UnityEngine.Animations.AnimationPlayableOutput.Create(v._graph, "kz_knife", anim);
                output.SetSourcePlayable(v._play);
                // The clip really moves this rig (a clip made for another rig moves none of its bones: a frozen knife).
                // Measured switched on (an inactive animator isn't posed), in this frame, so it's never drawn
                go.SetActive(true);
                float moved = v.Moves();
                go.SetActive(false);
                if (moved < 0.5f)
                {
                    Destroy(go);
                    ZombiesPlugin.Log.LogWarning($"Zombies melee: {clip.name} ({controller}) doesn't move this knife's hands rig ({moved:0.0} deg); the swipe floats the knife instead");
                    return null;
                }
                ZombiesPlugin.Log.LogInfo($"Zombies melee: the game's knife slash ready ({clip.name} from {controller}, {clip.length:0.00} s, played {v.Duration:0.00} s, hit at {v.HitAfter:0.00} s, bones turn {moved:0} deg)");
                return v;
            }

            /// <summary>
            /// This knife's own quick slash, from its own animator only. Every melee weapon names its clips after itself
            /// (the Akula push dagger: dagger_fire_quick, the kukri: kukri_fire_quick, the axes: axe_fire_quick; only the
            /// stock knives have knife_fire_quick), and each has a "_collider" twin that moves the hit box, not the hands.
            /// The old search by the one name fell back to any loaded knife_fire_quick: another knife's clip, whose bone
            /// paths aren't on this rig, so nothing moved and the knife hung frozen in view (user, 2026-11-29).
            /// </summary>
            private static AnimationClip Find(Animator anim)
            {
                List<AnimationClip> own = anim.runtimeAnimatorController?.animationClips?
                    .Where(x => x != null && x.name.IndexOf("collid", System.StringComparison.OrdinalIgnoreCase) < 0 && x.name.IndexOf("colid", System.StringComparison.OrdinalIgnoreCase) < 0)
                    .Distinct().ToList() ?? new List<AnimationClip>();
                return own.FirstOrDefault(x => x.name == ClipName)
                       ?? own.FirstOrDefault(x => x.name.EndsWith("_fire_quick", System.StringComparison.OrdinalIgnoreCase))
                       ?? own.FirstOrDefault(x => x.name.IndexOf("fire_quick", System.StringComparison.OrdinalIgnoreCase) >= 0)
                       ?? own.FirstOrDefault(x => x.name == FallbackClip)
                       ?? own.FirstOrDefault(x => x.name.EndsWith("_fire1", System.StringComparison.OrdinalIgnoreCase) || x.name.EndsWith("_fire_0", System.StringComparison.OrdinalIgnoreCase))
                       ?? own.FirstOrDefault(x => x.name.IndexOf("_fire", System.StringComparison.OrdinalIgnoreCase) >= 0);
            }

            // How far the rig's bones turn between the start of the played part and the blade's crossing (degrees, summed)
            private float Moves()
            {
                Transform[] all = _rig.GetComponentsInChildren<Transform>(true);
                _play.SetTime(_clip.length * From);
                _graph.Evaluate(0f);
                var before = all.Select(t => t.localRotation).ToArray();
                _play.SetTime(_clip.length * Cross);
                _graph.Evaluate(0f);
                float sum = 0f;
                for (int i = 0; i < all.Length; i++)
                    sum += Quaternion.Angle(before[i], all[i].localRotation);
                return sum;
            }

            /// <summary>
            /// How this knife is held, as its blade crosses in its own slash: the knife's main mesh (its place in the model's
            /// list) against the right palm, and how the wrist and fingers are turned. Null when the rig hasn't got them.
            /// </summary>
            public KnifeHold ReadHold(int mesh)
            {
                if (mesh < 0 || !_bones.TryGetValue(PalmName, out Transform palm))
                    return null;
                bool was = gameObject.activeSelf;
                gameObject.SetActive(true);
                try
                {
                    _play.SetTime(_clip.length * Cross);
                    _graph.Evaluate(0f);
                    MeshFilter[] all = GetComponentsInChildren<MeshFilter>(true);
                    if (mesh >= all.Length)
                        return null;
                    Transform m = all[mesh].transform;
                    Quaternion back = Quaternion.Inverse(palm.rotation);
                    var hold = new KnifeHold { Mesh = mesh, Pos = back * (m.position - palm.position), Rot = back * m.rotation };
                    foreach (var b in _bones)
                        if (b.Key == PalmName || b.Key.StartsWith(DigitName))
                            hold.Hand[b.Key] = b.Value.localRotation;
                    // A rig whose knife hangs elsewhere says nothing about the grip
                    return hold.Pos.magnitude < 0.6f && hold.Hand.Count > 5 ? hold : null;
                }
                finally
                {
                    gameObject.SetActive(was);
                }
            }

            /// <summary>Starts a swipe's animation for you; false if it can't (no hands rig to follow, no arms).</summary>
            public bool Play(Player me)
            {
                Transform hands = me?.HandsController?.ControllerGameObject != null ? me.HandsController.ControllerGameObject.transform : null;
                if (hands == null || !_graph.IsValid())
                    return false;
                int layer = Arms(me);
                if (layer < 0)
                    return false;
                foreach (Transform t in GetComponentsInChildren<Transform>(true))
                    t.gameObject.layer = layer;
                _me = me;
                _start = Time.time;
                gameObject.SetActive(true);
                Pose(hands, 0f);
                return true;
            }

            // Your arms (the hands skin your character wears) skinned onto the rig's arm bones, made once per player.
            // Returns the layer they draw on (your own arms'), or -1
            private int Arms(Player me)
            {
                SkinnedMeshRenderer src = null;
                try
                {
                    if (me.PlayerBody != null && me.PlayerBody.BodySkins.TryGetValue(EBodyModelPart.Hands, out EFT.Visual.LoddedSkin skin)
                        && skin != null && skin._lods != null && skin._lods.Length > 0)
                        src = skin._lods[0].SkinnedMeshRenderer;
                }
                catch (System.Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies melee: your arms weren't found ({e.Message})");
                }
                if (src == null || src.sharedMesh == null)
                    return -1;
                if (_arms != null && ReferenceEquals(_armsOf, me))
                    return src.gameObject.layer;
                if (_arms != null)
                    Destroy(_arms);
                // Copied switched off (no script of the game's wakes on it), every script taken off, then rebound
                var holder = new GameObject("kz_arms_holder");
                holder.SetActive(false);
                GameObject copy = Instantiate(src.gameObject, holder.transform);
                foreach (MonoBehaviour mb in copy.GetComponentsInChildren<MonoBehaviour>(true))
                    DestroyImmediate(mb);
                var smr = copy.GetComponent<SkinnedMeshRenderer>();
                Transform[] from = src.bones;
                int missing = 0;
                var bones = new Transform[from.Length];
                for (int i = 0; i < from.Length; i++)
                {
                    if (from[i] != null && _bones.TryGetValue(from[i].name, out Transform t))
                        bones[i] = t;
                    else
                    {
                        bones[i] = _rig;
                        missing++;
                    }
                }
                smr.bones = bones;
                smr.rootBone = src.rootBone != null && _bones.TryGetValue(src.rootBone.name, out Transform rb) ? rb : _rig;
                smr.updateWhenOffscreen = true;
                smr.forceRenderingOff = false;
                smr.enabled = true;
                smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                copy.transform.SetParent(transform, false);
                copy.SetActive(true);
                Destroy(holder);
                _arms = copy;
                _armsOf = me;
                ZombiesPlugin.Log.LogInfo($"Zombies melee: your arms ({src.name}) on the knife's hands rig: {from.Length - missing}/{from.Length} bones matched");
                return src.gameObject.layer;
            }

            private void Pose(Transform hands, float u)
            {
                transform.SetPositionAndRotation(hands.position, hands.rotation);
                _play.SetTime(_clip.length * Mathf.Lerp(From, To, Mathf.Clamp01(u)));
                _graph.Evaluate(0f);
            }

            private void LateUpdate()
            {
                float u = (Time.time - _start) / Duration;
                Transform hands = _me?.HandsController?.ControllerGameObject != null ? _me.HandsController.ControllerGameObject.transform : null;
                if (u >= 1f || hands == null || !ZombiesMatch.Active || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                {
                    Stop();
                    return;
                }
                Pose(hands, u);
            }

            public void Stop()
            {
                _start = -10f;
                _me = null;
                if (gameObject.activeSelf)
                    gameObject.SetActive(false);
            }

            private void OnDestroy()
            {
                if (_graph.IsValid())
                    _graph.Destroy();
            }
        }

        // What the swipe switched off (and only that comes back on)
        private static readonly List<Renderer> Hidden = new List<Renderer>();
        private static int _handsLayer = -1;

        /// <summary>Your arms and gun are hidden for a swipe (the ammo counter keeps out of the way too).</summary>
        public static bool Hiding => Time.time - _swipeAt < SwipeTime * HiddenUntil && ZombiesMatch.Active;

        // Every renderer of the gun in the hands and of your own body, off for this game's camera (put back by ShowHands).
        // Moving the weapon root before the camera drew left the arms where they were (their skinning is done by then)
        private static void HideHands(Player me)
        {
            ShowHands();
            var roots = new List<GameObject>();
            if (me.HandsController?.ControllerGameObject != null)
                roots.Add(me.HandsController.ControllerGameObject);
            if (me.PlayerBody != null)
                roots.Add(me.PlayerBody.gameObject);
            foreach (GameObject root in roots)
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
                    if (r != null && !r.forceRenderingOff && r.enabled)
                    {
                        if (_handsLayer < 0 && root == roots[0])
                            _handsLayer = r.gameObject.layer;
                        r.forceRenderingOff = true;
                        Hidden.Add(r);
                    }
        }

        private static void ShowHands()
        {
            foreach (Renderer r in Hidden)
                if (r != null)
                    r.forceRenderingOff = false;
            Hidden.Clear();
        }

        // The knife the model and slash were made from, and when the player's own was last looked at
        private static string _knifeTpl;
        private static float _knifeLook = -10f;
        private static string _wantKnife = KnifeTpl;
        // Knives whose model couldn't be made: the 6Kh5 for them
        private static readonly HashSet<string> FailedKnives = new HashSet<string>();

        /// <summary>The knife you brought (your scabbard's, user 2026-11-28: "can the knife in the melee and its anim be the
        /// one the player brings in"), else the game's 6Kh5.</summary>
        private static string MyKnife()
        {
            if (Time.time - _knifeLook < 1f)
                return _wantKnife;
            _knifeLook = Time.time;
            try
            {
                Item k = Singleton<GameWorld>.Instance?.MainPlayer?.Inventory?.Equipment?.GetSlot(EquipmentSlot.Scabbard)?.ContainedItem;
                _wantKnife = k != null && !FailedKnives.Contains(k.TemplateId.ToString()) ? k.TemplateId.ToString() : KnifeTpl;
            }
            catch
            {
                _wantKnife = KnifeTpl;
            }
            return _wantKnife;
        }

        /// <summary>The knife's model (kept hidden) and its slash, from the knife you brought; made again when that changes.</summary>
        public static void LoadKnife()
        {
            if (_knifeLoading || !Singleton<ItemFactory>.Instantiated)
                return;
            string want = MyKnife();
            if (_knife != null && _knifeTpl == want)
                return;
            if (_knife != null)
            {
                // Another knife now: the old model and its slash go
                UnityEngine.Object.Destroy(_knife);
                _knife = null;
                if (_view != null)
                    UnityEngine.Object.Destroy(_view.gameObject);
                _view = null;
                _viewOn = false;
            }
            _knifeLoading = true;
            _knifeTpl = want;
            ZombiesPlugin.Instance.StartCoroutine(MakeKnife(want));
        }

        private static System.Collections.IEnumerator MakeKnife(string tpl)
        {
            Item item = null;
            try
            {
                item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
                ZombiesPlugin.Log.LogInfo($"Zombies melee: the knife is {item?.LocalizedName() ?? tpl}");
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies melee: no knife model ({e.Message}); the swipe shows its streak only");
            }
            if (item == null)
            {
                _knifeLoading = false;
                FailedKnives.Add(tpl);
                yield break;
            }
            GameObject go = null;
            yield return BoxGuns.MakeItemModel(item, made => go = made);
            _knifeLoading = false;
            if (go == null)
            {
                FailedKnives.Add(tpl);
                yield break;
            }
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.SetActive(false);
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // The game's knife slash for your own swipe (its hands rig is in this model), made before the model is resized
            try
            {
                _view = KnifeView.Make(go);
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies melee: the game's knife slash couldn't be set up ({e.Message}); the swipe floats the knife instead");
            }
            BladeAxes(go, out _knifeAxis, out _knifeFlat);
            _knife = go;
            ZombiesPlugin.Log.LogInfo($"Zombies melee: knife ready for the swipe (blade along {_knifeAxis})");
        }

        /// <summary>A knife model's blade direction and flat in its own space (the longest side of its meshes, from the grip
        /// at its pivot to the tip; the thinnest side is the flat), and the model scaled to a 0.3 m blade.</summary>
        private static void BladeAxes(GameObject go, out Vector3 axisOut, out Vector3 flatOut) => BladeAxes(go, out axisOut, out flatOut, out _);

        /// <summary>As above, plus the middle of its handle in the model's own space (a fifth of the way from the butt to the
        /// tip): what goes in a teammate's fist. Item models' pivots sit anywhere, so placing the pivot at the palm left the
        /// knife floating off the hand (user, 2026-11-29: "melees not in hand still").</summary>
        private static void BladeAxes(GameObject go, out Vector3 axisOut, out Vector3 flatOut, out Vector3 gripOut)
        {
            axisOut = Vector3.forward;
            flatOut = Vector3.right;
            gripOut = Vector3.zero;
            var b = new Bounds();
            bool any = false;
            // Only the knife as drawn up close: its enabled pieces in the first level of detail (a far LOD or a switched-off
            // piece measured too put a teammate's Cultist knife's grip off the hand: user, 2026-11-30 "knife was in the air")
            var firstLod = new HashSet<Renderer>();
            foreach (LODGroup lg in go.GetComponentsInChildren<LODGroup>(true))
            {
                LOD[] lods = lg.GetLODs();
                if (lods.Length > 0)
                    foreach (Renderer r in lods[0].renderers)
                        if (r != null)
                            firstLod.Add(r);
            }
            bool anyLod = go.GetComponentsInChildren<LODGroup>(true).Length > 0;
            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null)
                    continue;
                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled || anyLod && mf.GetComponentInParent<LODGroup>() != null && !firstLod.Contains(mr))
                    continue;
                Matrix4x4 m = go.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                Bounds mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = m.MultiplyPoint3x4(mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (!any)
                        b = new Bounds(c, Vector3.zero);
                    else
                        b.Encapsulate(c);
                    any = true;
                }
            }
            if (any)
            {
                Vector3 s = b.size;
                int axis = s.x >= s.y && s.x >= s.z ? 0 : s.y >= s.z ? 1 : 2;
                int flat = Enumerable.Range(0, 3).Where(i => i != axis).OrderBy(i => s[i]).First();
                axisOut = Vector3.zero;
                axisOut[axis] = b.center[axis] >= 0f ? 1f : -1f;
                flatOut = Vector3.zero;
                flatOut[flat] = 1f;
                float len = s[axis];
                // The butt is the end away from the tip (the tip is the side the bounds lean to)
                gripOut = b.center - axisOut * (len * 0.5f) + axisOut * (len * 0.2f);
                ZombiesDebug.Log($"melee: {go.name} measured {s.x:0.000} x {s.y:0.000} x {s.z:0.000}, centre {b.center}, blade along {axisOut}, grip {gripOut}");
                if (len > 0.01f)
                    go.transform.localScale *= 0.3f / len;
            }
        }

        // ---------- Teammates' knives (user, 2026-11-29: a teammate's slash showed with the VIEWER's own knife): each
        // swipe message carries the swinger's knife; its model made once per knife and kept (pooled for overlapping swipes) ----------
        private const string PalmName = "Base HumanRPalm", DigitName = "Base HumanRDigit";

        internal sealed class KnifeHold
        {
            public int Mesh;
            public Vector3 Pos;
            public Quaternion Rot;
            public readonly Dictionary<string, Quaternion> Hand = new Dictionary<string, Quaternion>();
        }

        // The mesh that shows the knife up close: the biggest enabled one of the first level of detail (its place in the list)
        private static int MainMesh(GameObject go)
        {
            var first = new HashSet<Renderer>(go.GetComponentsInChildren<LODGroup>(true).Select(g => g.GetLODs())
                .Where(l => l.Length > 0).SelectMany(l => l[0].renderers).Where(r => r != null));
            MeshFilter[] all = go.GetComponentsInChildren<MeshFilter>(true);
            int best = -1;
            float size = 0f;
            for (int i = 0; i < all.Length; i++)
            {
                MeshRenderer r = all[i].GetComponent<MeshRenderer>();
                if (all[i].sharedMesh == null || r == null || !r.enabled || first.Count > 0 && !first.Contains(r))
                    continue;
                float s = all[i].sharedMesh.bounds.size.magnitude;
                if (s > size)
                {
                    size = s;
                    best = i;
                }
            }
            return best;
        }

        // The knife's hold from its own rig (a copy of the model, gone again at once), or null: placed by its measurements
        private static KnifeHold ReadHold(GameObject model)
        {
            KnifeView view = null;
            try
            {
                int mesh = MainMesh(model);
                view = mesh < 0 ? null : KnifeView.Make(model);
                return view != null ? view.ReadHold(mesh) : null;
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"melee: {model.name}'s hold not read ({e.Message})");
                return null;
            }
            finally
            {
                if (view != null)
                    UnityEngine.Object.Destroy(view.gameObject);
            }
        }

        private sealed class OtherKnife
        {
            public KnifeHold Hold;
            public GameObject Template;
            public Vector3 Axis = Vector3.forward, Flat = Vector3.right, Grip;
            public readonly List<GameObject> Pool = new List<GameObject>();
        }

        private static readonly Dictionary<string, OtherKnife> OtherKnives = new Dictionary<string, OtherKnife>();
        private static readonly HashSet<string> OtherKnivesLoading = new HashSet<string>();

        /// <summary>A copy of that knife ready to swing (and its blade axes), or null while it's still being made.</summary>
        private static GameObject TeammateKnife(string tpl, out Vector3 axis, out Vector3 flat, out Vector3 grip, out KnifeHold hold)
        {
            hold = null;
            axis = Vector3.forward;
            flat = Vector3.right;
            grip = Vector3.zero;
            if (string.IsNullOrEmpty(tpl))
                tpl = KnifeTpl;
            if (!OtherKnives.TryGetValue(tpl, out OtherKnife k) || k.Template == null)
            {
                if (OtherKnivesLoading.Add(tpl))
                    ZombiesPlugin.Instance.StartCoroutine(MakeTeammateKnife(tpl));
                return null;
            }
            axis = k.Axis;
            flat = k.Flat;
            grip = k.Grip;
            hold = k.Hold;
            k.Pool.RemoveAll(g => g == null);
            GameObject copy = k.Pool.FirstOrDefault(g => !g.activeSelf);
            if (copy == null)
            {
                copy = UnityEngine.Object.Instantiate(k.Template);
                UnityEngine.Object.DontDestroyOnLoad(copy);
                k.Pool.Add(copy);
            }
            copy.SetActive(true);
            return copy;
        }

        private static System.Collections.IEnumerator MakeTeammateKnife(string tpl)
        {
            Item item = null;
            try
            {
                item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"melee: teammate's knife {tpl} not made ({e.Message})");
            }
            GameObject go = null;
            if (item != null)
                yield return BoxGuns.MakeItemModel(item, made => go = made);
            OtherKnivesLoading.Remove(tpl);
            if (go == null)
            {
                // That knife can't be made here: the 6Kh5 for it from now on
                if (tpl != KnifeTpl)
                    OtherKnives[tpl] = OtherKnives.TryGetValue(KnifeTpl, out OtherKnife plain) ? plain : null;
                yield break;
            }
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.SetActive(false);
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // Its hold first (its rig at its own size); held that way it keeps that size too
            var k = new OtherKnife { Template = go, Hold = ReadHold(go) };
            BladeAxes(go, out k.Axis, out k.Flat, out k.Grip);
            if (k.Hold != null)
                go.transform.localScale = Vector3.one;
            OtherKnives[tpl] = k;
            ZombiesPlugin.Log.LogInfo($"Zombies melee: a teammate's knife ({item?.LocalizedName() ?? tpl}) ready for their swipes ({(k.Hold != null ? $"held as its own rig holds it, {k.Hold.Hand.Count} hand bones, {k.Hold.Pos.magnitude * 100f:0} cm from the palm" : "placed by its measurements")})");
        }

        // Where the knife is at u (0..1 through the swipe) for a view: from one side, high, to the other, low
        private static void PlaceKnife(GameObject knife, Vector3 eye, Vector3 fwd, Vector3 up, Vector3 right, float u, int side, float reach, Vector3? axis = null, Vector3? flat = null)
        {
            float e = u * u * (3f - 2f * u);
            Vector3 dir = Quaternion.AngleAxis(Mathf.Lerp(55f, -55f, e) * side, up) * Quaternion.AngleAxis(Mathf.Lerp(-18f, 22f, e), right) * fwd;
            Vector3 at = eye + fwd * reach * 0.75f + right * Mathf.Lerp(0.2f, -0.2f, e) * side + up * Mathf.Lerp(0.02f, -0.14f, e);
            // The blade along its way, its flat facing the swing (a teammate's knife: its own axes)
            Quaternion model = Quaternion.LookRotation(axis ?? _knifeAxis, flat ?? _knifeFlat);
            Quaternion want = Quaternion.LookRotation(dir, Vector3.Cross(dir, up).normalized * side);
            knife.transform.SetPositionAndRotation(at, want * Quaternion.Inverse(model));
        }

        // A teammate's swipe: their swing heard where they are, their gun hidden a moment, a knife across in front of them
        private static readonly HashSet<string> ArmLogged = new HashSet<string>();

        private static void RemoteSwipe(string from, int side, string knifeTpl, float seconds)
        {
            if (!ZombiesMatch.Active || string.IsNullOrEmpty(from))
                return;
            GameWorld world = Singleton<GameWorld>.Instance;
            Player p = world?.AllAlivePlayersList?.FirstOrDefault(x => x != null && x.ProfileId == from);
            if (p == null || p.IsYourPlayer)
                return;
            ZombiesSounds.At(SwingSound, p.Transform.position + Vector3.up * 1.4f, 0.75f, 20f);
            ZombiesPlugin.Instance.StartCoroutine(RemoteSwipeShow(p, side, knifeTpl, seconds));
        }

        private static System.Collections.IEnumerator RemoteSwipeShow(Player p, int side, string knifeTpl, float seconds)
        {
            var hidden = new List<Renderer>();
            GameObject inHands = p.HandsController?.ControllerGameObject;
            if (inHands != null)
                foreach (Renderer r in inHands.GetComponentsInChildren<Renderer>(false))
                    if (!r.forceRenderingOff)
                    {
                        r.forceRenderingOff = true;
                        hidden.Add(r);
                    }
            // The swinger's own knife (null the first time it's seen, while its model is made: the arm swings empty-handed)
            GameObject knife = TeammateKnife(knifeTpl, out Vector3 bladeAxis, out Vector3 bladeFlat, out Vector3 bladeGrip, out KnifeHold hold);
            // Their knife green too when they have Widow's Wine (it's a pooled copy: set each swing)
            SetGreen(knife, p != null && ZombiesWidow.HasWidow(p.ProfileId));
            // The arm swings it (user, 2026-11-27: "other players would see them knifing in an anim"): the knife in the right
            // hand, the arm slashing across; a body without the arm's bones gets the old knife across in front of it
            bool armed = ArmSlash.Play(p, side, knife, bladeAxis, bladeFlat, bladeGrip, seconds, hold);
            if (ArmLogged.Add(p.ProfileId))
                ZombiesPlugin.Log.LogInfo($"Zombies melee: {p.Profile?.Nickname}'s slashes shown {(armed ? "on their arm" : "as a knife in front of them (their arm's bones weren't found)")}, knife {knifeTpl ?? KnifeTpl}");
            float start = Time.time;
            while (Time.time - start < seconds && p != null)
            {
                if (knife != null && !armed)
                {
                    Transform body = p.Transform.Original;
                    Vector3 fwd = body.forward, up = Vector3.up, right = body.right;
                    PlaceKnife(knife, body.position + up * 1.35f, fwd, up, right, Mathf.Clamp01((Time.time - start - 0.05f) / (seconds * 0.7f)), side, 0.6f, bladeAxis, bladeFlat);
                }
                yield return null;
            }
            if (knife != null)
                knife.SetActive(false);
            foreach (Renderer r in hidden)
                if (r != null)
                    r.forceRenderingOff = false;
        }

        /// <summary>
        /// A teammate's knife slash on their body, seen by the others: the right arm reaches out and sweeps across the way
        /// the swipe goes (the swiper's own screen: <see cref="PlaceKnife"/>), the knife held in the right hand. Posed after
        /// the animator and EFT's hand IK each frame, for the swipe's length, easing in and out.
        /// </summary>
        [DefaultExecutionOrder(32020)]
        internal sealed class ArmSlash : MonoBehaviour
        {
            private Transform _body, _upper, _fore, _palm, _spine;
            private GameObject _knife;
            // Its own length, as the swiper's game sent it: it followed this player's own knife, and jumped when both swung
            private float _start, _seconds = PlainSwipeTime;
            // The chest's pose before ours and the one we left: the same one still there is ours, never turned twice
            private Quaternion _spineBase, _spinePosed;
            private int _side;

            // The wrist and fingers, turned to the knife's own hold
            private sealed class HandBone
            {
                public Transform T;
                public Quaternion Want, Base, Posed;
            }

            private readonly Dictionary<string, Transform> _hand = new Dictionary<string, Transform>();
            private readonly List<HandBone> _held = new List<HandBone>();
            private KnifeHold _hold;
            private Transform _mesh;

            // Put back what nothing else has posed since (a hand the game doesn't pose each frame would stay a fist)
            private void LetGo()
            {
                foreach (HandBone b in _held)
                    if (b.T != null && b.T.localRotation == b.Posed)
                        b.T.localRotation = b.Base;
                _held.Clear();
            }

            private void OnDisable() => LetGo();

            /// <summary>Plays on this player; false when its arm's bones weren't found.</summary>
            private Vector3 _axis = Vector3.forward, _flat = Vector3.right;

            private Vector3 _grip;

            public static bool Play(Player p, int side, GameObject knife, Vector3 axis, Vector3 flat, Vector3 grip, float seconds, KnifeHold hold)
            {
                if (p == null)
                    return false;
                ArmSlash a = p.gameObject.GetComponent<ArmSlash>();
                if (a == null)
                    a = p.gameObject.AddComponent<ArmSlash>();
                if (a._upper == null || a._fore == null || a._palm == null)
                {
                    Transform pelvis = p.PlayerBones?.Pelvis?.Original;
                    Transform root = pelvis != null ? pelvis.parent : p.Transform.Original;
                    foreach (Transform t in root != null ? root.GetComponentsInChildren<Transform>(true) : new Transform[0])
                    {
                        if (t.name == "Base HumanRUpperarm")
                            a._upper = t;
                        else if (t.name == "Base HumanRForearm1")
                            a._fore = t;
                        else if (t.name == "Base HumanRPalm")
                            a._palm = t;
                        else if (t.name == "Base HumanSpine3")
                            a._spine = t;
                        if (t.name.StartsWith(DigitName))
                            a._hand[t.name] = t;
                    }
                }
                // The bones their drawn skins hang on, where they're others of the same names: posing those found by name
                // under the body raised a palm to 1.9 m with the knife on it, and the arm you see stayed on the gun (2026-12-01)
                foreach (EBodyModelPart part in new[] { EBodyModelPart.Body, EBodyModelPart.Hands })
                    a.UseDrawn(p, part);
                if (a._upper == null || a._fore == null || a._palm == null)
                {
                    a.enabled = false;
                    return false;
                }
                a._body = p.Transform.Original;
                a._knife = knife;
                a._axis = axis;
                a._flat = flat;
                a._grip = grip;
                a._side = side;
                a._start = Time.time;
                a._seconds = Mathf.Max(0.3f, seconds);
                a.LetGo();
                MeshFilter[] meshes = hold != null && knife != null ? knife.GetComponentsInChildren<MeshFilter>(true) : null;
                a._hold = meshes != null && hold.Mesh < meshes.Length ? hold : null;
                a._mesh = a._hold != null ? meshes[hold.Mesh].transform : null;
                if (a._hold != null)
                    foreach (var h in a._hold.Hand)
                    {
                        Transform bone = h.Key == PalmName ? a._palm : a._hand.TryGetValue(h.Key, out Transform d) ? d : null;
                        if (bone != null)
                            a._held.Add(new HandBone { T = bone, Want = h.Value, Base = bone.localRotation, Posed = new Quaternion(0f, 0f, 0f, 0f) });
                    }
                a.enabled = true;
                return true;
            }

            // 0 to 1 with no jump in speed or acceleration at either end
            private static float Ease(float x)
            {
                x = Mathf.Clamp01(x);
                return x * x * x * (x * (x * 6f - 15f) + 10f);
            }

            private void UseDrawn(Player p, EBodyModelPart part)
            {
                try
                {
                    if (p.PlayerBody == null || !p.PlayerBody.BodySkins.TryGetValue(part, out EFT.Visual.LoddedSkin skin) || skin?._lods == null)
                        return;
                    SkinnedMeshRenderer drawn = skin._lods.Select(l => l?.SkinnedMeshRenderer).FirstOrDefault(r => r != null && r.bones != null);
                    if (drawn == null)
                        return;
                    bool other = false;
                    foreach (Transform t in drawn.bones)
                    {
                        if (t == null)
                            continue;
                        if (t.name == "Base HumanRUpperarm") { other |= _upper != t; _upper = t; }
                        else if (t.name == "Base HumanRForearm1") { other |= _fore != t; _fore = t; }
                        else if (t.name == "Base HumanRPalm") { other |= _palm != t; _palm = t; }
                        else if (t.name == "Base HumanSpine3") _spine = t;
                        if (t.name.StartsWith(DigitName))
                            _hand[t.name] = t;
                    }
                    if (other)
                        ZombiesDebug.Log($"melee: {p.Profile?.Nickname}'s {part} skin hangs on other arm bones than those found by name: posing the skin's");
                }
                catch (System.Exception e)
                {
                    ZombiesDebug.Log($"melee: {p.Profile?.Nickname}'s {part} skin's bones not read ({e.Message})");
                }
            }

            private void LateUpdate()
            {
                float t = (Time.time - _start) / _seconds;
                if (t >= 1f || _body == null)
                {
                    enabled = false;
                    return;
                }
                // Raised over the first 22%, back to the gun over the last 38%, eased at both ends (straight lines before:
                // it started and stopped with a jerk); the cut through the middle
                float w = Ease(t / 0.22f) * Ease((1f - t) / 0.38f);
                float e = Ease(Mathf.InverseLerp(0.14f, 0.7f, t));
                Vector3 up = _body.up, right = _body.right, fwd = _body.forward;
                // The chest turns into the cut a little ahead of the arm, so it isn't the arm alone that moves
                if (_spine != null)
                {
                    Quaternion now = _spine.localRotation;
                    _spineBase = now == _spinePosed ? _spineBase : now;
                    _spine.localRotation = _spineBase;
                    float turn = Mathf.Lerp(12f, -12f, Ease(Mathf.InverseLerp(0.08f, 0.62f, t))) * _side * w;
                    _spine.rotation = Quaternion.AngleAxis(turn, up) * _spine.rotation;
                    _spinePosed = _spine.localRotation;
                }
                // Where the arm points: a forward diagonal cut, from high out to the side down across the body (the same way
                // as the swiper's screen). It swept flat at shoulder height, 55 degrees each way, and looked like a stiff
                // wave from the front (user, 2026-11-29)
                Vector3 aim = Quaternion.AngleAxis(Mathf.Lerp(40f, -30f, e) * _side, up) * Quaternion.AngleAxis(Mathf.Lerp(-25f, 30f, e), right) * fwd;
                Vector3 arm = (_fore.position - _upper.position).normalized;
                _upper.rotation = Quaternion.FromToRotation(arm, Vector3.Slerp(arm, aim, w)) * _upper.rotation;
                // The elbow kept bent: the forearm turned in across the body and up a little from the upper arm's line
                Vector3 fore = (_palm.position - _fore.position).normalized;
                Vector3 foreAim = Quaternion.AngleAxis(-40f * _side, up) * Quaternion.AngleAxis(-15f, right) * aim;
                _fore.rotation = Quaternion.FromToRotation(fore, Vector3.Slerp(fore, foreAim, w)) * _fore.rotation;
                foreach (HandBone b in _held)
                {
                    if (b.T == null)
                        continue;
                    if (b.T.localRotation != b.Posed)
                        b.Base = b.T.localRotation;
                    b.T.localRotation = b.Posed = Quaternion.Slerp(b.Base, b.Want, w);
                }
                if (_hold != null && _mesh != null && _knife != null && _knife.activeSelf)
                {
                    // As its own rig holds it: the mesh where it is against the palm there (the blade pointed at the hand
                    // and the handle stuck out of the fist: which end is which was guessed from its measurements)
                    Transform root = _knife.transform;
                    Quaternion meshRot = Quaternion.Inverse(root.rotation) * _mesh.rotation;
                    Vector3 meshPos = Quaternion.Inverse(root.rotation) * (_mesh.position - root.position);
                    Quaternion rot = _palm.rotation * _hold.Rot * Quaternion.Inverse(meshRot);
                    root.SetPositionAndRotation(_palm.position + _palm.rotation * _hold.Pos - rot * meshPos, rot);
                }
                else if (_knife != null && _knife.activeSelf)
                {
                    // In the fist (the palm bone is the wrist end of the hand: the fingers close ~7 cm on along it), the handle's
                    // middle there, the blade out past the fist along the swing, its flat facing the way it cuts
                    Vector3 hand = (_palm.position - _fore.position).normalized;
                    Vector3 blade = (Quaternion.AngleAxis(-35f * _side, up) * hand).normalized;
                    Quaternion model = Quaternion.LookRotation(_axis, _flat);
                    Quaternion rot = Quaternion.LookRotation(blade, Vector3.Cross(blade, up).normalized * _side) * Quaternion.Inverse(model);
                    Vector3 fist = _palm.position + hand * 0.07f;
                    _knife.transform.SetPositionAndRotation(fist - rot * Vector3.Scale(_knife.transform.localScale, _grip), rot);
                }
            }
        }

        // The swipe drawn on the arms and gun: set just before the camera draws, put back just after (nothing in the hands
        // is changed: the animator's own pose is there again next frame)
        private static Transform _bashRoot;
        private static Vector3 _bashPos;
        private static Quaternion _bashRot;

        public static void HookBashView()
        {
            Camera.onPreCull += cam =>
            {
                _bashRoot = null;
                if (cam == null || !CameraManager.Exist || CameraManager.Instance.Camera != cam)
                    return;
                if (ZombiesMatch.Active && Style == MeleeStyle.Swipe)
                    LoadKnife();
                if (SwipeView(cam))
                    return;
                if (Time.time - _bashAt > BashTime || !ZombiesMatch.Active)
                    return;
                Player me = Singleton<GameWorld>.Instance?.MainPlayer;
                Transform root = me?.PlayerBones?.WeaponRoot?.Original;
                if (root == null)
                    return;
                float t = Mathf.Clamp01((Time.time - _bashAt) / BashTime);
                float env = Mathf.Sin(Mathf.PI * t);
                _bashRoot = root;
                _bashPos = root.position;
                _bashRot = root.rotation;
                Transform c = cam.transform;
                // A swipe from one side to the other, thrust forward, rolled into the blow
                root.position += c.forward * 0.09f * env + c.right * Mathf.Lerp(0.1f, -0.12f, t) * _bashSide * env - c.up * 0.03f * env;
                root.rotation = Quaternion.AngleAxis(Mathf.Lerp(18f, -32f, t) * _bashSide * env, c.up)
                                * Quaternion.AngleAxis(22f * _bashSide * env, c.forward) * root.rotation;
            };
            Camera.onPostRender += cam =>
            {
                if (_bashRoot == null)
                    return;
                _bashRoot.SetPositionAndRotation(_bashPos, _bashRot);
                _bashRoot = null;
            };
        }

        // ---------- Widow's Wine turns your blade green (the original; the 2026-11-30 Widow's Wine video) ----------
        private static bool _green;
        private static GameObject _greenOn;

        // Your knife green while you have Widow's Wine
        private static void GreenBlade()
        {
            if (_knife == null)
                return;
            bool want = ZombiesPerks.Has("widow");
            if (want == _green && _greenOn == _knife)
                return;
            _green = want;
            _greenOn = _knife;
            SetGreen(_knife, want);
        }

        /// <summary>
        /// A knife model green or not: its own pieces (never the skinned arms in the same model) tinted green, and a soft
        /// green light on it (user, 2026-11-30: "the knife would have a soft green glow"). Yours and teammates' with Widow's Wine.
        /// </summary>
        internal static void SetGreen(GameObject knife, bool on)
        {
            if (knife == null)
                return;
            var block = new MaterialPropertyBlock();
            foreach (Renderer r in knife.GetComponentsInChildren<Renderer>(true))
            {
                if (r is SkinnedMeshRenderer)
                    continue;
                if (!on)
                {
                    r.SetPropertyBlock(null);
                    continue;
                }
                r.GetPropertyBlock(block);
                block.SetColor("_Color", new Color(0.45f, 1f, 0.4f, 1f));
                block.SetColor("_EmissionColor", new Color(0.05f, 0.35f, 0.04f, 1f));
                r.SetPropertyBlock(block);
            }
            Transform glow = knife.transform.Find("Zombies_GreenBlade");
            if (!on)
            {
                if (glow != null)
                    UnityEngine.Object.Destroy(glow.gameObject);
                return;
            }
            if (glow != null)
                return;
            var go = new GameObject("Zombies_GreenBlade");
            go.transform.SetParent(knife.transform, false);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(0.4f, 1f, 0.35f);
            l.range = 0.6f;
            l.intensity = 0.9f;
            l.shadows = LightShadows.None;
        }

        // The Swipe on this camera: arms and gun dropped out of sight (put back after it draws), the knife across. True: it's on
        private static bool SwipeView(Camera cam)
        {
            float t = (Time.time - _swipeAt) / SwipeTime;
            bool on = t >= 0f && t <= 1f && ZombiesMatch.Active;
            if (on)
                GreenBlade();
            // The arms and gun back once the knife is past (or the swipe was cut short: downed, match over)
            if (Hidden.Count > 0 && (!on || t >= HiddenUntil || ZombiesDowned.Mine != ZombiesDowned.State.Up))
                ShowHands();
            if (!on && _viewOn)
            {
                _viewOn = false;
                _view?.Stop();
            }
            // The floating knife only when the game's knife slash isn't playing
            bool knifeOn = on && t < HiddenUntil && !_viewOn;
            if (_knife != null && _knife.activeSelf != knifeOn)
                _knife.SetActive(knifeOn);
            if (!on)
                return false;
            if (_knife != null && knifeOn)
            {
                int layer = _handsLayer >= 0 ? _handsLayer : _knife.layer;
                if (_knife.layer != layer)
                    foreach (Transform x in _knife.GetComponentsInChildren<Transform>(true))
                        x.gameObject.layer = layer;
                Transform c = cam.transform;
                PlaceKnife(_knife, c.position, c.forward, c.up, c.right, Mathf.Clamp01((t - 0.04f) / (HiddenUntil - 0.1f)), _bashSide, 0.45f);
            }
            return true;
        }

        private static float _streakAt = -10f;

        /// <summary>The swipe's streak across the screen (the HUD's OnGUI).</summary>
        public static void DrawBash()
        {
            float t = (Time.time - Mathf.Max(_bashAt, _streakAt)) / 0.16f;
            if (t < 0f || t > 1f || Event.current.type != EventType.Repaint)
                return;
            float w = Screen.width, h = Screen.height;
            Color was = GUI.color;
            Matrix4x4 m = GUI.matrix;
            for (int i = 0; i < 3; i++)
            {
                float a = (1f - t) * (0.35f - i * 0.1f);
                GUI.color = new Color(1f, 1f, 1f, a);
                var pivot = new Vector2(w * 0.5f, h * (0.52f + i * 0.03f));
                GUIUtility.RotateAroundPivot(-18f * _bashSide, pivot);
                float len = w * 0.55f * Mathf.Clamp01(t * 2.5f);
                GUI.DrawTexture(new Rect(pivot.x - len * 0.5f * _bashSide, pivot.y, len, 3f * h / 1080f), Texture2D.whiteTexture);
                GUI.matrix = m;
            }
            GUI.color = was;
        }

        // The nearest live zombie in front within reach (the swipe's cone), or null; d: how far
        private static Player Nearest(Player me, float reach, out float d)
        {
            d = float.MaxValue;
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world == null || me == null)
                return null;
            Transform eye = me.CameraPosition != null ? me.CameraPosition : me.Transform.Original;
            Vector3 from = eye.position, look = eye.forward;
            Vector3 flatLook = new Vector3(look.x, 0f, look.z).normalized;
            float half = (_angle?.Value ?? 70f) * 0.5f;
            Player best = null;
            foreach (Player z in world.AllAlivePlayersList.Where(p => p != null && ZombiesTeam.IsZombie(p) && p.HealthController != null && p.HealthController.IsAlive))
            {
                Vector3 chest = z.Transform.position + Vector3.up * 1.1f;
                Vector3 to = chest - from;
                Vector3 flat = new Vector3(to.x, 0f, to.z);
                float dist = flat.magnitude;
                if (dist > reach || dist >= d || Mathf.Abs(to.y) > 1.6f)
                    continue;
                if (dist > 0.4f && Vector3.Angle(flatLook, flat) > half)
                    continue;
                if (Physics.Linecast(from, chest, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                    continue;
                best = z;
                d = dist;
            }
            return best;
        }

        /// <summary>The swipe's hit (ZombiesSwipe.TrySwing / TryBash times it): the zombie hit, or null.</summary>
        private static Player Swing(Player me)
        {
            if (!ZombiesMatch.Active || me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                return null;
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world == null)
                return null;
            // EFT's own knife hit, later in the swing, is dropped either way (hit or miss: the original's swipe is the one hit)
            _blockEftUntil = Time.time + 1.2f;
            Transform eye = me.CameraPosition != null ? me.CameraPosition : me.Transform.Original;
            Vector3 from = eye.position, look = eye.forward;
            Vector3 flatLook = new Vector3(look.x, 0f, look.z).normalized;
            float half = (_angle?.Value ?? 70f) * 0.5f;
            Player best = null;
            float bestD = float.MaxValue;
            foreach (Player z in world.AllAlivePlayersList.Where(p => p != null && ZombiesTeam.IsZombie(p) && p.HealthController != null && p.HealthController.IsAlive))
            {
                Vector3 chest = z.Transform.position + Vector3.up * 1.1f;
                Vector3 to = chest - from;
                Vector3 flat = new Vector3(to.x, 0f, to.z);
                float d = flat.magnitude;
                if (d > Range || d >= bestD || Mathf.Abs(to.y) > 1.6f)
                    continue;
                if (d > 0.4f && Vector3.Angle(flatLook, flat) > half)
                    continue;
                if (Physics.Linecast(from, chest, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
                    continue;
                best = z;
                bestD = d;
            }
            if (best == null)
            {
                ZombiesDebug.Log("knife: swipe, nothing in reach");
                return null;
            }
            Vector3 at = best.Transform.position + Vector3.up * 1.1f;
            var info = new DamageInfo
            {
                DamageType = EDamageType.Melee,
                Damage = 50f, // The original's knife damage comes from ZombiesHealth (150); this is only EFT's carrier value
                Direction = (at - from).normalized,
                HitPoint = at,
                HitNormal = (from - at).normalized,
                MasterOrigin = from,
                Player = world.GetAlivePlayerBridgeByProfileID(me.ProfileId),
                Weapon = me.HandsController?.Item,
                BodyPartColliderType = EBodyPartColliderType.RibcageUp,
            };
            _ours = true;
            try
            {
                // A Fika client's zombies are the host's: its copy only records a direct hit (ObservedPlayer
                // .ApplyDamageInfo), the shot path sends it to the host (the client's knife did nothing: user, 2026-11-09)
                ZombiesRules.HitZombie(best, info);
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies knife: the swipe's hit failed ({e.Message})");
            }
            finally
            {
                _ours = false;
            }
            ZombiesDebug.Log($"knife: swipe hit a zombie {bestD:0.0} m away");
            // Widow's Wine: the knife webs the zombie it hits (one at a time, costs no grenade; the original)
            if (ZombiesPerks.Has("widow"))
                ZombiesWidow.KnifeWeb(best);
            return best;
        }

        /// <summary>EFT's own knife hit on a zombie, from you, just after our swipe: dropped (ours already landed).</summary>
        public static bool DropEftHit(DamageInfo hit, IPlayer from) =>
            !_ours && hit.DamageType == EDamageType.Melee && from != null && from.IsYourPlayer && Time.time < _blockEftUntil;
    }
}
