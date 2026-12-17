using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The hellhounds' own effects, made in code (no bundle assets):
    /// - Ball: the original's spawn. A crackling ball of blue lightning in a rolling dark cloud where the dog is about to
    ///   appear, arcs jumping out of it and down to the floor, a flickering blue light.
    /// - Strike: the bolt and flash as the dog lands in it.
    /// - Fire: its fiery end. A fireball, smoke and embers.
    /// </summary>
    internal static class ZombiesDogFx
    {
        private static Material _soft, _glow;
        private static Texture2D _dot;

        // A soft round spot, white with its alpha falling off to the edge
        private static Texture2D Dot
        {
            get
            {
                if (_dot != null)
                    return _dot;
                const int n = 64;
                _dot = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "zm_dog_fx_dot" };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                        float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                        px[y * n + x] = new Color32(255, 255, 255, (byte)(a * a * 255f));
                    }
                _dot.SetPixels32(px);
                _dot.Apply(false, true);
                return _dot;
            }
        }

        // Alpha blended (smoke, cloud)
        private static Material Soft
        {
            get
            {
                if (_soft == null)
                {
                    Shader s = Shader.Find("Sprites/Default");
                    if (s != null)
                        _soft = new Material(s) { mainTexture = Dot, name = "zm_dog_fx_soft" };
                }
                return _soft;
            }
        }

        // Added light (glow, arcs, fire); falls back to the soft one when the game has no additive particle shader
        private static Material Glow
        {
            get
            {
                if (_glow != null)
                    return _glow;
                foreach (string name in new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Mobile/Particles/Additive" })
                {
                    Shader s = Shader.Find(name);
                    if (s == null)
                        continue;
                    _glow = new Material(s) { mainTexture = Dot, name = "zm_dog_fx_glow" };
                    if (_glow.HasProperty("_TintColor"))
                        _glow.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
                    return _glow;
                }
                _glow = Soft;
                return _glow;
            }
        }

        public static void Ball(Vector3 at, float seconds)
        {
            if (Soft == null)
                return;
            var go = new GameObject("zm_dog_spawn_ball");
            go.transform.position = at + Vector3.up * 0.7f;
            go.AddComponent<Runner>().StartCoroutine(BallRun(go, seconds));
        }

        public static void Strike(Vector3 at)
        {
            if (Soft == null)
                return;
            var go = new GameObject("zm_dog_strike");
            go.transform.position = at;
            go.AddComponent<Runner>().StartCoroutine(StrikeRun(go));
        }

        public static void Fire(Vector3 at)
        {
            if (Soft == null)
                return;
            var go = new GameObject("zm_dog_fire");
            go.transform.position = at + Vector3.up * 0.4f;
            Particles(go, "fireball", Glow, burst: 28, rate: 0f, life: (0.35f, 0.75f), speed: (1.2f, 3f), size: (0.35f, 0.9f),
                grow: 2.2f, radius: 0.25f, from: new Color(1f, 0.75f, 0.3f, 1f), to: new Color(0.9f, 0.2f, 0.02f, 0f), gravity: -0.4f);
            Particles(go, "smoke", Soft, burst: 12, rate: 0f, life: (1.2f, 2.2f), speed: (0.4f, 1.1f), size: (0.5f, 1.1f),
                grow: 2.5f, radius: 0.3f, from: new Color(0.12f, 0.1f, 0.09f, 0.65f), to: new Color(0.1f, 0.1f, 0.1f, 0f), gravity: -0.15f);
            Particles(go, "embers", Glow, burst: 36, rate: 0f, life: (0.6f, 1.4f), speed: (2f, 5f), size: (0.03f, 0.07f),
                grow: 0.5f, radius: 0.2f, from: new Color(1f, 0.6f, 0.2f, 1f), to: new Color(1f, 0.25f, 0.05f, 0f), gravity: 0.9f);
            Object.Destroy(go, 3f);
        }

        private sealed class Runner : MonoBehaviour
        {
        }

        private static IEnumerator BallRun(GameObject go, float seconds)
        {
            ParticleSystem cloud = Particles(go, "cloud", Soft, burst: 14, rate: 16f, life: (1.1f, 1.9f), speed: (0.15f, 0.55f),
                size: (0.7f, 1.4f), grow: 1.8f, radius: 0.55f, from: new Color(0.16f, 0.18f, 0.24f, 0.7f), to: new Color(0.1f, 0.12f, 0.16f, 0f), gravity: -0.05f);
            ParticleSystem core = Particles(go, "core", Glow, burst: 6, rate: 40f, life: (0.12f, 0.28f), speed: (0f, 0.2f),
                size: (0.5f, 1.1f), grow: 0.6f, radius: 0.15f, from: new Color(0.65f, 0.85f, 1f, 1f), to: new Color(0.3f, 0.5f, 1f, 0f), gravity: 0f);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(0.55f, 0.7f, 1f);
            light.range = 8f;
            light.shadows = LightShadows.None;
            var arcs = new List<LineRenderer>();
            for (int i = 0; i < 7; i++)
                arcs.Add(Arc(go.transform, i));
            float start = Time.time;
            while (go != null && Time.time - start < seconds)
            {
                float t = (Time.time - start) / seconds;
                light.intensity = Random.Range(2.5f, 7f) * Mathf.Lerp(0.6f, 1.2f, t);
                foreach (LineRenderer arc in arcs)
                    Jag(arc, go.transform.position, Random.value < 0.3f);
                yield return new WaitForSeconds(0.045f);
            }
            if (go == null)
                yield break;
            cloud.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            core.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            foreach (LineRenderer arc in arcs)
                arc.enabled = false;
            for (float f = 0f; f < 0.4f && go != null; f += Time.deltaTime)
            {
                light.intensity = Mathf.Lerp(5f, 0f, f / 0.4f);
                yield return null;
            }
            Object.Destroy(go, 2.2f);
        }

        private static IEnumerator StrikeRun(GameObject go)
        {
            Vector3 ground = go.transform.position;
            Light light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(0.7f, 0.82f, 1f);
            light.range = 10f;
            light.shadows = LightShadows.None;
            go.transform.position = ground + Vector3.up * 1f;
            var bolts = new List<LineRenderer>();
            for (int i = 0; i < 3; i++)
                bolts.Add(Arc(go.transform, i, 0.07f));
            Particles(go, "burst", Glow, burst: 24, rate: 0f, life: (0.15f, 0.35f), speed: (1f, 4f), size: (0.15f, 0.45f),
                grow: 1f, radius: 0.3f, from: new Color(0.75f, 0.9f, 1f, 1f), to: new Color(0.3f, 0.5f, 1f, 0f), gravity: 0f);
            for (float t = 0f; t < 0.3f && go != null; t += Time.deltaTime)
            {
                light.intensity = Mathf.Lerp(9f, 0f, t / 0.3f) * Random.Range(0.7f, 1f);
                foreach (LineRenderer bolt in bolts)
                    Bolt(bolt, ground + Vector3.up * Random.Range(2.5f, 3.5f) + Random.insideUnitSphere * 0.4f, ground);
                yield return null;
            }
            if (go == null)
                yield break;
            foreach (LineRenderer bolt in bolts)
                bolt.enabled = false;
            light.enabled = false;
            Object.Destroy(go, 1f);
        }

        private static LineRenderer Arc(Transform parent, int i, float width = 0.035f)
        {
            var go = new GameObject("arc" + i);
            go.transform.SetParent(parent, false);
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.sharedMaterial = Glow;
            line.textureMode = LineTextureMode.Stretch;
            line.widthMultiplier = width;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.startColor = new Color(0.8f, 0.92f, 1f, 1f);
            line.endColor = new Color(0.4f, 0.6f, 1f, 0.6f);
            line.positionCount = 8;
            return line;
        }

        // One crackling arc out of the ball (now and then one down to the floor)
        private static void Jag(LineRenderer line, Vector3 centre, bool toFloor)
        {
            line.enabled = Random.value < 0.85f;
            Vector3 end = toFloor
                ? centre + new Vector3(Random.Range(-0.9f, 0.9f), -0.7f, Random.Range(-0.9f, 0.9f))
                : centre + Random.onUnitSphere * Random.Range(0.6f, 1.3f);
            Bolt(line, centre, end);
        }

        private static void Bolt(LineRenderer line, Vector3 from, Vector3 to)
        {
            int n = line.positionCount;
            Vector3 along = to - from;
            float jag = along.magnitude * 0.12f;
            for (int i = 0; i < n; i++)
            {
                float k = i / (float)(n - 1);
                Vector3 p = from + along * k;
                if (i > 0 && i < n - 1)
                    p += Random.insideUnitSphere * jag;
                line.SetPosition(i, p);
            }
        }

        private static ParticleSystem Particles(GameObject parent, string name, Material material, int burst, float rate,
            (float, float) life, (float, float) speed, (float, float) size, float grow, float radius, Color from, Color to, float gravity)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.duration = 1f;
            main.loop = rate > 0f;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(life.Item1, life.Item2);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed.Item1, speed.Item2);
            main.startSize = new ParticleSystem.MinMaxCurve(size.Item1, size.Item2);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = from;
            main.gravityModifier = gravity;
            main.maxParticles = 200;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = rate;
            if (burst > 0)
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)burst) });
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = radius;
            ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
            col.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(from, 0f), new GradientColorKey(to, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(from.a, 0.12f), new GradientAlphaKey(to.a, 1f) });
            col.color = gradient;
            ParticleSystem.SizeOverLifetimeModule sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, grow));
            ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = material;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play(true);
            return ps;
        }
    }
}
