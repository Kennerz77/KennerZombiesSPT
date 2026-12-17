using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies map's own ambience emitters that need more than a looping AudioSource (the Map Kit's BO3 import makes them
    /// from the map's script_structs, as BO3's ambience script plays them; user, 2026-12-05: Kino's ambience "from bo3 exactly"):
    ///   "[Random min max] name": one of its child AudioSources (the sound's variants) plays there, every min..max seconds
    ///   after the last one ends (BO3's script_label "random": ravens, wind howls, metal clangs, whispers);
    ///   "[Line] name": its looping AudioSource slides along the line from its child "A" to its child "B", staying at the
    ///   point nearest the player (BO3's "line_emitter": the alley's wind, water in the pipes).
    /// Looping "[Loop]" sources play by themselves; "[Power]" ones are PowerLights'.
    /// Every one of them (and the "[Power]" hums) follows F12 "Map sounds". BO3 places the same sound many times over (Kino: 13 spark spawners every
    /// 0.3-1 s, 10 metal clangs every 1-6 s, 12 wind howls), and played as separate timers they ran on top of each other
    /// without a break (user, 2026-12-07: "space them out a bit too theyre constant"): the emitters of one sound share one
    /// timer, the one played picked among those in earshot, and the waits are stretched (Spacing, never under MinGap).
    /// </summary>
    internal class MapAmbience : MonoBehaviour
    {
        private class RandomEmitter
        {
            public List<AudioSource[]> Places = new List<AudioSource[]>();
            public float Min, Max, Next;
        }

        // 2 and 4 went too far the other way (user, 2026-12-07: "kino ambience is still too quiet and rarer now")
        private const float Spacing = 1.4f, MinGap = 2.5f, SpreadAbove = 3f;

        // The map's own placed sounds a bit up (user, 2026-12-07: "ambience i can hear but its still a bit quiet"); not the
        // "[Power]" ones (the theatre's music, the hums), which the map sets as wanted
        private const float Louder = 1.5f;

        // Every source this drives, with the volume the map gave it (scaled by F12 "Map sounds")
        private readonly List<KeyValuePair<AudioSource, float>> _volumes = new List<KeyValuePair<AudioSource, float>>();
        private float _volumeWas = -1f;

        private class LineEmitter
        {
            public AudioSource Source;
            public Vector3 A, B;
        }

        private readonly List<RandomEmitter> _randoms = new List<RandomEmitter>();
        private readonly List<LineEmitter> _lines = new List<LineEmitter>();
        private string _location;

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location != _location)
            {
                _location = location;
                Scan(location);
            }
            if (_randoms.Count == 0 && _lines.Count == 0 && _volumes.Count == 0)
                return;
            float volume = ZombiesSounds.Volume(ZombiesSounds.Group.MapSounds);
            if (!Mathf.Approximately(volume, _volumeWas))
            {
                _volumeWas = volume;
                foreach (KeyValuePair<AudioSource, float> kv in _volumes)
                    if (kv.Key != null)
                        kv.Key.volume = (_louder.Contains(kv.Key) ? Mathf.Min(1f, kv.Value * Louder) : kv.Value) * volume;
            }
            Camera cam = Camera.main;
            if (cam == null)
                return;
            Vector3 ear = cam.transform.position;
            float now = Time.time;
            foreach (RandomEmitter r in _randoms)
            {
                if (now < r.Next)
                    continue;
                AudioSource[] place = Pick(r, ear);
                AudioSource v = place[Random.Range(0, place.Length)];
                float length = 0f;
                if (v != null && v.clip != null)
                {
                    v.Play();
                    length = v.clip.length;
                }
                r.Next = now + length + Random.Range(r.Min, r.Max);
            }
            foreach (LineEmitter l in _lines)
            {
                if (l.Source == null)
                    continue;
                Vector3 ab = l.B - l.A;
                float t = ab.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector3.Dot(ear - l.A, ab) / ab.sqrMagnitude) : 0f;
                l.Source.transform.position = l.A + ab * t;
            }
        }

        // One of the sound's places, among those that can be heard from here (any when none can)
        private static AudioSource[] Pick(RandomEmitter r, Vector3 ear)
        {
            int heard = 0;
            AudioSource[] chosen = null;
            foreach (AudioSource[] place in r.Places)
            {
                AudioSource first = place[0];
                if (first == null || (first.transform.position - ear).sqrMagnitude > first.maxDistance * first.maxDistance)
                    continue;
                if (Random.Range(0, ++heard) == 0)
                    chosen = place;
            }
            return chosen ?? r.Places[Random.Range(0, r.Places.Count)];
        }

        // "[Random 5 20] amb_wind_howl_3" -> "amb_wind_howl"
        private static string SoundOf(string name, int close)
        {
            string s = name.Substring(close + 1).Trim();
            int end = s.Length;
            while (end > 0 && char.IsDigit(s[end - 1]))
                end--;
            return end > 0 && end < s.Length && s[end - 1] == '_' ? s.Substring(0, end - 1) : s;
        }

        private readonly HashSet<AudioSource> _louder = new HashSet<AudioSource>();

        private void Keep(AudioSource s, bool louder = true)
        {
            if (s == null)
                return;
            _volumes.Add(new KeyValuePair<AudioSource, float>(s, s.volume));
            if (louder)
                _louder.Add(s);
        }

        private void Scan(string location)
        {
            foreach (KeyValuePair<AudioSource, float> kv in _volumes)
                if (kv.Key != null)
                    kv.Key.volume = kv.Value;
            _volumes.Clear();
            _louder.Clear();
            _volumeWas = -1f;
            _randoms.Clear();
            _lines.Clear();
            var bySound = new Dictionary<string, RandomEmitter>();
            if (location == null || !ZombiesMaps.Is(location) || ZombiesNet.Headless)
                return;
            foreach (Transform t in FindObjectsOfType<Transform>())
            {
                string n = t.name;
                if (n.StartsWith("[Random "))
                {
                    // "[Random 5 20] amb_wind_howl"
                    int close = n.IndexOf(']');
                    string[] w = close > 0 ? n.Substring(8, close - 8).Split(' ') : new string[0];
                    if (w.Length < 2 || !float.TryParse(w[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float min) ||
                        !float.TryParse(w[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float max))
                        continue;
                    AudioSource[] variants = t.GetComponentsInChildren<AudioSource>(true);
                    if (variants.Length == 0)
                        continue;
                    foreach (AudioSource v in variants)
                    {
                        v.playOnAwake = false;
                        v.loop = false;
                        Keep(v);
                    }
                    string sound = SoundOf(n, close);
                    if (!bySound.TryGetValue(sound, out RandomEmitter r))
                    {
                        // BO3's wait, stretched (a "12 4" is read as 4..12)
                        float lo = Mathf.Max(MinGap, Mathf.Min(min, max) * Spacing), hi = Mathf.Max(lo + SpreadAbove, Mathf.Max(min, max) * Spacing);
                        r = new RandomEmitter { Min = lo, Max = hi, Next = Time.time + Random.Range(0f, hi) };
                        bySound[sound] = r;
                        _randoms.Add(r);
                    }
                    r.Places.Add(variants);
                }
                else if (n.StartsWith("[Loop]") || n.StartsWith("[Power]"))
                {
                    foreach (AudioSource v in t.GetComponents<AudioSource>())
                        Keep(v, n.StartsWith("[Loop]"));
                }
                else if (n.StartsWith("[Line]"))
                {
                    AudioSource s = t.GetComponent<AudioSource>();
                    Transform a = t.Find("A"), b = t.Find("B");
                    if (s == null || a == null || b == null)
                        continue;
                    // Kept as they stand now: moving the source moves its children too
                    _lines.Add(new LineEmitter { Source = s, A = a.position, B = b.position });
                    Keep(s);
                    if (!s.isPlaying)
                        s.Play();
                }
            }
            if (_randoms.Count + _lines.Count > 0)
                ZombiesPlugin.Log.LogInfo($"Map ambience: {bySound.Count} random sound(s) over {_randoms.Sum(r => r.Places.Count)} place(s), {_lines.Count} line emitter(s)");
        }
    }
}
