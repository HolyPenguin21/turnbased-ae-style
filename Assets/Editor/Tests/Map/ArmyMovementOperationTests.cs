#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using Game.Ai;
using Game.Campaign;
using Game.Cards;
using Game.Core;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class ArmyMovementOperationTests
    {
        private ArmyData army;
        private readonly HexCoord origin = new HexCoord(0, 0), first = new HexCoord(1, 0), last = new HexCoord(2, 0);
        [SetUp] public void SetUp()
        {
            VisionSystem.Clear(); VisionSystem.Configure(null); ArmyRegistry.Clear(); BuildingRegistry.Clear();
            army = new ArmyData { Owner = new PlayerSetupData(), Hex = origin };
            army.Members.Add(new UnitData { Owner = army.Owner, MoveMax = 5, MoveCurrent = 5, HitPointsCurrent = 4 });
            ArmyRegistry.Register(army);
        }
        [TearDown] public void TearDown() { ArmyRegistry.Clear(); VisionSystem.Clear(); BuildingRegistry.Clear(); }
        private ArmyMovementOperation Move(Action arrival = null, Func<bool> activate = null, Func<HexCoord, HexCoord, int?> terrain = null)
            => new ArmyMovementOperation(army, new[] { origin, first, last }, terrain ?? ((_, __) => 1), activate, arrival);
        [Test] public void CancelledMoveNeverRunsArrivalOrChargesUnstartedStep()
        {
            int arrivals = 0, activations = 0, results = 0;
            var move = Move(() => arrivals++, () => { activations++; return true; });
            move.Completed += _ => results++;
            move.Cancel(); move.Cancel();
            Assert.That(move.TryEnterNextStep(out _, out _), Is.False);
            Assert.That(army.Hex, Is.EqualTo(origin)); Assert.That(army.CurrentMovement, Is.EqualTo(5));
            Assert.That(activations, Is.Zero); Assert.That(arrivals, Is.Zero); Assert.That(results, Is.EqualTo(1));
        }
        [Test] public void CancelAfterEntryKeepsIndexedHexAndPaidMovementWithoutArrival()
        {
            int arrivals = 0;
            var move = Move(() => arrivals++);
            Assert.That(move.TryEnterNextStep(out _, out _), Is.True);
            Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(ArmyRegistry.At(first), Has.Member(army));
            Assert.That(ArmyRegistry.At(origin), Has.No.Member(army));
            move.Cancel(); move.Settle();
            Assert.That(army.CurrentMovement, Is.EqualTo(4)); Assert.That(arrivals, Is.Zero);
            Assert.That(move.Result.EnteredSteps, Is.EqualTo(1)); Assert.That(move.IsBusy, Is.False);
        }
        [Test] public void DeathNeverRunsArrivalAndPublishesOneTerminalResult()
        {
            int arrivals = 0, results = 0;
            var move = Move(() => arrivals++); move.Completed += _ => results++;
            move.TryEnterNextStep(out _, out _);
            ArmyActions.RemoveMembers(army, army.Members.ToArray());
            move.Settle(); move.Cancel();
            Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Dead));
            Assert.That(arrivals, Is.Zero); Assert.That(results, Is.EqualTo(1));
        }
        [Test] public void IllegalFirstStepNeverPaysActivation()
        {
            int paid = 0;
            var move = Move(activate: () => { paid++; return true; }, terrain: (_, __) => null);
            Assert.That(move.TryEnterNextStep(out _, out _), Is.False);
            Assert.That(paid, Is.Zero); Assert.That(army.CurrentMovement, Is.EqualTo(5));
            Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Rejected));
        }
        [Test] public void MovementRevalidatesAfterAircraftReaction()
        {
            var slow = army.Members[0]; slow.IsAviation = true; slow.MoveCurrent = 1;
            var fast = new UnitData { Owner = army.Owner, IsAviation = true, MoveCurrent = 5, MoveMax = 5, HitPointsCurrent = 3 };
            TestRoster.Add(army, fast); army.IsAirArmy = true;
            var move = Move(); Assert.That(move.TryEnterNextStep(out _, out _), Is.True);
            Assert.That(move.CanContinue, Is.False);
            ArmyActions.RemoveMember(army, slow);
            Assert.That(move.CanContinue, Is.True);
            Assert.That(move.TryEnterNextStep(out _, out _), Is.True);
            Assert.That(fast.MoveCurrent, Is.EqualTo(3)); Assert.That(army.Hex, Is.EqualTo(last));
        }
        [Test] public void RouteIsCopiedAndChangedEligibilityStopsAtLastLegalHex()
        {
            var route = new List<HexCoord> { origin, first, last };
            var move = new ArmyMovementOperation(army, route, (_, __) => 1);
            route[1] = new HexCoord(8, 8);
            Assert.That(move.TryEnterNextStep(out _, out _), Is.True);
            army.IsGarrison = true;
            Assert.That(move.TryEnterNextStep(out _, out _), Is.False);
            Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(army.CurrentMovement, Is.EqualTo(4));
        }
        private static void Drain(IEnumerator iterator)
        {
            try { while (iterator.MoveNext()) if (iterator.Current is IEnumerator nested) Drain(nested); }
            finally { (iterator as IDisposable)?.Dispose(); }
        }
        [Test] public void EmptyHeadlessMoveAtOwnBarracksIsRemovedAsDeath()
        {
            var building = new BuildingData { Owner = army.Owner, Hex = first, IsBase = true };
            building.Abilities.Add(Game.Cards.UnitAbilities.Barracks); BuildingRegistry.Register(first, building);
            var move = Move(); move.TryEnterNextStep(out _, out _);
            army.ReplaceRoster(null); ArmyActions.DeleteArmyIfEmptied(army);
            Assert.That(ArmyRegistry.IsRegistered(army), Is.False);
            Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Dead));
            Assert.That(move.Result.Hex, Is.EqualTo(first));
        }
        [Test] public void SecondRunnerCannotAdvanceAnOperationAwaitingReaction()
        {
            var move = Move();
            IEnumerator Reaction(HexCoord from, HexCoord to, ArmyController.StepResolutionOutcome result) { yield return null; }
            var firstRun = move.Run(null, resolve: Reaction);
            Assert.That(firstRun.MoveNext(), Is.True);
            try
            {
                var second = move.Run(null);
                Assert.Throws<InvalidOperationException>(() => second.MoveNext());
                Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(army.CurrentMovement, Is.EqualTo(4));
                Assert.That(move.IsBusy, Is.True);
            }
            finally { ((IDisposable)firstRun).Dispose(); }
        }
        [Test] public void ExternalStepAndSettleCannotBypassUnresolvedReaction()
        {
            int arrivals = 0; var move = Move(() => arrivals++);
            IEnumerator Reaction(HexCoord from, HexCoord to, ArmyController.StepResolutionOutcome result) { yield return null; }
            var run = move.Run(null, resolve: Reaction);
            Assert.That(run.MoveNext(), Is.True);
            try
            {
                Assert.That(move.TryEnterNextStep(out _, out _), Is.False);
                move.Settle();
                Assert.That(move.Phase, Is.EqualTo(ArmyMovementPhase.Resolving));
                Assert.That(move.IsBusy, Is.True); Assert.That(arrivals, Is.Zero);
                Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(army.CurrentMovement, Is.EqualTo(4));
            }
            finally { ((IDisposable)run).Dispose(); }
        }
        [Test] public void HeadlessMovingArmyDoesNotResolveResidentRevealBeforeStepEffects()
        {
            army.Members[0].IsHidden = true;
            var move = Move(); int contacts = 0;
            Action<ArmyData> revealed = _ => contacts++;
            StealthSystem.ResidentRevealed += revealed;
            try { StealthSystem.ExitStealth(army.Members[0]); }
            finally { StealthSystem.ResidentRevealed -= revealed; move.Cancel(); }
            Assert.That(contacts, Is.Zero);
        }
        [Test] public void SaveGateIncludesPendingHeadlessMovementUntilCancelled()
        {
            var move = Move();
            Assert.That(army.Controller, Is.Null);
            Assert.That(ArmyRegistry.HasMovementInProgress, Is.True);
            move.Cancel(); Assert.That(ArmyRegistry.HasMovementInProgress, Is.False);
        }
        [Test] public void NotificationCancellationDoesNotRunStaleStepPresentation()
        {
            int starts = 0, arrivals = 0;
            var move = Move(() => arrivals++);
            Action<PlayerSetupData, HexCoord> cancel = (viewer, hex) => { if (hex.Equals(first)) move.Cancel(); };
            VisionSystem.VisibleContentChanged += cancel;
            try { Drain(move.Run(null, started: (from, to) => starts++)); }
            finally { VisionSystem.VisibleContentChanged -= cancel; }
            Assert.That(starts, Is.Zero); Assert.That(arrivals, Is.Zero);
            Assert.That(move.Result.Hex, Is.EqualTo(first));
        }
        [Test] public void UnregisterCancelsPendingHeadlessMoveWithoutArrival()
        {
            int arrivals = 0; var move = Move(() => arrivals++);
            ArmyRegistry.Unregister(army);
            Assert.That(move.IsBusy, Is.False); Assert.That(arrivals, Is.Zero);
        }
        [Test] public void CancelledReactionNeverFallsThroughToArrival()
        {
            int arrivals = 0; var move = Move(() => arrivals++);
            IEnumerator Reaction(HexCoord from, HexCoord to, ArmyController.StepResolutionOutcome outcome)
            { outcome.Cancelled = true; outcome.StopMovement = true; yield break; }
            Drain(move.Run(null, resolve: Reaction));
            Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Cancelled)); Assert.That(arrivals, Is.Zero);
        }
        [Test] public void CancelDuringReactionCannotRunArrivalAfterIteratorResumes()
        {
            int arrivals = 0, cancelled = 0;
            var move = Move(() => arrivals++);
            IEnumerator Reaction(HexCoord from, HexCoord to, ArmyController.StepResolutionOutcome outcome)
            {
                outcome.CancelResolution = () => cancelled++;
                move.Cancel();
                yield return null;
            }
            Drain(move.Run(null, resolve: Reaction));
            Assert.That(arrivals, Is.Zero); Assert.That(cancelled, Is.EqualTo(1));
            Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(army.CurrentMovement, Is.EqualTo(4));
        }
        [TestCase(true)]
        [TestCase(false)]
        public void MatchEndCancelsMoveAtTheCommittedHex(bool duringAnimation)
        {
            var finalResult = typeof(GameSession).GetProperty(nameof(GameSession.FinalResult));
            var previousResult = GameSession.FinalResult;
            finalResult.SetValue(null, null);
            try
            {
                IEnumerator FinishMatch()
                {
                    GameSession.CompleteMatch(new CompletedMatchResult(GameSession.MatchId, Faction.None, Faction.None, true));
                    yield break;
                }

                int arrivals = 0, entries = 0;
                var move = Move(() => arrivals++);
                Action<HexCoord, HexCoord> entered = (_, __) => entries++;
                Drain(duringAnimation
                    ? move.Run(_ => FinishMatch(), entered: entered)
                    : move.Run(null, entered: entered, resolve: (_, __, ___) => FinishMatch()));

                Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Cancelled));
                Assert.That(army.Hex, Is.EqualTo(first));
                Assert.That(army.CurrentMovement, Is.EqualTo(4));
                Assert.That(entries, Is.EqualTo(duringAnimation ? 0 : 1));
                Assert.That(arrivals, Is.Zero);
            }
            finally
            {
                finalResult.SetValue(null, previousResult);
            }
        }

        [Test] public void DisposedMoveDoesNotRunArrivalOrChargeAnotherStep()
        {
            int arrivals = 0;
            var move = Move(() => arrivals++);
            IEnumerator Animation(HexCoord hex) { yield return null; }
            var run = move.Run(Animation);
            Assert.That(run.MoveNext(), Is.True);
            ((IDisposable)run).Dispose();
            Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Cancelled));
            Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(army.CurrentMovement, Is.EqualTo(4));
            Assert.That(arrivals, Is.Zero);
        }
        [Test] public void TransportLossAfterReactionRevalidatesPassengerMovement()
        {
            var passenger = army.Members[0]; passenger.MoveMax = 1; passenger.MoveCurrent = 1;
            var transport = new UnitData { Owner = army.Owner, MoveMax = 5, MoveCurrent = 5, HitPointsCurrent = 3 };
            transport.Abilities.Add(Game.Cards.UnitAbilities.Transport);
            TestRoster.Add(army, transport); army.RefreshTransport();
            var move = Move();
            Assert.That(move.TryEnterNextStep(out _, out _), Is.True);
            ArmyActions.RemoveMember(army, transport);
            Assert.That(move.CanContinue, Is.False);
            Assert.That(move.TryEnterNextStep(out _, out _), Is.False);
            Assert.That(army.Hex, Is.EqualTo(first)); Assert.That(passenger.MoveCurrent, Is.Zero);
        }
        [Test] public void PendingOperationIsBusyAndCancellationCannotReenterArrival()
        {
            var move = Move();
            Assert.That(army.IsMovementBusy, Is.True);
            Assert.That(move.Phase, Is.EqualTo(ArmyMovementPhase.Pending));
            move.Cancel(); Assert.That(army.IsMovementBusy, Is.False);
        }
        [Test] public void FirstStepRecordsVisibilityBeforeIndexedRelocation()
        {
            var move = Move();
            Assert.That(VisionSystem.IsVisible(army.Owner, first), Is.False);
            move.TryEnterNextStep(out _, out _);
            Assert.That(VisionSystem.IsVisible(army.Owner, first), Is.True);
            Assert.That(move.LastStepWasVisible, Is.False);
        }
        [Test] public void ArrivalRemainsBusyUntilEffectsFinish()
        {
            ArmyMovementOperation move = null;
            move = Move(() => Assert.That(army.IsMovementBusy, Is.True));
            move.TryEnterNextStep(out _, out _); move.TryEnterNextStep(out _, out _); move.Settle();
            Assert.That(move.IsBusy, Is.False);
        }
        private static void WithMap(Action<HexMap> body)
        {
            var host = new UnityEngine.GameObject("ArmyMovementOperationTests");
            try
            {
                var map = host.AddComponent<HexMap>();
                var plain = new Game.Terrain.TerrainTypeEntry { terrainName = "Plain" };
                map.SetData(3, 1, HexGridMath.HexesInRange(new HexCoord(0, 0), 3).ToDictionary(h => h, h => plain));
                body(map);
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }
        [Test] public void FacilityArrivalNotifiesAfterMovementEnds()
        {
            army.MarkActivated();
            var facility = new BuildingData { Owner = new PlayerSetupData(), Hex = first };
            BuildingRegistry.Register(first, facility);
            int calls = 0; int observedMovement = -1; bool busyDuringDestruction = false;
            Action<BuildingData> destroyed = building =>
            {
                if (building != facility) return;
                calls++; observedMovement = army.CurrentMovement;
                busyDuringDestruction = ArmyRegistry.HasMovementInProgress;
            };
            BuildingRegistry.BuildingDestroyed += destroyed;
            try
            {
                WithMap(map =>
                {
                    var move = ArmyMovementOperation.ForOrder(army, map, new[] { origin, first, last }, null, last, null);
                    Drain(move.Run(null));
                    Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Interrupted));
                    Assert.That(move.Result.Hex, Is.EqualTo(first));
                });
            }
            finally { BuildingRegistry.BuildingDestroyed -= destroyed; }
            Assert.That(calls, Is.EqualTo(1)); Assert.That(observedMovement, Is.Zero);
            Assert.That(busyDuringDestruction, Is.True); Assert.That(ArmyRegistry.HasMovementInProgress, Is.False);
            Assert.That(BuildingRegistry.FindAt(first), Is.Null);
            Assert.That(ArmyRegistry.At(first), Has.Member(army));
            Assert.That(ArmyRegistry.At(origin), Has.No.Member(army));
        }
        [Test] public void RetreatOntoFacilityNotifiesAfterRelocationAndMovementEnd()
        {
            var facility = new BuildingData { Owner = new PlayerSetupData(), Hex = first };
            BuildingRegistry.Register(first, facility);
            int calls = 0; bool final = false;
            Action<BuildingData> destroyed = building =>
            {
                if (building != facility) return;
                calls++; final = army.Hex.Equals(first) && army.CurrentMovement == 0
                    && ArmyRegistry.At(first).Contains(army) && !ArmyRegistry.At(origin).Contains(army)
                    && BuildingRegistry.FindAt(first) == null;
            };
            BuildingRegistry.BuildingDestroyed += destroyed;
            try
            {
                WithMap(map =>
                {
                    var plain = new Game.Terrain.TerrainTypeEntry { terrainName = "Plain" };
                    map.SetData(1, 1, new Dictionary<HexCoord, Game.Terrain.TerrainTypeEntry>
                        { [origin] = plain, [first] = plain });
                    var result = Game.Combat.BattleEngine.PerformRetreat(null, army, null, map, null);
                    Assert.That(result.Relocated, Is.True); Assert.That(result.Destroyed, Is.False);
                    Assert.That(result.Destination, Is.EqualTo(first));
                });
            }
            finally { BuildingRegistry.BuildingDestroyed -= destroyed; }
            Assert.That(calls, Is.EqualTo(1)); Assert.That(final, Is.True);
        }
        [Test] public void ActivatedArmyOrderDoesNotCoverMembersThatJoinedAfterActivation()
        {
            army.MarkActivated();
            var joined = new UnitData { Owner = army.Owner, MoveMax = 5, MoveCurrent = 5, HitPointsCurrent = 4, ActivationApCost = 2 };
            TestRoster.Add(army, joined);
            WithMap(map =>
            {
                var move = ArmyMovementOperation.ForOrder(army, map, new[] { origin, first, last }, null, last, null);
                Drain(move.Run(null));
                Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Arrived));
                Assert.That(army.RequiresActivationCharge(joined), Is.True);
            });
        }
        [Test] public void NewlyRevealedEnemyStopsFullyHiddenMover()
        {
            army.Members[0].IsHidden = true; army.MarkActivated();
            var enemy = new ArmyData { Owner = new PlayerSetupData(), Hex = first };
            enemy.Members.Add(new UnitData { Owner = enemy.Owner, MoveMax = 3, MoveCurrent = 3, HitPointsCurrent = 3, Attack = 1 });
            ArmyRegistry.Register(enemy);
            WithMap(map =>
            {
                var move = ArmyMovementOperation.ForOrder(army, map, new[] { origin, first, last }, null, last, null);
                Drain(move.Run(null));
                Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Interrupted));
                Assert.That(army.Hex, Is.EqualTo(first));
            });
        }
        [TestCase(false), TestCase(true), Category("UnityScene")]
        public void TransitExploresUnguardedEventAndStopsBeforeDestination(bool hidden)
        {
            army.Members[0].IsHidden = hidden;
            army.MarkActivated();
            var host = new UnityEngine.GameObject("AI event visit");
            host.SetActive(false);
            try
            {
                var selector = host.AddComponent<HexSelectionController>();
                var root = host.AddComponent<PlayerRoot>();
                PlayerRootRegistry.Register(army.Owner, root);
                AiMapMemory.EnsureSubscribed();
                var reward = new RewardEntry
                {
                    type = RewardType.Resources,
                    resources = new ResourceYields { energy = 3 },
                };
                var tactic = new CardDefinition
                {
                    displayName = "Event tactic", cardType = CardType.Tactic,
                    tacticEffect = TacticEffect.AddSuccess, tacticAmount = 1,
                };
                HexEventRegistry.Set(first, new EventDefinition { name = "Cache" }, "Unresolved guard name",
                    null, null, new List<(RewardEntry, CardDefinition)>
                    {
                        (new RewardEntry { type = RewardType.Card }, tactic),
                    }, new List<RewardEntry> { reward });

                WithMap(map =>
                {
                    var move = ArmyMovementOperation.ForOrder(army, map, new[] { origin, first, last },
                        root, last, selector, allowAiEventExplore: false);
                    Drain(move.Run(null));
                    Assert.That(move.Result.Kind, Is.EqualTo(ArmyMovementEnd.Interrupted));
                });

                Assert.That(army.Hex, Is.EqualTo(first));
                Assert.That(army.Members[0].IsHidden, Is.False);
                Assert.That(army.CurrentMovement, Is.Zero);
                Assert.That(HexEventRegistry.FindAt(first).Consumed, Is.True);
                Assert.That(HexEventRegistry.FindAt(first).Skipped, Is.False);
                Assert.That(AiMapMemory.KnownEventStateAt(army.Owner, first),
                    Is.EqualTo(AiMapMemory.KnownEventState.Completed));
                var savedEvents = HexEventRegistry.CaptureEntries((_, entry) => entry);
                HexEventRegistry.RestoreEntries(savedEvents, (_, entry) => entry);
                selector.GrantEventReward(first, army); // repeat payout request after restoring the event
                Assert.That(root.GetResource(ResourceType.Energy), Is.EqualTo(3));
                Assert.That(army.Owner.Tactics.Cards.Single().Definition, Is.SameAs(tactic));
            }
            finally
            {
                HexEventRegistry.Clear();
                PlayerRootRegistry.Clear();
                AiMapMemory.Clear();
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test, Category("UnityScene")]
        public void UnguardedEventWaitsForHostileContact()
        {
            army.MarkActivated();
            var enemy = new ArmyData { Owner = new PlayerSetupData(), Hex = first };
            enemy.Members.Add(new UnitData { Owner = enemy.Owner, HitPointsCurrent = 3, HitPointsMax = 3 });
            ArmyRegistry.Register(enemy);
            var host = new UnityEngine.GameObject("AI event contact");
            host.SetActive(false);
            try
            {
                var selector = host.AddComponent<HexSelectionController>();
                HexEventRegistry.Set(first, new EventDefinition { name = "Cache" }, null, null, null, null);
                ArmyMovementArrival arrival = null;
                WithMap(map =>
                {
                    var move = ArmyMovementOperation.ForOrder(army, map, new[] { origin, first, last },
                        null, last, selector, arrivalPresentation: value => arrival = value, allowAiEventExplore: false);
                    Drain(move.Run(null));
                });

                Assert.That(arrival.Contact, Is.EqualTo(BattleStartResult.Started));
                Assert.That(arrival.HexEvent, Is.False);
                Assert.That(HexEventRegistry.FindAt(first).Consumed, Is.False);
                ArmyRegistry.Unregister(enemy);
                selector.TriggerHexEventIfClear(first, army);
                Assert.That(HexEventRegistry.FindAt(first).Consumed, Is.True);
            }
            finally
            {
                HexEventRegistry.Clear();
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test] public void ArrivalAndCompletionAreOneShotAndReleaseBusyBeforeNotification()
        {
            int arrivals = 0, results = 0;
            var move = Move(() => arrivals++);
            move.Completed += _ => { results++; Assert.That(army.Movement.IsBusy, Is.False); };
            move.TryEnterNextStep(out _, out _); move.TryEnterNextStep(out _, out _);
            move.Settle(); move.Settle(); move.Cancel();
            Assert.That(arrivals, Is.EqualTo(1)); Assert.That(results, Is.EqualTo(1));
            Assert.That(move.Result.Hex, Is.EqualTo(last));
        }
    }
}
#endif
