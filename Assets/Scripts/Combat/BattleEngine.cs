using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Cards;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using UnityEngine;

namespace Game.Combat
{
    public enum BattleTurnAdvance
    {
        NextUnit,
        NextRound,
        ResolveRetreat,
        NoTurn
    }

    public readonly struct BattleDefenseBreakdown
    {
        public readonly int TerrainBonus;
        public readonly int ConstructionBonus;
        public int TotalBonus => TerrainBonus + ConstructionBonus;

        public BattleDefenseBreakdown(int terrainBonus, int constructionBonus)
        {
            TerrainBonus = terrainBonus;
            ConstructionBonus = constructionBonus;
        }
    }

    public readonly struct BattleChallengeRollResult
    {
        public readonly bool[] AttackerTokens;
        public readonly bool[] DefenderTokens;
        public readonly int AttackerLuckRemaining;
        public readonly int DefenderLuckRemaining;
        public readonly int AttackerModifier;
        public readonly int DefenderModifier;

        public BattleChallengeRollResult(bool[] attackerTokens, bool[] defenderTokens,
            int attackerLuckRemaining, int defenderLuckRemaining,
            int attackerModifier = 0, int defenderModifier = 0)
        {
            AttackerTokens = attackerTokens ?? Array.Empty<bool>();
            DefenderTokens = defenderTokens ?? Array.Empty<bool>();
            AttackerLuckRemaining = Mathf.Max(0, attackerLuckRemaining);
            DefenderLuckRemaining = Mathf.Max(0, defenderLuckRemaining);
            AttackerModifier = attackerModifier;
            DefenderModifier = defenderModifier;
        }
    }

    public readonly struct BattleSecondaryHit
    {
        public readonly UnitData Victim;
        public readonly int Damage;
        public readonly bool Died;
        public readonly string Skill;
        public readonly bool BerserkTriggered;

        public BattleSecondaryHit(UnitData victim, int damage, bool died, string skill, bool berserkTriggered = false)
        {
            Victim = victim;
            Damage = damage;
            Died = died;
            Skill = skill;
            BerserkTriggered = berserkTriggered;
        }
    }

    public readonly struct BattleUnitRemoval
    {
        public readonly UnitData Unit;
        public readonly ArmyData DeadSide;
        public readonly ArmyData KillerSide;
        public readonly bool AnnounceKiller;

        public BattleUnitRemoval(UnitData unit, ArmyData deadSide, ArmyData killerSide, bool announceKiller)
        {
            Unit = unit;
            DeadSide = deadSide;
            KillerSide = killerSide;
            AnnounceKiller = announceKiller;
        }
    }

    public sealed class BattleAttackApplication
    {
        public bool Applied;
        public BattleRules.GroundAttackOutcome Outcome;
        public int Damage;
        public bool DefenderDied;
        public bool Shocked;
        public bool BerserkTriggered;
        public bool ShockTriggered;
        // The unit the hit actually landed on — the original target, or the Bodyguard that
        // intercepted it (then also InterceptedBy). DefenderDied/Shocked describe this unit.
        public UnitData Victim;
        public UnitData InterceptedBy;
        // Set when the victim strikes back right now (UnitAbilities.Counterattack); the caller
        // runs that attack as an ordinary Challenge with isCounterattack: true.
        public UnitData Counterattacker;
        public readonly List<BattleSecondaryHit> SecondaryHits = new List<BattleSecondaryHit>();
        public readonly List<BattleUnitRemoval> Removals = new List<BattleUnitRemoval>();
        // Execute(ApplyAttack): whether the battle ended with this hit (and the capture queue then).
        public BattlePostActionResolution PostAction;
    }

    public readonly struct BattleEndStatus
    {
        public readonly bool Ended;
        public readonly bool AttackerAlive;
        public readonly bool DefenderAlive;

        public BattleEndStatus(bool ended, bool attackerAlive, bool defenderAlive)
        {
            Ended = ended;
            AttackerAlive = attackerAlive;
            DefenderAlive = defenderAlive;
        }
    }

    public readonly struct BattlePostActionResolution
    {
        public readonly BattleEndStatus EndStatus;
        public readonly BattleCaptureKillSequence CaptureKillSequence;

        public bool Ended => EndStatus.Ended;

        public BattlePostActionResolution(BattleEndStatus endStatus,
            BattleCaptureKillSequence captureKillSequence)
        {
            EndStatus = endStatus;
            CaptureKillSequence = captureKillSequence;
        }
    }

    public readonly struct BattleCaptureKillApplication
    {
        public readonly CaptureKillOutcome RequestedOutcome;
        public readonly CaptureKillOutcome EffectiveOutcome;
        public readonly bool Imprisoned;
        public readonly bool Removed;
        public readonly bool HeroArmyNeedsRetreat;

        public BattleCaptureKillApplication(CaptureKillOutcome requestedOutcome, CaptureKillOutcome effectiveOutcome,
            bool imprisoned, bool removed, bool heroArmyNeedsRetreat)
        {
            RequestedOutcome = requestedOutcome;
            EffectiveOutcome = effectiveOutcome;
            Imprisoned = imprisoned;
            Removed = removed;
            HeroArmyNeedsRetreat = heroArmyNeedsRetreat;
        }
    }

    public readonly struct BattleCaptureKillTarget
    {
        public readonly UnitData Hero;
        public readonly ArmyData HeroArmy;
        public readonly ArmyData HunterArmy;

        public BattleCaptureKillTarget(UnitData hero, ArmyData heroArmy, ArmyData hunterArmy)
        {
            Hero = hero;
            HeroArmy = heroArmy;
            HunterArmy = hunterArmy;
        }
    }

    public readonly struct BattleCaptureKillStep
    {
        public readonly BattleCaptureKillApplication Application;
        public readonly BattleRetreatApplication Retreat;

        public BattleCaptureKillStep(BattleCaptureKillApplication application,
            BattleRetreatApplication retreat)
        {
            Application = application;
            Retreat = retreat;
        }
    }

    public sealed class BattleCaptureKillSequence
    {
        private readonly BattleState _state;
        private readonly Queue<BattleCaptureKillTarget> _pending;

        public int Count => _pending.Count;
        public bool HasPending => _pending.Count > 0;

        public BattleCaptureKillSequence(BattleState state,
            IEnumerable<BattleCaptureKillTarget> targets)
        {
            _state = state;
            _pending = new Queue<BattleCaptureKillTarget>(
                targets ?? Array.Empty<BattleCaptureKillTarget>());
        }

        public bool TryGetCurrent(out BattleCaptureKillTarget target)
        {
            if (_pending.Count == 0)
            {
                target = default;
                return false;
            }
            target = _pending.Peek();
            return true;
        }

        public bool TryResolveCurrent(BattleCaptureKillTarget expected, BattleChallengeRollResult roll,
            HexMap map, HexSelectionController selection, out BattleCaptureKillStep result)
        {
            result = default;
            if (_pending.Count == 0 || !ReferenceEquals(_pending.Peek().Hero, expected.Hero)
                || !ReferenceEquals(_pending.Peek().HeroArmy, expected.HeroArmy)
                || !ReferenceEquals(_pending.Peek().HunterArmy, expected.HunterArmy)) return false;
            result = ResolveCurrent(roll, map, selection);
            return true;
        }

        public BattleCaptureKillStep ResolveCurrent(BattleChallengeRollResult roll,
            HexMap map, HexSelectionController hexSelectionController)
        {
            if (_pending.Count == 0)
                return default;

            BattleCaptureKillTarget current = _pending.Dequeue();
            BattleCaptureKillApplication application = BattleEngine.ResolveAndApplyCaptureKill(
                _state, roll, current.Hero, current.HeroArmy, current.HunterArmy);

            BattleRetreatApplication retreat = default;
            bool moreForSameArmy = _pending.Any(e => e.HeroArmy == current.HeroArmy);
            if (!moreForSameArmy && application.HeroArmyNeedsRetreat)
            {
                retreat = BattleEngine.PerformRetreat(
                    _state, current.HeroArmy, current.HunterArmy, map, hexSelectionController);
            }

            return new BattleCaptureKillStep(application, retreat);
        }
    }

    public readonly struct BattleRetreatApplication
    {
        public readonly bool Destroyed;
        public readonly bool Relocated;
        public readonly HexCoord Destination;
        public readonly List<ArmyData> ContactParticipants;

        public BattleRetreatApplication(bool destroyed, bool relocated, HexCoord destination,
            List<ArmyData> contactParticipants)
        {
            Destroyed = destroyed;
            Relocated = relocated;
            Destination = destination;
            ContactParticipants = contactParticipants;
        }
    }

    public readonly struct BattleSummonApplication
    {
        public readonly int Summoners;
        public readonly int Requested;
        public readonly int Spawned;

        public BattleSummonApplication(int summoners, int requested, int spawned)
        {
            Summoners = summoners;
            Requested = requested;
            Spawned = spawned;
        }
    }

    public readonly struct BattleEncounterFinalization
    {
        public readonly ArmyData Survivor;
        public readonly bool AttackerHere;
        public readonly bool DefenderHere;

        public BattleEncounterFinalization(ArmyData survivor, bool attackerHere, bool defenderHere)
        {
            Survivor = survivor;
            AttackerHere = attackerHere;
            DefenderHere = defenderHere;
        }
    }

    // Domain owner for one tactical encounter. It mutates BattleState/ArmyData/UnitData and
    // returns presentation-neutral result objects. BattleScreenUI only renders those results.
    public sealed partial class BattleEngine
    {
        public static event Action<BattleState> EncounterStarted;
        public static event Action<BattleState, BattleEncounterFinalization> EncounterFinalized;
        public static event Action<BattleState, ArmyData, BattleRetreatApplication> ArmyRetreated;
        public static event Action<ArmyData, UnitData> HeroImprisoned;
        private readonly BattleState _state;
        private readonly AbilityMagnitudes _magnitudes;
        private readonly System.Random _random;
        private int _startedRound;
        private readonly HashSet<UnitData> _startedTurns = new HashSet<UnitData>();
        private readonly BattleReactionState _reactions = new BattleReactionState();
        private readonly List<UnitData> _drilled = new List<UnitData>();
        private UnitData _plannedSecondaryAttacker;
        private UnitData _plannedSecondaryVictim;
        private int _plannedSecondaryDamage;
        private List<(UnitData Victim, string Skill)> _plannedSecondaryTargets;
        public event Action<UnitData> UnitHealed;
        // A ground combatant just received this round's UnitAbilities.Drill bonus.
        public event Action<UnitData> UnitDrilled;

        public BattleState State => _state;
        // This round's spent Bodyguard reactions (cleared by StartRound).
        public BattleReactionState Reactions { get { var copy = new BattleReactionState(); copy.BodyguardsUsed.UnionWith(_reactions.BodyguardsUsed); return copy; } }

        public BattleEngine(BattleState state, AbilityMagnitudes magnitudes, System.Random random = null, HexMap map = null)
        {
            _state = state ?? throw new ArgumentNullException(nameof(state));
            if (state.Engine != null) throw new InvalidOperationException("An encounter already has its engine.");
            state.Engine = this;
            state.EncounterMagnitudes = magnitudes;
            _magnitudes = magnitudes;
            _rules = BattleRulesSnapshot.Capture(state, magnitudes, map);
            if (state.Grid != null) state.Grid.Environment = _rules.Environment;
            _random = random ?? new System.Random(state.BattleSeed);
            Map = map;
            string disruption = DescribeDisruption(state);
            BattleDebugLog.Write($"[Encounter] seed={state.BattleSeed} hex=({state.BattleHex.Q},{state.BattleHex.R}) "
                + $"attacker={state.Attacker?.Id} defender={state.Defender?.Id} "
                + $"buildingDefense={state.DefenderBuildingDefenseBonus}{disruption} weather={_rules.Environment} "
                + $"attackerRoster={DescribeSides(state.Attacker)} defenderRoster={DescribeSides(state.Defender)}");
            AiDebugLog.Write($"[BATTLE] seed={state.BattleSeed} attackerId={state.Attacker?.Id} "
                + $"defenderId={state.Defender?.Id} buildingDefense={state.DefenderBuildingDefenseBonus}{disruption} weather={_rules.Environment} "
                + $"({state.BattleHex.Q},{state.BattleHex.R}) start: attacker "
                + $"{DescribeSides(state.Attacker)} vs defender {DescribeSides(state.Defender)}");
            if (state.Grid != null && BattleInitiator.IsCombatCapable(state.Attacker) && BattleInitiator.IsCombatCapable(state.Defender))
            {
                state.Combatants.AddMembers(state.Attacker);
                state.Combatants.AddMembers(state.Defender);
                EncounterStarted?.Invoke(state);
            }
        }

        // Every member with the stats the fight is played with (attack/defense/hp now/max): the
        // start-of-battle composition the AI estimate is compared against.
        private static string DescribeSides(ArmyData army) => army == null ? "none"
            : DescribeForLog(army) + " {" + string.Join("; ", System.Linq.Enumerable.Select(army.Members,
                m => m == null ? "?" : $"{m.Name}#{m.RuntimeId} a{m.Attack} d{m.Defense} hp{m.HitPointsCurrent}/{m.HitPointsMax}"
                    + $" range={m.Range} initiative={m.Initiative} luck={m.LuckCurrent}/{m.LuckMax}"
                    + $" skills=[{string.Join(",", m.Abilities.OrderBy(a => a))}]")) + "}";

        // Diagnostics only (playtest 2026-11-06: a Citadel fought with buildingDefense=0 and the
        // log could not say why): when Disruption cancelled the defender's own Base Defense, name
        // the base value and the carrier army, hidden ones included. Empty otherwise.
        private static string DescribeDisruption(BattleState state)
        {
            if (state?.Defender?.Owner == null || state.DefenderBuildingDefenseBonus > 0)
                return string.Empty;
            int baseDefense = DisruptionRules.OwnBaseDefense(state.BattleHex, state.Defender.Owner);
            if (baseDefense <= 0)
                return string.Empty;
            ArmyData carrier = DisruptionRules.DisruptingArmy(state.BattleHex, state.Defender.Owner,
                state.Attacker);
            return carrier == null ? string.Empty
                : $" baseDefense={baseDefense} disruptedBy={DescribeForLog(carrier)}"
                  + (carrier.Members.Any(m => m != null && m.IsHidden) ? " hidden" : "");
        }

        // False when no round can start now (nothing happens).
        internal bool StartRound()
        {
            if (_state.FinalizationApplied || (Phase != BattleCommandPhase.Deployment && Phase != BattleCommandPhase.RoundReady) || _startedRound == _state.Round) return false;
            _startedRound = _state.Round;
            _plannedSecondaryTargets = null;
            _plannedSecondaryAttacker = _plannedSecondaryVictim = null;
            _startedTurns.Clear();
            _reactions.Clear();
            RevertRoundDrill();
            ApplyRoundDrill(_state.Attacker);
            ApplyRoundDrill(_state.Defender);
            HealRoundHeroes(_state.Attacker);
            HealRoundHeroes(_state.Defender);
            _state.MutableTurnOrder = BattleTurnOrder.BuildOrder(_state.Grid, _state.Attacker, _state.Defender,
                unchecked(_state.BattleSeed * 31 + _state.Round));
            if (_state.RetreatingArmy != null)
                _state.MutableTurnOrder = _state.MutableTurnOrder
                    .Where(u => _state.OwningArmy(u) != _state.RetreatingArmy)
                    .ToList();
            _state.TurnIndex = 0;
            Phase = BattleCommandPhase.Acting;
            BeginCurrentUnitTurn();
            return true;
        }

        // UnitAbilities.Drill — every living carrier on the grid buffs one ground combatant of its
        // side for this round (BattleSimulationKernel.SelectDrillTargets). A retreating army only
        // runs, so it is not drilled.
        private void ApplyRoundDrill(ArmyData army)
        {
            if (army == null || army == _state.RetreatingArmy || _state.Grid == null
                || _magnitudes.DrillAttackBonus == 0)
                return;
            List<UnitData> present = army.Members.Where(u => u != null && u.HitPointsCurrent > 0
                && !u.IsPrisoner && _state.Grid.TryFindPosition(u, out _, out _)).ToList();
            int carriers = present.Count(u => u.HasAbility(UnitAbilities.Drill));
            foreach (int index in BattleSimulationKernel.SelectDrillTargets(present.Count, carriers,
                         i => present[i].IsGroundCombatant, i => present[i].Attack))
            {
                UnitData target = present[index];
                target.Attack += _magnitudes.DrillAttackBonus;
                target.DrillAttackBonus += _magnitudes.DrillAttackBonus;
                _drilled.Add(target);
                UnitDrilled?.Invoke(target);
                BattleDebugLog.Write($"[Drill] {army.Name}: {target.Name} +{_magnitudes.DrillAttackBonus} Attack this round");
            }
        }

        private void RevertRoundDrill()
        {
            foreach (UnitData unit in _drilled)
                RevertDrill(unit);
            _drilled.Clear();
        }

        private static void RevertDrill(UnitData unit)
        {
            unit.Attack -= unit.DrillAttackBonus;
            unit.DrillAttackBonus = 0;
        }

        private void HealRoundHeroes(ArmyData army)
        {
            if (army == null || army == _state.RetreatingArmy) return;
            foreach (UnitData hero in army.Members.Where(u => u.IsHero).ToList())
                ApplyHeal(hero, army);
        }

        private void BeginCurrentUnitTurn()
        {
            if (_state.TurnIndex < 0 || _state.TurnIndex >= _state.MutableTurnOrder.Count) return;
            UnitData actor = _state.MutableTurnOrder[_state.TurnIndex];
            _actingUnit = actor;
            if (_startedTurns.Add(actor)) ApplyHeal(actor, _state.OwningArmy(actor));
        }

        private void ApplyHeal(UnitData carrier, ArmyData army)
        {
            if (carrier == null || army == null || carrier.HitPointsCurrent <= 0
                || !carrier.HasAbility(UnitAbilities.Heal) || carrier.IsPrisoner
                || _state.Grid == null || !_state.Grid.TryFindPosition(carrier, out _, out _)) return;
            int index = BattleSimulationKernel.SelectHealingTarget(army.Members.Count, i =>
            {
                UnitData u = army.Members[i];
                return u != null && !u.IsPrisoner && u.HitPointsCurrent > 0
                    && u.HitPointsCurrent < u.HitPointsMax && u.TypeTags.Contains(UnitTypeTag.Bio)
                    && _state.Grid.TryFindPosition(u, out _, out _);
            }, _random);
            if (index < 0) return;
            UnitData target = army.Members[index];
            target.HitPointsCurrent = (int)BattleSimulationKernel.HealedHitPoints(target.HitPointsCurrent, target.HitPointsMax);
            EquipmentSystem.ReconcileResourceRefill(target, EquipmentStat.HitPoints);
            VisionSystem.NotifyContentChanged(army.Hex);
            UnitHealed?.Invoke(target);
        }

        internal BattleTurnAdvance AdvanceTurn()
        {
            if (Phase != BattleCommandPhase.AwaitingAdvance || _state.FinalizationApplied || _state.MutableTurnOrder == null || _state.MutableTurnOrder.Count == 0)
                return BattleTurnAdvance.NoTurn;

            _activeAttackPlan = null;
            _state.TurnIndex++;
            if (_state.TurnIndex < _state.MutableTurnOrder.Count)
            {
                Phase = BattleCommandPhase.Acting;
                BeginCurrentUnitTurn();
                return BattleTurnAdvance.NextUnit;
            }

            if (_state.RetreatingArmy != null)
            { Phase = BattleCommandPhase.RetreatReady; return BattleTurnAdvance.ResolveRetreat; }

            _state.Round++;
            Phase = BattleCommandPhase.RoundReady;
            return BattleTurnAdvance.NextRound;
        }

        internal BattleSummonApplication SpawnBattleSummons(ArmyData army, int frontRow, int backRow,
            CardDefinition template, int perSummoner,
            Func<CardDefinition, PlayerSetupData, UnitData> spawn)
        {
            TrySpawnBattleSummons(army, frontRow, backRow, template, perSummoner, spawn, out var result);
            return result;
        }

        // False when this side cannot summon now (already summoned, not in deployment, no card,
        // an ownerless side — neutrals never summon).
        private bool TrySpawnBattleSummons(ArmyData army, int frontRow, int backRow,
            CardDefinition template, int perSummoner,
            Func<CardDefinition, PlayerSetupData, UnitData> spawn, out BattleSummonApplication result)
        {
            result = default;
            if (_state.FinalizationApplied || Phase != BattleCommandPhase.Deployment
                || (army != _state.Attacker && army != _state.Defender) || army == null || army.Owner == null
                || template == null || spawn == null || _state.Grid == null || !_summonedArmies.Add(army))
                return false;
            using var mutation = VisionSystem.BeginMutation();

            int summoners = army.Members.Count(m => !m.IsSummoned
                && m.HasAbility(UnitAbilities.RaiseTheRots));
            int requested = summoners * Mathf.Max(0, perSummoner);
            int spawned = 0;

            for (int i = 0; i < requested; i++)
            {
                if (!TryFindFreeDeploymentCell(frontRow, backRow, out int row, out int col))
                    break;
                UnitData unit = spawn(template, army.Owner);
                if (unit == null)
                    break;
                unit.IsSummoned = true;
                if (!ArmyActions.AddBattleSummon(army, unit)) break;
                _state.Grid.Set(row, col, unit);
                spawned++;
            }

            result = new BattleSummonApplication(summoners, requested, spawned);
            return true;
        }

        public int GetDefenderHexDefenseBonus(HexMap map)
        {
            return _rules.TerrainDefenseBonus + _rules.BuildingDefenseBonus;
        }

        // The AI's layout for `army` as an ArrangeAi input (`got`, not called when the deployment ended
        // meanwhile). BattleAi searches on a copy of the grid; Execute applies the result.
        public IEnumerator ArrangeAiArmyRoutine(ArmyData army, ArmyData enemyArmy, int frontRow, int backRow,
            HexMap map, Action<BattleInput> got)
        {
            bool CanCommit() => !_state.FinalizationApplied && Phase == BattleCommandPhase.Deployment
                && army != null && (army == _state.Attacker || army == _state.Defender);
            return BattleAi.ArrangeArmyInputRoutine(_state.Grid, army, frontRow, backRow, enemyArmy,
                _magnitudes, _state.Defender, GetDefenderHexDefenseBonus(map), army == _state.Defender, CanCommit, got);
        }

        public BattleAi.RetreatAssessment AssessAiRetreat(ArmyData army, ArmyData enemyArmy,
            HexMap map)
        {
            BuildingData building = army != null ? BuildingRegistry.FindAt(army.Hex) : null;
            bool defendingOwnCitadel = building != null && army != null
                && building.Owner == army.Owner && building.IsStartingCitadel;
            BattleAi.RetreatAssessment assessment = BattleAi.AssessRetreat(_state.Grid, army, enemyArmy,
                defendingOwnCitadel, _magnitudes, _state.Defender, GetDefenderHexDefenseBonus(map));
            string diagnostic = $"[EncounterRetreat] seed={_state.BattleSeed} round={_state.Round} "
                + $"hex=({_state.BattleHex.Q},{_state.BattleHex.R}) army={army?.Id} enemy={enemyArmy?.Id} "
                + $"buildingDefense={_state.DefenderBuildingDefenseBonus} "
                + $"twoRoundMargin={assessment.TwoRoundMargin:F3} threeRoundMargin={assessment.ThreeRoundMargin:F3} "
                + $"citadelDefense={assessment.IsCitadelDefense} shouldRetreat={assessment.ShouldRetreat} "
                + $"own={DescribeSides(army)} enemy={DescribeSides(enemyArmy)}";
            BattleDebugLog.Write(diagnostic);
            AiDebugLog.Write(diagnostic);
            return assessment;
        }

        public BattleAi.AiAction ChooseAiAction(UnitData actor,
            Dictionary<UnitData, int> waitStreak, ArmyData ownArmy, ArmyData enemyArmy,
            List<UnitData> turnOrder, int turnIndex, bool favorableFight, HexMap map,
            Dictionary<UnitData, Vector2Int> previousPositions = null)
        {
            return BattleAi.ChooseAction(_state.Grid, actor, waitStreak, ownArmy, enemyArmy,
                _magnitudes, turnOrder, turnIndex, favorableFight,
                _state.Defender, GetDefenderHexDefenseBonus(map), previousPositions, _reactions);
        }

        public BattleDefenseBreakdown GetDefenseBreakdown(UnitData defender, HexMap map)
        {
            // Same gate as BattleRules.GetTotalDefenseBonus: only the defending army's members;
            // the snapshot already holds 0 for an air defender.
            ArmyData defenderArmy = _state.OwningArmy(defender);
            return defenderArmy != null && defenderArmy == _state.Defender
                ? new BattleDefenseBreakdown(_rules.TerrainDefenseBonus, _rules.BuildingDefenseBonus)
                : default;
        }

        internal void CommitGroundAttack(UnitData attacker)
        {
            ArmyData army = _state.OwningArmy(attacker);
            if (army == null || _attackRequest?.Attacker != attacker || Phase != BattleCommandPhase.AwaitingAttack)
                return;
            foreach (UnitData member in army.Members)
                member.MoveCurrent = 0;
        }

        public bool CanMoveUnit(UnitData unit, int toRow, int toCol)
        {
            if (!CanAct(unit) || _state.Grid == null
                || !_state.Grid.TryFindPosition(unit, out int fromRow, out int fromCol)
                || !BattleGrid.InBounds(toRow, toCol)
                || _state.Grid.Get(toRow, toCol) != null)
                return false;
            return BattleGrid.IsOrthogonallyAdjacent(fromRow, fromCol, toRow, toCol);
        }

        public bool CanGroundAttack(UnitData attacker, UnitData defender)
        {
            if (!CanAct(attacker) || defender == null || defender.HitPointsCurrent <= 0
                || _state.OwningArmy(defender) == null || attacker.Owner == defender.Owner || _state.Grid == null
                || !_state.Grid.TryFindPosition(attacker, out int ar, out int ac)
                || !_state.Grid.TryFindPosition(defender, out int dr, out int dc))
                return false;
            return BattleGrid.IsInRange(ar, ac, dr, dc, _state.Grid.AttackRange(attacker));
        }

        internal bool TryMoveUnit(UnitData unit, int fromRow, int fromCol, int toRow, int toCol)
        {
            if (unit == null || _state.Grid == null
                || !_state.Grid.TryFindPosition(unit, out int actualRow, out int actualCol)
                || actualRow != fromRow || actualCol != fromCol
                || !CanMoveUnit(unit, toRow, toCol))
                return false;

            _state.Grid.Set(fromRow, fromCol, null);
            _state.Grid.Set(toRow, toCol, unit);
            Phase = BattleCommandPhase.AwaitingAdvance;
            return true;
        }

        internal bool TrySwapDeployment(int fromRow, int fromCol, int toRow, int toCol,
            int frontRow, int backRow)
        {
            if (Phase != BattleCommandPhase.Deployment || !BattleRules.CanSwap(_state.Grid, fromRow, fromCol, toRow, toCol,
                frontRow, backRow))
                return false;
            _state.Grid.Swap(fromRow, fromCol, toRow, toCol);
            return true;
        }

        // False when the army cannot retreat now (nothing happens).
        internal bool CommitRetreat(ArmyData army)
        {
            if (_state.FinalizationApplied || (Phase != BattleCommandPhase.Deployment && Phase != BattleCommandPhase.RoundReady)
                || _state.RetreatingArmy != null || army == null || army.IsGarrison
                || army.Owner?.IsEliminated == true || (army != _state.Attacker && army != _state.Defender)) return false;
            _state.RetreatingArmy = army;
            return true;
        }

        // `creditedAttacker`: the live body credited in its UnitCombatRecord when `attacker` is a
        // combat copy (ExplosionAttack.Actor); `defenderIsUnit` is false for a structure stand-in.
        public static BattleAttackApplication ResolveStandaloneAttack(UnitData attacker, UnitData defender,
            BattleChallengeRollResult roll, AbilityMagnitudes magnitudes,
            UnitData attackerHero = null, UnitData defenderHero = null, bool completeAttack = true,
            UnitData creditedAttacker = null, bool defenderIsUnit = true)
        {
            ApplyRemainingLuck(attackerHero, defenderHero, roll);
            BattleRules.GroundAttackOutcome outcome = BattleRules.ResolveGroundAttack(
                roll.AttackerTokens, roll.DefenderTokens, attacker, defender, magnitudes, roll.AttackerModifier, roll.DefenderModifier);
            // No grid and no rounds here (air strikes / AA fire): Bodyguard, Counterattack and Drill
            // are tactical-grid skills and never apply; Ionic is already in outcome.Damage.
            var application = new BattleAttackApplication
            {
                Applied = true,
                Outcome = outcome,
                Damage = outcome.Damage,
                Victim = defender,
            };
            if (defender == null)
                return application;

            if (outcome.Damage > 0)
            {
                application.BerserkTriggered = defender.HasAbility(UnitAbilities.Berserk);
                int hitPointsBefore = defender.HitPointsCurrent;
                defender.HitPointsCurrent = Mathf.Max(0, defender.HitPointsCurrent - outcome.Damage);
                UnitCombatRecord.RecordHit(creditedAttacker ?? attacker, defender, hitPointsBefore, defenderIsUnit);
                ChallengeResult.ApplyBerserkOnHit(defender, magnitudes);
            }
            application.DefenderDied = defender.HitPointsCurrent <= 0;
            if (completeAttack) ExplosionAttack.CompleteLauncher(attacker);
            return application;
        }

        // isCounterattack: this attack IS a UnitAbilities.Counterattack answer — never intercepted
        // by a Bodyguard and never answered by another counterattack.
        internal BattleAttackApplication ResolveAndApplyGroundAttack(UnitData attacker, UnitData defender,
            BattleChallengeRollResult roll, UnitData attackerHero = null, UnitData defenderHero = null,
            bool isCounterattack = false)
        {
            return ApplyAttackPlan(PrepareGroundAttack(attacker, defender, roll, attackerHero, defenderHero, isCounterattack));
        }

        // The Bodyguard that would take a hit `attacker` lands on `defender` right now (null: none).
        // The attack popup asks the same question before the roll so its projection matches.
        public UnitData FindInterceptingBodyguard(UnitData attacker, UnitData defender) =>
            BattleRules.FindBodyguard(_state.Grid, defender, attacker,
                u => u.HitPointsCurrent, _reactions);

        // Compatibility fixed-damage command: same action/reaction/launcher lifecycle as rolls.
        internal BattleAttackApplication ApplyGroundAttack(UnitData attacker, UnitData defender, int damage)
        {
            bool counter = Phase == BattleCommandPhase.AwaitingAttack && _attackRequest?.IsCounterattack == true;
            var request = AdmitOrGetAttack(attacker, defender, counter);
            return ApplyAttackPlan(PrepareGroundAttackCore(request, default, null, null, Mathf.Max(0, damage)));
        }

        private BattleAttackApplication ApplyGroundHit(UnitData attacker, UnitData defender, int damage)
        {
            using var mutation = VisionSystem.BeginMutation();
            var application = new BattleAttackApplication { Applied = true, Damage = Mathf.Max(0, damage), Victim = defender };
            if (attacker == null || defender == null)
                return application;

            if (application.Damage > 0)
            {
                application.BerserkTriggered = defender.HasAbility(UnitAbilities.Berserk);
                int hitPointsBefore = defender.HitPointsCurrent;
                defender.HitPointsCurrent = Mathf.Max(0, defender.HitPointsCurrent - application.Damage);
                UnitCombatRecord.RecordHit(attacker, defender, hitPointsBefore);
                ChallengeResult.ApplyBerserkOnHit(defender, _magnitudes);
            }

            application.DefenderDied = defender.HitPointsCurrent <= 0;

            // Collateral is resolved while the primary target still occupies its grid cell.
            ResolveSecondarySkills(attacker, defender, application.Damage, application);

            if (application.DefenderDied)
                application.Removals.Add(RemoveUnit(defender, announceKiller: true));
            else if (BattleSimulationKernel.SuppressesTurn(application.Damage, attacker.Abilities))
            {
                application.Shocked = SkipPendingTurn(defender);
                application.ShockTriggered = application.Shocked;
            }

            return application;
        }

        public bool SkipPendingTurn(UnitData unit)
        {
            if (_state.MutableTurnOrder == null)
                return false;
            int index = _state.MutableTurnOrder.IndexOf(unit);
            if (index <= _state.TurnIndex)
                return false;
            _state.MutableTurnOrder.RemoveAt(index);
            return true;
        }

        public BattleUnitRemoval RemoveUnit(UnitData unit, bool announceKiller, bool deferCarrierCleanup = false)
        {
            using var mutation = VisionSystem.BeginMutation();
            ArmyData deadSide = _state.OwningArmy(unit);
            ArmyData killerSide = _state.OpposingArmy(deadSide);

            if (_state.Grid != null && _state.Grid.TryFindPosition(unit, out int row, out int col))
                _state.Grid.Set(row, col, null);
            ArmyActions.RemoveMember(_state.Attacker, unit, cleanup: false, publish: !deferCarrierCleanup);
            ArmyActions.RemoveMember(_state.Defender, unit, cleanup: false, publish: !deferCarrierCleanup);
            _state.Attacker?.RefreshTransport();
            _state.Defender?.RefreshTransport();
            StealthSystem.OnUnitRemoved(unit, deferCarrierCleanup, deferNotifications: deferCarrierCleanup);

            if (_state.MutableTurnOrder != null)
            {
                int index = _state.MutableTurnOrder.IndexOf(unit);
                if (index >= 0)
                {
                    _state.MutableTurnOrder.RemoveAt(index);
                    if (index <= _state.TurnIndex)
                        _state.TurnIndex--;
                }
            }

            return new BattleUnitRemoval(unit, deadSide, killerSide, announceKiller);
        }

        public BattleEndStatus EvaluateBattleEnd()
        {
            bool attackerAlive = BattleInitiator.IsCombatCapable(_state.Attacker);
            bool defenderAlive = BattleInitiator.IsCombatCapable(_state.Defender);
            return new BattleEndStatus(!(attackerAlive && defenderAlive), attackerAlive, defenderAlive);
        }

        internal BattlePostActionResolution EvaluatePostAction()
        {
            BattleEndStatus status = EvaluateBattleEnd();
            BattleCaptureKillSequence sequence = status.Ended
                ? CreateCaptureKillSequence(status.AttackerAlive, status.DefenderAlive)
                : null;
            return new BattlePostActionResolution(status, sequence);
        }

        internal BattleCaptureKillSequence CreateCaptureKillSequence(
            bool attackerAlive, bool defenderAlive)
        {
            if (_captureSequence != null) return _captureSequence;
            var status = EvaluateBattleEnd();
            // Compatibility flags cannot authorize an early/provisional empty queue.
            if (!status.Ended) return new BattleCaptureKillSequence(_state, null);
            attackerAlive = status.AttackerAlive; defenderAlive = status.DefenderAlive;
            var targets = new List<BattleCaptureKillTarget>();
            foreach ((UnitData hero, ArmyData heroArmy, ArmyData hunterArmy) entry
                in BuildCaptureKillQueue(_state.Attacker, _state.Defender, attackerAlive, defenderAlive))
            {
                targets.Add(new BattleCaptureKillTarget(entry.hero, entry.heroArmy, entry.hunterArmy));
            }
            return _captureSequence = new BattleCaptureKillSequence(_state, targets);
        }

        public static BattleCaptureKillSequence CreateTargetOnlyCaptureKillSequence(
            BattleState state, ArmyData hunterArmy, ArmyData targetArmy)
        {
            if (state?.Engine?._captureSequence != null) return state.Engine._captureSequence;
            var targets = new List<BattleCaptureKillTarget>();
            foreach (UnitData hero in HeroesOnly(targetArmy))
                targets.Add(new BattleCaptureKillTarget(hero, targetArmy, hunterArmy));
            var sequence = new BattleCaptureKillSequence(state, targets);
            if (state?.Engine != null) state.Engine._captureSequence = sequence;
            return sequence;
        }

        public static List<(UnitData hero, ArmyData heroArmy, ArmyData hunterArmy)> BuildCaptureKillQueue(
            ArmyData attacker, ArmyData defender, bool attackerAlive, bool defenderAlive)
        {
            var result = new List<(UnitData hero, ArmyData heroArmy, ArmyData hunterArmy)>();
            if (!attackerAlive && BattleInitiator.IsCombatCapable(defender))
                foreach (UnitData hero in HeroesOnly(attacker))
                    result.Add((hero, attacker, defender));
            if (!defenderAlive && BattleInitiator.IsCombatCapable(attacker))
                foreach (UnitData hero in HeroesOnly(defender))
                    result.Add((hero, defender, attacker));
            return result;
        }

        public static BattleCaptureKillApplication ResolveAndApplyCaptureKill(
            BattleState state, BattleChallengeRollResult roll, UnitData hero, ArmyData heroArmy,
            ArmyData hunterArmy)
        {
            ApplyRemainingLuck(hunterArmy?.Commander, hero, roll);
            CaptureKillOutcome outcome = BattleRules.ResolveCaptureKill(
                roll.AttackerTokens, roll.DefenderTokens, roll.AttackerModifier, roll.DefenderModifier);
            return ApplyCaptureKillOutcome(state, outcome, hero, heroArmy, hunterArmy);
        }

        public static void ApplyRemainingLuck(UnitData attackerHero, UnitData defenderHero,
            BattleChallengeRollResult roll)
        {
            attackerHero?.SetRemainingLuck(roll.AttackerLuckRemaining);
            defenderHero?.SetRemainingLuck(roll.DefenderLuckRemaining);
        }

        public static BattleCaptureKillApplication ApplyCaptureKillOutcome(BattleState state,
            CaptureKillOutcome outcome, UnitData hero, ArmyData heroArmy, ArmyData hunterArmy)
        {
            using var mutation = VisionSystem.BeginMutation();
            CaptureKillOutcome effective = outcome;
            if (effective == CaptureKillOutcome.Escaped && heroArmy != null && heroArmy.IsGarrison)
                effective = CaptureKillOutcome.Captured;

            bool imprisoned = false;
            bool removed = false;
            if (effective == CaptureKillOutcome.Captured)
            {
                imprisoned = TryImprison(state, hero, heroArmy, hunterArmy);
                if (!imprisoned)
                {
                    RemoveHero(state, heroArmy, hero);
                    removed = true;
                    effective = CaptureKillOutcome.Killed;
                }
            }
            else if (effective == CaptureKillOutcome.Killed)
            {
                RemoveHero(state, heroArmy, hero);
                removed = true;
            }

            bool needsRetreat = heroArmy != null && heroArmy.Members.Count > 0
                && !BattleInitiator.IsCombatCapable(heroArmy);
            if (imprisoned) VisionSystem.PublishAfterMutation(HeroImprisoned, hunterArmy, hero);
            return new BattleCaptureKillApplication(outcome, effective, imprisoned, removed, needsRetreat);
        }

        private static string DescribeForLog(ArmyData army) => army == null ? "none"
            : $"{(army.Owner != null ? army.Owner.Nickname : "neutral")}/{army.Name}#{army.Id} "
              + $"[{string.Join(",", System.Linq.Enumerable.Select(army.Members, m => m?.Name))}]";

        internal void CompleteBattle(bool attackerAlive, bool defenderAlive,
            HexSelectionController hexSelectionController)
        {
            if (_battleCompleted || !CanFinalize) return;
            _battleCompleted = true;
            Phase = BattleCommandPhase.Completed;
            RevertTemporaryBattleStats(_state.Attacker, _magnitudes);
            RevertTemporaryBattleStats(_state.Defender, _magnitudes);
            AiMatchStats.RecordBattle(_state.Attacker?.Owner, _state.Defender?.Owner,
                attackerAlive, defenderAlive);
            AiDebugLog.Write($"[BATTLE] ({_state.BattleHex.Q},{_state.BattleHex.R}) finished: attacker "
                + $"{DescribeForLog(_state.Attacker)} {(attackerAlive ? "alive" : "wiped")}; defender "
                + $"{DescribeForLog(_state.Defender)} {(defenderAlive ? "alive" : "wiped")}");

            BattleEncounterCoordinator.Apply(_state, hexSelectionController);
        }

        internal BattleRetreatApplication CompleteRetreat(ArmyData army, ArmyData survivingArmy,
            HexMap map, HexSelectionController hexSelectionController)
        {
            if (_retreatCompleted) return _retreatResult;
            if (Phase != BattleCommandPhase.RetreatReady || army != _state.RetreatingArmy) return default;
            _retreatCompleted = true;
            Phase = BattleCommandPhase.Completed;
            RevertTemporaryBattleStats(army, _magnitudes);
            RevertTemporaryBattleStats(survivingArmy, _magnitudes);
            BattleRetreatApplication result = PerformRetreat(
                _state, army, survivingArmy, map, hexSelectionController);
            AiMatchStats.RecordRetreat(army?.Owner, survivingArmy?.Owner, result.Destroyed);
            AiDebugLog.Write($"[BATTLE] ({_state.BattleHex.Q},{_state.BattleHex.R}) retreat: "
                + $"{DescribeForLog(army)} gave way to {DescribeForLog(survivingArmy)}"
                + (result.Destroyed ? " (destroyed while retreating)" : ""));
            _state.RetreatingArmy = null;
            _retreatResult = result;
            BattleEncounterCoordinator.Apply(_state, hexSelectionController);
            return result;
        }

        public static void RevertTemporaryBattleStats(ArmyData army,
            AbilityMagnitudes? magnitudesOverride = null)
        {
            if (army == null)
                return;
            AbilityMagnitudes magnitudes = magnitudesOverride ?? AbilityMagnitudes.Default;
            foreach (UnitData unit in army.Members)
            {
                if (unit.DrillAttackBonus != 0)
                    RevertDrill(unit);
                if (unit.BerserkStacks <= 0)
                    continue;
                unit.Attack -= unit.BerserkStacks * magnitudes.BerserkAttackGain;
                unit.Defense += unit.BerserkDefenseLost;
                unit.BerserkStacks = 0;
                unit.BerserkDefenseLost = 0;
            }
        }

        public static void RefillArmyLuckAfterBattle(ArmyData army)
        {
            if (army == null)
                return;
            foreach (UnitData unit in army.Members)
                unit.RefillLuckAfterBattle();
        }

        public static BattleEncounterFinalization FinalizeEncounter(BattleState state,
            HexSelectionController hexSelectionController) => BattleEncounterCoordinator.Apply(state, hexSelectionController);

        internal static void PublishFinalization(BattleState state, BattleEncounterFinalization result)
            => VisionSystem.PublishAfterMutation(EncounterFinalized, state, result);

        internal static BattleEncounterFinalization ApplyEncounterResult(BattleState state,
            HexSelectionController hexSelectionController)
        {
            using var mutation = VisionSystem.BeginMutation();
            if (state == null)
                return default;

            RevertTemporaryBattleStats(state.Attacker, state.EncounterMagnitudes);
            RevertTemporaryBattleStats(state.Defender, state.EncounterMagnitudes);
            // Captures, kills and a retreat are all applied by now; summons are excluded anyway.
            state.Combatants.Close();
            bool attackerEmpty = state.Attacker != null && state.Attacker.Members.Count == 0;
            bool defenderEmpty = state.Defender != null && state.Defender.Members.Count == 0;
            if (attackerEmpty != defenderEmpty)
                HandleBuildingOnArmyDefeat(attackerEmpty ? state.Defender : state.Attacker,
                    attackerEmpty ? state.Attacker : state.Defender, hexSelectionController);
            RefillArmyLuckAfterBattle(state.Attacker);
            RefillArmyLuckAfterBattle(state.Defender);

            // Determine which side actually won while battle-only summons still exist. A side may
            // legitimately finish the tactical battle with Hero + summoned combatants: stripping
            // those temporary bodies first would make IsCombatCapable false and lose the winner
            // before continuation/building/event resolution gets a chance to see it.
            HexCoord hex = state.BattleHex;
            bool attackerWonBattle = state.Attacker != null && state.Attacker.Hex.Equals(hex)
                && BattleInitiator.IsCombatCapable(state.Attacker);
            bool defenderWonBattle = state.Defender != null && state.Defender.Hex.Equals(hex)
                && BattleInitiator.IsCombatCapable(state.Defender);

            StripSummonedUnits(state, state.Attacker);
            StripSummonedUnits(state, state.Defender);

            // After stripping, only a real persistent member may carry the army back to the map.
            // Hero + summons therefore preserves the hero army as survivor; summons-only does not.
            bool attackerHere = attackerWonBattle && state.Attacker != null
                && state.Attacker.Hex.Equals(hex) && state.Attacker.Members.Count > 0;
            bool defenderHere = defenderWonBattle && state.Defender != null
                && state.Defender.Hex.Equals(hex) && state.Defender.Members.Count > 0;
            ArmyData survivor = attackerHere != defenderHere
                ? (attackerHere ? state.Attacker : state.Defender)
                : null;

            ArmyData defeatedArmy = survivor == state.Attacker ? state.Defender : state.Attacker;
            if (BattleEncounterCoordinator.DismissLibraryGuardAfterFailedExplore(hex, survivor, defeatedArmy))
            {
                survivor = null;
                attackerHere = defenderHere = false;
            }

            var changedHexes = new HashSet<HexCoord> { hex };
            if (state.Attacker != null)
                changedHexes.Add(state.Attacker.Hex);
            if (state.Defender != null)
                changedHexes.Add(state.Defender.Hex);
            foreach (HexCoord changedHex in changedHexes)
                VisionSystem.NotifyContentChanged(changedHex);

            ArmyActions.DeleteArmyIfEmptied(state.Attacker);
            ArmyActions.DeleteArmyIfEmptied(state.Defender);
            hexSelectionController?.RestackArmiesOn(hex, null);

            var finalization = new BattleEncounterFinalization(survivor, attackerHere, defenderHere);
            return finalization;
        }

        public static BattleEncounterFinalization FinalizeStandaloneCaptureKill(
            ArmyData hunterArmy, ArmyData targetArmy, HexSelectionController hexSelectionController)
        {
            if (hunterArmy == null)
                return default;
            var state = BattleEncounterCoordinator.GetLegacyEncounter(hunterArmy, targetArmy);
            var result = BattleEncounterCoordinator.Apply(state, hexSelectionController);
            return state?.Defender == hunterArmy
                ? new BattleEncounterFinalization(result.Survivor, result.DefenderHere, result.AttackerHere)
                : result;
        }

        public static void HandleBuildingOnArmyDefeat(ArmyData winnerArmy, ArmyData loserArmy,
            HexSelectionController hexSelectionController)
        {
            if (loserArmy == null || loserArmy.Members.Count > 0)
                return;
            BuildingData building = BuildingRegistry.FindAt(loserArmy.Hex);
            if (building == null || building.Owner != loserArmy.Owner)
                return;

            bool otherDefenderRemains = ArmyRegistry.AllAt(loserArmy.Hex)
                .Any(resident => resident != loserArmy && resident.Owner == building.Owner
                    && BattleInitiator.DefendsBuildingAgainst(resident, winnerArmy?.Owner));
            if (!otherDefenderRemains)
                BuildingRegistry.CaptureOrDestroy(building, winnerArmy?.Owner, hexSelectionController);
        }

        public static bool TryFindRetreatDestination(HexMap map, ArmyData army, HexCoord battleHex,
            int battleSeed, out HexCoord destination)
        {
            destination = default;
            if (map == null || army?.Owner == null)
                return false;

            BuildingData battleHexBuilding = BuildingRegistry.FindAt(battleHex);
            bool battleHexIsOwnBarracks = battleHexBuilding != null && battleHexBuilding.Owner == army.Owner
                && battleHexBuilding.HasAbility(UnitAbilities.Barracks);

            HexCoord? target = FindNearestOwnBarracksHex(army.Owner, battleHex, battleHexIsOwnBarracks);
            if (target.HasValue && TryPickNeighborToward(map, army, battleHex, target.Value, out destination))
                return true;

            var options = new List<HexCoord>();
            foreach (HexCoord candidate in HexGridMath.Neighbors(battleHex))
                if (map.CanEnter(candidate, army))
                    options.Add(candidate);
            if (options.Count == 0)
                return false;
            int index = (int)((uint)battleSeed % (uint)options.Count);
            destination = options[index];
            return true;
        }

        public static BattleRetreatApplication PerformRetreat(BattleState state, ArmyData army,
            ArmyData survivingArmy, HexMap map, HexSelectionController hexSelectionController)
        {
            using var mutation = VisionSystem.BeginMutation();
            if (army == null)
                return new BattleRetreatApplication(false, false, default, null);

            HexCoord battleHex = army.Hex;
            StripSummonedUnits(state, army);

            BuildingData defendedBuilding = BuildingRegistry.FindAt(battleHex);
            bool retreatingFromOwnBuilding = defendedBuilding != null && defendedBuilding.Owner == army.Owner;
            bool retreatingFromOwnBase = retreatingFromOwnBuilding && defendedBuilding.IsBase;
            bool wasGarrison = army.IsGarrison;
            PlayerSetupData previousOwner = defendedBuilding?.Owner;

            if (state?.Grid != null)
                foreach (UnitData member in army.Members)
                    if (state.Grid.TryFindPosition(member, out int row, out int col))
                        state.Grid.Set(row, col, null);

            int seed = state?.BattleSeed ?? BuildRetreatSeed(army, battleHex);
            bool relocated = TryFindRetreatDestination(map, army, battleHex, seed, out HexCoord destination);
            List<ArmyData> contactParticipants = null;

            if (relocated)
            {
                if (retreatingFromOwnBase && wasGarrison)
                    army.IsGarrison = false;

                ArmyRegistry.MoveArmy(army, destination);
                hexSelectionController?.RestackArmiesOn(battleHex, null);
                StealthSystem.RunChecksForArrival(army, destination);

                BuildingRegistry.CaptureOrDestroyIfUndefended(destination, army.Owner,
                    hexSelectionController, army);
                hexSelectionController?.RestackArmiesOn(destination, null);

                ArmyData contactedEnemy = DelayedBattleRegistry.IsHexPending(destination)
                    ? null
                    : BattleInitiator.FindDefenderOnArrival(destination, army);
                if (contactedEnemy != null)
                {
                    bool armyCanFight = BattleInitiator.IsCombatCapable(army);
                    bool enemyCanFight = BattleInitiator.IsCombatCapable(contactedEnemy);
                    if (armyCanFight || enemyCanFight)
                    {
                        ArmyData hunter = armyCanFight ? army : contactedEnemy;
                        ArmyData target = armyCanFight ? contactedEnemy : army;
                        contactParticipants = new List<ArmyData> { hunter, target };
                    }
                }
            }
            else
            {
                ArmyActions.ClearMembers(army);
                ArmyActions.DeleteArmyIfEmptied(army);
            }

            if (retreatingFromOwnBuilding)
                TryHandoverOrDestroyVacatedBuilding(battleHex, defendedBuilding, previousOwner,
                    survivingArmy, hexSelectionController);

            BattleEncounterCoordinator.HandleRetreatFromHexEvent(battleHex, army.Owner);

            var application = new BattleRetreatApplication(!relocated, relocated, destination, contactParticipants);
            VisionSystem.PublishAfterMutation(ArmyRetreated, state, army, application);
            return application;
        }

        public static void StripSummonedUnits(BattleState state, ArmyData army)
        {
            using var mutation = VisionSystem.BeginMutation();
            if (army == null)
                return;
            for (int i = army.Members.Count - 1; i >= 0; i--)
            {
                UnitData member = army.Members[i];
                if (!member.IsSummoned)
                    continue;
                if (state?.Grid != null && state.Grid.TryFindPosition(member, out int row, out int col))
                    state.Grid.Set(row, col, null);
                state?.MutableTurnOrder?.Remove(member);
                ArmyActions.RemoveMember(army, member, cleanup: false);
                StealthSystem.OnUnitRemoved(member);
            }
            army.RefreshTransport();
        }

        private bool TryFindFreeDeploymentCell(int frontRow, int backRow, out int row, out int col)
        {
            for (int c = 0; c < BattleGrid.Columns; c++)
                if (_state.Grid.Get(frontRow, c) == null)
                {
                    row = frontRow;
                    col = c;
                    return true;
                }

            for (int c = 0; c < BattleGrid.Columns; c++)
            {
                if (_state.Grid.Get(backRow, c) == null)
                {
                    row = backRow;
                    col = c;
                    return true;
                }
            }

            row = col = -1;
            return false;
        }

        // Resolve the random collateral selection once, while the result popup is being built.
        // Applying the acknowledged hit consumes this same plan, so the displayed skills cannot
        // disagree with a second random selection. No HP, stats or turn order change here.
        public IReadOnlyList<string> PreviewGroundHitEffects(UnitData attacker, UnitData victim, int damage,
            bool isCounterattack = false)
        {
            var effects = new List<string>();
            if (attacker == null || victim == null || damage <= 0) return effects;
            if (_plannedSecondaryTargets == null || _plannedSecondaryAttacker != attacker
                || _plannedSecondaryVictim != victim || _plannedSecondaryDamage != damage)
            {
                _plannedSecondaryAttacker = attacker;
                _plannedSecondaryVictim = victim;
                _plannedSecondaryDamage = damage;
                _plannedSecondaryTargets = SelectSecondarySkills(attacker, victim, damage);
            }
            bool survives = victim.HitPointsCurrent > damage;
            bool pendingTurn = _state.MutableTurnOrder != null
                && _state.MutableTurnOrder.IndexOf(victim) > _state.TurnIndex;
            bool wouldCounter = !isCounterattack && _state.OwningArmy(victim) != _state.RetreatingArmy
                && BattleRules.CanCounterattack(_state.Grid, victim, attacker,
                    victim.HitPointsCurrent - damage, 0);
            if (survives && (pendingTurn || wouldCounter)
                && BattleSimulationKernel.SuppressesTurn(damage, attacker.Abilities))
                effects.Add(UnitAbilities.ShockAttack);
            foreach (var target in _plannedSecondaryTargets)
                if (!effects.Contains(target.Skill)) effects.Add(target.Skill);
            return effects;
        }

        private void ResolveSecondarySkills(UnitData attacker, UnitData defender, int primaryDamage,
            BattleAttackApplication application)
        {
            var targets = _plannedSecondaryTargets != null && _plannedSecondaryAttacker == attacker
                && _plannedSecondaryVictim == defender && _plannedSecondaryDamage == primaryDamage
                    ? _plannedSecondaryTargets : SelectSecondarySkills(attacker, defender, primaryDamage);
            _plannedSecondaryTargets = null;
            _plannedSecondaryAttacker = _plannedSecondaryVictim = null;
            foreach (var target in targets)
                ApplySecondaryHit(attacker, target.Victim, primaryDamage, target.Skill, application);
        }

        private List<(UnitData Victim, string Skill)> SelectSecondarySkills(UnitData attacker,
            UnitData defender, int primaryDamage)
        {
            var targets = new List<(UnitData Victim, string Skill)>();
            if (attacker == null || defender == null || primaryDamage <= 0 || _state.Grid == null)
                return targets;

            bool splash = attacker.HasAbility(UnitAbilities.Splash);
            bool scorcher = attacker.HasAbility(UnitAbilities.Scorcher);
            if (!splash && !scorcher)
                return targets;
            if (!_state.Grid.TryFindPosition(defender, out int row, out int col))
                return targets;

            int half = Mathf.FloorToInt(primaryDamage / 2f);
            if (half <= 0)
                return targets;

            var neighbours = new List<UnitData>();
            int[] dr = { -1, 1, 0, 0 };
            int[] dc = { 0, 0, -1, 1 };
            for (int i = 0; i < 4; i++)
            {
                UnitData unit = _state.Grid.Get(row + dr[i], col + dc[i]);
                if (unit != null && unit != attacker && unit != defender)
                    neighbours.Add(unit);
            }
            if (neighbours.Count == 0)
                return targets;

            List<BattleSimSecondaryTarget> secondaryTargets =
                BattleSimulationKernel.SelectSecondaryTargets(
                    neighbours.Count,
                    i => neighbours[i].TypeTags.Contains(UnitTypeTag.Bio),
                    splash, scorcher, _random);
            foreach (BattleSimSecondaryTarget selected in secondaryTargets)
                targets.Add((neighbours[selected.Index], selected.Skill));
            return targets;
        }

        private void ApplySecondaryHit(UnitData attacker, UnitData victim, int primaryDamage, string skill,
            BattleAttackApplication application)
        {
            int damage = BattleSimulationKernel.SecondaryDamage(
                primaryDamage, victim.Abilities, _magnitudes);

            bool berserkTriggered = damage > 0 && victim.HasAbility(UnitAbilities.Berserk);
            if (damage > 0)
            {
                int hitPointsBefore = victim.HitPointsCurrent;
                victim.HitPointsCurrent = Mathf.Max(0, victim.HitPointsCurrent - damage);
                UnitCombatRecord.RecordHit(attacker, victim, hitPointsBefore);
                ChallengeResult.ApplyBerserkOnHit(victim, _magnitudes);
            }

            bool died = victim.HitPointsCurrent <= 0;
            application.SecondaryHits.Add(new BattleSecondaryHit(victim, damage, died, skill, berserkTriggered));
            if (died)
                application.Removals.Add(RemoveUnit(victim, victim.Owner != attacker.Owner));
        }

        private static List<UnitData> HeroesOnly(ArmyData army) =>
            army?.Members.FindAll(m => m.IsHero) ?? new List<UnitData>();

        private static void RemoveHero(BattleState state, ArmyData army, UnitData hero)
        {
            using var mutation = VisionSystem.BeginMutation();
            if (hero == null)
                return;
            if (state?.Grid != null && state.Grid.TryFindPosition(hero, out int row, out int col))
                state.Grid.Set(row, col, null);
            state?.MutableTurnOrder?.Remove(hero);
            ArmyActions.RemoveMember(army, hero, cleanup: false);
            army?.RefreshTransport();
            StealthSystem.OnUnitRemoved(hero);
        }

        private static bool TryImprison(BattleState state, UnitData hero, ArmyData heroArmy, ArmyData hunterArmy)
        {
            using var mutation = VisionSystem.BeginMutation();
            PlayerSetupData capturer = hunterArmy?.Owner;
            if (hero == null || heroArmy == null || capturer == null
                || !capturer.CitadelHexQ.HasValue || !capturer.CitadelHexR.HasValue)
                return false;

            var citadelHex = new HexCoord(capturer.CitadelHexQ.Value, capturer.CitadelHexR.Value);
            ArmyData prison = ArmyRegistry.AllAt(citadelHex).Find(a => a.IsPrison && a.Owner == capturer);
            if (prison == null)
                return false;

            if (state?.Grid != null && state.Grid.TryFindPosition(hero, out int row, out int col))
                state.Grid.Set(row, col, null);
            state?.MutableTurnOrder?.Remove(hero);
            ArmyActions.ImprisonMember(hero, heroArmy, prison);
            heroArmy.RefreshTransport();
            prison.RefreshTransport();
            VisionSystem.NotifyContentChanged(citadelHex);
            return true;
        }

        private static int BuildRetreatSeed(ArmyData army, HexCoord battleHex)
        {
            unchecked
            {
                int seed = 17;
                seed = seed * 31 + battleHex.Q;
                seed = seed * 31 + battleHex.R;
                seed = seed * 31 + (army?.Id ?? 0);
                return seed;
            }
        }

        private static HexCoord? FindNearestOwnBarracksHex(PlayerSetupData owner, HexCoord from, bool excludeBattleHex)
        {
            HexCoord? best = null;
            int bestDist = int.MaxValue;
            foreach (BuildingData building in BuildingRegistry.AllBuildings())
            {
                if (building.Owner != owner || !building.HasAbility(UnitAbilities.Barracks))
                    continue;
                if (excludeBattleHex && building.Hex.Equals(from))
                    continue;
                int dist = HexGridMath.Distance(from, building.Hex);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = building.Hex;
                }
            }
            return best;
        }

        private static bool TryPickNeighborToward(HexMap map, ArmyData army, HexCoord battleHex, HexCoord target,
            out HexCoord destination)
        {
            destination = default;
            int bestDist = int.MaxValue;
            bool found = false;
            foreach (HexCoord candidate in HexGridMath.Neighbors(battleHex))
            {
                if (!map.CanEnter(candidate, army))
                    continue;
                int dist = HexGridMath.Distance(candidate, target);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    destination = candidate;
                    found = true;
                }
            }
            return found;
        }

        private static void TryHandoverOrDestroyVacatedBuilding(HexCoord battleHex, BuildingData building,
            PlayerSetupData previousOwner, ArmyData survivingArmy, HexSelectionController hexSelectionController)
        {
            if (building == null || survivingArmy == null || survivingArmy.Owner == null
                || survivingArmy.Owner == previousOwner)
                return;
            if (!survivingArmy.Hex.Equals(battleHex) || !BattleInitiator.IsEngageable(survivingArmy))
                return;

            bool otherDefenderRemains = ArmyRegistry.AllAt(battleHex)
                .Any(resident => resident.Owner == previousOwner
                    && BattleInitiator.DefendsBuildingAgainst(resident, survivingArmy.Owner));
            if (!otherDefenderRemains)
                BuildingRegistry.CaptureOrDestroy(building, survivingArmy.Owner, hexSelectionController);
        }
    }
}
