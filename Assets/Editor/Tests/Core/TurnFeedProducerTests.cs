#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.HexGrid;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Units;
using NUnit.Framework;
using static Game.EditorTests.TurnTestKit;

namespace Game.EditorTests
{
    // S14a: the feed producer on the machine playing the turn — per remote viewer, only what that viewer's fog shows,
    // batched every IntervalMs and flushed at the turn's end. A world of registries without a scene (vision radius 0:
    // a player sees exactly the hexes its armies stand on); the appearance is a stand-in, the clock is the test's.
    public sealed class TurnFeedProducerTests
    {
        private PlayerSetupData me, viewer, blind, enemy;
        private List<PlayerSetupData> players;
        private readonly List<FeedBatch> sent = new List<FeedBatch>();
        private readonly List<string> lines = new List<string>();
        private PlayerSetupData current;
        private long now;
        private TurnFeedProducer producer;

        [SetUp] public void SetUp()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); VisionSystem.Configure(null); StealthSystem.Clear();
            me = Player("me", PlayerControl.LocalHuman);
            viewer = Player("v", PlayerControl.RemoteHuman);
            blind = Player("w", PlayerControl.RemoteHuman);   // a remote human without a single army: only fog
            enemy = Player("e", PlayerControl.Ai);
            players = new List<PlayerSetupData> { me, viewer, blind, enemy };
            current = enemy;
            now = 1000;
            sent.Clear(); lines.Clear();
            producer = new TurnFeedProducer(sent.Add, () => 17, () => current, () => players,
                army => new[] { (byte)army.Id }, () => now, lines.Add);
        }

        [TearDown] public void TearDown()
        {
            producer.Stop();
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); StealthSystem.Clear();
        }

        private static ArmyData Army(PlayerSetupData owner, int q, params bool[] hiddenMembers)
        {
            var army = new ArmyData { Owner = owner, Hex = new HexCoord(q, 0) };
            if (hiddenMembers.Length == 0) hiddenMembers = new[] { false };
            foreach (bool hidden in hiddenMembers)
                army.Members.Add(new UnitData { Owner = owner, HitPointsCurrent = 3, MoveCurrent = 5, MoveMax = 5, IsHidden = hidden });
            ArmyRegistry.Register(army);
            return army;
        }

        private static void Move(ArmyData army, int q) => ArmyRegistry.MoveArmy(army, new HexCoord(q, 0));

        private List<FeedEventDto> EventsFor(PlayerSetupData who) =>
            sent.Where(b => b.ViewerPlayerId == who.PlayerId).SelectMany(b => b.Events).ToList();

        private void Flush()
        {
            now += TurnFeedProducer.IntervalMs;
            producer.Tick(now);
        }

        [Test] public void FogOnlyViewerGetsNothing()
        {
            Army(viewer, 0);
            ArmyData mover = Army(enemy, 5);
            producer.Start();

            Move(mover, 6);
            Move(mover, 1);
            Move(mover, 0);
            Flush();

            Assert.That(sent.Where(b => b.ViewerPlayerId == "w"), Is.Empty, "no batch at all for a viewer who sees only fog");
            List<FeedEventDto> seenByViewer = EventsFor(viewer);
            Assert.That(seenByViewer.Count, Is.EqualTo(1), "the steps in the fog are not sent");
            Assert.That(seenByViewer[0].Kind, Is.EqualTo(FeedEventKind.ArmyAppeared));
            Assert.That(seenByViewer[0].Hexes, Is.EqualTo(new[] { new HexDto(0, 0) }));
            Assert.That(seenByViewer[0].Appearance, Is.EqualTo(new[] { (byte)mover.Id }));
            Assert.That(sent.All(b => b.CanonSeq == 17), Is.True);
            Assert.That(lines, Is.EqualTo(new[] { "[MP] feed → v: 1 events" }));
        }

        [Test] public void StepsInViewMergeIntoOnePathAndLeavingShowsOnlyTheEndpoint()
        {
            Army(viewer, 0); Army(viewer, 1); Army(viewer, 2);
            ArmyData mover = Army(enemy, 0);
            producer.Start();

            Move(mover, 1);
            Move(mover, 2);
            Move(mover, 3);
            Move(mover, 4);
            Flush();

            List<FeedEventDto> events = EventsFor(viewer);
            Assert.That(events.Select(e => e.Kind), Is.EqualTo(new[] { FeedEventKind.ArmyPath, FeedEventKind.ArmyGone }));
            Assert.That(events[0].Hexes, Is.EqualTo(new[] { new HexDto(1, 0), new HexDto(2, 0) }));
            Assert.That(events[0].Appearance, Is.Null);
            Assert.That(events[1].Hexes, Is.EqualTo(new[] { new HexDto(3, 0) }), "where it stepped out of sight; the next step is unseen");
            Assert.That(events[1].Subkind, Is.EqualTo((byte)ArmyGoneReason.LeftView));
        }

        [Test] public void FullyHiddenMoverIsNeverFed()
        {
            Army(viewer, 0); Army(viewer, 1);
            ArmyData mover = Army(enemy, 0, true, true);
            producer.Start();

            Move(mover, 1);
            Flush();

            Assert.That(sent, Is.Empty);
        }

        [Test] public void RemovalIsFedOnlyToWhoSawTheArmy()
        {
            Army(viewer, 0);
            ArmyData seenArmy = Army(enemy, 0);
            ArmyData unseen = Army(enemy, 4);
            producer.Start();

            ArmyRegistry.Unregister(seenArmy);
            ArmyRegistry.Unregister(unseen);
            Flush();

            List<FeedEventDto> events = EventsFor(viewer);
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(FeedEventKind.ArmyGone));
            Assert.That(events[0].ArmyId, Is.EqualTo(seenArmy.Id));
            Assert.That(events[0].Subkind, Is.EqualTo((byte)ArmyGoneReason.Destroyed));
        }

        [Test] public void BatchesWaitForTheIntervalAndTheTurnEndFlushesTheRest()
        {
            Army(viewer, 0); Army(viewer, 1);
            ArmyData mover = Army(enemy, 0);
            producer.Start();

            Move(mover, 1);
            producer.Tick(now + TurnFeedProducer.IntervalMs - 1);
            Assert.That(sent, Is.Empty, "not before the interval");
            Flush();
            Assert.That(sent.Count, Is.EqualTo(1));

            Move(mover, 0);
            producer.Stop();
            Assert.That(sent.Count, Is.EqualTo(2), "the turn's end sends what is left");

            Move(mover, 1);
            producer.Tick(now + 10 * TurnFeedProducer.IntervalMs);
            Assert.That(sent.Count, Is.EqualTo(2), "nothing is collected after the turn");
        }

        [Test] public void ThePlayerOfTheTurnAndLocalOrAiPlayersAreNotViewers()
        {
            Army(viewer, 0); Army(me, 0); Army(enemy, 1);
            ArmyData mover = Army(enemy, 0);
            current = viewer;   // the remote human's own turn (as a client sees the host): not fed to itself
            producer.Start();

            Move(mover, 1);
            Flush();

            Assert.That(sent, Is.Empty);
        }

        [Test] public void AiActivityGoesToEveryViewerWithoutAPlace()
        {
            producer.Start();

            Game.Ai.AiActivityFeed.Report(Game.Ai.AiActivity.AirOperations);
            Flush();

            Assert.That(sent.Select(b => b.ViewerPlayerId), Is.EquivalentTo(new[] { "v", "w" }));
            FeedEventDto e = EventsFor(blind).Single();
            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.TurnActivity));
            Assert.That(e.PlayerId, Is.EqualTo("e"));
            Assert.That(e.Subkind, Is.EqualTo((byte)Game.Ai.AiActivity.AirOperations));
            Assert.That(e.Text, Is.EqualTo("Air operations..."));
            Assert.That(e.Hexes, Is.Null);
        }
    }
}
#endif
