#if UNITY_INCLUDE_TESTS
using System.Reflection;
using Game.Multiplayer;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.EditorTests
{
    // S10b: one turn coordinator per online match, owned by the network session — it outlives scene controllers and
    // scene loads (MatchStateInventory.ResetForNewMatch) and ends only with NetMatchContext.End.
    public sealed class CoordinatorLifetimeTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private Scene scene;

        [SetUp] public void SetUp() { NetMatchContext.End(); scene = IsolatedTestScene.Open(); }
        [TearDown] public void TearDown() { NetMatchContext.End(); IsolatedTestScene.Close(scene); }

        // EditMode runs no OnEnable/OnDisable for a plain MonoBehaviour: the scene lifecycle is invoked explicitly.
        private static GameTurnController Enabled(string name)
        {
            var go = new GameObject(name);
            go.AddComponent<Game.UI.CollectionRewardUI>();
            var turns = go.AddComponent<GameTurnController>();
            typeof(GameTurnController).GetMethod("OnEnable", InstanceMethod).Invoke(turns, null);
            return turns;
        }

        private static void Disable(GameTurnController turns) =>
            typeof(GameTurnController).GetMethod("OnDisable", InstanceMethod).Invoke(turns, null);

        private static OnlineTurnCoordinator HostCoordinator(SessionTestKit kit)
        {
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a", null, isHost: true);
            var coordinator = new OnlineTurnCoordinator(kit.Host, null);
            NetMatchContext.TurnCoordinator = coordinator;
            TurnAuthoritySlot.Set(coordinator);
            return coordinator;
        }

        [Test] public void SurvivesControllerSwap()
        {
            var fake = new RecordingTurnAuthority();
            TurnAuthoritySlot.Set(fake);
            GameTurnController a = Enabled("controller A");
            Assert.That(a.TurnAuthority, Is.SameAs(fake));
            Assert.That(fake.Attached, Is.EqualTo(new[] { a }));
            fake.Notes = 5;
            Disable(a);
            Object.DestroyImmediate(a.gameObject);
            Assert.That(fake.Detached, Does.Contain(a));
            GameTurnController b = Enabled("controller B");
            Assert.That(b.TurnAuthority, Is.SameAs(fake));
            Assert.That(fake.Attached[fake.Attached.Count - 1], Is.SameAs(b));
            Assert.That(fake.Notes, Is.EqualTo(5), "the authority's own state outlives the controller");
            Disable(b);
        }

        [Test] public void CoordinatorRebindsToTheNewController()
        {
            var kit = new SessionTestKit();
            OnlineTurnCoordinator coordinator = HostCoordinator(kit);
            GameTurnController a = Enabled("controller A");
            Assert.That(coordinator.Turns, Is.SameAs(a));
            Disable(a);
            Assert.That(coordinator.Turns, Is.Null);
            GameTurnController b = Enabled("controller B");
            Disable(a);   // a late Detach of the old controller leaves the new binding alone
            Assert.That(coordinator.Turns, Is.SameAs(b));
            Disable(b);
        }

        [Test] public void EndClearsSlotAndService()
        {
            var kit = new SessionTestKit();
            OnlineTurnCoordinator coordinator = HostCoordinator(kit);
            MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0));
            Assert.That(MatchSnapshotService.LastPublished, Is.Not.Null);
            NetMatchContext.End();
            Assert.That(TurnAuthoritySlot.Current, Is.Null);
            Assert.That(NetMatchContext.TurnCoordinator, Is.Null);
            Assert.That(coordinator.IsDisposed, Is.True);
            Assert.That(MatchSnapshotService.LastPublished, Is.Null);
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.Zero);
        }

        [Test] public void InventoryResetKeepsSession()
        {
            var kit = new SessionTestKit();
            OnlineTurnCoordinator coordinator = HostCoordinator(kit);
            MatchSnapshotEnvelope published = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0));
            MatchSnapshotService.BeginApply(published.CanonSeq);
            MatchSnapshotService.EndApply(true);
            MatchStateInventory.ResetForNewMatch();
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(published));
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(published.CanonSeq));
            Assert.That(TurnAuthoritySlot.Current, Is.SameAs(coordinator));
            Assert.That(NetMatchContext.TurnCoordinator, Is.SameAs(coordinator));
            Assert.That(MatchSnapshotService.ReserveCanonSeq(), Is.EqualTo(published.CanonSeq + 1), "the numbering goes on");
        }
    }
}
#endif
