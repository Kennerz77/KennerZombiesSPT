using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombie of ours for Dr. K's Lab (user, 2026-11-26: "lets try do the zombie walking across as our own eft one"):
    /// one of the game's infected bodies (SPT's infectedassault looks: a random body, head and feet), built the way the
    /// game's own character screen builds a body (PlayerModelLoader), on the Lab's layer. Its menu pose is switched off and
    /// our zombie walk (data\zombie_anims.json, the pack the crawlers use) plays on its bones (ZombieMenuWalk). Made once,
    /// then shown and hidden as it walks by.
    /// </summary>
    internal static class ZombiesLabZombie
    {
        // SPT's infectedassault appearance (database\bots\types\infectedassault.json)
        private static readonly string[] Bodies =
        {
            "670d1a053460753f070bb9b3", "670d1a4d6f8cc0145f0a0744", "670d1a81b7a8f34fce080717", "670d1a6f3460753f070bc0d9",
            "670d1a13e002387b8802950c", "670d1a396f8cc0145f0a0742",
        };
        private static readonly string[] Feet = { "670fb7bd2e9d3564120e91c7", "670fb78d5ce1f9ca3b04b6c6", "670fb7a4e6040a23520aa5d0", "670fb7d425772b9ffb0c7f3a" };
        private static readonly string[] Heads =
        {
            "670d18b5032591157e0c353e", "670d18a3b7a8f34fce07fda9", "670d18827ca0004a2a022603", "670d1892d2d5ce4514027e8a", "670d18746f8cc0145f0a0314",
        };
        private const string Hands = "5cc2e68f14c02e28b47de290";
        private const string EquipmentTpl = "55d7217a4bdc2d86028b456d";

        private static bool _failed;

        // While our zombie's body loads: its skins look their bones up by the infected skeleton's paths
        // (".../Base HumanPelvis/Base HumanSpine2", no Spine1), which the menu skeleton hasn't got
        private static int _building;
        private static System.Reflection.FieldInfo _bonePaths, _rootPath, _skeleton;

        /// <summary>Rigs the infected body onto the menu skeleton: missing bone paths alias the menu bone of the same name.</summary>
        public static void Patch(HarmonyLib.Harmony harmony)
        {
            Type skin = typeof(Diz.Skinning.Skin);
            _bonePaths = HarmonyLib.AccessTools.Field(skin, "_bonePaths");
            _rootPath = HarmonyLib.AccessTools.Field(skin, "_rootBonePath");
            _skeleton = HarmonyLib.AccessTools.Field(skin, "_skeleton");
            if (_bonePaths == null || _skeleton == null)
                throw new Exception("Skin's bone fields weren't found");
            harmony.Patch(HarmonyLib.AccessTools.Method(skin, "ApplySkin"),
                prefix: new HarmonyLib.HarmonyMethod(typeof(ZombiesLabZombie), nameof(ApplySkinPrefix)));
        }

        private static void ApplySkinPrefix(Diz.Skinning.Skin __instance)
        {
            if (_building <= 0)
                return;
            try
            {
                var skeleton = _skeleton.GetValue(__instance) as Diz.Skinning.Skeleton;
                if (skeleton?.Bones == null)
                    return;
                var paths = new List<string>();
                if (_bonePaths.GetValue(__instance) is string[] bp)
                    paths.AddRange(bp);
                if (_rootPath?.GetValue(__instance) is string rp)
                    paths.Add(rp);
                Dictionary<string, Transform> byName = null;
                int aliased = 0;
                foreach (string path in paths)
                {
                    if (string.IsNullOrEmpty(path) || skeleton.Bones.ContainsKey(path))
                        continue;
                    if (byName == null)
                    {
                        byName = new Dictionary<string, Transform>();
                        foreach (var kv in skeleton.Bones)
                            if (kv.Value != null && !byName.ContainsKey(kv.Value.name))
                                byName[kv.Value.name] = kv.Value;
                    }
                    // The menu bone with this name, else (a bone it hasn't got at all) its nearest parent that it has
                    Transform t = null;
                    string at = path;
                    while (t == null && !string.IsNullOrEmpty(at))
                    {
                        int slash = at.LastIndexOf('/');
                        string name = slash >= 0 ? at.Substring(slash + 1) : at;
                        if (!byName.TryGetValue(name, out t) && !skeleton.Bones.TryGetValue(at, out t))
                            at = slash > 0 ? at.Substring(0, slash) : null;
                    }
                    if (t != null)
                    {
                        skeleton.Bones[path] = t;
                        aliased++;
                    }
                }
                if (aliased > 0)
                    ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: {__instance.name} rigged onto the menu skeleton ({aliased} bone path(s) matched by name)");
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: couldn't rig {__instance?.name} ({e.Message})");
            }
        }

        /// <summary>The pack's walk (data\zombie_anims.json clip names: BL_Idle, BL_Walk, BL_Run...): only if no original walk loaded.</summary>
        public const string WalkClip = "BL_Walk";

        /// <summary>
        /// The original's walk cycles (data\zombie_traverse.json, tools\retarget_traversal.py), one picked each time it walks
        /// by (user, 2026-11-28: "the zombie walking past in the lab still looks clunky": the pack's BL_Walk had its feet
        /// 30-50 deg out). Arms up (au) and arms down (ad); seamless loops whose root motion is their ground speed.
        /// </summary>
        public static readonly string[] Walks =
        {
            "walk_au_v1", "walk_au_v2", "walk_au_v3", "walk_au_v5", "walk_au_v6", "walk_au_v10", "walk_au_v12",
            "walk_ad_v3", "walk_ad_v4", "walk_ad_v5",
        };

        /// <summary>Some walk is there to play: an original one, else the pack's.</summary>
        public static bool HasWalk => ZombiesAnim.Ready && (Array.Exists(Walks, w => ZombiesAnim.Get(w) != null) || ZombiesAnim.Get(WalkClip) != null);

        /// <summary>Builds the zombie under <paramref name="parent"/> (on <paramref name="layer"/>); <paramref name="done"/> gets it, or null.</summary>
        public static IEnumerator Make(Transform parent, int layer, Action<GameObject> done)
        {
            // The skins' bones are rigged onto the menu skeleton only while this body loads (ApplySkinPrefix)
            _building++;
            try
            {
                IEnumerator making = MakeBody(parent, layer, done);
                while (making.MoveNext())
                    yield return making.Current;
            }
            finally
            {
                _building--;
            }
        }

        private static IEnumerator MakeBody(Transform parent, int layer, Action<GameObject> done)
        {
            if (_failed || !HasWalk)
            {
                if (!_failed)
                    Fail(null, ZombiesAnim.Ready ? "has no walk clip (zombie_traverse.json / the animation pack)" : "has no animation pack loaded");
                done(null);
                yield break;
            }
            var root = new GameObject("KZ_LabZombie");
            root.transform.SetParent(parent, false);
            root.layer = layer;
            var loader = new PlayerModelLoader();
            Task task = null;
            try
            {
                var rng = new System.Random();
                var info = new JsonType.PlayerInfo { Nickname = "Zombie", Side = EPlayerSide.Savage, Level = 1 };
                var look = new BodyCustomization
                {
                    [EBodyModelPart.Body] = new MongoID(Bodies[rng.Next(Bodies.Length)]),
                    [EBodyModelPart.Feet] = new MongoID(Feet[rng.Next(Feet.Length)]),
                    [EBodyModelPart.Head] = new MongoID(Heads[rng.Next(Heads.Length)]),
                    [EBodyModelPart.Hands] = new MongoID(Hands),
                };
                var equipment = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), EquipmentTpl, null) as InventoryEquipment;
                var visual = new PlayerVisualRepresentation(info, look, equipment);
                _visual = visual;
                // Its look as given (the game's own screens filter it by what the profile owns: null here threw)
                task = loader.Load(visual, null, 0f, new KeepAll(), null, CancellationToken.None, root.transform.position, root.transform, layer, false, null, false);
            }
            catch (Exception e)
            {
                Fail(root, $"couldn't start ({e.Message})");
                done(null);
                yield break;
            }
            float until = Time.unscaledTime + 30f;
            while (!task.IsCompleted && Time.unscaledTime < until)
                yield return null;
            if (task.IsCompleted && (task.IsFaulted || loader.PlayerBody == null))
            {
                // The full load wants a live inventory (what's in the hands): the body alone, the way it builds one
                Exception first = task.Exception?.GetBaseException();
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the zombie's full load failed ({first?.GetType().Name}: {first?.Message} | {first?.StackTrace}); trying the body on its own");
                Task bodyTask = null;
                try
                {
                    bodyTask = BodyOnly(loader, root.transform, layer);
                }
                catch (Exception e)
                {
                    Fail(root, $"body alone couldn't start ({e.GetBaseException().Message})");
                    done(null);
                    yield break;
                }
                until = Time.unscaledTime + 30f;
                while (bodyTask != null && !bodyTask.IsCompleted && Time.unscaledTime < until)
                    yield return null;
                if (bodyTask == null || !bodyTask.IsCompleted || bodyTask.IsFaulted)
                {
                    Exception e = bodyTask?.Exception?.GetBaseException();
                    Fail(root, $"body alone failed ({e?.GetType().Name}: {e?.Message} | {e?.StackTrace})");
                    done(null);
                    yield break;
                }
            }
            if (!task.IsCompleted || loader.PlayerBody == null)
            {
                Fail(root, !task.IsCompleted ? "load took too long" : "no body");
                done(null);
                yield break;
            }
            GameObject body = loader.PlayerBody.gameObject;
            // Under the walking root, on it (user, 2026-11-28: "still no zombie walking by"): its skins were on its own
            // bones after all, so the body itself was elsewhere (drawn ~440 m off while the root walked by): the loader
            // doesn't keep it under the parent it was given
            Transform wasUnder = body.transform.parent;
            float off = Vector3.Distance(body.transform.position, root.transform.position);
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = Vector3.zero;
            body.transform.localRotation = Quaternion.identity;
            ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the walking zombie's body was under {(wasUnder != null ? wasUnder.name : "nothing")}, {off:0.0} m from its root: put on it");
            // Our walk on its bones, not the menu's pose
            foreach (Animator a in body.GetComponentsInChildren<Animator>(true))
                a.enabled = false;
            foreach (Transform t in body.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;
            Transform pelvis = null;
            foreach (Transform t in body.GetComponentsInChildren<Transform>(true))
                if (t.name == "Base HumanPelvis")
                {
                    pelvis = t;
                    break;
                }
            if (pelvis == null)
            {
                Fail(root, "no pelvis bone");
                done(null);
                yield break;
            }
            // Every skin on this body's own bones (user, 2026-11-28: "heard it not seen it still"): the log had its drawn
            // body standing still ~440 m off while its root walked by, its skins bound to another skeleton's bones (the
            // menu's character). Each bone looked up by name under this body; the root bone too
            Rebind(body, pelvis);
            var walk = root.AddComponent<ZombieMenuWalk>();
            if (!walk.Init(pelvis))
            {
                Fail(root, "its bones don't match the walk");
                done(null);
                yield break;
            }
            // Where it's really drawn, once its bones have posed: a body drawn far from its root is brought onto it (feet on
            // the root, centred), whatever put it there
            foreach (SkinnedMeshRenderer smr in body.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.updateWhenOffscreen = true;
            yield return null;
            Bounds? drawn = null;
            foreach (Renderer r in body.GetComponentsInChildren<Renderer>(false))
            {
                if (!(r is SkinnedMeshRenderer || r is MeshRenderer))
                    continue;
                if (drawn == null)
                    drawn = r.bounds;
                else
                {
                    Bounds d = drawn.Value;
                    d.Encapsulate(r.bounds);
                    drawn = d;
                }
            }
            if (drawn != null)
            {
                Vector3 feet = new Vector3(drawn.Value.center.x, drawn.Value.min.y, drawn.Value.center.z);
                float apart = Vector3.Distance(feet, root.transform.position);
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the walking zombie is drawn {apart:0.0} m from its root ({drawn.Value.size.y:0.00} m tall)");
                if (apart > 3f)
                    body.transform.position += root.transform.position - feet;
            }
            ZombiesPlugin.Log.LogInfo("Dr. K's Lab: a zombie of ours made to walk by");
            root.SetActive(false);
            done(root);
        }

        /// <summary>Every skinned part's bones (and root bone) pointed at this body's own bones of the same name.</summary>
        public static void Rebind(GameObject body, Transform pelvis)
        {
            Transform skeletonRoot = pelvis.parent != null ? pelvis.parent : pelvis;
            var byName = new Dictionary<string, Transform>();
            foreach (Transform t in skeletonRoot.GetComponentsInChildren<Transform>(true))
                if (!byName.ContainsKey(t.name))
                    byName[t.name] = t;
            int moved = 0, outside = 0, missing = 0;
            foreach (SkinnedMeshRenderer smr in body.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Transform[] bones = smr.bones;
                bool changed = false;
                for (int i = 0; i < bones.Length; i++)
                {
                    Transform b = bones[i];
                    if (b == null)
                        continue;
                    bool ours = b.IsChildOf(body.transform);
                    if (!ours)
                        outside++;
                    if (byName.TryGetValue(b.name, out Transform own) && own != b)
                    {
                        bones[i] = own;
                        changed = true;
                        moved++;
                    }
                    else if (!ours)
                        missing++;
                }
                if (changed)
                    smr.bones = bones;
                if (smr.rootBone != null && byName.TryGetValue(smr.rootBone.name, out Transform root) && root != smr.rootBone)
                    smr.rootBone = root;
                smr.updateWhenOffscreen = true;
            }
            ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the walking zombie's skins: {moved} bone(s) put on its own skeleton ({outside} were outside its body, {missing} not found by name)");
        }

        private static PlayerVisualRepresentation _visual;

        private sealed class KeepAll : ICustomizationFilter
        {
            public BodyCustomization FilterCustomization(BodyCustomization customization) => customization;
        }

        // PlayerModelLoader's own two steps (its bundles, then the body) without Load's look at what's in the hands
        private static async Task BodyOnly(PlayerModelLoader loader, Transform parent, int layer)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            System.Reflection.MethodInfo bundles = typeof(PlayerModelLoader).GetMethod("LoadBundles", flags);
            System.Reflection.MethodInfo body = typeof(PlayerModelLoader).GetMethod("CreatePlayerBody", flags);
            if (bundles == null || body == null)
                throw new Exception("the loader's steps weren't found");
            Type solverType = bundles.GetParameters()[3].ParameterType;
            object solver = typeof(Singleton<>).MakeGenericType(solverType).GetProperty("Instance")?.GetValue(null);
            BodyCustomization look = _visual.Customization;
            var loading = (Task)bundles.Invoke(bundles.IsStatic ? null : loader, new object[] { _visual, null, look, solver });
            await loading;
            var making = (Task)body.Invoke(loader, new object[] { _visual, look, null, parent, parent.position, layer, null, false });
            await making;
        }

        private static void Fail(GameObject root, string why)
        {
            _failed = true;
            if (root != null)
                UnityEngine.Object.Destroy(root);
            ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: the walking zombie {why}; the shadow walks by instead");
        }
    }

    /// <summary>A zombie walk (an original walk cycle, else the pack's) played on a body with no Player: every bone, the hips' sway too.</summary>
    internal sealed class ZombieMenuWalk : MonoBehaviour
    {
        private Transform[] _bones;
        private int[][] _chains;
        private Transform _pelvis;
        private ZombiesAnim.Clip _walk;
        private float _phase;
        private Vector3 _hipRest, _hipZero;
        private float _hipScale = 1f;

        /// <summary>How fast the walk cycle runs (1: the clip's own pace).</summary>
        public float Rate = 1f;

        /// <summary>
        /// A walk for this walk-by, at random from the originals loaded (else the pack's). Returns its own ground speed
        /// (m/s at <see cref="Rate"/> 1: its root motion over its length), or 0 for the pack's (no root motion).
        /// </summary>
        public float Pick()
        {
            var have = new List<ZombiesAnim.Clip>();
            foreach (string w in ZombiesLabZombie.Walks)
            {
                ZombiesAnim.Clip c = ZombiesAnim.Get(w);
                if (c != null && c.Root != null && c.Root.Length == c.Frames)
                    have.Add(c);
            }
            ZombiesAnim.Clip pick = have.Count > 0 ? have[UnityEngine.Random.Range(0, have.Count)] : ZombiesAnim.Get(ZombiesLabZombie.WalkClip);
            if (pick == null)
                return 0f;
            if (pick != _walk)
            {
                _walk = pick;
                Hips();
            }
            _phase = UnityEngine.Random.value;
            return _walk.Root != null && _walk.Length > 0.1f ? Mathf.Abs(_walk.Root[_walk.Root.Length - 1].z) / _walk.Length : 0f;
        }

        public string ClipName => _walk?.Name ?? "none";

        // The hips: the clip's hip positions may be in another rig's space and units (the pack's were: set as they were,
        // the body was drawn hundreds of metres off its root, out of sight: user, 2026-11-28 "did we never make the zombie
        // that walks past"). Only the bob is taken, scaled to this body, round its own rest position
        private void Hips()
        {
            _hipZero = ZombieAnimPlayer.SampleHips(_walk, 0f);
            float clipLen = _hipZero.magnitude, ownLen = _hipRest.magnitude;
            _hipScale = clipLen > 0.0001f && ownLen > 0.0001f ? ownLen / clipLen : 1f;
        }

        public bool Init(Transform pelvis)
        {
            _walk = null;
            foreach (string w in ZombiesLabZombie.Walks)
                if ((_walk = ZombiesAnim.Get(w)) != null)
                    break;
            if (_walk == null)
                _walk = ZombiesAnim.Get(ZombiesLabZombie.WalkClip);
            Transform root = pelvis.parent;
            if (_walk == null || root == null || ZombiesAnim.Bones == null)
                return false;
            var byName = new Dictionary<string, Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (!byName.ContainsKey(t.name))
                    byName[t.name] = t;
            _bones = new Transform[ZombiesAnim.Bones.Length];
            int found = 0;
            for (int i = 0; i < _bones.Length; i++)
                if (byName.TryGetValue(ZombiesAnim.Bones[i], out Transform t))
                {
                    _bones[i] = t;
                    found++;
                }
            if (found < _bones.Length / 2)
                return false;
            // As ZombieAnimPlayer: a bone whose baked parent this body hasn't got takes that parent's rotation too
            _chains = new int[_bones.Length][];
            for (int i = 0; i < _bones.Length; i++)
            {
                var chain = new List<int> { i };
                if (_bones[i] != null && ZombiesAnim.Parents != null && i < ZombiesAnim.Parents.Length)
                {
                    string actual = _bones[i].parent != null ? _bones[i].parent.name : "";
                    string parent = ZombiesAnim.Parents[i];
                    while (!string.IsNullOrEmpty(parent) && parent != actual)
                    {
                        int pi = Array.IndexOf(ZombiesAnim.Bones, parent);
                        if (pi < 0 || _bones[pi] != null)
                            break;
                        chain.Insert(0, pi);
                        parent = ZombiesAnim.Parents[pi];
                    }
                }
                _chains[i] = chain.ToArray();
            }
            _pelvis = pelvis;
            _hipRest = pelvis.localPosition;
            Hips();
            _phase = UnityEngine.Random.value;
            ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the walking zombie's hips: rest {_hipRest.ToString("F3")}, {_walk.Name}'s {_hipZero.ToString("F3")} (scale {_hipScale:0.####})");
            return true;
        }

        private void LateUpdate()
        {
            if (_walk == null || _bones == null)
                return;
            _phase = Mathf.Repeat(_phase + Time.unscaledDeltaTime * Rate / _walk.Length, 1f);
            float time = _phase * _walk.Length;
            for (int b = 0; b < _bones.Length; b++)
                if (_bones[b] != null)
                    _bones[b].localRotation = ZombieAnimPlayer.SampleChain(_walk, time, _chains[b]);
            if (_pelvis != null)
                _pelvis.localPosition = _hipRest + Vector3.ClampMagnitude((ZombieAnimPlayer.SampleHips(_walk, time) - _hipZero) * _hipScale, 0.15f);
        }
    }
}
