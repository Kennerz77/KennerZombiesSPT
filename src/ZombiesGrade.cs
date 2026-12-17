using System.Globalization;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.EnvironmentEffect;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A map's own camera look, for maps with no baked lighting. The raid camera's eye adaptation aims every view at EFT's
    /// outdoor middle grey (0.23) and may brighten a dark room up to +0.9 EV: on a map lit by the sky ambient alone that
    /// lifted every interior to the same flat brightness (user, 2026-12-05: "it needs to be moody but visible like the
    /// video"). A map asks for its look with a scene object named
    ///   "[Map Grade grey upper lut sat warm teal]"
    /// grey: the middle grey the exposure aims at (lower is darker); upper: how far (EV) it may brighten a dark view;
    /// lut: strength of the colour grade (0 off); sat: saturation (1 as is); warm: warmth of the highlights; teal: the
    /// blue-green of the shadows. Values left out keep their defaults (0.12 0.2 1 0.85 0.5 0.5).
    /// The grade is a 3D lookup the camera's Prism effect applies; it is set again every frame (EFT sets its own).
    /// </summary>
    public class ZombiesGrade : MonoBehaviour
    {
        private const int LutSize = 32;

        // F12 > Main menu: the player's own say over the map's look (live)
        private static ConfigEntry<float> _brightness, _gradeAmount;

        public static void Bind(ConfigFile config, string section)
        {
            _brightness = config.Bind(section, "Map brightness", 1f, new ConfigDescription(
                "How bright a map with its own look (Undead Theatre) is kept: 1 as the map asks, higher to see more in the dark rooms.",
                new AcceptableValueRange<float>(0.5f, 2.5f), new ZombiesPlugin.ConfigurationManagerAttributes { Order = 40 }));
            _gradeAmount = config.Bind(section, "Map colour grade", 1f, new ConfigDescription(
                "How strong a map's own colour grade is (0 off).", new AcceptableValueRange<float>(0f, 1f),
                new ZombiesPlugin.ConfigurationManagerAttributes { Order = 39 }));
        }

        private static float Brightness => _brightness?.Value ?? 1f;
        private static float GradeAmount => _gradeAmount?.Value ?? 1f;

        private string _location;
        private bool _on;
        private float _grey = 0.12f, _upper = 0.2f, _lut = 1f, _sat = 0.85f, _warm = 0.5f, _teal = 0.5f;
        private Texture3D _lut3;
        private Texture2D _lut2;
        private PrismEffects _prism;
        private float _wasUpper;
        private bool _wasUseLut;
        private Texture2D _wasLut2;
        private Texture3D _wasLut3;
        private float _wasLutAmount;

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location == _location)
                return;
            _location = location;
            Restore();
            _on = false;
            if (location == null || !ZombiesMaps.Is(location) || ZombiesNet.Headless)
                return;
            SwapGrime();
            foreach (Transform t in FindObjectsOfType<Transform>(true))
                if (t.name.StartsWith("[Map Grade") && t.gameObject.scene.name != "DontDestroyOnLoad")
                {
                    Parse(t.name);
                    _on = true;
                    Build();
                    ZombiesPlugin.Log.LogInfo($"Zombies grade: grey {_grey} upper {_upper} lut {_lut} sat {_sat} warm {_warm} teal {_teal}");
                    break;
                }
        }

        private void LateUpdate()
        {
            if (!_on)
                return;
            // The exposure's aim (PrismEffects reads it from here when it renders, after this)
            EnvironmentManager env = EnvironmentManager.Instance;
            if (env != null)
            {
                env.OutdoorExposureOffset = _grey * Brightness;
                env.PrismExposureOffset = _grey * Brightness;
            }
            Camera cam = Camera.main;
            PrismEffects prism = cam != null ? cam.GetComponent<PrismEffects>() : null;
            if (prism == null)
                return;
            if (prism != _prism)
            {
                Restore();
                _prism = prism;
                _wasUpper = prism.exposureUpperLimit;
                _wasUseLut = prism.useLut;
                _wasLut2 = prism.twoDLookupTex;
                _wasLut3 = prism.threeDLookupTex;
                _wasLutAmount = prism.lutLerpAmount;
            }
            prism.exposureUpperLimit = _upper + Mathf.Log(Brightness, 2f);
            if (_lut > 0f && _lut3 != null && GradeAmount > 0f)
            {
                prism.useLut = true;
                prism.twoDLookupTex = _lut2;
                prism.threeDLookupTex = _lut3;
                prism.lutLerpAmount = _lut * GradeAmount;
            }
            else
            {
                prism.useLut = _wasUseLut;
                prism.twoDLookupTex = _wasLut2;
                prism.threeDLookupTex = _wasLut3;
                prism.lutLerpAmount = _wasLutAmount;
            }
        }

        /// <summary>
        /// Grime layers drawn as BO3 draws them: only where the map's maker painted them (vertex alpha). The game's
        /// see-through shader ignores vertex colour, so a map's grime layer covered whole walls in black blotches (Undead
        /// Theatre, user 2026-12-05). A map marks such materials with render queue 3017 (they keep a safe shader in the
        /// bundle); here they go onto Unity's multiply particle shader, which darkens what is under it by texture alpha
        /// times vertex alpha. Without that shader in the game they stay as they are.
        /// </summary>
        public const int GrimeQueue = 3017;

        private static void SwapGrime()
        {
            Shader multiply = Shader.Find("Legacy Shaders/Particles/Multiply");
            if (multiply == null || !multiply.isSupported)
            {
                ZombiesPlugin.Log.LogWarning("Zombies grade: no multiply shader in the game: the map's grime layers keep their own shader");
                return;
            }
            var done = new System.Collections.Generic.HashSet<Material>();
            foreach (Renderer r in FindObjectsOfType<Renderer>(true))
            {
                if (r.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                foreach (Material m in r.sharedMaterials)
                    if (m != null && m.renderQueue == GrimeQueue && done.Add(m))
                    {
                        Texture tex = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
                        m.shader = multiply;
                        m.SetTexture("_MainTex", tex);
                        m.renderQueue = GrimeQueue;
                    }
            }
            if (done.Count > 0)
                ZombiesPlugin.Log.LogInfo($"Zombies grade: {done.Count} grime material(s) on the multiply shader");
        }

        // The camera as EFT had it (leaving the map, or a new camera)
        private void Restore()
        {
            if (_prism == null)
                return;
            _prism.exposureUpperLimit = _wasUpper;
            _prism.useLut = _wasUseLut;
            _prism.twoDLookupTex = _wasLut2;
            _prism.threeDLookupTex = _wasLut3;
            _prism.lutLerpAmount = _wasLutAmount;
            _prism = null;
        }

        private void Parse(string name)
        {
            int start = "[Map Grade".Length, close = name.IndexOf(']');
            string inner = close > start ? name.Substring(start, close - start) : name.Substring(start);
            string[] parts = inner.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            float Get(int i, float d) => i < parts.Length && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : d;
            _grey = Get(0, 0.12f);
            _upper = Get(1, 0.2f);
            _lut = Mathf.Clamp01(Get(2, 1f));
            _sat = Get(3, 0.85f);
            _warm = Get(4, 0.5f);
            _teal = Get(5, 0.5f);
        }

        // The grade, as a 3D lookup (x red, y green, z blue) and its 2D strip (the Prism effect wants both set)
        private void Build()
        {
            if (_lut <= 0f)
                return;
            int n = LutSize;
            var c3 = new Color[n * n * n];
            var c2 = new Color[n * n * n];
            for (int b = 0; b < n; b++)
                for (int g = 0; g < n; g++)
                    for (int r = 0; r < n; r++)
                    {
                        Color c = Grade(new Color(r / (n - 1f), g / (n - 1f), b / (n - 1f)));
                        c3[r + g * n + b * n * n] = c;
                        c2[b * n + r + (n - 1 - g) * n * n] = c;   // PrismEffects.Convert's layout
                    }
            if (_lut3 == null)
            {
                _lut3 = new Texture3D(n, n, n, TextureFormat.ARGB32, false) { wrapMode = TextureWrapMode.Clamp, name = "kz_grade" };
                _lut2 = new Texture2D(n * n, n, TextureFormat.ARGB32, false) { wrapMode = TextureWrapMode.Clamp, name = "kz_grade" };
            }
            _lut3.SetPixels(c3);
            _lut3.Apply();
            _lut2.SetPixels(c2);
            _lut2.Apply();
        }

        private Color Grade(Color c)
        {
            float l = c.r * 0.2126f + c.g * 0.7152f + c.b * 0.0722f;
            Vector3 v = new Vector3(c.r, c.g, c.b);
            v = Vector3.LerpUnclamped(new Vector3(l, l, l), v, _sat);
            float shadow = (1f - l) * (1f - l), light = l * l;
            // Shadows a little blue-green, highlights a little warm (the old film's lamp-lit rooms)
            Vector3 teal = Vector3.Lerp(Vector3.one, new Vector3(0.88f, 1f, 1.04f), shadow * _teal);
            Vector3 warm = Vector3.Lerp(Vector3.one, new Vector3(1.07f, 1f, 0.86f), light * _warm);
            v = Vector3.Scale(Vector3.Scale(v, teal), warm);
            // A warm white balance over everything (the night sky's blue ambient read grey-green against BO3's warm,
            // lamp-lit rooms), by the warmth asked
            v = Vector3.Scale(v, Vector3.Lerp(Vector3.one, new Vector3(1.08f, 1.0f, 0.84f), _warm));
            // A slight S-curve: deeper shadows, the mids kept
            for (int i = 0; i < 3; i++)
            {
                float x = Mathf.Clamp01(v[i]);
                v[i] = Mathf.Lerp(x, x * x * (3f - 2f * x), 0.3f);   // dingy: deeper shadows (user, 2026-12-05: "not dingy or anything")
            }
            return new Color(v.x, v.y, v.z, 1f);
        }
    }
}
