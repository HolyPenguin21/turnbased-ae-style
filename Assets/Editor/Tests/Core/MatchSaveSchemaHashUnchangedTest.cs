#if UNITY_INCLUDE_TESTS
using Game.Saves;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10a stop condition: online snapshots reuse the save format as it is. The value was pinned on master 6f8dd708
    // before the snapshot work; a different hash means the shape of the saved data changed (MatchSaveData,
    // GameTurnState, MatchPresentationData...), which no multiplayer stage may do.
    public sealed class MatchSaveSchemaHashUnchangedTest
    {
        private const string PinnedHash = "ee1eacc11db966fb0fd8f2abd73941b63b0fa24170daf2d0d69063a10565c0bb";

        [Test]
        public void HashIsThePinnedOne()
        {
            Assert.That(MatchSaveSchema.Hash, Is.EqualTo(PinnedHash));
        }
    }
}
#endif
