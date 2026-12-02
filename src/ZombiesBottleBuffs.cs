using EFT.InventoryLogic;
using HarmonyLib;

namespace KennerZombies
{
    /// <summary>
    /// Perk Beverages' bottles carry the game's own buffs for normal raids (Stamin-Up's stamina, Mule Kick's weight
    /// limit...: 2026-11-26). In a zombies match the perk itself is the effect (ZombiesPerks): the bottles' buffs are
    /// blanked there, so nothing doubles up. Outside zombies nothing changes.
    /// </summary>
    internal static class ZombiesBottleBuffs
    {
        // Perk Beverages' bottle templates: 6a7f9e4b0c0a115000000b01 .. b09
        private const string BottlePrefix = "6a7f9e4b0c0a115000000b";

        public static void Patch(Harmony harmony)
        {
            harmony.Patch(AccessTools.PropertyGetter(typeof(StimulatorBuffsComponent), nameof(StimulatorBuffsComponent.StimulatorBuffs)),
                postfix: new HarmonyMethod(typeof(ZombiesBottleBuffs), nameof(NoBuffsInZombies)));
        }

        private static void NoBuffsInZombies(StimulatorBuffsComponent __instance, ref string __result)
        {
            if (!ZombiesMatch.Active || string.IsNullOrEmpty(__result))
                return;
            string tpl = __instance?.Item?.TemplateId.ToString();
            if (tpl != null && tpl.StartsWith(BottlePrefix))
                __result = "";
        }
    }
}
