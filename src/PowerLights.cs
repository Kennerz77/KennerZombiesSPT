using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The zombies map's power lights: the layout's PowerLight entries (placed in game with the map editor, F8) and any
    /// bar lights under "KZ_PowerLights" in the map itself start dark in a zombies match; PowerOn() flickers each one to life at its own moment, then they
    /// stay lit (their light and their bulbs' glow). The power switch will call PowerOn; until then F12 "9. Power (dev)"
    /// has a test toggle. The map's sounds named "[Power] ..." (its own looping sound points: a projector, a power box's hum)
    /// are silent until then too, and start one by one as the power comes on (user, 2026-12-05: "when power is on there
    /// should be whole sounds for the map ... things should come to life").
    /// </summary>
    internal class PowerLights : MonoBehaviour
    {
        private const string HolderName = "KZ_PowerLights";

        private static PowerLights _instance;
        private static ConfigEntry<bool> _test;

        private string _location;
        private readonly List<Fixture> _fixtures = new List<Fixture>();
        private readonly List<AudioSource> _sounds = new List<AudioSource>();
        private const string SoundPrefix = "[Power]";
        private bool _on;

        private class Fixture
        {
            public Light[] Lights;
            public Renderer[] Glows;
            public readonly List<Bulb> Bulbs = new List<Bulb>();
            public MaterialPropertyBlock Block = new MaterialPropertyBlock();
        }

        // One material slot of a map bulb: drawn as the map made it while the power is off, as a warm glow once it is on
        private class Bulb
        {
            public Renderer Renderer;
            public int Slot;
            public Material Off;
            public Material On;
        }

        // A map material whose name ends in this is a bulb or lamp shade that lights with the power
        private const string BulbSuffix = "_power";
        private const float BulbReach = 2.5f;
        private static readonly Color BulbColour = new Color(1f, 0.74f, 0.45f);
        private static ConfigEntry<float> _bulbGlow;
        private readonly Dictionary<Material, Material> _lit = new Dictionary<Material, Material>();

        public static bool IsOn => _instance != null && _instance._on;

        public static void Bind(ConfigFile config, string section)
        {
            _test = config.Bind(section, "Power on (test)", false,
                "Turns the zombies map's power lights on (they flicker to life) or off, to try them until the power switch exists.");
            _test.SettingChanged += (_, __) =>
            {
                if (_test.Value)
                    PowerOn();
                else
                    PowerOff();
            };
            _bulbGlow = config.Bind(section, "Bulb glow", 2f, new ConfigDescription(
                "How bright the map's bulbs and lamp shades glow once the power is on (they are dark until then).",
                new AcceptableValueRange<float>(0.5f, 6f)));
            _bulbGlow.SettingChanged += (_, __) =>
            {
                if (_instance == null)
                    return;
                foreach (Material m in _instance._lit.Values)
                    if (m != null)
                        m.color = BulbColour * _bulbGlow.Value;
            };
        }

        /// <summary>The power comes on: every power light flickers to life.</summary>
        public static void PowerOn()
        {
            if (_instance == null || _instance._on || _instance._fixtures.Count + _instance._sounds.Count + PowerMovers.Count == 0)
                return;
            _instance._on = true;
            foreach (Fixture f in _instance._fixtures)
                _instance.StartCoroutine(_instance.Flicker(f));
            foreach (AudioSource a in _instance._sounds)
                _instance.StartCoroutine(_instance.Wake(a));
            PowerMovers.On(false);
            ZombiesPlugin.Log.LogInfo($"Power lights: on ({_instance._fixtures.Count}, {_instance._sounds.Count} power sound(s))");
        }

        /// <summary>On at once, no flicker (a map powered from the start); lights found later come on lit too.</summary>
        public static void AllOn()
        {
            if (_instance == null)
                return;
            _instance.StopAllCoroutines();
            _instance._on = true;
            foreach (Fixture f in _instance._fixtures)
                Set(f, true);
            foreach (AudioSource a in _instance._sounds)
                if (a != null && !a.isPlaying)
                    a.Play();
            PowerMovers.On(true);
            ZombiesPlugin.Log.LogInfo($"Power lights: on from the start ({_instance._fixtures.Count}, {_instance._sounds.Count} power sound(s))");
        }

        public static void PowerOff()
        {
            if (_instance == null)
                return;
            _instance.StopAllCoroutines();
            _instance._on = false;
            foreach (Fixture f in _instance._fixtures)
                Set(f, false);
            foreach (AudioSource a in _instance._sounds)
                if (a != null)
                    a.Stop();
            PowerMovers.Off();
        }

        private void Awake() => _instance = this;

        /// <summary>A power light the match built from the layout: dark until the power is on (lit at once if it is).</summary>
        public static void Register(GameObject light)
        {
            if (_instance == null)
                return;
            var f = new Fixture { Lights = light.GetComponentsInChildren<Light>(true), Glows = light.GetComponentsInChildren<Renderer>(true) };
            _instance._fixtures.Add(f);
            Set(f, _instance._on);
        }

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location == _location)
                return;
            _location = location;
            StopAllCoroutines();
            // Layout lights the match registered stay (it may build first); the map's own are looked up again
            _fixtures.RemoveAll(f => f.Lights.Length == 0 || f.Lights[0] == null || f.Bulbs.Count > 0);
            _on = false;
            foreach (Fixture f in _fixtures)
                Set(f, false);
            _sounds.Clear();
            if (!ZombiesMaps.Is(location))
            {
                PowerMovers.Scan();
                return;
            }
            // The map's power sounds: quiet until the power is on
            foreach (AudioSource a in FindObjectsOfType<AudioSource>(true))
                if (a.gameObject.name.StartsWith(SoundPrefix) && a.gameObject.scene.name != "DontDestroyOnLoad")
                {
                    a.playOnAwake = false;
                    a.Stop();
                    _sounds.Add(a);
                }
            // The map's moving pieces (the screen, the curtains): set as the power is off
            PowerMovers.Scan();
            GameObject holder = GameObject.Find(HolderName);
            if (holder != null)
                foreach (Transform t in holder.transform)
                {
                    var f = new Fixture { Lights = t.GetComponentsInChildren<Light>(true), Glows = t.GetComponentsInChildren<Renderer>(true) };
                    _fixtures.Add(f);
                    Set(f, false);
                }
            int bulbs = ScanBulbs();
            if (holder == null && bulbs == 0)
            {
                if (_sounds.Count + PowerMovers.Count > 0)
                {
                    ZombiesPlugin.Log.LogInfo($"Power lights: {_sounds.Count} power sound(s) found, quiet until the power is on");
                    if (ZombiesMatch.PowerIsOn)
                        AllOn();
                }
                return;
            }
            ZombiesPlugin.Log.LogInfo($"Power lights: {_fixtures.Count} found, {bulbs} bulb(s), dark until the power is on ({_sounds.Count} power sound(s) quiet)");
            // The match may already have the power on (a map powered from the start built before these were found)
            if (ZombiesMatch.PowerIsOn)
                AllOn();
            else if (_test.Value)
                PowerOn();
        }

        /// <summary>
        /// The map's bulbs and lamp shades (materials named "..._power"; user, 2026-12-06: "power is on but there are
        /// lights that just dont turn on around the map at all like bulbs or lamps"). Each joins the power lamp whose
        /// light is nearest (within 2.5 m) so it flickers with it, or becomes a fixture of its own.
        /// </summary>
        private int ScanBulbs()
        {
            int count = 0;
            var lone = new List<Fixture>();
            foreach (Renderer r in FindObjectsOfType<Renderer>(true))
            {
                if (r.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                Material[] ms = r.sharedMaterials;
                for (int i = 0; i < ms.Length; i++)
                {
                    if (ms[i] == null || !ms[i].name.Replace(" (Instance)", "").EndsWith(BulbSuffix))
                        continue;
                    var b = new Bulb { Renderer = r, Slot = i, Off = ms[i], On = Lit(ms[i]) };
                    Fixture home = Nearest(r.bounds, lone);
                    if (home == null)
                    {
                        home = new Fixture { Lights = new Light[0], Glows = new Renderer[0] };
                        _fixtures.Add(home);
                        lone.Add(home);
                    }
                    home.Bulbs.Add(b);
                    count++;
                }
            }
            return count;
        }

        // The fixture with a light nearest the bulb (or a lone bulb fixture right beside it), if close enough
        private Fixture Nearest(Bounds b, List<Fixture> lone)
        {
            Fixture best = null;
            float d = BulbReach;
            foreach (Fixture f in _fixtures)
                foreach (Light l in f.Lights)
                {
                    if (l == null)
                        continue;
                    float e = Vector3.Distance(b.ClosestPoint(l.transform.position), l.transform.position);
                    if (e < d)
                    {
                        d = e;
                        best = f;
                    }
                }
            if (best != null)
                return best;
            // Bulbs of one lamp with no light of its own share a fixture, so they flicker as one
            foreach (Fixture f in lone)
                if (f.Bulbs.Count > 0 && Vector3.Distance(f.Bulbs[0].Renderer.bounds.center, b.center) < 1f)
                    return f;
            return null;
        }

        // EFT's own lamp shader: its emission goes through the game's bloom, the soft glow round a lit bulb that the
        // unlit sprite look never had (user, 2026-12-07: "they dont even seem to emit a soft glow we should be able to use
        // spts glow or light examples for this")
        private const string LampShader = "p0/Reflective/Bumped Emissive Specular SMap";
        private static bool _lampLogged;

        // The lit look of a bulb material: EFT's emissive lamp shader on its own texture, warm; else unlit and tinted
        private Material Lit(Material off)
        {
            if (_lit.TryGetValue(off, out Material lit) && lit != null)
                return lit;
            float glow = _bulbGlow != null ? _bulbGlow.Value : 2f;
            Shader lamp = Shader.Find(LampShader);
            if (!_lampLogged)
            {
                _lampLogged = true;
                ZombiesPlugin.Log.LogInfo($"Power lights: bulbs lit with {(lamp != null ? LampShader : "Sprites/Default (EFT's lamp shader not found)")}");
            }
            if (lamp != null)
            {
                Texture tex = off.HasProperty("_MainTex") ? off.mainTexture : null;
                lit = new Material(lamp) { name = off.name + " lit", mainTexture = tex, renderQueue = -1 };
                lit.color = new Color(0.6f, 0.55f, 0.5f, 1f);
                if (lit.HasProperty("_EmissionMap"))
                    lit.SetTexture("_EmissionMap", tex != null ? tex : Texture2D.whiteTexture);
                if (lit.HasProperty("_EmissiveColor"))
                    lit.SetColor("_EmissiveColor", BulbColour);
                if (lit.HasProperty("_EmissionPower"))
                    lit.SetFloat("_EmissionPower", 2.5f * glow);
                if (lit.HasProperty("_EmissionVisibility"))
                    lit.SetFloat("_EmissionVisibility", 1f);
                _lit[off] = lit;
                return lit;
            }
            lit = new Material(Shader.Find("Sprites/Default"))
            {
                name = off.name + " lit",
                mainTexture = off.HasProperty("_MainTex") ? off.mainTexture : null,
                color = BulbColour * (_bulbGlow != null ? _bulbGlow.Value : 2f),
            };
            _lit[off] = lit;
            return lit;
        }

        // A power sound starts as the lights come up round it (fading in over a moment, at its own volume)
        private IEnumerator Wake(AudioSource a)
        {
            yield return new WaitForSeconds(Random.Range(0.3f, 2f));
            if (a == null || a.isPlaying)
                yield break;
            float volume = a.volume;
            a.volume = 0f;
            a.Play();
            for (float t = 0f; t < 1.5f && a != null; t += Time.deltaTime)
            {
                a.volume = volume * t / 1.5f;
                yield return null;
            }
            if (a != null)
                a.volume = volume;
        }

        // A short wait, a few stuttering flashes, then on for good
        private IEnumerator Flicker(Fixture f)
        {
            yield return new WaitForSeconds(Random.Range(0f, 1.5f));
            int flashes = Random.Range(3, 7);
            for (int i = 0; i < flashes; i++)
            {
                Set(f, true);
                yield return new WaitForSeconds(Random.Range(0.03f, 0.15f));
                Set(f, false);
                yield return new WaitForSeconds(Random.Range(0.05f, 0.35f));
            }
            Set(f, true);
        }

        // Light on/off, and the bulbs' glow (EFT's lit materials dim _EmissionVisibility, others _EmissionColor)
        private static void Set(Fixture f, bool on)
        {
            foreach (Light l in f.Lights)
                if (l != null)
                    l.enabled = on;
            foreach (Bulb b in f.Bulbs)
            {
                if (b.Renderer == null)
                    continue;
                Material[] ms = b.Renderer.sharedMaterials;
                if (b.Slot >= ms.Length)
                    continue;
                ms[b.Slot] = on ? b.On : b.Off;
                b.Renderer.sharedMaterials = ms;
            }
            foreach (Renderer r in f.Glows)
            {
                if (r == null || r.sharedMaterial == null)
                    continue;
                r.GetPropertyBlock(f.Block);
                if (r.sharedMaterial.HasProperty("_EmissionVisibility"))
                    f.Block.SetFloat("_EmissionVisibility", on ? 1f : 0f);
                else if (r.sharedMaterial.HasProperty("_EmissionColor"))
                    f.Block.SetColor("_EmissionColor", on ? r.sharedMaterial.GetColor("_EmissionColor") : Color.black);
                else
                    continue;
                r.SetPropertyBlock(f.Block);
            }
        }
    }
}
