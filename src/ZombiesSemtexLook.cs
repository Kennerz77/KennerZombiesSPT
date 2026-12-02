using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The Semtex / Widow's grenade's look. One model for both (zombies.bundle zm_semtex, BO3's own zombies Semtex), as big
    /// as a fist (at 0.6 of an M67 it read as a small M67: user, 2026-11-30). The plain Semtex stays as modelled. The
    /// Widow's grenade is the same model with its inside see-through and glowing, a yellowish-white light (user,
    /// 2026-11-30: "the widows semtex light is supposed to be a yellowish white"; "the inside more transparenty and glowy
    /// compared to normal semtex"), held and thrown, on every game.
    /// </summary>
    internal static class ZombiesSemtexLook
    {
        /// <summary>How big the Semtex is next to the M67 it stands in for (its longest side).</summary>
        public const float SizeOfM67 = 1.1f;

        /// <summary>The Widow's grenade's light (and its flash once stuck).</summary>
        public static readonly Color WidowLight = new Color(1f, 0.93f, 0.68f);

        private static Material _glow, _body;

        /// <summary>The Widow's grenade look on this Semtex model (size: its longest side, metres).</summary>
        public static void Widow(GameObject look, float size)
        {
            if (look == null)
                return;
            // The sack see-through and glowing: its body material swapped for an unlit, half-clear copy of its own picture
            // (Sprites/Default is always in the game, unlike a Standard Fade variant the bundle may not carry); the strap
            // stays as it is
            foreach (Renderer r in look.GetComponentsInChildren<Renderer>(true))
            {
                Material[] mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] != null && mats[i].name.IndexOf("body", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        mats[i] = BodyFrom(mats[i]);
                        changed = true;
                    }
                if (changed)
                    r.sharedMaterials = mats;
            }
            // A bright core inside, seen through the sack
            Quad(look, "Zombies_WidowCore", CoreMaterial, size * 0.7f, 0f);
            // The light round it and a soft halo
            var lightGo = new GameObject("Zombies_SemtexLight");
            lightGo.transform.SetParent(look.transform, false);
            Light l = lightGo.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = WidowLight;
            l.range = 1.3f;
            l.intensity = 1.5f;
            l.shadows = LightShadows.None;
            Quad(look, "Zombies_SemtexGlow", GlowMaterial, size * 3f, 0.15f).Light = l;
        }

        private static FaceCamera Quad(GameObject look, string name, Material m, float size, float back)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.Destroy(quad.GetComponent<Collider>());
            quad.name = name;
            quad.transform.SetParent(look.transform, false);
            Renderer r = quad.GetComponent<Renderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            var face = quad.AddComponent<FaceCamera>();
            face.Size = Mathf.Max(0.02f, size);
            face.Back = back;
            return face;
        }

        private static Material BodyFrom(Material original)
        {
            if (_body != null)
                return _body;
            _body = new Material(Shader.Find("Sprites/Default"))
            {
                name = "zm_semtex_widow_body",
                mainTexture = original.mainTexture,
                // Lifted and warmed: the picture is a dark green; unlit and half clear it shows the core through it
                color = new Color(1.6f, 1.7f, 1.2f, 0.55f),
                renderQueue = 3001,
            };
            return _body;
        }

        private static Texture2D _soft;

        private static Texture2D Soft
        {
            get
            {
                if (_soft != null)
                    return _soft;
                const int n = 64;
                _soft = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                        float a = Mathf.Clamp01(1f - d);
                        _soft.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * a));
                    }
                _soft.Apply();
                return _soft;
            }
        }

        private static Material GlowMaterial => _glow != null ? _glow
            : _glow = new Material(Shader.Find("Sprites/Default")) { mainTexture = Soft, color = new Color(WidowLight.r, WidowLight.g, WidowLight.b, 0.6f) };

        private static Material _core;

        private static Material CoreMaterial => _core != null ? _core
            : _core = new Material(Shader.Find("Sprites/Default")) { mainTexture = Soft, color = new Color(1.4f, 1.35f, 1.05f, 1f), renderQueue = 3000 };

        // Faces whichever camera draws it (first person too), centred on the grenade (Back: how far behind it, of its size),
        // a gentle pulse in size and light
        private class FaceCamera : MonoBehaviour
        {
            public float Size, Back;
            public Light Light;
            private float _phase;

            private void Awake() => _phase = Random.Range(0f, 6.3f);

            private void LateUpdate()
            {
                Camera cam = Camera.main;
                Transform parent = transform.parent;
                if (cam == null || parent == null)
                    return;
                Vector3 centre = parent.position;
                Vector3 away = centre - cam.transform.position;
                if (away.sqrMagnitude < 1e-6f)
                    return;
                away.Normalize();
                float pulse = 1f + 0.12f * Mathf.Sin(Time.time * 5f + _phase);
                transform.position = centre + away * Size * Back;
                transform.rotation = Quaternion.LookRotation(away, cam.transform.up);
                Vector3 ls = parent.lossyScale;
                float k = Mathf.Max(Mathf.Abs(ls.x), 1e-4f);
                transform.localScale = Vector3.one * Size * pulse / k;
                if (Light != null)
                    Light.intensity = 1.5f * pulse;
            }
        }
    }
}
