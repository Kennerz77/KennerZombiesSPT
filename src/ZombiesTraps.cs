using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// A zombies map's traps, electric or fire, as Kino der Toten's (user, 2026-12-05: "traps (fire with red/green lamp,
    /// electric with purple lightning)"; Kino has four electric ones, with coils over the doorway, in the foyer, dressing
    /// room, control room and VIP room, and a fire one in the crematorium). The map names each one's pieces:
    ///   "[Trap Electric cost] name" or "[Trap Fire cost] name": the trap (cost in points, 1000 if left out), holding
    ///   "[Trap Zone]": a BoxCollider, where it runs (zombies in it die);
    ///   "[Trap Switch]": one or more, a BoxCollider each to look at and use; a lamp shows there (green ready, red busy);
    ///   "[Trap Emitter]": the points the lightning leaps from (the coils) or the flames rise from (the floor jets).
    /// "[Trap Turret cost] name" is Kino's automatic turret (user, 2026-12-05: "still no turret traps"; BO3 walkthrough
    /// 6:40 "Hold E to activate automatic Turret (Cost: 1500)"): its [Trap Emitter] is the muzzle and "[Trap Aim]" the
    /// model, turned toward what it shoots. Running, it fires at the nearest zombie in its zone that it can see (BO3's
    /// magic_turret spin-up, firing loop and wind-down), 30 s, then cools down 60 s.
    /// The way it goes, as BO3's: it needs the power; paid at a switch, it runs 40 s (violet lightning or flames with blue
    /// roots, BO3's trap sounds), then cools down 60 s and is ready again (BO3's timings). Every game runs the same steps from one message
    /// ("kz_trap" channel); the host alone kills the zombies (they count for the round, as any death), each game draws
    /// its own lightning and flames.
    /// </summary>
    internal class ZombiesTraps : MonoBehaviour
    {
        private const string Channel = "kz_trap";
        // BO3's own numbers (share/raw/scripts/zm/_zm_trap_electric.gsc, _zm_trap_fire.gsc, _zm_traps.gsc): 1000 points,
        // 40 s on, 60 s cooling down; each zombie dies after a random wait of up to 1.25 s in the trap
        private const float UseDistance = 2.5f, ActiveTime = 40f, CooldownTime = 60f, KillAfterMax = 1.25f;
        private const byte OpActivate = 1;
        // The turret: on 30 s (BO3's), then cooling down 60 s like every BO3 trap (user, 2026-12-06: 5 s was "so short");
        // a shot every 0.1 s, a zombie down after 3 to 5 hits
        private const float TurretTime = 30f, TurretCooldown = 60f, ShotEvery = 0.1f, TurnSpeed = 240f, TurretVolume = 0.45f;
        private static readonly Color TracerColour = new Color(1f, 0.8f, 0.35f);
        private static readonly Color ArcColour = new Color(0.75f, 0.5f, 1f), FireColour = new Color(1f, 0.55f, 0.2f);
        private static readonly Color Ready = new Color(0.25f, 1f, 0.3f), Busy = new Color(1f, 0.15f, 0.1f);

        private enum Step { Off, Ready, Active, Cooling }

        private class Switch
        {
            public Transform At;
            public Bounds Box;
            public Light Lamp;
            public Renderer Bulb;
            public readonly ZombiesInteraction Menu = new ZombiesInteraction();
        }

        private class Trap
        {
            public string Name;
            public bool Fire, Turret;
            public int Cost = 1000;
            public Transform Aim;
            public Quaternion AimRest;
            public float AimYaw;
            // The muzzle in the gun model's own space (it swings with the gun), and the way the barrel points at rest
            // (from the pivot to the muzzle): Kino's MG42 points along its model's -x, not +x (user, 2026-12-12:
            // "bullets from the mg turret dont come from the mg42 barrel": it turned its back to the zombies)
            public Vector3 MuzzleLocal, RestForward;
            public bool HasMuzzle;
            public LineRenderer Tracer;
            public Light Flash;
            public Player Target;
            public readonly Dictionary<Player, int> Hits = new Dictionary<Player, int>();
            public Bounds Zone;
            public readonly List<Switch> Switches = new List<Switch>();
            public readonly List<Vector3> Emitters = new List<Vector3>();
            public Step Step;
            public float Until;
            public readonly List<LineRenderer> Arcs = new List<LineRenderer>();
            public readonly List<ParticleSystem> Flames = new List<ParticleSystem>();
            public Light Glow;
            public AudioSource Hum;
            // The turret's warning lamps (its glass) and their light: dim amber while it waits, flashing while it runs
            public readonly List<(Renderer R, Material[] Own, int[] Glass)> Bulbs = new List<(Renderer, Material[], int[])>();
            public Light Beacon;
            public float HumLevel;
            public readonly Dictionary<Player, float> Caught = new Dictionary<Player, float>();
            public float NextArc, NextSound, NextKill;
        }

        private static ZombiesTraps _instance;
        private string _location;
        private readonly List<Trap> _traps = new List<Trap>();
        private Material _arcMaterial, _flameMaterial;

        private void Awake()
        {
            _instance = this;
            ZombiesNet.ListenMod(Channel, (from, data) =>
            {
                if (data != null && data.Length >= 2 && data[0] == OpActivate)
                    Activate(data[1]);
            });
        }

        private void Update()
        {
            string location = Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null && !ZombiesPlugin.InHideout
                ? Singleton<GameWorld>.Instance.LocationId : null;
            if (location != _location)
            {
                _location = location;
                Scan(location);
            }
            if (_traps.Count == 0)
                return;
            bool power = ZombiesMatch.PowerIsOn;
            foreach (Trap t in _traps)
            {
                if (t.Step == Step.Off && power)
                    SetStep(t, Step.Ready);
                else if (t.Step == Step.Active && Time.time >= t.Until)
                    SetStep(t, Step.Cooling);
                else if (t.Step == Step.Cooling && Time.time >= t.Until)
                {
                    SetStep(t, Step.Ready);
                    if (!ZombiesNet.Headless && t.Switches.Count > 0)
                        ZombiesSounds.At("zm_trap_ready", t.Switches[0].Box.center, 0.6f, 15f);
                }
                if (t.Step == Step.Active)
                    Run(t);
            }
            Menus();
        }

        private void OnDestroy()
        {
            foreach (Trap t in _traps)
                foreach (Switch s in t.Switches)
                    s.Menu.Reset();
        }

        // ------------------------------------------------------------ the map's pieces

        private void Scan(string location)
        {
            foreach (Trap t in _traps)
            {
                foreach (Switch s in t.Switches)
                {
                    s.Menu.Reset();
                    if (s.Lamp != null)
                        Destroy(s.Lamp.gameObject);
                    if (s.Bulb != null)
                        Destroy(s.Bulb.gameObject);
                }
                foreach (LineRenderer l in t.Arcs)
                    if (l != null)
                        Destroy(l.gameObject);
                foreach (ParticleSystem f in t.Flames)
                    if (f != null)
                        Destroy(f.gameObject);
                if (t.Glow != null)
                    Destroy(t.Glow.gameObject);
                if (t.Hum != null)
                    Destroy(t.Hum.gameObject);
                if (t.Tracer != null)
                    Destroy(t.Tracer.gameObject);
                if (t.Flash != null)
                    Destroy(t.Flash.gameObject);
                if (t.Beacon != null)
                    Destroy(t.Beacon.gameObject);
                foreach (var (r, own, _) in t.Bulbs)
                    if (r != null)
                        r.sharedMaterials = own;
            }
            _traps.Clear();
            if (location == null || !ZombiesMaps.Is(location))
                return;
            // Sorted by name, so every game numbers them alike for the message
            foreach (Transform root in FindObjectsOfType<Transform>(true).Where(t => (t.name.StartsWith("[Trap Electric") || t.name.StartsWith("[Trap Fire") || t.name.StartsWith("[Trap Turret")) && t.gameObject.scene.name != "DontDestroyOnLoad").OrderBy(t => t.name))
            {
                var trap = new Trap { Name = root.name.Substring(root.name.IndexOf(']') + 1).Trim(), Fire = root.name.StartsWith("[Trap Fire"), Turret = root.name.StartsWith("[Trap Turret") };
                string[] w = root.name.Substring(1, Math.Max(1, root.name.IndexOf(']') - 1)).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length > 2 && int.TryParse(w[2], out int cost))
                    trap.Cost = Mathf.Max(0, cost);
                bool zone = false;
                foreach (Transform c in root.GetComponentsInChildren<Transform>(true))
                {
                    if (c.name.StartsWith("[Trap Zone]"))
                    {
                        trap.Zone = Box(c);
                        zone = true;
                    }
                    else if (c.name.StartsWith("[Trap Switch]"))
                        trap.Switches.Add(new Switch { At = c, Box = Box(c) });
                    else if (c.name.StartsWith("[Trap Emitter]"))
                        trap.Emitters.Add(c.position);
                    else if (c.name.StartsWith("[Trap Aim]"))
                    {
                        trap.Aim = c;
                        trap.AimRest = c.rotation;
                    }
                }
                if (!zone || trap.Switches.Count == 0)
                {
                    ZombiesPlugin.Log.LogWarning($"Trap '{trap.Name}': {(zone ? "no [Trap Switch]" : "no [Trap Zone]")}; left out");
                    continue;
                }
                if (trap.Emitters.Count == 0)
                    trap.Emitters.Add(new Vector3(trap.Zone.center.x, trap.Zone.min.y + 0.1f, trap.Zone.center.z));
                if (trap.Turret && trap.Aim != null)
                {
                    Vector3 fwd = trap.Emitters[0] - trap.Aim.position;
                    fwd.y = 0f;
                    if (fwd.sqrMagnitude > 0.01f)
                    {
                        trap.MuzzleLocal = trap.Aim.InverseTransformPoint(trap.Emitters[0]);
                        trap.RestForward = fwd.normalized;
                        trap.HasMuzzle = true;
                    }
                }
                if (!ZombiesNet.Headless)
                    Dress(trap);
                SetStep(trap, Step.Off);
                _traps.Add(trap);
            }
            if (_traps.Count > 0)
                ZombiesPlugin.Log.LogInfo($"Traps: {_traps.Count} ({string.Join(", ", _traps.Select(t => (t.Turret ? "turret " : t.Fire ? "fire " : "electric ") + t.Name))})");
        }

        private static Bounds Box(Transform t)
        {
            Collider c = t.GetComponentInChildren<Collider>(true);
            if (c == null)
                return new Bounds(t.position, Vector3.one);
            Bounds b = ShapeBounds(c);
            c.enabled = false;   // only its shape is wanted
            return b;
        }

        /// <summary>
        /// A collider's world box. Collider.bounds is empty while the collider is off (or before physics has it), as on
        /// a map that comes in with its marker triggers disabled: Kino's live camera room read 0 x 0 x 0 m and the theatre
        /// screen never showed the feed (user, 2026-12-05: "nothing showing on the projected screen"). A box collider's
        /// own shape is used then.
        /// </summary>
        internal static Bounds ShapeBounds(Collider c)
        {
            Bounds b = c.bounds;
            if (b.size.sqrMagnitude > 1e-6f || !(c is BoxCollider box))
                return b;
            Transform t = c.transform;
            Vector3 h = box.size * 0.5f;
            b = new Bounds(t.TransformPoint(box.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                b.Encapsulate(t.TransformPoint(box.center + new Vector3((i & 1) == 0 ? -h.x : h.x, (i & 2) == 0 ? -h.y : h.y, (i & 4) == 0 ? -h.z : h.z)));
            return b;
        }

        // The lamps, the lightning lines, the room's glow and its hum
        private void Dress(Trap t)
        {
            if (_arcMaterial == null)
            {
                Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                    _arcMaterial = new Material(shader) { name = "KZ_Trap_Arc" };
            }
            foreach (Switch s in t.Switches)
            {
                // On the control box itself where the map has one beside the switch (its top), else over the switch
                Vector3 top = new Vector3(s.Box.center.x, s.Box.max.y + 0.1f, s.Box.center.z);
                Renderer box = ControlBox(s.Box.center);
                if (box != null)
                    top = new Vector3(box.bounds.center.x, box.bounds.max.y + 0.04f, box.bounds.center.z);
                var lamp = new GameObject("KZ trap lamp").AddComponent<Light>();
                lamp.transform.SetParent(transform, false);
                lamp.transform.position = top + Vector3.up * 0.08f;
                lamp.type = LightType.Point;
                lamp.range = 2.5f;
                lamp.intensity = 2.5f;
                lamp.shadows = LightShadows.None;
                lamp.enabled = false;
                s.Lamp = lamp;
                // No bulb of our own: a sphere over the box read as a floating ball (user, 2026-12-07: "floating ball
                // above turret trap?", "theres now a ball above the trap switch"); the light alone shows the state
            }
            if (t.Fire)
                foreach (Vector3 at in t.Emitters)
                    t.Flames.Add(Flame(at));
            if (t.Turret)
            {
                var tracer = new GameObject("KZ turret tracer").AddComponent<LineRenderer>();
                tracer.transform.SetParent(transform, false);
                tracer.useWorldSpace = true;
                tracer.sharedMaterial = _arcMaterial;
                tracer.positionCount = 2;
                tracer.widthMultiplier = 0.025f;
                tracer.startColor = TracerColour;
                tracer.endColor = new Color(TracerColour.r, TracerColour.g, TracerColour.b, 0.2f);
                tracer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                tracer.receiveShadows = false;
                tracer.enabled = false;
                t.Tracer = tracer;
                var flash = new GameObject("KZ turret flash").AddComponent<Light>();
                flash.transform.SetParent(transform, false);
                flash.transform.position = t.Emitters[0];
                flash.type = LightType.Point;
                flash.color = TracerColour;
                flash.range = 5f;
                flash.shadows = LightShadows.None;
                flash.enabled = false;
                t.Flash = flash;
            }
            int arcs = t.Fire || t.Turret ? 0 : Mathf.Clamp(t.Emitters.Count * 2, 4, 12);
            for (int i = 0; i < arcs; i++)
            {
                var line = new GameObject("KZ trap arc").AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                line.useWorldSpace = true;
                line.sharedMaterial = _arcMaterial;
                line.positionCount = 10;
                line.startColor = line.endColor = ArcColour;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.enabled = false;
                t.Arcs.Add(line);
            }
            if (t.Turret)
            {
                t.Hum = Hum(t.Emitters[0]);
                // its firing (BO3's MG42 turret loop, data/sounds/zm_turret_loop.wav) carries further than a trap's hum;
                // the old loop was Kino's quiet amb_turret_loop ambience, heard as whispering. It only fires at a zombie
                // (RunTurret fades it in and out): run flat out for 30 s it was "a really loud mg turret sound" (user, 2026-12-06)
                t.Hum.maxDistance = 35f;
                t.Hum.volume = 0f;
                TurretBulbs(t);
                return;
            }
            var glow = new GameObject("KZ trap glow").AddComponent<Light>();
            glow.transform.SetParent(transform, false);
            glow.transform.position = t.Zone.center;
            glow.type = LightType.Point;
            glow.color = t.Fire ? FireColour : ArcColour;
            glow.range = Mathf.Max(4f, t.Zone.size.magnitude);
            glow.shadows = LightShadows.None;
            glow.enabled = false;
            t.Glow = glow;
            t.Hum = Hum(t.Zone.center);
        }

        // The lamp you see on a trap's control box (user, 2026-12-06: "lights on the turret activation boxes dont work": the
        // box's model has no lamp of its own, only the light over it, which hardly showed): a small glowing bulb, dark
        // without power, green when the trap can be bought, red while it runs or cools down
        private static Material _lampOff, _lampReady, _lampBusy;

        private static Renderer ControlBox(Vector3 near)
        {
            Renderer best = null;
            float d = 2.5f;
            foreach (MeshFilter f in FindObjectsOfType<MeshFilter>())
            {
                if (f.sharedMesh == null || f.sharedMesh.name.IndexOf("trap_control_box", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Renderer r = f.GetComponent<Renderer>();
                if (r == null)
                    continue;
                float e = Vector3.Distance(r.bounds.center, near);
                if (e < d)
                {
                    d = e;
                    best = r;
                }
            }
            return best;
        }

        private Renderer LampBulb(Vector3 at)
        {
            if (_lampOff == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null)
                    return null;
                _lampOff = new Material(shader) { name = "KZ_Trap_Lamp_Off", color = new Color(0.12f, 0.12f, 0.1f) };
                _lampReady = new Material(shader) { name = "KZ_Trap_Lamp_Ready", color = Ready * 2.5f };
                _lampBusy = new Material(shader) { name = "KZ_Trap_Lamp_Busy", color = Busy * 2.5f };
            }
            GameObject bulb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            bulb.name = "KZ trap lamp bulb";
            Destroy(bulb.GetComponent<Collider>());
            bulb.transform.SetParent(transform, false);
            bulb.transform.position = at;
            bulb.transform.localScale = Vector3.one * 0.07f;
            Renderer r = bulb.GetComponent<Renderer>();
            r.sharedMaterial = _lampOff;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r;
        }

        // The turret model's glass (Kino: kino_turret_glass, its warning lamps, untextured in the export) glows amber: dim
        // while the turret waits for power or a buyer, flashing with an orange light while it runs (user, 2026-12-06:
        // "theres no lights on it and the bulbs dont seem to have proper textures")
        private static Material _bulbDim, _bulbLit;
        // Red while it runs, as BO3's (user, 2026-12-07, walkthrough 6:38: the turret and its box washed in red light)
        private static readonly Color BulbColour = new Color(1f, 0.08f, 0.04f);

        private void TurretBulbs(Trap t)
        {
            if (_bulbDim == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null)
                    return;
                _bulbDim = new Material(shader) { name = "KZ_Turret_Bulb_Dim", color = new Color(0.22f, 0.03f, 0.02f) };
                _bulbLit = new Material(shader) { name = "KZ_Turret_Bulb_Lit", color = BulbColour };
            }
            Transform root = t.Aim != null ? t.Aim.parent ?? t.Aim : null;
            if (root != null)
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                {
                    Material[] own = r.sharedMaterials;
                    int[] glass = Enumerable.Range(0, own.Length).Where(i => own[i] != null && own[i].name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                    if (glass.Length > 0)
                        t.Bulbs.Add((r, own, glass));
                }
            var beacon = new GameObject("KZ turret beacon").AddComponent<Light>();
            beacon.transform.SetParent(transform, false);
            beacon.transform.position = t.Aim != null ? t.Aim.position + Vector3.up * 0.4f : t.Emitters[0];
            beacon.type = LightType.Point;
            beacon.color = BulbColour;
            beacon.range = 7f;
            beacon.intensity = 3f;
            beacon.shadows = LightShadows.None;
            beacon.enabled = false;
            t.Beacon = beacon;
            SetBulbs(t, false);
        }

        private static void SetBulbs(Trap t, bool lit)
        {
            foreach (var (r, own, glass) in t.Bulbs)
            {
                if (r == null)
                    continue;
                Material[] m = (Material[])own.Clone();
                foreach (int i in glass)
                    m[i] = lit ? _bulbLit : _bulbDim;
                r.sharedMaterials = m;
            }
        }

        private AudioSource Hum(Vector3 at)
        {
            var hum = new GameObject("KZ trap hum").AddComponent<AudioSource>();
            hum.transform.SetParent(transform, false);
            hum.transform.position = at;
            hum.spatialBlend = 1f;
            hum.rolloffMode = AudioRolloffMode.Linear;
            hum.minDistance = 2f;
            hum.maxDistance = 25f;
            hum.loop = true;
            hum.playOnAwake = false;
            hum.volume = 0.7f;
            return hum;
        }

        // One floor jet: a column of soft additive puffs, blue at the root, then orange and yellow, fading to nothing
        private ParticleSystem Flame(Vector3 at)
        {
            if (_flameMaterial == null)
            {
                const int size = 64;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "KZ_Trap_Flame", wrapMode = TextureWrapMode.Clamp };
                var px = new Color32[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float d = Vector2.Distance(new Vector2(x, y), new Vector2(size / 2f - 0.5f, size / 2f - 0.5f)) / (size / 2f);
                        byte a = (byte)(Mathf.Clamp01(1f - d) * Mathf.Clamp01(1f - d) * 255f);
                        px[y * size + x] = new Color32(255, 255, 255, a);
                    }
                tex.SetPixels32(px);
                tex.Apply(false, true);
                Shader shader = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Particles/Additive") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                    _flameMaterial = new Material(shader) { name = "KZ_Trap_Flame", mainTexture = tex };
            }
            var go = new GameObject("KZ trap flame");
            go.transform.SetParent(transform, false);
            go.transform.position = at;
            go.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);   // the cone points up
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.duration = 1f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.2f, 3.4f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.55f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = -0.15f;
            main.maxParticles = 90;
            var emission = ps.emission;
            emission.rateOverTime = 70f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 9f;
            shape.radius = 0.07f;
            var colour = ps.colorOverLifetime;
            colour.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(new Color(0.35f, 0.45f, 1f), 0f), new GradientColorKey(new Color(1f, 0.75f, 0.3f), 0.18f), new GradientColorKey(new Color(1f, 0.42f, 0.08f), 0.55f), new GradientColorKey(new Color(0.5f, 0.12f, 0.03f), 1f) },
                new[] { new GradientAlphaKey(0.5f, 0f), new GradientAlphaKey(0.95f, 0.15f), new GradientAlphaKey(0.6f, 0.6f), new GradientAlphaKey(0f, 1f) });
            colour.color = g;
            var grow = ps.sizeOverLifetime;
            grow.enabled = true;
            grow.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.5f), new Keyframe(0.4f, 1.2f), new Keyframe(1f, 0.7f)));
            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = 0.6f;
            noise.frequency = 1.5f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = _flameMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return ps;
        }

        // ------------------------------------------------------------ the prompts

        private void Menus()
        {
            if (!ZombiesPlugin.CurrentPlayer(out GamePlayerOwner owner, out Player player))
            {
                foreach (Trap t in _traps)
                    foreach (Switch s in t.Switches)
                        s.Menu.Reset();
                return;
            }
            Transform body = ((Component)player).transform;
            for (int i = 0; i < _traps.Count; i++)
            {
                Trap t = _traps[i];
                int index = i;
                foreach (Switch s in t.Switches)
                {
                    s.Menu.LookBox = s.Box;
                    s.Menu.Tick(owner, body, s.At, UseDistance, () => Options(t, index));
                }
            }
        }

        private static IEnumerable<(string, Action)> Options(Trap t, int index)
        {
            switch (t.Step)
            {
                case Step.Off:
                    yield return ("The trap needs the power", null);
                    break;
                case Step.Ready:
                    yield return (t.Turret ? $"Activate the automatic turret ({t.Cost})" : $"Activate the {(t.Fire ? "fire" : "electric")} trap ({t.Cost})", ZombiesMatch.Afford(t.Cost, () =>
                    {
                        if (ZombiesMatch.Spend(t.Cost) && Activate(index))
                            ZombiesNet.SendMod(Channel, new[] { OpActivate, (byte)index });
                    }));
                    break;
                case Step.Active:
                    yield return (t.Turret ? "The turret is firing" : "The trap is running", null);
                    break;
                default:
                    yield return (t.Turret ? "The turret is cooling down" : "The trap is cooling down", null);
                    break;
            }
        }

        // ------------------------------------------------------------ the steps (the same on every game)

        private static bool Activate(int index)
        {
            ZombiesTraps me = _instance;
            if (me == null || index < 0 || index >= me._traps.Count)
                return false;
            Trap t = me._traps[index];
            if (t.Step != Step.Ready)
                return false;
            me.SetStep(t, Step.Active);
            return true;
        }

        private void SetStep(Trap t, Step step)
        {
            t.Step = step;
            t.Until = Time.time + (step == Step.Active ? (t.Turret ? TurretTime : ActiveTime) : step == Step.Cooling ? (t.Turret ? TurretCooldown : CooldownTime) : 0f);
            t.Caught.Clear();
            t.Hits.Clear();
            t.Target = null;
            if (t.Tracer != null)
                t.Tracer.enabled = false;
            if (t.Flash != null)
                t.Flash.enabled = false;
            if (t.Turret)
            {
                if (t.Beacon != null)
                    t.Beacon.enabled = false;
                SetBulbs(t, false);
            }
            foreach (Switch s in t.Switches)
                if (s.Lamp != null)
                {
                    s.Lamp.enabled = step != Step.Off;
                    s.Lamp.color = step == Step.Ready ? Ready : Busy;
                }
            foreach (Switch s in t.Switches)
                if (s.Bulb != null)
                    s.Bulb.sharedMaterial = step == Step.Off ? _lampOff : step == Step.Ready ? _lampReady : _lampBusy;
            bool on = step == Step.Active;
            foreach (LineRenderer l in t.Arcs)
                if (l != null)
                    l.enabled = false;
            foreach (ParticleSystem f in t.Flames)
                if (f != null)
                {
                    if (on)
                        f.Play(true);
                    else
                        f.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            if (t.Glow != null)
                t.Glow.enabled = on;
            if (t.Hum != null)
            {
                if (on)
                {
                    if (t.Turret)
                        ZombiesSounds.At("zm_turret_start", t.Emitters[0], 0.9f, 30f);
                    else
                        ZombiesSounds.At(t.Fire ? "zm_trap_fire_start" : "zm_trap_start", t.Zone.center, 0.9f, 25f);
                    t.Hum.clip = ZombiesSounds.Clip(t.Turret ? "zm_turret_loop" : t.Fire ? "zm_trap_fire_loop" : "zm_trap_loop");
                    if (t.Turret)
                        t.HumLevel = t.Hum.volume = 0f;
                    if (t.Hum.clip != null)
                        t.Hum.Play();
                }
                else
                {
                    if (t.Fire && step == Step.Cooling)
                        ZombiesSounds.At("zm_trap_fire_cooldown", t.Zone.center, 0.7f, 20f);
                    if (t.Turret && step == Step.Cooling)
                        ZombiesSounds.At("zm_turret_end", t.Emitters[0], 0.9f, 30f);
                    t.Hum.Stop();
                }
            }
        }

        // A running trap: the host kills the zombies in it; each game draws the lightning and plays the crackle
        private void Run(Trap t)
        {
            if (t.Turret)
            {
                RunTurret(t);
                return;
            }
            List<Player> all = Singleton<GameWorld>.Instance?.AllAlivePlayersList;
            var inside = new List<Player>();
            if (all != null)
            {
                Bounds zone = t.Zone;
                zone.Expand(new Vector3(0.3f, 0.5f, 0.3f));
                foreach (Player p in all)
                    if (p != null && ZombiesTeam.IsZombie(p) && p.HealthController != null && p.HealthController.IsAlive
                        && zone.Contains(((Component)p).transform.position + Vector3.up * 0.5f))
                        inside.Add(p);
                // Your own player in it: shocked or burnt (ZombiesTrapFeel; each game its own player)
                if (!ZombiesNet.Headless && ZombiesPlugin.CurrentPlayer(out _, out Player me) && me != null
                    && me.HealthController != null && me.HealthController.IsAlive
                    && zone.Contains(((Component)me).transform.position + Vector3.up * 0.5f))
                    ZombiesTrapFeel.Touch(me, t.Fire);
            }
            if ((!ZombiesNet.Online || ZombiesNet.IsHost) && Time.time >= t.NextKill)
            {
                t.NextKill = Time.time + 0.1f;
                foreach (Player p in inside)
                {
                    if (!t.Caught.TryGetValue(p, out float since))
                    {
                        // Electric: shocked as the Wunderwaffe shocks (held up, jerking, BO3's tesla death on every game),
                        // killed as its body goes down (user, 2026-12-08: "electric trap needs to shock zombies like
                        // wunderwaffe"); without the clips, a short jerking hold
                        float shocked = t.Fire ? 0f : ZombiesShock.Shock(p, 1f);
                        t.Caught[p] = Time.time + (shocked > 0f ? shocked : UnityEngine.Random.Range(0.1f, KillAfterMax));
                        if (t.Fire && !ZombiesNet.Headless)
                            ZombiesSounds.At("zm_trap_fire_ignite_#", ((Component)p).transform.position + Vector3.up, 0.8f, 20f);
                    }
                    else if (Time.time >= since)
                    {
                        p.ActiveHealthController?.Kill(EDamageType.Undefined);
                        t.Caught.Remove(p);
                    }
                }
            }
            if (ZombiesNet.Headless)
                return;
            if (t.Fire)
            {
                if (t.Glow != null && Time.time >= t.NextArc)
                {
                    t.NextArc = Time.time + 0.07f;
                    t.Glow.intensity = UnityEngine.Random.Range(1.6f, 2.8f);
                }
                return;
            }
            if (Time.time >= t.NextSound)
            {
                t.NextSound = Time.time + UnityEngine.Random.Range(0.35f, 0.9f);
                Vector3 at = t.Emitters[UnityEngine.Random.Range(0, t.Emitters.Count)];
                ZombiesSounds.At("zm_trap_arc_#", at, 0.6f, 18f);
                if (inside.Count > 0)
                    ZombiesSounds.At("zm_trap_zap_#", ((Component)inside[UnityEngine.Random.Range(0, inside.Count)]).transform.position + Vector3.up, 0.8f, 20f);
            }
            if (Time.time < t.NextArc)
                return;
            t.NextArc = Time.time + 0.05f;
            if (t.Glow != null)
                t.Glow.intensity = UnityEngine.Random.Range(1.2f, 3.2f);
            Bounds b = t.Zone;
            for (int i = 0; i < t.Arcs.Count; i++)
            {
                LineRenderer line = t.Arcs[i];
                if (line == null)
                    continue;
                line.enabled = UnityEngine.Random.value < 0.7f;
                if (!line.enabled)
                    continue;
                // Straight down from each coil to the floor, or onto a zombie standing under it (user, 2026-12-05
                // evening: "it should be straight down from each coil to the floor")
                Vector3 from = t.Emitters[i % t.Emitters.Count];
                Vector3 to = new Vector3(from.x + UnityEngine.Random.Range(-0.15f, 0.15f), b.min.y + 0.2f, from.z + UnityEngine.Random.Range(-0.15f, 0.15f));
                foreach (Player z in inside)
                {
                    Vector3 at = ((Component)z).transform.position;
                    if (new Vector2(at.x - from.x, at.z - from.z).magnitude < 1.2f)
                    {
                        to = at + Vector3.up * UnityEngine.Random.Range(0.8f, 1.5f);
                        break;
                    }
                }
                float length = Vector3.Distance(from, to);
                float jitter = Mathf.Clamp(length * 0.06f, 0.04f, 0.18f);
                int n = line.positionCount;
                for (int k = 0; k < n; k++)
                {
                    Vector3 p = Vector3.Lerp(from, to, k / (n - 1f));
                    if (k > 0 && k < n - 1)
                        p += UnityEngine.Random.insideUnitSphere * jitter;
                    line.SetPosition(k, p);
                }
                line.widthMultiplier = UnityEngine.Random.Range(0.02f, 0.06f);
            }
        }
    
        // A firing turret: the nearest zombie in its zone that it can see, turned to and shot; the host scores the kills,
        // each game picks its own target for the look (the same nearest zombie, as a rule)
        private void RunTurret(Trap t)
        {
            Vector3 muzzle = Muzzle(t);
            if (t.Target == null || !Alive(t.Target) || !InZone(t, t.Target) || !Clear(muzzle, Chest(t.Target)))
            {
                t.Target = null;
                float best = float.MaxValue;
                List<Player> all = Singleton<GameWorld>.Instance?.AllAlivePlayersList;
                if (all != null)
                    foreach (Player p in all)
                    {
                        if (p == null || !ZombiesTeam.IsZombie(p) || !Alive(p) || !InZone(t, p))
                            continue;
                        float d = (Chest(p) - muzzle).sqrMagnitude;
                        if (d < best && Clear(muzzle, Chest(p)))
                        {
                            best = d;
                            t.Target = p;
                        }
                    }
            }
            if (t.Aim != null)
            {
                float want = t.AimYaw;
                if (t.Target != null)
                {
                    Vector3 to = Chest(t.Target) - t.Aim.position;
                    // The barrel's way at rest (pivot to muzzle); without a muzzle, the model's +x (BO3's forward)
                    Vector3 rest = t.HasMuzzle ? t.RestForward : t.AimRest * Vector3.right;
                    want = Vector3.SignedAngle(new Vector3(rest.x, 0f, rest.z), new Vector3(to.x, 0f, to.z), Vector3.up);
                }
                t.AimYaw = Mathf.MoveTowardsAngle(t.AimYaw, want, TurnSpeed * Time.deltaTime);
                t.Aim.rotation = Quaternion.AngleAxis(t.AimYaw, Vector3.up) * t.AimRest;
                muzzle = Muzzle(t);
            }
            if (t.Tracer != null)
                t.Tracer.enabled = false;
            if (t.Flash != null)
                t.Flash.enabled = false;
            if (!ZombiesNet.Headless)
            {
                // The firing loop only while it has a zombie to shoot, faded in and out; the lamps flash the whole run
                float want = t.Target != null ? TurretVolume : 0f;
                t.HumLevel = Mathf.MoveTowards(t.HumLevel, want, Time.deltaTime * (want > t.HumLevel ? 6f : 2.5f));
                if (t.Hum != null)
                    t.Hum.volume = t.HumLevel * (ZombiesSounds.Master?.Value ?? 1f);
                // Lit the whole run, the light breathing a little
                SetBulbs(t, true);
                if (t.Beacon != null)
                {
                    t.Beacon.enabled = true;
                    t.Beacon.intensity = 2.6f + 0.6f * Mathf.Sin(Time.time * 6f);
                }
            }
            if (t.Target == null || Time.time < t.NextKill)
                return;
            t.NextKill = Time.time + ShotEvery;
            Vector3 at = Chest(t.Target);
            if (!ZombiesNet.Headless)
            {
                if (t.Tracer != null)
                {
                    t.Tracer.SetPosition(0, muzzle);
                    t.Tracer.SetPosition(1, at + UnityEngine.Random.insideUnitSphere * 0.15f);
                    t.Tracer.enabled = true;
                }
                if (t.Flash != null)
                {
                    t.Flash.transform.position = muzzle;
                    t.Flash.intensity = UnityEngine.Random.Range(1.5f, 2.5f);
                    t.Flash.enabled = true;
                }
            }
            if (ZombiesNet.Online && !ZombiesNet.IsHost)
                return;
            t.Hits.TryGetValue(t.Target, out int hits);
            if (hits == 0)
                t.Hits[t.Target] = hits = UnityEngine.Random.Range(3, 6);
            if (--hits > 0)
            {
                t.Hits[t.Target] = hits;
                return;
            }
            t.Hits.Remove(t.Target);
            t.Target.ActiveHealthController?.Kill(EDamageType.Bullet);
            t.Target = null;
        }

        private static Vector3 Muzzle(Trap t) => t.HasMuzzle && t.Aim != null ? t.Aim.TransformPoint(t.MuzzleLocal) : t.Emitters[0];

        private static bool Alive(Player p) => p != null && p.HealthController != null && p.HealthController.IsAlive;

        private static Vector3 Chest(Player p) => ((Component)p).transform.position + Vector3.up * 1.2f;

        private static bool InZone(Trap t, Player p) => t.Zone.Contains(((Component)p).transform.position + Vector3.up * 0.5f);

        // Nothing solid between the muzzle and the point but players (the zombies themselves, the target's own body)
        private static bool Clear(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float length = d.magnitude;
            if (length < 0.1f)
                return true;
            foreach (RaycastHit h in Physics.RaycastAll(from, d / length, length - 0.3f, ZombiesPlayerClips.NotClips, QueryTriggerInteraction.Ignore))
                if (h.collider != null && h.collider.GetComponentInParent<Player>() == null)
                    return false;
            return true;
        }
}
}
