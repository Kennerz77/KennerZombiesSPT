using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Weapon mastery (user, 2026-11-26: "weapon mastery ... FOR ZOMBIES ONLY ... k points you claim per lvl ... every x
    /// tiers you unlock a camo ... lvl 10 ... a sight or scope ... preview is our concrete room with the gun model").
    /// Every zombies gun levels from your kills with it in zombies matches (kills, more for headshots), up to level 20.
    /// Each level reached is worth Dr. K points, claimed on the statistics page; every fifth level's claim brings a bonus
    /// (a camo; level 10 also opens Customise Weapon). The kills ride to the server with the match's points
    /// (ZombiesXp.Send); the server keeps them, pays the claims and keeps each gun's camo (KennerzLabService ops
    /// "claim" and "camo", server ZombiesMastery.cs: the same numbers there, change both).
    /// </summary>
    internal static class ZombiesMastery
    {
        public const int MaxLevel = 20;
        // Attachments open at mastery level 5 (user, 2026-11-26)
        public const int CustomiseLevel = ZombiesAttachments.UnlockLevel;

        /// <summary>A gun's progress, as the server keeps it.</summary>
        public class Progress
        {
            [JsonProperty("xp")] public int Xp;
            [JsonProperty("kills")] public int Kills;
            [JsonProperty("heads")] public int Heads;
            [JsonProperty("claimed")] public int Claimed = 1;
        }

        /// <summary>
        /// A gun on the mastery list: one per weapon template, except the M16, which shares EFT's M4A1 template but is its
        /// own gun everywhere (user, 2026-11-27: "give them seperate entries"): <see cref="Gun.Tpl"/> is then the mastery
        /// key "&lt;tpl&gt;~m16" (<see cref="KeyOf"/>), the model still comes from <see cref="Gun.Build"/>.
        /// </summary>
        public class Gun
        {
            public string Tpl, Name, Class;
            public BoxGuns.Gun Build;
        }

        /// <summary>A mastery camo (data\lab\camo\&lt;Id&gt;.png, tools\make_mastery_camos.py).</summary>
        public class Camo
        {
            public string Id, Name;
            public int Level;
            public float Glow;
            // Painted as Pack-a-Punch's Origins look, its crystal turned to this hue (degrees; 0: a tile of our own)
            public float OriginsHue;
            // A prestige's camo (unlocked by reaching that prestige, on every gun); 0: a mastery camo
            public int Prestige;
            // How many times it repeats across a gun (more: smaller pattern)
            public float Tiling = 1f;
            // An Origins variant's own glow pattern (data\lab\prestige\<GlowFile>.png), and whether it flashes like lightning
            public string GlowFile;
            public bool Storm;
            // A challenge's camo (unlocked for every gun once that challenge is done: ZombiesChallenges); null: not one
            public string Challenge;
            // A gun challenge's camo (unlocked for one gun once that gun has done it); null: not one
            public string GunChallenge;
            // Animated (projected camos): drift x, y (tiles a second), hue turns a second, a second layer's strength
            public float[] Anim;
            // One picture over the whole gun, centred, not a repeating pattern (Sunshine)
            public bool Fit;
            // An emblem as tall as the gun, so it shows whole along it (Etching, Art of War, Patricks, Lavalamp: user,
            // 2026-11-27, spread over the whole gun Patricks' shamrock came out one giant cut-up blob)
            public bool Motif;
            // Drawn as glass (Pack-a-Punch's projector, glass mode): the picture under a clear surface, lightning, a glow
            public GlassSpec Glass;

            /// <summary>The look's numbers for Pack-a-Punch's painter: Anim, and a 5th entry 1 when it's one picture over the gun.</summary>
            public float[] PaintArgs()
            {
                if (!Fit && !Motif)
                    return Anim;
                var a = new float[5];
                if (Anim != null)
                    System.Array.Copy(Anim, a, System.Math.Min(4, Anim.Length));
                a[4] = Fit ? 1f : 2f;
                return a;
            }
        }

        /// <summary>
        /// A camo under glass (user, 2026-11-28: "storm, dr ks prototype, solar, vines should all look like they are within
        /// a crystaline gun or glass"; tools\make_glass_camos.py): its body picture (data\lab\camo\&lt;Body&gt;.png, else the
        /// camo's own), how deep it lies (tiles), its lightning (a map surging along each bolt) and a glow inside. A file
        /// name with a slash is under data\lab (prestige/glow_jungle).
        /// </summary>
        public class GlassSpec
        {
            public string Body, Bolt, Glow;
            public float Depth = 0.07f, BoltRate = 0.35f, BoltScale = 1f, BoltDepth = 0.05f;
            public Color BoltColor = new Color(0.55f, 0.8f, 1.6f, 2f), GlowColor = new Color(1f, 1f, 1f, 0.35f);
            // > 0: every bolt its own colour, turning round the wheel at this pace (PaP's SetGlassRainbow; Prism)
            public float BoltRainbow;
            // Drift x, y (tiles a second), depth (tiles), glow tiles per camo tile
            public Vector4 GlowArgs = new Vector4(0f, 0f, 0.1f, 1f);
        }

        // A challenge's camo (data\lab\camo\ch_<id>.png: tools\make_challenge_camos.py)
        // A gun challenge's camo (its picture data/lab/camo/gc_<id>.png)
        private static Camo Gc(string id, string name, string challenge) =>
            new Camo { Id = "gc_" + id, Name = name, Level = -1, GunChallenge = challenge, Tiling = 2f, Glow = 0f };

        private static Camo Ch(string id, string name, string challenge, float tiling = 2f, float[] anim = null, bool fit = false, bool motif = false, GlassSpec glass = null) =>
            new Camo { Id = "ch_" + id, Name = name, Level = -1, Challenge = challenge, Tiling = tiling, Glow = 0f, Anim = anim, Fit = fit, Motif = motif, Glass = glass };

        public static readonly Camo[] Camos =
        {
            // Smaller hexes on the guns (user, 2026-11-26: "the hexes ... are way too big")
            // (only a faint glow where it suits: the raid's light already washed them out)
            // From the BO3 camo pack (Nkstuf's pictures; the user's picks, 2026-11-26: tools\make_pack_camos.py). The ids
            // stay as they were, so a camo already worn carries over. Tiling: one tile is 0.6 m / tiling on the gun
            // (projected in the gun's space, the way the pack's own addon paints)
            // The user's order (2026-11-26 later): Blue Chrome, Jade, Red Hex, Solar (animated: drifting, flares over it)
            new Camo { Id = "blue_chrome", Name = "Blue Chrome", Level = 5, Glow = 0f, Tiling = 2f },
            new Camo { Id = "toxic_hex", Name = "Jade", Level = 10, Glow = 0f, Tiling = 2f },
            new Camo { Id = "red_hex", Name = "Red Anodized Hex", Level = 15, Glow = 0f, Tiling = 4f },
            // Night Sky at 20, Solar to the Wonder Struck challenge (user, 2026-11-26: "solar and night sky swap places")
            // Under glass, its two star layers at different depths (user, 2026-11-28: "night sky is still solid animated not 3d")
            new Camo { Id = "night_sky", Name = "Night Sky", Level = 20, Glow = 0f, Tiling = 1.5f, Anim = new[] { 0.012f, 0.006f, 0f, 0.85f },
                Glass = new GlassSpec { Depth = 0.1f } },
            // The prestige camos (candidates, being decided: E:\Git\2_References\Codz\prestige_camos), every gun's
            new Camo { Id = "prestige_1", Name = "Copper", Prestige = 1, Glow = 0f, Tiling = 2f },
            // (Scratched Copper from the BO3 pack in Bronze's place: user, 2026-11-28; the id stays)
            new Camo { Id = "prestige_2", Name = "Silver Swirl", Prestige = 2, Glow = 0f, Tiling = 2f },
            new Camo { Id = "prestige_3", Name = "Ember", Prestige = 3, Glow = 0f, Tiling = 2f },
            // The Origins look in red with glowing cracks; in violet with lightning flashing inside (user, 2026-11-26)
            // A cut ruby with dark red clouds drifting inside and red lightning (user, 2026-11-28: "can ruby have the dark red
            // clouds inside of it moving with red lightning"): the Prototype's glass in deep red (tools\make_master_camos.py),
            // its facets (prestige_4_n) cut on top
            new Camo { Id = "prestige_4", Name = "Ruby", Prestige = 4, Glow = 0f, Tiling = 1.6f, Anim = new[] { 0.018f, 0.01f, 0f, 0f },
                Glass = new GlassSpec { Body = "ruby_glass", Depth = 0.09f, Bolt = "drk_glass_bolt", BoltColor = new Color(2.8f, 0.25f, 0.2f, 3f), BoltRate = 0.45f,
                    Glow = "ruby_glow", GlowColor = new Color(1f, 1f, 1f, 0.75f), GlowArgs = new Vector4(0.025f, -0.015f, 0.12f, 1f) } },
            // Prestige V: Dr. K's Prototype, the Origins look in purple, lightning flashing through it
            // Under glass now (user, 2026-11-28): the Origins crystal in purple deep inside, its glow, and lightning that
            // surges along each bolt in turn instead of the whole pattern flashing (was the Origins look at hue 280)
            // A nebula under glass (user, 2026-11-28: "purple with blueish blackish purplish pinkish nebula clouds floating
            // around and bright purply pink lightning flashes in it")
            new Camo { Id = "prestige_5", Name = "Dr. K's Prototype", Prestige = 5, Glow = 0f, Tiling = 1.6f, Anim = new[] { 0.018f, 0.01f, 0f, 0f },
                Glass = new GlassSpec { Body = "drk_glass", Depth = 0.09f, Bolt = "drk_glass_bolt", BoltColor = new Color(2.4f, 0.45f, 2.2f, 3.2f), BoltRate = 0.45f,
                    Glow = "drk_glass_glow", GlowColor = new Color(1f, 1f, 1f, 0.9f), GlowArgs = new Vector4(0.025f, -0.015f, 0.12f, 1f) } },
            // Challenges (server/ZombiesChallenges.cs has the goals): easy, medium, hard, and the last one. Patricks, Art of
            // War, Etching and Sunshine repeat like the rest now, smaller (user, 2026-11-27: Patricks / Bliss / Sunshine
            // too big on the SR-25, Art of War off next to Chameleon or Mummy; checked with tools\check_camos.py)
            Ch("integer", "Integer", "slayer"), Ch("bliss", "Bliss", "sidearm", 3f), Ch("burnt", "Burnt", "boomstick"),
            Ch("violet", "Violet", "hose"), Ch("sunshine", "Sunshine", "rifleman", 1.6f), Ch("heat", "Heat", "demolition"),
            Ch("inferno", "Inferno", "carpenter"), Ch("lavalamp", "Lavalamp", "thirsty", motif: true),
            Ch("ardent", "Ardent", "headhunter"), Ch("chameleon", "Chameleon", "boxaddict"), Ch("mummy", "Mummy", "medic"),
            Ch("etching", "Etching", "upgraded", 2.5f), Ch("artofwar", "Art of War", "handson", 2.5f),
            Ch("patricks", "Patricks", "bigspender", 2.5f), Ch("ice", "Ice", "spidersweb", glass: new GlassSpec
            {
                // Ice under glass, a faint cold light deep in it (user, 2026-11-28: "ice would be cool if it were 3d inside too")
                // Frosted (user, 2026-11-28: "can we make ice look frosted"): white frost patches through it (ch_ice_frost,
                // tools\make_power_camos.py) and a fine frost grain on its glass (ch_ice_n, tools\make_camo_surface.py)
                Body = "ch_ice_frost", Depth = 0.08f, Glow = "ch_ice", GlowColor = new Color(0.45f, 0.75f, 1f, 0.12f), GlowArgs = new Vector4(0.004f, -0.003f, 0.16f, 0.8f),
            }),
            // Power-ups and perks (user, 2026-11-28; tools\make_power_camos.py): relief, and under glass
            // Bone and Ghost swapped challenges (user, 2026-11-28: Insta-Gib now Ghost, Monkey Business Bone); Future (BO3's
            // Nuketown camo) in Barnacle's place for Max Out
            Ch("bone", "Bone", "monkeybiz", 2f), Ch("dragon", "Dragon", "nuked", 2.5f), Ch("future", "Future", "maxout", 3f),
            Ch("ocean", "Ocean", "firesale", 1.6f, new[] { 0.01f, 0.006f, 0f, 0f }, glass: new GlassSpec
            {
                Depth = 0.09f, Glow = "ch_ocean", GlowColor = new Color(0.3f, 0.7f, 1f, 0.35f), GlowArgs = new Vector4(-0.015f, 0.01f, 0.05f, 1f),
            }),
            Ch("ghost", "Ghost", "instagib", 1.6f, new[] { 0.012f, 0.02f, 0f, 0f }, glass: new GlassSpec
            {
                Depth = 0.1f, Glow = "ch_ghost", GlowColor = new Color(0.6f, 0.85f, 1f, 0.18f), GlowArgs = new Vector4(-0.01f, 0.025f, 0.16f, 1f),
            }),
            Ch("biolum", "Biolum", "powerhungry", 1.6f, new[] { 0.006f, 0.004f, 0f, 0f }, glass: new GlassSpec
            {
                // Darker inside, only its shapes glowing (user, 2026-11-28: "way too bright and should be darker inside with
                // slightly brighter shapes floating in it"; the whole picture glowed; tools\make_power_camos.py)
                Body = "ch_biolum_glass", Depth = 0.08f, Glow = "ch_biolum_glow", GlowColor = new Color(1f, 1f, 1f, 0.6f), GlowArgs = new Vector4(0.006f, 0.004f, 0.08f, 1f),
            }),
            Ch("virus", "Virus", "doubledown", 1.6f, new[] { 0.008f, 0.005f, 0f, 0f }, glass: new GlassSpec
            {
                Depth = 0.08f, Glow = "ch_virus_glow", GlowColor = new Color(1.6f, 1.6f, 1.6f, 1.1f), GlowArgs = new Vector4(0.008f, 0.005f, 0.08f, 1f),
            }),
            Ch("115", "115", "fullhouse", 1.8f),
            // A cut stone, not glass (user, 2026-11-28: "the camo itself not surrounded in crystal but it is the crystal"):
            // every facet leans its own way in its relief, near-mirror smooth (ch_diamond_n / _g, tools\make_diamond_camo.py)
            Ch("diamond", "Diamond", "highroller", 2f),
            // Fabrics (user, 2026-11-28; tools\make_fabric_camos.py): lace and damask with cloth relief and sheen; Spandex
            // under a thin glass coat, its glitter specks catching the light as the gun moves (the glass's "lightning" in
            // its glitter mode, a negative rate: each speck a tiny mirror lit while it faces the camera; user, 2026-11-28
            // "happen when moving the gun around like certain light catches the glitter"). Needs the PaP bundle from
            // 2026-11-28 ~20:30 on (an older shader reads the negative rate as a clock and flickers them fast)
            Ch("bride", "Bride", "tilldeath", 2f), Ch("geist", "Geist", "skulls", 2.5f),
            Ch("spandex", "Spandex", "workout", 2.5f, glass: new GlassSpec
            {
                // Glint sharpness 32 (2026-11-29: 12 lit a sixth of the specks dimly all the time, which with the old twinkle read as
                // forced flashing dots; before that 24, 40). The shader now darkens a speck below a quarter of its peak, so only
                // the ~4% facing within ~17 degrees flash, bright, and turning the gun swaps which
                Depth = 0.005f, Bolt = "ch_spandex_glitter", BoltColor = new Color(2f, 2f, 2.3f, 2.6f), BoltRate = -32f, BoltDepth = 0f,
            }),
            Ch("lightning", "Lightning", "survivor"), Ch("marble", "White Marble", "untouchable"), Ch("pearl", "Pearl", "escapeartist"),
            // PaP Jungle in Glitter Blue's place (user, 2026-11-27): the island map's Pack-a-Punch camo, in Dr. K's
            // Prototype's style: the Origins crystal turned green, vines glowing in it, drifting slowly upwards, on the
            // gun's metal only (furniture as it is). PaintArgs: anim[1] the upward drift, anim[5] 1 = the crystal alone
            // Under glass now (user, 2026-11-28): the green crystal deep inside, its vines glowing and drifting upwards
            // Upwards on the gun (user, 2026-11-28: "it should move upwards not left"): in the gun's space Y runs along the barrel
            // and +Z is up, and the shader drifts Z by 0.7 x the X drift, so a negative X drift takes the pattern up the gun
            new Camo { Id = "ch_papjungle", Name = "Vines", Level = -1, Challenge = "getaway", Glow = 0f, Tiling = 2f, Anim = new[] { -0.009f, 0f, 0f, 0f },
                // BO3's own Pack-a-Punch jungle picture now (user, 2026-11-28: "our pap jungle camo which is called vines is
                // different to the image": the pack's BO3_papjungle.png), its brightest fibres glowing (tools\make_glass_camos.py)
                // (the glow is cut from the body, so it drifts with it at its depth and stays on its fibres)
                Glass = new GlassSpec { Body = "vines_glass", Depth = 0.07f, Glow = "vines_glow", GlowColor = new Color(1f, 1f, 1f, 0.9f),
                    GlowArgs = new Vector4(-0.009f, 0f, 0.07f, 1f) } },
            // Animated: the night sky drifts, a second layer of stars the other way; Section 9 turns through its colours
            // Flares erupting along their arcs, the surface barely drifting (user, 2026-11-28: "solar bursts moving rather
            // than just the whole thing moving around")
            Ch("solar", "Solar", "wonderstruck", 1.5f, new[] { 0.008f, 0.005f, 0f, 0.7f }, glass: new GlassSpec
            {
                Depth = 0.06f, Bolt = "ch_solar_flare", BoltColor = new Color(3f, 1.2f, 0.25f, 2.6f), BoltRate = 0.22f, BoltDepth = 0.02f,
            }),
            // Section 9 under glass too (user, 2026-11-28: "section 9 hasnt been touched")
            Ch("section9", "Section 9", "finest", 1.5f, new[] { 0.01f, 0f, 0.04f, 0f }, glass: new GlassSpec { Depth = 0.07f }),
            // Gun challenges (server/ZombiesChallenges.cs Gun): BO3's own gun camos, each gun its own
            Gc("jungle", "Jungle", "g_jungle"), Gc("huntsman", "Huntsman", "g_huntsman"), Gc("flectarn", "Flectarn", "g_flectarn"),
            Gc("contagious", "Contagious", "g_contagious"), Gc("woodlums", "Woodlums", "g_woodlums"), Gc("wmd", "WMD", "g_wmd"),
            Gc("fear", "Fear", "g_fear"), Gc("mindful", "Mindful", "g_mindful"), Gc("dante", "Dante", "g_dante"),
            // Every challenge of one gun done: Storm, for that gun (user, 2026-11-28: "storm should be for completing all
            // challenges of a single gun each gun"): raging grey storm clouds under glass, blue lightning surging through
            new Camo { Id = "gc_storm", Name = "Storm", Level = -1, GunChallenge = "g_storm", Tiling = 1.6f, Glow = 0f, Anim = new[] { 0.035f, 0.02f, 0f, 0f },
                Glass = new GlassSpec { Depth = 0.08f, Bolt = "gc_storm_bolt", BoltColor = new Color(0.2f, 0.5f, 2.8f, 3.2f), BoltRate = 0.4f, BoltDepth = 0.04f } },
            // Weapon mastery (server ChallengeRules "class:..."): Gun Champion on every base gun of a class gives that class's
            // colour of Dr. K's Prototype, every base gun gives Prism (user, 2026-11-28; tools\make_master_camos.py)
            Proto("pistol", "Prototype Gold", new Color(2.6f, 1.9f, 0.3f, 3f)),
            Proto("smg", "Prototype Green", new Color(0.4f, 2.6f, 0.5f, 3f)),
            Proto("ar", "Prototype Blue", new Color(0.4f, 1.0f, 2.8f, 3f)),
            Proto("shotgun", "Prototype Orange", new Color(2.8f, 1.0f, 0.2f, 3f)),
            Proto("lmg", "Prototype Cyan", new Color(0.3f, 2.4f, 2.6f, 3f)),
            Proto("sniper", "Prototype Silver", new Color(2.2f, 2.3f, 2.6f, 3f)),
            Proto("launcher", "Prototype Crimson", new Color(2.8f, 0.3f, 0.9f, 3f)),
            // Every base gun: the Prototype in every colour, turning round the wheel as it plays, rainbow shots
            // (ZombiesCamoNet.Rainbow, PaP's SetRainbowShots)
            new Camo { Id = "ch_prism", Name = "Prism", Level = -1, Challenge = "m_all", Glow = 0f, Tiling = 1.6f, Anim = new[] { 0.018f, 0.01f, 0.05f, 0f },
                // Multi-coloured lightning (user, 2026-11-29): each bolt its own colour
                Glass = new GlassSpec { Body = "prism_glass", Depth = 0.09f, Bolt = "drk_glass_bolt", BoltColor = new Color(2.4f, 2.4f, 2.6f, 3f), BoltRate = 0.5f, BoltRainbow = 1f,
                    Glow = "prism_glow", GlowColor = new Color(1f, 1f, 1f, 0.9f), GlowArgs = new Vector4(0.025f, -0.015f, 0.12f, 1f) } },
        };

        // One class's colour of Dr. K's Prototype (its body, glow and card from tools\make_master_camos.py, the Prototype's
        // lightning in that colour, its facets)
        private static Camo Proto(string cls, string name, Color bolt) =>
            new Camo { Id = "ch_proto_" + cls, Name = name, Level = -1, Challenge = "m_" + cls, Glow = 0f, Tiling = 1.6f, Anim = new[] { 0.018f, 0.01f, 0f, 0f },
                Glass = new GlassSpec { Body = "proto_" + cls + "_glass", Depth = 0.09f, Bolt = "drk_glass_bolt", BoltColor = bolt, BoltRate = 0.45f,
                    Glow = "proto_" + cls + "_glow", GlowColor = new Color(1f, 1f, 1f, 0.9f), GlowArgs = new Vector4(0.025f, -0.015f, 0.12f, 1f) } };

        public static Camo PrestigeCamo(int prestige) => Camos.FirstOrDefault(c => c.Prestige == prestige && prestige > 0);

        // Old camo ids worn before a camo was replaced
        private static readonly Dictionary<string, string> OldIds = new Dictionary<string, string> { { "ch_barnacle", "ch_future" } };

        public static Camo CamoById(string id) =>
            Camos.FirstOrDefault(c => c.Id == (id != null && OldIds.TryGetValue(id, out string now) ? now : id));

        private static Dictionary<string, Progress> _progress = new Dictionary<string, Progress>();
        private static Dictionary<string, string> _picked = new Dictionary<string, string>();
        private static List<Gun> _guns;

        public static bool Known { get; private set; }

        public static void Set(Dictionary<string, Progress> mastery, Dictionary<string, string> camos)
        {
            if (mastery == null)
                return;
            _progress = mastery;
            _picked = camos ?? new Dictionary<string, string>();
            Known = true;
        }

        // Table guns that share a template with another but count as their own gun (their key: tpl + "~" + id)
        private static readonly HashSet<string> OwnKey = new HashSet<string> { "m16" };

        /// <summary>The mastery key of a table gun: its template, or "tpl~id" for a gun sharing its template (the M16).</summary>
        public static string KeyOf(string tpl, string gunId) => tpl != null && gunId != null && OwnKey.Contains(gunId) ? tpl + "~" + gunId : tpl;

        /// <summary>The mastery key of a gun item (camos, kills, challenges): the M16 apart from the M4A1.</summary>
        public static string KeyOf(Item weapon)
        {
            if (weapon == null)
                return null;
            string tpl = weapon.TemplateId.ToString();
            try
            {
                return KeyOf(tpl, ZombiesGunTable.Guess(weapon)?.Id);
            }
            catch
            {
                return tpl;
            }
        }

        public static Progress Of(string tpl) => tpl != null && _progress.TryGetValue(tpl, out Progress p) ? p : new Progress();

        // ---------- The numbers (the server's ZombiesMastery.cs has the same) ----------

        public static int Step(int level) => 20 + 15 * (level - 1);

        public static int LevelOf(int xp) => LevelOf(xp, out _);

        /// <summary>The level, and the XP already into it.</summary>
        public static int LevelOf(int xp, out int into)
        {
            int level = 1;
            while (level < MaxLevel && xp >= Step(level))
            {
                xp -= Step(level);
                level++;
            }
            into = xp;
            return level;
        }

        /// <summary>Dr. K points for reaching a level (shown tier by tier on the track).</summary>
        public static int PointsFor(int level) => level < 2 ? 0 : 25 + 5 * level;

        /// <summary>
        /// Wonder weapons have no camos: their camo tiers (every 5 levels) pay bonus Dr. K points instead (user, 2026-11-27:
        /// "mastery is fun to do with them instead of camos you get bonus k points from the major tiers"; server MasteryRules.WonderBonus).
        /// </summary>
        public static int WonderBonus(int level) => level == 5 ? 100 : level == 10 ? 200 : level == 15 ? 300 : level == 20 ? 500 : 0;

        /// <summary>Dr. K points for reaching a level on this gun (a wonder weapon's camo tiers pay its bonus too).</summary>
        public static int PointsFor(int level, string tpl) => PointsFor(level) + (IsWonder(tpl) ? WonderBonus(level) : 0);

        /// <summary>Points waiting to be claimed on this gun.</summary>
        public static int Unclaimed(string tpl)
        {
            Progress p = Of(tpl);
            int level = LevelOf(p.Xp), sum = 0;
            for (int l = Math.Max(2, p.Claimed + 1); l <= level; l++)
                sum += PointsFor(l, tpl);
            return sum;
        }

        /// <summary>Points waiting on every gun, and how many guns have some.</summary>
        public static int UnclaimedAll(out int guns)
        {
            guns = 0;
            int sum = 0;
            foreach (string tpl in _progress.Keys)
            {
                int u = Unclaimed(tpl);
                if (u > 0)
                {
                    guns++;
                    sum += u;
                }
            }
            return sum;
        }

        /// <summary>
        /// A mastery level's colour (user, 2026-11-27: "lvl 5 should be bronze color lvl 10 silver 15 gold 20 purple 1-4 grey
        /// 6-9 bronze 10-14 silver"): grey 1-4, bronze 5-9, silver 10-14, gold 15-19, purple 20.
        /// </summary>
        public static Color TierColor(int level) =>
            level >= 20 ? new Color(0.74f, 0.42f, 1f) : level >= 15 ? new Color(1f, 0.8f, 0.3f) : level >= 10 ? new Color(0.82f, 0.86f, 0.92f)
            : level >= 5 ? new Color(0.84f, 0.52f, 0.28f) : new Color(0.55f, 0.55f, 0.55f);

        public static string TierHex(int level) => "#" + ColorUtility.ToHtmlStringRGB(TierColor(level));

        /// <summary>The bonus a level brings: every fifth one.</summary>
        public static string BonusOf(int level)
        {
            Camo c = Camos.FirstOrDefault(x => x.Level == level && x.Prestige == 0);
            if (c == null)
                return null;
            return level == CustomiseLevel ? $"{c.Name} camo + Customise Weapon" : $"{c.Name} camo";
        }

        /// <summary>The camos this gun has unlocked (claimed to their level).</summary>
        public static List<Camo> UnlockedCamos(string tpl)
        {
            int claimed = Reached(tpl);
            return Camos.Where(c => c.GunChallenge != null ? ZombiesChallenges.GunDone(tpl, c.GunChallenge)
                : c.Challenge != null ? ZombiesChallenges.Done(c.Challenge)
                : c.Prestige > 0 ? ZombiesLevel.Prestige >= c.Prestige : claimed >= c.Level).ToList();
        }

        // Each gun's unlocked camos, worked out once a frame: Customise asked UnlockedCamos for every picked gun on every camo
        // tile on every UI event, so PICK ALL (every gun) rebuilt the lists tens of thousands of times a frame and the
        // game crawled (user, 2026-11-29: "selecting all in the customise menu lags the game out")
        private static readonly Dictionary<string, (int frame, HashSet<Camo> set)> UnlockedNow = new Dictionary<string, (int, HashSet<Camo>)>();

        /// <summary>The gun has this camo unlocked (cheap: its unlocked set is kept for the frame).</summary>
        public static bool HasCamo(string tpl, Camo c)
        {
            if (tpl == null || c == null)
                return false;
            int frame = Time.frameCount;
            if (!UnlockedNow.TryGetValue(tpl, out var e) || e.frame != frame)
                UnlockedNow[tpl] = e = (frame, new HashSet<Camo>(UnlockedCamos(tpl)));
            return e.set.Contains(c);
        }

        /// <summary>The camo the gun wears (null: none; never on a wonder weapon).</summary>
        public static Camo PickedCamo(string tpl) => tpl != null && !IsWonder(tpl) && _picked.TryGetValue(tpl, out string id) ? CamoById(id) : null;

        /// <summary>A gun's key ending for its Pack-a-Punch camo pick (server MasteryRules.PapSuffix).</summary>
        public const string PapSuffix = "|pap";

        /// <summary>
        /// The camo the gun wears once Pack-a-Punched (user, 2026-11-28: "allow players to choose a standard camo and pack a
        /// punch camo if they so wish"); null: the machine's own look (or the standard camo, if PaP keeps it).
        /// </summary>
        public static Camo PapCamo(string tpl) => tpl != null && !IsWonder(tpl) && _picked.TryGetValue(tpl + PapSuffix, out string id) ? CamoById(id) : null;

        /// <summary>A wonder weapon: it keeps its own look, no camos (user, 2026-11-26).</summary>
        public static bool IsWonder(string tpl) => tpl != null && (Guns().Any(g => g.Tpl == tpl && g.Class == "wonder") || WonderTpls.Contains(tpl));

        private static readonly HashSet<string> WonderTpls = new HashSet<string>
        {
            "6a7e5a71d9a1160000000001", "6a7e5a71d9a1150000000001", "6a7f2b4e8d11530000000001", "6a7f4d6f1b11550000000001",
        };

        /// <summary>Every gun's picked camo (template -> camo id), sent to the others in a match (ZombiesCamoNet).</summary>
        public static IReadOnlyDictionary<string, string> Picked => _picked;

        /// <summary>
        /// A camo as Pack-a-Punch's painter wants it (PaPApi.SetCamoProvider): { origins look, albedo, spec, tiling, glow,
        /// crystal hue, crystal glow pattern, keep when Pack-a-Punched, storm }.
        /// </summary>
        public static object[] Descriptor(Camo camo, bool keepOnPap)
        {
            bool origins = camo.OriginsHue > 0f;
            return new object[]
            {
                origins, origins ? null : Picture(camo), origins ? null : Spec(camo), camo.Tiling, camo.Glow, camo.OriginsHue,
                GlowPattern(camo), keepOnPap, camo.Storm, camo.PaintArgs(),
            };
        }

        public static bool CanCustomise(string tpl) => Reached(tpl) >= CustomiseLevel;

        /// <summary>The level this gun has reached (claimed or not): what unlocks its camos and optics (user, 2026-11-27).</summary>
        public static int Reached(string tpl)
        {
            Progress p = Of(tpl);
            return System.Math.Max(p.Claimed, LevelOf(p.Xp));
        }

        // ---------- The guns ----------

        private static readonly string[] ClassOrder = { "pistol", "smg", "ar", "shotgun", "lmg", "sniper", "launcher", "wonder" };

        public static string ClassName(string cls) => cls switch
        {
            "pistol" => "PISTOLS",
            "smg" => "SMGS",
            "ar" => "ASSAULT RIFLES",
            "shotgun" => "SHOTGUNS",
            "lmg" => "LMGS",
            "sniper" => "MARKSMAN AND SNIPERS",
            "launcher" => "LAUNCHERS",
            "wonder" => "WONDER WEAPONS",
            _ => "OTHER",
        };

        /// <summary>Every zombies gun (starter, wall, box, wonder; not the Cymbal Monkey), by class, one per template.</summary>
        public static List<Gun> Guns()
        {
            if (_guns != null)
                return _guns;
            var list = new List<Gun>();
            try
            {
                string path = Path.Combine(ZombiesPlugin.Dir, "box_builds.json");
                var templates = Comfort.Common.Singleton<EFT.ItemFactory>.Instance?.ItemTemplates;
                foreach (JObject o in JArray.Parse(File.ReadAllText(path)).OfType<JObject>())
                {
                    string tpl = (string)o["base"]?["tpl"];
                    if (string.IsNullOrEmpty(tpl))
                        continue;
                    // Left out when its mod isn't installed (the Thundergun's is optional)
                    if (templates != null && !templates.ContainsKey(tpl))
                        continue;
                    string name = (string)o["name"];
                    string id = (string)o["id"];
                    string key = KeyOf(tpl, id);
                    Gun same = list.FirstOrDefault(g => g.Tpl == key);
                    if (same != null)
                    {
                        same.Name += " / " + name;
                        continue;
                    }
                    list.Add(new Gun
                    {
                        Tpl = key, Name = name, Class = (string)o["class"] ?? "",
                        Build = new BoxGuns.Gun { Id = id, Name = name, Role = (string)o["role"], Base = o["base"] as JObject, Pap = o["pap"] as JObject },
                    });
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: the gun list couldn't be read ({e.Message})");
            }
            // Guns other mods registered (the MP40, the Ray Gun Mark II, the Wunderwaffe)
            foreach (BoxGuns.Gun g in ZombiesApi.Registered)
            {
                string tpl = BoxGuns.Template(g);
                if (tpl != null && list.All(x => x.Tpl != tpl))
                    list.Add(new Gun { Tpl = tpl, Name = g.Name, Class = g.Role == "box_wonder" ? "wonder" : "other", Build = g });
            }
            _guns = list.OrderBy(g => Array.IndexOf(ClassOrder, g.Class) is int i && i >= 0 ? i : 99).ThenBy(g => g.Name).ToList();
            return _guns;
        }

        // ---------- Asking the server ----------

        /// <summary>A camo unlocked by a claim, for the unlock window.</summary>
        public class Reveal
        {
            public Gun Gun;
            public Camo Camo;
        }

        /// <summary>
        /// Claims one gun's points, or every gun's (<paramref name="gun"/> null). <paramref name="done"/> (main thread):
        /// worked?, why not, the points paid, and the camos the claim unlocked.
        /// </summary>
        public static void Claim(Gun gun, Action<bool, string, int, List<Reveal>> done)
        {
            // Each gun's claimed level before, to see what the claim unlocks
            var before = _progress.ToDictionary(p => p.Key, p => p.Value.Claimed);
            ZombiesLab.Ask("claim", item: gun?.Tpl ?? "*", done: (ok, why) =>
            {
                var reveals = new List<Reveal>();
                if (ok)
                {
                    foreach (Gun g in Guns())
                    {
                        int was = before.TryGetValue(g.Tpl, out int w) ? w : 1, now = Of(g.Tpl).Claimed;
                        foreach (Camo c in Camos.Where(c => c.Level > was && c.Level <= now))
                            reveals.Add(new Reveal { Gun = g, Camo = c });
                    }
                }
                done?.Invoke(ok, why, ZombiesLab.LastPaid, reveals);
            });
        }

        /// <summary>The camo a gun wears from now on (null: none).</summary>
        public static void PickCamo(Gun gun, Camo camo, Action<bool, string> done) =>
            ZombiesLab.Ask("camo", node: camo?.Id ?? "", item: gun.Tpl, done: done);

        // ---------- NEW! (user, 2026-11-26: "a NEW! in green next to stuff until they click on it") ----------

        private static HashSet<string> _seen;
        // The profile the list was read for: read again when it changes (a list read before the profile was loaded
        // came from "unknown" and made every gun NEW! again at each boot)
        private static string _seenFor;

        private static string ProfileId => SPT.Reflection.Utils.ClientAppUtils.GetMainApp()?.GetClientBackEndSession()?.Profile?.ProfileId ?? "unknown";

        private static string SeenFile => Path.Combine(ZombiesPlugin.Dir, "stats", $"mastery_seen_{ProfileId}.json");

        private static HashSet<string> Seen
        {
            get
            {
                string id = ProfileId;
                if (_seen != null && _seenFor == id)
                    return _seen;
                _seenFor = id;
                try
                {
                    _seen = File.Exists(SeenFile) ? JsonConvert.DeserializeObject<HashSet<string>>(File.ReadAllText(SeenFile)) : null;
                }
                catch
                {
                    _seen = null;
                }
                return _seen ??= new HashSet<string>();
            }
        }

        public static bool IsNew(string key) => !Seen.Contains(key);

        public static void See(string key)
        {
            if (Seen.Add(key))
                SaveSeen();
        }

        private static void SaveSeen()
        {
            if (_seenFor == "unknown")
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SeenFile));
                File.WriteAllText(SeenFile, JsonConvert.SerializeObject(Seen));
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: 'seen' list not saved ({e.Message})");
            }
        }

        /// <summary>A camo of this gun not looked at yet in its camo list.</summary>
        public static bool CamoNew(Gun gun, Camo camo) => IsNew($"camo:{gun.Tpl}:{camo.Id}");

        /// <summary>
        /// The gun's row (user, 2026-11-27: "only needs to say new when you reach upgrade milestones or can claim points"):
        /// NEW! only for a milestone (every fifth level) reached and not looked at, or points to claim since the row was
        /// last looked at. Challenge and prestige camos unlock on every gun at once: they stay NEW! in the gun's camo
        /// list only, never on the rows.
        /// </summary>
        public static bool RowNew(Gun gun) => MilestoneKeys(gun.Tpl).Any(IsNew) || (ClaimKey(gun.Tpl) is string k && IsNew(k));

        // Every fifth level reached; one reached before this change counts as seen if its camo's row was clicked then
        private static IEnumerable<string> MilestoneKeys(string tpl)
        {
            int reached = Reached(tpl);
            for (int l = 5; l <= Math.Min(reached, MaxLevel); l += 5)
            {
                Camo c = Camos.FirstOrDefault(x => x.Level == l && x.Prestige == 0 && x.Challenge == null && x.GunChallenge == null);
                if (c == null || !Seen.Contains($"row:{tpl}:{c.Id}"))
                    yield return $"ms:{tpl}:{l}";
            }
        }

        // Points waiting at the gun's level now (null: nothing to claim); a level gained later is new again
        private static string ClaimKey(string tpl) => Unclaimed(tpl) > 0 ? $"claim:{tpl}:{LevelOf(Of(tpl).Xp)}" : null;

        private static bool SeeRowQuiet(Gun gun)
        {
            bool added = false;
            foreach (string k in MilestoneKeys(gun.Tpl).ToList())
                added |= Seen.Add(k);
            if (ClaimKey(gun.Tpl) is string ck)
                added |= Seen.Add(ck);
            return added;
        }

        public static void SeeRow(Gun gun)
        {
            if (SeeRowQuiet(gun))
                SaveSeen();
        }

        /// <summary>Every gun's NEW! marked as read (the MARK ALL READ button, and after CLAIM ALL).</summary>
        public static void SeeAll()
        {
            bool added = false;
            foreach (Gun g in Guns())
                added |= SeeRowQuiet(g);
            if (added)
                SaveSeen();
        }

        public static bool AnyNew => Guns().Any(RowNew);

        // ---------- The camos' pictures, and painting a model ----------

        private static readonly Dictionary<string, Texture2D> Pictures = new Dictionary<string, Texture2D>();

        /// <summary>A camo's tile (repeating, for painting) or its card (the unlock window).</summary>
        public static Texture2D Picture(Camo camo, bool card = false)
        {
            if (camo == null)
                return null;
            string key = camo.Id + (card ? "_card" : "");
            if (Pictures.TryGetValue(key, out Texture2D t) && t != null)
                return t;
            string file = !card && camo.Glass?.Body != null ? LabFile(camo.Glass.Body)
                : camo.Prestige > 0 ? Path.Combine(ZombiesPlugin.Dir, "lab", "prestige", $"camo_p{camo.Prestige}.png")
                : Path.Combine(ZombiesPlugin.Dir, "lab", "camo", key + ".png");
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "zm_mastery_" + key, wrapMode = card ? TextureWrapMode.Clamp : TextureWrapMode.Repeat, anisoLevel = 4 };
            if (File.Exists(file))
                t.LoadImage(File.ReadAllBytes(file));
            Pictures[key] = t;
            if (!card)
            {
                Relief(camo, t);
                GlassOn(camo, t);
                RaidLook(camo, t);
            }
            return t;
        }

        // Camos tuned for a raid's light only (the menus keep them as drawn; user, 2026-11-28 after a match: "all look really
        // nice in the menus and some of them need tweaks in game"): brightness, relief depth, shine (multipliers)
        private static readonly Dictionary<string, (float bright, float relief, float shine)> RaidLooks = new Dictionary<string, (float, float, float)>
        {
            ["ch_bliss"] = (0.65f, 1f, 1f),          // "too bright"
            ["ch_section9"] = (0.65f, 1f, 1f),       // "a bit too bright"
            ["ch_biolum"] = (0.8f, 1f, 1f),          // "way too bright" (its maps darker too)
            ["ch_marble"] = (0.75f, 2f, 1.3f),       // "a bit bright ... cant really tell the depth to the seams"
            ["ch_etching"] = (1f, 1.4f, 2f),         // "doesnt have the metallic gold looking shine"
            ["ch_patricks"] = (1f, 2f, 2f),          // "the coins ... dont look shiny or 3d at all"
            ["prestige_1"] = (1.1f, 1.8f, 1.8f),     // Copper "low qual and not really in depth like the blue one"
            ["ch_spandex"] = (1f, 0.8f, 1f),         // "glossy not 3d", then "a bumpy glossed texture": a faint knit
            ["ch_sunshine"] = (1f, 1.5f, 1.3f),      // "make sunshine 3d"
            ["ch_dragon"] = (1f, 1.6f, 1.5f),        // "dragon could be 3d scales too"
            ["ch_ice"] = (1f, 1.3f, 1f),             // "frosted"
            // The cut gems (tools\make_diamond_camo.py)
            ["ch_diamond"] = (1f, 1.3f, 1.6f),
            ["prestige_3"] = (1f, 1.3f, 1.6f),
            ["prestige_4"] = (1f, 1.3f, 1.6f),
            ["toxic_hex"] = (1f, 1.3f, 1.6f),
        };

        private static MethodInfo _setRaidLook;

        private static void RaidLook(Camo camo, Texture2D albedo)
        {
            if (!RaidLooks.TryGetValue(camo.Id, out var look))
                return;
            try
            {
                // An older Pack-a-Punch has no SetCamoRaidLook: the camo goes on as before
                _setRaidLook = _setRaidLook ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetCamoRaidLook", BindingFlags.Public | BindingFlags.Static);
                _setRaidLook?.Invoke(null, new object[] { albedo, look.bright, look.relief, look.shine });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {camo.Id}'s raid look not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        // The wonder weapons whose mods draw their look with a view of their own (glow by charge, moving plasma, idle
        // lightning): template -> that view's type. The copy has no game parts, so the view is put on it in preview
        // mode (its Preview(model, item, upgraded)): user, 2026-11-26 "not animated in mastery preview"
        private static readonly Dictionary<string, string> Views = new Dictionary<string, string>
        {
            ["6a7f2b4e8d11530000000001"] = "RaygunMk2.RaygunMk2View",
            ["6a7e5a71d9a1150000000001"] = "Thundergun.ThundergunView",
            ["6a7f4d6f1b11550000000001"] = "Wunderwaffe.WunderwaffeView",
        };

        public static void PreviewView(GameObject model, Item item, bool upgraded)
        {
            string tpl = item?.TemplateId.ToString();
            if (tpl == null || !Views.TryGetValue(tpl, out string type))
                return;
            try
            {
                MethodInfo m = AccessTools.TypeByName(type)?.GetMethod("Preview", BindingFlags.Public | BindingFlags.Static);
                if (m == null)
                {
                    ZombiesPlugin.Log.LogInfo($"Weapon mastery: {type} has no preview (its mod is older): shown still");
                    return;
                }
                m.Invoke(null, new object[] { model, item, upgraded });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {type}'s preview failed ({e.InnerException?.Message ?? e.Message})");
            }
        }

        private static MethodInfo _setNormal, _setGlass, _setRainbow;

        // A camo file under data\lab: "x" is lab\camo\x.png, "prestige/x" lab\prestige\x.png
        private static string LabFile(string name) =>
            name.Contains("/") ? Path.Combine(ZombiesPlugin.Dir, "lab", name.Replace('/', Path.DirectorySeparatorChar) + ".png")
                : Path.Combine(ZombiesPlugin.Dir, "lab", "camo", name + ".png");

        private static Texture2D LoadLab(string name, bool linear)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            string file = LabFile(name);
            if (!File.Exists(file))
                return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = "zm_glass_" + name.Replace('/', '_'), wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
            t.LoadImage(File.ReadAllBytes(file));
            return t;
        }

        /// <summary>A glass camo's depth, lightning and glow handed to Pack-a-Punch's projector (PaPApi.SetGlass).</summary>
        private static void GlassOn(Camo camo, Texture2D albedo)
        {
            GlassSpec g = camo.Glass;
            if (g == null)
                return;
            try
            {
                // An older Pack-a-Punch has no glass: the camo goes on as a plain one
                _setGlass = _setGlass ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetGlass", BindingFlags.Public | BindingFlags.Static);
                if (_setGlass == null)
                    return;
                // The lightning map is data (how far along, when): read linear
                Texture2D bolt = LoadLab(g.Bolt, true), glow = LoadLab(g.Glow, false);
                _setGlass.Invoke(null, new object[] { albedo, g.Depth, bolt, g.BoltColor, g.BoltRate, g.BoltScale, g.BoltDepth, glow, g.GlowColor, g.GlowArgs });
                if (g.BoltRainbow > 0f)
                {
                    // An older Pack-a-Punch has no rainbow: the lightning stays one colour
                    _setRainbow = _setRainbow ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetGlassRainbow", BindingFlags.Public | BindingFlags.Static);
                    _setRainbow?.Invoke(null, new object[] { albedo, g.BoltRainbow });
                }
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {camo.Id}'s glass not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        /// <summary>
        /// A camo's relief (data\lab\camo\&lt;id&gt;_n.png, tools\make_camo_normal.py from its spec map): handed to
        /// Pack-a-Punch's projector (PaPApi.SetCamoNormal), so Etching's engraving has depth on every gun, as the
        /// Wunderwaffe's own etching does (user, 2026-11-27)
        /// </summary>
        private static void Relief(Camo camo, Texture2D albedo)
        {
            // Its surface too (data\lab\camo\<id>_g.png, tools\make_camo_surface.py: r smoothness, g metalness): Silver
            // Swirl's polish, Ice and Jade's gloss, Mummy's cloth (user, 2026-11-27: "should have roughness")
            Surface(camo, albedo);
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", "camo", camo.Id + "_n.png");
            if (!File.Exists(file))
                return;
            try
            {
                _setNormal = _setNormal ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetCamoNormal", BindingFlags.Public | BindingFlags.Static);
                if (_setNormal == null)
                    return;
                var n = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "zm_mastery_" + camo.Id + "_n", wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
                n.LoadImage(File.ReadAllBytes(file));
                _setNormal.Invoke(null, new object[] { albedo, n, 0.85f });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {camo.Id}'s relief not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        private static MethodInfo _setGloss;

        private static void Surface(Camo camo, Texture2D albedo)
        {
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", "camo", camo.Id + "_g.png");
            if (!File.Exists(file))
                return;
            try
            {
                // An older Pack-a-Punch has no SetCamoGloss: the camo goes on without it
                _setGloss = _setGloss ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("SetCamoGloss", BindingFlags.Public | BindingFlags.Static);
                if (_setGloss == null)
                    return;
                var g = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "zm_mastery_" + camo.Id + "_g", wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
                g.LoadImage(File.ReadAllBytes(file));
                _setGloss.Invoke(null, new object[] { albedo, g, 1f });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: {camo.Id}'s surface not set ({e.InnerException?.Message ?? e.Message})");
            }
        }

        /// <summary>An Origins variant's own glow pattern (white on black), if it has one.</summary>
        public static Texture2D GlowPattern(Camo camo)
        {
            if (camo?.GlowFile == null)
                return null;
            string key = "glow:" + camo.GlowFile;
            if (Pictures.TryGetValue(key, out Texture2D t))
                return t;
            string file = Path.Combine(ZombiesPlugin.Dir, "lab", "prestige", camo.GlowFile + ".png");
            t = null;
            if (File.Exists(file))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "zm_" + camo.GlowFile, wrapMode = TextureWrapMode.Repeat };
                t.LoadImage(File.ReadAllBytes(file));
            }
            Pictures[key] = t;
            return t;
        }

        /// <summary>A camo's spec map (glossy plates, matte grooves: data\lab\camo\&lt;id&gt;_s.png), if it has one.</summary>
        public static Texture2D Spec(Camo camo)
        {
            if (camo == null)
                return null;
            string key = camo.Id + "_s";
            if (Pictures.TryGetValue(key, out Texture2D t))
                return t;
            string file = camo.Prestige > 0 ? Path.Combine(ZombiesPlugin.Dir, "lab", "prestige", $"camo_p{camo.Prestige}_s.png")
                : Path.Combine(ZombiesPlugin.Dir, "lab", "camo", key + ".png");
            t = null;
            if (File.Exists(file))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "zm_mastery_" + key, wrapMode = TextureWrapMode.Repeat };
                t.LoadImage(File.ReadAllBytes(file));
            }
            Pictures[key] = t;
            return t;
        }

        // ---------- Attachments: what each gun really has a choice of (data\gun_attachments.json, tools\gun_attachment_table.py) ----------

        private static Dictionary<string, List<string>> _attachments;
        private static readonly string[] CategoryOrder = { "Optic", "Stock", "Pistol grip", "Foregrip", "Muzzle" };

        public static List<string> AttachmentCategories(Gun gun) => ZombiesAttachments.CategoriesOf(gun?.Build?.Id);

        private static MethodInfo _animate;

        /// <summary>A preview copy's Origins crystal drifting and pulsing (Pack-a-Punch's PaPApi.AnimatePreview).</summary>
        public static void AnimateCrystal(GameObject model)
        {
            try
            {
                _animate = _animate ?? AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("AnimatePreview", BindingFlags.Public | BindingFlags.Static);
                _animate?.Invoke(null, new object[] { model });
            }
            catch (Exception e)
            {
                ZombiesPlugin.Log.LogWarning($"Weapon mastery: crystal not animated ({e.InnerException?.Message ?? e.Message})");
            }
        }

        private static MethodInfo _paint;
        private static bool _paintLooked;

        /// <summary>Pack-a-Punch's camo painter is there (it paints the previews).</summary>
        public static bool CanPaint => Painter != null;

        private static MethodInfo Painter
        {
            get
            {
                if (!_paintLooked)
                {
                    _paintLooked = true;
                    _paint = AccessTools.TypeByName("PaPHideoutModule.PaPApi")?.GetMethod("PaintPreview", BindingFlags.Public | BindingFlags.Static);
                    if (_paint == null)
                        ZombiesPlugin.Log.LogInfo("Weapon mastery: no Pack-a-Punch camo painter (PaP mod missing or old): previews stay plain");
                }
                return _paint;
            }
        }

        /// <summary>
        /// A painter for the viewer: the PaP look (<paramref name="pap"/>, <paramref name="origins"/>) or a mastery camo
        /// on the game's own model (on: paint, off: take it off again).
        /// </summary>
        public static Action<GameObject, Item, bool> PainterFor(bool pap, bool origins, Camo camo)
        {
            MethodInfo m = Painter;
            if (m == null || (!pap && camo == null))
                return null;
            bool asOrigins = pap ? origins : camo.OriginsHue > 0f;
            Texture2D tex = pap || asOrigins ? null : Picture(camo);
            Texture2D spec = pap || asOrigins ? null : Spec(camo);
            float glow = camo?.Glow ?? 0.05f, hue = pap ? 0f : camo.OriginsHue, tiling = pap ? 1f : camo.Tiling;
            Texture2D pattern = pap ? null : GlowPattern(camo);
            bool storm = !pap && camo.Storm;
            float[] anim = pap ? null : camo.PaintArgs();
            int count = m.GetParameters().Length;
            return (go, item, on) =>
            {
                var args = new object[] { go, item, on, asOrigins, tex, spec, tiling, glow, hue, pattern, storm, anim };
                // An older PaP takes fewer; a newer one's further optional ones left at their defaults
                object[] pass = args.Take(count).Concat(Enumerable.Repeat(Type.Missing, Math.Max(0, count - args.Length))).ToArray();
                m.Invoke(null, BindingFlags.OptionalParamBinding | BindingFlags.InvokeMethod, null, pass, null);
            };
        }
    }
}
