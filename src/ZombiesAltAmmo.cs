using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Pack-a-Punch's Alternate Ammo (Dr. K's Lab, data\lab.json: pap_ammo, one buy-and-toggle node: unlocked, then switched
    /// on or off on the same hexagon). Bought
    /// only at the machine (user, 2026-11-27: "should be buy only"): re-packing an upgraded gun (2,500, ZombiesPaP) loads
    /// one of the five types at random (all of them, always: user, 2026-12-01); the first Pack-a-Punch never gives one;
    /// never on a wonder weapon, nor on Mustang &amp; Sally's grenades (the M1911's plain rounds get one).
    ///
    /// Every type goes off on a bullet hit (user, 2026-12-01), 25% of the time, and kills at any round. Then none goes off
    /// for that player until its cooldown is over (CooldownOf: shared by all their guns, longer the more the type kills):
    /// - Dead Wire: the current stuns all within 6 m of the zombie hit, then kills up to 9 (itself included) after 1.2 s.
    ///   Dealt on the shooter's game.
    /// - Blast Furnace: up to 7 within 4 m catch fire; the one hit dies at once, the others one by one over 3 s. Likewise.
    /// - Thunder Wall: kills up to 7 within 3.5 m and throws the bodies up. Likewise.
    /// - Fireworks: kills up to 6 within 4.5 m, then a copy of the gun shoots up to 6 more it can see within 12 m. Likewise.
    ///   (BO3's names and icons; the looks and sounds are our own. BO3's Thunder Wall knocks zombies away in a cone and
    ///   its Fireworks launches them up to burst in colour, so the looks don't match BO3 yet.)
    /// - Turned: the zombie you hit fights on your side (rolled by the host, where the hits land): up to 30 s or 20 kills
    ///   running at the other zombies, untouchable by any player, with TURNED over its head. One at a time. The kill is
    ///   yours straight away.
    /// </summary>
    internal static class ZombiesAltAmmo
    {
        public enum Kind : byte { None = 0, DeadWire = 1, BlastFurnace = 2, Turned = 3, ThunderWall = 4, Fireworks = 5 }

        // The messages that aren't a look: a gun's type loaded (the host rolls Turned), a Turned zombie's time over, and a
        // joined player's hit for the host to land
        private const byte MsgLoaded = 10, MsgTurnedOver = 11, MsgHit = 12;

        // Seconds until a player's next one, by the type that went off (2026-12-01; it was 6 s for all, and Fireworks alone
        // out-killed round 25's spawns: 99_Tools\zm_live_test\alt_ammo_sim.py). At these, one player's kill at most about
        // half as fast as round 25 spawns. Turned is also held by its 30 s, as only one is up at a time
        private static float CooldownOf(Kind k) => k switch
        {
            Kind.Fireworks => 15f,
            Kind.Turned => 15f,
            Kind.DeadWire => 10f,
            _ => 8f,
        };
        // More than a fresh zombie's whole health: a Semtex going off by it cuts every blast near it to 60%
        // (ZombiesGrenades.StickyShare), and 1.1 of its health then left it alive
        private const float KillShare = 2f;
        // How often a hit sets one off (only the dev file changes it, to test with)
        internal static float Chance = 0.25f;
        // Longer than the first 10 s / 6 kills (user, 2026-12-01: "last longer")
        private const float TurnedSeconds = 30f;
        private const int TurnedKills = 20; // a swing every 1.5 s: 25 couldn't be reached in 30 s
        private const string Channel = "kz_altammo";

        private static readonly Dictionary<string, Kind> Loaded = new Dictionary<string, Kind>();
        private static float _ready, _coolFor = 1f;
        private static bool _listening;

        // ---------- What's loaded ----------

        private static readonly (Kind kind, string name)[] Types =
        {
            (Kind.DeadWire, "Dead Wire"),
            (Kind.BlastFurnace, "Blast Furnace"),
            (Kind.Turned, "Turned"),
            (Kind.ThunderWall, "Thunder Wall"),
            (Kind.Fireworks, "Fireworks"),
        };

        // All five or none (three until ThunderWall and Fireworks, 2026-12-01): there's no picking between them (user, 2026-12-01: "should have all 3 forcefully selected and
        // they randomise and the toggle is to turn alt ammos on or off")
        private static List<Kind> Choices() => Unlocked ? Types.Select(t => t.kind).ToList() : new List<Kind>();

        /// <summary>Alternate Ammo bought in the Lab and switched on (pap_ammo is one buy-and-toggle node).</summary>
        public static bool Unlocked => ZombiesLab.Active("pap_ammo");

        public static string Name(Kind k) => Types.FirstOrDefault(t => t.kind == k).name ?? "";

        public static Kind Of(Item gun) => gun != null && Loaded.TryGetValue(gun.Id.ToString(), out Kind k) ? k : Kind.None;

        /// <summary>The type the gun has gone (the M1911 switched to Mustang &amp; Sally's grenades).</summary>
        public static void Unload(Weapon gun)
        {
            if (gun != null && Loaded.Remove(gun.Id.ToString()))
                TellLoaded(gun, Kind.None);
        }

        private static void TellLoaded(Weapon gun, Kind k) => Send(MsgLoaded, w => { w.Write(gun.Id.ToString()); w.Write((byte)k); });

        /// <summary>A re-pack: one of the types into the gun at random (a different one from the last).</summary>
        public static Kind Load(Weapon gun)
        {
            List<Kind> choices = Choices();
            if (gun == null || choices.Count == 0 || ZombiesAmmo.IsWonderWeapon(gun))
                return Kind.None;
            Kind now = Of(gun);
            if (choices.Count > 1)
                choices.Remove(now);
            Kind pick = choices[Random.Range(0, choices.Count)];
            Put(gun, pick);
            return pick;
        }

        /// <summary>This type into the gun, told to the other games (the host rolls Turned).</summary>
        internal static void Put(Weapon gun, Kind pick)
        {
            // Never a wonder weapon (user, 2026-12-01)
            if (gun == null || ZombiesAmmo.IsWonderWeapon(gun))
                return;
            Loaded[gun.Id.ToString()] = pick;
            TellLoaded(gun, pick);
            // No notice (user, 2026-11-28: "do not put in a notification ... bo3 should have displays for them that go next
            // to the ammo counter"): its icon pops in by the counter (DrawHud)
            _loadedAt = Time.time;
            ZombiesPlugin.Log.LogInfo($"Zombies alternate ammo: {Name(pick)} in the {gun.LocalizedName()}");
        }

        // ---------- The icon by the ammo counter (BO3's): the type's own icon while the gun in the hands has one ----------

        private static float _loadedAt = -10f, _firedAt = -10f;
        private static readonly Dictionary<Kind, Texture2D> Icons = new Dictionary<Kind, Texture2D>();
        private static GUIStyle _iconName;
        private static readonly GUIContent IconNameText = new GUIContent();

        private static Texture2D Icon(Kind k)
        {
            if (Icons.TryGetValue(k, out Texture2D t))
                return t;
            // Every type's HUD icon is hud\zm_aat_<kind>.png (deadwire, blastfurnace, turned, thunderwall, fireworks)
            string file = Path.Combine(ZombiesPlugin.Dir, "hud", "zm_aat_" + k.ToString().ToLowerInvariant() + ".png");
            t = null;
            if (File.Exists(file))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(t, File.ReadAllBytes(file)))
                    t.filterMode = FilterMode.Bilinear;
                else
                    t = null;
            }
            Icons[k] = t;
            return t;
        }

        /// <summary>
        /// The held gun's alternate ammo icon, right-aligned at <paramref name="right"/> with its bottom at
        /// <paramref name="bottom"/> (just above the counter): pops in when loaded, the type's name beside it, dims while the
        /// ammo is cooling down, and pulses when it goes off. The height it took (0: none). Repaint only.
        /// </summary>
        public static float DrawHud(float s, float right, float bottom)
        {
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            Kind k = me?.HandsController?.Item is Weapon held ? Of(held) : Kind.None;
            if (k == Kind.None)
                return 0f;
            Texture2D icon = Icon(k);
            float size = 56f * s;
            float sinceLoad = Time.time - _loadedAt, sinceFire = Time.time - _firedAt;
            // Pops in big and settles; a quick pulse when it fires
            float pop = sinceLoad < 0.35f ? Mathf.Lerp(1.7f, 1f, Mathf.SmoothStep(0f, 1f, sinceLoad / 0.35f)) : 1f;
            if (sinceFire < 0.3f)
                pop *= 1f + 0.3f * Mathf.Sin(sinceFire / 0.3f * Mathf.PI);
            float cooling = Time.time < _ready ? 1f - (_ready - Time.time) / _coolFor : 1f;
            float alpha = Time.time < _ready ? Mathf.Lerp(0.3f, 0.6f, cooling) : 1f;
            float d = size * pop;
            var r = new Rect(right - size / 2f - d / 2f, bottom - size / 2f - d / 2f, d, d);
            Color was = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
            if (icon != null)
                GUI.DrawTexture(new Rect(r.x + 2f * s, r.y + 2f * s, r.width, r.height), icon, ScaleMode.ScaleToFit);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            if (icon != null)
                GUI.DrawTexture(r, icon, ScaleMode.ScaleToFit);
            // Its name beside it, always, in yellow (user, 2026-12-01); dimmer while it cools down. The label's own colour
            // carries the fade, so nothing tints it
            GUI.color = was;
            if (_iconName == null)
                _iconName = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            _iconName.fontSize = Mathf.RoundToInt(22f * s);
            Font f = ZombiesUi.DisplayImguiFont();
            if (f != null)
                _iconName.font = f;
            IconNameText.text = Name(k).ToUpperInvariant();
            float a = Mathf.Clamp01(sinceLoad / 0.25f) * (Time.time < _ready ? 0.6f : 1f);
            var nr = new Rect(right - size - 8f * s - 400f * s, bottom - size, 400f * s, size);
            _iconName.normal.textColor = new Color(0f, 0f, 0f, 0.7f * a);
            GUI.Label(new Rect(nr.x + 2f * s, nr.y + 2f * s, nr.width, nr.height), IconNameText, _iconName);
            _iconName.normal.textColor = new Color(1f, 0.85f, 0.45f, a);
            GUI.Label(nr, IconNameText, _iconName);
            return size + 6f * s;
        }

        // ---------- A hit (user, 2026-12-01: on a bullet HIT, BO3-accurate: the proc kills the zombie you hit too) ----------

        /// <summary>
        /// Your own bullet on a zombie, not a wonder weapon's (ZombiesPerkTree.AfterHit), on the shooter's game. Every
        /// type but Turned has a chance to go off here: the effect kills the zombie you hit (it's the nearest one in its
        /// reach) and what's round it, so it kills at any round even when the bullet itself wouldn't. Turned is the
        /// host's (TurnInstead), rolled on each hit there.
        /// </summary>
        public static void OnHit(Player target, DamageInfo hit)
        {
            if (!(hit.Weapon is Weapon gun) || target == null || !ZombiesMatch.Active)
                return;
            Kind k = Of(gun);
            if (k == Kind.None || k == Kind.Turned || Immune(target))
                return;
            // Not the underbarrel grenade launcher (the M16's M203): only the gun's normal fire procs (user, 2026-12-01)
            if (Singleton<GameWorld>.Instance?.MainPlayer?.HandsController is Player.FirearmController fc && ZombiesAmmo.SafeLauncherMode(fc))
                return;
            if (Time.time < _ready || Random.value > Chance)
                return;
            WentOff(k);
            Vector3 at = target.Transform.position;
            ZombiesDebug.Log($"alternate ammo: {Name(k)} on a hit");
            ZombiesPlugin.Instance.StartCoroutine(GoOff(k, gun, at));
        }

        private static void WentOff(Kind k)
        {
            _coolFor = CooldownOf(k);
            _ready = Time.time + _coolFor;
            _firedAt = Time.time;
            _firedKind = k;
        }

        // ---------- The mark by the crosshair as yours goes off (our own glyphs: the Lab's icons) ----------

        private const float ProcSeconds = 0.9f;
        private static Kind _firedKind;
        private static readonly Dictionary<Kind, Texture2D> Glyphs = new Dictionary<Kind, Texture2D>();

        /// <summary>The type's BO3 glyph flashing on the crosshair as it goes off (hud\proc_&lt;type&gt;.png; the HUD pass, repaint only).</summary>
        public static void DrawProc()
        {
            float t = (Time.time - _firedAt) / ProcSeconds;
            if (_firedKind == Kind.None || t < 0f || t >= 1f)
                return;
            if (!Glyphs.TryGetValue(_firedKind, out Texture2D glyph))
            {
                string file = Path.Combine(ZombiesPlugin.Dir, "hud", "proc_" + _firedKind.ToString().ToLowerInvariant() + ".png");
                glyph = null;
                if (File.Exists(file))
                {
                    // With mipmaps: drawn far smaller than its picture, it broke up without them (user, 2026-12-01)
                    glyph = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (ImageConversion.LoadImage(glyph, File.ReadAllBytes(file)))
                        glyph.filterMode = FilterMode.Trilinear;
                    else
                        glyph = null;
                }
                Glyphs[_firedKind] = glyph;
            }
            if (glyph == null)
                return;
            float s = Screen.height / 1080f;
            // A quick flash on the crosshair: pops in big, settles, fades (BO3's hit-marker proc), its own colours
            float size = 46f * s * (t < 0.12f ? Mathf.Lerp(1.7f, 1f, t / 0.12f) : 1f);
            float alpha = Mathf.Clamp01(t / 0.06f) * Mathf.Clamp01((1f - t) / 0.45f);
            var r = new Rect(Screen.width / 2f - size / 2f, Screen.height / 2f - size / 2f, size, size);
            Color was = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(r, glyph, ScaleMode.ScaleToFit);
            GUI.color = was;
        }

        private static IEnumerator GoOff(Kind k, Weapon gun, Vector3 at)
        {
            yield return null;
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (me == null || !ZombiesMatch.Active)
                yield break;
            if (k == Kind.DeadWire)
                yield return DeadWire(me, at, gun);
            else if (k == Kind.ThunderWall)
                ThunderWall(me, at, gun);
            else if (k == Kind.Fireworks)
                Fireworks(me, at, gun);
            else
                yield return BlastFurnace(me, at, gun);
        }

        private static bool Early => ZombiesRounds.Round <= 30;

        private static List<Player> Near(Vector3 at, float radius, int most) =>
            Singleton<GameWorld>.Instance.AllAlivePlayersList
                .Where(p => ZombiesTeam.IsZombie(p) && !Immune(p) && p.HealthController != null && p.HealthController.IsAlive
                            && Vector3.Distance(p.Transform.position, at) <= radius)
                .OrderBy(p => Vector3.Distance(p.Transform.position, at)).Take(most).ToList();

        // A share of a fresh zombie's health off it, as your own blast (the host's pool takes it like any of your hits)
        private static void Hurt(Player me, Player zombie, Weapon gun, float share, Vector3? way = null)
        {
            if (zombie == null || zombie.HealthController == null || !zombie.HealthController.IsAlive)
                return;
            // A joined player's goes to the host in our own message: Fika sends a hit's damage as 0 to 1000 at most, which
            // is 600 of a zombie's health here, so past round 5 theirs killed nothing (seen 2026-12-01: 0 of 7 at round 10)
            if (ZombiesNet.Online && !ZombiesNet.IsHost)
            {
                string id = zombie.ProfileId;
                Send(MsgHit, w => { w.Write(id); w.Write(share); });
                ZombiesFireMode.MarkHit(false);
                return;
            }
            Vector3 chest = zombie.Transform.position + Vector3.up * 1.1f;
            var info = new DamageInfo
            {
                DamageType = EDamageType.Explosion,
                Damage = ZombiesHealth.ExplosionEft(ZombiesHealth.Full * share),
                Direction = way ?? Vector3.down,
                HitPoint = chest,
                HitNormal = Vector3.up,
                MasterOrigin = chest,
                Player = Singleton<GameWorld>.Instance.GetAlivePlayerBridgeByProfileID(me.ProfileId),
                // No gun on it from the M1911: explosion hits from a shell gun are dropped as EFT's own shell blast
                // (ZombiesShells.DropEft, here and on the host), and the M1911 counts as one even with plain rounds, so
                // its alternate ammo went off but hurt nothing (2026-12-01). The kill goes to the gun in the hands
                Weapon = ZombiesShells.IsShellGun(gun) ? null : gun,
                BodyPartColliderType = EBodyPartColliderType.RibcageUp,
            };
            ZombiesPerkTree.Pass(() => ZombiesRules.HitZombie(zombie, info));
        }

        // The host lands a joined player's hit as theirs. A frame later: nothing is sent while a message is being applied
        // (ZombiesNet's no-echo rule), and their points and kill are messages
        private static IEnumerator HitFor(string by, string id, float share)
        {
            yield return null;
            Player zombie = Singleton<GameWorld>.Instance?.AllAlivePlayersList.FirstOrDefault(p => p.ProfileId == id);
            if (ZombiesMatch.Active && zombie != null && ZombiesTeam.IsZombie(zombie) && !Immune(zombie) && zombie.HealthController?.IsAlive == true)
                Kill(zombie, by, share);
        }

        // Debug log only: how many of those caught are really dead a moment later (a joined player hears of it from the
        // host). The M1911's caught zombies and killed none, and the counts of those caught didn't show it (2026-12-01)
        private static void Report(Kind k, List<Player> caught)
        {
            if (ZombiesPlugin.Instance != null)
                ZombiesPlugin.Instance.StartCoroutine(ReportSoon(k, caught));
        }

        private static IEnumerator ReportSoon(Kind k, List<Player> caught)
        {
            yield return new WaitForSeconds(1.5f);
            ZombiesDebug.Log($"alternate ammo: {Name(k)} result: {caught.Count(p => p == null || p.HealthController?.IsAlive != true)} of {caught.Count} dead");
        }

        private static Vector3 Chest(Player p) => p.Transform.position + Vector3.up * 1.15f;

        // BO3 Dead Wire (Kill-O-Watt): the current reaches up to 9 zombies round the body and fries them all dead, like
        // the Wunderwaffe (user, 2026-12-01; wiki: "affect up to nine zombies ... capable of killing zombies forever")
        // They're stunned and jerk in the current first, then die (user, 2026-12-01: "shouldnt deadwire stun before death
        // like the wunderwaffe"): they used to die at once, so the stun never showed
        private const float StunSeconds = 1.2f;

        private static IEnumerator DeadWire(Player me, Vector3 at, Weapon gun)
        {
            List<Player> near = Near(at, 6f, 9);
            var points = new List<Vector3> { at + Vector3.up * 1.15f };
            points.AddRange(near.Select(Chest));
            // Held on the host, past the kills. A daze, not the Wunderwaffe's shock: hits on a shocked zombie pay nothing,
            // and the killing one's 10 points would be lost
            ZombiesPerkTree.Knock(at, 6f, 2f, false);
            Send((byte)Kind.DeadWire, w =>
            {
                w.Write((byte)points.Count);
                foreach (Vector3 v in points)
                    Write(w, v);
                w.Write((byte)near.Count);
                foreach (Player p in near)
                    w.Write(p.ProfileId);
            });
            ShowArcs(points, near);
            ZombiesDebug.Log($"alternate ammo: Dead Wire arced to {near.Count}");
            yield return new WaitForSeconds(StunSeconds);
            if (!ZombiesMatch.Active)
                yield break;
            foreach (Player p in near)
                Hurt(me, p, gun, KillShare);
            Report(Kind.DeadWire, near);
        }

        // BO3 Thunder Wall: a small-radius blast that kills the zombies round the body and throws them straight up
        // (user, 2026-12-01; wiki: "similar to the Thundergun, except they are blasted vertically"). The bodies fly on
        // every game (ShowThunderWall marks them, ZombiesFling throws the corpse up).
        private static void ThunderWall(Player me, Vector3 at, Weapon gun)
        {
            List<Player> near = Near(at, 3.5f, 7);
            Send((byte)Kind.ThunderWall, w => Write(w, at));
            ShowThunderWall(at);
            foreach (Player p in near)
                Hurt(me, p, gun, KillShare, Vector3.up);
            ZombiesDebug.Log($"alternate ammo: Thunder Wall blasted {near.Count} up");
            Report(Kind.ThunderWall, near);
        }

        // BO3 Fireworks: the zombie you hit and those right round it burst into coloured stars, then a copy of your gun
        // rises into the air, spins and shoots the zombies it can see across the room (user, 2026-12-01; wiki). You keep
        // your real gun.
        private static void Fireworks(Player me, Vector3 at, Weapon gun)
        {
            List<Player> near = Near(at, 4.5f, 6);
            var spots = new List<Vector3> { at };
            spots.AddRange(near.Select(p => p.Transform.position));
            SendFireworkBursts(spots);
            // The zombie you hit and those round it die outright (BO3: Fireworks kills at any round; user, 2026-12-01)
            foreach (Player p in near)
                Hurt(me, p, gun, KillShare, Vector3.up);
            ZombiesPlugin.Instance.StartCoroutine(FireworkGun(me, gun, at));
            ZombiesDebug.Log($"alternate ammo: Fireworks launched {near.Count}");
            Report(Kind.Fireworks, near);
        }

        private static void SendFireworkBursts(List<Vector3> spots)
        {
            Send((byte)Kind.Fireworks, w =>
            {
                w.Write((byte)spots.Count);
                foreach (Vector3 v in spots)
                    Write(w, v);
            });
            ShowFireworks(spots);
        }

        // Up to 6 zombies, spread over its 3 s (it was one every 0.22 s with no limit: up to 14)
        private const float GunShootSeconds = 3f, GunShotEvery = 0.45f;
        private const int GunMost = 6;

        // The floating gun: a copy of your gun model rises, spins level and picks off the zombies it can see (its own
        // game; each one it shoots bursts on every game). You keep your real gun — this is only a model. Its shots kill
        // outright, a flat base, not the held gun's damage (user, 2026-12-01: weak with the 1911, instant with the SVD).
        private static IEnumerator FireworkGun(Player me, Weapon gun, Vector3 at)
        {
            Vector3 center = at + Vector3.up * 1.3f;
            GameObject model = null;
            yield return BoxGuns.MakeItemModel(gun, m => model = m);
            if (model == null || me == null)
            {
                if (model != null) UnityEngine.Object.Destroy(model);
                yield break;
            }
            model.transform.position = center;
            model.transform.localScale = Vector3.one * 0.85f;
            model.SetActive(true);
            Light light = model.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.85f, 0.45f);
            light.range = 6f;
            light.intensity = 2f;
            var shot = new HashSet<string>();
            var shotAt = new List<Player>();
            float next = 0f;
            for (float t = 0f; t < 1f && ZombiesMatch.Active; t += Time.deltaTime / GunShootSeconds)
            {
                // Spin level about the world up axis, bobbing just above the body
                model.transform.rotation = Quaternion.Euler(0f, t * 900f, 0f);
                model.transform.position = center + Vector3.up * Mathf.Sin(t * Mathf.PI) * 0.2f;
                if (Time.time >= next && shot.Count < GunMost)
                {
                    next = Time.time + GunShotEvery;
                    Player prey = Near(center, 12f, 48).FirstOrDefault(p => !shot.Contains(p.ProfileId)
                        && !Physics.Linecast(center, Chest(p), LayersMaskController.HighPolyWithTerrainMask));
                    if (prey != null)
                    {
                        shot.Add(prey.ProfileId);
                        shotAt.Add(prey);
                        light.intensity = 4f;
                        Vector3 to = prey.Transform.position;
                        var one = new List<Vector3> { to };
                        SendFireworkBursts(one);
                        Hurt(me, prey, gun, KillShare, Vector3.up);
                    }
                }
                light.intensity = Mathf.Lerp(light.intensity, 2f, Time.deltaTime * 8f);
                yield return null;
            }
            UnityEngine.Object.Destroy(model);
            ZombiesDebug.Log($"alternate ammo: Fireworks' gun shot {shot.Count}");
            Report(Kind.Fireworks, shotAt);
        }

        private static IEnumerator BlastFurnace(Player me, Vector3 at, Weapon gun)
        {
            List<Player> burning = Near(at, 4f, 7);
            Send((byte)Kind.BlastFurnace, w =>
            {
                Write(w, at);
                w.Write((byte)burning.Count);
                foreach (Player p in burning)
                    w.Write(p.ProfileId);
            });
            ShowFire(at, burning);
            ZombiesDebug.Log($"alternate ammo: Blast Furnace set {burning.Count} alight");
            // The zombie you hit dies at once; the rest drop one by one over the 3 s, nearest first, each from one killing
            // hit. Burn damage in 6 ticks (until 2026-12-01) paid 10 points a tick, and from round 10 each tick a zombie
            // lived through could take its legs, as a blast does: about 3 in 4 burnt as crawlers
            if (burning.Count > 0)
                Hurt(me, burning[0], gun, KillShare);
            for (int i = 1; i < burning.Count; i++)
            {
                yield return new WaitForSeconds(3f / (burning.Count - 1));
                if (!ZombiesMatch.Active)
                    yield break;
                Hurt(me, burning[i], gun, KillShare);
            }
            Report(Kind.BlastFurnace, burning);
        }

        private static void Write(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static Vector3 Read(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        // ---------- Turned: the host moves the zombie ----------

        private class TurnedOne
        {
            public string By, Id;
            public float Until, NextSwing;
            // How fast it has really run (logged: user, 2026-12-01, "turned zombie should be a sprinter")
            public Vector3 At;
            public float SampledAt, Fastest, NextLog;
            // How far off its prey is (0: none, or in reach)
            public float PreyAt;
            public int Kills;
        }

        private static readonly Dictionary<BotOwner, TurnedOne> Turned = new Dictionary<BotOwner, TurnedOne>();

        // The guns the other players have a type in (the host: theirs to roll Turned with), and when each may Turn one
        // again: their cooldown after any type (theirs is on their own game, so the host times it from their messages)
        private static readonly Dictionary<string, Kind> Theirs = new Dictionary<string, Kind>();
        private static readonly Dictionary<string, float> TurnReady = new Dictionary<string, float>();

        // Every game: the zombies that are Turned now, till when at the latest (no player's hit counts on one)
        private static readonly Dictionary<string, float> TurnedIds = new Dictionary<string, float>();

        /// <summary>A Turned zombie: nothing a player does hurts it (user, 2026-12-01: "im able to kill my own turned zombie").</summary>
        public static bool Immune(Player zombie) =>
            TurnedIds.Count > 0 && zombie != null && TurnedIds.TryGetValue(zombie.ProfileId, out float until) && Time.time < until;

        /// <summary>
        /// The host, on every hit on this zombie (ZombiesHealth): true when it's Turned instead. A bullet from a gun with
        /// Turned in it, none Turned already, the player's cooldown over, and the zombie in with the players and on its feet
        /// (one outside couldn't get to the others). The kill is credited here, as it doesn't die. On hits, not only kills,
        /// since 2026-12-01: a late round's zombie takes a mag to kill, so it hardly ever went off there.
        /// </summary>
        public static bool TurnInstead(Player zombie, DamageInfo hit)
        {
            try
            {
                if (hit.DamageType != EDamageType.Bullet || !(hit.Weapon is Weapon gun) || ZombiesAmmo.IsWonderWeapon(gun))
                    return false;
                Player by = hit.Player?.iPlayer as Player;
                if (by == null)
                    return false;
                Kind k = by.IsYourPlayer ? Of(gun) : Theirs.TryGetValue(gun.Id.ToString(), out Kind theirs) ? theirs : Kind.None;
                if (k != Kind.Turned)
                    return false;
                // As with the others, not the underbarrel launcher
                if (by.HandsController is Player.FirearmController fc && ZombiesAmmo.SafeLauncherMode(fc))
                    return false;
                // No line in the log for a miss: it's rolled on every hit
                BotOwner z = zombie.AIData?.BotOwner;
                if (Turned.Count > 0 || by.IsYourPlayer && Time.time < _ready
                    || TurnReady.TryGetValue(by.ProfileId, out float ready) && Time.time < ready
                    || ZombiesRounds.WhyNotTurn(z) != null || Random.value > Chance)
                    return false;
                string id = zombie.ProfileId, who = by.ProfileId;
                TurnReady[who] = Time.time + CooldownOf(Kind.Turned);
                Turned[z] = new TurnedOne { By = who, Id = id, Until = Time.time + TurnedSeconds, NextSwing = Time.time + 0.6f };
                ZombiesWidow.Free(z);
                ZombiesRounds.Run(z);
                Send((byte)Kind.Turned, w => { w.Write(id); w.Write(TurnedSeconds); w.Write(who); });
                BeTurned(zombie, TurnedSeconds, who);
                EBodyPart? part = hit.HittedBallisticCollider is BodyPartCollider c ? c.BodyPartType : ZombiesRules.HitPart;
                ZombiesStats.CreditKill(by, part == EBodyPart.Head, gun);
                ZombiesPlugin.Log.LogInfo($"Zombies alternate ammo: a zombie Turned for {TurnedSeconds:0} s (by {by.Profile?.Nickname})");
                return true;
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Zombies alternate ammo: Turned failed, the zombie dies ({e.Message})");
                return false;
            }
        }

        // On every game: the zombie on the players' side now
        private static void BeTurned(Player zombie, float seconds, string by)
        {
            TurnedIds[zombie.ProfileId] = Time.time + seconds + 2f;
            if (by != null && by == Singleton<GameWorld>.Instance?.MainPlayer?.ProfileId)
                WentOff(Kind.Turned);
            ShowTurned(zombie, seconds);
        }

        /// <summary>The zombie that's Turned now, or null (every game; the dev file's "aim turned").</summary>
        internal static Player TurnedNow => _turnedBody != null && Immune(_turnedBody) ? _turnedBody : null;

        /// <summary>
        /// A Turned zombie's sprint (m/s). Our own code runs it along its route (ZombiesRounds.DriveCrawlers): with a
        /// sprinter's pace EFT walked it at 1 m/s, and stopped it at every new route to prey that's always moving (user,
        /// 2026-12-01, "turned zombie should be a sprinter").
        /// </summary>
        internal const float SprintSpeed = 3.6f;

        /// <summary>Its speed close to its prey (m/s), where it runs but doesn't sprint.</summary>
        internal const float CloseSpeed = 3f;

        /// <summary>
        /// Whether it sprints now: only well off its prey. EFT checks the body's state before a swing, so it's down to a
        /// run before it's in reach (1.8 m), and swings as it runs.
        /// </summary>
        internal static bool Sprints(BotOwner z) => z != null && Turned.TryGetValue(z, out TurnedOne t) && t.PreyAt > 3.5f;

        /// <summary>A turned zombie fights for the players: never slaps one (ZombiesRounds).</summary>
        public static bool IsTurned(BotOwner z) => z != null && Turned.ContainsKey(z);

        /// <summary>Where a turned zombie heads: the nearest other zombie (ZombiesRounds' hunt, on the host).</summary>
        public static Vector3? TurnedGoal(BotOwner z)
        {
            if (z == null || !Turned.ContainsKey(z))
                return null;
            Player prey = Prey(z);
            return prey != null ? prey.Transform.position : (Vector3?)z.Position;
        }

        private static Player Prey(BotOwner z)
        {
            Player body = z.GetPlayer;
            if (body == null)
                return null;
            // Only those in with the players (one through the wall at its window was nearest, and never got reached)
            return Singleton<GameWorld>.Instance.AllAlivePlayersList
                .Where(p => p != body && ZombiesTeam.IsZombie(p) && p.HealthController != null && p.HealthController.IsAlive
                            && !IsTurned(p.AIData?.BotOwner) && ZombiesRounds.IsIn(p.AIData?.BotOwner)
                            && Vector3.Distance(p.Transform.position, body.Transform.position) < 30f)
                .OrderBy(p => Vector3.Distance(p.Transform.position, body.Transform.position)).FirstOrDefault();
        }

        private static void TickHost()
        {
            if (Turned.Count == 0 || !ZombiesNet.IsHost)
                return;
            foreach (BotOwner z in Turned.Keys.ToList())
            {
                TurnedOne t = Turned[z];
                Player body = z?.GetPlayer;
                if (body == null || body.HealthController == null || !body.HealthController.IsAlive)
                {
                    ZombiesPlugin.Log.LogInfo($"Zombies alternate ammo: the Turned zombie was killed or taken away ({t.Kills} kills, {Mathf.Max(0f, t.Until - Time.time):0} s left)");
                    Turned.Remove(z);
                    Over(t.Id);
                    continue;
                }
                float since = Time.time - t.SampledAt;
                if (since >= 0.5f)
                {
                    Vector3 now = body.Transform.position;
                    if (t.SampledAt > 0f)
                        t.Fastest = Mathf.Max(t.Fastest, Vector3.Distance(now, t.At) / since);
                    t.At = now;
                    t.SampledAt = Time.time;
                }
                // Its time up, its kills done, or it's the only zombie left of the round (which would wait for it): it
                // drops dead. No kill: that was credited as it Turned
                if (Time.time >= t.Until || t.Kills >= TurnedKills || ZombiesRounds.Left <= 1)
                {
                    ZombiesPlugin.Log.LogInfo($"Zombies alternate ammo: the Turned zombie drops ({t.Kills} kills, {Mathf.Max(0f, t.Until - Time.time):0} s left, ran at up to {t.Fastest:0.0} m/s)");
                    Turned.Remove(z);
                    Over(t.Id);
                    body.ActiveHealthController?.Kill(EDamageType.Undefined);
                    continue;
                }
                Player prey = Prey(z);
                t.PreyAt = prey != null ? Vector3.Distance(prey.Transform.position, body.Transform.position) : 0f;
                if (Time.time >= t.NextLog)
                {
                    t.NextLog = Time.time + 3f;
                    ZombiesDebug.Log($"alternate ammo: the Turned zombie at {body.Transform.position}, {(prey != null ? $"prey {t.PreyAt:0.0} m off" : "no prey in with it")}, "
                        + $"{t.Kills} kills, fastest so far {t.Fastest:0.0} m/s");
                }
                if (prey == null || Time.time < t.NextSwing || Vector3.Distance(prey.Transform.position, body.Transform.position) > 1.8f)
                    continue;
                // A swing every 1.5 s: at one a second a crowd used up its kills in 20 of its 30 s
                t.NextSwing = Time.time + 1.5f;
                ZombiesPlugin.Instance.StartCoroutine(Swing(z, body, prey, t));
            }
        }

        // It can be hurt again, and its label goes, on every game
        private static void Over(string id)
        {
            TurnedIds.Remove(id);
            Send(MsgTurnedOver, w => w.Write(id));
        }

        private static IEnumerator Swing(BotOwner z, Player body, Player prey, TurnedOne t)
        {
            try
            {
                ZombiesRounds.Face(z, prey.Transform.position + Vector3.up * 1.4f);
                if (body.HandsController is Player.KnifeController arms)
                    ZombiesRounds.OurKick(arms);
                ZombiesZombieVox.Swing(body, false);
                if (ZombiesNet.Online)
                    ZombiesNet.ZombieSwing(body.ProfileId, false);
            }
            catch
            {
            }
            yield return new WaitForSeconds(0.35f);
            if (body == null || !body.HealthController.IsAlive || prey == null || !prey.HealthController.IsAlive
                || Vector3.Distance(prey.Transform.position, body.Transform.position) > 2.2f)
                yield break;
            t.Kills++;
            Kill(prey, t.By, 1.5f);
            ZombiesDebug.Log($"alternate ammo: the Turned zombie's blow {t.Kills}, its prey {(prey.HealthController.IsAlive ? "lived" : "died")}");
        }

        // The host lands a blow worth this many fresh zombies' health, as the turning player's (their kill)
        private static void Kill(Player zombie, string by, float share)
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            Vector3 chest = Chest(zombie);
            var info = new DamageInfo
            {
                DamageType = EDamageType.Explosion,
                Damage = ZombiesHealth.ExplosionEft(ZombiesHealth.Full * share),
                Direction = Vector3.down,
                HitPoint = chest,
                HitNormal = Vector3.up,
                MasterOrigin = chest,
                Player = by != null ? world?.GetAlivePlayerBridgeByProfileID(by) : null,
                BodyPartColliderType = EBodyPartColliderType.RibcageUp,
            };
            ZombiesPerkTree.Pass(() => zombie.ApplyDamageInfo(info, EBodyPart.Chest, EBodyPartColliderType.RibcageUp, 0f));
        }

        // ---------- Every game: the looks ----------

        private static void Send(byte k, System.Action<BinaryWriter> body)
        {
            try
            {
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(k);
                    body(w);
                    w.Flush();
                    ZombiesNet.SendMod(Channel, ms.ToArray());
                }
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"alternate ammo send: {e.Message}");
            }
        }

        public static void Listen()
        {
            if (_listening)
                return;
            _listening = true;
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                if (!ZombiesMatch.Active || data == null || data.Length < 1)
                    return;
                try
                {
                    using (var r = new BinaryReader(new MemoryStream(data)))
                    {
                        byte k = r.ReadByte();
                        // Only the first of a Fireworks' messages starts it (its gun's shots send more)
                        if (ZombiesNet.IsHost && !string.IsNullOrEmpty(from)
                            && (k == (byte)Kind.DeadWire || k == (byte)Kind.BlastFurnace || k == (byte)Kind.ThunderWall || k == (byte)Kind.Fireworks)
                            && !(TurnReady.TryGetValue(from, out float until) && Time.time < until))
                            TurnReady[from] = Time.time + CooldownOf((Kind)k);
                        GameWorld world = Singleton<GameWorld>.Instance;
                        Player ById(string id) => world?.AllAlivePlayersList.FirstOrDefault(p => p.ProfileId == id);
                        switch (k)
                        {
                            case (byte)Kind.DeadWire:
                                {
                                    int n = r.ReadByte();
                                    var points = new List<Vector3>();
                                    for (int i = 0; i < n; i++)
                                        points.Add(Read(r));
                                    int held = r.ReadByte();
                                    var stunned = new List<Player>();
                                    for (int i = 0; i < held; i++)
                                        if (ById(r.ReadString()) is Player p)
                                            stunned.Add(p);
                                    ShowArcs(points, stunned);
                                    break;
                                }
                            case (byte)Kind.BlastFurnace:
                                {
                                    Vector3 at = Read(r);
                                    int n = r.ReadByte();
                                    var bodies = new List<Player>();
                                    for (int i = 0; i < n; i++)
                                        if (ById(r.ReadString()) is Player p)
                                            bodies.Add(p);
                                    ShowFire(at, bodies);
                                    break;
                                }
                            case (byte)Kind.Turned:
                                {
                                    Player turned = ById(r.ReadString());
                                    float seconds = r.ReadSingle();
                                    string by = r.ReadString();
                                    if (turned != null)
                                        BeTurned(turned, seconds, by);
                                    break;
                                }
                            case (byte)Kind.ThunderWall:
                                ShowThunderWall(Read(r));
                                break;
                            case (byte)Kind.Fireworks:
                                {
                                    int n = r.ReadByte();
                                    var spots = new List<Vector3>();
                                    for (int i = 0; i < n; i++)
                                        spots.Add(Read(r));
                                    ShowFireworks(spots);
                                    break;
                                }
                            case MsgHit:
                                {
                                    string id = r.ReadString();
                                    float share = r.ReadSingle();
                                    if (ZombiesNet.IsHost && ZombiesPlugin.Instance != null)
                                        ZombiesPlugin.Instance.StartCoroutine(HitFor(from, id, share));
                                    break;
                                }
                            case MsgTurnedOver:
                                TurnedIds.Remove(r.ReadString());
                                break;
                            case MsgLoaded:
                                Theirs[r.ReadString()] = (Kind)r.ReadByte();
                                break;
                        }
                    }
                }
                catch (System.Exception e)
                {
                    ZombiesDebug.Log($"alternate ammo look: {e.Message}");
                }
            });
        }

        private static Material _fx;
        private static Texture2D _dot;

        private static Material Fx
        {
            get
            {
                if (_fx != null)
                    return _fx;
                Shader shader = Shader.Find("Sprites/Default");
                _fx = shader != null ? new Material(shader) { mainTexture = Dot } : null;
                return _fx;
            }
        }

        // A soft round spot (the fire's flecks)
        private static Texture2D Dot
        {
            get
            {
                if (_dot != null)
                    return _dot;
                const int n = 32;
                _dot = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                        float a = Mathf.Clamp01(1f - d);
                        _dot.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
                    }
                _dot.Apply();
                return _dot;
            }
        }

        private static void ShowArcs(List<Vector3> points, List<Player> stunned)
        {
            // Our own jerking, on every game, until they die
            foreach (Player p in stunned)
                if (p != null && !Immune(p) && p.HealthController?.IsAlive == true)
                    (p.GetComponent<ZombieShockJitter>() ?? p.gameObject.AddComponent<ZombieShockJitter>()).Begin(p, StunSeconds + 0.4f);
            if (points == null || points.Count == 0 || Fx == null)
                return;
            // Each type its own sound (user, 2026-11-28): Cold War's Dead Wire blasts, Brain Rot for Turned, Burned Out's
            // flare and BO3's burning flesh for Blast Furnace (data\sounds\zm_aat_*)
            ZombiesSounds.At("zm_aat_deadwire_#", points[0], 0.8f, 35f);
            var go = new GameObject("Zombies_DeadWire");
            go.transform.position = points[0];
            go.AddComponent<AltFx>().Arcs(points);
        }

        private static void ShowFire(Vector3 at, List<Player> bodies)
        {
            if (bodies == null || Fx == null)
                return;
            ZombiesSounds.At("zm_aat_furnace_#", at, 0.75f, 35f);
            ZombiesSounds.At("zm_aat_burn_#", at, 0.45f, 20f);
            // Where the killed zombie fell, and on each one it caught
            Flames(null, at + Vector3.up * 0.5f);
            foreach (Player p in bodies)
                if (p != null)
                    Flames(((Component)p).transform, Vector3.up);
        }

        /// <summary>Blast Furnace's flames at a spot for a while (a hellhound's fiery end).</summary>
        internal static void FlamesAt(Vector3 at, float seconds)
        {
            if (Fx == null)
                return;
            var go = new GameObject("Zombies_Flames");
            go.transform.position = at;
            go.AddComponent<AltFx>().Fire(seconds, false);
        }

        private static void Flames(Transform on, Vector3 at)
        {
            var go = new GameObject("Zombies_BlastFurnace");
            if (on != null)
                go.transform.SetParent(on, false);
            go.transform.localPosition = at;
            go.AddComponent<AltFx>().Fire(3f, on != null);
        }

        private static AltFx NewFx(string name, Vector3 at)
        {
            var go = new GameObject(name);
            go.transform.position = at;
            return go.AddComponent<AltFx>();
        }

        private static void ShowThunderWall(Vector3 at)
        {
            if (Fx == null)
                return;
            ZombiesSounds.At("zm_aat_thunderwall_#", at, 0.85f, 35f);
            NewFx("Zombies_ThunderWall", at).Blast();
            // Throw the bodies straight up on this game as they die (every game marks its own, so they fly for everyone)
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world != null)
                foreach (Player z in world.AllAlivePlayersList)
                    if (ZombiesTeam.IsZombie(z) && !Immune(z) && Vector3.Distance(z.Transform.position, at) <= 3.5f)
                        ZombiesFling.Mark(z, Vector3.up * 9f + new Vector3(Random.Range(-1.3f, 1.3f), 0f, Random.Range(-1.3f, 1.3f)));
        }

        // One rising firework over each caught zombie (and the body), lightly staggered for a volley
        private static void ShowFireworks(List<Vector3> spots)
        {
            if (Fx == null || spots == null || spots.Count == 0)
                return;
            ZombiesSounds.At("zm_aat_fireworks_#", spots[0], 0.85f, 40f);
            for (int i = 0; i < spots.Count; i++)
                NewFx("Zombies_Fireworks", spots[i]).Firework(spots[i], 0.1f * i, 1f / spots.Count);
        }

        private static void ShowTurned(Player p, float seconds)
        {
            if (p == null)
                return;
            ZombiesSounds.At("zm_aat_turned_#", p.Transform.position, 0.8f, 30f);
            var go = new GameObject("Zombies_Turned");
            go.transform.SetParent(((Component)p).transform, false);
            go.transform.localPosition = Vector3.up * 1.2f;
            go.AddComponent<AltFx>().Glow(seconds, p);
            _turnedBody = p;
            _turnedUntil = Time.time + seconds;
        }

        // ---------- TURNED over its head while it fights for you (user, 2026-12-01), on every game ----------

        private static Player _turnedBody;
        private static float _turnedUntil;
        private static GUIStyle _turnedStyle;

        /// <summary>
        /// The word over the Turned zombie's head, smaller the further off it is (ZombiesMatch's HUD pass, repaint only: a
        /// component's own OnGUI showed nothing). Right next to you its head is above the screen, so it's kept on it.
        /// </summary>
        public static void DrawTurned()
        {
            if (_turnedBody == null || !Immune(_turnedBody))
                return;
            Camera cam = Camera.main;
            if (cam == null)
                return;
            Vector3 over = (_turnedBody.PlayerBones?.Head?.Original != null ? _turnedBody.PlayerBones.Head.Original.position
                : _turnedBody.Transform.position + Vector3.up * 1.7f) + Vector3.up * 0.4f;
            Vector3 at = cam.WorldToScreenPoint(over);
            if (at.z <= 0f || at.z > 40f || at.x < 0f || at.x > Screen.width)
                return;
            float s = Screen.height / 1080f;
            if (_turnedStyle == null)
            {
                _turnedStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, clipping = TextClipping.Overflow };
                Font font = ZombiesUi.DisplayImguiFont();
                if (font != null)
                    _turnedStyle.font = font;
            }
            float size = 34f * Mathf.Clamp(5f / at.z, 0.5f, 1.2f) * s;
            _turnedStyle.fontSize = Mathf.Max(11, Mathf.RoundToInt(size));
            float alpha = Mathf.Clamp01((_turnedUntil - Time.time) / 0.6f);
            float y = Mathf.Clamp(Screen.height - at.y, 70f * s, Screen.height - 70f * s);
            var r = new Rect(at.x - 200f, y - size, 400f, size * 2f);
            _turnedStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f * alpha);
            GUI.Label(new Rect(r.x + 2f * s, r.y + 2f * s, r.width, r.height), "TURNED", _turnedStyle);
            _turnedStyle.normal.textColor = new Color(0.45f, 1f, 0.35f, alpha);
            GUI.Label(r, "TURNED", _turnedStyle);
        }

        /// <summary>The looks: Dead Wire's arcs, Blast Furnace's flames, Turned's green glow, Thunder Wall's shock wall, Fireworks' star bursts.</summary>
        private sealed class AltFx : MonoBehaviour
        {
            private static readonly Color Bolt = new Color(0.55f, 0.8f, 1f);

            public void Arcs(List<Vector3> points) => StartCoroutine(ArcsRun(points));

            private IEnumerator ArcsRun(List<Vector3> points)
            {
                Light light = MakeLight(Bolt, 7f);
                var lines = new List<LineRenderer>();
                for (int i = 1; i < points.Count; i++)
                {
                    var b = new GameObject("arc").AddComponent<LineRenderer>();
                    b.transform.SetParent(transform, false);
                    b.useWorldSpace = true;
                    b.sharedMaterial = Fx;
                    b.widthMultiplier = 0.03f;
                    b.positionCount = 8;
                    b.startColor = b.endColor = Bolt;
                    lines.Add(b);
                }
                float until = Time.time + StunSeconds;
                while (Time.time < until)
                {
                    light.intensity = Random.Range(1.5f, 3f);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        // From the hit zombie, hopping on through the ones before (a chain)
                        Vector3 a = points[i], z = points[i + 1];
                        for (int s = 0; s < 8; s++)
                        {
                            float t = s / 7f;
                            Vector3 p = Vector3.Lerp(a, z, t);
                            if (s > 0 && s < 7)
                                p += Random.insideUnitSphere * 0.22f;
                            lines[i].SetPosition(s, p);
                        }
                        lines[i].enabled = Random.value < 0.85f;
                    }
                    yield return new WaitForSeconds(0.04f);
                }
                Destroy(gameObject);
            }

            public void Fire(float seconds, bool carried) => StartCoroutine(FireRun(seconds, carried));

            private IEnumerator FireRun(float seconds, bool carried)
            {
                var ps = gameObject.AddComponent<ParticleSystem>();
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ParticleSystem.MainModule main = ps.main;
                main.loop = true;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.7f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(0.4f, 1.1f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.32f);
                main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.55f, 0.1f, 0.9f), new Color(1f, 0.85f, 0.3f, 0.8f));
                main.gravityModifier = -0.15f;
                main.maxParticles = 80;
                ParticleSystem.EmissionModule emission = ps.emission;
                emission.rateOverTime = 45f;
                ParticleSystem.ShapeModule shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.radius = 0.35f;
                ParticleSystem.ColorOverLifetimeModule fade = ps.colorOverLifetime;
                fade.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(new Color(1f, 0.9f, 0.5f), 0f), new GradientColorKey(new Color(0.8f, 0.2f, 0.05f), 1f) },
                    new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0f, 1f) });
                fade.color = g;
                var renderer = GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial = Fx;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                ps.Play();
                Light light = MakeLight(new Color(1f, 0.5f, 0.15f), 4f);
                float until = Time.time + seconds;
                while (Time.time < until && (!carried || transform.parent != null))
                {
                    light.intensity = Random.Range(1.2f, 2.2f);
                    yield return new WaitForSeconds(0.06f);
                }
                Destroy(gameObject);
            }

            private LineRenderer Line(string name, int points, float width, Color a, Color b)
            {
                var line = new GameObject(name).AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                line.useWorldSpace = true;
                line.sharedMaterial = Fx;
                line.widthMultiplier = width;
                line.positionCount = points;
                line.startColor = a;
                line.endColor = b;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                return line;
            }

            // One puff of flecks, all at once
            private void Flecks(int count, float speed, float size, float life, float gravity, Gradient colours, bool up)
            {
                var ps = gameObject.AddComponent<ParticleSystem>();
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ParticleSystem.MainModule main = ps.main;
                main.loop = false;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.5f, life);
                main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.5f, speed);
                main.startSize = new ParticleSystem.MinMaxCurve(size * 0.5f, size);
                main.startColor = new ParticleSystem.MinMaxGradient(colours) { mode = ParticleSystemGradientMode.RandomColor };
                main.gravityModifier = gravity;
                main.maxParticles = count;
                ParticleSystem.EmissionModule emission = ps.emission;
                emission.rateOverTime = 0f;
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });
                ParticleSystem.ShapeModule shape = ps.shape;
                shape.shapeType = up ? ParticleSystemShapeType.Cone : ParticleSystemShapeType.Sphere;
                shape.radius = up ? 0.8f : 0.1f;
                if (up)
                {
                    shape.angle = 12f;
                    shape.rotation = new Vector3(-90f, 0f, 0f);
                }
                ParticleSystem.ColorOverLifetimeModule fade = ps.colorOverLifetime;
                fade.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
                fade.color = g;
                var renderer = GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial = Fx;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                ps.Play();
            }

            private static Gradient Colours(params Color[] colours)
            {
                var g = new Gradient();
                g.SetKeys(colours.Select((c, i) => new GradientColorKey(c, colours.Length > 1 ? i / (colours.Length - 1f) : 0f)).ToArray(),
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
                return g;
            }

            public void Blast() => StartCoroutine(BlastRun());

            // Thunder Wall: a burst of air rushing outward (no ring, user 2026-12-01) and some up, as the bodies are thrown up
            private IEnumerator BlastRun()
            {
                var pale = new Color(0.72f, 0.95f, 1f);
                Light light = MakeLight(pale, 8f);
                Vector3 origin = transform.position + Vector3.up * 0.4f;
                // A sphere of fast, near-weightless dust: the air blown out in every direction
                Flecks(100, 9f, 0.15f, 0.8f, 0.08f, Colours(new Color(0.7f, 0.68f, 0.62f), pale), false);
                // Wisps streaking outward along the ground and fading as they go (not a closed ring)
                const int wisps = 12;
                const float seconds = 0.5f;
                var lines = new List<LineRenderer>();
                for (int i = 0; i < wisps; i++)
                    lines.Add(Line("wisp", 2, 0.08f, pale, new Color(pale.r, pale.g, pale.b, 0f)));
                for (float t = 0f; t < 1f; t += Time.deltaTime / seconds)
                {
                    float e = 1f - (1f - t) * (1f - t);
                    float rad = Mathf.Lerp(0.2f, 4.5f, e), a = 1f - t;
                    light.intensity = 3.5f * a;
                    for (int i = 0; i < wisps; i++)
                    {
                        float ang = i / (float)wisps * Mathf.PI * 2f;
                        Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                        lines[i].startColor = new Color(pale.r, pale.g, pale.b, a * 0.6f);
                        lines[i].endColor = new Color(pale.r, pale.g, pale.b, 0f);
                        lines[i].SetPosition(0, origin + dir * (rad * 0.55f) + Vector3.up * (0.1f + 0.2f * e));
                        lines[i].SetPosition(1, origin + dir * rad + Vector3.up * (0.1f + 0.5f * e));
                    }
                    yield return null;
                }
                foreach (LineRenderer l in lines)
                    l.enabled = false;
                light.enabled = false;
                Destroy(gameObject, 0.3f);
            }

            // lit: its share of the volley's light. Each at full, 7 bursts lit at once, the likely cause of a teammate's
            // screen going almost white-green beside them (seen 2026-12-01)
            public void Firework(Vector3 ground, float delay, float lit) => StartCoroutine(FireworkRun(ground, delay, lit));

            // Fireworks: a spark climbs a short way off the body, then bursts into a big spray of coloured stars that lasts
            // (user, 2026-12-01: lower, more of them, longer, purple/green/yellow/red)
            private IEnumerator FireworkRun(Vector3 ground, float delay, float lit)
            {
                if (delay > 0f)
                    yield return new WaitForSeconds(delay);
                Vector3 from = ground + Vector3.up * 0.6f;
                float rise = Physics.Raycast(from, Vector3.up, out RaycastHit roof, 1.6f, LayersMaskController.HighPolyWithTerrainMask)
                    ? Mathf.Max(0.3f, roof.distance - 0.3f) : 1.2f;
                Vector3 burst = from + Vector3.up * rise;
                var purple = new Color(0.7f, 0.2f, 0.95f);
                var green = new Color(0.3f, 1f, 0.3f);
                var yellow = new Color(1f, 0.95f, 0.25f);
                var red = new Color(1f, 0.25f, 0.2f);
                Light light = MakeLight(yellow, 7f);
                ZombiesSounds.At("zm_aat_fireworks_launch_#", ground, 0.75f, 30f);
                LineRenderer tail = Line("tail", 2, 0.05f, new Color(1f, 1f, 1f, 0f), yellow);
                const float climb = 0.25f;
                for (float t = 0f; t < 1f; t += Time.deltaTime / climb)
                {
                    float e = 1f - (1f - t) * (1f - t);
                    Vector3 head = Vector3.Lerp(from, burst, e);
                    tail.SetPosition(0, Vector3.Lerp(from, burst, Mathf.Max(0f, e - 0.35f)));
                    tail.SetPosition(1, head);
                    transform.position = head;
                    light.intensity = 1.5f * lit;
                    yield return null;
                }
                tail.enabled = false;
                transform.position = burst;
                ZombiesSounds.At("zm_aat_fireworks_#", burst, 0.8f, 35f);
                // A big spray of coloured stars, long-lived so it hangs in the air
                Flecks(140, 6f, 0.12f, 1.6f, 0.28f, Colours(purple, green, yellow, red), false);
                const float glow = 1.7f;
                for (float t = 0f; t < 1f; t += Time.deltaTime / glow)
                {
                    light.intensity = (t < 0.08f ? 5f : Random.Range(0.9f, 2.2f)) * (1f - t) * lit;
                    light.color = Color.HSVToRGB(Mathf.Repeat(t * 3f, 1f), 0.7f, 1f);
                    yield return null;
                }
                Destroy(gameObject);
            }

            public void Glow(float seconds, Player of) => StartCoroutine(GlowRun(seconds, of));

            private IEnumerator GlowRun(float seconds, Player of)
            {
                Light light = MakeLight(new Color(0.35f, 1f, 0.35f), 3.5f);
                float until = Time.time + seconds;
                while (Time.time < until && transform.parent != null && Immune(of))
                {
                    light.intensity = 1.6f + Mathf.Sin(Time.time * 6f) * 0.5f;
                    yield return null;
                }
                Destroy(gameObject);
            }

            private Light MakeLight(Color c, float range)
            {
                Light light = gameObject.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = c;
                light.range = range;
                light.shadows = LightShadows.None;
                return light;
            }
        }

        // ---------- A new match, every frame ----------

        public static void Tick()
        {
            try
            {
                TickHost();
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"alternate ammo tick: {e.Message}");
            }
        }

        public static void Reset()
        {
            Loaded.Clear();
            Theirs.Clear();
            TurnReady.Clear();
            TurnedIds.Clear();
            _turnedBody = null;
            Turned.Clear();
            ZombiesFling.Reset();
            _ready = 0f;
            _firedKind = Kind.None;
        }
    }
}
