using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Movement and the stance HUD in a zombies match (user, 2026-11-28):
    ///
    /// - No walking speeds or crouch heights in between: EFT's speed wheel, slow-walk toggle and crouch-height wheel do
    ///   nothing for your own player, so it's full speed standing or crouched (prone as EFT has it). The only slow-downs
    ///   are EFT's own brief one after a fall from a height and our slap stagger (ZombiesControls).
    /// - EFT's stance figure kept, moved to the bottom left and always shown; its speed and crouch-height sliders, their
    ///   notches, the stamina bars and the noise meter hidden.
    /// - Under it, the health bar (ZombiesSlaps: 50 a slap).
    /// - A sprint bar of our own under the crosshair (F12 "Sprint bar"): small and see-through, shown while running and
    ///   while it refills; once used, no running again until it's full.
    ///
    /// All put back when the match ends; a normal raid never sees any of it.
    /// </summary>
    internal static class ZombiesStance
    {
        public static ConfigEntry<bool> SprintBar;

        public static void Bind(ConfigFile config, string section)
        {
            SprintBar = config.Bind(section, "Sprint bar", true, new ConfigDescription(
                "A small sprint bar under the crosshair while you run and while it refills (you can't run again until it's full).", null,
                new ZombiesPlugin.ConfigurationManagerAttributes { Order = 102 }));
        }

        // ---------- No speeds or heights in between ----------

        private static bool _ours;
        private static bool _patched;

        /// <summary>A speed change of our own (the slap stagger), let through.</summary>
        public static void OwnSpeed(Player me, float delta)
        {
            _ours = true;
            try
            {
                me.ChangeSpeed(delta);
            }
            finally
            {
                _ours = false;
            }
        }

        public static void Patch(Harmony harmony)
        {
            if (_patched)
                return;
            _patched = true;
            harmony.Patch(AccessTools.Method(typeof(Player), nameof(Player.ChangeSpeed)),
                prefix: new HarmonyMethod(typeof(ZombiesStance), nameof(NoSpeedSteps)));
            harmony.Patch(AccessTools.Method(typeof(Player), nameof(Player.ChangePose)),
                prefix: new HarmonyMethod(typeof(ZombiesStance), nameof(NoHeightSteps)));
            // Every CanSprint there is (EFT's Physical, and any mod's own physical, Fika's included)
            int sprints = 0;
            foreach (Type t in AccessTools.AllTypes().Where(t => typeof(PhysicalBase).IsAssignableFrom(t)))
            {
                var getter = AccessTools.DeclaredPropertyGetter(t, nameof(PhysicalBase.CanSprint));
                if (getter == null || getter.IsAbstract)
                    continue;
                harmony.Patch(getter, postfix: new HarmonyMethod(typeof(ZombiesStance), nameof(NoRunUntilFull)));
                sprints++;
            }
            ZombiesPlugin.Log.LogInfo($"Zombies stance: speed and crouch steps off, sprint waits for a full bar ({sprints} sprint check(s))");
            harmony.Patch(AccessTools.Method(typeof(BattleStancePanel), nameof(BattleStancePanel.AnimatedHide)),
                prefix: new HarmonyMethod(typeof(ZombiesStance), nameof(KeepShown)));
        }

        private static bool Mine(Player p) => ZombiesMatch.Active && p != null && p.IsYourPlayer;

        // The speed wheel and the slow-walk toggle: nothing below full speed unless it's ours
        private static bool NoSpeedSteps(Player __instance, float speedDelta)
        {
            if (_ours || !Mine(__instance) || speedDelta >= 0f)
                return true;
            return false;
        }

        // The crouch-height wheel: only all the way down or all the way up (the crouch key, standing from prone)
        private static bool NoHeightSteps(Player __instance, float poseDelta)
        {
            if (!Mine(__instance) || __instance.MovementContext == null)
                return true;
            float to = Mathf.Clamp01(__instance.PoseLevel + poseDelta);
            return to < 0.02f || to > 0.98f;
        }

        // ---------- The sprint bar's rule: once used, no running until it's full ----------

        private static PhysicalBase _myPhysical;

        private static void NoRunUntilFull(PhysicalBase __instance, ref bool __result)
        {
            if (!__result || !ZombiesMatch.Active || _myPhysical == null || !ReferenceEquals(__instance, _myPhysical) || __instance.Sprinting)
                return;
            Stamina st = __instance.Stamina;
            if (st != null && st.Current < st.TotalCapacity * 0.99f)
                __result = false;
        }

        // ---------- Each frame on your own player ----------

        private static float _nextFull, _nextLook;

        public static void Tick(Player me)
        {
            if (!ZombiesMatch.Active || me == null)
                return;
            _myPhysical = me.Physical;
            MovementContext m = me.MovementContext;
            // Back to full speed whenever something left it lower (a speed set before the match, the slap stagger's end),
            // not every frame (forcing it each frame fought EFT's and the walk lurched)
            if (m != null && Time.time >= _nextFull && ZombiesDowned.Mine == ZombiesDowned.State.Up && !ZombiesControls.Staggered)
            {
                _nextFull = Time.time + 1f;
                if (m.CharacterMovementSpeed < 0.95f)
                    OwnSpeed(me, 1f - m.CharacterMovementSpeed);
            }
            TickPanel(me);
        }

        // ---------- EFT's stance figure, tidied ----------

        private static EftBattleUIScreen _screen;
        private static BattleStancePanel _panel;
        private static RectTransform _moved;
        private static Vector3 _movedFrom;
        private static readonly List<GameObject> Hidden = new List<GameObject>();
        private static bool _logged;
        private static Rect _figure;
        private static int _figureFor;

        private static void TickPanel(Player me)
        {
            if (_screen == null && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 1f;
                _screen = UnityEngine.Object.FindObjectOfType<EftBattleUIScreen>();
            }
            BattleStancePanel panel = _screen != null ? _screen._battleStancePanel : null;
            if (panel == null)
                return;
            try
            {
                if (panel != _panel)
                    TakeOver(panel);
                foreach (GameObject go in Hidden)
                    if (go != null && go.activeSelf)
                        go.SetActive(false);
                // Where the bar goes is taken once (and again on a new screen size): the figure's picture changes size with
                // the stance, and the bar moved with it (user, 2026-11-28: "the health bar needs to be static")
                if (_figure.width <= 1f || _figureFor != Screen.height)
                {
                    Rect f = FigureRect(panel);
                    if (f.width > 1f)
                    {
                        _figure = f;
                        _figureFor = Screen.height;
                    }
                }
            }
            catch (Exception e)
            {
                if (!_logged)
                {
                    _logged = true;
                    ZombiesPlugin.Log.LogWarning($"Zombies stance panel: {e.Message}");
                }
            }
        }

        private static void TakeOver(BattleStancePanel panel)
        {
            Restore();
            _panel = panel;
            // What stays: the figure (and the voice and bipod icons that share the panel)
            var keep = new List<Transform>();
            foreach (BattleStance b in panel._battleStances ?? new List<BattleStance>())
                if (b?.StanceObject != null)
                    keep.Add(b.StanceObject.transform);
            if (panel._voipPanel != null)
                keep.Add(panel._voipPanel.transform);
            if (panel._bipodPanel != null)
                keep.Add(panel._bipodPanel.transform);
            foreach (Component c in new Component[]
                     { panel._speedSlider, panel._stanceSlider, panel._notchesPlaceholder, panel._finalNotch, panel._sprintFillImage, panel._handsFillImage, panel._noiseLevel })
            {
                GameObject go = Outermost(c, panel.transform, keep);
                if (go != null && !Hidden.Contains(go))
                    Hidden.Add(go);
            }
            foreach (GameObject go in Hidden)
                go.SetActive(false);
            // Moved so the figure sits at the bottom left
            Rect fig = FigureRect(panel);
            if (fig.width > 1f && panel.transform is RectTransform rt)
            {
                Canvas canvas = panel.GetComponentInParent<Canvas>();
                Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                float s = Screen.height / 1080f;
                RectTransform parent = rt.parent as RectTransform ?? rt;
                Vector2 fromScreen = new Vector2(fig.xMin, Screen.height - fig.yMax), toScreen = new Vector2(40f * s, fromScreen.y);
                if (RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, fromScreen, cam, out Vector3 a)
                    && RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, toScreen, cam, out Vector3 b))
                {
                    _moved = rt;
                    _movedFrom = rt.position;
                    rt.position += b - a;
                }
            }
            panel.AnimatedShow(false);
            ZombiesPlugin.Log.LogInfo($"Zombies stance panel: {Hidden.Count} part(s) hidden ({string.Join(", ", Hidden.Select(g => g.name))}), figure moved left from x {fig.xMin:0}");
        }

        // The highest object holding the component that holds nothing we keep (a bar's background goes with its fill)
        private static GameObject Outermost(Component c, Transform root, List<Transform> keep)
        {
            if (c == null)
                return null;
            Transform t = c.transform;
            while (t.parent != null && t.parent != root && !keep.Any(k => k != null && k.IsChildOf(t.parent)))
                t = t.parent;
            return keep.Any(k => k != null && k.IsChildOf(t)) ? null : t.gameObject;
        }

        // The figure on screen (IMGUI space: y down)
        private static Rect FigureRect(BattleStancePanel panel)
        {
            BattleStance shown = panel._battleStances?.FirstOrDefault(b => b?.StanceObject != null && b.StanceObject.activeInHierarchy)
                                 ?? panel._battleStances?.FirstOrDefault(b => b?.StanceObject != null);
            if (!(shown?.StanceObject?.transform is RectTransform rt))
                return Rect.zero;
            Canvas canvas = panel.GetComponentInParent<Canvas>();
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
            foreach (Vector3 c in corners)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, c);
                xMin = Mathf.Min(xMin, p.x);
                xMax = Mathf.Max(xMax, p.x);
                yMin = Mathf.Min(yMin, p.y);
                yMax = Mathf.Max(yMax, p.y);
            }
            return new Rect(xMin, Screen.height - yMax, xMax - xMin, yMax - yMin);
        }

        // EFT hides the panel a few seconds after you stop moving: in a match it stays up
        private static bool KeepShown(BattleStancePanel __instance) => !(ZombiesMatch.Active && ReferenceEquals(__instance, _panel));

        /// <summary>The match is over: EFT's panel as it was.</summary>
        public static void Restore()
        {
            foreach (GameObject go in Hidden)
                if (go != null)
                    go.SetActive(true);
            Hidden.Clear();
            if (_moved != null)
                _moved.position = _movedFrom;
            _moved = null;
            _panel = null;
            _screen = null;
            _myPhysical = null;
            _figure = Rect.zero;
            _shownHp = -1f;
        }

        // ---------- The health bar, under the figure ----------

        private static float _shownHp = -1f, _ghostHp;
        private static Texture2D _white;

        private static Texture2D White
        {
            get
            {
                if (_white == null)
                {
                    _white = new Texture2D(1, 1);
                    _white.SetPixel(0, 0, Color.white);
                    _white.Apply();
                }
                return _white;
            }
        }

        public static void Draw()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint || !ZombiesMatch.Active)
                return;
            Player me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (me == null || ZombiesDowned.Mine != ZombiesDowned.State.Up || ZombiesFrontEnd.InMatchMenu)
                return;
            float s = Screen.height / 1080f;
            DrawHealth(s);
            DrawSprint(me, s);
        }

        private static void DrawHealth(float s)
        {
            float max = ZombiesSlaps.MaxHealth, hp = ZombiesSlaps.Health;
            if (max <= 0f)
                return;
            // A slap's chunk lingers red and drains after it (as the newer games' bars)
            if (_shownHp < 0f || hp > _shownHp)
                _shownHp = _ghostHp = hp;
            _shownHp = hp;
            if (Time.time - ZombiesSlaps.LastHitAt > 0.4f)
                _ghostHp = Mathf.MoveTowards(_ghostHp, hp, max * Time.deltaTime * 0.8f);
            _ghostHp = Mathf.Max(_ghostHp, hp);
            // Under the figure, as wide as two of it at least; bottom left if the figure isn't found
            float width = Mathf.Max(170f * s, _figure.width * 2f), height = 11f * s;
            float x = _figure.width > 1f ? _figure.xMin : 40f * s;
            float y = _figure.width > 1f ? _figure.yMax + 10f * s : Screen.height - 70f * s;
            Color was = GUI.color;
            // Plate
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(x - 2f * s, y - 2f * s, width + 4f * s, height + 4f * s), White);
            // Lost to the last slap, red
            GUI.color = new Color(0.85f, 0.12f, 0.1f, 0.9f);
            GUI.DrawTexture(new Rect(x, y, width * Mathf.Clamp01(_ghostHp / max), height), White);
            // What's left: white, reddening when low; a flash as it's hit
            float frac = Mathf.Clamp01(hp / max);
            float flash = Mathf.Clamp01(1f - (Time.time - ZombiesSlaps.LastHitAt) / 0.25f);
            Color fill = frac <= 0.34f ? Color.Lerp(new Color(1f, 0.35f, 0.3f), Color.white, flash) : Color.Lerp(new Color(0.95f, 0.95f, 0.92f), new Color(1f, 0.6f, 0.55f), flash);
            GUI.color = new Color(fill.r, fill.g, fill.b, 0.95f);
            GUI.DrawTexture(new Rect(x, y, width * frac, height), White);
            // A notch for every slap's worth (50): Jugger-Nog's longer bar shows its extra hits
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            int slaps = Mathf.RoundToInt(max / ZombiesSlaps.HpPerSlap);
            for (int i = 1; i < slaps; i++)
                GUI.DrawTexture(new Rect(x + width * i / slaps - 1f * s, y, 2f * s, height), White);
            GUI.color = was;
        }

        // ---------- The sprint bar, under the crosshair ----------

        private static float _sprintAlpha;

        private static void DrawSprint(Player me, float s)
        {
            Stamina st = me.Physical?.Stamina;
            if (st == null || st.TotalCapacity <= 0f)
                return;
            float frac = Mathf.Clamp01(st.Current / st.TotalCapacity);
            bool want = SprintBar?.Value != false && (me.Physical.Sprinting || frac < 0.99f);
            _sprintAlpha = Mathf.MoveTowards(_sprintAlpha, want ? 1f : 0f, Time.deltaTime / (want ? 0.12f : 0.35f));
            if (_sprintAlpha <= 0.001f)
                return;
            float width = 70f * s, height = 4f * s;
            // Below the crosshair at its widest (user, 2026-11-28: "in the way of the fully expanded crosshair")
            float x = Screen.width / 2f - width / 2f, y = Screen.height / 2f + 88f * s;
            Color was = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.35f * _sprintAlpha);
            GUI.DrawTexture(new Rect(x - 1f * s, y - 1f * s, width + 2f * s, height + 2f * s), White);
            // White while it can run; dimmer while it's refilling and you can't
            bool locked = !me.Physical.Sprinting && frac < 0.99f;
            GUI.color = locked ? new Color(0.75f, 0.75f, 0.75f, 0.35f * _sprintAlpha) : new Color(1f, 1f, 1f, 0.6f * _sprintAlpha);
            GUI.DrawTexture(new Rect(x, y, width * frac, height), White);
            GUI.color = was;
        }
    }
}
