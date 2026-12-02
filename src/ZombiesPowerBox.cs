using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The power switch box once the power's on, as the original (the user's BO3 Kino videos, 2026-11-29): the knife switch in
    /// the window under the lever arcs, a white-blue crackle that flickers on its contacts all match, now and then spitting a
    /// bigger spark; the bulb on top and the dials glow warm. Thrown, it starts with a burst (a bright flash, the surge's boom).
    /// Sounds: zm_power_surge (the burst), zm_power_arc_loop (the crackle, 3D at the switch), zm_power_spark_# (the bigger
    /// sparks), all F12 "Power". Lit by lights and small glow sprites (the model's own materials have no emission in the
    /// bundle). Nothing on the headless; the flicker rests while nobody is near.
    /// </summary>
    internal class ZombiesPowerBox : MonoBehaviour
    {
        private static readonly Color Arc = new Color(0.72f, 0.84f, 1f), Warm = new Color(1f, 0.78f, 0.45f);
        private const int Arcs = 3, Segments = 6;
        private const float Near = 35f;

        private static Material _material;
        private static Texture2D _glowTexture;

        private Transform _spark, _bulb;
        private Vector3 _front = Vector3.forward;
        private Light _arcLight, _bulbLight, _dialLight;
        private Transform _arcGlow, _bulbGlow;
        private LineRenderer[] _arcs;
        private AudioSource _loop;
        private float _burstUntil, _nextSpark, _sparkUntil, _nextRedraw, _nextNear;
        private bool _near = true;

        /// <summary>The box comes alive (burst: the switch was just thrown; else it's simply on, as when joining).</summary>
        public static void Live(GameObject box, bool burst)
        {
            if (box == null || ZombiesNet.Headless || box.GetComponent<ZombiesPowerBox>() != null)
                return;
            box.AddComponent<ZombiesPowerBox>().Begin(burst);
        }

        private static Transform Tag(GameObject root, string name) =>
            root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);

        private void Begin(bool burst)
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                enabled = false;
                return;
            }
            if (_material == null)
                _material = new Material(shader);
            _spark = Tag(gameObject, "tag_fx_spark");
            _bulb = Tag(gameObject, "tag_fx_light");
            Transform origin = Tag(gameObject, "tag_origin");
            // The stand-in box (no model): its middle and top
            if (_spark == null)
            {
                _spark = new GameObject("KZ_SparkSpot").transform;
                _spark.SetParent(transform, false);
                _spark.localPosition = new Vector3(0f, 0.6f, 0.2f);
            }
            if (origin != null)
                _front = origin.forward;
            float scale = Mathf.Max(0.05f, transform.lossyScale.y);

            _arcLight = MakeLight("KZ_ArcLight", _spark.position + _front * 0.08f, Arc, 2.5f);
            _arcGlow = MakeGlow("KZ_ArcGlow", _spark, Arc, 0.12f);
            _arcs = new LineRenderer[Arcs];
            for (int i = 0; i < Arcs; i++)
            {
                var b = new GameObject("KZ_Arc").AddComponent<LineRenderer>();
                b.transform.SetParent(transform, false);
                b.useWorldSpace = true;
                b.sharedMaterial = _material;
                b.positionCount = Segments;
                b.startColor = b.endColor = Arc;
                b.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                b.receiveShadows = false;
                b.enabled = false;
                _arcs[i] = b;
            }
            if (_bulb != null)
            {
                _bulbLight = MakeLight("KZ_BulbLight", _bulb.position + _front * 0.06f, Warm, 1.4f);
                _bulbGlow = MakeGlow("KZ_BulbGlow", _bulb, Warm, 0.09f);
                // The dials, between the bulb and the switch, lit from just in front
                Vector3 dials = Vector3.Lerp(_spark.position, _bulb.position, 0.75f) + _front * 0.12f;
                _dialLight = MakeLight("KZ_DialLight", dials, Warm, 0.5f);
            }

            AudioClip loop = ZombiesSounds.Clip("zm_power_arc_loop");
            if (loop != null)
            {
                _loop = _spark.gameObject.AddComponent<AudioSource>();
                _loop.clip = loop;
                _loop.loop = true;
                _loop.playOnAwake = false;
                _loop.spatialBlend = 1f;
                _loop.rolloffMode = AudioRolloffMode.Linear;
                _loop.minDistance = 1f;
                _loop.maxDistance = 12f;
                _loop.dopplerLevel = 0f;
                _loop.priority = 96;
                _loop.time = Random.value * loop.length;
                ZombiesSounds.Follow(_loop, ZombiesSounds.Group.Power, 0.45f);
                _loop.Play();
            }

            float now = Time.time;
            if (burst)
            {
                _burstUntil = now + 0.45f;
                ZombiesSounds.At("zm_power_surge", _spark.position, 1f, 40f);
                ZombiesSounds.At("zm_power_spark_#", _spark.position, 0.8f, 20f);
            }
            _nextSpark = now + Random.Range(2f, 5f);
            if (_bulbGlow != null)
                StartCoroutine(BulbOn(burst));
            ZombiesPlugin.Log.LogInfo($"Zombies power: the switch box is live ({(burst ? "thrown" : "on")}, scale {scale:0.00}" +
                                      $"{(loop == null ? ", no crackle sound" : "")})");
        }

        // The bulb stutters on with the surge (at once when it's simply on)
        private System.Collections.IEnumerator BulbOn(bool flicker)
        {
            float full = _bulbLight.intensity;
            if (flicker)
                for (int i = 0; i < 6; i++)
                {
                    bool on = i % 2 == 1;
                    _bulbLight.intensity = on ? full : full * 0.1f;
                    _bulbGlow.gameObject.SetActive(on);
                    if (_dialLight != null)
                        _dialLight.enabled = on;
                    yield return new WaitForSeconds(Random.Range(0.05f, 0.15f));
                }
            _bulbLight.intensity = full;
            _bulbGlow.gameObject.SetActive(true);
            if (_dialLight != null)
                _dialLight.enabled = true;
        }

        private Light MakeLight(string name, Vector3 at, Color color, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, true);
            go.transform.position = at;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.range = range;
            l.intensity = name == "KZ_ArcLight" ? 0f : name == "KZ_BulbLight" ? 1.2f : 0.7f;
            l.shadows = LightShadows.None;
            l.renderMode = LightRenderMode.ForcePixel;
            return l;
        }

        // A soft round glow facing the camera (Update turns it)
        private Transform MakeGlow(string name, Transform at, Color color, float size)
        {
            if (_glowTexture == null)
            {
                const int n = 64;
                _glowTexture = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                    float a = Mathf.Clamp01(1f - d);
                    _glowTexture.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * a));
                }
                _glowTexture.Apply();
            }
            var go = new GameObject(name);
            go.transform.SetParent(at, false);
            go.transform.position = at.position + _front * 0.03f;
            var sprite = Sprite.Create(_glowTexture, new Rect(0, 0, _glowTexture.width, _glowTexture.height), new Vector2(0.5f, 0.5f), _glowTexture.width / size);
            SpriteRenderer r = go.AddComponent<SpriteRenderer>();
            r.sprite = sprite;
            r.color = new Color(color.r, color.g, color.b, 0.9f);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            // A size in metres whatever the model's own scale
            Vector3 s = at.lossyScale;
            go.transform.localScale = new Vector3(1f / Mathf.Max(0.0001f, s.x), 1f / Mathf.Max(0.0001f, s.y), 1f / Mathf.Max(0.0001f, s.z));
            return go.transform;
        }

        private void Update()
        {
            if (_arcs == null)
                return;
            float now = Time.time;
            Camera cam = Camera.main;
            if (now >= _nextNear)
            {
                _nextNear = now + 0.5f;
                bool near = cam != null && (cam.transform.position - _spark.position).sqrMagnitude < Near * Near;
                if (near != _near)
                {
                    _near = near;
                    if (!near)
                    {
                        _arcLight.intensity = 0f;
                        foreach (LineRenderer b in _arcs)
                            b.enabled = false;
                    }
                }
            }
            if (!_near)
                return;
            if (cam != null)
            {
                Quaternion face = Quaternion.LookRotation(_arcGlow.position - cam.transform.position);
                _arcGlow.rotation = face;
                if (_bulbGlow != null)
                    _bulbGlow.rotation = face;
            }
            // Now and then a bigger spark with its crack
            if (now >= _nextSpark)
            {
                _nextSpark = now + Random.Range(2.5f, 7f);
                _sparkUntil = now + Random.Range(0.15f, 0.35f);
                ZombiesSounds.At("zm_power_spark_#", _spark.position, 0.6f, 15f);
            }
            if (now < _nextRedraw)
                return;
            _nextRedraw = now + 0.05f;
            bool burst = now < _burstUntil, spark = burst || now < _sparkUntil;
            // The constant crackle: dim and jittery; a spark or the burst: bright, with every arc out
            float flicker = Random.value;
            _arcLight.intensity = burst ? Random.Range(3f, 5f) : spark ? Random.Range(1.5f, 2.6f) : flicker < 0.25f ? 0.15f : Random.Range(0.4f, 0.9f);
            _arcLight.range = burst ? 6f : spark ? 3.5f : 2f;
            float glow = burst ? 0.3f : spark ? 0.2f : Random.Range(0.08f, 0.13f);
            _arcGlow.localScale = Vector3.one * (glow / 0.12f) / Mathf.Max(0.0001f, _spark.lossyScale.x);
            for (int i = 0; i < _arcs.Length; i++)
            {
                LineRenderer b = _arcs[i];
                b.enabled = spark || (i == 0 && flicker > 0.35f) || (i == 1 && flicker > 0.8f);
                if (b.enabled)
                    Jag(b, spark);
            }
        }

        // A short kinked arc across the contacts (a spark's reach further)
        private void Jag(LineRenderer b, bool big)
        {
            Vector3 up = _spark.parent != null ? _spark.parent.up : Vector3.up;
            Vector3 side = Vector3.Cross(up, _front).normalized;
            Vector3 from = _spark.position + _front * 0.02f + side * Random.Range(-0.04f, 0.04f) + up * Random.Range(-0.03f, 0.01f);
            Vector3 dir = (up * Random.Range(0.3f, 1f) + side * Random.Range(-0.8f, 0.8f) + _front * Random.Range(0f, big ? 0.6f : 0.2f)).normalized;
            float length = big ? Random.Range(0.08f, 0.22f) : Random.Range(0.03f, 0.08f), kink = length * 0.18f;
            b.widthMultiplier = big ? 0.007f : 0.004f;
            for (int i = 0; i < Segments; i++)
            {
                float t = i / (float)(Segments - 1);
                Vector3 p = from + dir * length * t;
                if (i > 0 && i < Segments - 1)
                    p += Random.insideUnitSphere * kink;
                b.SetPosition(i, p);
            }
        }
    }
}
