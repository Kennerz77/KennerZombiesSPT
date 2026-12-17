using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.EnvironmentEffect;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Two fixes to how a zombies map looks indoors.
    ///
    /// Indoor ambient: EFT lights a room's shade from its sky ambient unless an indoor volume (StencilShadow) covers the
    /// room, whose own ambient colour then replaces the sky's there. Custom maps have none, so every hall was lit like
    /// the open street (user, 2026-12-06: "its stil awfully bright inside the buildings main hall stop just changing the
    /// time to try get it right the daytime time is fine its the lighting"). Each of the map's indoor trigger boxes gets
    /// such a volume (an invisible box a little bigger than the trigger), its ambient a dim warm shade set in F12; the time
    /// of day and the outside are left alone.
    ///
    /// NaN guard: a lit pixel that comes out NaN (a view angle EFT's decal shader can't handle) is held and smeared by the
    /// temporal AA into a black blotch over the view, the gun included (user, 2026-12-06: "the rubble wood planks decal
    /// ... at a specific angle it overlays itself on the screen"). Post-processing's stopNaNPropagation replaces such
    /// pixels before the AA sees them.
    ///
    /// Map reflections: a zombies map's materials mirror the kit's sky cube at _ReflectColor (0.23 on most of Kino's),
    /// indoors too, strongest at grazing angles (a hall seen across its seats). F12 scales them all, live, to tell whether
    /// that is what washes a room out (user, 2026-12-07: "main hall or theatre is still mega bright inside").
    ///
    /// Ambient reflections: things drawn with Unity's standard look (the Wunderwaffe, whose metal is near-black albedo
    /// with a bright specular, as BO3's is) take their shine only from reflection probes or the scene's default
    /// reflection. The map loader turns the default off on custom maps (a daytime sky shining at night), retail maps
    /// have probes, Kino has none (removed 2026-12-07): the Wunderwaffe showed near black (user, 2026-12-08: "lighting
    /// seems off as i can barely see the wunderwaffe"). On a zombies map without reflection probes the default
    /// reflection becomes a small cube of the room's own ambient light, from the light probes at the camera, kept up to
    /// date as you walk (a dark room reflects dark). F12 scales it, live; 0 is the old look.
    /// </summary>
    internal class ZombiesIndoorAmbient : MonoBehaviour
    {
        private const float Pad = 0.3f;
        private static readonly Color Warm = new Color(0.32f, 0.27f, 0.22f);

        private static ZombiesIndoorAmbient _instance;
        private static ConfigEntry<bool> _on, _nanGuard;
        private static ConfigEntry<float> _level, _reflections, _ambientReflect;
        private readonly Dictionary<Material, Color> _reflect = new Dictionary<Material, Color>();
        private float _reflectedAt = -1f;

        private string _location;
        private readonly List<StencilShadow> _volumes = new List<StencilShadow>();
        private Mesh _cube;
        private Material _invisible;
        private Camera _guarded;

        public static void Bind(ConfigFile config, string section)
        {
            _on = config.Bind(section, "Indoor ambient", true,
                "Rooms on a zombies map take a dim indoor shade instead of the sky's (lamps and the light through windows still light them).");
            _level = config.Bind(section, "Indoor ambient level", 0.35f, new ConfigDescription(
                "How bright the indoor shade is (0 dark, 1 about the outdoor daytime shade).", new AcceptableValueRange<float>(0f, 1.5f)));
            _reflections = config.Bind(section, "Map reflections", 1f, new ConfigDescription(
                "How strongly a zombies map's surfaces mirror the sky (1 as the map was built, 0 none).", new AcceptableValueRange<float>(0f, 1f)));
            _reflections.SettingChanged += (_, __) => _instance?.Reflect();
            _ambientReflect = config.Bind(section, "Ambient reflections", 1f, new ConfigDescription(
                "On a zombies map without reflection probes, shiny metal drawn in Unity's standard look (the Wunderwaffe) mirrors the room's own " +
                "ambient light this strongly; without it that metal shows near black. 0 off.", new AcceptableValueRange<float>(0f, 2f)));
            _nanGuard = config.Bind(section, "Stop black smears", true,
                "Replaces broken (NaN) pixels before the anti-aliasing smears them into black blotches over the view.");
            _on.SettingChanged += (_, __) => _instance?.Apply();
            _level.SettingChanged += (_, __) => _instance?.Apply();
            _nanGuard.SettingChanged += (_, __) =>
            {
                if (_instance != null)
                    _instance._guarded = null;
            };
        }

        private void Awake() => _instance = this;

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location != _location)
            {
                _location = location;
                Clear();
                _guarded = null;
                if (ZombiesMaps.Is(location))
                    Build();
            }
            if (_location != null && ZombiesMaps.Is(_location))
            {
                Guard();
                AmbientReflection();
            }
        }

        private void Clear()
        {
            foreach (StencilShadow s in _volumes)
                if (s != null)
                    Destroy(s.gameObject);
            _volumes.Clear();
            foreach (KeyValuePair<Material, Color> kv in _reflect)
                if (kv.Key != null)
                    kv.Key.SetColor(ReflectColor, kv.Value);
            _reflect.Clear();
            if (_ambientOn)
            {
                // Back as the map loader leaves a custom map (LevelSettingsFixPatch)
                RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = null;
                RenderSettings.reflectionIntensity = 0f;
                _ambientOn = false;
            }
            _probeless = null;
        }

        // One volume per indoor trigger: the trigger is the box of its transform (a unit cube scaled)
        private void Build()
        {
            if (_cube == null)
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _cube = probe.GetComponent<MeshFilter>().sharedMesh;
                Destroy(probe);
            }
            if (_invisible == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null)
                    return;
                // Drawn by the game only into its stencil; on screen it adds nothing
                _invisible = new Material(shader) { name = "KZ_IndoorVolume", color = new Color(0f, 0f, 0f, 0f) };
            }
            foreach (IndoorTrigger trigger in FindObjectsOfType<IndoorTrigger>(true))
            {
                if (trigger.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                Transform t = trigger.transform;
                var go = new GameObject("KZ indoor ambient");
                go.SetActive(false);
                go.transform.SetParent(transform, false);
                go.transform.SetPositionAndRotation(t.position, t.rotation);
                Vector3 size = t.lossyScale;
                go.transform.localScale = new Vector3(Mathf.Abs(size.x) + Pad * 2f, Mathf.Abs(size.y) + Pad * 2f, Mathf.Abs(size.z) + Pad * 2f);
                go.AddComponent<MeshFilter>().sharedMesh = _cube;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = _invisible;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                var s = go.AddComponent<StencilShadow>();
                s.Culling = new AmbientLight.CullingSettings { Distance = 80f, FadeLength = 10f };
                s.Culling.Update();
                s.FogAttenuation = 0f;
                _volumes.Add(s);
            }
            Apply();
            foreach (Renderer r in FindObjectsOfType<Renderer>(true))
            {
                if (r.gameObject.scene.name == "DontDestroyOnLoad")
                    continue;
                foreach (Material m in r.sharedMaterials)
                    if (m != null && !_reflect.ContainsKey(m) && m.HasProperty(ReflectColor))
                        _reflect[m] = m.GetColor(ReflectColor);
            }
            Reflect();
            ZombiesPlugin.Log.LogInfo($"Indoor ambient: {_volumes.Count} indoor volume(s), {_reflect.Count} reflective material(s)");
        }

        private static readonly int ReflectColor = Shader.PropertyToID("_ReflectColor");

        private void Reflect()
        {
            float k = _reflections != null ? _reflections.Value : 1f;
            foreach (KeyValuePair<Material, Color> kv in _reflect)
                if (kv.Key != null)
                {
                    Color c = kv.Value;
                    kv.Key.SetColor(ReflectColor, new Color(c.r * k, c.g * k, c.b * k, c.a));
                }
        }

        // ------------------------------------------------------------ ambient reflections

        private const int CubeSize = 16;
        private const float CubeEvery = 0.5f;
        private Cubemap _ambientCube;
        private bool _ambientOn;
        private bool? _probeless;
        private float _nextCube;
        private Vector3[] _cubeDirs;
        private Color[] _cubeCols;

        private void AmbientReflection()
        {
            if (ZombiesNet.Headless)
                return;
            // Only where the map has no reflection probes of its own
            if (_probeless == null)
            {
                int probes = 0;
                foreach (ReflectionProbe rp in FindObjectsOfType<ReflectionProbe>(true))
                    if (rp.gameObject.scene.name != "DontDestroyOnLoad")
                        probes++;
                _probeless = probes == 0;
                ZombiesPlugin.Log.LogInfo($"Ambient reflections: {(probes == 0 ? "no reflection probes on this map, the room's ambient is mirrored" : $"{probes} reflection probe(s), left to them")}");
            }
            if (_probeless != true)
                return;
            float k = _ambientReflect != null ? _ambientReflect.Value : 1f;
            if (k <= 0f)
            {
                if (_ambientOn)
                {
                    RenderSettings.customReflectionTexture = null;
                    RenderSettings.reflectionIntensity = 0f;
                    _ambientOn = false;
                }
                return;
            }
            Camera cam = Camera.main;
            if (cam == null)
                return;
            if (_ambientCube == null)
            {
                _ambientCube = new Cubemap(CubeSize, UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
                    UnityEngine.Experimental.Rendering.TextureCreationFlags.MipChain) { name = "KZ_AmbientReflection", wrapMode = TextureWrapMode.Clamp };
                _cubeDirs = new Vector3[CubeSize * CubeSize * 6];
                _cubeCols = new Color[_cubeDirs.Length];
                for (int f = 0; f < 6; f++)
                    for (int y = 0; y < CubeSize; y++)
                        for (int x = 0; x < CubeSize; x++)
                            _cubeDirs[(f * CubeSize + y) * CubeSize + x] = FaceDir((CubemapFace)f, (x + 0.5f) / CubeSize * 2f - 1f, (y + 0.5f) / CubeSize * 2f - 1f);
                _nextCube = 0f;
            }
            if (Time.time >= _nextCube)
            {
                _nextCube = Time.time + CubeEvery;
                LightProbes.GetInterpolatedProbe(cam.transform.position, null, out UnityEngine.Rendering.SphericalHarmonicsL2 sh);
                sh.Evaluate(_cubeDirs, _cubeCols);
                var face = new Color[CubeSize * CubeSize];
                for (int f = 0; f < 6; f++)
                {
                    for (int i = 0; i < face.Length; i++)
                    {
                        Color c = _cubeCols[f * face.Length + i];
                        face[i] = new Color(Mathf.Max(0f, c.r), Mathf.Max(0f, c.g), Mathf.Max(0f, c.b), 1f);
                    }
                    _ambientCube.SetPixels(face, (CubemapFace)f, 0);
                }
                _ambientCube.Apply(true);
            }
            // The map loader sets the default reflection again whenever the level's settings are applied: kept ours
            if (RenderSettings.customReflectionTexture != _ambientCube || RenderSettings.defaultReflectionMode != UnityEngine.Rendering.DefaultReflectionMode.Custom)
            {
                RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = _ambientCube;
            }
            if (!Mathf.Approximately(RenderSettings.reflectionIntensity, k))
                RenderSettings.reflectionIntensity = k;
            _ambientOn = true;
        }

        // The world direction through a cube face's texel (u, v in -1..1; Unity's face layout, v down the face)
        private static Vector3 FaceDir(CubemapFace face, float u, float v)
        {
            Vector3 d;
            switch (face)
            {
                case CubemapFace.PositiveX: d = new Vector3(1f, -v, -u); break;
                case CubemapFace.NegativeX: d = new Vector3(-1f, -v, u); break;
                case CubemapFace.PositiveY: d = new Vector3(u, 1f, v); break;
                case CubemapFace.NegativeY: d = new Vector3(u, -1f, -v); break;
                case CubemapFace.PositiveZ: d = new Vector3(u, -v, 1f); break;
                default: d = new Vector3(-u, -v, -1f); break;
            }
            return d.normalized;
        }

        private void Apply()
        {
            bool on = _on == null || _on.Value;
            Color c = Warm * (_level != null ? _level.Value : 0.35f);
            c.a = 1f;
            foreach (StencilShadow s in _volumes)
            {
                if (s == null)
                    continue;
                s.Ambient = c;
                s.gameObject.SetActive(on);
            }
        }

        // ------------------------------------------------------------ the NaN guard

        private static Type _layerType;
        private static FieldInfo _stopNaN;
        private static bool _looked;

        // The main camera's post-processing layer (Unity's post-processing v2, looked up by name: core doesn't reference it)
        private void Guard()
        {
            Camera cam = Camera.main;
            if (cam == null || cam == _guarded)
                return;
            _guarded = cam;
            if (!_looked)
            {
                _looked = true;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    _layerType = a.GetType("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
                    if (_layerType != null)
                        break;
                }
                _stopNaN = _layerType?.GetField("stopNaNPropagation", BindingFlags.Public | BindingFlags.Instance);
            }
            if (_stopNaN == null)
                return;
            Component layer = cam.GetComponent(_layerType);
            if (layer == null)
                return;
            bool want = _nanGuard == null || _nanGuard.Value;
            _stopNaN.SetValue(layer, want);
            ZombiesDebug.Log($"NaN guard: stopNaNPropagation {want} on {cam.name}");
        }
    }
}
