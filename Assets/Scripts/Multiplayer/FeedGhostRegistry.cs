using System.Collections.Generic;
using Game.Map;

namespace Game.Multiplayer
{
    // The turn feed's ghosts at the viewer (S14b): one stand-in marker per remote army the viewer watches move, by army id.
    // Only the bookkeeping — creating, moving and destroying the markers is TurnFeedPresenter's.
    public sealed class FeedGhostRegistry
    {
        private readonly Dictionary<int, MapObjectVisual> ghosts = new Dictionary<int, MapObjectVisual>();

        public bool TryGet(int armyId, out MapObjectVisual ghost) => ghosts.TryGetValue(armyId, out ghost);

        // A second ghost for the same army replaces the first (the caller destroys the old marker).
        public void Add(int armyId, MapObjectVisual ghost) => ghosts[armyId] = ghost;

        public void Remove(int armyId) => ghosts.Remove(armyId);

        public IEnumerable<int> Ids => ghosts.Keys;

        public int Count => ghosts.Count;

        public void Clear() => ghosts.Clear();
    }
}
