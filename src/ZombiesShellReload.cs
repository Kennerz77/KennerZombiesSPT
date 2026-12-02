using EFT;
using EFT.InventoryLogic;
using HarmonyLib;

namespace KennerZombies
{
    /// <summary>
    /// Shotguns' shell-by-shell reloads in a zombies match:
    /// - A Pack-a-Punched shotgun puts two shells in for every one the animation shows (user, 2026-11-26: "so players
    ///   aren't reloading for ages"), while there's room and shells for two.
    /// - <see cref="Loading"/>: how many shells the reload under way has put in so far. EFT only counts them
    ///   (AmmoToLoadIntoMag) and moves them all into the tube at the end (Commit), so the counter read the tube and sat
    ///   still until the reload was over (user, 2026-11-26).
    /// </summary>
    internal static class ZombiesShellReload
    {
        public static void Patch(Harmony harmony)
        {
            // The tube reload's own AddAmmoToMag (the cylinder's, the War Machine's, overrides it and is left alone)
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Player.FirearmController.ReloadInternalMagOperation), nameof(Player.FirearmController.ReloadInternalMagOperation.AddAmmoToMag)),
                prefix: new HarmonyMethod(typeof(ZombiesShellReload), nameof(TwoAtATime)));
        }

        // Before EFT counts this shell: one more on top of it when the gun is Pack-a-Punched and two still fit and are there
        private static void TwoAtATime(Player.FirearmController.ReloadInternalMagOperation __instance)
        {
            try
            {
                Weapon w = __instance?.Weapon;
                Magazine mag = __instance?._magazine;
                if (!ZombiesMatch.Active || w == null || mag == null || __instance._ammoPack == null || w.WeapClass != "shotgun" || !ZombiesPaP.Infused(w))
                    return;
                int loading = __instance.AmmoToLoadIntoMag;
                if (mag.Count + loading + 2 <= mag.MaxCount && __instance._ammoPack.AmmoCount - loading >= 2)
                    __instance.AmmoToLoadIntoMag++;
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"shell reload: {e.Message}");
            }
        }

        /// <summary>Rounds the reload in the player's hands has counted in so far, a cylinder's included, else 0.</summary>
        public static int LoadingAny(Player player) =>
            player?.HandsController is Player.FirearmController fc && fc.CurrentOperation is Player.FirearmController.ReloadInternalMagBase op ? op.AmmoToLoadIntoMag : 0;

        /// <summary>Shells the reload in the player's hands has put in so far (not yet in the tube), else 0.</summary>
        public static int Loading(Player player)
        {
            if (player?.HandsController is Player.FirearmController fc && fc.CurrentOperation is Player.FirearmController.ReloadInternalMagBase op
                && !(op is Player.FirearmController.ReloadCylinderMagOperation))
                return op.AmmoToLoadIntoMag;
            return 0;
        }
    }
}
