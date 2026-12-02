using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using TMPro;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Dr. K's Lab's room (user, 2026-11-26): a small concrete room (floor and walls, BO3's concrete: data\lab), lit low
    /// and moody, built far under the main menu and drawn by its own camera into a texture the Lab page shows full screen.
    /// - The hub: a showroom. The Pack-a-Punch machine on the left (the Origins one with that camo picked), a perk machine
    ///   on the right (a different one every time the Lab opens), the mystery box in the middle opening, cycling guns,
    ///   offering one that sinks back unclaimed, closing, again; chalk wall buys on the back wall.
    /// - A section: the one machine looked at in the middle (flickering, steam at its foot, its colour from the sides), or a
    ///   shop item turning in the open space (a perk bottle, the rouble stack), or the XP in big gold power-up letters.
    /// Machines face the camera. The camera eases left when the upgrade panel is open. Only this camera sees the room (its
    /// own layer); the menu's fog and ambient are swapped for ours while it draws.
    /// </summary>
    internal sealed class ZombiesLabScene : MonoBehaviour
    {
        private const int Layer = 31;
        private static readonly Vector3 Origin = new Vector3(0f, -6000f, 0f);
        // The original's machines face away from where Unity's forward points: turned round to face the camera
        private static readonly Quaternion FaceCamera = Quaternion.Euler(0f, 180f, 0f);

        public RenderTexture Texture { get; private set; }
        private Camera _cam;
        private Transform _room, _show, _hub;
        private GameObject _shown;
        private string _shownKey;
        private readonly List<(Light light, float baseIntensity, float seed)> _lights = new List<(Light, float, float)>();
        private readonly List<(Material mat, Color baseEmission, float seed)> _glows = new List<(Material, Color, float)>();
        private readonly List<(Light light, float baseIntensity, float seed)> _hubLights = new List<(Light, float, float)>();
        private readonly List<(Material mat, Color baseEmission, float seed)> _hubGlows = new List<(Material, Color, float)>();
        private Light _rimL, _rimR, _key;
        private ParticleSystem _steam;
        private Collider _hit;
        private float _poweredAt, _hubPoweredAt;
        private bool _hubOn;
        private Vector3 _camAim;
        private float _camShift, _camShiftTo, _camHub, _camHubTo;
        private Transform _spinner;
        // A model on its way (loading): its key, and a ticket so a load that finishes after something else was asked for
        // is thrown away (two loads of one grenade left a copy floating over every later screen: user, 2026-11-26)
        private string _loading;
        private int _ticket;
        // A soft white light behind and on a shown item (user, 2026-11-26: "grenades just need a white light in the
        // background": dark items were lost against the dark wall)
        private GameObject _backlight;
        // Bottles at a perk machine's foot (standing, one tipped over, one smashed in a puddle: user, 2026-11-26)
        private GameObject _flair;
        // A shown gun (weapon mastery) sways side to side instead of turning round
        private Transform _swayer;
        private Quaternion _swayBase;
        // The gun viewer (weapon mastery, user 2026-11-26: "click move the gun around on its centre point and zoom in"):
        // the gun turns about its own visible middle; the camera comes in on it
        private Vector3 _gunMid;          // the visible middle, in the gun's own space
        private float _yaw, _pitch, _yawTo, _pitchTo, _zoom = 1f, _zoomTo = 1f, _lastTouch = -100f;
        private Vector2 _pan, _panTo;
        private bool _gunView;
        // How far the camera stands back at no zoom; guns are shown 1.5x their real length (a pistol at least 0.7 m, the
        // longest at most 1.6 m: user, 2026-11-26 "pistols are just too zoomed in to start")
        private const float GunDistance = 3.6f, GunScale = 1.5f, GunMin = 0.7f, GunMax = 1.6f;

        /// <summary>The camera eases to put the shown thing on the left (the upgrade panel open on the right).</summary>
        public float ShiftTo
        {
            set => _camShiftTo = value;
        }

        private static ZombiesLabScene _shared;

        /// <summary>The one room: Dr. K's Lab and the statistics page's weapon mastery both show in it.</summary>
        public static ZombiesLabScene Shared => _shared != null ? _shared : _shared = Create();

        private static ZombiesLabScene Create()
        {
            var go = new GameObject("KennerZombies DrKLab");
            DontDestroyOnLoad(go);
            var scene = go.AddComponent<ZombiesLabScene>();
            scene.Build();
            return scene;
        }

        public void SetVisible(bool on)
        {
            if (!on)
                CutHub();
            if (_cam != null)
                _cam.enabled = on;
            if (_room != null)
                _room.gameObject.SetActive(on);
        }

        // ---------- The room ----------

        private void Build()
        {
            transform.position = Origin;
            _room = new GameObject("Room").transform;
            _room.SetParent(transform, false);
            Material floor = Concrete("floor", new Vector2(3f, 3f), 0.35f);
            Material wall = Concrete("wall", new Vector2(3f, 1.6f), 0.18f);
            Quad("Floor", floor, new Vector3(0f, 0f, 0f), Quaternion.Euler(90f, 0f, 0f), new Vector3(16f, 14f, 1f));
            Quad("Wall", wall, new Vector3(0f, 3f, 2.4f), Quaternion.identity, new Vector3(16f, 7f, 1f));
            Quad("WallL", wall, new Vector3(-5.2f, 3f, 0f), Quaternion.Euler(0f, -70f, 0f), new Vector3(8f, 7f, 1f));
            Quad("WallR", wall, new Vector3(5.2f, 3f, 0f), Quaternion.Euler(0f, 70f, 0f), new Vector3(8f, 7f, 1f));
            WallDecals();
            Doorways();
            StartCoroutine(StrewBottles());
            _show = new GameObject("Show").transform;
            _show.SetParent(_room, false);
            _hub = new GameObject("Showroom").transform;
            _hub.SetParent(_room, false);

            // A warm light from above, a cool fill from the front, and the machine's colour from its sides
            _key = AddLight(_room, "Key", LightType.Spot, new Vector3(0f, 4.6f, -0.9f), new Color(1f, 0.86f, 0.7f), 4.2f, 9f, 52f);
            _key.transform.LookAt(_room.TransformPoint(new Vector3(0f, 0.6f, 0.4f)));
            _key.shadows = LightShadows.Soft;
            AddLight(_room, "Fill", LightType.Point, new Vector3(0f, 1.6f, -3.2f), new Color(0.55f, 0.62f, 0.75f), 0.55f, 9f, 0f);
            _rimL = AddLight(_room, "RimL", LightType.Point, new Vector3(-1.5f, 1.2f, 1.2f), Color.white, 1.6f, 4.5f, 0f);
            _rimR = AddLight(_room, "RimR", LightType.Point, new Vector3(1.5f, 1.2f, 1.2f), Color.white, 1.6f, 4.5f, 0f);

            _steam = MakeSteam(_room, new Vector3(0f, 0.05f, -0.35f));
            _backlight = MakeBacklight();

            var camGo = new GameObject("Camera");
            camGo.transform.SetParent(transform, false);
            _cam = camGo.AddComponent<Camera>();
            _cam.cullingMask = 1 << Layer;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.02f, 0.02f, 0.025f);
            _cam.fieldOfView = 38f;
            _cam.nearClipPlane = 0.05f;
            _cam.farClipPlane = 40f;
            _cam.allowHDR = false;
            // Deferred, as the raid's camera is: camos go on through its G-buffer (PaP's projector, the way the BO3
            // camo addon paints), so the preview matches the hands. Deferred takes no MSAA: the picture is drawn
            // bigger than the screen instead, and shrinks smooth
            _cam.renderingPath = RenderingPath.DeferredShading;
            _cam.allowMSAA = false;
            _cam.depth = -50f;
            camGo.AddComponent<OwnLook>();
            _camAim = new Vector3(0f, 1.15f, 0f);
            PlaceCamera();
            SetLayer(gameObject, Layer);
            EnsureTexture();
        }

        private void EnsureTexture()
        {
            int w = Mathf.Min(4096, Mathf.Max(640, Screen.width) * 3 / 2), h = Mathf.Min(2304, Mathf.Max(360, Screen.height) * 3 / 2);
            if (Texture != null && Texture.width == w && Texture.height == h)
                return;
            if (Texture != null)
            {
                _cam.targetTexture = null;
                Texture.Release();
                Destroy(Texture);
            }
            Texture = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1, name = "KZ_DrKLab", filterMode = FilterMode.Bilinear };
            _cam.targetTexture = Texture;
        }

        // One machine: close, aimed at its middle. The showroom: further back and wider
        private void PlaceCamera()
        {
            if (_gunView)
            {
                Vector3 at = ItemSpot + new Vector3(_pan.x, _pan.y, 0f);
                _cam.fieldOfView = 38f;
                _cam.transform.position = _room.TransformPoint(at + new Vector3(0f, 0.12f / _zoom, -GunDistance / _zoom));
                _cam.transform.LookAt(_room.TransformPoint(at));
                return;
            }
            Vector3 aim = Vector3.Lerp(_camAim + new Vector3(_camShift, 0f, 0f), new Vector3(_camAim.x, 1.45f, 0.4f), _camHub);
            float back = Mathf.Lerp(4.8f, 7.6f, _camHub), up = Mathf.Lerp(0.25f, 0.55f, _camHub);
            _cam.fieldOfView = Mathf.Lerp(38f, 44f, _camHub);
            _cam.transform.position = _room.TransformPoint(aim + new Vector3(0f, up, -back));
            _cam.transform.LookAt(_room.TransformPoint(aim));
        }

        private static Texture2D LoadPng(string name, bool linear)
        {
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", name + ".png");
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
            if (File.Exists(file))
                tex.LoadImage(File.ReadAllBytes(file));
            return tex;
        }

        private static Material Concrete(string name, Vector2 tiles, float gloss)
        {
            // The specular Standard first: the game's own bundles (and so its build) carry it; plain Standard may not be there
            Shader sh = Shader.Find("Standard (Specular setup)") ?? Shader.Find("Standard");
            var m = new Material(sh) { name = "KZ_Lab_" + name };
            if (m.HasProperty("_SpecColor"))
                m.SetColor("_SpecColor", new Color(0.07f, 0.07f, 0.075f));
            m.mainTexture = LoadPng(name + "_c", false);
            m.mainTextureScale = tiles;
            m.SetTexture("_BumpMap", LoadPng(name + "_n", true));
            m.SetTextureScale("_BumpMap", tiles);
            m.SetFloat("_BumpScale", 1.1f);
            m.EnableKeyword("_NORMALMAP");
            m.SetFloat("_Glossiness", gloss);
            m.SetFloat("_Metallic", 0f);
            m.color = new Color(0.62f, 0.62f, 0.64f);
            return m;
        }

        private GameObject Quad(string name, Material m, Vector3 pos, Quaternion rot, Vector3 scale, Transform parent = null)
        {
            GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(q.GetComponent<Collider>());
            q.name = name;
            q.transform.SetParent(parent ?? _room, false);
            q.transform.localPosition = pos;
            q.transform.localRotation = rot;
            q.transform.localScale = scale;
            q.GetComponent<Renderer>().sharedMaterial = m;
            return q;
        }

        private static Light AddLight(Transform parent, string name, LightType type, Vector3 pos, Color c, float intensity, float range, float angle)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            Light l = go.AddComponent<Light>();
            l.type = type;
            l.color = c;
            l.intensity = intensity;
            l.range = range;
            if (type == LightType.Spot)
                l.spotAngle = angle;
            l.cullingMask = 1 << Layer;
            l.renderMode = LightRenderMode.ForcePixel;
            l.shadows = LightShadows.None;
            return l;
        }

        // A white glow on the wall behind the item's spot, a white light behind it (its edges) and a soft one in front
        private GameObject MakeBacklight()
        {
            var root = new GameObject("Backlight");
            root.transform.SetParent(_room, false);
            var halo = new Material(Shader.Find("Sprites/Default")) { mainTexture = SoftPuff(), name = "KZ_Lab_Halo", color = new Color(1f, 1f, 1f, 0.22f) };
            Quad("Halo", halo, new Vector3(ItemSpot.x, ItemSpot.y + 0.05f, 2.36f), Quaternion.identity, new Vector3(3.6f, 3.2f, 1f), root.transform);
            Quad("HaloCore", halo, new Vector3(ItemSpot.x, ItemSpot.y + 0.05f, 2.35f), Quaternion.identity, new Vector3(1.6f, 1.4f, 1f), root.transform);
            AddLight(root.transform, "Back", LightType.Point, ItemSpot + new Vector3(0f, 0.35f, 0.9f), Color.white, 2.4f, 2.6f, 0f);
            AddLight(root.transform, "Front", LightType.Point, ItemSpot + new Vector3(-0.35f, 0.3f, -1.1f), new Color(0.95f, 0.96f, 1f), 1.1f, 2.4f, 0f);
            AddLight(root.transform, "Wall", LightType.Point, new Vector3(ItemSpot.x, ItemSpot.y, 1.6f), Color.white, 1.4f, 2.2f, 0f);
            root.SetActive(false);
            return root;
        }

        private static Material _steamMat;

        // Steam rolling out at a machine's foot (the original's machines breathe it out low along the floor)
        private static ParticleSystem MakeSteam(Transform parent, Vector3 at)
        {
            var go = new GameObject("Steam");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = at;
            go.layer = Layer;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.2f, 4.6f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.12f, 0.32f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.5f, 1.1f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new Color(0.85f, 0.87f, 0.9f, 0.16f);
            main.gravityModifier = -0.015f;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 120;
            main.useUnscaledTime = true;
            var em = ps.emission;
            em.rateOverTime = 14f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(1.4f, 0.05f, 0.4f);
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = new ParticleSystem.MinMaxCurve(-0.15f, 0.15f);
            vel.y = new ParticleSystem.MinMaxCurve(0.02f, 0.08f);
            vel.z = new ParticleSystem.MinMaxCurve(-0.35f, -0.12f);
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 2.2f));
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0.6f, 0.6f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.12f;
            noise.frequency = 0.4f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            if (_steamMat == null)
                _steamMat = new Material(Shader.Find("Sprites/Default")) { mainTexture = SoftPuff(), name = "KZ_Lab_Steam" };
            r.sharedMaterial = _steamMat;
            ps.Play();
            return ps;
        }

        private static Texture2D SoftPuff()
        {
            const int n = 64;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                    float a = Mathf.Clamp01(1f - d);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * (0.75f + 0.25f * Mathf.PerlinNoise(x * 0.2f, y * 0.2f))));
                }
            t.Apply();
            return t;
        }

        private static GameObject Prefab(string bundleWord, string asset)
        {
            AssetBundle bundle = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(b => b != null && b.name.Contains(bundleWord));
            return bundle != null ? bundle.LoadAsset<GameObject>(asset) : null;
        }

        private static GameObject MachinePrefab(string key) =>
            key == "pap" ? Prefab("pap_hideout", "pap_machine")
            : key == "pap_origins" ? Prefab("pap_hideout", "pap_machine_origins") ?? Prefab("pap_hideout", "pap_machine")
            : Prefab("perk_beverages", "perk_" + key);

        // ---------- The hub: the showroom ----------

        /// <summary>
        /// The showroom (the hub). <paramref name="perk"/>: the perk machine on the right (the page picks a new one each
        /// time the Lab opens); <paramref name="origins"/>: which Pack-a-Punch machine.
        /// </summary>
        public void ShowHub(string perk, bool origins)
        {
            Clear();
            _shownKey = "hub";
            _gunView = false;
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            string want = origins ? "origins" : "classic";
            if (_hub.name != want)
            {
                StopAllCoroutines();
                foreach (Transform c in _hub)
                    Destroy(c.gameObject);
                _hubLights.Clear();
                _hubGlows.Clear();
                _hubVary = null;
                _hub.name = want;
                BuildHub(origins);
            }
            // The perk machine and the chalk wall buys change every time the hub comes back (user, 2026-11-26)
            if (_hubVary != null)
                Destroy(_hubVary.gameObject);
            _varyLights.Clear();
            _varyGlows.Clear();
            _hubVary = new GameObject("Changing").transform;
            _hubVary.SetParent(_hub, false);
            GameObject perkMachine = Stand(_hubVary, MachinePrefab(perk), 2.15f, new Vector3(2.35f, 0f, 0.6f), -20f, _varyLights, _varyGlows);
            ZombiesPerkGlow.Fix(perkMachine, perk);
            if (perkMachine != null)
                HubHit(perkMachine, () => PerkJingle(perkMachine, perk));
            MakeSteam(_hubVary, new Vector3(2.35f, 0.05f, 0.1f));
            WallBuys(_hubVary);
            SetLayer(_hubVary.gameObject, Layer);
            _hub.gameObject.SetActive(true);
            _hubOn = true;
            _hubPoweredAt = Time.unscaledTime;
            _camHubTo = 1f;
            _camShiftTo = 0f;
            _rimL.color = new Color(0.6f, 0.3f, 1f);
            _rimR.color = ZombiesLabPage.ColourOf(perk);
        }

        // Bumped whenever the hub is left: a click's box run, sounds and the like stop there
        private int _hubEpoch;

        private void CutHub()
        {
            _hubEpoch++;
            if (_groan != null)
                _groan.Stop();
            _boxGlowTo = 0f;
            _boxGlowLevel = 0f;
            if (_labZombie != null)
                _labZombie.SetActive(false);
        }

        private void HideHub()
        {
            CutHub();
            _gunView = false;
            _hubOn = false;
            _camHubTo = 0f;
            if (_hub != null)
                _hub.gameObject.SetActive(false);
        }

        private Transform _hubVary;
        private readonly List<(Light light, float baseIntensity, float seed)> _varyLights = new List<(Light, float, float)>();
        private readonly List<(Material mat, Color baseEmission, float seed)> _varyGlows = new List<(Material, Color, float)>();

        // What stays in the hub: Pack-a-Punch on the left (turned a little in) and the box (the perk machine on the right
        // and the chalk come with every visit: ShowHub)
        private void BuildHub(bool origins)
        {
            _hubHits.Clear();
            GameObject pap = Stand(_hub, MachinePrefab(origins ? "pap_origins" : "pap"), 1.75f, new Vector3(-2.35f, 0f, 0.6f), 20f, _hubLights, _hubGlows);
            if (pap != null)
                HubHit(pap, () => StartCoroutine(PapRun(pap, origins)));
            MakeSteam(_hub, new Vector3(-2.35f, 0.05f, 0.1f));
            // The mystery box in the middle, at the front
            GameObject box = ZombiesAssets.Box();
            if (box != null)
            {
                GameObject b = Instantiate(box, _hub, false);
                b.transform.localPosition = new Vector3(0f, 0f, -0.2f);
                b.transform.localRotation = Quaternion.identity;
                b.transform.localScale = Vector3.one * 0.35f;
                foreach (Collider c in b.GetComponentsInChildren<Collider>(true))
                    c.enabled = false;
                foreach (AudioSource a in b.GetComponentsInChildren<AudioSource>(true))
                    a.enabled = false;
                foreach (Light l in b.GetComponentsInChildren<Light>(true))
                {
                    l.cullingMask = 1 << Layer;
                    l.shadows = LightShadows.None;
                }
                SeatBox(b, 0.35f);
                SetLayer(b, Layer);
                HubHit(b, () => _boxAsk = true);
                StartCoroutine(BoxLoop(b));
            }
            StartCoroutine(Bench(new Vector3(1.25f, 0f, 1.6f)));
            StartCoroutine(ShadowWalker());
            SetLayer(_hub.gameObject, Layer);
        }

        // ---------- Dressing (user, 2026-11-26: "wall decals ... the chalk writing or the bloody hand print", "give the box
        // its yellow glow when open and sit it on its blocks and wood plank", "a chance for a zombie to stumble by", "the
        // ray gun or a wonder weapon on a table") ----------

        private static readonly Dictionary<string, Texture2D> DecalTextures = new Dictionary<string, Texture2D>();

        private static Texture2D DecalTexture(string name)
        {
            if (DecalTextures.TryGetValue(name, out Texture2D t) && t != null)
                return t;
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, anisoLevel = 4, name = "KZ_Lab_" + name };
            string file = Path.Combine(ZombiesPlugin.Dir, "decals", name + ".png");
            if (File.Exists(file))
                t.LoadImage(File.ReadAllBytes(file));
            DecalTextures[name] = t;
            return t;
        }

        // The original's blood hands, drips, smears and chalk (data\decals, as the maps use), on the room's three walls.
        // Unlit cut-outs: tinted down so they sit in the room's dim light
        private void WallDecals()
        {
            Color blood = new Color(0.62f, 0.6f, 0.6f, 0.92f), chalk = new Color(0.5f, 0.5f, 0.48f, 0.7f);
            Decal("blood_hand_01", 0, -3.55f, 1.35f, 0.3f, 14f, blood);
            Decal("blood_hand_01", 0, -3.2f, 1.05f, 0.27f, -6f, blood);
            Decal("blood_drips_02", 0, -1.05f, 3.75f, 0.42f, 0f, blood);
            Decal("blood_smear_02", 0, 1.1f, 0.55f, 1.3f, -4f, blood);
            Decal("blood_hand_03", 0, 3.55f, 1.55f, 0.36f, -10f, blood);
            Decal("decal_115_splatter", 0, -4.4f, 0.45f, 0.9f, 20f, new Color(0.55f, 0.55f, 0.55f, 0.75f));
            Decal("wall_scrawl", -1, 0.6f, 2.3f, 1.9f, -3f, chalk);
            Decal("chalk_follow_steps", -1, -1.1f, 0.85f, 1.4f, 2f, chalk);
            Decal("blood_spray_01", -1, -2.2f, 1.7f, 1f, 0f, blood);
            Decal("chalk_wishing", 1, -0.5f, 2.35f, 1.3f, 4f, chalk);
            Decal("blood_hand_05", 1, 1.4f, 1.5f, 0.22f, 8f, blood);
            Decal("blood_drips_03", 1, 2.3f, 3.4f, 0.4f, 0f, blood);
            // The Lab's name in gritty chalk, the back wall's middle, under the middle chalk gun (user, 2026-11-28: "lower
            // the dr ks lab chalk down"; drawn by tools\make_lab_sign.py)
            Decal("chalk_drk_lab", 0, 0f, 1.85f, 1.8f, -1.5f, new Color(0.62f, 0.61f, 0.58f, 0.85f));
        }

        // Where the walking zombie's line (z = ZombieZ) meets the side walls (at 70 degrees through x +-5.2)
        private const float ZombieZ = 2.05f;
        private static readonly float DoorX = 5.2f - ZombieZ * Mathf.Cos(70f * Mathf.Deg2Rad) / Mathf.Sin(70f * Mathf.Deg2Rad);

        /// <summary>
        /// A dark doorway in each side wall where the zombie comes in and goes out (user, 2026-11-28): a black opening that
        /// fades to the wall at its edges, a rough timber frame round it, and a couple of boards nailed across the top.
        /// </summary>
        private void Doorways()
        {
            var dark = new Material(Shader.Find("Sprites/Default")) { mainTexture = DoorDark(), color = Color.white, name = "KZ_Lab_doorway" };
            var wood = new Material(Shader.Find("Standard")) { color = new Color(0.16f, 0.12f, 0.09f), name = "KZ_Lab_doorframe" };
            wood.SetFloat("_Glossiness", 0.15f);
            foreach (int side in new[] { -1, 1 })
            {
                Quaternion rot = Quaternion.Euler(0f, 70f * side, 0f);
                Vector3 onWall = new Vector3(side * DoorX, 0f, ZombieZ);
                Vector3 inward = -(rot * Vector3.forward);
                Vector3 across = rot * Vector3.right;
                // The opening, just off the wall
                GameObject hole = Quad("Doorway", dark, onWall + Vector3.up * 1.2f + inward * 0.01f, rot, new Vector3(1.5f, 2.4f, 1f));
                hole.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                // The frame: two posts and a lintel, standing out of the wall
                void Beam(Vector3 centre, Vector3 size)
                {
                    GameObject b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    b.name = "Doorframe";
                    Object.Destroy(b.GetComponent<Collider>());
                    b.transform.SetParent(_room, false);
                    b.transform.localPosition = centre;
                    b.transform.localRotation = rot;
                    b.transform.localScale = size;
                    b.GetComponent<Renderer>().sharedMaterial = wood;
                    b.layer = Layer;
                }
                Beam(onWall + across * 0.72f + Vector3.up * 1.2f + inward * 0.05f, new Vector3(0.12f, 2.45f, 0.1f));
                Beam(onWall - across * 0.72f + Vector3.up * 1.2f + inward * 0.05f, new Vector3(0.12f, 2.45f, 0.1f));
                Beam(onWall + Vector3.up * 2.45f + inward * 0.05f, new Vector3(1.6f, 0.14f, 0.11f));
                // A board nailed across the top of it, slanted (boarded up, broken through below)
                GameObject board = GameObject.CreatePrimitive(PrimitiveType.Cube);
                board.name = "Doorboard";
                Object.Destroy(board.GetComponent<Collider>());
                board.transform.SetParent(_room, false);
                board.transform.localPosition = onWall + Vector3.up * 2.05f + inward * 0.09f;
                board.transform.localRotation = rot * Quaternion.Euler(0f, 0f, 9f * side);
                board.transform.localScale = new Vector3(1.55f, 0.16f, 0.03f);
                board.GetComponent<Renderer>().sharedMaterial = wood;
                board.layer = Layer;
            }
        }

        // Black in the middle, fading out at the sides and top (a dark hallway beyond), solid at the floor
        private static Texture2D _doorDark;

        private static Texture2D DoorDark()
        {
            if (_doorDark != null)
                return _doorDark;
            const int w = 64, h = 128;
            _doorDark = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float fx = Mathf.Abs((x + 0.5f) / w * 2f - 1f), fy = (y + 0.5f) / h;
                    float a = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.8f, 1f, fx)) * Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.9f, 1f, fy));
                    _doorDark.SetPixel(x, y, new Color(0.01f, 0.01f, 0.012f, a));
                }
            _doorDark.Apply();
            return _doorDark;
        }

        // Empty perk bottles strewn over the floor (user, 2026-11-28): Perk Beverages' own bottles, most lying on their
        // sides, one or two standing, round the sides and the front, clear of the machine and the gun heaps
        private static readonly (float x, float z, bool standing)[] BottleSpots =
        {
            (-3.7f, 0.5f, false), (-2.15f, -1.3f, false), (-4.2f, -0.6f, true), (2.3f, -1.25f, false), (3.9f, 0.3f, false), (3.55f, -0.85f, true),
        };

        private IEnumerator StrewBottles()
        {
            List<string> bottles = ZombiesPerks.AllBottles();
            if (bottles.Count == 0 || !Singleton<ItemFactory>.Instantiated)
                yield break;
            var rng = new System.Random();
            var root = new GameObject("Bottles").transform;
            root.SetParent(_room, false);
            int made = 0;
            for (int i = 0; i < BottleSpots.Length; i++)
            {
                Item item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), bottles[rng.Next(bottles.Count)], null);
                if (item == null)
                    continue;
                GameObject go = null;
                yield return BoxGuns.MakeItemModel(item, m => go = m);
                if (go == null || root == null)
                {
                    if (go != null)
                        Destroy(go);
                    continue;
                }
                go.transform.SetParent(root, false);
                foreach (Collider c in go.GetComponentsInChildren<Collider>(true))
                    c.enabled = false;
                foreach (Light l in go.GetComponentsInChildren<Light>(true))
                    l.enabled = false;
                SetLayer(go, Layer);
                // About a bottle's size (26 cm tall), its long side found from what's drawn
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                Bounds b = BoxGuns.VisibleBounds(go);
                float tall = Mathf.Max(b.size.x, b.size.y, b.size.z);
                if (tall > 0.001f)
                    go.transform.localScale = Vector3.one * (0.26f / tall);
                // Its long axis upright first, then laid over (or left standing), turned any way about the floor
                b = BoxGuns.VisibleBounds(go);
                Quaternion up = b.size.y >= b.size.x && b.size.y >= b.size.z ? Quaternion.identity
                    : b.size.x >= b.size.z ? Quaternion.Euler(0f, 0f, 90f) : Quaternion.Euler(90f, 0f, 0f);
                var spot = BottleSpots[i];
                Quaternion lay = spot.standing ? Quaternion.identity : Quaternion.Euler(0f, 0f, 90f + (float)rng.NextDouble() * 6f - 3f);
                go.transform.rotation = _room.rotation * Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f) * lay * up;
                // Resting on the floor where it's put
                Physics.SyncTransforms();
                b = BoxGuns.VisibleBounds(go);
                Vector3 want = _room.TransformPoint(new Vector3(spot.x, 0f, spot.z));
                go.transform.position += new Vector3(want.x - b.center.x, _room.position.y - b.min.y, want.z - b.center.z);
                made++;
            }
            ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: {made} perk bottle(s) strewn on the floor");
        }

        // wall 0: the back; -1 the left; 1 the right. x along the wall, y up from the floor, w wide (its height from the picture)
        private void Decal(string name, int wall, float x, float y, float w, float turn, Color tint)
        {
            Texture2D tex = DecalTexture(name);
            if (tex.width <= 2)
                return;
            Vector3 wallAt = wall == 0 ? new Vector3(0f, 3f, 2.4f) : new Vector3(5.2f * wall, 3f, 0f);
            Quaternion rot = wall == 0 ? Quaternion.identity : Quaternion.Euler(0f, 70f * wall, 0f);
            var m = new Material(Shader.Find("Sprites/Default")) { mainTexture = tex, color = tint, name = "KZ_Lab_decal_" + name };
            float h = w * tex.height / Mathf.Max(1f, tex.width);
            // Just off the wall, toward the room
            Vector3 at = wallAt + rot * new Vector3(x, y - 3f, 0f) - rot * Vector3.forward * 0.012f;
            GameObject q = Quad("Decal " + name, m, at, rot * Quaternion.Euler(0f, 0f, turn), new Vector3(w, h, 1f));
            q.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // The box as it stands in a match: on its cinder blocks, with the empty spot's wooden plank between them and it
        private Light _boxGlow;
        private Renderer _boxHaze;
        private float _boxGlowLevel, _boxGlowTo;
        private static readonly Color BoxGlowColour = new Color(1f, 0.78f, 0.35f);

        private void SeatBox(GameObject b, float scale)
        {
            Transform root = b.transform;
            Transform foot = root.Find("StandHeight");
            float lift = foot != null ? -foot.localPosition.y : 0f;
            Transform stand = root.Find("Stand");
            float plankTop = 0f;
            Transform plankT = null;
            Transform fakePlank = ZombiesAssets.Fake()?.transform.Find("Plank");
            if (fakePlank != null)
            {
                GameObject plank = Instantiate(fakePlank.gameObject, root, false);
                plank.name = "Plank";
                plankT = plank.transform;
                FixShaders(plank);
                Renderer pr = plank.GetComponentInChildren<Renderer>();
                if (pr != null)
                {
                    Vector3 top = root.InverseTransformPoint(pr.bounds.max), bottom = root.InverseTransformPoint(pr.bounds.min);
                    plankTop = Mathf.Abs(top.y - bottom.y);
                    // Its top at the box's floor: the box rests on it, it on the blocks
                    plank.transform.localPosition += Vector3.down * Mathf.Max(top.y, bottom.y);
                }
            }
            if (stand != null)
                stand.localPosition += Vector3.down * plankTop;
            root.localPosition = new Vector3(root.localPosition.x, (lift + plankTop) * scale, root.localPosition.z);

            // The question marks glow warm yellow, as in a match
            foreach (Renderer r in b.GetComponentsInChildren<Renderer>(true))
                foreach (Material mat in r.materials)
                    if (mat != null && mat.name.Contains("qmark") && mat.HasProperty("_EmissionColor"))
                    {
                        mat.EnableKeyword("_EMISSION");
                        mat.SetColor("_EmissionColor", new Color(1f, 0.75f, 0.25f) * 1.5f);
                    }

            // Open, a warm yellow light pours out of it and a haze hangs over it
            Bounds body = new Bounds();
            bool any = false;
            foreach (Renderer r in b.GetComponentsInChildren<Renderer>(true))
            {
                if (stand != null && r.transform.IsChildOf(stand) || plankT != null && r.transform.IsChildOf(plankT))
                    continue;
                if (!any)
                    body = r.bounds;
                else
                    body.Encapsulate(r.bounds);
                any = true;
            }
            Vector3 lid = any ? new Vector3(body.center.x, body.max.y, body.center.z) : root.position + Vector3.up * 0.4f;
            var glowGo = new GameObject("KZ_LabBoxGlow");
            glowGo.transform.SetParent(_hub, true);
            glowGo.transform.position = lid + Vector3.up * 0.18f;
            _boxGlow = glowGo.AddComponent<Light>();
            _boxGlow.type = LightType.Point;
            _boxGlow.color = BoxGlowColour;
            _boxGlow.range = 2.4f;
            _boxGlow.intensity = 0f;
            _boxGlow.cullingMask = 1 << Layer;
            _boxGlow.renderMode = LightRenderMode.ForcePixel;
            _boxGlow.shadows = LightShadows.None;
            var haze = new Material(Shader.Find("Sprites/Default")) { mainTexture = SoftPuff(), color = new Color(BoxGlowColour.r, BoxGlowColour.g, BoxGlowColour.b, 0f), name = "KZ_LabBoxHaze" };
            float width = any ? body.size.x * 1.5f : 1f;
            GameObject hq = Quad("BoxHaze", haze, _hub.InverseTransformPoint(lid + Vector3.up * 0.12f), Quaternion.identity, new Vector3(width, width * 0.55f, 1f), _hub);
            _boxHaze = hq.GetComponent<Renderer>();
            _boxHaze.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _boxGlowLevel = _boxGlowTo = 0f;
        }

        // ---------- The hub's machines and box, used by clicking them (user, 2026-11-26) ----------

        private readonly List<(Collider hit, System.Action click)> _hubHits = new List<(Collider, System.Action)>();
        private bool _boxAsk, _papRunning;

        // A click area round what's set out (a trigger box on its own layer: the room's colliders are off)
        private void HubHit(GameObject go, System.Action click)
        {
            // Its visible body only: Pack-a-Punch's big light mesh made its area cover the whole hub, so clicks on the box
            // went to it (user, 2026-11-26: "the box one wont work")
            Bounds b = MachineBounds(go);
            var hitGo = new GameObject("KZ_HubHit");
            hitGo.transform.SetParent(go.transform, false);
            hitGo.transform.position = b.center;
            hitGo.transform.rotation = Quaternion.identity;
            Vector3 s = go.transform.lossyScale;
            var box = hitGo.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(Mathf.Max(b.size.x, 0.05f) / Mathf.Max(0.0001f, Mathf.Abs(s.x)), Mathf.Max(b.size.y, 0.05f) / Mathf.Max(0.0001f, Mathf.Abs(s.y)),
                Mathf.Max(b.size.z, 0.05f) / Mathf.Max(0.0001f, Mathf.Abs(s.z)));
            hitGo.layer = Layer;
            _hubHits.Add((box, click));
        }

        /// <summary>The hub's box and machines answer clicks (the Lab's INTERACTABLES toggle, remembered).</summary>
        public static bool Interactive
        {
            get => PlayerPrefs.GetInt("KZ_LabInteractables", 1) == 1;
            set
            {
                PlayerPrefs.SetInt("KZ_LabInteractables", value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        private System.Action HubTarget(Vector2 screen)
        {
            if (!_hubOn || _cam == null || !_cam.enabled || !Interactive)
                return null;
            _hubHits.RemoveAll(h => h.hit == null);
            Ray ray = _cam.ScreenPointToRay(new Vector3(screen.x * _cam.pixelWidth / Screen.width, screen.y * _cam.pixelHeight / Screen.height, 0f));
            float best = float.MaxValue;
            System.Action pick = null;
            foreach (var (hit, click) in _hubHits)
                if (hit.gameObject.activeInHierarchy && hit.Raycast(ray, out RaycastHit h, 60f) && h.distance < best)
                {
                    best = h.distance;
                    pick = click;
                }
            return pick;
        }

        /// <summary>The mouse over the box or a machine in the hub.</summary>
        public bool HubHovered(Vector2 screen) => HubTarget(screen) != null;

        /// <summary>A click in the hub: the box opens, Pack-a-Punch runs, the perk machine plays its jingle.</summary>
        public bool HubClick(Vector2 screen)
        {
            System.Action click = HubTarget(screen);
            click?.Invoke();
            return click != null;
        }

        // One of a prefab's own sounds (its "Audio_<name>" source; the Lab is far from the listener, so played flat here)
        private void PlayFrom(GameObject from, string name, float volume)
        {
            AudioSource src = from != null ? from.GetComponentsInChildren<AudioSource>(true).FirstOrDefault(a => a.name == "Audio_" + name || a.name == name) : null;
            PlayFlat(src?.clip, volume);
        }

        private void PlayFlat(AudioClip clip, float volume)
        {
            if (clip == null)
                return;
            if (_groan == null)
            {
                _groan = gameObject.AddComponent<AudioSource>();
                _groan.spatialBlend = 0f;
                _groan.playOnAwake = false;
            }
            _groan.PlayOneShot(clip, volume);
        }

        private static AudioClip BundleClip(string bundleWord, string name)
        {
            AssetBundle bundle = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(b => b != null && b.name.Contains(bundleWord));
            return bundle != null ? bundle.LoadAsset<AudioClip>(name) : null;
        }

        // Pack-a-Punch takes a gun, churns and hands it back: its own animations and sounds
        private IEnumerator PapRun(GameObject pap, bool origins)
        {
            if (_papRunning || pap == null)
                yield break;
            _papRunning = true;
            Animator a = pap.GetComponentsInChildren<Animator>(true).FirstOrDefault(x => x.gameObject.name != "pap_flag");
            void State(string s)
            {
                if (a != null && a.HasState(0, Animator.StringToHash(s)))
                    a.Play(s, 0, 0f);
            }
            // Just its sting (user, 2026-11-26: "not the upgrade noises just the sting noise")
            // The Origins machine its own (its power coming on), the classic its sting (user, 2026-11-26)
            AudioClip sting = BundleClip("pap_hideout", origins ? "pap_origins_power_on" : "pap_sting");
            PlayFlat(sting, origins ? 0.6f : 0.4f);
            yield return Wait(sting != null ? sting.length : 2f);
            _papRunning = false;
        }

        // The perk machine's jingle (and its lights brighter for it)
        private float _jingleUntil;

        private void PerkJingle(GameObject machine, string perk)
        {
            if (Time.unscaledTime < _jingleUntil)
                return;
            // Its sting (user, 2026-11-26: "the perk machines should play the sting")
            AudioSource own = machine != null ? machine.GetComponentsInChildren<AudioSource>(true).FirstOrDefault(s => s.name.Contains("Sting")) : null;
            AudioClip clip = own?.clip ?? BundleClip("perk_beverages", perk + "_sting");
            // As loud as the hub's other sounds (user, 2026-11-27: the stings were too loud): they're mastered hot (about
            // -12 dB on average, the wall buy -18), so well under the rest
            PlayFlat(clip, 0.26f);
            _jingleUntil = Time.unscaledTime + (clip != null ? clip.length : 2f);
        }

        // Bundled shaders the game can't run (pink): the game's own of the same name
        private static void FixShaders(GameObject go)
        {
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                foreach (Material mat in r.sharedMaterials)
                {
                    if (mat == null || mat.shader == null || mat.shader.isSupported)
                        continue;
                    Shader own = Shader.Find(mat.shader.name);
                    if (own != null)
                        mat.shader = own;
                }
        }

        // A bench at the back (a plank on cinder blocks, as the box stands), a wonder weapon lying on it
        private IEnumerator Bench(Vector3 at)
        {
            GameObject box = ZombiesAssets.Box();
            Transform blockTemplate = box?.transform.Find("Stand/CinderBlock_0");
            Transform plankTemplate = ZombiesAssets.Fake()?.transform.Find("Plank");
            if (blockTemplate == null || plankTemplate == null)
                yield break;
            var bench = new GameObject("Bench").transform;
            bench.SetParent(_hub, false);
            bench.localPosition = at;
            bench.localRotation = Quaternion.Euler(0f, -8f, 0f);
            bench.localScale = Vector3.one * 0.35f;
            GameObject plank = Instantiate(plankTemplate.gameObject, bench, false);
            FixShaders(plank);
            Renderer pr = plank.GetComponentInChildren<Renderer>();
            if (pr == null)
                yield break;
            Vector3 a = bench.InverseTransformPoint(pr.bounds.min), c = bench.InverseTransformPoint(pr.bounds.max);
            Vector3 lo = Vector3.Min(a, c), hi = Vector3.Max(a, c);
            // Blocks three high under each end (block height: 0.26 m in a match, so 0.26 / 0.35 here)
            const float blockH = 0.26f / 0.35f;
            const int high = 3;
            foreach (float end in new[] { lo.x + (hi.x - lo.x) * 0.16f, hi.x - (hi.x - lo.x) * 0.16f })
                for (int k = 0; k < high; k++)
                {
                    GameObject blk = Instantiate(blockTemplate.gameObject, bench, false);
                    FixShaders(blk);
                    blk.transform.localPosition = new Vector3(end, blockH * (k + 0.5f), (lo.z + hi.z) * 0.5f);
                    blk.transform.localRotation = Quaternion.Euler(0f, (k % 2 == 0 ? 2f : -5f) + end * 3f, 0f);
                }
            plank.transform.localPosition += Vector3.up * (blockH * high - lo.y);
            SetLayer(bench.gameObject, Layer);
            float top = bench.TransformPoint(new Vector3(0f, blockH * high + (hi.y - lo.y), 0f)).y;
            Vector3 middle = bench.TransformPoint(new Vector3((lo.x + hi.x) * 0.5f, 0f, (lo.z + hi.z) * 0.5f));

            // A wonder weapon from the box's list, lying on its side on the plank, turned a little toward the room
            List<BoxGuns.Gun> wonders = BoxGuns.BoxGunList().Where(g => g.Role == "box_wonder").ToList();
            if (wonders.Count == 0)
                yield break;
            BoxGuns.Gun gun = wonders[Random.Range(0, wonders.Count)];
            BoxGuns.Model made = null;
            yield return BoxGuns.MakeModel(gun, m => made = m);
            if (made?.Go == null)
                yield break;
            if (bench == null)
            {
                Destroy(made.Go);
                yield break;
            }
            made.Go.transform.SetParent(_hub, true);
            foreach (Light l in made.Go.GetComponentsInChildren<Light>(true))
                l.cullingMask = 0;
            // A gun lies on its side; the Cymbal Monkey sits up as it should (user, 2026-11-26)
            bool sitsUp = gun.Id == BoxGuns.MonkeyId;
            made.Go.transform.rotation = sitsUp ? _hub.rotation * Quaternion.Euler(0f, 180f - 14f, 0f)
                : _hub.rotation * Quaternion.Euler(0f, -14f, 0f) * Quaternion.Euler(-84f, 0f, 0f) * made.Align;
            Bounds gb = BoxGuns.VisibleBounds(made.Go);
            made.Go.transform.position += new Vector3(middle.x - gb.center.x, top - gb.min.y + 0.003f, middle.z - gb.center.z);
            SetLayer(made.Go, Layer);
            made.Go.SetActive(true);
        }

        private GameObject _labZombie;
        private bool _labZombieTried;
        private static bool _zombieScriptsLogged;

        // The zombie walks across the back of the room, in front of the wall, from behind one side wall to the other
        private IEnumerator ZombieWalksBy(int dir)
        {
            GameObject z = _labZombie;
            var walk = z.GetComponent<ZombieMenuWalk>();
            // From one dark doorway to the other (user, 2026-11-28: "he comes through the wall no like dark hallway"): the
            // side walls meet his line at x +-DoorX
            float speed = Random.Range(0.6f, 0.85f), x = -DoorX * dir;
            if (walk != null)
            {
                // An original walk cycle (user, 2026-11-28: "still looks clunky"), walked at its own ground speed (a little
                // slower or quicker, the cycle with it) so its feet stay planted
                float own = walk.Pick();
                if (own > 0.05f)
                {
                    walk.Rate = Mathf.Clamp(speed / own, 0.75f, 1.15f);
                    speed = own * walk.Rate;
                }
                else
                    walk.Rate = speed / Mathf.Max(0.3f, ZombiesAnim.WalkClipSpeed?.Value ?? 1.3f);
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the zombie walks by: {walk.ClipName} at {speed:0.00} m/s (cycle x{walk.Rate:0.00})");
            }
            z.transform.localRotation = Quaternion.Euler(0f, dir > 0 ? 90f : -90f, 0f);
            z.transform.localPosition = new Vector3(x, 0f, 2.05f);
            z.SetActive(true);
            // Every part drawn, on the Lab's layer, never culled for its bounds (its skins were rigged onto another
            // skeleton: their bounds may not follow it). The body's own scripts and LOD switching off: the user still saw
            // nothing walk by (2026-11-27) though it crossed the middle of the view
            foreach (LODGroup lg in z.GetComponentsInChildren<LODGroup>(true))
                lg.enabled = false;
            // Only the game's scripts that cull or hide (the skinning's own must keep running); said once in the log
            var stopped = new List<string>();
            foreach (MonoBehaviour mb in z.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || !mb.enabled || mb.GetType().Assembly == typeof(ZombiesLabScene).Assembly)
                    continue;
                string tn = mb.GetType().Name.ToLowerInvariant();
                if (tn.Contains("cull") || tn.Contains("visib") || tn.Contains("lod"))
                {
                    mb.enabled = false;
                    stopped.Add(mb.GetType().Name);
                }
            }
            if (stopped.Count > 0 && !_zombieScriptsLogged)
            {
                _zombieScriptsLogged = true;
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the zombie's hiding scripts switched off: {string.Join(", ", stopped.Distinct())}");
            }
            Renderer[] parts = z.GetComponentsInChildren<Renderer>(true);
            int shown = ShowAll(parts);
            bool logged = false;
            if (Random.value < 0.7f)
            {
                AudioClip clip = ZombiesWav.Load(Path.Combine(ZombiesPlugin.Dir, "sounds"), "zm_zvox_amb_" + Random.Range(0, 6));
                PlayFlat(clip, 0.3f);
            }
            while (z != null && x * dir < DoorX && _hubOn && _cam != null && _cam.enabled)
            {
                x += speed * dir * Time.unscaledDeltaTime;
                z.transform.localPosition = new Vector3(x, 0f, 2.05f);
                // Kept drawn every frame (anything of the game's that turns it off again loses)
                ShowAll(parts);
                if (!logged && Mathf.Abs(x) < 0.3f)
                {
                    // What was drawn as it crosses the middle: Unity's own isVisible (drawn by any camera last frame), the
                    // parts' real bounds (skinned: they follow the bones), their shaders
                    logged = true;
                    Vector3 vp = _cam.WorldToViewportPoint(z.transform.position + Vector3.up * 1f);
                    int drawn = 0;
                    Bounds? all = null;
                    var shaders = new HashSet<string>();
                    foreach (Renderer r in parts)
                    {
                        if (r == null)
                            continue;
                        if (r.isVisible)
                            drawn++;
                        if (all == null)
                            all = r.bounds;
                        else
                        {
                            Bounds bb = all.Value;
                            bb.Encapsulate(r.bounds);
                            all = bb;
                        }
                        foreach (Material m in r.sharedMaterials)
                            if (m != null && m.shader != null)
                                shaders.Add(m.shader.name);
                    }
                    Bounds b = all ?? new Bounds(z.transform.position, Vector3.zero);
                    Vector3 bc = _cam.WorldToViewportPoint(b.center);
                    ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the zombie crosses the middle ({shown} parts, {drawn} drawn last frame, {b.size.y:0.00} m tall, " +
                                              $"its middle at viewport {bc.x:0.00},{bc.y:0.00} depth {bc.z:0.0}, root at {vp.x:0.00},{vp.y:0.00}; " +
                                              $"camera mask {(_cam.cullingMask & (1 << Layer)) != 0}; shaders {string.Join(", ", shaders)})");
                }
                yield return null;
            }
            if (z != null)
                z.SetActive(false);
        }

        // Every part on, drawn (not shadows only, never forced off), on the Lab's layer; how many are in the scene
        private static int ShowAll(Renderer[] parts)
        {
            int shown = 0;
            foreach (Renderer r in parts)
            {
                if (r == null)
                    continue;
                if (r.gameObject.layer != Layer)
                    r.gameObject.layer = Layer;
                r.enabled = true;
                r.forceRenderingOff = false;
                if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly)
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                if (r is SkinnedMeshRenderer smr)
                    smr.updateWhenOffscreen = true;
                if (r.gameObject.activeInHierarchy)
                    shown++;
            }
            return shown;
        }

        // Now and then a zombie's shadow shambles across the back wall, groaning (frames: tools\make_zombie_shadow.py)
        private AudioSource _groan;

        private IEnumerator ShadowWalker()
        {
            var frames = new Texture2D[4];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = LoadPng("zombie_shadow_" + i, false);
                frames[i].wrapMode = TextureWrapMode.Clamp;
            }
            if (frames[0].width <= 2)
                yield break;
            var m = new Material(Shader.Find("Sprites/Default")) { mainTexture = frames[0], color = new Color(0f, 0f, 0f, 0f), name = "KZ_LabZombieShadow" };
            const float h = 2.5f, w = h * 0.5f;
            GameObject q = Quad("ZombieShadow", m, new Vector3(0f, h * 0.5f, 2.392f), Quaternion.identity, new Vector3(w, h, 1f), _hub);
            q.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            q.layer = Layer;
            q.SetActive(false);
            if (_groan == null)
            {
                _groan = gameObject.AddComponent<AudioSource>();
                _groan.spatialBlend = 0f;
                _groan.playOnAwake = false;
            }
            float wait = Random.Range(8f, 20f);
            // Our zombie made up front (it takes a moment), so the first one by can be it
            while (q != null && _labZombie == null && !_labZombieTried)
            {
                if (_hubOn && _cam != null && _cam.enabled)
                {
                    _labZombieTried = true;
                    yield return ZombiesLabZombie.Make(_room, Layer, z => _labZombie = z);
                    break;
                }
                yield return null;
            }
            while (q != null)
            {
                yield return Wait(wait);
                wait = Random.Range(25f, 70f);
                // Only while the Lab is on screen (its groan was heard on the normal game's menus: user, 2026-11-26)
                if (!_hubOn || q == null || _cam == null || !_cam.enabled)
                    continue;
                int dir = Random.value < 0.5f ? 1 : -1;
                // One of our own zombies, if it can be made (once); else its shadow on the wall
                if (_labZombie == null && !_labZombieTried)
                {
                    _labZombieTried = true;
                    yield return ZombiesLabZombie.Make(_room, Layer, z => _labZombie = z);
                }
                if (_labZombie != null)
                {
                    yield return ZombieWalksBy(dir);
                    continue;
                }
                float from = -6.8f * dir, to = 6.8f * dir, x = from, walked = 0f;
                float speed = Random.Range(0.45f, 0.7f);
                q.SetActive(true);
                if (Random.value < 0.6f)
                {
                    AudioClip clip = ZombiesWav.Load(Path.Combine(ZombiesPlugin.Dir, "sounds"), "zm_zvox_amb_" + Random.Range(0, 6));
                    if (clip != null)
                        _groan.PlayOneShot(clip, 0.3f);
                }
                while (q != null && (to - x) * dir > 0f && _hubOn && _cam != null && _cam.enabled)
                {
                    float dt = Time.unscaledDeltaTime, t = Time.unscaledTime;
                    // A shamble: lurching on, near stopping between steps
                    float lurch = 0.45f + 0.55f * Mathf.Abs(Mathf.Sin(walked * 4.2f));
                    float step = speed * lurch * dt;
                    x += step * dir;
                    walked += step;
                    int f = (int)(walked / 0.16f) % frames.Length;
                    m.mainTexture = frames[f];
                    // Fades in and out at the edges, darkest in the middle; the odd stagger off the line
                    float edge = Mathf.Clamp01((6.8f - Mathf.Abs(x)) / 1.6f);
                    m.color = new Color(0f, 0f, 0f, 0.5f * edge);
                    q.transform.localPosition = new Vector3(x, h * 0.5f + Mathf.Sin(walked * 8.4f) * 0.015f, 2.392f);
                    q.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(t * 0.9f) * 2.5f * dir);
                    q.transform.localScale = new Vector3(w * dir, h, 1f);
                    yield return null;
                }
                if (q != null)
                    q.SetActive(false);
            }
        }

        private GameObject Stand(Transform parent, GameObject prefab, float height, Vector3 at, float turn,
            List<(Light, float, float)> lights, List<(Material, Color, float)> glows)
        {
            if (prefab == null)
                return null;
            GameObject go = Instantiate(prefab, parent, false);
            go.transform.localRotation = Quaternion.Euler(0f, turn, 0f) * FaceCamera;
            Bounds b = Bounds(go);
            if (b.size.y > 0.0001f)
                go.transform.localScale = Vector3.one * (height / b.size.y);
            b = Bounds(go);
            go.transform.position += _hub.TransformPoint(at) - new Vector3(b.center.x, b.min.y, b.center.z);
            Glowing(go, lights, glows);
            return go;
        }

        private void WallBuys(Transform parent)
        {
            string dir = Path.Combine(ZombiesPlugin.Dir, "chalk");
            List<string> files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.png").OrderBy(_ => Random.value).Take(3).ToList() : new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                tex.LoadImage(File.ReadAllBytes(files[i]));
                var m = new Material(Shader.Find("Sprites/Default")) { mainTexture = tex, color = new Color(0.92f, 0.9f, 0.86f, 0.85f) };
                // Three, the Lab's name below the middle one (user, 2026-11-28: "lower the dr ks lab chalk down return to 3 chalk guns").
                // Each outline as long as its gun (a little over life size, it's high on the wall): every chalk was 1.3 m
                // wide, so a pistol's or the Ray Gun's (which fills its picture) came out huge (user, 2026-11-26)
                string id = Path.GetFileNameWithoutExtension(files[i]);
                Rect drawnArea = ChalkAreaOf(tex);
                float w = Mathf.Clamp(GunLength(id) * 1.3f / Mathf.Max(0.15f, drawnArea.width), 0.4f, 2.6f), h = w * tex.height / Mathf.Max(1f, tex.width);
                GameObject chalk = Quad("Chalk", m, new Vector3(-1.9f + i * 1.9f, 2.55f, 2.38f), Quaternion.identity, new Vector3(w, h, 1f), parent);
                // The drawn outline's middle on the spot, not the picture's: each gun's outline sits at its own height in its
                // picture, so one chalk came out higher or lower than the others (user, 2026-11-28)
                Vector3 drawnMiddle = chalk.transform.TransformPoint(new Vector3(drawnArea.center.x - 0.5f, drawnArea.center.y - 0.5f, 0f));
                chalk.transform.position -= drawnMiddle - chalk.transform.position;
                // Clicked, its gun slides out of the wall with the wall buy's sound, as in a match (user, 2026-11-26); it
                // stays out until the hub comes back (a new set of chalk each time)
                string gunId = Path.GetFileNameWithoutExtension(files[i]);
                bool used = false;
                HubHit(chalk, () =>
                {
                    if (used)
                        return;
                    used = true;
                    StartCoroutine(WallGunOut(chalk, gunId, w));
                });
            }
        }

        private static readonly Dictionary<Texture, Rect> ChalkAreas = new Dictionary<Texture, Rect>();

        // A gun's rough length (its class), for its chalk's size
        private static float GunLength(string id)
        {
            switch (id)
            {
                case "raygun":
                case "raygunmk2":
                    return 0.4f;
                case "thundergun":
                    return 0.95f;
                case "wunderwaffe":
                    return 1.1f;
            }
            string cls = ZombiesMastery.Guns().FirstOrDefault(g => g.Build?.Id == id)?.Class;
            switch (cls)
            {
                case "pistol":
                    return 0.3f;
                case "smg":
                    return 0.6f;
                case "shotgun":
                    return 1f;
                case "sniper":
                    return 1.15f;
                case "lmg":
                    return 1.1f;
                case "launcher":
                    return 0.8f;
                default:
                    return 0.9f;
            }
        }

        private static Rect ChalkArea(GameObject chalk) => ChalkAreaOf(chalk.GetComponent<Renderer>()?.sharedMaterial?.mainTexture as Texture2D);

        private static Rect ChalkAreaOf(Texture2D tex)
        {
            if (tex == null)
                return new Rect(0f, 0f, 1f, 1f);
            if (ChalkAreas.TryGetValue(tex, out Rect done))
                return done;
            Rect r = new Rect(0f, 0f, 1f, 1f);
            try
            {
                Color32[] px = tex.GetPixels32();
                int w = tex.width, h = tex.height, x0 = w, y0 = h, x1 = -1, y1 = -1;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (px[y * w + x].a > 40)
                        {
                            if (x < x0) x0 = x;
                            if (x > x1) x1 = x;
                            if (y < y0) y0 = y;
                            if (y > y1) y1 = y;
                        }
                if (x1 >= x0 && y1 >= y0)
                    r = Rect.MinMaxRect(x0 / (float)w, y0 / (float)h, (x1 + 1) / (float)w, (y1 + 1) / (float)h);
            }
            catch
            {
                // Not readable: the whole picture
            }
            ChalkAreas[tex] = r;
            return r;
        }

        // The chalk's gun, side on as the chalk draws it, out of the wall to just in front of its outline
        private IEnumerator WallGunOut(GameObject chalk, string gunId, float width)
        {
            // Any gun of ours (the box's list left out the wall-only ones: the Mosin and KS-23 chalks did nothing, user 2026-11-27)
            BoxGuns.Gun gun = BoxGuns.FindGun(gunId) ?? BoxGuns.BoxGunList().FirstOrDefault(g => g.Id == gunId);
            if (gun == null)
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: no gun '{gunId}' for its chalk");
            if (gun == null || chalk == null)
                yield break;
            AudioClip sound = ZombiesWav.Load(Path.Combine(ZombiesPlugin.Dir, "sounds"), "zm_wallbuy");
            PlayFlat(sound, 0.8f);
            BoxGuns.Model made = null;
            yield return BoxGuns.MakeModel(gun, mm => made = mm);
            if (made?.Go == null)
                yield break;
            if (chalk == null)
            {
                Destroy(made.Go);
                yield break;
            }
            GameObject go = made.Go;
            go.transform.SetParent(chalk.transform.parent, true);
            foreach (Light l in go.GetComponentsInChildren<Light>(true))
                l.cullingMask = 0;
            // Turned to its outline (the way the chalk tool laid it, seen from the room: it faced the wrong way, user 2026-11-26)
            go.transform.rotation = _hub.rotation * Quaternion.Euler(0f, 180f, 0f) * made.Align;
            // Fitted to the outline itself (it fills only part of its picture: the M1911's is the left third), not the
            // whole picture (user, 2026-11-26: "chalk interactables seem to not work entirely properly")
            Rect drawn = ChalkArea(chalk);
            Vector3 centre = chalk.transform.TransformPoint(new Vector3(drawn.center.x - 0.5f, drawn.center.y - 0.5f, 0f));
            float wantW = drawn.width * chalk.transform.lossyScale.x, wantH = drawn.height * chalk.transform.lossyScale.y;
            Bounds b = BoxGuns.VisibleBounds(go);
            float k = Mathf.Min(wantW / Mathf.Max(0.01f, b.size.x), wantH / Mathf.Max(0.01f, b.size.y));
            go.transform.localScale *= k;
            SetLayer(go, Layer);
            go.SetActive(true);
            // A little light on it: that height of the wall is dark
            var lightGo = new GameObject("KZ_WallGunLight");
            lightGo.transform.SetParent(go.transform.parent, false);
            lightGo.transform.position = centre - chalk.transform.forward * 0.6f + Vector3.up * 0.2f;
            Light lit = lightGo.AddComponent<Light>();
            lit.type = LightType.Point;
            lit.color = new Color(1f, 0.9f, 0.75f);
            lit.range = 1.6f;
            lit.intensity = 1.3f;
            lit.cullingMask = 1 << Layer;
            lit.shadows = LightShadows.None;
            Vector3 outOf = -chalk.transform.forward; // the wall faces the room along -Z
            Vector3 from = centre - outOf * 0.3f, to = centre + outOf * 0.12f;
            float start = Time.unscaledTime, time = 1.6f;
            while (go != null && Time.unscaledTime < start + time)
            {
                float t = Mathf.Clamp01((Time.unscaledTime - start) / time);
                float e = 1f - (1f - t) * (1f - t) * (1f - t);
                Bounds now = BoxGuns.VisibleBounds(go);
                go.transform.position += Vector3.Lerp(from, to, e) - now.center;
                yield return null;
            }
        }

        // The box, over and over: open, the guns flashing past, one offered, it sinks back unclaimed, close, a rest
        private IEnumerator BoxLoop(GameObject box)
        {
            Animator lid = box.GetComponent<Animator>();
            Animator pivot = box.transform.Find("WeaponPivot")?.GetComponent<Animator>();
            Transform tag = box.transform.Find("WeaponPivot/tag_origin");
            Light light = box.transform.Find("BoxLight")?.GetComponent<Light>();
            float lightBase = light != null ? light.intensity : 0f;
            Play(lid, "idle");
            Play(pivot, "down");
            var models = new List<BoxGuns.Model>();
            foreach (BoxGuns.Gun gun in BoxGuns.BoxGunList().Where(g => g.Id != BoxGuns.MonkeyId).OrderBy(_ => Random.value).Take(9).ToList())
            {
                BoxGuns.Model made = null;
                yield return BoxGuns.MakeModel(gun, m => made = m);
                if (made?.Go == null)
                    continue;
                if (box == null)
                {
                    Destroy(made.Go);
                    yield break;
                }
                made.Go.transform.SetParent(_hub, true);
                SetLayer(made.Go, Layer);
                foreach (Light l in made.Go.GetComponentsInChildren<Light>(true))
                    l.cullingMask = 0;
                made.Go.SetActive(false);
                models.Add(made);
            }
            if (models.Count == 0 || tag == null)
                yield break;
            var frames = new[] { 0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 27, 30, 34, 38, 43, 49, 56, 64, 74, 86, 100 };
            BoxGuns.Model shown = null;
            void Show(BoxGuns.Model m)
            {
                if (shown?.Go != null)
                    shown.Go.SetActive(false);
                shown = m;
                if (m?.Go == null)
                    return;
                m.Go.SetActive(true);
                Follow(m, tag, box);
            }
            while (box != null)
            {
                // Opened by a click (user, 2026-11-26: "click on the mystery box to open it rather than it do it itself")
                _boxAsk = false;
                while (box != null && !_boxAsk)
                    yield return null;
                if (box == null)
                    yield break;
                // Leaving the hub cuts it off where it is (user, 2026-11-26)
                int epoch = _hubEpoch;
                bool Cut() => box == null || epoch != _hubEpoch;
                Play(lid, "open");
                _boxGlowTo = 1f;
                PlayFrom(box, "Open", 0.7f);
                PlayFrom(box, "Music", 0.45f);
                // Where the pivot rests in the box: the offered gun sinks back down to here (as in a match)
                float restY = tag.position.y;
                for (float until = Time.unscaledTime + 0.4f; Time.unscaledTime < until; )
                {
                    if (Cut())
                        goto shut;
                    yield return null;
                }
                Play(pivot, "rise");
                float start = Time.unscaledTime;
                BoxGuns.Model last = null;
                foreach (int f in frames)
                {
                    while (Time.unscaledTime < start + f / 30f)
                    {
                        if (Cut())
                            goto shut;
                        Follow(shown, tag, box);
                        if (light != null)
                            light.intensity = lightBase * (0.75f + 0.5f * Mathf.PerlinNoise(Time.unscaledTime * 12f, 3f));
                        yield return null;
                    }
                    BoxGuns.Model next = models[Random.Range(0, models.Count)];
                    if (next == last && models.Count > 1)
                        next = models[(models.IndexOf(next) + 1) % models.Count];
                    Show(next);
                    last = next;
                }
                // Offered, then it sinks slowly back into the box (user, 2026-11-26: "show gun going back into box too"),
                // slow at first, quicker as its time runs out; the lid shuts once it's in
                Play(pivot, "up");
                yield return null;
                {
                    float depth = Mathf.Max(0f, tag.position.y - restY) + 0.05f;
                    float offerStart = Time.unscaledTime, offerFor = 4.5f;
                    while (Time.unscaledTime < offerStart + offerFor)
                    {
                        if (Cut())
                            goto shut;
                        float t = Mathf.Clamp01((Time.unscaledTime - offerStart) / offerFor);
                        Follow(shown, tag, box, depth * t * t);
                        yield return null;
                    }
                }
                shut:
                Show(null);
                if (box == null)
                    yield break;
                Play(pivot, "down");
                _boxGlowTo = 0f;
                if (Cut())
                {
                    // Cut off: shut at once and quietly
                    Play(lid, "idle");
                    if (light != null)
                        light.intensity = lightBase;
                    continue;
                }
                Play(lid, "close");
                PlayFrom(box, "Close", 0.7f);
                yield return Wait(0.6f);
                Play(lid, "idle");
                if (light != null)
                    light.intensity = lightBase;
                yield return Wait(0.3f);
            }
        }

        private static IEnumerator Wait(float seconds)
        {
            float until = Time.unscaledTime + seconds;
            while (Time.unscaledTime < until)
                yield return null;
        }

        // The shown gun rides the box's rising pivot, its drawn middle on the pivot
        private static void Follow(BoxGuns.Model m, Transform tag, GameObject box, float down = 0f)
        {
            if (m?.Go == null || tag == null || box == null)
                return;
            m.Go.transform.rotation = box.transform.rotation * m.Align;
            m.Go.transform.position += tag.position + Vector3.down * down - BoxGuns.VisibleBounds(m.Go).center;
        }

        private static void Play(Animator a, string state)
        {
            if (a != null)
                a.Play(state, 0, 0f);
        }

        // ---------- A section: one thing in the middle ----------

        /// <summary>A machine: a perk id (Perk Beverages' perk_&lt;id&gt;), "pap" or "pap_origins".</summary>
        public void ShowMachine(string key, Color glow)
        {
            HideHub();
            if (key == _shownKey && _shown != null)
                return;
            Clear();
            _shownKey = key;
            GameObject prefab = MachinePrefab(key);
            if (prefab == null)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: no machine model for {key} (is its mod installed?)");
                return;
            }
            _shown = Instantiate(prefab, _show, false);
            if (!key.StartsWith("pap"))
                ZombiesPerkGlow.Fix(_shown, key);
            Fit(_shown, key.StartsWith("pap") ? 1.85f : 2.25f, Vector3.zero, FaceCamera);
            Glowing(_shown, _lights, _glows);
            _rimL.color = _rimR.color = glow;
            _steam.Play();
            _poweredAt = Time.unscaledTime;
            if (!key.StartsWith("pap") && BottleTpl(key) is string bottle)
                StartCoroutine(Flair(key, bottle, glow, _ticket));
            else if (key.StartsWith("pap"))
                StartCoroutine(GunPile(_ticket, key == "pap_origins"));
        }

        private const float LabelOut = 110f;

        // Perk Beverages' bottles: 6a7f9e4b0c0a115000000b01 (Jugg) .. b09 (PHD)
        private static readonly string[] BottleOrder = { "jugg", "speed", "dtap", "deadshot", "stamin", "revive", "mule", "widow", "phd" };

        private static string BottleTpl(string perk)
        {
            int i = System.Array.IndexOf(BottleOrder, perk);
            return i < 0 ? null : "6a7f9e4b0c0a115000000b" + (i + 1).ToString("00");
        }

        /// <summary>
        /// A few of the machine's bottles at its foot: two standing together on the left, one tipped over on the right,
        /// and one smashed beside it (its halves sunk in the floor, glass bits round it, a puddle of the drink).
        /// </summary>
        private IEnumerator Flair(string key, string tpl, Color glow, int ticket)
        {
            var root = new GameObject("Bottles");
            root.transform.SetParent(_show, false);
            _flair = root;
            // Where the machine's front stands (it's fitted on the floor round the middle)
            float front = _shown != null ? _show.InverseTransformPoint(Bounds(_shown).min).z : -0.5f;
            float halfW = _shown != null ? Bounds(_shown).extents.x : 0.6f;
            var spots = new (Vector3 at, Vector3 turn, float sink)[]
            {
                // The bottle's label faces the camera at a 110 degree turn (as its inventory picture is taken: Perk
                // Beverages' BottlePreview.IconYaw): the two standing ones show theirs (user, 2026-11-26)
                (new Vector3(-halfW * 0.78f, 0f, front - 0.16f), new Vector3(0f, LabelOut + 8f, 0f), 0f),
                (new Vector3(-halfW * 0.6f, 0f, front - 0.3f), new Vector3(0f, LabelOut - 22f, 0f), 0f),
                (new Vector3(halfW * 0.5f, 0f, front - 0.22f), new Vector3(0f, LabelOut - 20f, 90f), 0f),
                (new Vector3(halfW * 0.82f, 0f, front - 0.34f), new Vector3(8f, -20f, 84f), 0.45f),
            };
            foreach (var (at, turn, sink) in spots)
            {
                Item item = Singleton<ItemFactory>.Instantiated ? Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null) : null;
                if (item == null)
                    yield break;
                GameObject made = null;
                yield return BoxGuns.MakeItemModel(item, go => made = go);
                if (made == null)
                    yield break;
                if (ticket != _ticket || root == null)
                {
                    Destroy(made);
                    yield break;
                }
                made.transform.SetParent(root.transform, false);
                made.transform.localRotation = Quaternion.Euler(turn);
                made.transform.localScale = Vector3.one;
                Bounds b = Bounds(made);
                float len = Mathf.Max(b.size.x, b.size.y, b.size.z);
                if (len > 0.0001f)
                    made.transform.localScale = Vector3.one * (0.3f / len);
                b = Bounds(made);
                // On the floor (sunk part way in for the smashed one: only its broken half shows)
                Vector3 want = _show.TransformPoint(at);
                made.transform.position += new Vector3(want.x - b.center.x, want.y - b.min.y - b.size.y * sink, want.z - b.center.z);
                Glowing(made, _lights, null);
                if (sink > 0f)
                    Smashed(root.transform, at, glow);
            }
            SetLayer(root, Layer);
        }

        /// <summary>
        /// Zombies guns dropped round Pack-a-Punch's foot: two little heaps, one each side of the front, each gun on
        /// its side, the next leaning over the one under it.
        /// </summary>
        // The machine's own size: its visible meshes only (a classic machine carries a big light mesh)
        private static Bounds MachineBounds(GameObject go)
        {
            Bounds? b = null;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(false))
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled || r.bounds.extents.magnitude > 2.5f)
                    continue;
                if (b == null)
                    b = r.bounds;
                else
                {
                    Bounds bb = b.Value;
                    bb.Encapsulate(r.bounds);
                    b = bb;
                }
            }
            return b ?? Bounds(go);
        }

        /// <summary>
        /// Zombies guns dropped round Pack-a-Punch's foot, at both machines (user, 2026-11-26: "there should be more and
        /// some of them papped with the relevant machine camo"): two heaps, each gun on its side, the next leaning over the
        /// one under it; every third one Pack-a-Punched, in this machine's look.
        /// </summary>
        private IEnumerator GunPile(int ticket, bool origins)
        {
            var root = new GameObject("GunPile");
            root.transform.SetParent(_show, false);
            _flair = root;
            Bounds mb = _shown != null ? MachineBounds(_shown) : new Bounds(Vector3.zero, Vector3.one);
            float front = _shown != null ? _show.InverseTransformPoint(mb.min).z : -0.5f;
            float halfW = _shown != null ? mb.extents.x : 0.6f;
            var rng = new System.Random(Random.Range(0, 99999));
            List<BoxGuns.Gun> picks = BoxGuns.BoxGunList().Where(g => g.Id != BoxGuns.MonkeyId && g.Role == "box" && g.Base != null).OrderBy(_ => rng.Next()).Take(8).ToList();
            var heaps = new[] { new Vector3(-halfW * 0.8f, 0f, front - 0.28f), new Vector3(halfW * 0.78f, 0f, front - 0.3f) };
            var tops = new float[heaps.Length];
            PileColliders();
            System.Action<GameObject, Item, bool> papPaint = ZombiesMastery.PainterFor(true, origins, null);
            for (int i = 0; i < picks.Count; i++)
            {
                bool papped = i % 3 == 1 && picks[i].Pap != null;
                Item item = null;
                try
                {
                    item = BoxGuns.BuildItem(papped ? picks[i].Pap : picks[i].Base);
                }
                catch
                {
                    continue;
                }
                if (item == null)
                    continue;
                GameObject go = null;
                yield return BoxGuns.MakeItemModel(item, made => go = made, papped && papPaint != null ? (System.Action<GameObject, bool>)((pooled, on) => papPaint(pooled, item, on)) : null);
                if (go == null)
                    continue;
                if (ticket != _ticket || root == null)
                {
                    Destroy(go);
                    yield break;
                }
                int h = i % heaps.Length;
                go.transform.SetParent(root.transform, true);
                foreach (Light l in go.GetComponentsInChildren<Light>(true))
                    l.cullingMask = 0;
                go.transform.rotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                Bounds b0 = BoxGuns.VisibleBounds(go);
                Quaternion align = b0.size.x >= b0.size.y && b0.size.x >= b0.size.z ? Quaternion.identity
                    : b0.size.z >= b0.size.y ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.Euler(0f, 0f, 90f);
                // On its side (its length along X once aligned), turned about on the floor, a little tilt
                float yaw = (float)rng.NextDouble() * 70f - 35f + (h == 0 ? 15f : -15f);
                float roll = (rng.Next(2) == 0 ? 90f : -90f) + (float)rng.NextDouble() * 10f - 5f;
                go.transform.rotation = _show.rotation * Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(roll, 0f, (float)rng.NextDouble() * 8f - 4f) * align;
                // At their real size, as the machine stands (user, 2026-11-26: "the scales of them are off": each was
                // stretched to the same length, a pistol as long as a rifle); only a very long one is brought down a little
                Bounds b = BoxGuns.VisibleBounds(go);
                float len = Mathf.Max(b.size.x, b.size.y, b.size.z);
                if (len > 1.25f)
                    go.transform.localScale = Vector3.one * (1.25f / len);
                if (papped)
                    ZombiesMastery.AnimateCrystal(go);
                // Dropped from above and left to fall where it lands (user, 2026-11-26: the heaps looked floaty): a box
                // round the gun as it's drawn, a rigidbody, strewn over the floor in front of the machine
                SetLayer(go, Layer);
                // From above the top of the view, in front of the machine and round its sides (user, 2026-11-26)
                // Clear of the machine (user, 2026-11-28: "some fall on top or too close"): well in front of it, or out
                // past its sides
                bool beside = rng.NextDouble() < 0.4;
                float sign = rng.Next(2) == 0 ? -1f : 1f;
                float dropX = beside ? sign * (halfW + 0.45f + (float)rng.NextDouble() * 0.5f) : ((float)rng.NextDouble() * 2f - 1f) * (halfW + 0.6f);
                float dropZ = beside ? front + (float)rng.NextDouble() * 0.6f : front - 0.45f - (float)rng.NextDouble() * 0.7f;
                Drop(go, _show.TransformPoint(new Vector3(dropX, 2.6f + (float)rng.NextDouble() * 0.8f, dropZ)), rng);
                // One after another, so they land on each other
                yield return Wait(0.12f);
            }
        }

        // A machine-sized block the guns land against, and the floor they land on (the room's own quads have no colliders)
        private GameObject _pileFloor, _pileMachine;

        // The layer the pile's colliders are on: one the game, as it runs, lets collide with itself (Default did in the
        // game's files, but the guns still fell through: user, 2026-11-27); found once, said in the log
        private static int _pileLayer = -1;

        private static int PileLayer
        {
            get
            {
                if (_pileLayer >= 0)
                    return _pileLayer;
                _pileLayer = 0;
                foreach (int l in new[] { 0, 1, 2, 4, 5, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30 })
                    if (!Physics.GetIgnoreLayerCollision(l, l))
                    {
                        _pileLayer = l;
                        break;
                    }
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the gun pile's colliders on layer {_pileLayer} ({LayerMask.LayerToName(_pileLayer)}; " +
                                          $"Default with Default: {(Physics.GetIgnoreLayerCollision(0, 0) ? "ignored" : "collides")}; physics {Physics.simulationMode})");
                return _pileLayer;
            }
        }

        // The floor's top in the world (the guns never end up under it)
        private float FloorTop => _room != null ? _room.position.y : 0f;

        private void PileColliders()
        {
            if (_pileFloor == null)
            {
                _pileFloor = new GameObject("KZ_LabFloorCollider");
                _pileFloor.transform.SetParent(_room, false);
                // Thick (top at the floor, 2 m deep): a gun falling from 3 m covered more than the old 0.1 m in one physics
                // step and went through (user, 2026-11-27: still no collision)
                _pileFloor.transform.localPosition = new Vector3(0f, -1f, 0f);
                var fc = _pileFloor.AddComponent<BoxCollider>();
                fc.size = new Vector3(16f, 2f, 14f);
                fc.sharedMaterial = PileGrip;
                _pileFloor.layer = PileLayer;
            }
            if (_pileMachine != null)
                Destroy(_pileMachine);
            foreach (GameObject part in _pileMachineParts)
                if (part != null)
                    Destroy(part);
            _pileMachineParts.Clear();
            if (_shown == null)
                return;
            // The machine's own shape (user, 2026-11-28: "it still makes floating guns": one box round the whole machine
            // held guns up in the air at its corners and in front of its base): a mesh collider on each of its parts
            foreach (Renderer r in _shown.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || r.bounds.extents.magnitude > 2.5f)
                    continue;
                Mesh source = r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
                if (source == null || source.vertexCount == 0)
                    continue;
                var go = new GameObject("KZ_LabMachineCollider");
                go.transform.SetParent(r.transform, false);
                go.layer = PileLayer;
                if (source.isReadable)
                {
                    Mesh mesh = source;
                    if (r is SkinnedMeshRenderer sk)
                    {
                        mesh = new Mesh { name = source.name + " (pile)" };
                        sk.BakeMesh(mesh);
                    }
                    go.AddComponent<MeshCollider>().sharedMesh = mesh;
                }
                else
                {
                    // Not readable (a bundle's mesh): a box per part, turned with it, still far closer than one round it all
                    var pb = go.AddComponent<BoxCollider>();
                    pb.center = source.bounds.center;
                    pb.size = source.bounds.size;
                }
                _pileMachineParts.Add(go);
            }
            // A machine with no readable meshes: the box, as before
            if (_pileMachineParts.Count == 0)
            {
                Bounds mb = MachineBounds(_shown);
                _pileMachine = new GameObject("KZ_LabMachineCollider");
                _pileMachine.transform.SetParent(_flair != null ? _flair.transform : _room, true);
                _pileMachine.transform.position = mb.center;
                var mc = _pileMachine.AddComponent<BoxCollider>();
                mc.size = mb.size;
                _pileMachine.layer = PileLayer;
            }
            if (_pileLogged < 3)
                ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: the machine's shape for the pile: {(_pileMachineParts.Count > 0 ? _pileMachineParts.Count + " part collider(s)" : "a box (no readable meshes)")}");
            Physics.SyncTransforms();
        }

        private readonly List<GameObject> _pileMachineParts = new List<GameObject>();

        // Guns land and stay down: no bounce, a good grip
        private static PhysicMaterial _pileGrip;

        private static PhysicMaterial PileGrip => _pileGrip != null ? _pileGrip : _pileGrip = new PhysicMaterial("KZ_LabPile")
        {
            bounciness = 0f, bounceCombine = PhysicMaterialCombine.Minimum, dynamicFriction = 0.8f, staticFriction = 0.9f,
            frictionCombine = PhysicMaterialCombine.Maximum,
        };

        private void Drop(GameObject go, Vector3 at, System.Random rng)
        {
            if (_pileMachine == null && _pileMachineParts.Count == 0 || _pileFloor == null)
                PileColliders();
            // The model's own colliders out of it (they're the game's, on its own layers): only our box touches the pile
            foreach (Collider own in go.GetComponentsInChildren<Collider>(true))
                own.enabled = false;
            go.transform.rotation = Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f);
            Bounds b = BoxGuns.VisibleBounds(go);
            go.transform.position += at - b.center;
            b = BoxGuns.VisibleBounds(go);
            // One box round it, in its own space; on the Default layer, which collides with itself (the Lab's own layer
            // doesn't: the guns fell through the floor)
            var boxGo = new GameObject("KZ_PileCollider");
            boxGo.transform.SetParent(go.transform, false);
            boxGo.layer = PileLayer;
            var box = boxGo.AddComponent<BoxCollider>();
            // The gun's own box, from its meshes in its own space (the world box of a turned gun is near a cube: its
            // thin side came out wrong and guns came to rest upright, user 2026-11-28)
            Matrix4x4 toLocal = go.transform.worldToLocalMatrix;
            Bounds lb = new Bounds();
            bool any = false;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer) || r.transform.lossyScale.x < 0.01f)
                    continue;
                MeshFilter f = r as MeshRenderer != null ? r.GetComponent<MeshFilter>() : null;
                bool own = f != null && f.sharedMesh != null;
                Bounds w = own ? f.sharedMesh.bounds : r.bounds;
                Matrix4x4 m = own ? toLocal * r.localToWorldMatrix : toLocal;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = m.MultiplyPoint3x4(w.center + Vector3.Scale(w.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (!any)
                        lb = new Bounds(c, Vector3.zero);
                    else
                        lb.Encapsulate(c);
                    any = true;
                }
            }
            if (!any)
                lb = new Bounds(go.transform.InverseTransformPoint(b.center), Vector3.one * 0.2f);
            box.center = lb.center;
            box.size = lb.size;
            box.sharedMaterial = PileGrip;
            // No physics body (user, 2026-11-28: "now fall through the floor again"): the menu's physics let them through
            // whatever we tried, so each gun falls on its own here (Fall)
            Rigidbody had = go.GetComponent<Rigidbody>();
            if (had != null)
                had.isKinematic = true;
            Vector3 spin = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * 220f;
            StartCoroutine(Fall(go.transform, box, spin));
        }

        // Falling under gravity, turning a little as it goes, until its box meets the floor or a gun already lying there;
        // then it tips over onto its flattest side with a small hop (LieDown) and stays, for the next ones to land on
        private IEnumerator Fall(Transform gun, BoxCollider box, Vector3 spin)
        {
            float v = 0f;
            float started = Time.unscaledTime;
            while (gun != null && box != null && Time.unscaledTime - started < 6f)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                v += 9.81f * dt;
                gun.position += Vector3.down * v * dt;
                gun.rotation = Quaternion.Euler(spin * dt) * gun.rotation;
                Physics.SyncTransforms();
                Bounds b = box.bounds;
                float baseY = RestHeight(b);
                if (b.min.y <= baseY)
                {
                    gun.position += Vector3.up * (baseY - b.min.y);
                    yield return LieDown(gun, box);
                    break;
                }
                yield return null;
            }
            if (gun != null && box != null)
            {
                Rested.Add(box);
                if (_pileLogged++ < 3)
                    ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: a pile gun came to rest {(box.bounds.min.y - FloorTop) * 100f:0} cm above the floor");
            }
        }

        // Where a falling gun comes down: the floor, a little higher for each gun already lying under it, so a heap layers
        // without anything resting up on another's (too big) box: guns were left in mid-air on those (user, 2026-11-28)
        private float RestHeight(Bounds b)
        {
            Rested.RemoveAll(c => c == null);
            int under = 0;
            foreach (BoxCollider other in Rested)
            {
                Bounds ob = other.bounds;
                float ox = Mathf.Min(ob.max.x, b.max.x) - Mathf.Max(ob.min.x, b.min.x), oz = Mathf.Min(ob.max.z, b.max.z) - Mathf.Max(ob.min.z, b.min.z);
                if (ox > 0f && oz > 0f && ox * oz > 0.2f * Mathf.Min(b.size.x * b.size.z, ob.size.x * ob.size.z))
                    under++;
            }
            return FloorTop + 0.025f * Mathf.Min(under, 3);
        }

        // Left to fall and settle, then held where it came to rest (no more physics for it); stepped here if the game
        // isn't running the physics at the menus
        // Stepping the physics ourselves while guns fall (only when the game leaves it to scripts at the menus), once a frame
        private float _simulateUntil;

        private static int _pileLogged;

        // Never frozen any more (user, 2026-11-28: "they dont need to freeze at all it still makes floating guns"): each
        // gun stays a live body and the physics settles it; the stepping simply stops a while after the last one fell
        private IEnumerator Settle(Rigidbody rb, BoxCollider box)
        {
            float until = Time.unscaledTime + 6f;
            _simulateUntil = Mathf.Max(_simulateUntil, until);
            bool caught = false;
            while (rb != null && Time.unscaledTime < until)
            {
                // Never under the floor, whatever the physics does: caught as it reaches it, set down on it
                if (box != null && box.bounds.min.y < FloorTop - 0.02f)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                    rb.isKinematic = true;
                    caught = true;
                    // Not frozen where it touched (user, 2026-11-27: "some guns sticking up instead of just fully falling
                    // and resting on the floor"): it tips over onto its flattest side, on the floor or on the guns under it
                    yield return LieDown(rb.transform, box);
                    // Back to a live body where it lies
                    if (rb != null)
                    {
                        rb.isKinematic = false;
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                    break;
                }
                if (Time.unscaledTime > until - 3f && rb.velocity.sqrMagnitude < 0.0004f && rb.angularVelocity.sqrMagnitude < 0.004f)
                    break;
                yield return null;
            }
            // Still a live body (the guns after it land on it); remembered for the floor catch's stacking
            if (rb != null)
            {
                if (box != null)
                    Rested.Add(box);
                if (_pileLogged++ < 3 && box != null)
                    ZombiesPlugin.Log.LogInfo($"Dr. K's Lab: a pile gun came to rest {(box.bounds.min.y - FloorTop) * 100f:0} cm above the floor"
                                              + (caught ? " (caught at the floor: the physics let it through)" : ""));
            }
        }

        // The pile's guns already lying still (what a falling one comes to rest on when the physics let it through)
        private readonly List<BoxCollider> Rested = new List<BoxCollider>();

        /// <summary>
        /// A gun tipping over to lie on its flattest side, keeping its heading along the floor, landing on whatever of the
        /// pile is under it, with a small bounce: how it would come to rest had the physics caught it.
        /// </summary>
        private IEnumerator LieDown(Transform gun, BoxCollider box)
        {
            Rested.RemoveAll(c => c == null);
            Vector3 size = Vector3.Scale(box.size, gun.lossyScale);
            Vector3[] axes = { gun.right, gun.up, gun.forward };
            float[] lens = { Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z) };
            int thin = 0, longest = 0;
            for (int i = 1; i < 3; i++)
            {
                if (lens[i] < lens[thin])
                    thin = i;
                if (lens[i] > lens[longest])
                    longest = i;
            }
            if (longest == thin)
                longest = (thin + 1) % 3;
            // The thin side up (whichever way it already leans), the long one flat along the floor
            Vector3 up = Vector3.Dot(axes[thin], Vector3.up) >= 0f ? axes[thin] : -axes[thin];
            Vector3 along = Vector3.ProjectOnPlane(axes[longest], Vector3.up);
            if (along.sqrMagnitude < 0.001f)
                along = Vector3.ProjectOnPlane(gun.forward, Vector3.up);
            Quaternion fix = Quaternion.FromToRotation(up, Vector3.up);
            Quaternion flat = fix * gun.rotation;
            // Its long axis as it falls flat, turned onto the floor's plane (keeps the heading it had)
            Vector3 longNow = flat * Quaternion.Inverse(gun.rotation) * axes[longest];
            float yaw = Vector3.SignedAngle(Vector3.ProjectOnPlane(longNow, Vector3.up), along.normalized, Vector3.up);
            flat = Quaternion.AngleAxis(yaw, Vector3.up) * flat;
            Quaternion from = gun.rotation;
            Vector3 start = gun.position;
            // Where it ends: its box's bottom on the floor, or on the top of a rested gun it overlaps
            Quaternion was = gun.rotation;
            gun.rotation = flat;
            Physics.SyncTransforms();
            Bounds end = box.bounds;
            float baseY = RestHeight(end);
            float lift = baseY - end.min.y;
            gun.rotation = was;
            Vector3 target = start + Vector3.up * lift;
            const float T = 0.32f;
            for (float t = 0f; t < T && gun != null; t += Time.unscaledDeltaTime)
            {
                float f = t / T;
                // Tips over quickly, a little hop as it lands
                float ease = 1f - (1f - f) * (1f - f);
                gun.rotation = Quaternion.Slerp(from, flat, ease);
                gun.position = Vector3.Lerp(start, target, ease) + Vector3.up * Mathf.Sin(f * Mathf.PI) * 0.04f;
                yield return null;
            }
            if (gun != null)
            {
                gun.SetPositionAndRotation(target, flat);
                Physics.SyncTransforms();
            }
        }

        private static Material _glassMat;

        // The smashed bottle's glass bits and its drink spilt round it
        private void Smashed(Transform parent, Vector3 at, Color glow)
        {
            var puddle = new GameObject("Puddle");
            puddle.transform.SetParent(parent, false);
            puddle.transform.localPosition = new Vector3(at.x - 0.05f, 0.002f, at.z - 0.04f);
            puddle.AddComponent<MeshFilter>().sharedMesh = Blob(0.26f, 0.17f);
            Shader sh = Shader.Find("Standard (Specular setup)") ?? Shader.Find("Standard");
            // A thin wet film, not paint (user, 2026-11-26: "too solid ... a tad transparent and soft glow"): see-through,
            // glossy, a faint glow of the drink's own colour, soft at its rim
            // (Sprites/Default: always see-through in the game's build; Standard's Fade variant may not be in it)
            var drink = new Material(Shader.Find("Sprites/Default")) { name = "KZ_Lab_Spill" };
            drink.color = new Color(Mathf.Lerp(glow.r, 1f, 0.15f) * 0.75f, Mathf.Lerp(glow.g, 1f, 0.15f) * 0.75f, Mathf.Lerp(glow.b, 1f, 0.15f) * 0.75f, 0.5f);
            drink.mainTexture = SpillTexture();
            puddle.AddComponent<MeshRenderer>().sharedMaterial = drink;
            // A softer, wider sheen round it
            var sheen = new GameObject("Sheen");
            sheen.transform.SetParent(puddle.transform, false);
            sheen.transform.localPosition = new Vector3(0f, 0.001f, 0f);
            sheen.transform.localScale = new Vector3(1.35f, 1f, 1.35f);
            sheen.AddComponent<MeshFilter>().sharedMesh = puddle.GetComponent<MeshFilter>().sharedMesh;
            var soft = new Material(drink) { name = "KZ_Lab_SpillSheen" };
            soft.color = new Color(drink.color.r, drink.color.g, drink.color.b, 0.18f);
            sheen.AddComponent<MeshRenderer>().sharedMaterial = soft;
            if (_glassMat == null)
            {
                _glassMat = new Material(sh) { name = "KZ_Lab_Glass", color = new Color(0.62f, 0.68f, 0.7f) };
                if (_glassMat.HasProperty("_SpecColor"))
                    _glassMat.SetColor("_SpecColor", new Color(0.7f, 0.7f, 0.7f));
                _glassMat.SetFloat("_Glossiness", 0.97f);
            }
            var rng = new System.Random(7);
            for (int i = 0; i < 9; i++)
            {
                var bit = new GameObject("Glass");
                bit.transform.SetParent(parent, false);
                float a = (float)rng.NextDouble() * Mathf.PI * 2f, d = 0.06f + (float)rng.NextDouble() * 0.22f;
                bit.transform.localPosition = new Vector3(at.x + Mathf.Cos(a) * d, 0.004f, at.z + Mathf.Sin(a) * d * 0.7f);
                bit.transform.localRotation = Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f);
                float s = 0.012f + (float)rng.NextDouble() * 0.022f;
                // Flat on the floor (the wedge's peak is 0.25 high: a few millimetres here)
                bit.transform.localScale = new Vector3(s, 0.012f, s * (0.5f + (float)rng.NextDouble()));
                bit.transform.localRotation *= Quaternion.Euler((float)rng.NextDouble() * 10f - 5f, 0f, (float)rng.NextDouble() * 10f - 5f);
                bit.AddComponent<MeshFilter>().sharedMesh = Shard();
                bit.AddComponent<MeshRenderer>().sharedMaterial = _glassMat;
            }
        }

        private static Mesh _shard;

        // A flat glass sliver: a thin wedge, a little raised in the middle so it catches the light
        private static Mesh Shard()
        {
            if (_shard != null)
                return _shard;
            _shard = new Mesh { name = "KZ_Shard" };
            _shard.vertices = new[] { new Vector3(-1f, 0f, -0.6f), new Vector3(1.1f, 0f, -0.2f), new Vector3(-0.2f, 0f, 1f), new Vector3(0f, 0.25f, 0f) };
            _shard.triangles = new[] { 0, 3, 1, 1, 3, 2, 2, 3, 0 };
            _shard.RecalculateNormals();
            _shard.RecalculateBounds();
            return _shard;
        }

        private static Texture2D _spill;

        // The spill's look: thin and see-through at its rim, a little deeper in the middle, with a glint or two
        private static Texture2D SpillTexture()
        {
            if (_spill != null)
                return _spill;
            const int n = 64;
            _spill = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                    float a = Mathf.Clamp01((1f - d) * 2.2f) * (0.55f + 0.45f * Mathf.Clamp01(1f - d * 1.3f));
                    float glint = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(x, y), new Vector2(n * 0.36f, n * 0.62f)) / 7f);
                    _spill.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(a + glint * 0.5f)) + new Color(glint, glint, glint, 0f));
                }
            _spill.Apply();
            return _spill;
        }

        // An uneven flat blob (the spill), radius about rx by rz
        private static Mesh Blob(float rx, float rz)
        {
            const int n = 28;
            var v = new Vector3[n + 1];
            var t = new int[n * 3];
            v[0] = Vector3.zero;
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                float k = 0.7f + 0.3f * Mathf.PerlinNoise(Mathf.Cos(a) * 1.7f + 3f, Mathf.Sin(a) * 1.7f + 5f) + 0.12f * Mathf.Sin(a * 5f + 1f);
                v[i + 1] = new Vector3(Mathf.Cos(a) * rx * k, 0f, Mathf.Sin(a) * rz * k);
                t[i * 3] = 0;
                t[i * 3 + 1] = (i + 1) % n + 1;
                t[i * 3 + 2] = i + 1;
            }
            var uv = new Vector2[v.Length];
            for (int i = 0; i < v.Length; i++)
                uv[i] = new Vector2(v[i].x / (rx * 2.6f) + 0.5f, v[i].z / (rz * 2.6f) + 0.5f);
            var m = new Mesh { name = "KZ_Spill", vertices = v, triangles = t, uv = uv };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>A zombies gun's own build (weapon mastery), side on and lit from behind, swaying a little.</summary>
        /// <summary>
        /// A zombies gun in the viewer (weapon mastery): its build, or its Pack-a-Punched build (<paramref name="pap"/>),
        /// painted by <paramref name="paint"/> (on the game's own model, before it's copied: the PaP camo painter needs
        /// its part views). The same key keeps the view as it is; another gun starts the view afresh.
        /// </summary>
        public void ShowGun(string key, BoxGuns.Gun gun, bool pap, System.Action<GameObject, Item, bool> paint, string tryOptic = null)
        {
            if (key == _shownKey && (_shown != null || _loading == key))
            {
                _gunView = true;
                return;
            }
            HideHub();
            string gunWas = _shownKey != null && _shownKey.Contains("|") ? _shownKey.Substring(0, _shownKey.IndexOf('|')) : _shownKey;
            string gunNow = key.Contains("|") ? key.Substring(0, key.IndexOf('|')) : key;
            Clear();
            _shownKey = key;
            _gunView = true;
            if (gunWas != gunNow)
                ResetView();
            _rimL.color = _rimR.color = new Color(0.8f, 0.85f, 1f);
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            _backlight.SetActive(true);
            _camShiftTo = 0f;
            if (gun == null)
                return;
            _loading = key;
            StartCoroutine(LoadGun(key, gun, pap, paint, _ticket, tryOptic));
        }

        /// <summary>Back to the gun side on, whole, in the middle.</summary>
        public void ResetView()
        {
            _yawTo = _pitchTo = 0f;
            _zoomTo = 1f;
            _panTo = Vector2.zero;
            _lastTouch = -100f;
        }

        /// <summary>The viewer moved by the player: degrees of turn, a zoom factor, a pan in view widths.</summary>
        public void ViewInput(float yaw, float pitch, float zoom, Vector2 pan)
        {
            _yawTo += yaw;
            _pitchTo = Mathf.Clamp(_pitchTo + pitch, -80f, 80f);
            _zoomTo = Mathf.Clamp(_zoomTo * zoom, 0.6f, 6f);
            // A pan is measured in how much of the view's width the mouse went; the view's width at this zoom, in metres
            float width = 2f * (GunDistance / _zoomTo) * Mathf.Tan(38f * 0.5f * Mathf.Deg2Rad) * _cam.aspect;
            _panTo += pan * width;
            float reach = GunMax * 0.6f;
            _panTo = new Vector2(Mathf.Clamp(_panTo.x, -reach, reach), Mathf.Clamp(_panTo.y, -reach * 0.5f, reach * 0.5f));
            _lastTouch = Time.unscaledTime;
        }

        public void SetGunView(bool on) => _gunView = on;

        private IEnumerator LoadGun(string key, BoxGuns.Gun gun, bool pap, System.Action<GameObject, Item, bool> paint, int ticket, string tryOptic)
        {
            Item item = null;
            try
            {
                // The player's sight on it (or one being tried on)
                item = pap && gun.Pap != null ? BoxGuns.BuildItem(ZombiesAttachments.Apply(gun.Id, gun.Pap, tryOptic))
                    : gun.PresetTemplate != null ? BoxGuns.BuildItem(gun) : BoxGuns.BuildItem(ZombiesAttachments.Apply(gun.Id, gun.Base, tryOptic));
            }
            catch (System.Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {gun.Name} not built ({e.Message})");
            }
            if (item == null)
                yield break;
            GameObject go = null;
            yield return BoxGuns.MakeItemModel(item, made => go = made, paint == null ? null : (System.Action<GameObject, bool>)((pooled, on) => paint(pooled, item, on)));
            if (go == null)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {gun.Name}'s model didn't load");
                yield break;
            }
            if (ticket != _ticket || _shownKey != key)
            {
                Destroy(go);
                yield break;
            }
            _loading = null;
            go.transform.SetParent(_show, false);
            foreach (Light l in go.GetComponentsInChildren<Light>(true))
                l.cullingMask = 0;
            // Side on: its longest side across the view (as the box lays it)
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;
            go.transform.rotation = Quaternion.identity;
            Bounds b = BoxGuns.VisibleBounds(go);
            Quaternion align = b.size.x >= b.size.y && b.size.x >= b.size.z ? Quaternion.identity
                : b.size.z >= b.size.y ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.Euler(0f, 0f, 90f);
            go.transform.rotation = _show.rotation * align;
            // Every gun the same length on screen (a pistol as big as a sniper: user, 2026-11-26 "some guns seem far
            // away and smaller"), measured on what's drawn, not on hidden parts
            b = BoxGuns.VisibleBounds(go);
            float len = Mathf.Max(b.size.x, b.size.y, b.size.z);
            if (len > 0.0001f)
                go.transform.localScale = Vector3.one * (Mathf.Clamp(len * GunScale, GunMin, GunMax) / len);
            b = BoxGuns.VisibleBounds(go);
            _gunMid = go.transform.InverseTransformPoint(b.center);
            _swayBase = align;
            _swayer = go.transform;
            _shown = go;
            // A wonder weapon's own look on the copy: its glow, cells and idle effects (its mod's view)
            ZombiesMastery.PreviewView(go, item, pap);
            ZombiesMastery.AnimateCrystal(go);
            FindNeedles(go);
            SetLayer(go, Layer);
            PlaceGun(0f);
            _poweredAt = Time.unscaledTime - 10f;
        }

        // Gauge needles: in the game their idle animation moves them, which a still copy never plays (user, 2026-11-26:
        // "needle still doesnt move on raygun ... thundergun needle not moving in electric box"). Driven here instead,
        // each about the axis its idle clip turns it (read from the clips): bone, axis, low and high angle
        private static readonly (string bone, Vector3 axis, float lo, float hi)[] Needles =
        {
            ("tag_arrow_animate", Vector3.up, -16f, 4f),     // the Ray Gun's dial (rg_idle: about Y)
            ("tag_dial_animate", Vector3.right, -37f, -2f),  // the Thundergun's control box (tg_idle_0_100: about X, 2-37 degrees)
        };

        private readonly List<(Transform t, Quaternion rest, Vector3 axis, float lo, float hi, float seed)> _needles =
            new List<(Transform, Quaternion, Vector3, float, float, float)>();

        private void FindNeedles(GameObject go)
        {
            _needles.Clear();
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
                foreach (var (bone, axis, lo, hi) in Needles)
                    if (t.name == bone)
                        _needles.Add((t, t.localRotation, axis, lo, hi, Random.value * 50f));
        }

        // A needle's wander: drifting about its range, with a fast nervous flutter on top (as the original's dials do)
        private void MoveNeedles(float t)
        {
            foreach (var (tr, rest, axis, lo, hi, seed) in _needles)
            {
                if (tr == null)
                    continue;
                float drift = Mathf.PerlinNoise(t * 0.55f, seed);
                float flutter = (Mathf.PerlinNoise(t * 9f, seed + 3f) - 0.5f) * 0.12f;
                float angle = Mathf.Lerp(lo, hi, Mathf.Clamp01(drift + flutter));
                tr.localRotation = rest * Quaternion.AngleAxis(angle, axis);
            }
        }

        // The gun turned about its own middle, that middle held on the item's spot
        private void PlaceGun(float t)
        {
            if (_swayer == null)
                return;
            // Left alone a while, it sways gently on its own
            float idle = Mathf.Clamp01((Time.unscaledTime - _lastTouch - 4f) / 2f);
            float sway = idle * Mathf.Sin(t * 0.3f) * 18f, nod = idle * Mathf.Sin(t * 0.45f) * 3f;
            Quaternion rot = _show.rotation * Quaternion.Euler(_pitch + nod, _yaw + sway, 0f) * _swayBase;
            _swayer.rotation = rot;
            Vector3 mid = _show.TransformPoint(ItemSpot);
            _swayer.position = mid - rot * Vector3.Scale(_gunMid, _swayer.lossyScale);
        }

        /// <summary>A game item's own model (a perk bottle, the rouble stack, a grenade), turning slowly in the middle.</summary>
        public void ShowItem(string key, string tpl, Color glow)
        {
            HideHub();
            if (key == _shownKey && (_shown != null || _loading == key))
                return;
            Clear();
            _shownKey = key;
            _rimL.color = _rimR.color = glow;
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            _backlight.SetActive(true);
            if (!string.IsNullOrEmpty(tpl))
            {
                _loading = key;
                StartCoroutine(LoadItem(key, tpl, _ticket));
            }
        }

        /// <summary>One of our own bundle's models (the Semtex) turning in the middle.</summary>
        public void ShowPrefab(string key, GameObject prefab, float size, Color glow)
        {
            HideHub();
            if (key == _shownKey && _shown != null)
                return;
            Clear();
            _shownKey = key;
            _rimL.color = _rimR.color = glow;
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            _backlight.SetActive(true);
            if (prefab == null)
                return;
            _shown = Instantiate(prefab, _show, false);
            Fit(_shown, size, ItemSpot, Quaternion.identity);
            SetLayer(_shown, Layer);
            _spinner = _shown.transform;
        }

        /// <summary>
        /// Big gold letters turning like a power-up (the XP's amount, user 2026-11-26: "like the Double Points power-up but
        /// x2500"): the text stacked in thin layers, front bright gold to a darker back, so it reads as solid metal.
        /// </summary>
        public void ShowGoldText(string key, string text)
        {
            HideHub();
            if (key == _shownKey && _shown != null)
                return;
            Clear();
            _shownKey = key;
            _rimL.color = _rimR.color = new Color(1f, 0.78f, 0.3f);
            _backlight.SetActive(true);
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            var root = new GameObject("GoldText");
            root.transform.SetParent(_show, false);
            root.transform.localPosition = ItemSpot;
            TMP_FontAsset font = ZombiesUi.Font(true);
            const int layers = 14;
            for (int i = layers - 1; i >= 0; i--)
            {
                var go = new GameObject("Layer" + i);
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = new Vector3(0f, 0f, i * 0.007f);
                TextMeshPro t = go.AddComponent<TextMeshPro>();
                if (font != null)
                    t.font = font;
                t.text = text;
                t.fontSize = 6.5f;
                t.fontStyle = FontStyles.Bold;
                t.alignment = TextAlignmentOptions.Center;
                t.enableWordWrapping = false;
                t.rectTransform.sizeDelta = new Vector2(10f, 2f);
                float k = i == 0 ? 1f : Mathf.Lerp(0.62f, 0.32f, i / (float)layers);
                t.color = new Color(1f * k, 0.8f * k, 0.32f * k);
                if (i == 0)
                {
                    t.enableVertexGradient = true;
                    t.colorGradient = new VertexGradient(new Color(1f, 0.93f, 0.6f), new Color(1f, 0.93f, 0.6f), new Color(0.85f, 0.6f, 0.15f), new Color(0.85f, 0.6f, 0.15f));
                }
            }
            AddLight(root.transform, "Glow", LightType.Point, new Vector3(0f, 0f, -0.6f), new Color(1f, 0.75f, 0.3f), 2.2f, 3.5f, 0f);
            SetLayer(root, Layer);
            _shown = root;
            _spinner = root.transform;
        }

        /// <summary>Nothing in the middle: just the room.</summary>
        public void ShowNothing(Color glow)
        {
            HideHub();
            Clear();
            _shownKey = null;
            _rimL.color = _rimR.color = glow;
            _steam.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        // An item's spot: the open middle of the screen (between the shop's list and its panel), a little forward
        private static readonly Vector3 ItemSpot = new Vector3(0f, 1.15f, -0.5f);

        private IEnumerator LoadItem(string key, string tpl, int ticket)
        {
            Item item = Singleton<ItemFactory>.Instantiated ? Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null) : null;
            if (item == null)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: no item {tpl} to show");
                yield break;
            }
            GameObject made = null;
            yield return BoxGuns.MakeItemModel(item, go => made = go);
            if (made == null)
            {
                ZombiesPlugin.Log.LogWarning($"Dr. K's Lab: {item.LocalizedName()}'s model didn't load");
                yield break;
            }
            if (ticket != _ticket || _shownKey != key)
            {
                Destroy(made);
                yield break;
            }
            _loading = null;
            made.transform.SetParent(_show, false);
            _shown = made;
            Fit(made, 0.75f, ItemSpot, Quaternion.identity);
            Glowing(made, _lights, null);
            _spinner = made.transform;
            _poweredAt = Time.unscaledTime - 10f;
        }

        private void Clear()
        {
            // Anything still loading is no longer wanted
            _ticket++;
            _loading = null;
            if (_backlight != null)
                _backlight.SetActive(false);
            if (_flair != null)
                Destroy(_flair);
            _flair = null;
            _swayer = null;
            if (_shown != null)
                Destroy(_shown);
            _shown = null;
            _spinner = null;
            _hit = null;
            _lights.Clear();
            _glows.Clear();
        }

        // Sized (a machine by its height, an item by its longest side), placed (a machine on the floor in the middle, an
        // item with its middle on its spot), its click box added
        private void Fit(GameObject go, float size, Vector3 at, Quaternion turn)
        {
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = turn;
            go.transform.localScale = Vector3.one;
            Bounds b = Bounds(go);
            float now = at == Vector3.zero ? b.size.y : Mathf.Max(b.size.x, b.size.y, b.size.z);
            if (now > 0.0001f)
                go.transform.localScale = Vector3.one * (size / now);
            b = Bounds(go);
            if (at == Vector3.zero)
                go.transform.position += _show.position - new Vector3(b.center.x, b.min.y, b.center.z);
            else
                go.transform.position += _show.TransformPoint(at) - b.center;
            b = Bounds(go);
            var box = go.AddComponent<BoxCollider>();
            box.center = go.transform.InverseTransformPoint(b.center);
            Vector3 s = go.transform.lossyScale;
            box.size = new Vector3(b.size.x / Mathf.Max(0.0001f, s.x), b.size.y / Mathf.Max(0.0001f, s.y), b.size.z / Mathf.Max(0.0001f, s.z));
            _hit = box;
        }

        private static Bounds Bounds(GameObject go)
        {
            Renderer[] rs = go.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
            if (rs.Length == 0)
                return new Bounds(go.transform.position, Vector3.one);
            Bounds b = rs[0].bounds;
            foreach (Renderer r in rs)
                b.Encapsulate(r.bounds);
            return b;
        }

        // Into the room's layer, its lights only lighting the room, its glowing materials ready to flicker
        private static void Glowing(GameObject go, List<(Light, float, float)> lights, List<(Material, Color, float)> glows)
        {
            SetLayer(go, Layer);
            foreach (Light l in go.GetComponentsInChildren<Light>(true))
            {
                l.cullingMask = 1 << Layer;
                l.shadows = LightShadows.None;
                lights.Add((l, Mathf.Max(0.3f, l.intensity), Random.value * 100f));
            }
            if (glows == null)
                return;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                foreach (Material m in r.materials)
                    if (m != null && m.HasProperty("_EmissionColor") && m.IsKeywordEnabled("_EMISSION"))
                        glows.Add((m, m.GetColor("_EmissionColor"), Random.value * 100f));
        }

        private static void SetLayer(GameObject go, int layer)
        {
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;
        }

        /// <summary>The machine (or item) under the mouse.</summary>
        public bool Hovered(Vector2 screen)
        {
            if (_cam == null || _hit == null || !_cam.enabled)
                return false;
            Ray ray = _cam.ScreenPointToRay(new Vector3(screen.x * _cam.pixelWidth / Screen.width, screen.y * _cam.pixelHeight / Screen.height, 0f));
            return _hit.Raycast(ray, out _, 60f);
        }

        // ---------- Every frame ----------

        private void Update()
        {
            if (_cam == null || !_cam.enabled)
                return;
            EnsureTexture();
            float t = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            if (t < _simulateUntil && Physics.simulationMode == SimulationMode.Script)
            {
                // New and moved colliders into the physics first (the guns fell through the floor without it)
                Physics.SyncTransforms();
                Physics.Simulate(Mathf.Clamp(dt, 0.005f, 0.033f));
            }
            _camShift = Mathf.Lerp(_camShift, _camShiftTo, 1f - Mathf.Exp(-5f * dt));
            _camHub = Mathf.Lerp(_camHub, _camHubTo, 1f - Mathf.Exp(-4f * dt));
            // A slow breathing drift of the camera
            _camAim = new Vector3(Mathf.Sin(t * 0.17f) * 0.05f, 1.15f + Mathf.Sin(t * 0.23f) * 0.03f, 0f);
            PlaceCamera();
            // Powering up after a swap: dark, then stuttering on over 0.7 s; after that the odd flicker and dip
            Flicker(_lights, _glows, t, Mathf.Clamp01((t - _poweredAt) / 0.7f));
            if (_hubOn)
            {
                Flicker(_hubLights, _hubGlows, t, Mathf.Clamp01((t - _hubPoweredAt) / 0.9f));
                Flicker(_varyLights, _varyGlows, t, Mathf.Clamp01((t - _hubPoweredAt) / 0.9f));
            }
            // The open box's warm glow: up as the lid opens, down as it shuts, flickering a little
            _boxGlowLevel = Mathf.MoveTowards(_boxGlowLevel, _hubOn ? _boxGlowTo : 0f, dt * 2.2f);
            float boxFlicker = 0.85f + 0.3f * Mathf.PerlinNoise(t * 7f, 11f);
            if (_boxGlow != null)
                _boxGlow.intensity = 2.6f * _boxGlowLevel * boxFlicker;
            if (_boxHaze != null)
                _boxHaze.sharedMaterial.color = new Color(BoxGlowColour.r, BoxGlowColour.g, BoxGlowColour.b, 0.42f * _boxGlowLevel * boxFlicker);
            float pulse = 1.4f + 0.35f * Mathf.Sin(t * 1.3f);
            float on = _hubOn ? 1f : Mathf.Clamp01((t - _poweredAt) / 0.7f);
            _rimL.intensity = pulse * on;
            _rimR.intensity = (pulse + 0.2f * Mathf.Sin(t * 2.1f + 1f)) * on;
            // The gun viewer eases toward where the player sent it
            if (_gunView)
            {
                float k = 1f - Mathf.Exp(-12f * dt);
                _yaw = Mathf.Lerp(_yaw, _yawTo, k);
                _pitch = Mathf.Lerp(_pitch, _pitchTo, k);
                _zoom = Mathf.Lerp(_zoom, _zoomTo, k);
                _pan = Vector2.Lerp(_pan, _panTo, k);
                PlaceGun(t);
                MoveNeedles(t);
            }
            // A shown item turns slowly and bobs a little, as a power-up does
            if (_spinner != null)
            {
                _spinner.RotateAround(Bounds(_spinner.gameObject).center, Vector3.up, 30f * dt);
                _spinner.position += Vector3.up * (Mathf.Sin(t * 1.6f) * 0.0009f);
            }
        }

        private static void Flicker(List<(Light light, float baseIntensity, float seed)> lights, List<(Material mat, Color baseEmission, float seed)> glows, float t, float on)
        {
            foreach (var (light, baseIntensity, seed) in lights)
                if (light != null)
                    light.intensity = baseIntensity * Level(t, seed, on);
            foreach (var (mat, baseEmission, seed) in glows)
                if (mat != null)
                    mat.SetColor("_EmissionColor", baseEmission * Level(t, seed, on));
        }

        private static float Level(float t, float seed, float on)
        {
            if (on < 1f)
                return Mathf.PerlinNoise(t * 30f, seed) > 1f - on ? on : 0.05f;
            float wander = 0.88f + 0.12f * Mathf.PerlinNoise(t * 2.5f, seed);
            // Now and then a quick dip, as the original's machines do
            float dip = Mathf.PerlinNoise(t * 0.7f, seed + 5f) > 0.82f && Mathf.PerlinNoise(t * 25f, seed + 9f) > 0.55f ? 0.35f : 1f;
            return wander * dip;
        }

        private void OnDestroy()
        {
            if (Texture != null)
            {
                Texture.Release();
                Destroy(Texture);
            }
        }

        /// <summary>The menu's fog and ambient light swapped for the room's own while this camera draws.</summary>
        private sealed class OwnLook : MonoBehaviour
        {
            private bool _fog;
            private UnityEngine.Rendering.AmbientMode _mode;
            private Color _ambient;
            private float _ambientIntensity;

            private void OnPreRender()
            {
                _fog = RenderSettings.fog;
                _mode = RenderSettings.ambientMode;
                _ambient = RenderSettings.ambientLight;
                _ambientIntensity = RenderSettings.ambientIntensity;
                RenderSettings.fog = false;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.07f, 0.075f, 0.085f);
            }

            private void OnPostRender()
            {
                RenderSettings.fog = _fog;
                RenderSettings.ambientMode = _mode;
                RenderSettings.ambientLight = _ambient;
                RenderSettings.ambientIntensity = _ambientIntensity;
            }
        }
    }
}
