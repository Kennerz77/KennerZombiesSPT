using System.Collections;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Hands a mystery box gun to the player in a raid (EFT won't hand items over in the hideout): the gun as logged,
    /// with a full mag of its own standard round. It's given empty with the mag in the rig or pockets, and once it's in
    /// the hands EFT's own reload loads it, so the character puts the mag in and racks it, like a fresh gun in the original.
    /// The original's two guns: the two rifle slots are the zombies mode's two gun slots and take any gun (two rifles, a rifle and
    /// a pistol, two pistols). A third takes the place of the gun in the hands, as in the original (not in the hands: the first).
    /// The holster is only for the last stand's own M1911 (<paramref name="lastStand"/>).
    /// For now this works in any raid (testing); the zombies mode will keep it to zombies matches only.
    /// </summary>
    internal static class BoxGive
    {
        /// <summary>A gun's models (its parts and mag) loaded ahead of time, e.g. the starting M1911 as the map is
        /// built, so giving it later is instant.</summary>
        public static IEnumerator Preload(BoxGuns.Gun gun)
        {
            if (gun == null)
                yield break;
            JObject magPart = null;
            Item item = null;
            try
            {
                item = gun.PresetTemplate != null ? BoxGuns.BuildItem(gun) : BoxGuns.BuildItem(ZombiesAttachments.Apply(gun.Id, gun.Base), out magPart);
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Preloading the {gun.Name} failed: {e.Message}");
            }
            if (!(item is Weapon weapon))
                yield break;
            float started = Time.realtimeSinceStartup;
            yield return ZombiesItems.LoadModels(weapon, MakeMagazine(weapon, magPart));
            ZombiesPlugin.Log.LogInfo($"Preloaded the {gun.Name}'s models ({Time.realtimeSinceStartup - started:0.0} s)");
        }

        // One give at a time: a second one (two debug gives, a box gun and a wall buy together) waits for the first's
        // draw to finish. Two at once kept refusing each other's draw ("skipped _completed") and left the hands
        // stuck (user, 2026-11-09)
        private static bool _giving;

        /// <param name="rack">Racked as it's pulled (ZombiesCock): a gun bought or won; not the match's starting kit</param>
        public static IEnumerator Give(BoxGuns.Gun gun, Player player, bool lastStand = false, bool rack = true)
        {
            float waitUntil = Time.time + 20f;
            while (_giving && Time.time < waitUntil)
                yield return null;
            _giving = true;
            try
            {
                yield return GiveOne(gun, player, lastStand, rack);
            }
            finally
            {
                _giving = false;
            }
        }

        private static IEnumerator GiveOne(BoxGuns.Gun gun, Player player, bool lastStand, bool rack)
        {
            // The Cymbal Monkey: three into the rig, no gun swapped out
            if (gun?.Id == BoxGuns.MonkeyId)
            {
                yield return ZombiesMonkey.Give(player);
                yield break;
            }
            InventoryController inventory = player?.InventoryController;
            if (inventory == null)
            {
                ZombiesPlugin.Log.LogWarning($"Mystery box: no inventory to give the {gun.Name} to");
                yield break;
            }
            // Never under a running reload: it's skipped to its end first (ZombiesHands)
            yield return ZombiesHands.Settle(player, $"the {gun.Name}");

            JObject magPart = null;
            // The player's own attachments on it (ZombiesAttachments)
            Item item = gun.PresetTemplate != null ? BoxGuns.BuildItem(gun) : BoxGuns.BuildItem(ZombiesAttachments.Apply(gun.Id, gun.Base), out magPart);
            if (!(item is Weapon weapon))
            {
                ZombiesPlugin.Notify($"Couldn't make the {gun.Name}.", true);
                yield break;
            }
            ZombiesGunTable.Remember(weapon, gun);
            // Another mod's gun comes as its preset, mag fitted: filled where it is (no rack on the draw)
            if (gun.PresetTemplate != null)
                Fill(weapon, weapon.GetCurrentMagazine());
            Magazine mag = gun.PresetTemplate != null ? null : MakeMagazine(weapon, magPart);
            // No mag to load through EFT's reload (a double-barrel, a pump's tube, a fitted preset mag): it comes ready,
            // tube/mag full and a round in every chamber, as a new gun in the original does
            if (mag == null)
                ZombiesAmmo.Ready(weapon);

            // Room for it: a free weapon slot, or the gun in the hands goes
            // Its models (and its mag's and rounds') loaded first, or EFT's reload can't show the rounds
            // The round's own model only for guns loaded with loose rounds (the M32's cylinder, a pump's tube): EFT's
            // reload shows the round. For the rest it only slowed the load (the starting M1911 took 15-48 s)
            Item sampleRound = string.IsNullOrEmpty(weapon.Template.defAmmo) || !ZombiesAmmo.IsLoose(weapon) ? null
                : Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), weapon.Template.defAmmo, null);
            yield return ZombiesItems.LoadModels(weapon, mag, sampleRound);
            Slot slot = lastStand ? inventory.Inventory.Equipment.GetSlot(EquipmentSlot.Holster) : null;
            if (slot != null && slot.ContainedItem != null)
                slot = null;
            if (!lastStand)
            {
                // Mule Kick: the holster is a third gun slot
                Slot[] slots = GunSlots.Concat(ZombiesPerks.Has("mule") ? new[] { EquipmentSlot.Holster } : new EquipmentSlot[0])
                    .Select(s => inventory.Inventory.Equipment.GetSlot(s)).ToArray();
                slot = slots.FirstOrDefault(s => s.ContainedItem == null);
                if (slot == null)
                {
                    Item inHands = player.HandsController?.Item;
                    slot = slots.FirstOrDefault(s => s.ContainedItem == inHands) ?? slots[0];
                    Item old = slot.ContainedItem;
                    ZombiesPlugin.Log.LogInfo($"Mystery box: {old.LocalizedName()} disappears for the {gun.Name}");
                    // The old gun out of the hands first (EFT won't take away the gun being held)
                    // Never out of its slot while still in the hands (ZombiesHands.PutAway waits for the hands to be
                    // really empty, and puts away past EFT's queue if they never answer)
                    if (player.HandsController?.Item == old)
                    {
                        yield return ZombiesHands.Settle(player, $"the {old.LocalizedName()} going");
                        var away = new ZombiesHands.Outcome();
                        yield return ZombiesHands.PutAway(player, $"the {old.LocalizedName()} going for the {gun.Name}", away);
                    }
                    var removed = ItemManipulator.Remove(old, inventory, false, true);
                    if (removed.Succeeded)
                        ZombiesItems.Removed(inventory, removed, old);
                    else
                        ZombiesPlugin.Log.LogWarning($"Mystery box: EFT won't remove the {old.LocalizedName()}: {removed.Error}");
                    // On as soon as the slot is empty (it usually is at once), at most 0.3 s: a flat 0.3 s wait was part of
                    // the empty hands between the old gun and the new one (seen 2026-12-02: ~1.3 s of nothing in hand)
                    float emptyBy = Time.realtimeSinceStartup + 0.3f;
                    while (slot.ContainedItem != null && Time.realtimeSinceStartup < emptyBy)
                        yield return null;
                    // Still there: taken out straight (and gone from the teammates' games too)
                    if (slot.ContainedItem != null)
                    {
                        ZombiesNet.ItemRemoved(slot.ContainedItem);
                        var forced = slot.RemoveItemWithoutRestrictions();
                        slot.ApplyContainedItem(); // the body's model of the slot follows
                        ZombiesPlugin.Log.LogInfo($"Mystery box: {old.LocalizedName()} taken out straight ({(forced.Failed ? "failed: " + forced.Error : "done")})");
                    }
                    if (slot.ContainedItem != null)
                    {
                        ZombiesPlugin.Log.LogWarning($"Mystery box: {slot.ID} still holds the {slot.ContainedItem.LocalizedName()}, the {gun.Name} can't go in");
                        slot = null;
                    }
                }
            }
            if (slot == null)
            {
                ZombiesPlugin.Log.LogWarning($"Mystery box: no room for the {gun.Name}");
                ZombiesPlugin.Notify($"No room for the {gun.Name}.", true);
                yield break;
            }

            // The full mag straight in and a round chambered. A gun bought or won is then handed over with its chamber
            // empty so EFT's draw racks it as it's pulled (ZombiesCock, F12 "Box guns are cocked as they come out"). A faked
            // misfire's clear used to rack it once the gun was idle: slow, and it could stall the hands or lose a round
            // Not the last stand's pistol: only a gun bought or won (user, 2026-12-02: the wall, the box, Pack-a-Punch)
            bool cock = RackOnDraw && rack && !lastStand && !ZombiesAmmo.IsWonderWeapon(weapon);
            if (mag != null)
            {
                weapon.GetMagazineSlot()?.AddWithoutRestrictions(mag);
                ZombiesReload.Chamber(weapon, mag);
            }

            if (!ZombiesItems.AddToSlot(inventory, weapon, slot, out string addError))
            {
                ZombiesPlugin.Log.LogWarning($"Mystery box: couldn't put the {gun.Name} in {slot.ID}: {addError}");
                ZombiesPlugin.Notify($"Couldn't give the {gun.Name}.", true);
                yield break;
            }
            // Mag full again after the chambered round, and the full reserve behind it
            ZombiesAmmo.TopUpMag(weapon);
            ZombiesAmmo.FillGun(weapon);
            // Mule Kick's Lucky Pull: a full extra reserve on top
            if (!lastStand && ZombiesPerkTree.LuckyPull && !ZombiesAmmo.IsWonderWeapon(weapon))
                ZombiesAmmo.TrickleReserve(weapon, 1f, true);
            ZombiesPlugin.Log.LogInfo($"Mystery box: {gun.Name} put in {slot.ID}, loaded: {ZombiesTrace.GunText(weapon)}");
            yield return null;

            // Into the hands (EFT's draw); nothing to reload. A draw that fails (its model not loaded yet) is tried
            // again after loading the models once more, so the hands never stay empty
            bool drawnOk = false;
            // A Fika headless host checks the draw against its copy of us: give our item add a moment to land there
            // first, and more tries, further apart (a refused draw leaves the inventory busy on the host a while)
            bool headlessClient = ZombiesNet.HeadlessMatch && !ZombiesNet.IsHost;
            int tries = headlessClient ? 6 : 3;
            // Its chamber emptied into the mag: EFT's draw racks one in as it's pulled
            if (cock)
                ZombiesCock.Ready(player, weapon, true);
            // Drawn as soon as the headless says it has the gun (its ItemHere), at most 3 s
            yield return ZombiesNet.UntilHostHas(weapon, gun.Name);
            for (int attempt = 1; attempt <= tries && !drawnOk; attempt++)
            {
                bool done = false, failed = false;
                ZombiesAmmo.BootUpIfRaygun(weapon);
                player.SetInHands(weapon, result =>
                {
                    done = true;
                    failed = result.Failed;
                    if (result.Failed)
                        ZombiesPlugin.Log.LogWarning($"Mystery box: drawing the {gun.Name} failed (try {attempt}): {result.Error}");
                });
                float until = Time.time + 5f;
                while (!done && Time.time < until)
                    yield return null;
                drawnOk = player.HandsController?.Item == weapon && !failed;
                if (!drawnOk && attempt < tries)
                {
                    ZombiesPlugin.Log.LogWarning($"Mystery box: the {gun.Name} isn't in the hands (try {attempt}): loading its models again");
                    yield return ZombiesItems.LoadModels(weapon, weapon.GetCurrentMagazine(), sampleRound);
                    yield return new WaitForSeconds(headlessClient ? 3f : 0.5f);
                }
            }
            ZombiesPlugin.Log.LogInfo($"Mystery box: gave {gun.Name} ({(drawnOk ? "in the hands" : $"NOT in the hands after {tries} tries")}): {ZombiesTrace.GunText(weapon)}");
        }

        private static readonly EquipmentSlot[] GunSlots = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon };

        /// <summary>The gun's logged magazine (or none), filled with its standard round (the weapon's default ammo).</summary>
        /// <summary>F12 "Box guns are cocked as they come out" (on): EFT's own rack as a gun is pulled (ZombiesCock).</summary>
        public static bool RackOnDraw => _rack?.Value ?? true;
        private static BepInEx.Configuration.ConfigEntry<bool> _rack;

        public static void Bind(BepInEx.Configuration.ConfigFile config, string section)
        {
            _rack = config.Bind(section, "Box guns are cocked as they come out", true,
                "A gun from the box, a wall or Pack-a-Punch is racked as it's pulled (the gun's own rack: a pump, a bolt, a charging handle). It's fully loaded either way.");
        }

        internal static Magazine MakeMagazine(Weapon weapon, JObject magPart)
        {
            if (magPart == null)
                return null;
            ItemFactory factory = Singleton<ItemFactory>.Instance;
            if (!(factory.CreateItem(MongoID.Generate(), (string)magPart["tpl"], null) is Magazine mag))
                return null;
            Fill(weapon, mag);
            return mag;
        }

        /// <summary>Fills an empty magazine with the weapon's standard round (its template's default ammo).</summary>
        private static void Fill(Weapon weapon, Magazine mag)
        {
            if (mag == null || mag.Count > 0)
                return;
            string ammoTpl = weapon.Template.defAmmo;
            if (mag is CylinderMagazine)
            {
                ZombiesAmmo.FillMag(weapon, mag);
                return;
            }
            if (!string.IsNullOrEmpty(ammoTpl) && Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), ammoTpl, null) is Ammo round)
            {
                round.StackObjectsCount = mag.MaxCount;
                var result = mag.Cartridges.Add(round, false);
                if (result.Failed)
                    ZombiesPlugin.Log.LogWarning($"Mystery box: couldn't fill the {mag.LocalizedName()}: {result.Error}");
            }
        }
    }
}
