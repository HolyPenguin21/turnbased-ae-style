#if UNITY_INCLUDE_TESTS
using System;
using Game.Map;
using Game.Saves;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10a: a snapshot is saved with the current player's perspective (the save validation demands it) while this
    // machine's viewer stays its own local player. Native fixture: MatchSaveTestWorld.
    public sealed class SnapshotPerspectiveTests : MatchSaveTestWorld
    {
        [Test]
        public void ForeignPerspectivePasses()
        {
            CaptureFile();
            var host = AddLocalViewerForRemoteTurn();
            byte[] bytes = MatchSaveCodec.Capture(config, outgoingMap, outgoingTurns, outgoingSelection, perspective: outgoingHuman);
            var source = MatchSaveCodec.Decode(bytes, config);
            Assert.That(source.Turn.CurrentPlayerId, Is.EqualTo("human"));
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(host), "Capturing a snapshot never moves the local viewer.");
        }

        [Test]
        public void OwnPerspectiveFails()
        {
            CaptureFile();
            var host = AddLocalViewerForRemoteTurn();
            var error = Assert.Throws<NotSupportedException>(() =>
                MatchSaveCodec.Capture(config, outgoingMap, outgoingTurns, outgoingSelection));
            Assert.That(error.Message, Does.Contain("perspective").And.Contain("mismatched"));
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(host));
        }
    }
}
#endif
