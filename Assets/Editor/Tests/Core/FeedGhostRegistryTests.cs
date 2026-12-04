#if UNITY_INCLUDE_TESTS
using System.Linq;
using Game.Map;
using Game.Multiplayer;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S14b: the viewer's ghosts by army id (only the bookkeeping; the markers are the presenter's).
    public sealed class FeedGhostRegistryTests
    {
        [Test] public void AddRemove()
        {
            var registry = new FeedGhostRegistry();
            Assert.That(registry.TryGet(7, out _), Is.False);

            registry.Add(7, null);
            registry.Add(9, null);
            Assert.That(registry.TryGet(7, out MapObjectVisual ghost), Is.True);
            Assert.That(ghost, Is.Null);
            Assert.That(registry.Ids.OrderBy(id => id), Is.EqualTo(new[] { 7, 9 }));

            registry.Add(7, null);
            Assert.That(registry.Count, Is.EqualTo(2), "a second ghost of the same army replaces the first");

            registry.Remove(7);
            Assert.That(registry.TryGet(7, out _), Is.False);
            Assert.That(registry.Ids, Is.EqualTo(new[] { 9 }));

            registry.Remove(7);
            registry.Clear();
            Assert.That(registry.Ids, Is.Empty);
        }
    }
}
#endif
