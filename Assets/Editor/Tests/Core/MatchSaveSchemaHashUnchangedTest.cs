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
        // Original v2 structure (before map growth), pinned on master ed72e9a7: old offline save files carry it.
        private const string PinnedLegacyV2Hash = "e390a805f309dda6f8d40d81dc1d32b244b429582294c605298264ec41c3c484";

        [Test]
        public void HashIsThePinnedOne()
        {
            Assert.That(MatchSaveSchema.Hash, Is.EqualTo(PinnedHash));
        }

        [Test]
        public void LegacyV2HashIsThePinnedOne()
        {
            Assert.That(MatchSaveSchema.LegacyV2Hash, Is.EqualTo(PinnedLegacyV2Hash));
        }
    }
}
#endif
