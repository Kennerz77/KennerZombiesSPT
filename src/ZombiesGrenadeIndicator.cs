using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original's grenade indicator: every live M67 within <see cref="Range"/> m shows as a see-through grenade picture on a
    /// ring round the crosshair, on the side it lies (top = in front of you, bottom = behind), with a small arrow
    /// pointing out at it. It's more solid and pulses faster the closer it is, and goes when the grenade blows.
    /// </summary>
    internal static class ZombiesGrenadeIndicator
    {
        // About the blast's reach (18 m showed grenades far away: user, 2026-11-26), fading out towards the edge
        private const float Range = 9f;
        private static readonly List<Transform> Live = new List<Transform>();
        // Each one's picture (a flashbang shows the flashbang, a Widow's grenade its own); none: the M67's
        private static readonly Dictionary<Transform, Texture2D> Pictures = new Dictionary<Transform, Texture2D>();
        private static GUIStyle _arrow;

        /// <summary>A grenade's fuse started (thrown): watch it.</summary>
        public static void Thrown(Grenade g)
        {
            if (g == null)
                return;
            Track(g.transform);
            Pictures[g.transform] = ZombiesGrenades.PictureOf(g);
        }

        /// <summary>Anything else that blows up shown the same way while it's there (the War Machine's M67s, ZombiesWarMachine).</summary>
        public static void Track(Transform t)
        {
            if (t != null && !Live.Contains(t))
                Live.Add(t);
        }

        public static void Clear()
        {
            Live.Clear();
            Pictures.Clear();
        }

        public static void Draw()
        {
            Live.RemoveAll(t => t == null || !t.gameObject.activeInHierarchy);
            if (Pictures.Count > Live.Count)
            {
                var gone = new List<Transform>();
                foreach (Transform t in Pictures.Keys)
                    if (t == null || !Live.Contains(t))
                        gone.Add(t);
                foreach (Transform t in gone)
                    Pictures.Remove(t);
            }
            if (Live.Count == 0)
                return;
            Camera cam = ZombiesInteraction.ActiveCamera;
            if (cam == null)
                return;
            float s = Screen.height / 1080f;
            Vector2 centre = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            float ring = 110f * s, size = 46f * s;
            Texture2D picture = ZombiesGrenades.Picture;
            if (_arrow == null)
                _arrow = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            _arrow.fontSize = Mathf.RoundToInt(22f * s);
            Matrix4x4 before = GUI.matrix;
            foreach (Transform g in Live)
            {
                Vector3 to = g.position - cam.transform.position;
                float d = to.magnitude;
                if (d > Range)
                    continue;
                Vector3 local = cam.transform.InverseTransformDirection(to);
                float angle = Mathf.Atan2(local.x, local.z);
                Vector2 dir = new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle));
                Vector2 at = centre + dir * ring;
                float near = 1f - Mathf.Clamp01((d - 1f) / (Range - 1f));
                float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * Mathf.Lerp(5f, 14f, near));
                float alpha = Mathf.Lerp(0.2f, 0.9f, near) * pulse;
                GUI.color = new Color(1f, 1f, 1f, alpha);
                var box = new Rect(at.x - size * 0.5f, at.y - size * 0.5f, size, size);
                Texture2D own = Pictures.TryGetValue(g, out Texture2D p) && p != null ? p : picture;
                if (own != null)
                    GUI.DrawTexture(box, own, ScaleMode.ScaleToFit);
                else
                    GUI.Label(box, "●", _arrow);
                // The arrow just outside the picture, pointing out at the grenade
                Vector2 tip = centre + dir * (ring + size * 0.75f);
                GUI.matrix = before;
                GUIUtility.RotateAroundPivot(angle * Mathf.Rad2Deg, tip);
                GUI.color = new Color(1f, 0.85f, 0.3f, alpha);
                GUI.Label(new Rect(tip.x - 15f * s, tip.y - 15f * s, 30f * s, 30f * s), "▲", _arrow);
                GUI.matrix = before;
            }
            GUI.color = Color.white;
        }
    }
}
