using BepInEx.Configuration;

namespace KennerZombies
{
    /// <summary>
    /// The thrown and fired things' physics, tunable live (user, 2026-11-26: "the war machine nades come out so slow and
    /// don't have a good trajectory or drop off, the monkey bomb is too bouncy and the grenades are too frictional").
    /// Set from the cheat menu's Physics tab (ZombiesCheats) while playing; once they feel right, bake them in as these
    /// defaults (release builds put every dev setting back to its default).
    /// </summary>
    internal static class ZombiesThrowTuning
    {
        public const string Section = "26. Throwing physics (dev)";

        // The plain War Machine's M67 (ZombiesWarMachine): speed out of the barrel, gravity (x the game's), a lift above the
        // aim, air drag (speed lost per second, as a share), what it keeps off a hit (into the surface / along it)
        public static ConfigEntry<float> WmSpeed, WmGravity, WmLift, WmDrag, WmBounce, WmGrip;
        // The Cymbal Monkey (ZombiesMonkey): its bounce, and how much of its run it keeps after the first hop
        public static ConfigEntry<float> MonkeyBounce, MonkeyHopKeep, MonkeyFriction;
        // Hand grenades (ZombiesMonkey.Grip): bounce, friction (sliding / starting), spin damping
        public static ConfigEntry<float> NadeBounce, NadeFriction, NadeStaticFriction, NadeSpinDrag;

        // Blasts (user, 2026-11-26: "Sally explosion size is way too big", "too big on the War Machine when PaP'd"): how far
        // the blast reaches zombies (m), and which of the game's explosion effects shows ("" = the shell's own). An effect
        // can't be scaled: a smaller-looking one is picked from the game's list (the cheat menu's Physics tab)
        public static ConfigEntry<float> SallyReach, WmPapReach;
        public static ConfigEntry<string> SallyLook, WmPapLook;

        public static void Bind(ConfigFile config)
        {
            SallyReach = config.Bind(Section, "Sally: blast radius (m)", 2.5f, new ConfigDescription(
                "How far Mustang & Sally's small blast reaches zombies (was 3, before that 4.2).", new AcceptableValueRange<float>(0.5f, 10f)));
            // A small pop by default (user, 2026-11-27: "sally explosions too big visibly"); a new key so the saved empty value
            // doesn't keep the big one
            SallyLook = config.Bind(Section, "Sally: explosion look", "big_round_impact_explosive",
                "The game's explosion effect for Sally's shell (empty: a small one: the 12.7 explosive round's pop, else the 40mm shell's own).");
            WmPapReach = config.Bind(Section, "War Machine PaP: blast reach (m)", 5f, new ConfigDescription(
                "How far the Pack-a-Punched War Machine's blast reaches zombies (was 7).", new AcceptableValueRange<float>(0.5f, 12f)));
            WmPapLook = config.Bind(Section, "War Machine PaP: explosion effect", "", "The game's explosion effect for the PaP'd War Machine (empty: the shell's own).");
            // 2026-11-26 starting points: faster with a real arc (was 20 m/s, no lift, no drag)
            WmSpeed = config.Bind(Section, "War Machine: launch speed (m/s)", 34f, new ConfigDescription(
                "How fast the plain War Machine's M67 leaves the barrel (was 20).", new AcceptableValueRange<float>(5f, 80f)));
            WmGravity = config.Bind(Section, "War Machine: gravity (x)", 1.15f, new ConfigDescription(
                "How hard it drops (1 = the game's gravity).", new AcceptableValueRange<float>(0.1f, 4f)));
            WmLift = config.Bind(Section, "War Machine: lift above the aim (deg)", 3f, new ConfigDescription(
                "Tilts the shot up a little from where you aim, so the arc comes down on it.", new AcceptableValueRange<float>(-10f, 30f)));
            WmDrag = config.Bind(Section, "War Machine: air drag", 0.15f, new ConfigDescription(
                "Speed lost through the air each second (a share: 0.15 = 15%). Gives the arc its drop-off.", new AcceptableValueRange<float>(0f, 2f)));
            WmBounce = config.Bind(Section, "War Machine: bounce", 0.32f, new ConfigDescription(
                "How much of its speed into a surface it bounces back with.", new AcceptableValueRange<float>(0f, 1f)));
            WmGrip = config.Bind(Section, "War Machine: keep along a surface", 0.7f, new ConfigDescription(
                "How much of its speed along a surface it keeps on a hit (lower: it stops sooner).", new AcceptableValueRange<float>(0f, 1f)));

            // Was bounce 0.12 and half its run kept after the first hop: "too bouncy"; then 0.03 / 0.25: "barely bounces, should
            // bounce a bit across the floor but not much" (user, 2026-11-26)
            // Then 0.08 / 0.4 / grip 1.1 (the higher of it and the floor's): "still too sticky too much friction no bounces"
            // (user, 2026-11-27): new keys so the old saved values don't hold the new defaults back
            MonkeyBounce = config.Bind(Section, "Monkey: bounciness", 0.2f, new ConfigDescription(
                "How bouncy a thrown Cymbal Monkey is (was 0.08).", new AcceptableValueRange<float>(0f, 1f)));
            MonkeyHopKeep = config.Bind(Section, "Monkey: run kept per hop", 0.65f, new ConfigDescription(
                "How much of its speed along the ground it keeps after each landing (three hops, then it settles; was 0.4 then stop).", new AcceptableValueRange<float>(0f, 1f)));
            MonkeyFriction = config.Bind(Section, "Monkey: grip", 0.45f, new ConfigDescription(
                "How grippy a landed monkey is (averaged with the floor's; was 1.1, the higher of the two).", new AcceptableValueRange<float>(0f, 2f)));

            // Was friction 1.2 / 1.5 (the higher of it and the floor's), bounce 0.02, spin damping 4: they stopped dead
            NadeBounce = config.Bind(Section, "Grenades: bounce", 0.12f, new ConfigDescription(
                "How bouncy thrown M67s are (was 0.02).", new AcceptableValueRange<float>(0f, 1f)));
            NadeFriction = config.Bind(Section, "Grenades: sliding friction", 0.5f, new ConfigDescription(
                "Friction while it slides (averaged with the floor's; was 1.2, taking the higher of the two).", new AcceptableValueRange<float>(0f, 2f)));
            NadeStaticFriction = config.Bind(Section, "Grenades: starting friction", 0.65f, new ConfigDescription(
                "Friction before it starts sliding (was 1.5).", new AcceptableValueRange<float>(0f, 2f)));
            NadeSpinDrag = config.Bind(Section, "Grenades: spin damping", 1.2f, new ConfigDescription(
                "How quickly it stops rolling (was 4).", new AcceptableValueRange<float>(0f, 10f)));
        }

        public static float Get(ConfigEntry<float> e, float fallback) => e?.Value ?? fallback;

        /// <summary>The explosion effect to show instead (null: leave it).</summary>
        public static string Look(ConfigEntry<string> e) => string.IsNullOrWhiteSpace(e?.Value) ? null : e.Value.Trim();

        /// <summary>The game's explosion effect names (Effects' own list), for the cheat menu's picker.</summary>
        public static System.Collections.Generic.List<string> EffectNames()
        {
            try
            {
                var fx = Comfort.Common.Singleton<Systems.Effects.Effects>.Instance;
                if (fx != null && HarmonyLib.Traverse.Create(fx).Field("_names").GetValue() is System.Collections.IDictionary names)
                {
                    var list = new System.Collections.Generic.List<string>();
                    foreach (object k in names.Keys)
                        list.Add(k as string);
                    list.Sort();
                    return list;
                }
            }
            catch
            {
            }
            return new System.Collections.Generic.List<string>();
        }
    }
}
