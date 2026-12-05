using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Combat;
using Game.Core;
using Game.Map;
using Game.Units;
using UnityEngine;

namespace Game.UI
{
    // The battle's order lives in BattleFlowDriver; this half of BattleScreenUI is what the driver
    // asks and shows: the input sources of the sides (a person here — clicks, Ready, the round-start
    // popup; the AI — BattleAiInputSource with the screen's pacing) and the presentation of every
    // executed input (IBattleFlowPresenter). Every change to the battle goes through
    // BattleEngine.Execute.
    public partial class BattleScreenUI : IBattleFlowPresenter
    {
        private BattleFlowDriver _flow;
        private Coroutine _flowRoutine;
        private BattleAiInputSource _aiSource;
        private LocalSideSource _localSource;
        private AutomatedSideSource _automatedSource;
        // The person's next action/confirmation, set by a click and handed over by LocalSideSource.
        private BattleInput _pendingLocalInput;
        private ArmyData _confirmRequested;
        // Sides that have answered this round's start (the AI first, then the people, attacker first).
        private readonly HashSet<ArmyData> _roundAnswered = new HashSet<ArmyData>();
        // A blast is being presented (its hits are ApplyAttack inputs too).
        private bool _blastActive;
        // The match ended during a blast: the battle stops where it is (as before S16).
        private bool _flowHalted;
        private bool _huntEncounter;
        private BattleAttackRequest _presentedAttack;
        private BattleCaptureKillChallenge _presentedCapture;

        private bool AiArrangementPending => _battleEngine != null
            && ((IsAutomatedSide(_attacker) && !_battleEngine.IsDeployed(_attacker))
                || (IsAutomatedSide(_defender) && !_battleEngine.IsDeployed(_defender)));

        private IBattleInputSource SourceOf(ArmyData side) =>
            IsInteractiveSide(side) ? (IBattleInputSource)_localSource : _automatedSource;

        private void StartFlow()
        {
            BattleEngine engine = _battleEngine;
            _aiSource = new BattleAiInputSource(engine, map, IsAutomatedSide);
            _aiSource.Thought += ShowArmyThought;
            _localSource = new LocalSideSource(this);
            _automatedSource = new AutomatedSideSource(this, _aiSource);
            _flow = new BattleFlowDriver(engine, SourceOf) { Presenter = this };
            _flowRoutine = StartBattleRoutine(_flow.Run(() => _battleEngine != engine || _flowHalted));
        }

        private void CancelFlow()
        {
            StopBattleRoutine(_flowRoutine);
            _flowRoutine = null;
            if (_aiSource != null) _aiSource.Thought -= ShowArmyThought;
            _aiSource = null;
            _flow = null;
            _localSource = null;
            _automatedSource = null;
            _pendingLocalInput = null;
            _confirmRequested = null;
            _roundAnswered.Clear();
            _blastActive = false;
            _flowHalted = false;
            _huntEncounter = false;
            _hunt = null;
            _presentedAttack = null;
            _presentedCapture = null;
        }

        // ---- The person at this screen ----

        private sealed class LocalSideSource : IBattleInputSource
        {
            private readonly BattleScreenUI _screen;
            public LocalSideSource(BattleScreenUI screen) => _screen = screen;
            public bool Owns(ArmyData side) => _screen.IsInteractiveSide(side);
            public IEnumerator NextInput(ArmyData side, Action<BattleInput> got, Func<bool> cancelled)
                => _screen.LocalInput(side, got, cancelled);
        }

        private IEnumerator LocalInput(ArmyData side, Action<BattleInput> got, Func<bool> cancelled)
        {
            BattleEngine engine = _battleEngine;
            bool defenderSide = side == _defender;
            if (engine.Phase == BattleCommandPhase.Deployment && !engine.IsDeployed(side))
            {
                if (!HasInteractiveParticipant || arrangePopup == null)
                {
                    got(new BattleInput(BattleInputKind.ConfirmArrangement) { DefenderSide = defenderSide });
                    yield break;
                }
                // Human-vs-human: the second side arranges on the same screen once the first is ready (D3).
                if (IsHumanVsHuman && side == _secondLocalArmy)
                {
                    while (!engine.IsDeployed(_attacker)) { if (cancelled()) yield break; yield return null; }
                    _secondSideArranged = true;
                    SetLocalSide(_secondLocalArmy);
                    _arrangeInteractive = false;
                    if (readyButton != null) readyButton.interactable = false;
                    ShowUnitDetail(null);
                    RefreshGrid();
                    arrangePopup.Show(BeginArrangement);
                }
                while (_confirmRequested != side) { if (cancelled()) yield break; yield return null; }
                _confirmRequested = null;
                got(new BattleInput(BattleInputKind.ConfirmArrangement) { DefenderSide = defenderSide, Flag = true });
                yield break;
            }
            if (engine.Phase == BattleCommandPhase.Deployment || engine.Phase == BattleCommandPhase.RoundReady)
            {
                try
                {
                    // The AI sides decide first, so the prompt can show their retreat; then the people, attacker first.
                    while (AutomatedSides().Any(s => !_roundAnswered.Contains(s))) { if (cancelled()) yield break; yield return null; }
                    if (IsHumanVsHuman && side == _secondLocalArmy)
                    {
                        while (!_roundAnswered.Contains(_attacker)) { if (cancelled()) yield break; yield return null; }
                        if (_retreatingArmy != null) yield break;
                    }
                    if (!HasInteractiveParticipant || roundStartPopup == null) yield break;
                    SetLocalSide(side);
                    // Garrisons never retreat; only one side retreats per round.
                    bool canRetreat = !_localArmy.IsGarrison && _retreatingArmy == null
                        && (_localArmy.Owner == null || !_localArmy.Owner.IsEliminated);
                    bool answered = false, retreat = false;
                    roundStartPopup.Show(_round, _grid, _attacker, _defender,
                        ResolveCatalog(_attacker?.Owner)?.logo, ResolveCatalog(_defender?.Owner)?.logo,
                        canRetreat, () => answered = true, () =>
                        {
                            if (_localArmy.IsGarrison) return;
                            retreat = answered = true;
                        },
                        _retreatingArmy != _localArmy ? _retreatingArmy?.Name : null,
                        unchecked(_battleSeed * 31 + _round));
                    while (!answered) { if (cancelled()) yield break; yield return null; }
                    if (retreat) got(new BattleInput(BattleInputKind.Retreat) { DefenderSide = defenderSide });
                }
                finally { _roundAnswered.Add(side); }
                yield break;
            }
            while (_pendingLocalInput == null) { if (cancelled()) yield break; yield return null; }
            BattleInput input = _pendingLocalInput;
            if (input.Kind == BattleInputKind.MoveUnit && _grid.TryFindPosition(engine.CurrentActor, out int fromRow, out int fromCol))
                yield return AnimateMove(fromRow, fromCol, input.Row, input.Col);
            _pendingLocalInput = null;
            got(input);
        }

        private IEnumerable<ArmyData> AutomatedSides()
        {
            if (IsAutomatedSide(_attacker)) yield return _attacker;
            if (IsAutomatedSide(_defender)) yield return _defender;
        }

        // A click of the person whose unit is up: handed to the driver on its next frame.
        private void RequestLocalAction(BattleInput input)
        {
            if (_pendingLocalInput != null || !IsHumanAction(_currentActingUnit)
                || _battleEngine?.CurrentActor != _currentActingUnit) return;
            _pendingLocalInput = input;
        }

        // ---- The AI here (and a person's side under Fast Resolve) ----

        private sealed class AutomatedSideSource : IBattleInputSource
        {
            private readonly BattleScreenUI _screen;
            private readonly BattleAiInputSource _ai;
            public AutomatedSideSource(BattleScreenUI screen, BattleAiInputSource ai) { _screen = screen; _ai = ai; }
            public bool Owns(ArmyData side) => _ai.Owns(side);
            public IEnumerator NextInput(ArmyData side, Action<BattleInput> got, Func<bool> cancelled)
                => _screen.AutomatedInput(_ai, side, got, cancelled);
        }

        private IEnumerator AutomatedInput(BattleAiInputSource ai, ArmyData side, Action<BattleInput> got, Func<bool> cancelled)
        {
            BattleEngine engine = _battleEngine;
            if (engine.Phase == BattleCommandPhase.Deployment && !engine.IsDeployed(side))
            {
                // Let the screen/popup render before the first projection; the defender's layout is
                // searched after the attacker's, as one search at a time.
                yield return null;
                while (side == _defender && IsAutomatedSide(_attacker) && !engine.IsDeployed(_attacker))
                { if (cancelled()) yield break; yield return null; }
                yield return ai.NextInput(side, got, cancelled);
                yield break;
            }
            if (engine.Phase == BattleCommandPhase.Deployment || engine.Phase == BattleCommandPhase.RoundReady)
            {
                try { yield return ai.NextInput(side, got, cancelled); }
                finally { _roundAnswered.Add(side); }
                yield break;
            }
            // Pacing: a beat before the opponent of a person acts; a fight with no person in it
            // spreads its actions over frames (no hitch for the waiting player); Fast Resolve and an
            // off-screen fight pack actions into a frame budget.
            if (HasInteractiveParticipant && aiActionDelay > 0f)
                yield return new WaitForSeconds(aiActionDelay);
            else if (_localArmy == null && !_presentationSuppressed && unpacedActionInterval > 0f)
                yield return new WaitForSeconds(unpacedActionInterval);
            else if (_unpacedBattleFrameStart < 0f
                || Time.realtimeSinceStartup - _unpacedBattleFrameStart >= UnpacedBattleFrameBudgetSeconds)
            {
                if (_unpacedBattleFrameStart >= 0f)
                    yield return null;
                _unpacedBattleFrameStart = Time.realtimeSinceStartup;
            }
            UnitData actor = engine.CurrentActor;
            if (_grid == null || actor == null || actor != _currentActingUnit || cancelled())
                yield break;
            BattleInput chosen = null;
            yield return ai.NextInput(side, i => chosen = i, cancelled);
            if (chosen == null) yield break;
            if (chosen.Kind == BattleInputKind.MoveUnit && _grid.TryFindPosition(actor, out int fromRow, out int fromCol))
                yield return AnimateMove(fromRow, fromCol, chosen.Row, chosen.Col);
            got(chosen);
        }

        // ---- What the battle shows ----

        IEnumerator IBattleFlowPresenter.BeforeRound()
        {
            BattleDebugLog.BeginRound(_round);
            _roundAnswered.Clear();
            // Human-vs-human: each side gets its own round-start prompt, attacker first.
            if (IsHumanVsHuman) SetLocalSide(_attacker);
            if (HasInteractiveParticipant && roundStartPopup != null) RefreshGrid();
            return null;
        }

        IEnumerator IBattleFlowPresenter.PlayChallenge(BattleInput opening, BattleInputResult opened)
        {
            switch (opened.Payload)
            {
                case BattleAttackRequest request: return PlayAttackChallenge(request);
                case BattleExplosionChallenge blast:
                    return ExplosionAttackPresenter.PlayTarget(blast, _presentationSuppressed ? null : attackPopup,
                        _fastResolve, BattleGone());
                case BattleCaptureKillChallenge capture: return PlayCaptureKillChallenge(capture);
                default: return null;
            }
        }

        private Func<bool> BattleGone()
        {
            BattleEngine engine = _battleEngine;
            return () => _battleEngine != engine;
        }

        private IEnumerator PlayAttackChallenge(BattleAttackRequest request)
        {
            _presentedAttack = request;
            if (_presentationSuppressed || attackPopup == null)
            {
                // Off-screen fight: the popup's own headless equivalent (roll, AI Luck/tactic decisions, accept).
                request.Session.ResolveHeadless(request.Interceptor);
                yield break;
            }
            BattleEngine engine = _battleEngine;
            Func<bool> gone = BattleGone();
            bool resolved = false;
            UnitData attacker = request.Attacker, defender = request.Target;
            // Heroes on the tactical grid are ordinary attack targets. Their base defense pool is
            // LuckMax; Capture/Kill remains a separate post-combat/hero-only encounter mechanic.
            attackPopup.Begin(attacker, request.AttackerHero, defender, request.DefenderHero,
                ResolveCatalog(attacker.Owner)?.logo, ResolveCatalog(defender.Owner)?.logo,
                _ => resolved = true,
                ShowAiThought, request.DefenderIsRetreating,
                request.Defense.TerrainBonus, request.Defense.ConstructionBonus,
                automateHumanSides: _fastResolve,
                interceptor: request.Interceptor, isCounterattack: request.IsCounterattack, tacticsCritical: request.Session.TacticsCritical,
                groundHitEffects: (victim, damage) =>
                    engine.PreviewGroundHitEffects(attacker, victim, damage, request.IsCounterattack),
                groundAttackPlan: _ => engine.PreviewAttack(request),
                session: request.Session);
            while (!resolved && !gone()) yield return null;
        }

        private IEnumerator PlayCaptureKillChallenge(BattleCaptureKillChallenge capture)
        {
            _presentedCapture = capture;
            BattleCaptureKillTarget next = capture.Target;
            if (_presentationSuppressed || attackPopup == null)
            {
                // One frame first, so an off-screen hero-only encounter still completes after
                // ShowEncounter returns, like the presented one.
                yield return null;
                capture.Session.ResolveHeadless();
                yield break;
            }
            Func<bool> gone = BattleGone();
            bool resolved = false;
            // A hero-only hunt never activates panelRoot, where the thoughts panel lives.
            attackPopup.BeginCaptureKill(next.HunterArmy, next.Hero,
                ResolveCatalog(next.HunterArmy?.Owner)?.logo, ResolveCatalog(next.Hero?.Owner)?.logo,
                _ =>
                {
                    resolved = true;
                    if (_huntEncounter) PumpHunt();
                },
                _huntEncounter ? null : ShowAiThought, automateHumanSides: _fastResolve, session: capture.Session);
            while (!resolved && !gone()) yield return null;
        }

        IEnumerator IBattleFlowPresenter.Present(BattleInput input, BattleInputResult result)
        {
            switch (input.Kind)
            {
                case BattleInputKind.SpawnSummons:
                {
                    var summons = (BattleSummonApplication)result.Payload;
                    ArmyData army = input.DefenderSide ? _defender : _attacker;
                    if (summons.Summoners > 0)
                        BattleDebugLog.Write($"[RaiseTheRots] {army?.Name}: {summons.Summoners} summoner(s) x{attackPopup?.RaiseTheRotsUnitsPerSummoner} " +
                            $"-> {summons.Spawned}/{summons.Requested} \"{attackPopup?.RaiseTheRotsCard?.displayName}\" conjured");
                    if (summons.Spawned > 0) RefreshGrid();
                    return null;
                }
                case BattleInputKind.SwapDeployment:
                    RefreshGrid();
                    return null;
                case BattleInputKind.ConfirmArrangement:
                    OnSideDeployed();
                    return null;
                case BattleInputKind.StartRound:
                    RefreshTurnOrder();
                    return null;
                case BattleInputKind.AdvanceTurn:
                    switch ((BattleTurnAdvance)result.Payload)
                    {
                        case BattleTurnAdvance.NextUnit: RefreshTurnOrder(); break;
                        case BattleTurnAdvance.ResolveRetreat: RefreshGrid(); break;
                    }
                    return null;
                case BattleInputKind.Attack:
                {
                    var request = (BattleAttackRequest)result.Payload;
                    if (input.Flag)
                    {
                        RefreshGrid();
                        BattleDebugLog.Write($"[Counterattack] {request.Attacker.Name} -> {request.Target?.Name}");
                    }
                    return null;
                }
                case BattleInputKind.ExplosionBegin:
                    _blastActive = true;
                    _isPresentingAttack = true;
                    if (passButton != null) passButton.interactable = false;
                    return null;
                case BattleInputKind.ApplyAttack:
                    return _blastActive ? PresentBlastHit((BattleAttackApplication)result.Payload)
                        : PresentGroundHit((BattleAttackApplication)result.Payload);
                case BattleInputKind.ExplosionComplete:
                    _blastActive = false;
                    _isPresentingAttack = false;
                    if (GameSession.FinalResult.HasValue) { _flowHalted = true; return null; }
                    // Complete() can remove the spent single-use launcher after the last hit.
                    PlayDestroyedCardEffects();
                    if (((BattlePostActionResolution)result.Payload).Ended) RefreshGrid();
                    return null;
                case BattleInputKind.ApplyCaptureKill:
                {
                    var step = (BattleCaptureKillStep)result.Payload;
                    if (step.Application.EffectiveOutcome == CaptureKillOutcome.Killed)
                        PlayDestroyedCardEffects(_presentedCapture?.Target.Hero);
                    RefreshGrid();
                    if (step.Retreat.ContactParticipants != null)
                        _pendingRetreatContacts.Enqueue((step.Retreat.Destination, step.Retreat.ContactParticipants));
                    return null;
                }
                case BattleInputKind.CompleteRetreat:
                    PresentRetreat(input.DefenderSide ? _defender : _attacker, (BattleRetreatApplication)result.Payload);
                    return null;
                case BattleInputKind.CompleteBattle:
                {
                    var status = (BattleEndStatus)result.Payload;
                    FinishBattleEnd(status.AttackerAlive, status.DefenderAlive);
                    return null;
                }
                default:
                    return null;
            }
        }

        // A side finished its layout: the person's Ready button waits for the AI's layout; once every
        // side here is deployed the screen leaves the Arrangement chrome.
        private void OnSideDeployed()
        {
            if (!_arranging) return;
            if (readyButton != null) readyButton.interactable = _arrangeInteractive && !AiArrangementPending;
            if (!_battleEngine.IsDeployed(_attacker) || !_battleEngine.IsDeployed(_defender)) return;
            _arranging = false;
            if (readyButton != null)
                readyButton.gameObject.SetActive(false);
            if (passButton != null)
                passButton.gameObject.SetActive(true);
        }

        // A surviving AI-controlled target reacts after the engine has applied the hit; then every
        // Splash/Scorcher side-hit result is acknowledged before the effects start.
        private IEnumerator PresentGroundHit(BattleAttackApplication application)
        {
            BattleAttackRequest request = _presentedAttack;
            UnitData attacker = request?.Attacker;
            UnitData victim = application.Victim ?? request?.Target;
            if (_presentationSuppressed && request?.Session != null)
                BattleDebugLog.Write($"[ResolveDiag] offscreen {attacker?.Name} -> {request.Target?.Name}: " +
                    $"attacker={BattleDebugLog.TokenString(request.Session.AttackerTokens)} " +
                    $"defender={BattleDebugLog.TokenString(request.Session.DefenderTokens)} " +
                    $"victim={application.Victim?.Name} damage={application.Damage}");

            foreach (BattleUnitRemoval removal in application.Removals)
                ShowUnitRemovalThought(removal);
            if (!application.DefenderDied && application.Damage > 0
                && victim != null && victim.Owner != null && !victim.Owner.IsHuman)
            {
                bool major = victim.HitPointsMax > 0
                    && victim.HitPointsCurrent <= victim.HitPointsMax / 3f;
                ShowArmyThought(_battleState?.OwningArmy(victim),
                    major ? AiThoughtCategory.DamageTakenMajor : AiThoughtCategory.DamageTakenMinor,
                    attacker?.Name);
            }
            var secondary = application.SecondaryHits;
            foreach (BattleSecondaryHit hit in secondary)
                BattleDebugLog.Write($"[SplashDiag] {hit.Skill}: {attacker?.Name} -> {hit.Victim?.Name} " +
                    $"dealt={hit.Damage} hpAfter={hit.Victim?.HitPointsCurrent}/{hit.Victim?.HitPointsMax} died={hit.Died}");

            _isPresentingAttack = true;
            if (passButton != null) passButton.interactable = false;
            bool acknowledged = secondary.Count == 0;
            if (!acknowledged) ShowSecondaryResultsThen(attacker, secondary, () => acknowledged = true);
            while (!acknowledged) yield return null;
            // Acknowledge every result first, then start effects; keep the original cells until
            // their effect rectangles have been captured.
            _isPresentingAttack = false;
            StartAttackPresentation(application);
            if (application.PostAction.Ended) RefreshGrid();
        }

        private IEnumerator PresentBlastHit(BattleAttackApplication application)
        {
            foreach (var removal in application.Removals) ShowUnitRemovalThought(removal);
            yield return PresentExplosionHit(application);
        }
    }
}
