using System;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Dev commands from a file, for testing a running match without clicking through F12 (Claude's live sessions):
    /// BepInEx/config/zm_dev.txt, read every half second in a match, each line run once, then the file is deleted.
    ///   give &lt;gun id&gt;                         a box gun into your hands (raygun, thundergun, m1911, ...)
    ///   weather &lt;clouds&gt; &lt;rain&gt; &lt;fog&gt; &lt;wind&gt;  the map weather held there
    ///   points &lt;n&gt;                           points added
    ///   cfg &lt;section&gt;|&lt;key&gt;|&lt;value&gt;          any of this mod's F12 settings set
    ///   tp &lt;x&gt; &lt;y&gt; &lt;z&gt; [yaw]                 you, moved there (facing yaw)
    ///   look &lt;yaw&gt; [pitch]                    where you look
    ///   goto &lt;type&gt; [what] [distance]         in front of a layout entry, facing it (goto PackAPunch)
    ///   keys                                  logs what decides whether our keys and the grenade work now
    ///   grenade [tactical]                    the grenade key's press, as a tap
    ///   god on|off                            god mode (F12's saved setting, so it's set, never flipped)
    ///   power                                 the power on
    ///   perk &lt;id&gt;                             a perk, no bottle (widow, mule, jugg, ...)
    ///   round &lt;n&gt; / killall                   to that round / every zombie dead (asked of the host)
    ///   pap                                   the gun in your hands Pack-a-Punched
    ///   alt deadwire|blastfurnace|turned|off  that alternate ammo in the gun in your hands
    ///   altchance &lt;0-1&gt;                       how often alternate ammo goes off (this game, till it closes)
    ///   aim [head|turned]                     at the nearest zombie in sight, or the Turned one
    ///   probe on|off                          records how every zombie moves here (off logs the sums)
    ///   tune corner|space|reach|lock|rise on|off     ZombiesMover's changes (on = ours), to compare (host)
    ///   hostdo &lt;what&gt;                         asks the host: nextround, killall, crawlall, exfilround, round:&lt;n&gt;
    ///   down / up / bleed                     you go down / get up (as a dev revive) / bleed out
    ///   mate [pitch]                          look at your nearest teammate
    ///   rounds                                logs each round and spent case shown in the gun in your hands
    ///   state                                 logs the round, your gun and its alternate ammo, and god mode
    /// zm_dev_&lt;nickname&gt;.txt instead is read only by that player's game (several test games on one install).
    /// Nothing happens without the file.
    /// </summary>
    internal static class ZombiesDevFile
    {
        private static float _next;

        public static void Tick()
        {
#if RELEASE
            // Release builds: the map editor (F8) and the dev hooks are not there at all
            return;
#endif
            if (Time.unscaledTime < _next)
                return;
            _next = Time.unscaledTime + 0.5f;
            // Several test games on one install share the config folder: each reads zm_dev_<nickname>.txt first,
            // then the shared zm_dev.txt (whichever game gets to that one first runs it)
            string nick = Singleton<GameWorld>.Instance?.MainPlayer?.Profile?.Nickname;
            string file = Path.Combine(BepInEx.Paths.ConfigPath, $"zm_dev_{nick}.txt");
            if (string.IsNullOrEmpty(nick) || !File.Exists(file))
                file = Path.Combine(BepInEx.Paths.ConfigPath, "zm_dev.txt");
            if (!File.Exists(file))
                return;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
                File.Delete(file);
            }
            catch
            {
                return; // still being written: next time
            }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                    continue;
                try
                {
                    Run(line);
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"[dev] {line}: {e.Message}");
                }
            }
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        /// <summary>
        /// goto &lt;type&gt; [what] [distance]: stands you in front of this match's first layout entry of that type
        /// (PackAPunch, PerkMachine widows, BoxSpot, Window, WallBuy m1911...), facing it. A negative distance stands
        /// you behind it (for an entry whose front is the other way). Default 1.6 m.
        /// </summary>
        private static void GoTo(Player me, string rest)
        {
            string[] a = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (me == null || a.Length == 0 || !Enum.TryParse(a[0], true, out MapEditor.Kind kind))
                throw new Exception("goto <type> [what] [distance]");
            string what = null;
            float dist = 1.6f;
            for (int i = 1; i < a.Length; i++)
            {
                if (float.TryParse(a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float d))
                    dist = d;
                else
                    what = a[i];
            }
            MapEditor.Entry e = ZombiesMatch.EntriesHere.FirstOrDefault(x => x.Type == kind
                && (what == null || (x.What ?? "").IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0));
            if (e == null)
                throw new Exception($"no {kind} {what} in this layout");
            Vector3 pos = MapEditor.Pos(e);
            Vector3 front = Quaternion.Euler(0f, e.Turn, 0f) * Vector3.forward;
            Vector3 at = pos + front * dist;
            if (Physics.Raycast(at + Vector3.up * 1.5f, Vector3.down, out RaycastHit ground, 5f, ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore))
                at = ground.point;
            me.Teleport(at + Vector3.up * 0.1f, false);
            Vector3 look = pos - at;
            me.MovementContext.Rotation = new Vector2(Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, 0f);
            ZombiesPlugin.Log.LogInfo($"[dev] at {kind} {e.What}: {pos} turn {e.Turn}, standing {at}");
        }

        // rounds: every round and spent case the gun in the hands shows, and whether each can be seen
        private static void DumpRounds(Player me)
        {
            if (!(me?.HandsController is Player.FirearmController fc) || fc.Firearms == null)
                throw new Exception("no gun in the hands");
            Firearms f = fc.Firearms;
            ZombiesPlugin.Log.LogInfo($"[dev] rounds: {fc.Item.LocalizedName()}, {f._patronInWeaponTransforms.Length} chamber spot(s), {f._shellPortsTransforms.Count} shell port(s), "
                + $"several chambers {f._multiBarrelWeapon}, in {fc.CurrentOperation?.GetType().Name}, at {f._weaponPrefab.transform.position}, you {me.Transform.position}");
            for (int i = 0; i < f._patronInWeaponTransforms.Length; i++)
                ZombiesPlugin.Log.LogInfo($"[dev]   chamber {i}: {f._patronInWeaponTransforms[i]?.name} active {f._patronInWeaponTransforms[i]?.gameObject.activeInHierarchy}"
                    + $" scale {f._patronInWeaponTransforms[i]?.lossyScale}: {Seen(i < f._ammoObjectInWeapon.Length ? f._ammoObjectInWeapon[i]?.gameObject : null)}");
            for (int i = 0; i < f._shellsInShellPort.Length; i++)
                ZombiesPlugin.Log.LogInfo($"[dev]   shell port {i}: {Seen(f._shellsInShellPort[i]?.gameObject)}");
        }

        // crowd: how close together the zombies within 8 m stand (each one's nearest other zombie, on the floor plane)
        private static void Crowd(Player me)
        {
            var at = Singleton<GameWorld>.Instance.AllAlivePlayersList
                .Where(z => ZombiesTeam.IsZombie(z) && z.HealthController?.IsAlive == true && Vector3.Distance(z.Transform.position, me.Transform.position) < 8f)
                .Select(z => new Vector2(z.Transform.position.x, z.Transform.position.z)).ToList();
            var near = at.Select((a, i) => at.Where((b, j) => j != i).Select(b => Vector2.Distance(a, b)).DefaultIfEmpty(99f).Min()).OrderBy(d => d).ToList();
            ZombiesPlugin.Log.LogInfo(near.Count < 2 ? $"[dev] crowd: {near.Count} near"
                : $"[dev] crowd: {near.Count} near, nearest other: least {near[0] * 100f:0} cm, middle {near[near.Count / 2] * 100f:0} cm, "
                  + $"under 15 cm {near.Count(d => d < 0.15f)}, under 30 cm {near.Count(d => d < 0.3f)}");
        }

        private static System.Collections.IEnumerator Pull(Player me, int times)
        {
            for (int i = 0; i < times; i++)
            {
                if (!(me?.HandsController is Player.FirearmController fc))
                    yield break;
                fc.SetTriggerPressed(true);
                yield return null;
                yield return null;
                fc.SetTriggerPressed(false);
                yield return new WaitForSeconds(0.15f);
            }
        }

        private static string Seen(GameObject go)
        {
            if (go == null)
                return "nothing";
            return $"{go.name} active {go.activeInHierarchy} layer {LayerMask.LayerToName(go.layer)} scale {go.transform.lossyScale}: "
                + string.Join("; ", go.GetComponentsInChildren<Renderer>(true).Select(r =>
                    $"{r.name} active {r.gameObject.activeInHierarchy} on {r.enabled} off {r.forceRenderingOff} layer {LayerMask.LayerToName(r.gameObject.layer)} "
                    + $"size {r.bounds.size.magnitude * 100f:0} cm mat {r.sharedMaterial?.shader?.name ?? "none"}"));
        }

        private static void Run(string line)
        {
            string[] p = line.Split(new[] { ' ' }, 2);
            string cmd = p[0].ToLowerInvariant(), rest = p.Length > 1 ? p[1].Trim() : "";
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            switch (cmd)
            {
                case "give":
                    // By its id, or a gun another mod registered by part of its name ("mark ii", "wunderwaffe")
                    BoxGuns.Gun g = BoxGuns.FindGun(rest)
                        ?? ZombiesApi.Registered.FirstOrDefault(x => x.Name != null && x.Name.IndexOf(rest, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (g == null || me == null)
                        throw new Exception("no such gun or no player");
                    ZombiesPlugin.Instance.StartCoroutine(BoxGive.Give(g, me));
                    break;
                case "weather":
                    float[] w = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
                    MapWeather.Hold(new MapWeather.Settings { Clouds = w[0], Rain = w[1], Fog = w[2], Wind = w[3] });
                    break;
                case "points":
                    ZombiesMatch.AddPoints(int.Parse(rest, CultureInfo.InvariantCulture));
                    break;
                case "cfg":
                    string[] c = rest.Split('|');
                    ConfigFile config = ZombiesPlugin.Instance.Config;
                    var def = config.Keys.FirstOrDefault(k => k.Section == c[0] && k.Key == c[1]);
                    if (def == null)
                        throw new Exception("no such setting");
                    ConfigEntryBase entry = config[def];
                    entry.BoxedValue = TomlTypeConverter.ConvertToValue(c[2], entry.SettingType);
                    break;
                case "tp":
                    float[] t = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
                    if (me == null || t.Length < 3)
                        throw new Exception("tp x y z [yaw]");
                    me.Teleport(new Vector3(t[0], t[1], t[2]), false);
                    if (t.Length > 3)
                        me.MovementContext.Rotation = new Vector2(t[3], 0f);
                    break;
                case "look":
                    float[] l = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
                    if (me == null || l.Length < 1)
                        throw new Exception("look yaw [pitch]");
                    me.MovementContext.Rotation = new Vector2(l[0], l.Length > 1 ? l[1] : 0f);
                    break;
                case "goto":
                    GoTo(me, rest);
                    break;
                case "keys":
                    ZombiesPlugin.Log.LogInfo($"[dev] keys: {ZombiesControls.Diag()}; {ZombiesQuickGrenade.Diag(me)}");
                    break;
                case "grenade":
                    // As a tap of the lethal key (no key held: EFT's quick throw)
                    ZombiesQuickGrenade.Press(me, lethal: rest != "tactical");
                    break;
                case "god":
                    ZombiesDebug.NoSlaps.Value = rest == "on";
                    break;
                case "power":
                    ZombiesMatch.PowerOn();
                    break;
                case "perk":
                    // Quick Revive isn't in ZombiesPerks' own list
                    if (rest == "revive")
                    {
                        ZombiesDowned.GiveQuickRevive();
                        break;
                    }
                    if (ZombiesPerks.Find(rest) == null)
                        throw new Exception("no such perk");
                    ZombiesPerks.Give(rest);
                    break;
                case "round":
                    ZombiesNet.HostDo("round:" + int.Parse(rest, CultureInfo.InvariantCulture));
                    break;
                case "killall":
                    ZombiesNet.HostDo("killall");
                    break;
                case "pap":
                    ZombiesCheats.PaPHands(me);
                    break;
                case "alt":
                    if (!(me?.HandsController?.Item is EFT.InventoryLogic.Weapon held))
                        throw new Exception("no gun in the hands");
                    if (rest == "off")
                        ZombiesAltAmmo.Unload(held);
                    else
                        ZombiesAltAmmo.Put(held, (ZombiesAltAmmo.Kind)Enum.Parse(typeof(ZombiesAltAmmo.Kind), rest, true));
                    break;
                case "slash":
                    if (!ZombiesSwipe.TrySwipe(me))
                        throw new Exception("no swipe now");
                    break;
                case "fire":
                    // One pull of the trigger (or that many), with no mouse: no need for the game to be in front
                    ZombiesPlugin.Instance.StartCoroutine(Pull(me, rest.Length > 0 ? int.Parse(rest, CultureInfo.InvariantCulture) : 1));
                    break;
                case "usepap":
                    ZombiesPaP machine = UnityEngine.Object.FindObjectsOfType<ZombiesPaP>()
                        .OrderBy(x => Vector3.Distance(x.transform.position, me.Transform.position)).FirstOrDefault();
                    ZombiesPlugin.Log.LogInfo($"[dev] Pack-a-Punch: {(machine != null ? machine.DevUse() : "none here")}");
                    break;
                case "usewall":
                    string wall = UnityEngine.Object.FindObjectsOfType<WallBuy>().Select(x => x.DevUse(rest)).FirstOrDefault(x => x != null);
                    ZombiesPlugin.Log.LogInfo($"[dev] wall: {wall ?? "no such gun on a wall: " + rest}");
                    break;
                case "ammo":
                    // "ammo" says what the gun has, "ammo <mag> <reserve>" sets it
                    if (!(me?.HandsController?.Item is EFT.InventoryLogic.Weapon counted))
                        throw new Exception("no gun in the hands");
                    int[] a = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    if (a.Length == 2)
                        ZombiesAmmo.DevSet(me, counted, a[0], a[1]);
                    ZombiesPlugin.Log.LogInfo($"[dev] ammo: {counted.LocalizedName()}: {ZombiesAmmo.DevCount(me, counted)}");
                    break;
                case "crowd":
                    Crowd(me);
                    break;
                case "altchance":
                    ZombiesAltAmmo.Chance = F(rest);
                    break;
                case "aim":
                    // At the nearest zombie's chest (its head with "aim head", the Turned one with "aim turned")
                    Player near = rest == "turned" ? ZombiesAltAmmo.TurnedNow : Singleton<GameWorld>.Instance.AllAlivePlayersList
                        .Where(z => ZombiesTeam.IsZombie(z) && !ZombiesAltAmmo.Immune(z) && z.HealthController?.IsAlive == true
                                    && !Physics.Linecast(me.CameraPosition.position, z.Transform.position + Vector3.up * 1.2f, LayersMaskController.HighPolyWithTerrainMask))
                        .OrderBy(z => Vector3.Distance(z.Transform.position, me.Transform.position)).FirstOrDefault();
                    if (near == null)
                        throw new Exception("no zombie in sight");
                    Vector3 to = near.Transform.position + Vector3.up * (rest == "head" ? 1.6f : 1.2f) - me.CameraPosition.position;
                    me.MovementContext.Rotation = new Vector2(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg,
                        -Mathf.Atan2(to.y, new Vector2(to.x, to.z).magnitude) * Mathf.Rad2Deg);
                    break;
                case "probe":
                    ZombiesMotionProbe.Set(rest == "on");
                    break;
                case "tune":
                    string[] tune = rest.Split(' ');
                    bool ours = tune.Length > 1 && tune[1] == "on";
                    switch (tune[0])
                    {
                        case "corner": ZombiesMover.SkipStart = ours; break;
                        case "space": ZombiesMover.SpaceOnce = ours; break;
                        case "reach": ZombiesMover.StopInReach = ours; break;
                        case "lock": ZombiesMover.LockOn = ours; break;
                        case "rise": ZombiesMover.EarlyOut = ours; break;
                        default: throw new Exception("tune corner|space|reach|lock|rise on|off");
                    }
                    break;
                case "hostdo":
                    ZombiesNet.HostDo(rest);
                    break;
                case "down":
                    ZombiesDowned.GoDown(me);
                    break;
                case "up":
                    ZombiesDowned.Revive(me, "dev");
                    break;
                case "bleed":
                    ZombiesDowned.BleedOut(me);
                    break;
                case "mate":
                    Player mate = ZombiesTeam.List().Where(m => m != null && !m.IsYourPlayer)
                        .OrderBy(m => Vector3.Distance(m.Transform.position, me.Transform.position)).FirstOrDefault();
                    if (mate == null)
                        throw new Exception("no teammate");
                    Vector3 there = mate.Transform.position + Vector3.up * 1.1f - me.CameraPosition.position;
                    me.MovementContext.Rotation = new Vector2(Mathf.Atan2(there.x, there.z) * Mathf.Rad2Deg,
                        rest.Length > 0 ? F(rest) : -Mathf.Atan2(there.y, new Vector2(there.x, there.z).magnitude) * Mathf.Rad2Deg);
                    break;
                case "rounds":
                    DumpRounds(me);
                    break;
                case "state":
                    EFT.InventoryLogic.Item inHands = me?.HandsController?.Item;
                    ZombiesPlugin.Log.LogInfo($"[dev] state: round {ZombiesRounds.Round}, {ZombiesRounds.Left} left, at {me?.Transform.position}, holding {inHands?.LocalizedName()}, "
                        + $"Sally {ZombiesPaP.IsSally(inHands)}, exfil {ZombiesExfil.Now}, alternate ammo {ZombiesAltAmmo.Of(inHands)}, unlocked {ZombiesAltAmmo.Unlocked}, god {ZombiesDebug.NoSlaps?.Value}, {ZombiesDowned.Mine}");
                    break;
                default:
                    throw new Exception("unknown command");
            }
            ZombiesPlugin.Log.LogInfo($"[dev] {line}");
        }
    }
}
