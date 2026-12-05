#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Combat;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S16: a ground battle is a stream of BattleInput; the stream executed on an engine built from
    // the same BattleState (same RuntimeIds, same seed) replays to the same digest after every step.
    public sealed class BattleInputReplayTests
    {
        // Compositions: plain units; heroes on both sides against a garrison that never retreats
        // (Luck duels, capture/kill at the end); a blast carrier, launched on its first turn,
        // against a defender that retreats from round 2.
        public enum Composition { Plain, Heroes, BlastAndRetreat }

        // Two AI armies, attacker "a" and defender "b", placed by BattleGrid.FromArmies (as BattleCommandOwnershipTests.Create
        // builds its units). ids: replay the units of a recorded fixture under the same RuntimeIds
        // (created: the RuntimeIds in the order the units are made).
        internal static BattleEngine Build(int seed, Composition composition, IReadOnlyList<int> ids, out List<int> created)
        {
            int next = 0;
            var made = new List<int>();
            UnitData Unit(PlayerSetupData owner, int attack, int defense, int range, int initiative, int hp)
            {
                UnitData unit = ids == null ? new UnitData() : UnitData.CreateDetached(ids[next]);
                next++;
                made.Add(unit.RuntimeId);
                unit.Owner = owner; unit.Attack = attack; unit.Defense = defense; unit.Range = range;
                unit.Initiative = initiative; unit.HitPointsCurrent = unit.HitPointsMax = hp;
                unit.Name = $"u{next}";
                return unit;
            }
            var own = new PlayerSetupData { PlayerId = "a" };
            var enemy = new PlayerSetupData { PlayerId = "b" };
            var attacker = new ArmyData { Owner = own };
            var defender = new ArmyData { Owner = enemy };
            attacker.Members.Add(Unit(own, 3, 1, 1, 6, 6));
            attacker.Members.Add(Unit(own, 2, 2, 3, 4, 5));
            attacker.Members.Add(Unit(own, 2, 1, 2, 3, 4));
            defender.Members.Add(Unit(enemy, 3, 1, 1, 5, 6));
            defender.Members.Add(Unit(enemy, 2, 2, 3, 2, 5));
            if (composition == Composition.Heroes)
            {
                defender.IsGarrison = true;
                attacker.Members.Add(Unit(own, 4, 2, 2, 7, 8));
            }
            if (composition == Composition.Heroes)
                foreach (ArmyData army in new[] { attacker, defender })
                {
                    UnitData hero = Unit(army.Owner, 1, 1, 1, 1, 30);
                    hero.IsHero = true; hero.LuckMax = hero.LuckCurrent = 3;
                    army.Members.Add(hero);
                }
            if (composition == Composition.BlastAndRetreat)
            {
                UnitData launcher = Unit(own, 2, 1, 5, 9, 4);
                launcher.Abilities.UnionWith(new[] { UnitAbilities.SingleUse, UnitAbilities.Explosion3 });
                attacker.Members.Add(launcher);
                defender.Members.Add(Unit(enemy, 2, 1, 2, 1, 4));
            }
            created = made;
            var state = new BattleState(default, attacker, defender, BattleGrid.FromArmies(attacker, defender), seed);
            return new BattleEngine(state, AbilityMagnitudes.Default, new Random(seed));
        }

        // BlastAndRetreat: the launcher blasts on its first turn and the defender calls a retreat at
        // the first round start that allows one; the AI does the rest.
        private sealed class ScriptedSource : IBattleInputSource
        {
            private readonly BattleEngine _engine;
            private readonly IBattleInputSource _ai;
            public ScriptedSource(BattleEngine engine, IBattleInputSource ai) { _engine = engine; _ai = ai; }
            public bool Owns(ArmyData side) => true;
            public IEnumerator NextInput(ArmyData side, Action<BattleInput> got, Func<bool> cancelled)
            {
                BattleState state = _engine.State;
                if (_engine.Phase == BattleCommandPhase.RoundReady && side == state.Defender && state.Round >= 2 && state.RetreatingArmy == null)
                {
                    got(new BattleInput(BattleInputKind.Retreat) { DefenderSide = true });
                    return Empty();
                }
                UnitData actor = _engine.CurrentActor;
                if (actor != null && state.OwningArmy(actor) == side && actor.HasAbility(UnitAbilities.Explosion3))
                    foreach (UnitData foe in state.OpposingArmy(side).Members)
                        if (_engine.CanGroundAttack(actor, foe))
                        {
                            got(new BattleInput(BattleInputKind.Attack) { ActorUnitId = actor.RuntimeId, TargetUnitId = foe.RuntimeId });
                            return Empty();
                        }
                return _ai.NextInput(side, got, cancelled);
            }
            private static IEnumerator Empty() { yield break; }
        }

        private static void Drive(IEnumerator run)
        {
            for (int frames = 0; run.MoveNext(); frames++)
                Assert.That(frames, Is.LessThan(100000), "the battle never ended");
        }

        private static List<(BattleInput input, ulong digest)> Record(BattleEngine engine, Composition composition)
        {
            var log = new List<(BattleInput, ulong)>();
            // Through the wire format: what is replayed is what would be sent.
            engine.InputExecuted += (input, result) => log.Add((BattleInput.Deserialize(input.Serialize()), engine.Digest()));
            var ai = new BattleAiInputSource(engine, null);
            IBattleInputSource source = composition == Composition.BlastAndRetreat ? new ScriptedSource(engine, ai) : ai;
            var driver = new BattleFlowDriver(engine, _ => source);
            Drive(driver.Run(null));
            return log;
        }

        [Test]
        public void AiVsAiReplays([Values] Composition composition)
        {
            var kinds = new HashSet<BattleInputKind>();
            var challengeKinds = new HashSet<ChallengeInputKind>();
            for (int seed = 1; seed <= 10; seed++)
            {
                BattleEngine recorded = Build(seed, composition, null, out List<int> ids);
                var log = Record(recorded, composition);
                Assert.That(recorded.Phase, Is.EqualTo(BattleCommandPhase.Completed).Or.EqualTo(BattleCommandPhase.RetreatReady),
                    $"seed {seed}: the battle ran to its end");
                BattleEngine replay = Build(seed, composition, ids, out _);
                Assert.That(replay.Digest(), Is.EqualTo(Build(seed, composition, ids, out _).Digest()));
                for (int i = 0; i < log.Count; i++)
                {
                    var (input, digest) = log[i];
                    kinds.Add(input.Kind);
                    if (input.Kind == BattleInputKind.Challenge) challengeKinds.Add(input.Challenge.Kind);
                    BattleInputResult result = replay.Execute(input);
                    Assert.That(result.Accepted, Is.True, $"seed {seed} step {i} {input}: {result.Reason}");
                    Assert.That(replay.Digest(), Is.EqualTo(digest), $"seed {seed} step {i} {input}");
                }
                Assert.That(replay.Digest(), Is.EqualTo(recorded.Digest()), $"seed {seed}: final state");
                Assert.That(replay.Phase, Is.EqualTo(recorded.Phase), $"seed {seed}");
            }
            void Saw(params BattleInputKind[] expected)
            {
                foreach (BattleInputKind kind in expected)
                    Assert.That(kinds, Does.Contain(kind), $"{composition}: no {kind} in any seed");
            }
            Saw(BattleInputKind.ArrangeAi, BattleInputKind.Attack, BattleInputKind.ApplyAttack, BattleInputKind.Challenge);
            switch (composition)
            {
                case Composition.Heroes:
                    Assert.That(challengeKinds, Does.Contain(ChallengeInputKind.SpendLuck), "the heroes duel with Luck");
                    Saw(BattleInputKind.CaptureKill, BattleInputKind.ApplyCaptureKill, BattleInputKind.CompleteBattle);
                    break;
                case Composition.BlastAndRetreat:
                    Saw(BattleInputKind.ExplosionBegin, BattleInputKind.ExplosionResolve, BattleInputKind.ExplosionComplete,
                        BattleInputKind.Retreat, BattleInputKind.CompleteRetreat);
                    break;
            }
        }

        [Test]
        public void RejectedInputChangesNothingAndIsNotPublished()
        {
            BattleEngine engine = Build(3, Composition.Plain, null, out _);
            int published = 0;
            engine.InputExecuted += (_, __) => published++;
            ulong before = engine.Digest();
            UnitData unit = engine.State.Attacker.Members[0];
            UnitData foe = engine.State.Defender.Members[0];
            var refused = new[]
            {
                new BattleInput(BattleInputKind.Attack) { ActorUnitId = unit.RuntimeId, TargetUnitId = foe.RuntimeId },
                new BattleInput(BattleInputKind.Pass) { ActorUnitId = unit.RuntimeId },
                new BattleInput(BattleInputKind.AdvanceTurn),
                new BattleInput(BattleInputKind.ApplyAttack),
                new BattleInput(BattleInputKind.Challenge) { Challenge = new ChallengeInput(ChallengeInputKind.Roll, false) },
                new BattleInput(BattleInputKind.CompleteRetreat),
                new BattleInput(BattleInputKind.CaptureKill),
                new BattleInput(BattleInputKind.CompleteBattle),
                new BattleInput(BattleInputKind.SwapDeployment) { ActorUnitId = foe.RuntimeId, Row = BattleGrid.AttackerFrontRow },
                new BattleInput(BattleInputKind.ArrangeAi) { Arrangement = new[] { (unit.RuntimeId, BattleGrid.NeutralRow, 0) } },
                new BattleInput(BattleInputKind.MoveUnit) { ActorUnitId = 999999 },
                null,
            };
            foreach (BattleInput input in refused)
                Assert.That(engine.Execute(input).Accepted, Is.False, $"{input}");
            Assert.That(published, Is.Zero);
            Assert.That(engine.Digest(), Is.EqualTo(before));
            Assert.That(engine.Phase, Is.EqualTo(BattleCommandPhase.Deployment));

            Assert.That(engine.Execute(new BattleInput(BattleInputKind.ConfirmArrangement)).Accepted, Is.True);
            Assert.That(engine.Execute(new BattleInput(BattleInputKind.ConfirmArrangement)).Accepted, Is.False, "confirmed once");
            Assert.That(published, Is.EqualTo(1));
        }

        [Test]
        public void SerializationRoundTrips()
        {
            var inputs = new[]
            {
                new BattleInput(BattleInputKind.ArrangeAi) { DefenderSide = true, Arrangement = new[] { (7, 1, 2), (8, 0, 4) } },
                new BattleInput(BattleInputKind.Attack) { ActorUnitId = 11, TargetUnitId = -3, Flag = true },
                new BattleInput(BattleInputKind.Challenge) { Challenge = new ChallengeInput(ChallengeInputKind.PlayTactic, true, 1234567890123L) },
                new BattleInput(BattleInputKind.SwapDeployment) { ActorUnitId = 5, OtherUnitId = 6, Row = 3, Col = 4, Index = 9 },
                new BattleInput(BattleInputKind.ArrangeAi) { Arrangement = Array.Empty<(int, int, int)>() },
                new BattleInput(BattleInputKind.CompleteBattle),
            };
            foreach (BattleInput input in inputs)
            {
                byte[] bytes = input.Serialize();
                BattleInput copy = BattleInput.Deserialize(bytes);
                Assert.That(copy.Serialize(), Is.EqualTo(bytes), $"{input}");
                Assert.That((copy.Kind, copy.DefenderSide, copy.ActorUnitId, copy.TargetUnitId, copy.OtherUnitId, copy.Row, copy.Col, copy.Index, copy.Flag),
                    Is.EqualTo((input.Kind, input.DefenderSide, input.ActorUnitId, input.TargetUnitId, input.OtherUnitId, input.Row, input.Col, input.Index, input.Flag)));
                Assert.That(copy.Challenge, Is.EqualTo(input.Challenge));
                Assert.That(copy.Arrangement, Is.EqualTo(input.Arrangement));
            }
            Assert.That(BattleInput.Deserialize(new BattleInput().Serialize()).Arrangement, Is.Null);
            byte[] future = new BattleInput().Serialize(); future[0] = 99;
            Assert.Throws<System.IO.InvalidDataException>(() => BattleInput.Deserialize(future));
        }
    }
}
#endif
