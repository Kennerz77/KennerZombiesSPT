using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The map's ambience bed: &lt;map&gt;_ambience.wav beside its layout (shipped with the map mod, like the lore picture),
    /// looped quietly under everything for the whole zombies match, fading in over a few seconds. Its volume is F12
    /// "2. Zombies sounds" > "Map ambience" (times the master). Loaded whole: the file is mono 24 kHz, about 30 MB
    /// decoded (streamed, and with the mp3's cover art left in, it came out 0 s long and silent). A rebuilt match
    /// (closing F8) keeps it playing; the raid ending stops it.
    /// A zone can have a bed of its own, &lt;map&gt;_ambience_&lt;zone number&gt;.wav beside it: played in that zone in the
    /// general one's place, the two crossfading as the player walks between zones (user, 2026-12-07: "it seems theres
    /// now a generic ambience rather than our location based one?"; Kino: the alley's wind, the crematorium's fires, the
    /// small rooms muffled, as BO3's ambient rooms are).
    /// </summary>
    internal static class ZombiesAmbience
    {
        private const float FadeInSeconds = 4f, CrossfadeSeconds = 2.5f;

        // zone number -> its bed (0: the general one)
        private static readonly Dictionary<int, AudioClip> _clips = new Dictionary<int, AudioClip>();
        private static string _clipsFor;
        private static GameObject _holder;
        private static string _playingFor;

        public static void Start(MonoBehaviour host, string location)
        {
            if (_holder != null && _playingFor == location)
                return;
            Stop();
            host.StartCoroutine(Play(location));
        }

        public static void Stop()
        {
            if (_holder != null)
                UnityEngine.Object.Destroy(_holder);
            _holder = null;
            _playingFor = null;
        }

        private static IEnumerator Play(string location)
        {
            if (_clipsFor != location)
            {
                foreach (AudioClip c in _clips.Values)
                    if (c != null)
                        UnityEngine.Object.Destroy(c);
                _clips.Clear();
                _clipsFor = location;
                string layout = MapEditor.FileFor(location);
                string dir = string.IsNullOrEmpty(layout) ? null : Path.GetDirectoryName(layout);
                if (dir != null && Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, location + "_ambience*.wav"))
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        string rest = name.Substring((location + "_ambience").Length);
                        int zone = 0;
                        if (rest.Length > 0 && !(rest[0] == '_' && int.TryParse(rest.Substring(1), out zone) && zone > 0))
                            continue;
                        AudioClip loaded = ZombiesWav.Load(dir, name);
                        if (loaded == null)
                            continue;
                        loaded.name = name;
                        _clips[zone] = loaded;
                    }
                if (!_clips.ContainsKey(0))
                {
                    ZombiesPlugin.Log.LogInfo($"Zombies ambience: none for {location} ({location}_ambience.wav beside its layout)");
                    yield break;
                }
            }
            if (!_clips.ContainsKey(0))
                yield break;
            // Only once the player is fully in: the kit on and the black loading screen fading
            while (ZombiesMatch.Active && !ZombiesMatch.LoadedIn)
                yield return null;
            // The match may have ended (or another started) while it loaded
            if (!ZombiesMatch.Active || _holder != null)
                yield break;
            _holder = new GameObject("Zombies_Ambience");
            UnityEngine.Object.DontDestroyOnLoad(_holder);
            var fader = _holder.AddComponent<Fader>();
            // The cached clips can have been remade since (EFT's audio reset): the old ones are gone and reading their
            // names threw at match start (2026-12-14). Each bed takes the live one and the cache keeps it.
            foreach (KeyValuePair<int, AudioClip> kv in _clips.ToList())
            {
                var go = new GameObject("Zombies_Ambience_" + kv.Key);
                go.transform.SetParent(_holder.transform, false);
                AudioSource s = go.AddComponent<AudioSource>();
                AudioClip clip = kv.Value;
                s.clip = ZombiesWav.Fresh(ref clip);
                _clips[kv.Key] = clip;
                s.loop = true;
                s.playOnAwake = false;
                ZombiesHeadAudio.Setup(s);
                s.priority = 32;
                s.volume = 0f;
                fader.Beds[kv.Key] = s;
            }
            _playingFor = location;
            fader.Beds[0].Play();
            string bedName = fader.Beds[0].clip != null ? fader.Beds[0].clip.name : location + "_ambience";
            ZombiesHeadAudio.Report(fader.Beds[0], bedName);
            // the lengths from the sources' fresh clips: the cached ones read 0 s once EFT's audio reset has emptied them
            ZombiesPlugin.Log.LogInfo($"Zombies ambience: {bedName} looping ({(fader.Beds[0].clip != null ? fader.Beds[0].clip.length : 0f) / 60f:0.0} min)"
                + (_clips.Count > 1 ? $", zone beds: {string.Join(", ", ZoneList(fader))}" : ""));
        }

        private static IEnumerable<string> ZoneList(Fader fader)
        {
            foreach (KeyValuePair<int, AudioSource> kv in fader.Beds)
                if (kv.Key != 0 && kv.Value != null && kv.Value.clip != null)
                    yield return $"{kv.Key} ({kv.Value.clip.length:0} s)";
        }

        // Fades in, crossfades to the zone's own bed, follows the F12 volume live
        private class Fader : MonoBehaviour
        {
            public readonly Dictionary<int, AudioSource> Beds = new Dictionary<int, AudioSource>();
            private readonly Dictionary<int, float> _level = new Dictionary<int, float>();
            private float _in, _nextZone;
            private int _want;

            private void Update()
            {
                _in = Mathf.MoveTowards(_in, 1f, Time.unscaledDeltaTime / FadeInSeconds);
                if (Time.unscaledTime >= _nextZone)
                {
                    _nextZone = Time.unscaledTime + 0.5f;
                    Camera cam = Camera.main;
                    int zone = cam != null ? ZombiesZones.ZoneAt(cam.transform.position) : 0;
                    // a zone without its own bed (or no zone: between boxes) keeps the one playing, so a doorway's gap
                    // doesn't flick back to the general bed and out again
                    if (Beds.ContainsKey(zone) && zone != 0)
                        _want = zone;
                    else if (zone != 0)
                        _want = 0;
                }
                float volume = ZombiesSounds.Volume(ZombiesSounds.Group.Ambience) * _in;
                foreach (KeyValuePair<int, AudioSource> kv in Beds)
                {
                    AudioSource s = kv.Value;
                    if (s == null)
                        continue;
                    _level.TryGetValue(kv.Key, out float l);
                    if (!_level.ContainsKey(kv.Key) && kv.Key == 0)
                        l = 1f;
                    l = Mathf.MoveTowards(l, kv.Key == _want ? 1f : 0f, Time.unscaledDeltaTime / CrossfadeSeconds);
                    _level[kv.Key] = l;
                    // equal-power crossfade
                    s.volume = Mathf.Sin(l * Mathf.PI * 0.5f) * volume;
                    if (l > 0f && !s.isPlaying)
                        s.Play();
                    else if (l <= 0f && s.isPlaying)
                        s.Stop();
                }
            }
        }
    }
}
