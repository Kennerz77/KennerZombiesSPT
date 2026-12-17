using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace KennerZombies
{
    /// <summary>
    /// The original's round presentation. Round 1: the number appears big in the middle of the screen with the round start music,
    /// holds, then glides up into its corner, shrinking as it goes. A round's last zombie dies: the round end music plays
    /// while the counter flashes, and the next round starts the moment it ends (ZombiesRounds waits the music's length),
    /// the start music cutting straight in as the counter goes up. Sounds: sounds/zm_roundstart.wav and zm_roundend.wav;
    /// volume F12 "2b. Zombies music" > "Round start and end music". A map's own round start music (&lt;map&gt;_roundstart.wav
    /// beside its layout, the kit's Round start music) plays instead; on a map that arrives by teleporter it also plays as
    /// the match fades in, as Kino's does (user, 2026-12-07), and round 1 then starts under it rather than playing it again.
    /// Round music sets (user, 2026-12-07: "make it on the map tool so players can insert their own or use some from a
    /// standard list"): the layout's RoundMusic names one of SPZombies' own sets, sounds/zm_rm_&lt;set&gt;_first.wav (round 1
    /// and the fade-in; else the first start), zm_rm_&lt;set&gt;_start_&lt;n&gt;.wav (the later rounds, one of them a round) and
    /// zm_rm_&lt;set&gt;_end_&lt;n&gt;.wav. A map's own files beside its layout come first: &lt;map&gt;_roundstart.wav (every round)
    /// or &lt;map&gt;_roundstart_&lt;n&gt;.wav (one of them a round), &lt;map&gt;_roundend.wav / _&lt;n&gt;.wav; then the set; then
    /// SPZombies' own. Which one a round gets is worked out from the round and the map, so every game of a match hears the
    /// same. The next round starts at most EndHolds after the end music begins (BO3 Kino: 12.0 s from its round end to the
    /// next round's start music, the user's walkthrough 1:31.1 to 1:43.1), the end's tail cut by the start.
    /// </summary>
    internal static class ZombiesRoundFx
    {
        private const float IntroHold = 2.2f, IntroGlide = 1.6f, IntroScale = 2.4f, FlashPeriod = 1.2f, BumpSeconds = 0.9f;
        public const float EndFallback = 8f;

        private static AudioClip _start, _end;
        // This map's music: its own files or its set's (null: SPZombies' own)
        private static AudioClip[] _starts, _ends;
        private static AudioClip _first;
        private static string _musicFor;
        public const float EndHolds = 12f;
        private static float _arrivedAt = -1f;
        // Round 1 starting this soon after the fade-in's music: under that music, not a second time
        private const float ArrivalCovers = 20f;
        private static AudioSource _source;
        private static bool _loading;
        private static float _introAt = -1f, _flashUntil = -1f, _bumpAt = -1f;
        private static bool _introDone;

        public static void Load(MonoBehaviour host)
        {
            if (_loading || (_start != null && _end != null))
                return;
            _loading = true;
            host.StartCoroutine(LoadClips());
        }

        public static void Clear()
        {
            _introAt = _flashUntil = _bumpAt = -1f;
            _introDone = false;
            _arrivedAt = -1f;
            _musicFor = null;   // read again: the layout may have changed (F8, a rebuilt match)
            if (_source != null)
                _source.Stop();
        }

        /// <summary>A round starts (host or client): the start music; round 1 also gets the big intro.</summary>
        public static void RoundStarted(int round)
        {
            // A rebuilt match (F8 closed) starts round 1 again: no intro or music a second time this raid
            if (round <= 1 && _introDone)
                return;
            ZombiesDogs.RoundStarted(round);
            // A hellhound round: the original's dog-round music, the announcer's "Fetch me their souls" 1 s in
            AudioClip dogs = ZombiesDogs.IsDogRound(round) ? ZombiesSounds.Clip("zm_dog_round_start") : null;
            if (dogs != null)
            {
                Play(dogs);
                ZombiesDogs.Souls();
            }
            else if (!(round <= 1 && _arrivedAt >= 0f && Time.time - _arrivedAt < ArrivalCovers))
                Play(StartFor(round) ?? ZombiesWav.Fresh(ref _start));
            _flashUntil = -1f;
            if (round <= 1)
            {
                _introAt = Time.time;
                _introDone = true;
            }
            else
                _bumpAt = Time.time;
        }

        /// <summary>
        /// The match fading in on a map that arrives by teleporter: its round start music now (Kino's spawn-in is its round
        /// start music, no teleport sound). False when the map has none of its own (the caller plays something else).
        /// </summary>
        public static bool Arrival()
        {
            AudioClip clip = MapStart();
            if (clip == null)
                return false;
            Play(clip);
            _arrivedAt = Time.time;
            return true;
        }

        /// <summary>How long the round-start music runs (s): no zombies until it's done (ZombiesRounds).</summary>
        public static float StartLength
        {
            get
            {
                if (ZombiesDogs.IsDogRound(ZombiesRounds.Round))
                    return ZombiesDogs.StartLength;
                AudioClip clip = StartFor(ZombiesRounds.Round) ?? _start;
                return clip != null ? clip.length : 0f;
            }
        }

        // The map's round 1 music (the fade-in's too), null when it has none of its own (no files, no set)
        private static AudioClip MapStart()
        {
            Resolve();
            if (_first != null)
                return ZombiesWav.Fresh(ref _first);
            return _starts != null && _starts.Length > 0 ? ZombiesWav.Fresh(ref _starts[0]) : null;
        }

        // A round's start music: round 1's, else one of the starts (the same on every game: from the round and the map)
        private static AudioClip StartFor(int round)
        {
            Resolve();
            if (round <= 1 || _starts == null || _starts.Length == 0)
                return MapStart();
            int i = Pick(round, _starts.Length);
            return ZombiesWav.Fresh(ref _starts[i]);
        }

        private static int Pick(int round, int count)
        {
            if (count <= 1)
                return 0;
            unchecked
            {
                uint h = (uint)(round * 7919) ^ (uint)(_musicFor ?? "").GetHashCode();
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (int)(h % (uint)count);
            }
        }

        // The map's music, loaded once per map: its own files beside the layout, else its set's from SPZombies' sounds
        private static void Resolve()
        {
            string location = ZombiesMatch.LocationHere;
            if (location == _musicFor)
                return;
            _musicFor = location;
            foreach (AudioClip[] old in new[] { _starts, _ends, new[] { _first } })
                if (old != null)
                    foreach (AudioClip c in old)
                        if (c != null)
                            UnityEngine.Object.Destroy(c);
            _starts = _ends = null;
            _first = null;
            if (location == null)
                return;
            string layout = MapEditor.FileFor(location);
            string dir = string.IsNullOrEmpty(layout) ? null : Path.GetDirectoryName(layout);
            string ours = Path.Combine(ZombiesPlugin.Dir, "sounds");
            string set = ZombiesMatch.RoundMusicHere;
            string setName = string.IsNullOrWhiteSpace(set) ? null : "zm_rm_" + set.Trim().ToLowerInvariant();
            // The map's own: one clip for every round, or numbered ones
            AudioClip[] own = Clips(dir, location + "_roundstart");
            if (own.Length > 0)
            {
                _starts = own;
                _first = own.Length == 1 ? null : LoadOne(dir, location + "_roundstart");
            }
            else if (setName != null)
            {
                _starts = Clips(ours, setName + "_start", numberedOnly: true);
                _first = LoadOne(ours, setName + "_first");
            }
            AudioClip[] ownEnds = Clips(dir, location + "_roundend");
            _ends = ownEnds.Length > 0 ? ownEnds : setName != null ? Clips(ours, setName + "_end", numberedOnly: true) : null;
            if (_starts != null && _starts.Length == 0)
                _starts = null;
            if (_ends != null && _ends.Length == 0)
                _ends = null;
            if (setName != null && _starts == null && _first == null && _ends == null)
                ZombiesPlugin.Log.LogWarning($"Zombies rounds: no round music set '{set}' (sounds/{setName}_start_0.wav...): SPZombies' own");
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: {location}'s music: {(own.Length > 0 ? "its own" : setName != null ? "set " + set : "SPZombies' own")}, "
                + $"{(_first != null ? "a round 1 start, " : "")}{_starts?.Length ?? 0} start(s), {(ownEnds.Length > 0 ? "its own " : "")}{_ends?.Length ?? 0} end(s)");
        }

        // name.wav, or name_0.wav, name_1.wav... (in order); numberedOnly: only the numbered
        private static AudioClip[] Clips(string dir, string name, bool numberedOnly = false)
        {
            var list = new System.Collections.Generic.List<AudioClip>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return list.ToArray();
            if (!numberedOnly && File.Exists(Path.Combine(dir, name + ".wav")))
            {
                AudioClip one = ZombiesWav.Load(dir, name);
                if (one != null)
                    list.Add(one);
            }
            for (int i = 0; i < 16; i++)
            {
                if (!File.Exists(Path.Combine(dir, $"{name}_{i}.wav")))
                {
                    if (i > 0)
                        break;
                    continue;
                }
                AudioClip c = ZombiesWav.Load(dir, $"{name}_{i}");
                if (c != null)
                    list.Add(c);
            }
            return list.ToArray();
        }

        private static AudioClip LoadOne(string dir, string name) =>
            !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, name + ".wav")) ? ZombiesWav.Load(dir, name) : null;

        /// <summary>
        /// A round's last zombie died: the end music and the flashing; returns how long until the next round. An end music
        /// as long as EndHolds or longer is cut by the next round's start at EndHolds; a shorter one plays out, then the
        /// pause between rounds (ZombiesRounds.RoundGap). The counter flashes the whole time, so it goes up with the start
        /// music. The pause used to come on top of the held end too: Kino's 16 s end ran on after the flashing stopped
        /// at 12 s and the number went up 3 s later (user, 2026-12-08: "round changing number is off sync with the sounds").
        /// </summary>
        public static float RoundEnded()
        {
            ZombiesVox.Say("round_end", 0.3f, 60f);
            Resolve();
            // A hellhound round's end: its own music (and the fog rolls out); the round before one: the fog rolls in
            AudioClip end = ZombiesDogs.RoundEnded(ZombiesRounds.Round) ? ZombiesSounds.Clip("zm_dog_round_end") : null;
            if (end == null)
                end = _ends != null ? ZombiesWav.Fresh(ref _ends[Pick(ZombiesRounds.Round + 1000, _ends.Length)]) : ZombiesWav.Fresh(ref _end);
            Play(end);
            float length = end != null ? end.length : EndFallback;
            float wait = length >= EndHolds ? EndHolds : length + Mathf.Max(0f, ZombiesRounds.RoundGap?.Value ?? 3f);
            _flashUntil = Time.time + wait;
            // A dog round next: its fog starts rolling in a few seconds before it (and its music) starts
            ZombiesDogs.FogAhead(ZombiesRounds.Round, wait);
            return wait;
        }

        /// <summary>Where the counter is right now: 0 = the corner, 1 = big in the middle (and how big).</summary>
        public static float Intro(out float scale)
        {
            scale = 1f;
            if (_introAt < 0f)
                return 0f;
            float e = Time.time - _introAt;
            if (e < IntroHold)
            {
                scale = IntroScale;
                return 1f;
            }
            if (e < IntroHold + IntroGlide)
            {
                float u = Mathf.SmoothStep(0f, 1f, (e - IntroHold) / IntroGlide);
                scale = Mathf.Lerp(IntroScale, 1f, u);
                return 1f - u;
            }
            _introAt = -1f;
            return 0f;
        }

        /// <summary>The counter's colour: the original's red, flashing white while the round end plays, a white blink as it goes up.</summary>
        public static Color Colour(Color red)
        {
            float now = Time.time;
            if (now < _flashUntil)
                return Mathf.Repeat(now, FlashPeriod) < FlashPeriod / 2f ? Color.white : red;
            if (_bumpAt > 0f && now - _bumpAt < BumpSeconds)
                return Color.Lerp(Color.white, red, (now - _bumpAt) / BumpSeconds);
            return red;
        }

        private static void Play(AudioClip clip)
        {
            if (clip == null)
                return;
            if (_source == null)
            {
                var go = new GameObject("Zombies_RoundMusic");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _source = go.AddComponent<AudioSource>();
                ZombiesHeadAudio.Setup(_source, 16);
                _source.playOnAwake = false;
                _source.priority = 16;
            }
            // The end music's last note runs straight into the start: cut, never overlapped
            _source.Stop();
            _source.clip = clip;
            _source.volume = ZombiesSounds.Volume(ZombiesSounds.Group.Rounds);
            _source.Play();
            ZombiesHeadAudio.Report(_source, clip.name);
        }

        private static IEnumerator LoadClips()
        {
            string dir = Path.Combine(ZombiesPlugin.Dir, "sounds");
            _start = ZombiesWav.Load(dir, "zm_roundstart");
            _end = ZombiesWav.Load(dir, "zm_roundend");
            ZombiesPlugin.Log.LogInfo($"Zombies rounds: music {(_start != null ? _start.length.ToString("0.0") : "missing")} s / {(_end != null ? _end.length.ToString("0.0") : "missing")} s");
            _loading = false;
            yield break;
        }

        private static IEnumerator Load(string name, Action<AudioClip> done)
        {
            string file = Path.Combine(ZombiesPlugin.Dir, "sounds", name);
            if (!File.Exists(file))
            {
                ZombiesPlugin.Log.LogWarning($"Zombies rounds: {name} is missing");
                yield break;
            }
            using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(new Uri(file).AbsoluteUri, AudioType.OGGVORBIS))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                    done(DownloadHandlerAudioClip.GetContent(req));
            }
        }
    }
}
