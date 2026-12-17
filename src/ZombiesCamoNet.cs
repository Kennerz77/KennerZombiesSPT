using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Mastery and prestige camos on the guns in a zombies match (user, 2026-11-26: "camos not applying in match that i
    /// chose ... what they choose is what other players should see as well"). Pack-a-Punch's painter asks us for every gun
    /// model it paints (PaPApi.SetCamoProvider): the gun's owner's camo for that gun, and whether it stays on once
    /// Pack-a-Punched. Our own picks come from the server (the Lab's state); each player's game tells the others theirs
    /// (channel "zm_camo", now and then, so late joiners get them too). Zombies matches only: normal raids stay plain.
    /// </summary>
    internal static class ZombiesCamoNet
    {
        private const string Channel = "zm_camo";

        private class Picks
        {
            [JsonProperty("c")] public Dictionary<string, string> Camos = new Dictionary<string, string>();
            [JsonProperty("k")] public List<string> Keep = new List<string>();
        }

        private static readonly Dictionary<string, Picks> Others = new Dictionary<string, Picks>();
        private static MethodInfo _repaint;
        private static string _toldJson;
        private static readonly HashSet<string> Said = new HashSet<string>();
        private static float _nextTell;

        public static void Start()
        {
            Type api = AccessTools.TypeByName("PaPHideoutModule.PaPApi");
            MethodInfo set = api?.GetMethod("SetCamoProvider", BindingFlags.Public | BindingFlags.Static);
            _repaint = api?.GetMethod("Repaint", BindingFlags.Public | BindingFlags.Static);
            if (set == null)
            {
                ZombiesPlugin.Log.LogInfo("Camos in matches: Pack-a-Punch's painter has no camo hook (PaP mod missing or older): guns stay plain");
                return;
            }
            set.Invoke(null, new object[] { (Func<Item, object[]>)Provide });
            // Prism's rainbow shots (user, 2026-11-28: "rainbow or colour changing with bullet rainbow affects and tracers"):
            // every bullet of a gun wearing it, ours or a teammate's (an older Pack-a-Punch has no hook: no rainbow)
            api.GetMethod("SetRainbowShots", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new object[] { (Func<Item, bool>)Rainbow });
            // The coloured camos' own shots (user, 2026-11-28: "the master camos the different colour dr ks ones should have
            // the same colour tracers muzzle flash etc same with dr ks prototype, the red and gold ones"): tracers, muzzle
            // flash and hits in the camo's colour
            api.GetMethod("SetShotColors", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new object[] { (Func<Item, Color?>)ShotColor });
            // How much of these guns a camo covers (user, 2026-11-27): the SV-98, Mosin and M1A whole (their stocks are the
            // gun's body; the SV-98's scope and every mag stay as they are), the MP-43-1C and KS-23M their metal only
            MethodInfo coverage = api.GetMethod("SetCamoCoverage", BindingFlags.Public | BindingFlags.Static);
            if (coverage != null)
                foreach (var (tpl, mode) in new[]
                         {
                             ("55801eed4bdc2d89578b4588", 1), ("5ae08f0a5acfc408fb1398a1", 1), ("5bfd297f0db834001a669119", 1), ("5aafa857e5b5b00018480968", 1),
                             ("5580223e4bdc2d1c128b457f", 2), ("5e848cc2988a8701445df1e8", 2),
                         })
                    coverage.Invoke(null, new object[] { tpl, mode });
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                if (string.IsNullOrEmpty(from) || data == null)
                    return;
                try
                {
                    Picks p = JsonConvert.DeserializeObject<Picks>(Encoding.UTF8.GetString(data));
                    if (p == null)
                        return;
                    string before = Others.TryGetValue(from, out Picks old) ? JsonConvert.SerializeObject(old) : null;
                    Others[from] = p;
                    if (before != JsonConvert.SerializeObject(p))
                        Repaint();
                }
                catch (Exception e)
                {
                    ZombiesPlugin.Log.LogWarning($"Camos in matches: {from}'s picks not read ({e.Message})");
                }
            });
            ZombiesPlugin.Instance.StartCoroutine(Announce());
            ZombiesPlugin.Log.LogInfo("Camos in matches: Pack-a-Punch's painter asks us for players' camos");
        }

        private static void Repaint()
        {
            try
            {
                _repaint?.Invoke(null, null);
            }
            catch
            {
                // The next model built gets it anyway
            }
        }

        // The gun's owner's camo, as Pack-a-Punch's painter wants it
        private static object[] Provide(Item gun)
        {
            ZombiesMastery.Camo camo = Worn(gun, out bool keep, out string said);
            if (said != null && Said.Add(said))
                ZombiesPlugin.Log.LogInfo($"Camos in matches: {said.Split('|')[0]}'s {said.Split('|')[1]}: {camo?.Name ?? "no camo"}{(ZombiesMastery.Known ? "" : " (my picks not known yet)")}");
            return camo == null ? null : ZombiesMastery.Descriptor(camo, keep);
        }

        public const string PrismId = "ch_prism";

        // The camos whose shots take their colour (Prism goes round the rainbow instead: Rainbow)
        private static readonly Dictionary<string, Color> ShotColors = new Dictionary<string, Color>
        {
            ["prestige_5"] = new Color(0.85f, 0.2f, 1f),        // Dr. K's Prototype: purple-pink
            ["prestige_4"] = new Color(1f, 0.08f, 0.06f),       // Ruby
            ["prestige_3"] = new Color(1f, 0.7f, 0.12f),        // Ember (gold)
            ["ch_proto_pistol"] = new Color(1f, 0.75f, 0.1f),   // Prototype Gold
            ["ch_proto_smg"] = new Color(0.15f, 1f, 0.2f),      // Green
            ["ch_proto_ar"] = new Color(0.15f, 0.4f, 1f),       // Blue
            ["ch_proto_shotgun"] = new Color(1f, 0.38f, 0.05f), // Orange
            ["ch_proto_lmg"] = new Color(0.1f, 0.95f, 1f),      // Cyan
            ["ch_proto_sniper"] = new Color(0.85f, 0.9f, 1f),   // Silver
            ["ch_proto_launcher"] = new Color(1f, 0.1f, 0.35f), // Crimson
        };

        private static readonly Dictionary<string, (Color? color, float until)> ShotColorSeen = new Dictionary<string, (Color?, float)>();

        // A gun's camo's shot colour, looked up at most every half second (asked for every bullet)
        private static Color? ShotColor(Item gun)
        {
            if (!ZombiesMatch.Active || gun == null)
                return null;
            string id = gun.Id;
            if (ShotColorSeen.TryGetValue(id, out var seen) && Time.time < seen.until)
                return seen.color;
            if (ShotColorSeen.Count > 256)
                ShotColorSeen.Clear();
            string camo = ShotCamo(gun)?.Id;
            Color? c = camo != null && ShotColors.TryGetValue(camo, out Color found) ? found : (Color?)null;
            ShotColorSeen[id] = (c, Time.time + 0.5f);
            return c;
        }

        // A gun's Prism, looked up at most every half second (asked for every bullet)
        private static readonly Dictionary<string, (bool on, float until)> RainbowSeen = new Dictionary<string, (bool, float)>();

        private static bool Rainbow(Item gun)
        {
            if (!ZombiesMatch.Active || gun == null)
                return false;
            string id = gun.Id;
            if (RainbowSeen.TryGetValue(id, out var seen) && Time.time < seen.until)
                return seen.on;
            if (RainbowSeen.Count > 256)
                RainbowSeen.Clear();
            bool on = ShotCamo(gun)?.Id == PrismId;
            RainbowSeen[id] = (on, Time.time + 0.5f);
            return on;
        }

        // The camo the gun's owner has on it (their Pack-a-Punch pick once it's upgraded); said: "owner|key" for the log
        private static ZombiesMastery.Camo Worn(Item gun, out bool keep, out string said) => Worn(gun, out keep, out said, out _);

        // The camo whose shots the gun fires (user, 2026-12-07: a weapon skin's coloured tracer and muzzle flash only until
        // the gun is Pack-a-Punched; Pack-a-Punched with no Pack-a-Punch camo picked, Pack-a-Punch's own tracer and flash)
        private static ZombiesMastery.Camo ShotCamo(Item gun)
        {
            ZombiesMastery.Camo camo = Worn(gun, out _, out _, out bool skinOnPap);
            return skinOnPap ? null : camo;
        }

        // skinOnPap: the gun is Pack-a-Punched but wears its owner's plain pick (no Pack-a-Punch camo picked)
        private static ZombiesMastery.Camo Worn(Item gun, out bool keep, out string said, out bool skinOnPap)
        {
            keep = false;
            said = null;
            skinOnPap = false;
            if (!ZombiesMatch.Active || gun == null || ZombiesMastery.IsWonder(gun.TemplateId.ToString()))
                return null;
            // In a Pack-a-Punch machine the gun is out of its owner's inventory: the machine says whose it is
            string owner = ZombiesPaP.OwnerInMachine(gun) ?? gun.Owner?.ID;
            // The mastery key (the M16 apart from the M4A1)
            string tpl = ZombiesMastery.KeyOf(gun);
            EFT.Player mePlayer = Comfort.Common.Singleton<EFT.GameWorld>.Instance?.MainPlayer;
            string me = mePlayer?.ProfileId;
            string camoId;
            // Ours: by the owner's id, or the owner being our own inventory (its id isn't always the profile's)
            bool mine = owner != null && owner == me || mePlayer?.InventoryController != null && ReferenceEquals(gun.Owner, mePlayer.InventoryController);
            // Pack-a-Punched: its own Pack-a-Punch camo when the owner picked one (user, 2026-11-28), worn over the upgrade
            string papId = null;
            if (mine)
            {
                camoId = ZombiesMastery.PickedCamo(tpl)?.Id;
                keep = ZombiesAttachments.KeepsCamo(tpl);
                papId = ZombiesMastery.PapCamo(tpl)?.Id;
            }
            else if (owner != null && Others.TryGetValue(owner, out Picks p))
            {
                p.Camos.TryGetValue(tpl, out camoId);
                keep = p.Keep.Contains(tpl);
                p.Camos.TryGetValue(tpl + ZombiesMastery.PapSuffix, out papId);
            }
            else
                return null;
            if (!string.IsNullOrEmpty(papId) && ZombiesMastery.CamoById(papId) != null && ZombiesPaP.Infused(gun))
            {
                camoId = papId;
                keep = true;
            }
            else if (camoId != null && ZombiesPaP.Infused(gun))
                skinOnPap = true;
            said = $"{(mine ? "my" : owner)}|{tpl}|{camoId}";
            return ZombiesMastery.CamoById(camoId);
        }

        // Ours to the others when it changes, and every 15 s for anyone who joined late
        private static IEnumerator Announce()
        {
            var wait = new WaitForSeconds(1f);
            bool asked = false, painted = false;
            while (true)
            {
                yield return wait;
                if (!ZombiesMatch.Active)
                {
                    _toldJson = null;
                    asked = painted = false;
                    Others.Clear();
                    continue;
                }
                // Our picks known (the Lab's state may not have been asked this session)
                if (!ZombiesMastery.Known && !asked)
                {
                    asked = true;
                    ZombiesLab.Ask("state");
                }
                if (ZombiesMastery.Known && !painted)
                {
                    painted = true;
                    Repaint();
                }
                if (!ZombiesNet.Online || !ZombiesMastery.Known)
                    continue;
                var mine = new Picks { Camos = ZombiesMastery.Picked.ToDictionary(p => p.Key, p => p.Value), Keep = ZombiesAttachments.KeptCamo.ToList() };
                string json = JsonConvert.SerializeObject(mine);
                if (json == _toldJson && Time.time < _nextTell)
                    continue;
                _toldJson = json;
                _nextTell = Time.time + 15f;
                ZombiesNet.SendMod(Channel, Encoding.UTF8.GetBytes(json));
            }
        }
    }
}
