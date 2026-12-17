using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The original's zones in a zombies match: the layout's Zone boxes (F8), numbered. Zones 1 and 2 are where players start and
    /// are open from the start; any other opens when a door or debris touching it is bought (or cleared by the power).
    /// Zombie spawns in a closed zone never spawn: that's how the game knows nobody has been there yet. ZoneAt tells
    /// which zone a point is in (0: none).
    /// Active zones (the original's, user 2026-12-12: "a player running across the map then waiting for zombies for ages
    /// and then going back to find barriers all ripped off"): the zones players are in, and the open zones touching them
    /// (zones whose boxes or outlines come within 0.75 m of each other: on Kino exactly the pairs its doors join).
    /// Zombies spawn only there; ones left in other zones are taken away and come again there (ZombiesRounds).
    /// </summary>
    internal static class ZombiesZones
    {
        private class Zone
        {
            public int Id;
            public Vector3 Centre;
            public Quaternion Rotation;
            public Vector3 Half;

            public bool Contains(Vector3 p, float margin = 0f)
            {
                Vector3 local = Quaternion.Inverse(Rotation) * (p - Centre);
                return Mathf.Abs(local.x) <= Half.x + margin && Mathf.Abs(local.y) <= Half.y + margin && Mathf.Abs(local.z) <= Half.z + margin;
            }
        }

        public static readonly int[] StartZones = { 1, 2 };
        private static readonly List<Zone> Zones = new List<Zone>();
        private static readonly HashSet<int> Open = new HashSet<int>();

        private static readonly List<MapEditor.ZoneShape> Shapes = new List<MapEditor.ZoneShape>();

        public static bool Any => Zones.Count > 0 || Shapes.Count > 0;

        public static void Build(IEnumerable<MapEditor.Entry> entries, IEnumerable<MapEditor.ZoneShape> shapes = null)
        {
            Zones.Clear();
            Shapes.Clear();
            Open.Clear();
            // Outlined zones (F8 "Zones"), as well as the older boxes
            if (shapes != null)
                Shapes.AddRange(shapes.Where(s => s != null && s.Points.Count >= 3));
            foreach (MapEditor.Entry e in entries.Where(e => e.Type == MapEditor.Kind.Zone && e.Size != null))
            {
                int.TryParse(e.What, out int id);
                Quaternion rot = MapEditor.Rotation(e);
                var half = new Vector3(e.Size[0], e.Size[1], e.Size[2]) * 0.5f;
                // A zone stands on its spot, like every sized thing
                Zones.Add(new Zone { Id = Mathf.Max(1, id), Rotation = rot, Half = half, Centre = MapEditor.Pos(e) + rot * Vector3.up * half.y });
            }
            foreach (int z in StartZones)
                Open.Add(z);
            BuildNeighbours();
            ZombiesPlugin.Log.LogInfo($"Zombies zones: {Zones.Select(z => z.Id).Concat(Shapes.Select(s => s.Id)).Distinct().Count()} zones ({Shapes.Count} outlines, {Zones.Count} boxes), open: {string.Join(", ", Open)}; touching: {string.Join(" ", Neighbours.SelectMany(kv => kv.Value.Where(o => o > kv.Key).Select(o => kv.Key + "-" + o)))}");
        }

        /// <summary>The middle of a zone's first box (its floor height), or none.</summary>
        public static Vector3? Middle(int zone)
        {
            MapEditor.ZoneShape shape = Shapes.FirstOrDefault(s => s.Id == zone);
            if (shape != null)
                return shape.Middle;
            Zone z = Zones.FirstOrDefault(x => x.Id == zone);
            return z == null ? (Vector3?)null : z.Centre - z.Rotation * Vector3.up * z.Half.y;
        }

        /// <summary>The zone a point is in (the first box holding it), or 0.</summary>
        public static int ZoneAt(Vector3 p) => Shapes.FirstOrDefault(s => s.Contains(p))?.Id ?? Zones.FirstOrDefault(z => z.Contains(p))?.Id ?? 0;

        /// <summary>
        /// Open. Outside every zone (0) is open only on a map without zones; on a map with zones it's never open (a
        /// zombie spawn there would spawn before anyone has been near it).
        /// </summary>
        public static bool IsOpen(int zone) => zone == 0 ? !Any : Open.Contains(zone);

        public static bool IsOpenAt(Vector3 p) => IsOpen(ZoneAt(p));

        /// <summary>A door or debris at this place was bought or cleared: every zone it touches opens.</summary>
        public static void OpenAround(Vector3 p, float reach = 2.5f)
        {
            foreach (int id in Zones.Where(z => z.Contains(p, reach)).Select(z => z.Id).Concat(Shapes.Where(s => s.Contains(p, reach)).Select(s => s.Id)))
                if (Open.Add(id))
                    ZombiesPlugin.Log.LogInfo($"Zombies zones: zone {id} open");
        }

        private const float TouchGap = 0.75f;
        private static readonly Dictionary<int, HashSet<int>> Neighbours = new Dictionary<int, HashSet<int>>();

        // Which zones touch: points over each box's faces (a 7 x 7 grid a face) and along each outline's edges (at its
        // floor, middle and top) tested against every other zone with TouchGap to spare. Once a match
        private static void BuildNeighbours()
        {
            Neighbours.Clear();
            var parts = new List<(int id, IEnumerable<Vector3> points)>();
            foreach (Zone z in Zones)
                parts.Add((z.Id, BoxPoints(z)));
            foreach (MapEditor.ZoneShape sh in Shapes)
                parts.Add((sh.Id, OutlinePoints(sh)));
            foreach (var a in parts)
                foreach (Vector3 p in a.points)
                {
                    foreach (Zone z in Zones)
                        if (z.Id != a.id && z.Contains(p, TouchGap))
                            Touch(a.id, z.Id);
                    foreach (MapEditor.ZoneShape sh in Shapes)
                        if (sh.Id != a.id && sh.Contains(p, TouchGap))
                            Touch(a.id, sh.Id);
                }
        }

        private static void Touch(int a, int b)
        {
            if (!Neighbours.TryGetValue(a, out var na)) Neighbours[a] = na = new HashSet<int>();
            if (!Neighbours.TryGetValue(b, out var nb)) Neighbours[b] = nb = new HashSet<int>();
            na.Add(b);
            nb.Add(a);
        }

        private static IEnumerable<Vector3> BoxPoints(Zone z)
        {
            for (int i = 0; i <= 6; i++)
                for (int j = 0; j <= 6; j++)
                    for (int k = 0; k <= 6; k++)
                    {
                        if (i != 0 && i != 6 && j != 0 && j != 6 && k != 0 && k != 6)
                            continue;
                        var u = new Vector3(i / 3f - 1f, j / 3f - 1f, k / 3f - 1f);
                        yield return z.Centre + z.Rotation * Vector3.Scale(u, z.Half);
                    }
        }

        private static IEnumerable<Vector3> OutlinePoints(MapEditor.ZoneShape sh)
        {
            float[] heights = { sh.Floor + 0.2f, (sh.Floor + sh.Top) * 0.5f, sh.Top - 0.2f };
            for (int i = 0; i < sh.Points.Count; i++)
            {
                float[] a = sh.Points[i], b = sh.Points[(i + 1) % sh.Points.Count];
                for (int t = 0; t <= 8; t++)
                    foreach (float y in heights)
                        yield return new Vector3(Mathf.Lerp(a[0], b[0], t / 8f), y, Mathf.Lerp(a[2], b[2], t / 8f));
            }
        }

        /// <summary>The zone a point is in, or the nearest one within reach (a player in a doorway between boxes).</summary>
        public static int ZoneNear(Vector3 p, float reach = 2f)
        {
            int z = ZoneAt(p);
            if (z != 0)
                return z;
            return Shapes.FirstOrDefault(s => s.Contains(p, reach))?.Id ?? Zones.FirstOrDefault(b => b.Contains(p, reach))?.Id ?? 0;
        }

        /// <summary>
        /// The active zones: each the players are in (or next to, in a doorway) and every open zone touching one of
        /// those. Empty on a map without zones, or with every player outside them.
        /// </summary>
        public static HashSet<int> Active(IEnumerable<Vector3> players)
        {
            var active = new HashSet<int>();
            if (!Any)
                return active;
            foreach (Vector3 p in players)
            {
                int z = ZoneNear(p);
                if (z == 0)
                    continue;
                active.Add(z);
                if (Neighbours.TryGetValue(z, out var next))
                    foreach (int n in next)
                        if (Open.Contains(n))
                            active.Add(n);
            }
            return active;
        }
    }
}
