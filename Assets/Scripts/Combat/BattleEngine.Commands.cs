using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Map;
using Game.Players;
using Game.Units;
using UnityEngine;

namespace Game.Combat
{
    public enum BattleCommandPhase { Deployment, RoundReady, Acting, AwaitingAttack, AwaitingCounterattack, AwaitingAdvance, RetreatReady, Completed }

    public sealed class BattleAttackRequest
    {
        internal BattleEngine Engine;
        internal bool IsExplosion;
        public UnitData Attacker { get; internal set; }
        public UnitData Target { get; internal set; }
        public bool IsCounterattack { get; internal set; }
        // The challenge BattleEngine.Execute(Attack) opened for this action (null for a blast, which
        // opens one per target, and for the legacy direct commands) and what it was opened with:
        // each side's hero (identity from army membership, never from the grid row), the defence
        // bonus folded into the defender's pool, the Bodyguard that takes a landed hit.
        public bool IsExplosionAttack => IsExplosion;
        public BattleChallengeSession Session { get; internal set; }
        public UnitData AttackerHero { get; internal set; }
        public UnitData DefenderHero { get; internal set; }
        public UnitData Interceptor { get; internal set; }
        public BattleDefenseBreakdown Defense { get; internal set; }
        public bool DefenderIsRetreating { get; internal set; }
    }

    // ExplosionResolve's payload: the challenge of one blast target (Index of Count in the target list).
    public sealed class BattleExplosionChallenge
    {
        public ExplosionAttack Attack { get; internal set; }
        public ExplosionAttack.Target Target { get; internal set; }
        public int Index { get; internal set; }
        public int Count { get; internal set; }
        // The combat profile the challenge is fought against (a structure's stand-in for a building).
        public UnitData Defender { get; internal set; }
        public UnitData AttackerHero { get; internal set; }
        public UnitData DefenderHero { get; internal set; }
        public int DefensePool { get; internal set; }
        public BattleChallengeSession Session { get; internal set; }
    }

    // CaptureKill's payload: the challenge of the current hero of the capture queue (Step from 0).
    public sealed class BattleCaptureKillChallenge
    {
        public BattleCaptureKillTarget Target { get; internal set; }
        public int Step { get; internal set; }
        public BattleChallengeSession Session { get; internal set; }
    }

    // Projection/receipt for one admitted action. The accepted roll and collateral selection
    // belong to this request; redrawing the result never makes a second random choice.
    public sealed class BattleAttackPlan
    {
        internal BattleAttackRequest Request;
        internal BattleChallengeRollResult Roll;
        internal UnitData AttackerHero, DefenderHero;
        internal List<(UnitData Victim, string Skill)> Secondary;
        internal bool Applied;
        public UnitData Attacker => Request.Attacker;
        public UnitData Target => Request.Target;
        public bool IsCounterattack => Request.IsCounterattack;
        public UnitData Victim { get; internal set; }
        public UnitData InterceptedBy { get; internal set; }
        public BattleRules.GroundAttackOutcome Outcome { get; internal set; }
        public int Damage { get; internal set; }
        public IReadOnlyList<string> AppliedAbilities { get; internal set; }
        public IReadOnlyList<string> Effects { get; internal set; }
    }

    public sealed partial class BattleEngine
    {
        public BattleCommandPhase Phase { get; private set; } = BattleCommandPhase.Deployment;
        public UnitData CurrentActor => _actingUnit;
        public AbilityMagnitudes Magnitudes => _rules.Magnitudes;
        public BattleRulesSnapshot Rules => _rules;
        internal bool[] RollChallengeTokens(int count) => BattleSimulationKernel.RollTokens(count, _random);
        private readonly BattleRulesSnapshot _rules;
        private readonly HashSet<ArmyData> _summonedArmies = new HashSet<ArmyData>();
        private UnitData _actingUnit, _pendingCounter, _counterTarget;
        private BattleAttackRequest _attackRequest;
        private BattleAttackPlan _activeAttackPlan;
        private ExplosionAttack _activeExplosion;
        private BattleCaptureKillSequence _captureSequence;
        private bool _battleCompleted, _retreatCompleted;
        private BattleRetreatApplication _retreatResult;
        // The challenge of the action in progress (an attack, a blast target or a capture step):
        // Execute(Challenge) plays it, ApplyAttack/ApplyCaptureKill take its accepted roll.
        private BattleChallengeSession _activeChallenge;
        private BattleExplosionChallenge _explosionChallenge;
        private BattleCaptureKillChallenge _captureChallenge;
        private int _captureStepsResolved;
        private bool _attackerDeployed, _defenderDeployed;
        private CardDefinition _summonTemplate;
        private int _summonsPerSummoner;
        private Func<CardDefinition, PlayerSetupData, UnitData> _spawnSummon;
        private bool _forwardedChallengeInput;

        // Map-side collaborators of the steps that end an encounter (retreat destination, capture
        // retreat, building transfer, restack). Set by the screen that runs the battle.
        public HexMap Map { get; set; }
        public HexSelectionController Selection { get; set; }
        // Inputs taken by Execute, in order, with their results (only accepted ones; a challenge step
        // that changed the open challenge counts as accepted — see BattleChallengeSession.InputExecuted).
        public event Action<BattleInput, BattleInputResult> InputExecuted;
        public BattleChallengeSession ActiveChallenge => _activeChallenge;
        // The unit whose turn it is while the round runs (null between turns and out of the order).
        public UnitData ActingUnit
        {
            get
            {
                var order = _state.MutableTurnOrder;
                return Phase == BattleCommandPhase.Acting && (uint)_state.TurnIndex < (uint)order.Count
                    ? order[_state.TurnIndex] : null;
            }
        }
        public bool IsDeployed(ArmyData side) => side != null && (side == _state.Attacker ? _attackerDeployed
            : side == _state.Defender && _defenderDeployed);
        internal BattleCaptureKillSequence CaptureSequence => _captureSequence;
        public int CaptureKillStep => _captureStepsResolved;
        internal ExplosionAttack ActiveExplosion => _activeExplosion;

        // UnitAbilities.RaiseTheRots — what SpawnSummons conjures (the card, copies per summoner and the
        // factory that makes a unit of it). Without it SpawnSummons is refused.
        public void ConfigureSummons(CardDefinition template, int perSummoner,
            Func<CardDefinition, PlayerSetupData, UnitData> spawn)
        {
            _summonTemplate = template;
            _summonsPerSummoner = Math.Max(0, perSummoner);
            _spawnSummon = spawn;
        }

        private ArmyData Side(bool defenderSide) => defenderSide ? _state.Defender : _state.Attacker;
        private static int FrontRow(bool defenderSide) => defenderSide ? BattleGrid.DefenderFrontRow : BattleGrid.AttackerFrontRow;
        private static int BackRow(bool defenderSide) => defenderSide ? BattleGrid.DefenderBackRow : BattleGrid.AttackerBackRow;

        // The one way to change the battle from outside the engine: the battle screen, the AI and a
        // replay all hand their actions here. A refused input changes nothing and is not published.
        public BattleInputResult Execute(BattleInput input)
        {
            if (input == null) return BattleInputResult.Fail("No input");
            BattleInputResult result;
            switch (input.Kind)
            {
                case BattleInputKind.StartRound:
                    result = StartRound() ? BattleInputResult.Ok() : BattleInputResult.Fail("Cannot start a round");
                    break;
                case BattleInputKind.AdvanceTurn:
                {
                    BattleTurnAdvance advance = AdvanceTurn();
                    result = advance != BattleTurnAdvance.NoTurn ? BattleInputResult.Ok(advance) : BattleInputResult.Fail("No turn to advance");
                    break;
                }
                case BattleInputKind.SpawnSummons:
                    result = TrySpawnBattleSummons(Side(input.DefenderSide), FrontRow(input.DefenderSide), BackRow(input.DefenderSide),
                        _summonTemplate, _summonsPerSummoner, _spawnSummon, out var summons)
                        ? BattleInputResult.Ok(summons) : BattleInputResult.Fail("Cannot summon");
                    break;
                case BattleInputKind.ArrangeAi:
                    result = TryApplyArrangement(input.DefenderSide, input.Arrangement)
                        ? BattleInputResult.Ok() : BattleInputResult.Fail("Illegal arrangement");
                    break;
                case BattleInputKind.SwapDeployment:
                {
                    var unit = _state.FindUnit(input.ActorUnitId);
                    result = unit != null && !IsDeployed(Side(input.DefenderSide)) && _state.OwningArmy(unit) == Side(input.DefenderSide)
                        && _state.Grid != null && _state.Grid.TryFindPosition(unit, out int fromRow, out int fromCol)
                        && TrySwapDeployment(fromRow, fromCol, input.Row, input.Col, FrontRow(input.DefenderSide), BackRow(input.DefenderSide))
                        ? BattleInputResult.Ok() : BattleInputResult.Fail("Illegal swap");
                    break;
                }
                case BattleInputKind.ConfirmArrangement:
                    result = TryConfirmArrangement(input.DefenderSide, input.Flag)
                        ? BattleInputResult.Ok() : BattleInputResult.Fail("Cannot confirm the arrangement");
                    break;
                case BattleInputKind.MoveUnit:
                {
                    var unit = _state.FindUnit(input.ActorUnitId);
                    result = unit != null && _state.Grid != null && _state.Grid.TryFindPosition(unit, out int fromRow, out int fromCol)
                        && TryMoveUnit(unit, fromRow, fromCol, input.Row, input.Col)
                        ? BattleInputResult.Ok() : BattleInputResult.Fail("Illegal move");
                    break;
                }
                case BattleInputKind.Pass:
                {
                    var actor = _state.FindUnit(input.ActorUnitId);
                    result = actor != null && TryPass(actor) ? BattleInputResult.Ok() : BattleInputResult.Fail("Cannot pass");
                    break;
                }
                case BattleInputKind.Attack:
                {
                    var actor = _state.FindUnit(input.ActorUnitId);
                    var target = _state.FindUnit(input.TargetUnitId);
                    if (actor != null && target != null && TryBeginAttack(actor, target, out var request, input.Flag))
                    {
                        if (!request.IsExplosion) OpenGroundChallenge(request);
                        result = BattleInputResult.Ok(request);
                    }
                    else result = BattleInputResult.Fail("Cannot attack");
                    break;
                }
                case BattleInputKind.ApplyAttack:
                    result = ApplyChallengedAttack();
                    break;
                case BattleInputKind.ExplosionBegin:
                {
                    var actor = _state.FindUnit(input.ActorUnitId);
                    var explosion = actor != null && _activeExplosion == null ? CreateExplosionAttack(actor) : null;
                    result = explosion != null ? BattleInputResult.Ok(explosion) : BattleInputResult.Fail("Cannot launch");
                    break;
                }
                case BattleInputKind.ExplosionResolve:
                {
                    var challenge = OpenExplosionChallenge(input.Index);
                    result = challenge != null ? BattleInputResult.Ok(challenge) : BattleInputResult.Fail("No such blast target");
                    break;
                }
                case BattleInputKind.ExplosionComplete:
                    if (_activeExplosion != null && !_activeExplosion.IsCompleted && OwnsExplosion(_activeExplosion))
                    {
                        CloseChallenge();
                        _activeExplosion.Complete(this, Selection);
                        result = BattleInputResult.Ok(EvaluatePostAction());
                    }
                    else result = BattleInputResult.Fail("No blast to complete");
                    break;
                case BattleInputKind.Challenge:
                {
                    if (_activeChallenge == null) return BattleInputResult.Fail("No open challenge");
                    _forwardedChallengeInput = false;
                    ChallengeInputResult step = _activeChallenge.Execute(input.Challenge);
                    // Published by OnChallengeInputExecuted, as when the popup plays the session itself.
                    return _forwardedChallengeInput ? BattleInputResult.Ok(step) : BattleInputResult.Fail(step.Reason);
                }
                case BattleInputKind.Retreat:
                    result = CommitRetreat(Side(input.DefenderSide)) ? BattleInputResult.Ok() : BattleInputResult.Fail("Cannot retreat");
                    break;
                case BattleInputKind.CompleteRetreat:
                {
                    ArmyData army = _state.RetreatingArmy;
                    if (army == null || army != Side(input.DefenderSide) || Phase != BattleCommandPhase.RetreatReady || _retreatCompleted)
                        result = BattleInputResult.Fail("No retreat to complete");
                    else result = BattleInputResult.Ok(CompleteRetreat(army, _state.OpposingArmy(army), Map, Selection));
                    break;
                }
                case BattleInputKind.CaptureKill:
                {
                    var challenge = OpenCaptureKillChallenge(input.Index);
                    result = challenge != null ? BattleInputResult.Ok(challenge) : BattleInputResult.Fail("No capture step");
                    break;
                }
                case BattleInputKind.ApplyCaptureKill:
                    result = ApplyChallengedCaptureKill();
                    break;
                case BattleInputKind.CompleteBattle:
                    if (!_battleCompleted && CanFinalize)
                    {
                        BattleEndStatus status = EvaluateBattleEnd();
                        CompleteBattle(status.AttackerAlive, status.DefenderAlive, Selection);
                        result = BattleInputResult.Ok(status);
                    }
                    else result = BattleInputResult.Fail("The battle cannot complete");
                    break;
                default:
                    result = BattleInputResult.Fail("Unknown input");
                    break;
            }
            if (result.Accepted) InputExecuted?.Invoke(input, result);
            return result;
        }

        private void OpenChallenge(BattleChallengeSession session)
        {
            CloseChallenge();
            _activeChallenge = session;
            session.InputExecuted += OnChallengeInputExecuted;
        }

        private void CloseChallenge()
        {
            if (_activeChallenge != null) _activeChallenge.InputExecuted -= OnChallengeInputExecuted;
            _activeChallenge = null;
            _explosionChallenge = null;
            _captureChallenge = null;
        }

        // Every step of the open challenge joins the battle stream, whoever played it (popup, AI, replay).
        private void OnChallengeInputExecuted(ChallengeInput input, ChallengeInputResult result)
        {
            _forwardedChallengeInput = true;
            InputExecuted?.Invoke(new BattleInput(BattleInputKind.Challenge) { Challenge = input }, BattleInputResult.Ok(result));
        }

        // The ground combat challenge of an admitted attack: pools and Luck as the attack popup shows them.
        private void OpenGroundChallenge(BattleAttackRequest request)
        {
            UnitData attacker = request.Attacker, defender = request.Target;
            ArmyData attackerArmy = _state.OwningArmy(attacker), defenderArmy = _state.OwningArmy(defender);
            request.AttackerHero = attackerArmy?.Commander;
            request.DefenderHero = defenderArmy?.Commander;
            request.DefenderIsRetreating = _state.RetreatingArmy != null && defenderArmy == _state.RetreatingArmy;
            request.Defense = GetDefenseBreakdown(defender, Map);
            request.Interceptor = !request.IsCounterattack ? FindInterceptingBodyguard(attacker, defender) : null;
            request.Session = new BattleChallengeSession(BattleChallengeMode.GroundCombat, attacker, defender,
                attacker.Attack, (defender.IsHero ? defender.LuckMax : defender.Defense) + request.Defense.TotalBonus,
                request.AttackerHero?.LuckCurrent ?? 0, request.DefenderHero?.LuckCurrent ?? 0, Magnitudes,
                request.DefenderIsRetreating, RollChallengeTokens, _state.TacticsCritical);
            OpenChallenge(request.Session);
        }

        private BattleInputResult ApplyChallengedAttack()
        {
            if (_activeChallenge == null || !_activeChallenge.IsAccepted || _captureChallenge != null)
                return BattleInputResult.Fail("No accepted attack challenge");
            BattleChallengeRollResult roll = _activeChallenge.ToRollResult();
            if (_explosionChallenge != null)
            {
                var blast = _explosionChallenge;
                if (!blast.Target.IsAlive || _activeExplosion != blast.Attack || !OwnsExplosion(blast.Attack))
                    return BattleInputResult.Fail("Blast target is no longer available");
                CloseChallenge();
                return BattleInputResult.Ok(blast.Attack.Resolve(blast.Target, blast.Defender, roll, Magnitudes,
                    blast.AttackerHero, blast.DefenderHero, this));
            }
            var request = _attackRequest;
            if (request == null || request.Session != _activeChallenge) return BattleInputResult.Fail("No accepted attack challenge");
            BattleAttackApplication application = ApplyAttackPlan(PrepareGroundAttack(request, roll, request.AttackerHero, request.DefenderHero));
            if (!application.Applied) return BattleInputResult.Fail("Attack not applied");
            CloseChallenge();
            application.PostAction = EvaluatePostAction();
            return BattleInputResult.Ok(application);
        }

        // One blast target's challenge (the same pools ExplosionAttack fought before S16).
        private BattleExplosionChallenge OpenExplosionChallenge(int index)
        {
            ExplosionAttack attack = _activeExplosion;
            if (attack == null || attack.IsCompleted || !OwnsExplosion(attack) || _explosionChallenge != null
                || index < 0 || index >= attack.Targets.Count) return null;
            ExplosionAttack.Target target = attack.Targets[index];
            if (!target.IsAlive || attack.HasResolved(target)) return null;
            UnitData defender = target.Combatant();
            UnitData defenderHero = target.IsStructure ? defender : target.Hero;
            UnitData attackerHero = defender.Owner == attack.Actor.Owner ? null
                : attack.LauncherArmy?.Members.Find(u => u.IsHero && u.HitPointsCurrent > 0);
            BattleDefenseBreakdown defense = target.Unit != null ? GetDefenseBreakdown(target.Unit, Map) : default;
            int defensePool = (defender.IsHero ? defender.LuckMax : defender.Defense) + defense.TotalBonus;
            var session = new BattleChallengeSession(BattleChallengeMode.GroundCombat, attack.Actor, defender,
                ExplosionAttack.AttackTokens, defensePool, attackerHero?.LuckCurrent ?? 0, defenderHero?.LuckCurrent ?? 0,
                Magnitudes, rollTokens: RollChallengeTokens, tacticsCritical: _state.TacticsCritical);
            OpenChallenge(session);
            return _explosionChallenge = new BattleExplosionChallenge { Attack = attack, Target = target, Index = index,
                Count = attack.Targets.Count, Defender = defender, AttackerHero = attackerHero, DefenderHero = defenderHero,
                DefensePool = defensePool, Session = session };
        }

        // The Capture Kill challenge: hunter pool from the hunting army's non-hero units, the target
        // rolls its full Luck; the hunter's hero (if any) brings its Luck.
        public static BattleChallengeSession CreateCaptureKillSession(ArmyData hunterArmy, UnitData targetHero,
            AbilityMagnitudes magnitudes, bool tacticsCritical, Func<int, bool[]> rollTokens = null)
        {
            UnitData hunterHero = hunterArmy?.Members.Find(m => m.IsHero);
            UnitData hunterFace = hunterHero ?? hunterArmy?.Members.Find(m => !m.IsHero);
            int hunterUnits = hunterArmy?.Members.FindAll(m => !m.IsHero).Count ?? 0;
            return new BattleChallengeSession(BattleChallengeMode.CaptureKill, hunterFace,
                targetHero, BattleRules.CaptureKillHunterPool(hunterUnits), targetHero?.LuckMax ?? 0,
                hunterHero?.LuckCurrent ?? 0, targetHero?.LuckCurrent ?? 0, magnitudes, rollTokens: rollTokens,
                tacticsCritical: tacticsCritical);
        }

        private BattleCaptureKillChallenge OpenCaptureKillChallenge(int step)
        {
            if (_captureSequence == null || step != _captureStepsResolved || _captureChallenge != null
                || !_captureSequence.TryGetCurrent(out BattleCaptureKillTarget target)) return null;
            var session = CreateCaptureKillSession(target.HunterArmy, target.Hero, Magnitudes, _state.TacticsCritical,
                RollChallengeTokens);
            OpenChallenge(session);
            return _captureChallenge = new BattleCaptureKillChallenge { Target = target, Step = step, Session = session };
        }

        private BattleInputResult ApplyChallengedCaptureKill()
        {
            var challenge = _captureChallenge;
            if (challenge == null || !challenge.Session.IsAccepted) return BattleInputResult.Fail("No accepted capture challenge");
            if (!_captureSequence.TryResolveCurrent(challenge.Target, challenge.Session.ToRollResult(), Map, Selection,
                    out BattleCaptureKillStep step))
                return BattleInputResult.Fail("Capture target changed");
            CloseChallenge();
            _captureStepsResolved++;
            return BattleInputResult.Ok(step);
        }

        // The side's complete layout (BattleAi computed it on a copy of the grid): its members leave
        // the grid and stand on the listed cells of the side's own rows.
        private bool TryApplyArrangement(bool defenderSide, (int unitId, int row, int col)[] arrangement)
        {
            ArmyData army = Side(defenderSide);
            if (_state.FinalizationApplied || Phase != BattleCommandPhase.Deployment || army == null
                || arrangement == null || _state.Grid == null || IsDeployed(army)) return false;
            int front = FrontRow(defenderSide), back = BackRow(defenderSide);
            var units = new HashSet<UnitData>();
            var cells = new HashSet<int>();
            var placed = new List<(UnitData unit, int row, int col)>();
            foreach (var (unitId, row, col) in arrangement)
            {
                UnitData unit = _state.FindUnit(unitId);
                if (unit == null || _state.OwningArmy(unit) != army || (row != front && row != back)
                    || !BattleGrid.InBounds(row, col) || !units.Add(unit) || !cells.Add(row * BattleGrid.Columns + col))
                    return false;
                UnitData occupant = _state.Grid.Get(row, col);
                if (occupant != null && _state.OwningArmy(occupant) != army) return false;
                placed.Add((unit, row, col));
            }
            foreach (UnitData member in army.Members)
                if (_state.Grid.TryFindPosition(member, out int row, out int col)) _state.Grid.Set(row, col, null);
            foreach (var (unit, row, col) in placed) _state.Grid.Set(row, col, unit);
            return true;
        }

        // The side has finished its layout; a person's Ready also remembers it for the next battle
        // (summoned bodies are gone afterwards and never saved).
        private bool TryConfirmArrangement(bool defenderSide, bool saveLayout)
        {
            ArmyData army = Side(defenderSide);
            if (_state.FinalizationApplied || Phase != BattleCommandPhase.Deployment || army == null || IsDeployed(army))
                return false;
            if (saveLayout && _state.Grid != null)
            {
                army.SavedArrangement.Clear();
                foreach (UnitData member in army.Members)
                    if (!member.IsSummoned && _state.Grid.TryFindPosition(member, out int row, out int col))
                        army.SavedArrangement[member] = (row, col);
            }
            if (defenderSide) _defenderDeployed = true; else _attackerDeployed = true;
            return true;
        }

        // An encounter torn down before it finished (leaving the match): battle-only summons must not
        // survive onto the map. A finished encounter already removed them.
        public void Abandon()
        {
            CloseChallenge();
            if (_state.FinalizationApplied) return;
            StripSummonedUnits(_state, _state.Attacker);
            StripSummonedUnits(_state, _state.Defender);
        }

        // FNV-1a 64 over the battle state: phase, acting unit, round and turn, the turn order, every
        // member of both sides (id, HP, cell, stats that change in battle, prisoner), the retreating
        // side, deployment, the open challenge. Equal digests after each input = the same battle.
        public ulong Digest()
        {
            ulong h = Game.Core.Fnv1a64.Offset;
            void Add(int value) => h = Game.Core.Fnv1a64.Add(h, value);
            Add((int)Phase);
            Add(_actingUnit?.RuntimeId ?? -1);
            Add(_state.Round);
            Add(_state.TurnIndex);
            Add(_state.MutableTurnOrder.Count);
            foreach (UnitData unit in _state.MutableTurnOrder) Add(unit?.RuntimeId ?? -1);
            foreach (ArmyData army in new[] { _state.Attacker, _state.Defender })
            {
                Add(army?.Members.Count ?? -1);
                if (army == null) continue;
                foreach (UnitData unit in army.Members)
                {
                    Add(unit.RuntimeId);
                    Add(unit.HitPointsCurrent);
                    int row = -1, col = 0;
                    if (_state.Grid != null) _state.Grid.TryFindPosition(unit, out row, out col);
                    Add(row >= 0 ? row * BattleGrid.Columns + col : -1);
                    Add(unit.HitPointsCurrent > 0 ? 1 : 0);
                    Add(unit.IsPrisoner ? 1 : 0);
                    Add(unit.Attack);
                    Add(unit.Defense);
                    Add(unit.BerserkStacks);
                    Add(unit.DrillAttackBonus);
                    Add(unit.LuckCurrent);
                    Add(unit.MoveCurrent);
                }
            }
            Add(_state.RetreatingArmy == null ? 0 : _state.RetreatingArmy == _state.Attacker ? 1 : 2);
            Add((_attackerDeployed ? 1 : 0) | (_defenderDeployed ? 2 : 0) | (_battleCompleted ? 4 : 0) | (_retreatCompleted ? 8 : 0));
            Add(_captureStepsResolved);
            if (_activeChallenge != null)
            {
                ulong challenge = _activeChallenge.Digest();
                Add(unchecked((int)challenge));
                Add(unchecked((int)(challenge >> 32)));
            }
            return h;
        }

        private bool CanAct(UnitData unit) => !_state.FinalizationApplied && Phase == BattleCommandPhase.Acting
            && unit != null && unit == _actingUnit && unit.HitPointsCurrent > 0 && unit.IsGroundCombatant
            && !unit.IsPrisoner && _state.OwningArmy(unit) != null && _state.OwningArmy(unit) != _state.RetreatingArmy;

        public bool TryPass(UnitData actor)
        {
            if (!CanAct(actor)) return false;
            Phase = BattleCommandPhase.AwaitingAdvance;
            return true;
        }

        public bool TryBeginAttack(UnitData actor, UnitData target, bool isCounterattack = false)
            => TryBeginAttack(actor, target, out _, isCounterattack);

        public bool TryBeginAttack(UnitData actor, UnitData target, out BattleAttackRequest request, bool isCounterattack = false)
        {
            request = null;
            if (_state.FinalizationApplied) return false;
            if (isCounterattack)
            {
                if (Phase != BattleCommandPhase.AwaitingCounterattack || actor != _pendingCounter || target != _counterTarget
                    || actor == null || target == null || actor.HitPointsCurrent <= 0 || target.HitPointsCurrent <= 0) return false;
                _pendingCounter = _counterTarget = null;
            }
            else if (!CanGroundAttack(actor, target)) return false;
            _attackRequest = request = new BattleAttackRequest { Engine = this, Attacker = actor, Target = target,
                IsCounterattack = isCounterattack, IsExplosion = ExplosionAttack.TargetLimit(actor.Abilities) > 0 };
            _activeAttackPlan = null; _activeExplosion = null;
            _plannedSecondaryTargets = null;
            _plannedSecondaryAttacker = _plannedSecondaryVictim = null;
            Phase = BattleCommandPhase.AwaitingAttack;
            if (!isCounterattack) CommitGroundAttack(actor);
            return true;
        }

        public ExplosionAttack CreateExplosionAttack(UnitData actor)
        {
            if (Phase != BattleCommandPhase.AwaitingAttack || _attackRequest?.Attacker != actor
                || !_attackRequest.IsExplosion || _activeAttackPlan != null) return null;
            return _activeExplosion ?? (_activeExplosion = new ExplosionAttack(this, actor, _state.BattleHex, _random, _state.Attacker, _state.Defender));
        }
        internal bool OwnsExplosion(ExplosionAttack attack) => Phase == BattleCommandPhase.AwaitingAttack
            && !_state.FinalizationApplied && ReferenceEquals(attack, _activeExplosion);
        public bool CompleteExplosionAction(UnitData actor)
        {
            if (Phase != BattleCommandPhase.AwaitingAttack || _attackRequest?.Attacker != actor
                || _activeExplosion == null || !_activeExplosion.IsCompleted) return false;
            Phase = BattleCommandPhase.AwaitingAdvance;
            return true;
        }

        public BattleAttackPlan PrepareGroundAttack(BattleAttackRequest request, BattleChallengeRollResult roll,
            UnitData attackerHero = null, UnitData defenderHero = null)
            => PrepareGroundAttackCore(request, roll, attackerHero, defenderHero, null);

        public BattleAttackPlan PrepareGroundAttack(UnitData attacker, UnitData defender, BattleChallengeRollResult roll,
            UnitData attackerHero = null, UnitData defenderHero = null, bool isCounterattack = false)
        {
            BattleAttackRequest request = AdmitOrGetAttack(attacker, defender, isCounterattack);
            return PrepareGroundAttack(request, roll, attackerHero, defenderHero);
        }
        private BattleAttackRequest AdmitOrGetAttack(UnitData attacker, UnitData defender, bool isCounterattack)
        {
            if (Phase == BattleCommandPhase.AwaitingAttack)
                return _attackRequest != null && _attackRequest.Attacker == attacker && _attackRequest.Target == defender
                    && _attackRequest.IsCounterattack == isCounterattack ? _attackRequest : null;
            return TryBeginAttack(attacker, defender, out var request, isCounterattack) ? request : null;
        }

        private BattleAttackPlan PrepareGroundAttackCore(BattleAttackRequest request, BattleChallengeRollResult roll,
            UnitData attackerHero, UnitData defenderHero, int? fixedDamage)
        {
            if (request == null || request.Engine != this || request != _attackRequest
                || request.IsExplosion || Phase != BattleCommandPhase.AwaitingAttack || _activeExplosion != null) return null;
            if (_activeAttackPlan != null) return _activeAttackPlan;
            roll = new BattleChallengeRollResult((bool[])(roll.AttackerTokens ?? Array.Empty<bool>()).Clone(),
                (bool[])(roll.DefenderTokens ?? Array.Empty<bool>()).Clone(), roll.AttackerLuckRemaining,
                roll.DefenderLuckRemaining, roll.AttackerModifier, roll.DefenderModifier);
            var attacker = request.Attacker; var defender = request.Target;
            var outcome = fixedDamage.HasValue
                ? new BattleRules.GroundAttackOutcome(fixedDamage.Value, 0, fixedDamage.Value, fixedDamage.Value, Array.Empty<string>())
                : BattleRules.ResolveGroundAttack(roll.AttackerTokens, roll.DefenderTokens, attacker, defender,
                    _magnitudes, roll.AttackerModifier, roll.DefenderModifier);
            var guard = !request.IsCounterattack && outcome.Damage > 0 ? FindInterceptingBodyguard(attacker, defender) : null;
            var victim = guard ?? defender;
            int damage = outcome.Damage;
            var abilities = new List<string>(outcome.AppliedAbilities);
            if (guard != null)
            {
                damage = ChallengeResult.ApplyAbilityModifiers(outcome.RawDamage, attacker, guard, _magnitudes, out abilities);
                abilities.Add(UnitAbilities.Bodyguard);
            }
            var effects = PreviewGroundHitEffects(attacker, victim, damage, request.IsCounterattack);
            return _activeAttackPlan = new BattleAttackPlan { Request = request, Roll = roll, AttackerHero = attackerHero,
                DefenderHero = defenderHero, Victim = victim, InterceptedBy = guard, Outcome = outcome, Damage = damage,
                Secondary = _plannedSecondaryTargets != null ? new List<(UnitData, string)>(_plannedSecondaryTargets) : new List<(UnitData, string)>(),
                AppliedAbilities = abilities.AsReadOnly(), Effects = new List<string>(effects).AsReadOnly() };
        }

        // The plan Execute(ApplyAttack) applies, for the result screen shown before the hit is
        // acknowledged: the accepted roll of the attack's challenge (null before it is accepted).
        public BattleAttackPlan PreviewAttack(BattleAttackRequest request) =>
            request?.Session != null && request.Session.IsAccepted && request.Session == _activeChallenge
                ? PrepareGroundAttack(request, request.Session.ToRollResult(), request.AttackerHero, request.DefenderHero)
                : null;

        public BattleAttackApplication ApplyAttackPlan(BattleAttackPlan plan)
        {
            if (plan == null || plan != _activeAttackPlan || plan.Request != _attackRequest || plan.Applied
                || _state.FinalizationApplied || Phase != BattleCommandPhase.AwaitingAttack) return new BattleAttackApplication();
            plan.Applied = true;
            using var mutation = VisionSystem.BeginMutation();
            ApplyRemainingLuck(plan.AttackerHero, plan.DefenderHero, plan.Roll);
            if (plan.InterceptedBy != null) _reactions.BodyguardsUsed.Add(plan.InterceptedBy);
            _plannedSecondaryAttacker = plan.Attacker; _plannedSecondaryVictim = plan.Victim;
            _plannedSecondaryDamage = plan.Damage; _plannedSecondaryTargets = plan.Secondary;
            var result = ApplyGroundHit(plan.Attacker, plan.Victim, plan.Damage);
            result.Outcome = plan.Outcome; result.InterceptedBy = plan.InterceptedBy;
            bool mayCounter = !plan.IsCounterattack && !result.DefenderDied && _state.OwningArmy(plan.Victim) != _state.RetreatingArmy;
            result.ShockTriggered |= mayCounter && BattleSimulationKernel.SuppressesTurn(result.Damage, plan.Attacker.Abilities)
                && BattleRules.CanCounterattack(_state.Grid, plan.Victim, plan.Attacker, plan.Victim.HitPointsCurrent, 0);
            if (mayCounter && BattleRules.CanCounterattack(_state.Grid, plan.Victim, plan.Attacker, plan.Victim.HitPointsCurrent, result.Damage))
                result.Counterattacker = plan.Victim;
            ExplosionAttack.CompleteLauncher(plan.Attacker, this);
            if (plan.Attacker.HitPointsCurrent <= 0) result.Counterattacker = null;
            if (result.Counterattacker != null)
            {
                _pendingCounter = result.Counterattacker; _counterTarget = plan.Attacker;
                Phase = BattleCommandPhase.AwaitingCounterattack;
            }
            else Phase = BattleCommandPhase.AwaitingAdvance;
            return result;
        }

        // Even a caller that never asked EvaluatePostAction must resolve the losing heroes.
        internal bool CanFinalize
        {
            get
            {
                if (Phase == BattleCommandPhase.Completed) return true;
                if (Phase == BattleCommandPhase.AwaitingCounterattack || Phase == BattleCommandPhase.AwaitingAttack) return false;
                var status = EvaluateBattleEnd();
                return status.Ended && !CreateCaptureKillSequence(status.AttackerAlive, status.DefenderAlive).HasPending;
            }
        }
    }
}
