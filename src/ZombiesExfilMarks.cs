using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace KennerZombies
{
    /// <summary>
    /// Where the exfil is, shown in the world (user, 2026-12-12: "the doors to leave the foyer would have a light reddish
    /// tint ... when the hold is done and exfil is open the box of that area would show and show through the map a bit but
    /// not in the way"; other maps need it too, made with nothing but boxes):
    /// - While the area is held: every way out of the hold boxes has a soft red curtain, floor to lintel. The ways out are
    ///   found, not placed: along each hold box's sides, wherever the walkable floor (navmesh) carries on out of the boxes
    ///   with nothing between. A wall stops the floor at the side, so only doorways, arches and stair tops show. A curtain in
    ///   the middle of a room means a box side doesn't follow the walls (a map maker's hint). Barricade windows and blockers
    ///   are left out.
    /// - While the exfil is open: each exfil zone box glows green, brightest at its edges and on its floor, faintly through
    ///   walls from afar, fading to almost nothing close up or inside.
    /// - In the F8 map editor: both, always, so a map maker sees what players will.
    /// Local only: every game draws its own from the phase it already has.
    /// </summary>
    internal static class ZombiesExfilMarks
    {
        private const float Step = 0.25f, Probe = 0.6f;
        private static readonly Color Red = new Color(1f, 0.18f, 0.12f), Green = new Color(0.25f, 1f, 0.4f);

        private static int Solid => LayerMask.GetMask("Default", "HighPolyCollider", "LowPolyCollider", "Terrain");

        // The match's (or the editor's) built marks
        private static GameObject _curtains, _zones;
        private static Material _curtainMat, _throughMat, _directMat;
        private static float _curtainShown, _zoneShown;
        private static IEnumerator<bool> _job;
        private static List<List<Vector3>> _gaps;
        private static List<(Vector3 dir, List<Vector3> pts)> _found;
        private static List<MapEditor.Entry> _zoneBoxes = new List<MapEditor.Entry>();
        private static string _editorKey;
        private static float _editorChanged = -1f;

        /// <summary>A new match (or none): the marks go.</summary>
        public static void Clear()
        {
            _job = null;
            _gaps = null;
            _found = null;
            _editorKey = null;
            _curtainShown = _zoneShown = 0f;
            if (_curtains != null)
                Object.Destroy(_curtains);
            if (_zones != null)
                Object.Destroy(_zones);
            _curtains = _zones = null;
        }

        /// <summary>Each frame (ZombiesExfilHud).</summary>
        public static void Tick()
        {
            if (ZombiesNet.Headless)
                return;
            if (MapEditor.IsOpen)
            {
                TickEditor();
                return;
            }
            if (_editorKey != null)
                Clear();
            if (!ZombiesMatch.Active || !ZombiesExfil.Present)
            {
                if (_curtains != null || _zones != null || _job != null)
                    Clear();
                return;
            }
            var now = ZombiesExfil.Now;
            // The ways out worked out over a few frames (3 ms a frame) once the exfil can be called (round 14/15 on: the
            // navmesh long loaded), not at the lever
            if (now == ZombiesExfil.Phase.None || now == ZombiesExfil.Phase.Locked)
            {
                if (_curtains != null || _zones != null)
                    Show(0f, 0f, false);
                if (_gaps == null)
                    return;
            }
            if (_gaps == null && _job == null)
                _job = Find(ZombiesExfil.HoldBoxes.ToList(), ZombiesExfil.NotWaysOut.ToList()).GetEnumerator();
            if (_job != null)
            {
                Run(3f);
                if (_job != null)
                    return;
                Build(ZombiesExfil.ZoneBoxes.ToList());
            }
            float dt = Time.deltaTime;
            _curtainShown = Mathf.MoveTowards(_curtainShown, now == ZombiesExfil.Phase.Holding ? 1f : 0f, dt / 1.2f);
            _zoneShown = Mathf.MoveTowards(_zoneShown, now == ZombiesExfil.Phase.Open || now == ZombiesExfil.Phase.Closing ? 1f : 0f, dt / 1.2f);
            Show(_curtainShown, _zoneShown, now == ZombiesExfil.Phase.Closing);
        }

        // The editor: rebuilt half a second after the hold / zone boxes stop changing
        private static void TickEditor()
        {
            var placed = MapEditor.Placed;
            if (placed == null)
                return;
            var holds = placed.Where(e => e.Type == MapEditor.Kind.ExfilHold && e.Size != null && e.Size.Length >= 3).ToList();
            var zones = placed.Where(e => e.Type == MapEditor.Kind.ExfilZone && e.Size != null && e.Size.Length >= 3).ToList();
            var not = placed.Where(NotAWayOut).ToList();
            string key = string.Join("|", holds.Concat(zones).Concat(not).Select(e => $"{e.Type}{e.Position[0]:0.00},{e.Position[1]:0.00},{e.Position[2]:0.00},{e.Turn:0},{e.Size[0]:0.00},{e.Size[1]:0.00},{e.Size[2]:0.00}"));
            if (key != _editorKey)
            {
                _editorKey = key;
                _editorChanged = Time.unscaledTime;
            }
            if (_editorChanged >= 0f && Time.unscaledTime - _editorChanged > 0.5f)
            {
                _editorChanged = -1f;
                _job = Find(holds, not).GetEnumerator();
                while (_job != null)
                    Run(float.MaxValue);
                Build(zones);
            }
            Show(1f, 1f, false);
        }

        // ---------- The ways out ----------

        internal static bool NotAWayOut(MapEditor.Entry e) =>
            (e.Type == MapEditor.Kind.Window || e.Type == MapEditor.Kind.Blocker || e.Type == MapEditor.Kind.PlayAreaWall) && e.Size != null && e.Size.Length >= 3;

        private static void Run(float ms)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (_job != null && watch.Elapsed.TotalMilliseconds < ms)
                if (!_job.MoveNext())
                    _job = null;
        }

        private static bool In(MapEditor.Entry e, Vector3 p, float grow = 0f)
        {
            Vector3 l = Quaternion.Inverse(MapEditor.Rotation(e)) * (p - MapEditor.Pos(e));
            return Mathf.Abs(l.x) <= e.Size[0] * 0.5f + grow && Mathf.Abs(l.z) <= e.Size[2] * 0.5f + grow && l.y >= -0.5f - grow && l.y <= e.Size[1] + grow;
        }

        // Each floor (navmesh) on this spot between top and bottom, top first
        private static List<float> Floors(Vector3 at, float top, float bottom)
        {
            var ys = new List<float>();
            for (float y = top; y >= bottom; y -= 0.5f)
                if (NavMesh.SamplePosition(new Vector3(at.x, y, at.z), out NavMeshHit h, 0.6f, NavMesh.AllAreas)
                    && new Vector2(h.position.x - at.x, h.position.z - at.z).magnitude < 0.15f && !ys.Any(v => Mathf.Abs(v - h.position.y) < 1f))
                    ys.Add(h.position.y);
            return ys;
        }

        /// <summary>
        /// Along each hold box's four sides every 0.25 m, each floor there whose ground carries on 0.6 m out (not into another
        /// hold box) and 0.6 m in, with nothing between (a navmesh ray). Runs of those on one level are a way out. Yields
        /// after each sample.
        /// </summary>
        private static IEnumerable<bool> Find(List<MapEditor.Entry> holds, List<MapEditor.Entry> not)
        {
            _found = new List<(Vector3, List<Vector3>)>();
            foreach (MapEditor.Entry m in holds)
            {
                Quaternion r = MapEditor.Rotation(m);
                Vector3 o = MapEditor.Pos(m);
                for (int side = 0; side < 4; side++)
                {
                    Vector3 outward = side == 0 ? Vector3.right : side == 1 ? Vector3.forward : side == 2 ? Vector3.left : Vector3.back;
                    Vector3 along = Vector3.Cross(Vector3.up, outward);
                    float half = side % 2 == 0 ? m.Size[2] * 0.5f : m.Size[0] * 0.5f, reach = side % 2 == 0 ? m.Size[0] * 0.5f : m.Size[2] * 0.5f;
                    Vector3 wout = r * outward;
                    var open = new List<List<Vector3>>();
                    for (float t = -half; t <= half + 0.001f; t += Step)
                    {
                        Vector3 wp = o + r * (outward * reach + along * t);
                        var next = new List<List<Vector3>>();
                        foreach (float y in Floors(wp, o.y + m.Size[1], o.y - 0.5f))
                        {
                            Vector3 at = new Vector3(wp.x, y, wp.z);
                            Vector3 inside = at - wout * Probe, outside = at + wout * Probe;
                            if (holds.Any(h => h != m && In(h, outside + Vector3.up * 0.3f)))
                                continue;
                            if (!NavMesh.SamplePosition(inside, out NavMeshHit hi, 0.5f, NavMesh.AllAreas) || !NavMesh.SamplePosition(outside, out NavMeshHit ho, 0.5f, NavMesh.AllAreas))
                                continue;
                            if (Mathf.Abs(ho.position.y - y) > 0.7f || Mathf.Abs(hi.position.y - y) > 0.7f || NavMesh.Raycast(hi.position, ho.position, out _, NavMesh.AllAreas))
                                continue;
                            var run = open.FirstOrDefault(g => Mathf.Abs(g[g.Count - 1].y - y) < 0.7f);
                            if (run == null)
                            {
                                run = new List<Vector3>();
                                _found.Add((wout, run));
                            }
                            open.Remove(run);
                            run.Add(at);
                            next.Add(run);
                        }
                        open = next;
                        yield return true;
                    }
                }
            }
            _gaps = new List<List<Vector3>>();
            foreach (var (dir, pts) in _found)
            {
                if (pts.Count < 2)
                    continue;
                Vector3 mid = pts[pts.Count / 2];
                if (not.Any(e => In(e, mid + Vector3.up * 0.5f, 0.75f)))
                    continue;
                _gaps.Add(pts);
            }
        }

        // ---------- The look ----------

        private static void Materials()
        {
            if (_curtainMat == null)
            {
                Shader add = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                _curtainMat = new Material(add) { name = "zm_exfil_curtain", renderQueue = 3100 };
                _curtainMat.mainTexture = CurtainTexture();
            }
            if (_throughMat == null)
            {
                Shader col = Shader.Find("Hidden/Internal-Colored");
                _throughMat = Colored(col, UnityEngine.Rendering.CompareFunction.Always, "zm_exfil_zone_through");
                _directMat = Colored(col, UnityEngine.Rendering.CompareFunction.LessEqual, "zm_exfil_zone");
            }
        }

        private static Material Colored(Shader s, UnityEngine.Rendering.CompareFunction z, string name)
        {
            var m = new Material(s) { name = name, hideFlags = HideFlags.HideAndDontSave, renderQueue = 3150 };
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
            m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            m.SetInt("_ZWrite", 0);
            m.SetInt("_ZTest", (int)z);
            return m;
        }

        // Soft at its two ends and its top, faint upright streaks
        private static Texture2D CurtainTexture()
        {
            const int w = 64, h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "zm_exfil_curtain" };
            var rng = new System.Random(115);
            float[] streak = Enumerable.Range(0, w).Select(_ => 0.75f + 0.25f * (float)rng.NextDouble()).ToArray();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = x / (w - 1f), v = y / (h - 1f);
                    float ends = Mathf.SmoothStep(0f, 1f, Mathf.Min(u, 1f - u) / 0.12f);
                    float up = Mathf.Pow(1f - v, 1.6f) * 0.85f + (v < 0.04f ? 0.6f : 0f);
                    float a = Mathf.Clamp01(ends * up * streak[x]);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            tex.Apply();
            return tex;
        }

        private static void Build(List<MapEditor.Entry> zones)
        {
            Materials();
            if (_curtains != null)
                Object.Destroy(_curtains);
            if (_zones != null)
                Object.Destroy(_zones);
            _curtains = new GameObject("[Exfil ways out]");
            _zones = new GameObject("[Exfil zones]");
            int n = 0;
            foreach (List<Vector3> gap in _gaps ?? new List<List<Vector3>>())
            {
                var mesh = Curtain(gap);
                if (mesh == null)
                    continue;
                var go = new GameObject("way out " + ++n);
                go.transform.SetParent(_curtains.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _curtainMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            _zoneBoxes = zones;
            foreach (MapEditor.Entry z in zones)
            {
                var mesh = ZoneMesh(z);
                foreach (var mat in new[] { _throughMat, _directMat })
                {
                    var go = new GameObject(mat.name);
                    go.transform.SetParent(_zones.transform, false);
                    go.transform.SetPositionAndRotation(MapEditor.Pos(z), Quaternion.Euler(0f, z.Turn, 0f));
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = mat;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                }
            }
            if (!MapEditor.IsOpen && ZombiesDebug.On)
                ZombiesPlugin.Log.LogInfo($"[exfil] {n} ways out tinted, {zones.Count} exit zone(s)");
        }

        // The curtain over one way out: a sheet from the floor up to the lintel (a ray up, 1.4 to 3.2 m), past each end by
        // half a step, with a brighter strip along the floor
        private static Mesh Curtain(List<Vector3> pts)
        {
            if (pts.Count < 2)
                return null;
            Vector3 run = (pts[pts.Count - 1] - pts[0]);
            run.y = 0f;
            if (run.sqrMagnitude < 0.01f)
                return null;
            run.Normalize();
            var line = new List<Vector3> { pts[0] - run * Step * 0.5f };
            line.AddRange(pts);
            line.Add(pts[pts.Count - 1] + run * Step * 0.5f);
            var heights = line.Select(p => Physics.Raycast(p + Vector3.up * 0.3f, Vector3.up, out RaycastHit hit, 3.2f, Solid, QueryTriggerInteraction.Ignore)
                ? Mathf.Max(1.4f, hit.distance + 0.25f) : 3.2f).ToList();
            // A lintel is one height: each the lowest of it and its neighbours
            var smooth = heights.Select((h, i) => Mathf.Min(h, heights[Mathf.Max(0, i - 1)], heights[Mathf.Min(heights.Count - 1, i + 1)])).ToList();
            float total = 0f;
            var along = new List<float> { 0f };
            for (int i = 1; i < line.Count; i++)
                along.Add(total += Vector3.Distance(Flat(line[i - 1]), Flat(line[i])));
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var col = new List<Color>();
            var tri = new List<int>();
            for (int i = 0; i < line.Count; i++)
            {
                float u = total > 0f ? along[i] / total : 0f;
                v.Add(line[i] + Vector3.up * 0.02f);
                v.Add(line[i] + Vector3.up * smooth[i]);
                uv.Add(new Vector2(u, 0f));
                uv.Add(new Vector2(u, 1f));
                col.Add(Color.white);
                col.Add(Color.white);
                if (i > 0)
                {
                    int a = (i - 1) * 2;
                    tri.AddRange(new[] { a, a + 1, a + 3, a, a + 3, a + 2 });
                }
            }
            var mesh = new Mesh { name = "zm_exfil_way_out" };
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetColors(col);
            mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Vector3 Flat(Vector3 p) => new Vector3(p.x, 0f, p.z);

        // A zone box: its four sides and its floor, each a 4 x 4 grid: bright at its rim, faint inside, the sides fading
        // upward. Local to the box (its spot is its floor's middle)
        private static Mesh ZoneMesh(MapEditor.Entry z)
        {
            float w = z.Size[0], h = Mathf.Min(z.Size[1], 3f), d = z.Size[2];
            Vector3 c0 = new Vector3(-w / 2, 0.03f, -d / 2), c1 = new Vector3(w / 2, 0.03f, -d / 2), c2 = new Vector3(w / 2, 0.03f, d / 2), c3 = new Vector3(-w / 2, 0.03f, d / 2);
            Vector3 up = Vector3.up * h;
            var v = new List<Vector3>();
            var col = new List<Color>();
            var tri = new List<int>();
            void Face(Vector3 o, Vector3 a, Vector3 b, bool side)
            {
                float ea = Mathf.Min(0.3f, a.magnitude * 0.2f) / a.magnitude, eb = Mathf.Min(0.3f, b.magnitude * 0.2f) / b.magnitude;
                float[] us = { 0f, ea, 1f - ea, 1f }, ws = { 0f, eb, 1f - eb, 1f };
                int start = v.Count;
                for (int j = 0; j < 4; j++)
                    for (int i = 0; i < 4; i++)
                    {
                        v.Add(o + a * us[i] + b * ws[j]);
                        bool rim = i == 0 || i == 3 || j == 0 || j == 3;
                        float alpha = rim ? 1f : 0.1f;
                        if (side)
                            alpha *= Mathf.Lerp(1f, 0.2f, ws[j]);
                        col.Add(new Color(1f, 1f, 1f, alpha));
                    }
                for (int j = 0; j < 3; j++)
                    for (int i = 0; i < 3; i++)
                    {
                        int k = start + j * 4 + i;
                        tri.AddRange(new[] { k, k + 4, k + 5, k, k + 5, k + 1 });
                    }
            }
            Face(c0, c1 - c0, up, true);
            Face(c1, c2 - c1, up, true);
            Face(c2, c3 - c2, up, true);
            Face(c3, c0 - c3, up, true);
            Face(c0, c1 - c0, c3 - c0, false);
            var mesh = new Mesh { name = "zm_exfil_zone" };
            mesh.SetVertices(v);
            mesh.SetColors(col);
            mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // ---------- Each frame ----------

        private static void Show(float curtains, float zones, bool closing)
        {
            if (_curtains != null)
            {
                bool on = curtains > 0.001f;
                if (_curtains.activeSelf != on)
                    _curtains.SetActive(on);
                if (on)
                {
                    float breathe = 0.8f + 0.2f * Mathf.Sin(Time.time * 1.6f);
                    _curtainMat.SetColor("_TintColor", new Color(Red.r, Red.g, Red.b, 0.26f * curtains * breathe));
                }
            }
            if (_zones != null)
            {
                bool on = zones > 0.001f;
                if (_zones.activeSelf != on)
                    _zones.SetActive(on);
                if (on)
                {
                    Camera cam = Camera.main;
                    Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
                    // Near or inside: almost gone, so it's never in the way; far: seen faintly through the walls
                    float d = 99f;
                    for (int i = 0; i < _zoneBoxes.Count; i++)
                        d = Mathf.Min(d, Distance(_zoneBoxes[i], eye));
                    float pulse = closing ? 0.7f + 0.3f * Mathf.Sin(Time.time * 7f) : 0.9f + 0.1f * Mathf.Sin(Time.time * 2f);
                    float direct = Mathf.Lerp(0.18f, 0.75f, Mathf.InverseLerp(1f, 10f, d)) * zones * pulse;
                    float through = 0.3f * Mathf.InverseLerp(4f, 14f, d) * zones * pulse;
                    _directMat.SetColor("_Color", new Color(Green.r, Green.g, Green.b, direct));
                    _throughMat.SetColor("_Color", new Color(Green.r, Green.g, Green.b, through));
                }
            }
        }

        // From the eye to the nearest point of a zone box (0 inside)
        private static float Distance(MapEditor.Entry z, Vector3 p)
        {
            Vector3 l = Quaternion.Inverse(Quaternion.Euler(0f, z.Turn, 0f)) * (p - MapEditor.Pos(z));
            Vector3 q = new Vector3(Mathf.Clamp(l.x, -z.Size[0] / 2, z.Size[0] / 2), Mathf.Clamp(l.y, 0f, z.Size[1]), Mathf.Clamp(l.z, -z.Size[2] / 2, z.Size[2] / 2));
            return Vector3.Distance(l, q);
        }
    }
}
