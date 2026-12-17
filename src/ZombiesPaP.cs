using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original's Pack-a-Punch in a zombies match, on the PaP mod's machine model: with the power on, hold a gun that isn't
    /// upgraded and buy it (5000). The gun goes into the machine (out of your hands and slot) the way the PaP mod's own
    /// machine does it: the sting and crunch, the flag up, the gun riding in on the take anim, the rollers spinning up
    /// while it works, then out again wearing the camo on the eject anim, creeping back in: take it within 15 s or
    /// it's gone, as in the original. It comes
    /// back 115 infused for the match (the PaP mod's own look, glow and bonuses; never kept after the match: the
    /// character is put back) with a full reserve. Guns only: grenades and the rest can't go in.
    /// </summary>
    internal class ZombiesPaP : MonoBehaviour
    {
        public const int Price = 5000;

        // Dr. K's Lab Bargain Bin: 4,000
        private static int PriceNow => ZombiesPerkTree.PapPrice(Price);
        private const float InteractDistance = 3f, Churn = 4f, TakeWithin = 15f;
        private const float JingleMin = 40f, JingleMax = 110f, HearJingleWithin = 25f;
        private readonly ZombiesInteraction _menu = new ZombiesInteraction();
        private AudioSource _jingle, _loop, _sting, _crunch;
        private float _idleVolume = -1f;
        private float _nextJingle;

        private enum State { Idle, Churning, Ready }
        private State _state;

        // ---------- Shared between the players (user, 2026-11-09) ----------
        // Everyone sees a player's gun go in, churn and come out; while it's theirs nobody else can buy or take, and
        // everyone (the host too) knows which guns are Pack-a-Punched (camo, sounds, tracers, the Ray Gun's x2).
        internal static readonly Dictionary<string, ZombiesPaP> Machines = new Dictionary<string, ZombiesPaP>();
        private string _remoteOwner;   // another player's turn at this machine (their profile id)
        private string _remoteName;
        private bool _watching;        // this game only shows their churn (no build, no infuse, no take)

        private string Key => $"{Mathf.RoundToInt(transform.position.x)},{Mathf.RoundToInt(transform.position.z)}";
        private Weapon _gun;
        private EquipmentSlot _from;
        private float _readyUntil;

        private Animator _machine, _flag;
        private Transform[] _rollers = new Transform[0];
        private Quaternion[] _rollerRest = new Quaternion[0];
        private float _spin, _spinTarget, _spinAngle;
        private object _display;

        // The PaP mod's machine sequence (its hideout machine's states and the gun's path, in the model's own space)
        private const string IdleState = "p_zm_pap_idle", TakeGunState = "p_zm_pap_take_gun", WorkingState = "p_zm_pap_working", EjectGunState = "p_zm_pap_eject_gun";
        // The Origins machine (Dr. K's Lab pick) has its mouth elsewhere in its own space: the PaP mod's Origins points.
        // With the classic ones the gun rode through under it, out of sight (user, 2026-11-28: "the guns are too low")
        private bool _originsModel;
        private Vector3 GunFront => _originsModel ? new Vector3(0f, 3.3f, 3.4f) : new Vector3(0f, 2.15f, 2.0f);
        private Vector3 GunInside => _originsModel ? new Vector3(0f, 3.35f, 0.6f) : new Vector3(0f, 2.2f, 0.0f);
        private Vector3 GunOut => _originsModel ? new Vector3(0f, 3.3f, 2.4f) : new Vector3(0f, 2.15f, 0.9f);
        private Vector3 GunGone => _originsModel ? new Vector3(0f, 3.35f, -0.2f) : new Vector3(0f, 2.2f, -0.7f);
        private const float IdleSpin = 60f, WorkingSpin = 780f;

        /// <summary>Another player's turn (ZombiesNet): 0 their gun goes in (its item), 1 they took it or it's gone.</summary>
        internal static void Remote(string key, byte kind, string from, Item gun)
        {
            if (!Machines.TryGetValue(key, out ZombiesPaP m) || m == null)
                return;
            if (kind == 0 && gun is Weapon w)
            {
                if (m._state != State.Idle)
                    m.StopAllCoroutines();
                m._remoteOwner = from;
                m._remoteName = ZombiesNet.PlayerName(from);
                m._watching = true;
                m._gun = w;
                ZombiesPlugin.Log.LogInfo($"Zombies PaP: {m._remoteName}'s {w.LocalizedName()} goes in");
                m.StartCoroutine(m.ChurnIt());
            }
            else if (kind == 1 && m._watching)
                m.RemoteDone();
        }

        private void RemoteDone()
        {
            StopAllCoroutines();
            _gun = null;
            _remoteOwner = null;
            _watching = false;
            _state = State.Idle;
            DropDisplay();
            Play(_flag, "flag_down");
            Play(_machine, IdleState);
            _spinTarget = IdleSpin;
        }

        private void Start()
        {
            ListenSally();
            Machines[Key] = this;
            CrystalGlow(MatchCrystalGlow);
            Animator[] animators = GetComponentsInChildren<Animator>(true);
            _flag = animators.FirstOrDefault(a => a.gameObject.name == "pap_flag");
            _machine = animators.FirstOrDefault(a => a != _flag);
            Transform[] all = GetComponentsInChildren<Transform>(true);
            _originsModel = all.Any(t => t.name.StartsWith("pap_machine_origins"));
            if (_originsModel)
                ZombiesPlugin.Log.LogInfo("Zombies PaP: Origins machine, its own gun path");
            _rollers = new[] { "j_rollers_large", "j_rollers_small" }.Select(n => all.FirstOrDefault(t => t.name == n)).Where(t => t != null).ToArray();
            _rollerRest = _rollers.Select(r => r.localRotation).ToArray();
            _spinTarget = IdleSpin;
            _jingle = Find("Audio_Jingle", null, false);
            _loop = Find("Audio_ProcessLoop", null, true);
            _sting = Find("Audio_Sting", "pap_sting", false);
            _crunch = Find("Audio_Crunch", "pap_crunch", false);
            _nextJingle = Time.time + UnityEngine.Random.Range(15f, JingleMin);
        }

        // The model's own sources (muted when it was placed), with the PaP bundle's clip by name if it had none
        private AudioSource Find(string name, string clip, bool loop)
        {
            AudioSource s = GetComponentsInChildren<AudioSource>(true).FirstOrDefault(a => a.name == name);
            if (s == null)
                return null;
            if (s.clip == null && clip != null)
                s.clip = PaPClip(clip);
            s.loop = loop;
            s.playOnAwake = false;
            s.enabled = true;
            // The jingle carried right across the map with the prefab's own range (user, 2026-11-09): the machines' range.
            // The rest (the hum, the churn) kept the prefab's long range and carried through the walls into the next room
            // (user, 2026-12-05): the perk machines' hum range for them (walls also muffle them, ZombiesOcclusion)
            s.spatialBlend = 1f;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 1f;
            s.maxDistance = name == "Audio_Jingle" ? ZombiesMachineAudio.JingleRange : Mathf.Max(ZombiesMachineAudio.HumRange, 9f);
            _baseVolume[s] = s.volume;
            return s;
        }

        // The prefab's own volumes, times F12 "2. Zombies sounds" > Pack-a-Punch (set every frame: the slider works live)
        private readonly System.Collections.Generic.Dictionary<AudioSource, float> _baseVolume = new System.Collections.Generic.Dictionary<AudioSource, float>();

        private void LevelSounds()
        {
            float v = ZombiesSounds.Volume(ZombiesSounds.Group.PackAPunch);
            foreach (var kv in _baseVolume)
                if (kv.Key != null)
                    kv.Key.volume = kv.Value * v;
        }

        private static AudioClip PaPClip(string name)
        {
            try
            {
                return AccessTools.TypeByName("PaPHideoutModule.PaPAssets")?.GetMethod("Clip", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new object[] { name }) as AudioClip;
            }
            catch
            {
                return null;
            }
        }

        private void Update()
        {
            LevelSounds();
            if (!ZombiesMatch.Active)
                return;
            if (ZombiesPlugin.CurrentPlayer(out GamePlayerOwner owner, out Player player))
                _menu.Tick(owner, ((Component)player).transform, transform, InteractDistance, Options);
            // Not taken in time: gone 
            if (_state == State.Ready && Time.time > _readyUntil)
            {
                ZombiesPlugin.Log.LogInfo($"Zombies PaP: {_gun?.LocalizedName()} not taken, gone");
                if (_watching)
                {
                    RemoteDone();
                    return;
                }
                ZombiesAmmo.KeepFor(_gun, false);
                ZombiesNet.PaPUse(Key, 1, null);
                _gun = null;
                _state = State.Idle;
                DropDisplay();
                Play(_flag, "flag_down");
                Play(_machine, IdleState);
            }
            // Ready: the gun creeping back into the machine
            else if (_state == State.Ready)
                DisplayAt(Vector3.Lerp(GunOut, GunGone, 1f - (_readyUntil - Time.time) / TakeWithin), Mathf.Sin(Time.time * 2f) * 0.02f);
            // Its jingle now and then while powered, when someone's near
            if (ZombiesMatch.PowerIsOn && _state == State.Idle && _jingle != null && _jingle.clip != null && !_jingle.isPlaying && Time.time >= _nextJingle)
            {
                _nextJingle = Time.time + UnityEngine.Random.Range(JingleMin, JingleMax);
                if (player != null && Vector3.Distance(((Component)player).transform.position, transform.position) < HearJingleWithin)
                    MachineJingles.TryPlay(_jingle);
            }
        }

        private void OnDestroy()
        {
            if (Machines.TryGetValue(Key, out ZombiesPaP m) && m == this)
                Machines.Remove(Key);
            _menu.Reset();
            DropDisplay();
            if (Machines.Count == 0)
                CrystalGlow(1f);
        }

        // The Origins crystal's glow in a match (user, 2026-11-28: "origins camo extremely bright on the map"): its
        // hideout-tuned glow swamped the gun into flat cyan on the dim maps. Turned down while a match machine stands
        private const float MatchCrystalGlow = 0.4f;
        private static MethodInfo _crystalGlow;
        private static bool _crystalGlowLooked;

        private static void CrystalGlow(float scale)
        {
            try
            {
                if (!_crystalGlowLooked)
                {
                    _crystalGlowLooked = true;
                    _crystalGlow = AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetCrystalGlowScale", BindingFlags.Public | BindingFlags.Static);
                }
                _crystalGlow?.Invoke(null, new object[] { scale });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: crystal glow not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        // The rollers turning on top of the anims (after the Animator has posed them)
        private void LateUpdate()
        {
            if (_rollers.Length == 0)
                return;
            float target = ZombiesMatch.PowerIsOn ? _spinTarget : 0f;
            _spin = Mathf.MoveTowards(_spin, target, 720f * Time.deltaTime);
            if (_spin == 0f)
                return;
            _spinAngle = Mathf.Repeat(_spinAngle + _spin * Time.deltaTime, 360f);
            for (int i = 0; i < _rollers.Length; i++)
                _rollers[i].localRotation = _rollerRest[i] * Quaternion.AngleAxis(i == 0 ? _spinAngle : -_spinAngle * 1.6f, Vector3.right);
        }

        private static void Play(Animator a, string state)
        {
            if (a != null && a.HasState(0, Animator.StringToHash(state)))
                a.Play(state, 0, 0f);
        }

        private float Length(string clip)
        {
            AnimationClip c = _machine?.runtimeAnimatorController?.animationClips.FirstOrDefault(x => x.name == clip);
            return c != null ? c.length : 1f;
        }

        // ---------- The gun riding through (the PaP mod's PaPDisplayGun, by reflection: it is internal to that mod) ----------

        private static Type _displayType;

        private IEnumerator MakeDisplay(Weapon gun)
        {
            _displayType = _displayType ?? AccessTools.TypeByName("PaPHideoutModule.PaPDisplayGun");
            Transform model = _machine != null ? _machine.transform : transform;
            if (_displayType == null)
                yield break;
            try
            {
                _display = AccessTools.Constructor(_displayType, new[] { typeof(Transform) })?.Invoke(new object[] { model });
                if (_display == null)
                    throw new Exception("no PaPDisplayGun(Transform)");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: no gun in the machine ({e.Message})");
                _display = null;
                yield break;
            }
            yield return (IEnumerator)AccessTools.Method(_displayType, "Load").Invoke(_display, new object[] { gun });
        }

        private void DisplayAt(Vector3 local, float bob = 0f) => Call("SetLocalPosition", local, bob);

        private void Call(string method, params object[] args)
        {
            if (_display == null)
                return;
            try
            {
                AccessTools.Method(_displayType, method).Invoke(_display, args);
            }
            catch
            {
            }
        }

        private void DropDisplay()
        {
            Call("Dispose");
            _display = null;
        }

        private IEnumerator Ride(Vector3 from, Vector3 to, float seconds)
        {
            for (float t = 0f; t < seconds; t += Time.deltaTime)
            {
                DisplayAt(Vector3.Lerp(from, to, Mathf.SmoothStep(0f, 1f, t / seconds)));
                yield return null;
            }
            DisplayAt(to);
        }

        /// <summary>The dev file: its first option that can be used, as its prompt would (which one, or what it says).</summary>
        internal string DevUse()
        {
            foreach ((string label, Action use) in Options().ToList())
            {
                use?.Invoke();
                return (use != null ? "used: " : "can't: ") + label;
            }
            return "nothing offered";
        }

        private IEnumerable<(string, Action)> Options()
        {
            if (!ZombiesMatch.PowerIsOn)
            {
                yield return ("Pack-a-Punch (needs the power)", null);
                yield break;
            }
            if (_watching)
            {
                yield return ($"Pack-a-Punch ({_remoteName ?? "a teammate"}'s turn)", null);
                yield break;
            }
            if (_state == State.Churning)
                yield break;
            if (_state == State.Ready)
            {
                yield return ($"Take {_gun.LocalizedName()}", Take);
                yield break;
            }
            Player me = ZombiesPlugin.CurrentPlayer(out _, out Player p) ? p : null;
            if (!(me?.HandsController?.Item is Weapon held) || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                yield return ("Pack-a-Punch (hold a gun)", null);
            else if (Infused(held) && held.TemplateId.ToString() == M1911Tpl)
            {
                // The upgraded M1911 goes back in to switch between Mustang & Sally's grenades and plain upgraded bullets
                // (user, 2026-11-27: "re-pap the 1911 to turn it back and forth")
                // Each re-pack goes to the other one; only the plain rounds carry alternate ammo (user, 2026-12-01)
                bool sally = IsSally(held);
                string to = sally ? "plain upgraded rounds" : "Mustang & Sally (explosive)";
                string alt = sally && ZombiesAltAmmo.Unlocked ? " with alternate ammo" : "";
                yield return ($"Pack-a-Punch again: {to}{alt} ({RepackPrice})", ZombiesMatch.Afford(RepackPrice, () => Buy(me, held, true)));
            }
            // Alternate Ammo (Dr. K's Lab): a re-pack loads one of the types at random, never on a wonder weapon. The
            // prompt just says re-pack and the price (user, 2026-12-01: don't name the current alternate ammo type)
            else if (Infused(held) && ZombiesAltAmmo.Unlocked && !ZombiesAmmo.IsWonderWeapon(held))
                yield return ($"Pack-a-Punch again ({RepackPrice})", ZombiesMatch.Afford(RepackPrice, () => Buy(me, held, true)));
            else if (Infused(held))
                yield return ("Pack-a-Punch (already upgraded)", null);
            else
                yield return ($"Pack-a-Punch {held.LocalizedName()} ({PriceNow})", ZombiesMatch.Afford(PriceNow, () => Buy(me, held)));
        }

        private void Buy(Player me, Weapon held, bool sallySwitch = false)
        {
            // The gun in the hands now, not the one the prompt was made for: a weapon switched while looking at the
            // machine fed the first one in (player report, 2026-12-08). A plain upgrade takes the gun now held if it
            // can be upgraded; a re-pack (its own price and choice) only the gun it was offered for
            if (_state != State.Idle)
                return;
            Weapon now = me?.HandsController?.Item as Weapon;
            if (now != held)
            {
                if (now == null || sallySwitch || Infused(now) || ZombiesDowned.Mine != ZombiesDowned.State.Up)
                    return;
                held = now;
            }
            if (!ZombiesMatch.Spend(sallySwitch ? RepackPrice : PriceNow))
                return;
            _sallySwitch = _repack = sallySwitch;
            _paid = sallySwitch ? RepackPrice : PriceNow;
            if (ZombiesMatch.Active && !sallySwitch)
                ZombiesStats.Mine.PaPs++;
            _state = State.Churning;
            StartCoroutine(HandOver(me, held));
        }

        // As in the hideout: the gun leaves the hands (arms out, empty), the "All right" gesture and its voice line, and
        // the gun goes into the machine; you stand and watch it work
        private IEnumerator HandOver(Player me, Weapon held)
        {
            // Never under a running reload (ZombiesHands)
            yield return ZombiesHands.Settle(me, "Pack-a-Punch");
            // Never out of its slot while still in the hands (ZombiesHands.PutAway, as the box does). A plain put-away with a
            // 3 s wait took the gun anyway: an RSh-12 Pack-a-Punched right after its reload never answered the put-away,
            // was pulled from the hands that still held it, and the hands stayed stuck (player report, 2026-12-03)
            var away = new ZombiesHands.Outcome();
            yield return ZombiesHands.PutAway(me, $"the {held.LocalizedName()} going into Pack-a-Punch", away);
            if (!away.Empty)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: the hands never let go of the {held.LocalizedName()}: it stays, points back");
                GiveUp(me);
                yield break;
            }
            if (ZombiesPlugin.CurrentPlayer(out GamePlayerOwner owner, out _))
                try
                {
                    owner.PlayPhraseOrGesture(203, false); // EInteraction "All right"
                    owner.PlayPhraseOrGesture((int)EPhraseTrigger.GoodWork, false);
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"PaP gesture failed: {e.Message}");
                }
            EquipmentSlot? from = SlotOf(me, held);
            TellOriginsPick();
            ZombiesNet.PaPUse(Key, 0, held);
            if (_repack)
                ZombiesAmmo.KeepFor(held, true);
            var removed = ItemManipulator.Remove(held, me.InventoryController, false, true);
            if (!removed.Succeeded)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: couldn't take the {held.LocalizedName()}: {removed.Error}");
                ZombiesAmmo.KeepFor(held, false);
                ZombiesNet.PaPUse(Key, 1, null);
                GiveUp(me);
                yield break;
            }
            ZombiesItems.Removed(me.InventoryController, removed, held);
            _gun = held;
            _from = from ?? EquipmentSlot.FirstPrimaryWeapon;
            ZombiesPlugin.Log.LogInfo($"Zombies PaP: {held.LocalizedName()} in");
            ZombiesVox.Say("pap_wait", 0.6f, 10f);
            yield return ChurnIt();
        }

        // The gun never went in: points back, the machine free, the gun back out if the hands were left empty
        private void GiveUp(Player me)
        {
            ZombiesMatch.AddPoints(_paid);
            if (ZombiesMatch.Active && !_repack)
                ZombiesStats.Mine.PaPs--;
            _state = State.Idle;
            ZombiesPerks.Rearm(me);
        }

        // The PaP mod's sequence: sting and crunch, flag up, the gun in on the take anim, working (rollers fast, the
        // loop), the gun gone; then out wearing the camo on the eject anim, timed to the sting's ding
        private IEnumerator ChurnIt()
        {
            _state = State.Churning;
            _jingle?.Stop();
            float start = Time.time;
            Play(_flag, "flag_up");
            _sting?.Play();
            _crunch?.Play();
            yield return MakeDisplay(_gun);
            DisplayAt(GunFront);
            // In wearing its owner's chosen camo (user, 2026-11-30: "guns going into the pap machine should have the players
            // chosen camo on as it goes in"); the upgrade's camo replaces it on the way out
            // ShowCamo leaves a gun the machine holds plain: ShowOwnCamo (PaP 2026-11-30+) paints the owner's pick anyway;
            // an older PaP has no such method and Call does nothing
            Call("ShowOwnCamo", _gun);
            float take =Mathf.Max(1f, Length(TakeGunState)), eject = Mathf.Max(1f, Length(EjectGunState));
            Play(_machine, TakeGunState);
            yield return Ride(GunFront, GunInside, take);
            float work = Mathf.Max(0.5f, Churn - (Time.time - start) - eject);
            Play(_machine, WorkingState);
            _spinTarget = WorkingSpin;
            // The rollers' loop runs all the time once powered (idle, ZombiesPower): louder while working
            _idleVolume = _loop != null && _loop.isPlaying ? _loop.volume : -1f;
            if (_loop != null)
            {
                if (_idleVolume > 0f)
                    _loop.volume = _idleVolume * 1.5f;
                if (!_loop.isPlaying)
                    _loop.Play();
            }
            for (float t = 0f; t < work * 0.5f; t += Time.deltaTime)
            {
                DisplayAt(GunInside, Mathf.Sin(t * 4f) * 0.04f);
                yield return null;
            }
            Call("SetVisible", false);
            // Inside the machine: the gun becomes its Pack-a-Punch build (new attachments), shown as it comes out
            float upgradeStarted = Time.time;
            // A teammate's gun too, for the display only (their game makes the real one): the PaP'd M16 came out of
            // the machine here with its old grip, not the M203 (user, 2026-11-09)
            yield return Upgrade();
            float rest = work * 0.5f - (Time.time - upgradeStarted);
            if (rest > 0f)
                yield return new WaitForSeconds(rest);
            // Back to the idle rollers (it was idling before), else stopped as before
            if (_loop != null)
            {
                if (_idleVolume > 0f)
                    _loop.volume = _idleVolume;
                else
                    _loop.Stop();
            }
            _spinTarget = IdleSpin;
            // Infused now, so the gun comes out wearing it (a teammate's: shown wearing it here, the real mark comes
            // from their game)
            if (!_watching)
                Infuse(_gun);
            else
            {
                // The Origins look is sent with the real gun's id, but the gun shown here is our own copy with another one:
                // it came out in the classic look (seen 2026-12-01: look 0 here, the Origins looks on its owner's game)
                if (_remoteOwner != null && OriginsPicks.Contains(_remoteOwner))
                    SetOrigins(_gun.Id.ToString(), true);
                MarkHere(_gun);
            }
            if (_upgraded)
            {
                DropDisplay();
                yield return MakeDisplay(_gun);
                DisplayAt(GunInside);
            }
            Call("ShowCamo", _gun, true);
            Call("SetVisible", true);
            Play(_machine, EjectGunState);
            yield return Ride(GunInside, GunOut, eject);
            Play(_flag, "flag_down");
            _readyUntil = Time.time + TakeWithin;
            _state = State.Ready;
        }

        private void Take()
        {
            if (_state != State.Ready || _gun == null || !ZombiesPlugin.CurrentPlayer(out _, out Player me))
                return;
            _state = State.Churning; // no second take while its new build loads
            StartCoroutine(TakeUpgraded(me));
        }

        private bool _upgraded;

        // The gun's Pack-a-Punch build from the gun table (box_builds.json "pap": new attachments), made fresh with its
        // models loaded, replacing _gun while it's inside the machine; a gun with none (another mod's) stays as it is
        private IEnumerator Upgrade()
        {
            _upgraded = false;
            Weapon gun = _gun;
            // A re-pack: the same gun back. With Alternate Ammo bought, one of the types is loaded at random. The M1911
            // comes out Sally (explosive) the first time, then every re-pack switches it: plain rounds with alternate ammo,
            // Sally with none, plain again... (flipped on every game; user, 2026-12-01)
            if (_sallySwitch && !_watching)
            {
                _sallySwitch = false;
                bool m1911 = gun.TemplateId.ToString() == M1911Tpl;
                bool off = m1911 && IsSally(gun);
                if (m1911 && !off)
                    ZombiesAltAmmo.Unload(gun);
                else if (ZombiesAltAmmo.Unlocked && !ZombiesAmmo.IsWonderWeapon(gun))
                    ZombiesAltAmmo.Load(gun);
                if (!m1911)
                    yield break;
                SetSallyOff(gun.Id.ToString(), off);
                try
                {
                    ZombiesNet.SendMod(SallyChannel, System.Text.Encoding.UTF8.GetBytes((off ? "1" : "0") + gun.Id));
                }
                catch
                {
                }
                ZombiesPlugin.Log.LogInfo($"Zombies PaP: the M1911 now fires {(off ? "plain upgraded rounds" : "Mustang & Sally's grenades")}");
                yield break;
            }
            BoxGuns.Gun table = _watching ? ZombiesGunTable.Guess(gun) : ZombiesGunTable.Of(gun);
            if (table?.Pap != null && table.Pap["tpl"] != null && !ZombiesAmmo.IsWonderWeapon(gun))
            {
                Weapon built = null;
                Magazine mag = null;
                try
                {
                    // The player's attachments go on over the upgrade's (where it has the same slot) only when they chose
                    // that for the gun in Customise (user, 2026-11-26); else, and on a gun watched in someone else's game,
                    // it's upgraded as Pack-a-Punch builds it
                    // The upgrade's own parts, with the player's optic on it where it fits (user, 2026-11-26); not on a gun
                    // watched in someone else's game
                    if (BoxGuns.BuildItem(_watching ? table.Pap : ZombiesAttachments.ApplyOptics(table.Id, table.Pap), out Newtonsoft.Json.Linq.JObject magPart) is Weapon w)
                    {
                        built = w;
                        mag = BoxGive.MakeMagazine(w, magPart);
                    }
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Zombies PaP: the {table.Name}'s upgraded build failed ({e.Message}); the gun comes back as it was");
                }
                if (built != null)
                {
                    yield return ZombiesItems.LoadModels(built, mag);
                    if (mag != null)
                    {
                        built.GetMagazineSlot()?.AddWithoutRestrictions(mag);
                        ZombiesReload.Chamber(built, mag);
                    }
                    else
                        ZombiesAmmo.Ready(built);
                    ZombiesGunTable.Remember(built, table);
                    ZombiesPlugin.Log.LogInfo($"Zombies PaP: the {table.Name} comes out as its upgraded build");
                    _gun = built;
                    _upgraded = true;
                }
            }
        }

        private IEnumerator TakeUpgraded(Player me)
        {
            _state = State.Ready;
            yield return GiveBack(me, _gun);
        }

        private IEnumerator GiveBack(Player me, Weapon gun)
        {
            InventoryController inventory = me.InventoryController;
            // Back where it was; that slot filled since (the box): another gun slot, else the gun in the hands goes
            Slot slot = inventory.Inventory.Equipment.GetSlot(_from);
            if (slot.ContainedItem != null)
                slot = new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon }
                    .Select(s => inventory.Inventory.Equipment.GetSlot(s)).FirstOrDefault(s => s.ContainedItem == null);
            if (slot == null)
            {
                Item inHands = me.HandsController?.Item;
                slot = new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon }
                    .Select(s => inventory.Inventory.Equipment.GetSlot(s)).FirstOrDefault(s => s.ContainedItem == inHands)
                    ?? inventory.Inventory.Equipment.GetSlot(EquipmentSlot.FirstPrimaryWeapon);
                Item replaced = slot.ContainedItem;
                var removed = ItemManipulator.Remove(replaced, inventory, false, true);
                ZombiesItems.Removed(inventory, removed, replaced);
            }
            Infuse(gun);
            DropDisplay();
            Play(_machine, IdleState);
            if (!ZombiesItems.AddToSlot(inventory, gun, slot, out string error))
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: couldn't give the {gun.LocalizedName()} back: {error}");
                yield break;
            }
            _gun = null;
            _state = State.Idle;
            ZombiesNet.PaPUse(Key, 1, null);
            // Its mags half as big again, full, and the bigger stock behind them
            ZombiesAmmo.GrowPaPMags(me);
            // Only the first Pack-a-Punch: a re-pack gives none (user, 2026-12-01: "if its 0/0 and you repack you stay 0/0")
            bool fresh = !_repack;
            ZombiesAmmo.KeepFor(gun, false);
            if (fresh)
            {
                ZombiesAmmo.TopUpMag(gun);
                ZombiesAmmo.FillGun(gun);
                // Its underbarrel launcher (the M16's M203) loaded, with its spare rounds
                StartCoroutine(ZombiesUbgl.Fill(me, gun, "Pack-a-Punch"));
            }
            ZombiesVox.Say("pap", 1f, 5f);
            // Loaded as it comes out (a round chambered from its own mag: a re-pack's count stays as it was), then its chamber
            // emptied into the mag again so EFT's draw racks it as it's pulled (ZombiesCock)
            Magazine mag = gun.GetCurrentMagazine();
            if (mag != null && gun.Chambers.Length > 0 && gun.Chambers[0].ContainedItem == null && mag.Count > 0)
            {
                ZombiesReload.Chamber(gun, mag);
                if (fresh)
                    ZombiesAmmo.TopUpMag(gun);
            }
            // A Fika headless host refuses drawing a gun it hasn't got yet
            yield return ZombiesNet.UntilHostHas(gun, "Pack-a-Punched gun");
            ZombiesAmmo.BootUpIfRaygun(gun);
            ZombiesCock.Ready(me, gun, fresh);
            me.SetInHands(gun, result =>
            {
                if (result.Failed)
                    ZombiesPlugin.Log.LogWarning($"Zombies PaP: drawing the {gun.LocalizedName()} failed: {result.Error}");
            });
            ZombiesPlugin.Log.LogInfo($"Zombies PaP: {gun.LocalizedName()} upgraded, in {slot.ID}");
        }

        private static EquipmentSlot? SlotOf(Player me, Item item)
        {
            foreach (EquipmentSlot s in new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster })
                if (me.InventoryController.Inventory.Equipment.GetSlot(s).ContainedItem == item)
                    return s;
            return null;
        }

        // ---------- The M1911: Mustang & Sally or plain upgraded rounds (the PaP mod's PaPApi.SetSallyOff) ----------

        public const int RepackPrice = 2500;
        private const string M1911Tpl = "5e81c3cbac2bb513793cdc75", SallyChannel = "kz_sally";
        private bool _sallySwitch;
        // This go is a re-pack (_sallySwitch is cleared halfway): no ammo with it
        private bool _repack;
        private int _paid = Price;
        private static MethodInfo _isSally, _setSallyOff;
        private static bool _sallyLooked, _sallyListening;

        internal static void LookSally()
        {
            if (_sallyLooked)
                return;
            _sallyLooked = true;
            Type api = AccessTools.TypeByName("PaPHideoutModule.PaPApi");
            _isSally = api?.GetMethod("IsSally", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Item) }, null);
            _setSallyOff = api?.GetMethod("SetSallyOff", BindingFlags.Public | BindingFlags.Static);
            // In a zombies match the Pack-a-Punched M1911 is Mustang & Sally whatever the PaP mod's own cheat setting says
            // (it was off on a fresh install: the M1911 fired plain bullets, 2026-11-30 test). Older PaP: no such method
            try
            {
                api?.GetMethod("SetSallyWhen", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new object[] { (Func<bool>)(() => ZombiesMatch.Active) });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: couldn't turn Mustang & Sally on for matches ({e.InnerException?.Message ?? e.Message})");
            }
            if (_setSallyOff == null)
                ZombiesPlugin.Log.LogInfo("Zombies PaP: the PaP mod can't switch Sally off (older build): the M1911 stays Mustang & Sally");
        }

        /// <summary>A Pack-a-Punched M1911 firing Sally's grenades now (an older PaP mod: every PaP'd M1911).</summary>
        public static bool IsSally(Item gun)
        {
            if (gun == null || gun.TemplateId.ToString() != M1911Tpl || !Infused(gun))
                return false;
            LookSally();
            try
            {
                return _isSally == null || (bool)_isSally.Invoke(null, new object[] { gun });
            }
            catch
            {
                return true;
            }
        }

        private static void SetSallyOff(string id, bool off)
        {
            LookSally();
            try
            {
                _setSallyOff?.Invoke(null, new object[] { id, off });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: Sally switch failed ({e.InnerException?.Message ?? e.Message})");
            }
        }

        private const string OriginsChannel = "kz_paporigins";
        private const string PickPrefix = "pick:";

        // The teammates whose Lab pick is the Origins look (their profile ids), told as their gun goes in
        private static readonly HashSet<string> OriginsPicks = new HashSet<string>();

        private static void TellOriginsPick()
        {
            try
            {
                ZombiesNet.SendMod(OriginsChannel, System.Text.Encoding.UTF8.GetBytes(PickPrefix + (ZombiesLab.Active("pap_origins") ? "1" : "0")));
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"PaP look not sent: {e.Message}");
            }
        }

        private static void OriginsMessage(string from, string text)
        {
            if (!text.StartsWith(PickPrefix))
                SetOrigins(text, true);
            else if (string.IsNullOrEmpty(from))
                return;
            else if (text == PickPrefix + "1")
                OriginsPicks.Add(from);
            else
                OriginsPicks.Remove(from);
        }

        private static MethodInfo _setOrigins, _repaint;

        private static void SetOrigins(string id, bool on)
        {
            try
            {
                Type api = AccessTools.TypeByName("PaPHideoutModule.PaPApi");
                _setOrigins = _setOrigins ?? api?.GetMethod("SetOriginsForSession", BindingFlags.Public | BindingFlags.Static);
                _repaint = _repaint ?? api?.GetMethod("Repaint", BindingFlags.Public | BindingFlags.Static);
                if (_setOrigins == null)
                    return;
                _setOrigins.Invoke(null, new object[] { id, on });
                _repaint?.Invoke(null, null);
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: Origins look not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        /// <summary>Teammates' M1911 switches, heard on every game (their shots are built here too under Fika).</summary>
        internal static void ListenSally()
        {
            if (_sallyListening)
                return;
            _sallyListening = true;
            ZombiesNet.ListenMod(OriginsChannel, (from, data) => OriginsMessage(from, System.Text.Encoding.UTF8.GetString(data ?? new byte[0])));
            ZombiesNet.ListenMod(SallyChannel, (from, data) =>
            {
                string text = System.Text.Encoding.UTF8.GetString(data ?? new byte[0]);
                if (text.Length > 1)
                    SetSallyOff(text.Substring(1), text[0] == '1');
            });
        }

        // ---------- The PaP mod ----------

        private static MethodInfo _isInfused, _markForRaid;
        private static bool _looked;

        private static void Look()
        {
            if (_looked)
                return;
            _looked = true;
            _isInfused = AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("IsInfused", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Item) }, null);
            // Infused for this raid only (the way the PaP mod marks an enemy's 115 gun); never reaches the profile
            _markForRaid = AccessTools.Method(AccessTools.TypeByName("PaPHideoutModule.PaPRegistry"), "MarkEnemyGun");
        }

        /// <summary>A machine is working on a gun of ours right now (hands are empty on purpose meanwhile).</summary>
        public static bool Holding(string gunId)
        {
            foreach (ZombiesPaP m in Machines.Values)
                if (m != null && !m._watching && m._state != State.Idle)
                    return true;
            return false;
        }

        /// <summary>
        /// Whose gun a machine has in it right now (it's out of their inventory then, so the gun's own owner is gone):
        /// a teammate's turn names them, else it's ours. Null: no machine holds it.
        /// </summary>
        internal static string OwnerInMachine(Item gun)
        {
            if (gun == null)
                return null;
            foreach (ZombiesPaP m in Machines.Values)
                if (m != null && m._gun != null && m._gun.Id == gun.Id)
                    return m._remoteOwner ?? Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId;
            return null;
        }

        public static bool Infused(Item gun)
        {
            Look();
            try
            {
                return _isInfused != null && (bool)_isInfused.Invoke(null, new object[] { gun });
            }
            catch
            {
                return false;
            }
        }

        public static void Infuse(Weapon gun)
        {
            Look();
            try
            {
                _markForRaid?.Invoke(null, new object[] { gun.Id.ToString() });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: couldn't infuse ({e.Message})");
            }
            // The Lab's Paint Job pick: Origins' crystal and plating on the guns this player upgrades (user, 2026-11-27),
            // told to the others so they see it too
            if (ZombiesLab.Active("pap_origins"))
            {
                SetOrigins(gun.Id.ToString(), true);
                try
                {
                    ZombiesNet.SendMod(OriginsChannel, System.Text.Encoding.UTF8.GetBytes(gun.Id.ToString()));
                }
                catch
                {
                }
            }
            // Every other game (the host too): its camo, sounds and tracers there, the Ray Gun's x2 on the host
            ZombiesNet.PaPInfused(gun.Id.ToString());
        }

        // A teammate's gun shown coming out of the machine: marked on this game only, so the display wears the camo
        // (their real upgraded build has its own id and comes marked from their game)
        private static void MarkHere(Weapon gun)
        {
            Look();
            try
            {
                _markForRaid?.Invoke(null, new object[] { gun.Id.ToString() });
            }
            catch
            {
            }
        }

        /// <summary>Another player's gun was Pack-a-Punched (ZombiesNet): marked here too.</summary>
        internal static void InfuseRemote(string id)
        {
            Look();
            try
            {
                _markForRaid?.Invoke(null, new object[] { id });
                ZombiesPlugin.Log.LogInfo($"Zombies PaP: a teammate's gun {id} is Pack-a-Punched here too");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies PaP: couldn't mark a teammate's gun ({e.InnerException?.Message ?? e.Message})");
            }
        }
    }
}
