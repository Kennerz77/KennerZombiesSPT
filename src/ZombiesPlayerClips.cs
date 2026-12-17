using EFT;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies map's player clips: invisible walls that only players bump into, like BO3's clip brushes (user,
    /// 2026-12-08: "invisible walls to stop players getting where they shouldnt"). A map puts them on layer 3, which no
    /// game mask holds: bullets, sight lines, grenade checks and the zombies' movement all pass through. In a zombies match
    /// your own player's character controller adds layer 3 to the layers it collides with. EFT moves players and bots with
    /// its own SimpleCharacterController, which casts against its own _collisionMask (copied from
    /// EFTHardSettings.MOVEMENT_MASK at Init), so Physics.IgnoreCollision can't make a wall player-only; a mask per controller can.
    /// A zombie's controller has layer 3 taken out, in case the game's movement mask ever holds it. On a Fika client each
    /// game does this for its own player.
    /// </summary>
    internal static class ZombiesPlayerClips
    {
        /// <summary>The layer a map's player clips are on (unnamed in EFT, used by nothing else).</summary>
        public const int Layer = 3;

        /// <summary>Every layer but the player clips: for the game's own looks and drops (the use ray, ground finders,
        /// window sills). EFT's layer matrix has the Player layer colliding with layer 3, so an all-layer cast stops on a
        /// clip (2026-12-11: the clips round the box spot's planks blocked the box's use ray).</summary>
        public const int NotClips = ~(1 << Layer);

        public static void Patch(Harmony harmony)
        {
            var m = AccessTools.Method(typeof(SimpleCharacterController), nameof(SimpleCharacterController.Init));
            if (m != null)
                harmony.Patch(m, postfix: new HarmonyMethod(typeof(ZombiesPlayerClips), nameof(AfterInit)));
        }

        // A controller set up again during the match (EFT can rebuild it) keeps the clips
        private static void AfterInit(SimpleCharacterController __instance, Transform movementTransform)
        {
            if (!ZombiesMatch.Active || movementTransform == null)
                return;
            Player p = movementTransform.GetComponentInParent<Player>();
            if (p != null && p.IsYourPlayer)
                __instance._collisionMask = __instance._collisionMask | (1 << Layer);
        }

        /// <summary>At the match start: your player collides with the map's player clips.</summary>
        public static void Apply(Player me)
        {
            // Bodies pass through the clips: a Thundergun's thrown zombie came to rest on one, hanging in the air by
            // Kino's balcony (user, 2026-12-13: "some zombies being launched by the thundergun get stuck in the air").
            // Layer 3 holds nothing else, so this is left on
            int dead = LayerMask.NameToLayer("Deadbody");
            if (dead >= 0)
                Physics.IgnoreLayerCollision(dead, Layer, true);
            if (me?.CharacterController is SimpleCharacterController c)
            {
                c._collisionMask = c._collisionMask | (1 << Layer);
                bool held = (EFTHardSettings.Instance.MOVEMENT_MASK.value & (1 << Layer)) != 0;
                ZombiesDebug.Log($"player clips: on for you (game movement mask {(held ? "already holds" : "leaves out")} layer {Layer})");
            }
            else
                ZombiesDebug.Log($"player clips: your controller is {me?.CharacterController?.GetType().Name ?? "missing"}, not EFT's SimpleCharacterController: no clips");
        }

        /// <summary>A zombie walks through the player clips. EFT's PlayerCollisionsMask (every layer the matrix lets the
        /// Player layer hit) holds layer 3, so each controller type's own mask needs it taken out: SimpleCharacterController's
        /// _collisionMask, and the bot steering controllers' (ImpostorCharacterController) _maskToValidateMove, which stopped
        /// zombies at clipped seat rows by the main theatre's jump-overs (user, 2026-12-11). Its capsule leaves out layer 3
        /// as well, for any physics push.</summary>
        public static void ForZombie(Player z)
        {
            if (z == null)
                return;
            if (z.CharacterController is SimpleCharacterController c)
                c._collisionMask = c._collisionMask & NotClips;
            else if (z.CharacterController is ImpostorCharacterController i)
                i._maskToValidateMove = i._maskToValidateMove & NotClips;
            CapsuleCollider capsule = z.GetComponentInChildren<CharacterControllerSpawner>(true)?.CapsuleCollider;
            if (capsule != null)
                capsule.excludeLayers = capsule.excludeLayers | (1 << Layer);
        }
    }
}
