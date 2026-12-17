using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// The mystery box's spots in a zombies match: the layout's BoxSpots (placed with F8). The box starts at a random one,
    /// never in the spawn room (the spot nearest the players' spawn or any in its zone; Stronghold also not zone 2); every spot it isn't at shows the empty stand (BoxFake: the
    /// crates with the teddy on them). When the teddy sends it off, it lands at a random other spot. Outside a match the
    /// box uses the hideout's two F12 spots (ZombiesPlugin) instead.
    /// </summary>
    internal class MatchBoxSpots
    {
        private readonly List<(Vector3 position, Quaternion rotation)> _places;
        private static readonly System.Random Dice = new System.Random();
        private readonly BoxFake[] _fakes;

        public MysteryBox Box { get; private set; }

        /// <summary>The match's box spots (the last made), so nothing has to search the scene for the box.</summary>
        public static MatchBoxSpots Current { get; private set; }

        // Spots on the map's own stand (Entry.OwnStand): no cinder blocks there, the box sits on the spot itself
        private readonly bool[] _ownStand;

        public MatchBoxSpots(List<(Vector3 position, Quaternion rotation)> places, List<bool> ownStand = null)
        {
            Current = this;
            _places = places;
            _fakes = new BoxFake[places.Count];
            _ownStand = new bool[places.Count];
            for (int i = 0; ownStand != null && i < places.Count && i < ownStand.Count; i++)
                _ownStand[i] = ownStand[i];
        }

        public int Count => _places.Count;

        public (Vector3 position, Quaternion rotation) Place(int spot) => _places[spot];

        /// <summary>The box nearest to a place right now (the fire sale's extra ones too), null with none out.</summary>
        public MysteryBox Nearest(Vector3 at)
        {
            MysteryBox best = Box;
            float near = best != null ? (best.transform.position - at).sqrMagnitude : float.MaxValue;
            foreach (MysteryBox extra in _extra)
            {
                if (extra == null)
                    continue;
                float d = (extra.transform.position - at).sqrMagnitude;
                if (d < near)
                {
                    near = d;
                    best = extra;
                }
            }
            return best;
        }

        /// <summary>A random spot other than this one.</summary>
        public int Other(int spot)
        {
            if (_places.Count < 2)
                return spot;
            // Any other spot, opened areas or not (the original: the box can land behind a door nobody has bought yet). Our own dice:
            // EFT reseeds Unity's Random on shots, which made rolls repeat (ZombiesPowerUps)
            int next = Dice.Next(0, _places.Count - 1);
            return next >= spot ? next + 1 : next;
        }

        /// <summary>The top of this spot's plank (the box stands on it), or null.</summary>
        public float? PlankTop(int spot)
        {
            if (spot < 0 || spot >= _fakes.Length)
                return null;
            if (_ownStand[spot])
                return _places[spot].position.y;
            if (_fakes[spot] == null)
                ShowFake(spot, true);
            return _fakes[spot]?.PlankTop;
        }

        public void ShowFake(int spot, bool on)
        {
            if (spot < 0 || spot >= _fakes.Length)
                return;
            // Every spot has its stand; "off" only takes the cases and teddy away (the box is there)
            if (_fakes[spot] == null)
            {
                GameObject prefab = ZombiesAssets.Fake();
                if (prefab == null)
                    return;
                _fakes[spot] = Object.Instantiate(prefab).AddComponent<BoxFake>();
                _fakes[spot].Init(_places[spot]);
                if (_ownStand[spot])
                    _fakes[spot].OnOwnStand(_places[spot].position.y);
            }
            if (_fakes[spot] != null)
                _fakes[spot].Show(on);
        }

        /// <summary>The box set out at its first spot: random, but never the one nearest where the players start.</summary>
        public void SetOut(Vector3 playersStart, int fixedSpot = -1)
        {
            GameObject prefab = ZombiesAssets.Box();
            if (prefab == null || _places.Count == 0)
            {
                ZombiesPlugin.Log.LogWarning("Zombies match: no mystery box (bundle not loaded or no box spots)");
                return;
            }
            int nearest = Enumerable.Range(0, _places.Count).OrderBy(i => Vector3.Distance(_places[i].position, playersStart)).First();
            // Never in the spawn room: not the spot nearest the start, nor any spot in the start's own zone. Every other
            // spot is an equal chance, either side next to the spawn or at the back of the map; the spawn room only comes
            // up later, when the teddy sends the box off (Other). User, 2026-12-06 (Kino). Stronghold also keeps the box
            // out of zone 2, its north start yard (user, 2026-11-02)
            int startZone = ZombiesZones.ZoneAt(playersStart);
            bool stronghold = (Comfort.Common.Singleton<EFT.GameWorld>.Instance?.LocationId ?? "").IndexOf("stronghold", System.StringComparison.OrdinalIgnoreCase) >= 0;
            var choices = Enumerable.Range(0, _places.Count).Where(i => i != nearest
                && (startZone <= 0 || ZombiesZones.ZoneAt(_places[i].position) != startZone)
                && (!stronghold || ZombiesZones.ZoneAt(_places[i].position) != 2)).ToList();
            if (choices.Count == 0)
                choices = Enumerable.Range(0, _places.Count).Where(i => i != nearest || _places.Count == 1).ToList();
            // Every spot comes round (user, 2026-12-14: "equal chance to spawn anywhere first"): the picks were even, but
            // pure luck gave one spot 5 of 21 matches and another none. The last few first spots on this map sit out
            // (half the spots), so it is never the same place again soon, and all stay as likely over time
            List<int> before = fixedSpot < 0 ? FirstSpots() : new List<int>();
            var fresh = choices.Where(i => !before.Take(choices.Count / 2).Contains(i)).ToList();
            if (fresh.Count == 0)
                fresh = choices;
            int start = fixedSpot >= 0 && fixedSpot < _places.Count ? fixedSpot : fresh[Dice.Next(0, fresh.Count)];
            if (fixedSpot < 0 && ZombiesNet.IsHost)
                KeepFirstSpot(before, start);
            CarveSpots(prefab);
            Box = Object.Instantiate(prefab).AddComponent<MysteryBox>();
            Box.Match = this;
            Box.Init(start, _places[start]);
            for (int i = 0; i < _places.Count; i++)
                ShowFake(i, i != start);
            ZombiesPlugin.Log.LogInfo($"Zombies match: mystery box at spot {start + 1} of {_places.Count} (spot {nearest + 1}, by the spawn, left out)");
        }

        // Where the box stood first in the last matches on this map, newest first: stats/box_starts.txt, a line a map
        private static string StartsFile => System.IO.Path.Combine(ZombiesPlugin.Dir, "stats", "box_starts.txt");

        private static string[] StartLines()
        {
            try
            {
                return System.IO.File.Exists(StartsFile) ? System.IO.File.ReadAllLines(StartsFile) : new string[0];
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"box starts not read: {e.Message}");
                return new string[0];
            }
        }

        private static List<int> FirstSpots()
        {
            string line = StartLines().FirstOrDefault(l => l.StartsWith(ZombiesMatch.LocationHere + ":"));
            return line == null ? new List<int>()
                : line.Substring(line.IndexOf(':') + 1).Split(',').Select(v => int.TryParse(v.Trim(), out int i) ? i : -1).Where(i => i >= 0).ToList();
        }

        private static void KeepFirstSpot(List<int> before, int start)
        {
            try
            {
                string map = ZombiesMatch.LocationHere + ":";
                before.Insert(0, start);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StartsFile));
                System.IO.File.WriteAllLines(StartsFile, StartLines().Where(l => !l.StartsWith(map))
                    .Concat(new[] { map + string.Join(",", before.Take(20)) }).ToArray());
            }
            catch (System.Exception e)
            {
                ZombiesDebug.Log($"box start not kept: {e.Message}");
            }
        }

        // Every spot cut out of the navmesh, the box's body size (a box or its stand stands at each): only players were stopped
        // by it, zombies' routes went straight through (user, 2026-11-30: "zombies do walk through the mystery box?")
        private readonly List<GameObject> _carves = new List<GameObject>();

        private void CarveSpots(GameObject prefab)
        {
            foreach (GameObject c in _carves)
                if (c != null)
                    Object.Destroy(c);
            _carves.Clear();
            BoxCollider body = prefab.transform.Find("Colliders")?.GetComponent<BoxCollider>();
            Vector3 size = body != null ? Vector3.Scale(body.size, body.transform.localScale) * MysteryBox.BoxScale : new Vector3(1.6f, 1f, 0.8f);
            Vector3 centre = body != null ? Vector3.Scale(body.center, body.transform.localScale) * MysteryBox.BoxScale : new Vector3(0f, 0.5f, 0f);
            foreach (var (position, rotation) in _places)
            {
                var go = new GameObject("KZ_BoxSpotCarve");
                go.transform.SetPositionAndRotation(position, rotation);
                var o = go.AddComponent<UnityEngine.AI.NavMeshObstacle>();
                o.shape = UnityEngine.AI.NavMeshObstacleShape.Box;
                o.center = centre;
                o.size = Vector3.Max(size, Vector3.one * 0.1f);
                o.carving = true;
                o.carveOnlyStationary = true;
                _carves.Add(go);
            }
            ZombiesDebug.Log($"box spots cut out of the navmesh: {_places.Count}, {size.x:0.00} x {size.z:0.00} m");
        }

        /// <summary>The box to this spot at once (the host's pick), the stands at the rest.</summary>
        public void ForceSpot(int spot)
        {
            if (Box == null || spot < 0 || spot >= _places.Count || Box.Spot == spot)
                return;
            Box.PlaceAt(spot, _places[spot]);
            for (int i = 0; i < _places.Count; i++)
                ShowFake(i, i != spot);
            ZombiesPlugin.Log.LogInfo($"Zombies match: mystery box at the host's spot {spot + 1}");
        }

        // ---------- Fire Sale: a box on every spot  ----------

        private readonly List<MysteryBox> _extra = new List<MysteryBox>();

        /// <summary>Each power-up tick: extra boxes out on every other spot while a fire sale is on; once it's over,
        /// each goes as soon as nobody's using it (its spot's stand back).</summary>
        public void FireSale(bool on)
        {
            // A one-spot map has no other spot for a fire sale box: nothing to put out (without this check every
            // power-up tick of the fire sale tried again and logged "0 more box(es) out": 6,679 lines on One Room)
            if (on && _extra.Count == 0 && Box != null && _places.Count > 1)
            {
                GameObject prefab = ZombiesAssets.Box();
                if (prefab == null)
                    return;
                for (int i = 0; i < _places.Count; i++)
                {
                    if (i == Box.Spot)
                        continue;
                    MysteryBox extra = Object.Instantiate(prefab).AddComponent<MysteryBox>();
                    extra.FireSaleExtra = true;
                    extra.Match = this;
                    extra.Init(i, _places[i]);
                    ShowFake(i, false);
                    extra.ArriveHere();
                    _extra.Add(extra);
                }
                ZombiesPlugin.Log.LogInfo($"Zombies match: fire sale, {_extra.Count} more box(es) out");
                return;
            }
            if (on)
            {
                KeepFireSaleSpots();
                return;
            }
            for (int i = _extra.Count - 1; i >= 0; i--)
            {
                MysteryBox extra = _extra[i];
                if (extra != null && !extra.Idle)
                    continue;
                if (extra != null)
                {
                    int spot = extra.Spot;
                    Object.Destroy(extra.gameObject);
                    if (Box == null || Box.Spot != spot)
                        ShowFake(spot, true);
                }
                _extra.RemoveAt(i);
            }
        }

        // The main box moved during the fire sale (its teddy left once the fire sale was already on): the spot it left
        // gets a fire sale box, sped up (it had to wait), and an idle fire sale box where the main box landed goes
        // (user, 2026-11-09)
        private void KeepFireSaleSpots()
        {
            if (Box == null || _extra.Count == 0)
                return;
            GameObject prefab = null;
            for (int i = 0; i < _places.Count; i++)
            {
                MysteryBox here = _extra.FirstOrDefault(b => b != null && b.Spot == i);
                if (i == Box.Spot)
                {
                    if (here != null && here.Idle)
                    {
                        _extra.Remove(here);
                        Object.Destroy(here.gameObject);
                    }
                    continue;
                }
                if (here != null)
                    continue;
                prefab = prefab ?? ZombiesAssets.Box();
                if (prefab == null)
                    return;
                MysteryBox extra = Object.Instantiate(prefab).AddComponent<MysteryBox>();
                extra.FireSaleExtra = true;
                extra.Match = this;
                extra.Init(i, _places[i]);
                ShowFake(i, false);
                extra.ArriveHere(2.5f);
                _extra.Add(extra);
                ZombiesPlugin.Log.LogInfo($"Zombies match: fire sale box sped in at spot {i + 1} (the main box left it)");
            }
        }

        public void Clear()
        {
            foreach (MysteryBox extra in _extra)
                if (extra != null)
                    Object.Destroy(extra.gameObject);
            _extra.Clear();
            if (Box != null)
                Object.Destroy(Box.gameObject);
            foreach (BoxFake f in _fakes)
                if (f != null)
                    Object.Destroy(f.gameObject);
        }
    }
}
