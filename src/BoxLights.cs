using System.Collections.Generic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A map's box lights (layout BoxLight entries, each tied to one box spot): the original's board of bulbs showing where the
    /// mystery box is (Kino der Toten's chalk map of the theatre, a cage light on each spot). Dark until the power is on; then
    /// only the bulb of the box's spot is lit, green. While the box flies off they flash at random until it lands, and in a
    /// fire sale (a box on every spot) they are all lit. Each bulb is a small glowing ball with a short green light. A map
    /// that has its own bulb model at a box light (a renderer within 25 cm with a material named "...box_light_bulb...", e.g.
    /// Kino's cage lights) keeps it: no ball, and that material slot turns glowing green while lit (user, 2026-12-06).
    /// </summary>
    internal class BoxLights : MonoBehaviour
    {
        private static readonly Color Green = new Color(0.1f, 1f, 0.1f);
        // Unlit: dim frosted glass, not a black ball (Kino's board lights are frosted bulbs in a socket; user, 2026-12-06)
        private static readonly Color Dark = new Color(0.2f, 0.21f, 0.19f);   // unlit shader: kept dim so it does not glow in dark rooms

        private class Bulb
        {
            public int Spot;
            public Light Light;
            public Material Glass;
            public bool On;
            public Vector3 At;
            // The map's own bulb, when it has one: its renderer, the bulb's material slot and its unlit material
            public Renderer MapBulb;
            public int Slot;
            public Material MapOff;
        }

        private static BoxLights _current;
        private readonly List<Bulb> _bulbs = new List<Bulb>();
        private float _nextFlash;
        // Our own dice: EFT reseeds Unity's Random on shots (ZombiesPowerUps)
        private static readonly System.Random Dice = new System.Random();

        /// <summary>The match's box lights: each entry's BoxSpot (an entry index) matched to its place among the box spots.</summary>
        public static void Build(List<MapEditor.Entry> lights, List<int> boxEntries)
        {
            Clear();
            if (lights.Count == 0)
                return;
            var holder = new GameObject("KZ_BoxLights");
            _current = holder.AddComponent<BoxLights>();
            Shader shader = Shader.Find("Sprites/Default");
            int unmatched = 0;
            foreach (MapEditor.Entry e in lights)
            {
                int spot = boxEntries.IndexOf(e.BoxSpot);
                if (spot < 0)
                {
                    unmatched++;
                    continue;
                }
                // The bulb a little out from the board (the entry's spot is the fixture's back, its forward out of the board)
                Quaternion turn = MapEditor.Rotation(e);
                Vector3 at = MapEditor.Pos(e) + turn * Vector3.forward * 0.03f;
                GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                ball.name = "KZ_BoxLight";
                Object.Destroy(ball.GetComponent<Collider>());
                ball.transform.SetParent(holder.transform, false);
                ball.transform.SetPositionAndRotation(at, turn);
                ball.transform.localScale = Vector3.one * 0.05f * (e.Scale > 0f ? e.Scale : 1f);
                var glass = new Material(shader) { color = Dark, name = "KZ_BoxLightGlass" };
                ball.GetComponent<Renderer>().sharedMaterial = glass;
                var lit = new GameObject("Light");
                lit.transform.SetParent(ball.transform, false);
                lit.transform.position = at + turn * Vector3.forward * 0.05f;
                Light light = lit.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = Green;
                light.range = 0.6f;
                light.intensity = 1.5f;
                light.shadows = LightShadows.None;
                light.enabled = false;
                _current._bulbs.Add(new Bulb { Spot = spot, Light = light, Glass = glass, At = at });
            }
            _current.UseMapBulbs();
            ZombiesDebug.Log($"box lights: {_current._bulbs.Count}" + (unmatched > 0 ? $" ({unmatched} without a box spot left out)" : ""));
        }

        private const string MapBulbWord = "box_light_bulb";

        // Each bulb takes the map's own bulb model nearest it (within 25 cm), if any, and hides its ball
        private void UseMapBulbs()
        {
            var found = new List<(Renderer r, int slot)>();
            foreach (Renderer r in FindObjectsOfType<Renderer>())
            {
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] != null && mats[i].name.Contains(MapBulbWord))
                    {
                        found.Add((r, i));
                        break;
                    }
            }
            if (found.Count == 0)
                return;
            int used = 0;
            foreach (Bulb b in _bulbs)
            {
                float best = 0.25f * 0.25f;
                foreach ((Renderer r, int slot) in found)
                {
                    float d = r.bounds.SqrDistance(b.At);
                    if (d <= best)
                    {
                        best = d;
                        b.MapBulb = r;
                        b.Slot = slot;
                    }
                }
                if (b.MapBulb == null)
                    continue;
                b.MapOff = b.MapBulb.sharedMaterials[b.Slot];
                Renderer ball = b.Light != null ? b.Light.transform.parent.GetComponent<Renderer>() : null;
                if (ball != null)
                    ball.enabled = false;
                used++;
            }
            ZombiesDebug.Log($"box lights: {used} use the map's own bulbs");
        }

        public static void Clear()
        {
            if (_current != null)
            {
                foreach (Bulb b in _current._bulbs)
                {
                    SetMapBulb(b, false);
                    if (b.Glass != null)
                        Object.Destroy(b.Glass);
                }
                Object.Destroy(_current.gameObject);
            }
            _current = null;
        }

        private void Update()
        {
            MysteryBox box = MatchBoxSpots.Current?.Box;
            bool power = ZombiesMatch.PowerIsOn;
            bool flashing = power && box != null && box.Moving && !ZombiesPowerUps.FireSaleOn;
            bool reroll = flashing && Time.time >= _nextFlash;
            if (reroll)
                _nextFlash = Time.time + 0.06f + (float)Dice.NextDouble() * 0.12f;
            foreach (Bulb b in _bulbs)
            {
                bool on;
                if (!power || box == null)
                    on = false;
                else if (ZombiesPowerUps.FireSaleOn)
                    on = true;
                else if (flashing)
                    on = reroll ? Dice.NextDouble() < 0.45 : b.On;
                else
                    on = b.Spot == box.Spot;
                if (on == b.On)
                    continue;
                b.On = on;
                if (b.Light != null)
                    b.Light.enabled = on;
                if (b.Glass != null)
                    b.Glass.color = on ? Green : Dark;
                SetMapBulb(b, on);
            }
        }

        // The map's bulb glows (the ball's green unlit material in its slot) while lit, its own glass otherwise
        private static void SetMapBulb(Bulb b, bool on)
        {
            if (b.MapBulb == null || b.MapOff == null)
                return;
            Material[] mats = b.MapBulb.sharedMaterials;
            if (b.Slot >= mats.Length)
                return;
            Material want = on && b.Glass != null ? b.Glass : b.MapOff;
            if (mats[b.Slot] == want)
                return;
            mats[b.Slot] = want;
            b.MapBulb.sharedMaterials = mats;
        }
    }
}
