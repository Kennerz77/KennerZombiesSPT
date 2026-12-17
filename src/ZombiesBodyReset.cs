using System;
using System.Collections.Generic;
using EFT;
using EFT.AssetsManager;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombie's body put back as EFT made it when it goes back to EFT's pool. A zombie taken off the map (left behind,
    /// stuck) hands its body on to the next one, and EFT resets neither bones nor colliders: a Nova 6 crawler's or a
    /// hound's body came back as an ordinary zombie with its bones still lying on the crawler's, a blast crawler's without
    /// shins (its CrawlerLegs still on it), and the last owner's dead eyes stayed (user, 2026-12-14: "zombies still spawn
    /// bugged with the nova 6 bodies"). The body is remembered before we change it; our own parts come off it here.
    /// </summary>
    internal static class ZombiesBodyReset
    {
        private static bool _patched;

        internal static void Patch(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            var m = AccessTools.DeclaredMethod(typeof(PlayerPoolObject), nameof(PlayerPoolObject.ReturnToPool), Type.EmptyTypes);
            if (m == null)
            {
                ZombiesPlugin.Log.LogWarning("Zombies: EFT's body pool not found: a crawler's body may come back on another zombie");
                return;
            }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(ZombiesBodyReset), nameof(Returning)));
        }

        /// <summary>Before a body's bones, hit boxes or capsule are changed: how they are now (once a body).</summary>
        public static void Remember(Player p)
        {
            if (p == null || ((Component)p).GetComponent<Memory>() != null)
                return;
            try
            {
                ((Component)p).gameObject.AddComponent<Memory>().Take(p);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"body not remembered: {e.Message}");
            }
        }

        /// <summary>Before the gore swaps a head's mesh: the head as EFT made it, kept on the head itself. Without it a
        /// recycled body (or its head, which EFT reuses too) came back with the opened skull's mesh under the next
        /// zombie's skin data and stopped drawing ("mesh ... does not match the expected mesh data size", 2026-12-14).</summary>
        public static void RememberHead(Component head, Diz.Skinning.AbstractSkin[] lods)
        {
            if (head == null || lods == null || head.GetComponent<HeadMemory>() != null)
                return;
            try
            {
                head.gameObject.AddComponent<HeadMemory>().Take(lods);
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"head not remembered: {e.Message}");
            }
        }

        private static readonly List<MonoBehaviour> Ours = new List<MonoBehaviour>();
        private static readonly List<HeadMemory> Heads = new List<HeadMemory>();

        private static void Returning(PlayerPoolObject __instance)
        {
            try
            {
                if (__instance == null || __instance.IsStub)
                    return;
                Memory memory = __instance.GetComponent<Memory>();
                // Our own components on the body (the crawler's look, its legs, eyes, animation, jitter): off first, so none
                // holds a bone after it's put back
                Ours.Clear();
                __instance.GetComponents(Ours);
                int off = 0;
                foreach (MonoBehaviour c in Ours)
                    if (c != null && c != memory && c.GetType().Assembly == typeof(ZombiesBodyReset).Assembly)
                    {
                        UnityEngine.Object.DestroyImmediate(c);
                        off++;
                    }
                Ours.Clear();
                // Opened skulls closed again (the head can be reused apart from the body)
                __instance.GetComponentsInChildren(true, Heads);
                foreach (HeadMemory head in Heads)
                    if (head != null)
                    {
                        head.PutBack();
                        UnityEngine.Object.DestroyImmediate(head);
                    }
                if (Heads.Count > 0)
                    ZombiesDebug.Log($"an opened head put back as it was ({Heads.Count})");
                Heads.Clear();
                if (memory == null)
                    return;
                memory.PutBack();
                UnityEngine.Object.DestroyImmediate(memory);
                ZombiesDebug.Log($"a changed body put back as it was for its next zombie ({off} part(s) of ours off it)");
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"body not put back: {e.Message}");
            }
        }

        private sealed class HeadMemory : MonoBehaviour
        {
            private struct Lod
            {
                public Diz.Skinning.AbstractSkin Skin;
                public SkinnedMeshRenderer Renderer;
                public Mesh Mesh;
                public Transform[] Bones;
                public Transform Root;
                public Material[] Materials;
                public bool HasData;
                public EFT.Visual.HeadSkinData Data;
                public Diz.Skinning.Skin Inner;
                public string[] BonePaths;
                public string RootPath;
            }

            private readonly List<Lod> _lods = new List<Lod>();

            public void Take(Diz.Skinning.AbstractSkin[] lods)
            {
                foreach (Diz.Skinning.AbstractSkin s in lods)
                {
                    SkinnedMeshRenderer r = s != null ? s.SkinnedMeshRenderer : null;
                    if (r == null)
                        continue;
                    var lod = new Lod { Skin = s, Renderer = r, Mesh = r.sharedMesh, Bones = r.bones, Root = r.rootBone, Materials = r.sharedMaterials };
                    Diz.Skinning.Skin inner = s as Diz.Skinning.Skin;
                    if (s is EFT.Visual.HeadSkin headSkin)
                    {
                        lod.HasData = true;
                        lod.Data = headSkin.Data;
                        inner = headSkin.Skin;
                    }
                    if (inner != null)
                    {
                        lod.Inner = inner;
                        lod.BonePaths = inner._bonePaths;
                        lod.RootPath = inner._rootBonePath;
                    }
                    _lods.Add(lod);
                }
            }

            public void PutBack()
            {
                foreach (Lod lod in _lods)
                {
                    if (lod.Renderer == null)
                        continue;
                    lod.Renderer.sharedMesh = lod.Mesh;
                    lod.Renderer.bones = lod.Bones;
                    lod.Renderer.rootBone = lod.Root;
                    lod.Renderer.sharedMaterials = lod.Materials;
                    if (lod.HasData && lod.Skin is EFT.Visual.HeadSkin headSkin)
                        headSkin.Data = lod.Data;
                    if (lod.Inner != null)
                    {
                        lod.Inner._bonePaths = lod.BonePaths;
                        lod.Inner._rootBonePath = lod.RootPath;
                    }
                }
            }
        }

        private sealed class Memory : MonoBehaviour
        {
            private struct Bone
            {
                public Transform T;
                public Vector3 Position, Scale;
                public Quaternion Rotation;
            }

            private struct Box
            {
                public Collider C;
                public bool On;
                public Vector3 Centre, Size;
                public float Radius, Height;
                public int Direction;
            }

            private Transform _root;
            private readonly List<Bone> _bones = new List<Bone>();
            private readonly List<Box> _boxes = new List<Box>();
            private ICharacterController _cc;
            private CapsuleCollider _capsule;
            private Vector3 _capsuleCentre;
            private float _height;

            public void Take(Player p)
            {
                Transform pelvis = p.PlayerBones?.Pelvis?.Original;
                _root = pelvis != null ? pelvis.parent : null;
                BodyPartCollider[] parts = p.PlayerBones?.BodyPartColliders;
                var kept = new HashSet<Transform>();
                // Its own skeleton only: a gun or gear hung on a bone goes back to a pool of its own
                if (_root != null)
                    foreach (Transform t in _root.GetComponentsInChildren<Transform>(true))
                        if (t.name.StartsWith("Base Human"))
                            Keep(t, kept);
                if (parts != null)
                    foreach (BodyPartCollider part in parts)
                    {
                        Collider c = part != null ? part.Collider : null;
                        if (c == null)
                            continue;
                        Keep(c.transform, kept);
                        var box = new Box { C = c, On = c.enabled };
                        switch (c)
                        {
                            case CapsuleCollider cap:
                                box.Centre = cap.center;
                                box.Radius = cap.radius;
                                box.Height = cap.height;
                                box.Direction = cap.direction;
                                break;
                            case BoxCollider b:
                                box.Centre = b.center;
                                box.Size = b.size;
                                break;
                            case SphereCollider s:
                                box.Centre = s.center;
                                box.Radius = s.radius;
                                break;
                        }
                        _boxes.Add(box);
                    }
                _cc = p.CharacterController;
                if (_cc != null)
                {
                    _height = _cc.height;
                    _capsule = _cc.GetCollider() as CapsuleCollider;
                    if (_capsule != null)
                        _capsuleCentre = _capsule.center;
                }
            }

            private void Keep(Transform t, HashSet<Transform> kept)
            {
                if (kept.Add(t))
                    _bones.Add(new Bone { T = t, Position = t.localPosition, Rotation = t.localRotation, Scale = t.localScale });
            }

            public void PutBack()
            {
                foreach (Bone b in _bones)
                {
                    if (b.T == null || _root != null && !b.T.IsChildOf(_root) && !b.T.IsChildOf(transform))
                        continue;
                    b.T.localPosition = b.Position;
                    b.T.localRotation = b.Rotation;
                    b.T.localScale = b.Scale;
                }
                foreach (Box box in _boxes)
                {
                    if (box.C == null)
                        continue;
                    box.C.enabled = box.On;
                    switch (box.C)
                    {
                        case CapsuleCollider cap:
                            cap.center = box.Centre;
                            cap.radius = box.Radius;
                            cap.height = box.Height;
                            cap.direction = box.Direction;
                            break;
                        case BoxCollider b:
                            b.center = box.Centre;
                            b.size = box.Size;
                            break;
                        case SphereCollider s:
                            s.center = box.Centre;
                            s.radius = box.Radius;
                            break;
                    }
                }
                try
                {
                    if (_capsule != null && _cc != null)
                    {
                        _cc.height = _height;
                        _capsule.center = _capsuleCentre;
                    }
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"body's capsule not put back: {e.Message}");
                }
            }
        }
    }
}
