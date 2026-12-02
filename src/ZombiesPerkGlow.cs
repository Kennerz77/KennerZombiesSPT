using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// PHD Flopper's round sign is part of its one body material, whose emission map is its whole colour map, so the whole
    /// machine glowed in the dark, power or not (user, 2026-12-02: "phd machine glows in the dark and is bright"). Perk
    /// Beverages ships the sign alone as glow\&lt;perk id&gt;.png beside its DLL (its hideout machines use it too); a perk
    /// machine built here (a match, Dr. K's Lab) gets it on its own copies of the materials. A material with its own
    /// emission map (a bundle built since) is left alone, as is a perk with no glow file.
    /// </summary>
    internal static class ZombiesPerkGlow
    {
        private static readonly int EmissionMap = Shader.PropertyToID("_EmissionMap"), MainTex = Shader.PropertyToID("_MainTex");
        private static readonly Dictionary<string, Texture2D> Maps = new Dictionary<string, Texture2D>();
        private static string _dir;

        public static void Fix(GameObject machine, string perk)
        {
            if (machine == null || string.IsNullOrEmpty(perk))
                return;
            try
            {
                foreach (Renderer r in machine.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.sharedMaterials.Any(WholeBodyGlow))
                        continue;
                    Texture2D map = MapOf(perk);
                    if (map == null)
                        return;
                    foreach (Material m in r.materials)
                        if (WholeBodyGlow(m))
                            m.SetTexture(EmissionMap, map);
                }
            }
            catch (Exception e)
            {
                ZombiesDebug.Log($"perk glow map for {perk} not set: {e.Message}");
            }
        }

        private static bool WholeBodyGlow(Material m) =>
            m != null && m.HasProperty(EmissionMap) && m.HasProperty(MainTex)
            && m.GetTexture(EmissionMap) != null && m.GetTexture(EmissionMap) == m.GetTexture(MainTex);

        private static Texture2D MapOf(string perk)
        {
            if (Maps.TryGetValue(perk, out Texture2D map))
                return map;
            string path = Path.Combine(PerkDir(), "glow", perk + ".png");
            if (File.Exists(path))
            {
                map = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                ImageConversion.LoadImage(map, File.ReadAllBytes(path), true);
            }
            Maps[perk] = map;
            return map;
        }

        // Perk Beverages' plugin folder: where its DLL loaded from (else the usual folder name)
        private static string PerkDir()
        {
            if (_dir != null)
                return _dir;
            string loc = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "PerkBeverages")?.Location;
            _dir = !string.IsNullOrEmpty(loc) ? Path.GetDirectoryName(loc) : Path.Combine(BepInEx.Paths.PluginPath, "PerkBeverages");
            return _dir;
        }
    }
}
