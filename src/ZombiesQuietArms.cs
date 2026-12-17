using EFT;
using HarmonyLib;

namespace KennerZombies
{
    /// <summary>
    /// A zombie's knife makes no weapon sounds: EFT's AI takes its knife out and puts it away as it goes, and each made
    /// the knife's draw and put-away sounds (user, 2026-12-11: "i can hear zombies get their melee weapons out then put
    /// them away i dont want to hear it"). The original's zombies carry nothing; their hits keep the mode's own sounds
    /// (ZombiesSwipe). Every weapon sound EFT plays from animation events goes through BaseSoundPlayer.PlayClip.
    /// </summary>
    internal static class ZombiesQuietArms
    {
        public static void Patch(Harmony harmony)
        {
            var m = AccessTools.Method(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.PlayClip));
            if (m != null)
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(ZombiesQuietArms), nameof(NotForZombies)));
        }

        private static bool NotForZombies(BaseSoundPlayer.IObserverToPlayerBridge ___playersBridge)
        {
            if (!ZombiesMatch.Active)
                return true;
            return !(___playersBridge?.iPlayer is Player p && ZombiesTeam.IsZombie(p));
        }
    }
}
