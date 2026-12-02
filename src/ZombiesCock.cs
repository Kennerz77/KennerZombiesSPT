using System.Collections;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A gun bought off a wall, taken from the box or out of Pack-a-Punch is racked as it's pulled, by EFT's own draw: a
    /// gun drawn with rounds in its mag and none in the chamber plays its pull-and-rack draw (the charging handle, the
    /// pump, the bolt, the slide) and chambers a round from the mag itself (user, 2026-12-02: "the lmgs like the m60 has an
    /// anim on pick up that goes straight into a racking anim which is what we want on other stuff"). So such a gun is
    /// handed over with its chamber empty and that round in its mag, and once drawn its count is put right (a full gun
    /// topped up; a re-pack given back anything short). Nothing else runs: a rack of our own (EFT's "unload chamber")
    /// played only after the draw, and Fika sent it to the teammates' copies of your hands, which couldn't run it.
    /// A gun swapped to later is drawn loaded, as before: no rack. Not wonder weapons or revolvers.
    /// </summary>
    internal static class ZombiesCock
    {
        /// <summary>Whether this gun can be racked by its draw (a chamber to fill and a box mag; not a wonder weapon or a revolver).</summary>
        public static bool Can(Weapon gun) =>
            gun != null && BoxGive.RackOnDraw && gun.Chambers.Length > 0 && !(gun is Revolver) && !ZombiesAmmo.IsWonderWeapon(gun)
            && !(gun.GetCurrentMagazine() is CylinderMagazine);

        private static int Rounds(Weapon gun) => (gun.GetCurrentMagazine()?.Count ?? 0) + gun.ChamberAmmoCount;

        /// <summary>
        /// Before the draw: the chambered round back into the mag, so the draw racks one in. Then, once drawn, the gun
        /// topped up (<paramref name="full"/>) or given back what it's short of its count now. False: it won't rack.
        /// </summary>
        public static bool Ready(Player player, Weapon gun, bool full)
        {
            if (!Can(gun) || gun.GetCurrentMagazine() == null)
                return false;
            int before = Rounds(gun);
            // Its counter stays at what it holds now (or full) until it's racked and put right
            ZombiesAmmo.HoldShown(gun, before);
            if (gun.Chambers[0].ContainedItem != null)
            {
                gun.Chambers[0].RemoveItemWithoutRestrictions();
                ZombiesAmmo.AddToMag(gun, 1);
            }
            if (gun.Chambers[0].ContainedItem != null || gun.GetCurrentMagazine().Count == 0)
            {
                ZombiesAmmo.ReleaseShown(gun);
                return false;
            }
            if (ZombiesPlugin.Instance != null)
                ZombiesPlugin.Instance.StartCoroutine(AfterDraw(player, gun, full, before));
            return true;
        }

        // A pump's tube is full without its chamber (the chambered shell had no room in it), and our counts take the
        // chambered round out of a box mag: put right once it's drawn
        private static IEnumerator AfterDraw(Player player, Weapon gun, bool full, int before)
        {
            float until = Time.time + 8f, started = Time.time;
            while (Time.time < until && !(player?.HandsController is Player.FirearmController f && f.Item == gun
                                          && f.CurrentOperation is Player.FirearmController.Idling))
                yield return null;
            if (full)
                ZombiesAmmo.TopUpMag(gun);
            else if (Rounds(gun) < before)
                ZombiesAmmo.AddToMag(gun, before - Rounds(gun));
            ZombiesAmmo.ReleaseShown(gun);
            ZombiesDebug.Log($"rack: {gun.LocalizedName()} drawn in {Time.time - started:0.00} s, chamber {gun.ChamberAmmoCount}, now {Rounds(gun)} (was {before})");
        }
    }
}
