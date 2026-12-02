using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The lethal in your hands looks like what it is, not the M67 it's built on (user, 2026-11-26: "semtex model needs
    /// replacing on the m67"): while an M67 is in a player's hands and it's really their Semtex (Utility's pick, or any
    /// grenade with Widow's Wine) or their flashbang, the M67's own meshes are hidden and that model rides the same bone,
    /// as big as the M67 and centred on it. Every player's hands (teammates' too). The thrown grenade is dressed the same
    /// way by ZombiesWidow.Dress; the Cymbal Monkey has its own (ZombiesMonkeyHands).
    /// </summary>
    internal static class ZombiesLethalHands
    {
        private class Held
        {
            public GameObject Root, Shown;
            public Transform Grenade;   // the grenade's own model under the hands object (what gets hidden)
            public ZombiesLethal.Kind Kind;
            public bool Widow;
        }

        private static readonly Dictionary<string, Held> ByPlayer = new Dictionary<string, Held>();
        private static float _nextOthers;
        private static bool _partsLogged;

        public static void Tick(Player me)
        {
            Show(me);
            if (Time.time < _nextOthers)
                return;
            _nextOthers = Time.time + 0.1f;
            var world = Singleton<GameWorld>.Instance;
            if (world?.AllAlivePlayersList == null)
                return;
            foreach (Player p in world.AllAlivePlayersList)
                if (p != null && p != me && ZombiesTeam.IsHuman(p))
                    Show(p);
            foreach (string id in ByPlayer.Keys.ToList())
                if (world.AllAlivePlayersList.All(p => p == null || p.ProfileId != id))
                    Drop(id);
        }

        // What this player's M67 really is: Semtex with Widow's Wine or Utility's Semtex, else their flashbang; null: a frag
        private static ZombiesLethal.Kind? Look(Player p)
        {
            bool widow = p.IsYourPlayer ? ZombiesPerks.Has("widow") : ZombiesWidow.HasWidow(p.ProfileId);
            if (widow)
                return ZombiesLethal.Kind.Semtex;
            ZombiesLethal.Kind k = ZombiesLethal.Of(p.ProfileId);
            return k == ZombiesLethal.Kind.Frag ? (ZombiesLethal.Kind?)null : k;
        }

        private static void Show(Player p)
        {
            if (p == null)
                return;
            var hands = p.HandsController;
            ZombiesLethal.Kind? kind = null;
            if (ZombiesMatch.Active && hands?.Item != null && hands.ControllerGameObject != null
                && hands.Item.TemplateId.ToString() == ZombiesGrenades.M67 && !ZombiesMonkey.Is(hands.Item))
                kind = Look(p);
            if (kind == null)
            {
                Drop(p.ProfileId);
                return;
            }
            GameObject root = hands.ControllerGameObject;
            ByPlayer.TryGetValue(p.ProfileId, out Held h);
            bool widow = kind.Value == ZombiesLethal.Kind.Semtex && (p.IsYourPlayer ? ZombiesPerks.Has("widow") : ZombiesWidow.HasWidow(p.ProfileId));
            if (h == null || h.Shown == null || h.Root != root || h.Kind != kind.Value || h.Widow != widow)
            {
                Drop(p.ProfileId);
                h = Make(root, kind.Value, widow);
                if (h == null)
                    return;
                ByPlayer[p.ProfileId] = h;
            }
            // EFT shows the grenade's renderers again as it animates: kept hidden (only the grenade's own: the hands
            // object holds other gear too)
            foreach (Renderer r in h.Grenade.GetComponentsInChildren<Renderer>(true))
                if (r.enabled && !r.transform.IsChildOf(h.Shown.transform) && !(r is SkinnedMeshRenderer && IsArm(r.transform)))
                    r.enabled = false;
        }

        private static Held Make(GameObject root, ZombiesLethal.Kind kind, bool widow)
        {
            GameObject prefab = ZombiesLethal.LookFor(kind);
            if (prefab == null)
                return null;
            // The M67's own model: its biggest mesh that isn't an arm, measured from the mesh itself (size x scale), only
            // pieces under 30 cm. Renderer bounds misled it on a teammate's third-person hands (2026-11-30 co-op test: a
            // disabled or big piece's bounds made the Semtex a big black disc at their chest)
            // Only under the grenade's own model (weapon_grenade_m67_container...): the hands object also carries other
            // gear, and a 26 cm mining kit wire won the size test on both games (Semtex at the stomach, nothing in the fist)
            Transform grenade = root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name.StartsWith("weapon_grenade", System.StringComparison.OrdinalIgnoreCase)) ?? root.transform;
            // Within it, the grenade body: a piece named for the grenade (m67 / grenade) first, the biggest of those; any
            // other piece only when none is (the model also holds a 26 cm "item_spec_mining_kit_wire" that won by size)
            Renderer main = null;
            float size = 0f;
            Vector3 centre = Vector3.zero;
            bool named = false;
            var seen = new List<string>();
            foreach (Renderer r in grenade.GetComponentsInChildren<Renderer>(true))
            {
                if (r is SkinnedMeshRenderer && IsArm(r.transform) || r.transform.name.StartsWith("Zombies_"))
                    continue;
                Mesh mesh = r is SkinnedMeshRenderer s ? s.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null)
                    continue;
                Vector3 ls = r.transform.lossyScale;
                Vector3 sz = Vector3.Scale(mesh.bounds.size, new Vector3(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z)));
                float longest = Mathf.Max(sz.x, sz.y, sz.z);
                string n = r.name.ToLowerInvariant();
                bool isGrenade = (n.Contains("m67") || n.Contains("grenade")) && !n.Contains("wire") && !n.Contains("ring");
                seen.Add($"{r.name} {longest * 100f:0} cm{(r.enabled ? "" : " off")}");
                if (longest > 0.3f || named && !isGrenade || (named == isGrenade && longest <= size))
                    continue;
                main = r;
                size = longest;
                named = isGrenade;
                centre = r.transform.TransformPoint(mesh.bounds.center);
            }
            if (!_partsLogged)
            {
                _partsLogged = true;
                ZombiesDebug.Log($"held grenade model parts: {string.Join(", ", seen)}");
            }
            if (main == null)
                return null;
            Transform on = main.transform;
            GameObject shown = Object.Instantiate(prefab, on, false);
            shown.name = "Zombies_LethalInHands";
            shown.SetActive(true);
            foreach (Collider c in shown.GetComponentsInChildren<Collider>(true))
                Object.Destroy(c);
            foreach (Transform t in shown.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = on.gameObject.layer;
            Renderer[] mine = shown.GetComponentsInChildren<Renderer>(true);
            if (mine.Length > 0)
            {
                Bounds m = mine[0].bounds;
                foreach (Renderer r in mine)
                    m.Encapsulate(r.bounds);
                // Never bigger than a hand grenade can be (an M67 is ~10 cm long)
                float want = Mathf.Clamp(size * (kind == ZombiesLethal.Kind.Semtex ? ZombiesSemtexLook.SizeOfM67 : 1f), 0.03f, 0.15f), have = Mathf.Max(m.size.x, m.size.y, m.size.z);
                if (have > 0.0001f)
                    shown.transform.localScale *= want / have;
                m = mine[0].bounds;
                foreach (Renderer r in mine)
                    m.Encapsulate(r.bounds);
                shown.transform.position += centre - m.center;
                // A Widow's grenade: its inside see-through and glowing, a yellowish-white light (the plain Semtex as modelled)
                if (widow)
                {
                    ZombiesSemtexLook.Widow(shown, want);
                    foreach (Transform t in shown.GetComponentsInChildren<Transform>(true))
                        t.gameObject.layer = on.gameObject.layer;
                }
                ZombiesDebug.Log($"held {kind}: on {on.name} under {grenade.name} ({size * 100f:0} cm), shown {want * 100f:0} cm");
            }
            return new Held { Root = root, Shown = shown, Kind = kind, Grenade = grenade, Widow = widow };
        }

        private static bool IsArm(Transform t)
        {
            for (Transform p = t; p != null; p = p.parent)
            {
                string n = p.name.ToLowerInvariant();
                if (n.Contains("arm") || n.Contains("hand") || n.Contains("glove") || n.Contains("sleeve"))
                    return true;
            }
            return false;
        }

        private static void Drop(string id)
        {
            if (id == null || !ByPlayer.TryGetValue(id, out Held h))
                return;
            if (h.Shown != null)
                Object.Destroy(h.Shown);
            ByPlayer.Remove(id);
        }
    }
}
