using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The party's leader took everyone into the lobby while you're somewhere else in the menus (Dr. K's Lab, Customise,
    /// statistics, settings, or the main menu itself): a message at the top of the screen until you're there or ready (user,
    /// 2026-11-30: "Players are waiting for you to ready up! Exit the menus to go to the ready up lobby."). TAKE ME THERE, or
    /// a click anywhere on it, goes straight to the lobby (user, 2026-12-02).
    /// Ready and away when the leader starts the countdown: the countdown shows here instead, with NOT READY (user,
    /// 2026-12-02: "we need the countdown to pop up at the top with a not ready button too").
    /// </summary>
    internal sealed class ZombiesReadyNag : MonoBehaviour
    {
        private GUIStyle _title, _body, _button;

        private enum Say { Nothing, ReadyUp, Countdown }

        private static Say What()
        {
            if (ZombiesNet.Headless || ZombiesMatch.Active || !ZombiesPlugin.AtMenus)
                return Say.Nothing;
            ZombiesParty.Party mine = ZombiesParty.Mine;
            if (mine == null || !mine.Lobby || mine.State != "open" || ZombiesParty.IsHost)
                return Say.Nothing;
            // Looking at the lobby right now: nothing to say
            bool pageOver = ZombiesStatsScreen.Open || ZombiesControls.PageOpen || ZombiesLabPage.Open;
            if (ZombiesFrontEnd.InLobby && !pageOver)
                return Say.Nothing;
            if (!ZombiesParty.WantReady)
                return Say.ReadyUp;
            return ZombiesParty.Counting ? Say.Countdown : Say.Nothing;
        }

        private void OnGUI()
        {
            Say say = Event.current == null ? Say.Nothing : What();
            if (say == Say.Nothing)
                return;
            float s = Screen.height / 1080f;
            if (_title == null)
            {
                _title = ZombiesUi.ImguiLabel(Mathf.RoundToInt(26 * s), ZombiesUi.Red, TextAnchor.UpperLeft, true);
                _title.wordWrap = true;
                _body = ZombiesUi.ImguiLabel(Mathf.RoundToInt(19 * s), Color.white, TextAnchor.UpperLeft);
                _body.wordWrap = true;
                _button = ZombiesUi.ImguiButton(Mathf.RoundToInt(18 * s));
            }
            GUI.depth = -2000;
            // Top middle: clear of the Dr. K points (top right in the Lab and on the menu) and the menu buttons
            float w = 560f * s, h = 150f * s, x = (Screen.width - w) / 2f, y = 18f * s;
            var box = new Rect(x, y, w, h);
            // A pulse on the panel so it's seen
            float pulse = 0.82f + 0.18f * Mathf.Sin(Time.unscaledTime * 4f);
            Color before = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.78f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = new Color(ZombiesUi.Red.r, ZombiesUi.Red.g, ZombiesUi.Red.b, pulse);
            GUI.DrawTexture(new Rect(x, y, 5f * s, h), Texture2D.whiteTexture);
            GUI.color = before;
            var buttonRect = new Rect(x + w - 200f * s, y + h - 44f * s, 186f * s, 34f * s);
            if (say == Say.ReadyUp)
            {
                GUI.Label(new Rect(x + 18f * s, y + 10f * s, w - 30f * s, 66f * s), "PLAYERS ARE WAITING FOR YOU TO READY UP!", _title);
                GUI.Label(new Rect(x + 18f * s, y + 74f * s, w - 230f * s, 60f * s), "Click here to go to the ready up lobby.", _body);
                // The button, or a click anywhere on the message
                if (GUI.Button(buttonRect, "TAKE ME THERE", _button)
                    || Event.current.type == EventType.MouseUp && Event.current.button == 0 && box.Contains(Event.current.mousePosition))
                {
                    ZombiesUi.Sound("select");
                    ZombiesParty.TakeMeToLobby();
                    Event.current.Use();
                }
                return;
            }
            int n = ZombiesParty.CountdownLeft;
            GUI.Label(new Rect(x + 18f * s, y + 10f * s, w - 30f * s, 40f * s), n > 0 ? $"MATCH STARTS IN {n}" : "STARTING...", _title);
            GUI.Label(new Rect(x + 18f * s, y + 50f * s, w - 30f * s, 50f * s), "You're ready: you go in with your party when it hits zero.", _body);
            if (GUI.Button(new Rect(x + 14f * s, y + h - 44f * s, 186f * s, 34f * s), "NOT READY", _button))
            {
                ZombiesUi.Sound("toggle");
                ZombiesParty.ToggleReady();
            }
            if (GUI.Button(buttonRect, "TAKE ME THERE", _button))
            {
                ZombiesUi.Sound("select");
                ZombiesParty.TakeMeToLobby();
            }
        }
    }
}
