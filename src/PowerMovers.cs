using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies map's pieces that come to life when the power comes on (user, 2026-12-05: Kino's theatre "when power is
    /// turned on the projector screen comes down and the curtains open everything comes to life"). The map names them:
    ///   "[Power Move x y z seconds] name": slides by (x, y, z) metres, in world space, over the seconds (the screen coming down);
    ///   "[Power Morph seconds] name": its SkinnedMeshRenderers play their blend shapes in order over the seconds, each shape
    ///   one step of a baked animation, the mesh's rest pose the first (the curtains opening);
    ///   "[Power Hide] name": gone when the power is on (a closed curtain's blocking box);
    ///   "[Power Show] name": hidden until the power is on (a teleporter's sparks);
    ///   "[Power Once] name": its AudioSource plays once as the power comes on (the curtains' and the screen's sounds).
    /// PowerLights drives it: the power coming on plays them, a match that starts powered (or a late join) sets them open
    /// at once, the power going off (the dev toggle) puts them back.
    /// </summary>
    internal class PowerMovers : MonoBehaviour
    {
        private class Mover
        {
            public Transform T;
            public Vector3 From, Offset;
            public float Seconds;
        }

        private class Morph
        {
            public SkinnedMeshRenderer[] Meshes;
            public float Seconds;
        }

        private static PowerMovers _instance;

        private readonly List<Mover> _moves = new List<Mover>();
        private readonly List<Morph> _morphs = new List<Morph>();
        private readonly List<GameObject> _hides = new List<GameObject>();
        private readonly List<GameObject> _shows = new List<GameObject>();
        private readonly List<AudioSource> _once = new List<AudioSource>();

        public static int Count => _instance == null ? 0
            : _instance._moves.Count + _instance._morphs.Count + _instance._hides.Count + _instance._shows.Count + _instance._once.Count;

        private void Awake() => _instance = this;

        /// <summary>The map's power pieces, found again for a new location (all set as the power is off).</summary>
        public static void Scan()
        {
            if (_instance == null)
                return;
            PowerMovers m = _instance;
            m.StopAllCoroutines();
            m._moves.Clear();
            m._morphs.Clear();
            m._hides.Clear();
            m._shows.Clear();
            m._once.Clear();
            foreach (Transform t in FindObjectsOfType<Transform>(true))
            {
                string n = t.name;
                if (!n.StartsWith("[Power ") || t.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                int close = n.IndexOf(']');
                if (close < 0)
                    continue;
                string[] w = n.Substring(7, close - 7).Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0)
                    continue;
                switch (w[0])
                {
                    case "Move" when w.Length >= 5 && Num(w[1], out float x) && Num(w[2], out float y) && Num(w[3], out float z) && Num(w[4], out float s):
                        m._moves.Add(new Mover { T = t, From = t.position, Offset = new Vector3(x, y, z), Seconds = Mathf.Max(0.01f, s) });
                        break;
                    case "Morph" when w.Length >= 2 && Num(w[1], out float ms):
                        SkinnedMeshRenderer[] meshes = t.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                        foreach (SkinnedMeshRenderer r in meshes)
                            r.updateWhenOffscreen = true;   // its bounds don't follow the shapes
                        if (meshes.Length > 0)
                            m._morphs.Add(new Morph { Meshes = meshes, Seconds = Mathf.Max(0.01f, ms) });
                        break;
                    case "Hide":
                        m._hides.Add(t.gameObject);
                        break;
                    case "Show":
                        m._shows.Add(t.gameObject);
                        break;
                    case "Once":
                        AudioSource a = t.GetComponent<AudioSource>();
                        if (a != null)
                        {
                            a.playOnAwake = false;
                            a.loop = false;
                            a.Stop();
                            m._once.Add(a);
                        }
                        break;
                }
            }
            Set(0f);
            if (Count > 0)
                ZombiesPlugin.Log.LogInfo($"Power pieces: {m._moves.Count} move, {m._morphs.Count} morph, {m._hides.Count} hide, {m._shows.Count} show, {m._once.Count} sound(s)");
        }

        /// <summary>The power comes on: the pieces play (or are set at their end at once).</summary>
        public static void On(bool instant)
        {
            if (_instance == null || Count == 0)
                return;
            _instance.StopAllCoroutines();
            if (instant)
            {
                Set(1f);
                return;
            }
            foreach (AudioSource a in _instance._once)
                if (a != null)
                    a.Play();
            _instance.StartCoroutine(_instance.Play());
        }

        /// <summary>The power goes off (the dev toggle): everything back as it was.</summary>
        public static void Off()
        {
            if (_instance == null)
                return;
            _instance.StopAllCoroutines();
            foreach (AudioSource a in _instance._once)
                if (a != null)
                    a.Stop();
            Set(0f);
        }

        private IEnumerator Play()
        {
            foreach (GameObject g in _hides)
                if (g != null)
                    g.SetActive(false);
            foreach (GameObject g in _shows)
                if (g != null)
                    g.SetActive(true);
            float longest = 0f;
            foreach (Mover v in _moves)
                longest = Mathf.Max(longest, v.Seconds);
            foreach (Morph v in _morphs)
                longest = Mathf.Max(longest, v.Seconds);
            for (float t = 0f; t < longest; t += Time.deltaTime)
            {
                Progress(t);
                yield return null;
            }
            Progress(float.MaxValue);
        }

        // Every piece at its own point, t seconds after the power came on
        private void Progress(float t)
        {
            foreach (Mover v in _moves)
                if (v.T != null)
                    v.T.position = v.From + v.Offset * Mathf.Clamp01(t / v.Seconds);
            foreach (Morph v in _morphs)
                Shape(v, Mathf.Clamp01(t / v.Seconds));
        }

        // All pieces at one point: 0 as the power is off, 1 as it is on
        private static void Set(float f)
        {
            PowerMovers m = _instance;
            foreach (GameObject g in m._hides)
                if (g != null)
                    g.SetActive(f < 1f);
            foreach (GameObject g in m._shows)
                if (g != null)
                    g.SetActive(f >= 1f);
            foreach (Mover v in m._moves)
                if (v.T != null)
                    v.T.position = v.From + v.Offset * f;
            foreach (Morph v in m._morphs)
                Shape(v, f);
        }

        // The baked animation at fraction f: between the two shapes either side of it (shape i is step i + 1; step 0 is the rest pose)
        private static void Shape(Morph v, float f)
        {
            foreach (SkinnedMeshRenderer r in v.Meshes)
            {
                if (r == null || r.sharedMesh == null)
                    continue;
                int n = r.sharedMesh.blendShapeCount;
                if (n == 0)
                    continue;
                float at = f * n;
                int step = Mathf.Min(Mathf.FloorToInt(at), n);
                float frac = step >= n ? 0f : at - step;
                for (int i = 0; i < n; i++)
                {
                    float w = 0f;
                    if (i == step - 1)
                        w = 1f - frac;
                    else if (i == step)
                        w = frac;
                    // A shape is whole at its last frame's weight: 100 from Unity's own importers, 1 from glTF morph targets
                    // (Kino's curtains: weighted 100 they flew a hundred times their move away, 2026-12-05)
                    float full = r.sharedMesh.GetBlendShapeFrameWeight(i, r.sharedMesh.GetBlendShapeFrameCount(i) - 1);
                    r.SetBlendShapeWeight(i, w * full);
                }
            }
        }

        private static bool Num(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }
}
