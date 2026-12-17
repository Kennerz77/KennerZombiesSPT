using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Walls muffle the map's sounds. Unity's audio goes straight through geometry, so a zombies map's machines and ambience
    /// carried through walls at full strength (user, 2026-12-05: "i can hear the pap machine from the wall behind it",
    /// the knocking ambience heard from the main hall). Every 3D sound of the map scene (map emitters, the machines core
    /// places) is checked a few times a second with a line from the listener: behind a wall it fades to a third of its
    /// volume and loses its highs (a low-pass filter), and comes back as the line clears.
    /// Others may set a source's volume at any time (the F12 sliders do every frame): the volume it had before this
    /// changed it is kept as its base, and only the base times the muffle is written back.
    /// </summary>
    public class ZombiesOcclusion : MonoBehaviour
    {
        private const float Muffled = 0.35f;           // volume behind a wall
        private const float MuffledCutoff = 1400f;     // low-pass behind a wall (Hz)
        private const float OpenCutoff = 22000f;
        private const float FadeSpeed = 2.5f;          // muffle change per second
        private const float RescanEvery = 4f;          // new sources (the machines arrive after the map)
        private const float CheckEvery = 0.2f;         // each source's line checked this often
        private const float SourceClearance = 0.6f;    // the line stops this short of the source (its own model's colliders)

        private class Src
        {
            public AudioSource S;
            public AudioLowPassFilter Lp;
            public float Factor = 1f, Target = 1f, Base, LastSet = -1f, NextCheck;
        }

        private readonly List<Src> _sources = new List<Src>();
        private readonly HashSet<AudioSource> _known = new HashSet<AudioSource>();
        private string _location;
        private float _nextScan;
        private int _mask;

        private void Awake() => _mask = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location != _location)
            {
                _location = location;
                Clear();
            }
            if (location == null || !ZombiesMaps.Is(location) || ZombiesNet.Headless)
                return;
            if (Time.time >= _nextScan)
            {
                _nextScan = Time.time + RescanEvery;
                Scan();
            }
        }

        private void LateUpdate()
        {
            if (_sources.Count == 0)
                return;
            Camera cam = Camera.main;
            if (cam == null)
                return;
            Vector3 ear = cam.transform.position;
            float now = Time.time, step = Time.deltaTime * FadeSpeed;
            for (int i = _sources.Count - 1; i >= 0; i--)
            {
                Src s = _sources[i];
                if (s.S == null)
                {
                    _sources.RemoveAt(i);
                    continue;
                }
                if (!s.S.isActiveAndEnabled)
                    continue;
                if (now >= s.NextCheck)
                {
                    s.NextCheck = now + CheckEvery;
                    s.Target = Blocked(ear, s.S) ? Muffled : 1f;
                }
                // Someone else set the volume since: that is the new base
                if (Mathf.Abs(s.S.volume - s.LastSet) > 1e-4f)
                    s.Base = s.S.volume;
                if (s.Factor == 1f && s.Target == 1f)
                {
                    s.LastSet = s.S.volume;
                    continue;
                }
                s.Factor = Mathf.MoveTowards(s.Factor, s.Target, step);
                if (s.Lp == null)
                    s.Lp = s.S.GetComponent<AudioLowPassFilter>() ?? s.S.gameObject.AddComponent<AudioLowPassFilter>();
                s.Lp.cutoffFrequency = Mathf.Lerp(MuffledCutoff, OpenCutoff, Mathf.InverseLerp(Muffled, 1f, s.Factor));
                s.S.volume = s.Base * s.Factor;
                s.LastSet = s.S.volume;
            }
        }

        // A wall between the ear and the source (out of the source's reach counts as open: it's silent anyway)
        private bool Blocked(Vector3 ear, AudioSource a)
        {
            Vector3 to = a.transform.position - ear;
            float d = to.magnitude;
            if (d <= SourceClearance + 0.2f || d > a.maxDistance + 1f)
                return false;
            return Physics.Raycast(ear, to / d, d - SourceClearance, _mask, QueryTriggerInteraction.Ignore);
        }

        // The map scene's 3D sources, none on a player or a zombie (their steps and voices stay as EFT plays them)
        private void Scan()
        {
            foreach (AudioSource a in FindObjectsOfType<AudioSource>(true))
            {
                if (a == null || _known.Contains(a))
                    continue;
                _known.Add(a);
                if (a.spatialBlend < 0.5f || a.gameObject.scene.name == "DontDestroyOnLoad" || a.GetComponentInParent<Player>() != null)
                    continue;
                if (InTeleporter(a.transform))
                    continue;
                _sources.Add(new Src { S = a, Base = a.volume, LastSet = a.volume, NextCheck = Time.time + Random.value * CheckEvery });
            }
        }

        // A teleporter's own sounds sit inside its model: standing on the pad, the line to them crossed the pad's own
        // colliders and muffled the whole trip (user, 2026-12-11: "sounds the teleporter made are muffled")
        private static bool InTeleporter(Transform t)
        {
            // (also the map's own hum of the pad, "[Power] amb_teleporter_pad_on", which isn't under the pad: heard only
            // from the pad's opening, user 2026-12-12)
            if (t != null && t.name.IndexOf("teleporter", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            for (; t != null; t = t.parent)
                if (t.name.StartsWith("[Teleporter") || t.name == "KZ_Teleporters")
                    return true;
            return false;
        }

        private void Clear()
        {
            foreach (Src s in _sources)
                if (s.S != null)
                {
                    if (s.Factor != 1f)
                        s.S.volume = s.Base;
                    if (s.Lp != null)
                        s.Lp.cutoffFrequency = OpenCutoff;
                }
            _sources.Clear();
            _known.Clear();
        }
    }
}
