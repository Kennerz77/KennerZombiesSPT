using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A teammate drinking a perk, as the others see them (user, 2026-11-30: "watching someone else drink a perk drink is
    /// off"): Perk Beverages' bottle is held with hand targets made for the first-person drink, where the left hand is off
    /// to the side, so EFT's third-person hand IK flung their left arm out sideways. While a teammate holds a perk bottle
    /// their left arm hangs at their side instead (posed after the animator and the hand IK, as ArmSlash poses the melee
    /// arm), easing in and out. The right arm and the bottle are left as EFT has them. Their own game isn't touched.
    /// </summary>
    [DefaultExecutionOrder(32030)]
    internal sealed class ZombiesDrinkPose : MonoBehaviour
    {
        // Perk Beverages' bottles: 6a7f9e4b0c0a115000000b01 (Jugg) .. b09 (PHD)
        private const string BottlePrefix = "6a7f9e4b0c0a115000000b";
        private const float EaseTime = 0.25f;

        private sealed class Arm
        {
            public Transform Upper, Fore, Palm;
            public float Weight;
        }

        private readonly Dictionary<Player, Arm> _arms = new Dictionary<Player, Arm>();
        private float _nextClean;

        private void LateUpdate()
        {
            if (!ZombiesMatch.Active || ZombiesNet.Headless)
                return;
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world?.AllAlivePlayersList == null)
                return;
            float dt = Time.deltaTime;
            foreach (Player p in world.AllAlivePlayersList)
            {
                if (p == null || p.IsYourPlayer || p.IsAI)
                    continue;
                bool drinking = p.HandsController?.Item?.TemplateId.ToString().StartsWith(BottlePrefix) == true;
                if (!_arms.TryGetValue(p, out Arm arm))
                {
                    if (!drinking)
                        continue;
                    arm = Find(p);
                    _arms[p] = arm;
                }
                if (arm == null || arm.Upper == null || arm.Fore == null || arm.Palm == null)
                    continue;
                arm.Weight = Mathf.MoveTowards(arm.Weight, drinking ? 1f : 0f, dt / EaseTime);
                if (arm.Weight <= 0f)
                    continue;
                Pose(p, arm);
            }
            if (Time.time > _nextClean)
            {
                _nextClean = Time.time + 10f;
                foreach (Player gone in _arms.Keys.Where(k => k == null || !k.HealthController.IsAlive).ToList())
                    _arms.Remove(gone);
            }
        }

        private static Arm Find(Player p)
        {
            var arm = new Arm();
            Transform pelvis = p.PlayerBones?.Pelvis?.Original;
            Transform root = pelvis != null ? pelvis.parent : p.Transform.Original;
            if (root == null)
                return arm;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Base HumanLUpperarm")
                    arm.Upper = t;
                else if (t.name == "Base HumanLForearm1")
                    arm.Fore = t;
                else if (t.name == "Base HumanLPalm")
                    arm.Palm = t;
            }
            return arm;
        }

        // The left arm down by their side, a little out from the body and a little forward, the elbow just bent
        private static void Pose(Player p, Arm arm)
        {
            Transform body = p.Transform.Original;
            Vector3 up = body.up, fwd = body.forward, left = -body.right;
            float w = Mathf.SmoothStep(0f, 1f, arm.Weight);
            Vector3 upperAim = (-up * 0.94f + left * 0.2f + fwd * 0.1f).normalized;
            Vector3 upperNow = (arm.Fore.position - arm.Upper.position).normalized;
            arm.Upper.rotation = Quaternion.FromToRotation(upperNow, Vector3.Slerp(upperNow, upperAim, w)) * arm.Upper.rotation;
            Vector3 foreAim = (-up * 0.85f + fwd * 0.45f + left * 0.08f).normalized;
            Vector3 foreNow = (arm.Palm.position - arm.Fore.position).normalized;
            arm.Fore.rotation = Quaternion.FromToRotation(foreNow, Vector3.Slerp(foreNow, foreAim, w)) * arm.Fore.rotation;
        }
    }
}
