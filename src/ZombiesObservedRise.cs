using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Co-op, a client's view of the host's zombies: no blips into the air (user, 2026-12-15: "zombies would
    /// occasionally do a blip into the air"). Fika moves another game's player along the snapshots it receives; when the
    /// next snapshot is late it carries the body on with the last one's velocity, for up to a tenth of a second
    /// (ObservedPlayer: position + velocity * t). A zombie stepping up a step on the host reports, for that one frame,
    /// about 20 m/s upward, and carried on that threw the body 1 to 1.5 m up on the clients (the in-game trace: the host's
    /// zombie rose 0.32 m, the clients' copies 0.8 to 1.5 m in three frames, then dropped back).
    /// So, on a client, after Fika has placed them each frame, a zombie rises at most MaxRise metres a second (stairs and
    /// window climbs stay under it); falling, moving sideways and jumps of more than Teleport (spawns) are left alone.
    /// The host's own zombies, solo play and players are untouched.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    internal class ZombiesObservedRise : MonoBehaviour
    {
        private const float MaxRise = 4f, MinStep = 0.02f, Teleport = 3f;
        private readonly Dictionary<int, float> _shownY = new Dictionary<int, float>();
        private readonly HashSet<int> _alive = new HashSet<int>();
        private bool _logged;

        private void LateUpdate()
        {
            if (!ZombiesNet.Online || ZombiesNet.IsHost || ZombiesNet.Headless || !ZombiesMatch.Active || !Singleton<GameWorld>.Instantiated)
            {
                if (_shownY.Count > 0)
                    _shownY.Clear();
                _logged = false;
                return;
            }
            List<Player> all = Singleton<GameWorld>.Instance.AllAlivePlayersList;
            if (all == null)
                return;
            float step = Mathf.Max(MinStep, MaxRise * Time.deltaTime);
            _alive.Clear();
            foreach (Player p in all)
            {
                if (p == null || p.IsYourPlayer || !ZombiesTeam.IsZombie(p))
                    continue;
                int id = p.GetInstanceID();
                _alive.Add(id);
                Transform t = ((Component)p).transform;
                Vector3 at = t.position;
                if (_shownY.TryGetValue(id, out float was) && at.y > was + step && at.y - was < Teleport)
                {
                    at.y = was + step;
                    t.position = at;
                    if (!_logged)
                    {
                        _logged = true;
                        ZombiesDebug.Log("[co-op] a zombie's rise smoothed here (Fika carried it on with a step-up's speed; logged once a match)");
                    }
                }
                _shownY[id] = at.y;
            }
            if (_shownY.Count > _alive.Count)
            {
                var gone = new List<int>();
                foreach (int id in _shownY.Keys)
                    if (!_alive.Contains(id))
                        gone.Add(id);
                foreach (int id in gone)
                    _shownY.Remove(id);
            }
        }
    }
}
