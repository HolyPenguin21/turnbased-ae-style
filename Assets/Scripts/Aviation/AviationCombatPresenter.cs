using System;
using System.Collections;
using System.Collections.Generic;
using Game.Combat;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.UI;
using Game.Units;
using UnityEngine;

namespace Game.Aviation
{
    // Map/UI adapter for aviation combat. Ordinary ground contact and aviation share
    // ArmyController.MoveAlong's per-step resolution; this adapter only presents requests.
    public class AviationCombatPresenter : MonoBehaviour, Game.Setup.IMatchSceneReset
    {
        public static event System.Action<ArmyData> OperationCompleted;
        [SerializeField] private BattleAttackPopupUI attackPopup;
        [SerializeField] private AaChoicePopupUI aaChoicePopup;
        [SerializeField] private HexSelectionController hexSelection;

        // Kept for callers that seed the former headless path. Both adapters now use this source.
        public static System.Random HeadlessRng = new System.Random();
        public sealed class AirStrikeResult : AviationCombatResult { }

        private AviationCombatOperation CreateOperation()
        {
            var operation = new AviationCombatOperation(HeadlessRng,
                magnitudes: attackPopup != null ? attackPopup.Magnitudes : AbilityMagnitudes.Default);
            operation.StrikeCompleted += army => OperationCompleted?.Invoke(army);
            return operation;
        }

        private readonly HashSet<PresentationLifetime> _presentations = new HashSet<PresentationLifetime>();

        public bool HasPendingOperation => _presentations.Count > 0;
        private void OnDisable() => CancelPendingOperations();
        // Online in-place apply (S12).
        public void ResetForSnapshot() => CancelPendingOperations();
        internal void CancelPendingOperations()
        {
            foreach (var presentation in new List<PresentationLifetime>(_presentations)) presentation.Cancel();
        }

        public IEnumerator ResolveStep(ArmyData mover, HexCoord hex, ArmyController.StepResolutionOutcome outcome)
            => Present(CreateOperation().ResolveStep(mover, hex, outcome), outcome);
        public IEnumerator ResolveTurnStartAntiAir(PlayerSetupData owner)
        {
            var operation = CreateOperation();
            var presentationOutcome = new ArmyController.StepResolutionOutcome();
            var presentation = Present(operation.ResolveTurnStartAntiAir(owner), presentationOutcome);
            try { while (presentation.MoveNext()) yield return presentation.Current; }
            finally { (presentation as IDisposable)?.Dispose(); }
            // The turn owner must not confirm/start planning while mandatory AA remains. A
            // cancelled presentation falls back to the same operation's headless policy. Recollect
            // eligible pairs: accepted shots/skips stay committed; a cancelled choice is undecided.
            if (presentationOutcome.StopMovement && GameSession.Stage != MatchSessionStage.Exiting
                && !GameSession.FinalResult.HasValue)
                AviationCombatHeadlessAdapter.Run(operation.ResolveTurnStartAntiAir(owner));
        }

        public IEnumerator ResolveAirStrikeAtCurrentHex(ArmyData airArmy, HexCoord hex,
            AirStrikePolicy policy, AirStrikeResult result = null)
            => Present(CreateOperation().ResolveAirStrikeAtCurrentHex(airArmy, hex, policy,
                result ?? new AirStrikeResult()));

        // Unity can stop a nested movement coroutine without disposing it. The movement owner
        // therefore holds an explicit cancellation callback while this operation is suspended.
        private sealed class PresentationLifetime : IDisposable
        {
            private readonly AviationCombatPresenter _owner;
            private readonly IEnumerator<AviationCombatOperation.Request> _iterator;
            private readonly ArmyController.StepResolutionOutcome _outcome;
            public AviationCombatOperation.ChallengeRequest Challenge;
            public AviationCombatOperation.AaDecisionRequest AaDecision;
            public bool IsCancelled { get; private set; }
            private bool _disposed, _finished;
            public void Finish() => _finished = true;
            public PresentationLifetime(AviationCombatPresenter owner,
                IEnumerator<AviationCombatOperation.Request> iterator, ArmyController.StepResolutionOutcome outcome)
            {
                _owner = owner; _iterator = iterator; _outcome = outcome;
                owner._presentations.Add(this);
                if (outcome != null) outcome.CancelResolution = Cancel;
            }
            public void Cancel()
            {
                if (_disposed) return;
                IsCancelled = true;
                if (_outcome != null) { _outcome.StopMovement = true; _outcome.Cancelled = true; }
                Dispose();
            }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (!_finished)
                {
                    IsCancelled = true;
                    if (_outcome != null) { _outcome.StopMovement = true; _outcome.Cancelled = true; }
                }
                _owner._presentations.Remove(this);
                if (_outcome != null) _outcome.CancelResolution = null;
                AaDecision?.Cancel();
                try { _iterator.Dispose(); }
                finally
                {
                    if (Challenge != null && _owner.attackPopup != null
                        && _owner.attackPopup.PresentsSession(Challenge.Session)) _owner.attackPopup.Hide();
                    if (AaDecision != null && _owner.aaChoicePopup != null) _owner.aaChoicePopup.Hide();
                }
            }
        }

        private IEnumerator Present(IEnumerable<AviationCombatOperation.Request> requests,
            ArmyController.StepResolutionOutcome outcome = null)
        {
            var iterator = requests.GetEnumerator();
            using var lifetime = new PresentationLifetime(this, iterator, outcome);
            AviationCombatOperation.ChallengeRequest previous = null;
            while (!lifetime.IsCancelled && iterator.MoveNext())
            {
                if (previous != null) { hexSelection?.RestackArmiesOn(previous.Hex, null); previous = null; }
                if (iterator.Current is AviationCombatOperation.AaDecisionRequest aa)
                {
                    lifetime.AaDecision = aa;
                    // The AA owner decides, and it is never their own turn here: an AI owner by its policy,
                    // a hotseat human behind the curtain and back, a remote human on their own machine
                    // (PlayerDecisionRouter.Decide; the host closes it, a timeout takes the policy, S13b).
                    // Without a popup in the scene the policy decides for everyone.
                    if (aaChoicePopup != null)
                    {
                        PlayerSetupData owner = aa.Reaction.AaOwner;
                        yield return PlayerDecisionRouter.Decide<bool>(owner, $"Anti-air decision for {owner?.Nickname}",
                            DecisionKind.AntiAirFire,
                            remotePayload: () => AaChoiceView.From(aa.Reaction.AaUnit, aa.Reaction.AirArmy) is AaChoiceView view
                                ? Game.Multiplayer.DecisionPayloads.EncodeAa(view) : null,
                            presentLocally: done => ShowAaPopup(aa, done, lifetime),
                            aiChoice: () => aa.SuggestedFire, decodeRemote: Game.Multiplayer.DecisionPayloads.DecodeBool,
                            onChoice: aa.Complete, cancelled: () => lifetime.IsCancelled);
                        if (!aa.IsCompleted) { lifetime.Cancel(); yield break; }
                    }
                    else aa.Complete(aa.SuggestedFire);
                    lifetime.AaDecision = null;
                }
                else if (iterator.Current is AviationCombatOperation.ChallengeRequest challenge)
                {
                    lifetime.Challenge = challenge;
                    // An interactive challenge of a human who is not at this screen (e.g. an AI
                    // strike on another hotseat human): that human takes the screen for it.
                    PlayerSetupData challengeReturn = null;
                    if (attackPopup != null)
                        yield return PlayerDecisionRouter.TakeScreenFor(PlayerDecisionRouter.EncounterHandoffTarget(new[]
                            { challenge.Attacker?.Owner, challenge.Defender?.Owner }), "Air strike", p => challengeReturn = p);
                    if (lifetime.IsCancelled) yield break;
                    if (attackPopup != null)
                    {
                        attackPopup.Begin(challenge.Attacker, challenge.AttackerHero, challenge.Defender,
                            challenge.DefenderHero, null, null, challenge.Complete,
                            attackerPoolSize: challenge.Session.AttackerPoolSize,
                            defenderPoolSize: challenge.Session.DefenderPoolSize,
                            tacticsCritical: challenge.TacticsCritical, challengeTitle: challenge.Title,
                            session: challenge.Session);
                        yield return new WaitUntil(() => lifetime.IsCancelled || challenge.IsCompleted
                            || challenge.Session.IsCancelled || attackPopup == null
                            || !attackPopup.PresentsSession(challenge.Session));
                        if (challenge.IsCompleted && challengeReturn != null)
                            yield return PlayerDecisionRouter.GiveScreenBack(challengeReturn);
                        if (!challenge.IsCompleted) { lifetime.Cancel(); yield break; }
                    }
                    else AviationCombatHeadlessAdapter.Resolve(challenge);
                    previous = challenge;
                    lifetime.Challenge = null;
                }
            }
            lifetime.Finish();
            if (previous != null) hexSelection?.RestackArmiesOn(previous.Hex, null);
        }

        // The AA popup on this screen until the owner answers or the presentation is cancelled (closing the popup
        // any other way cancels it).
        private IEnumerator ShowAaPopup(AviationCombatOperation.AaDecisionRequest aa, Action<bool> done,
            PresentationLifetime lifetime)
        {
            if (lifetime.IsCancelled || aa.IsCompleted) yield break;
            bool answered = false;
            aaChoicePopup.Show(AaChoiceView.From(aa.Reaction.AaUnit, aa.Reaction.AirArmy),
                onAttack: () => { answered = true; done(true); }, onSkip: () => { answered = true; done(false); },
                onCancelled: lifetime.Cancel);
            yield return new WaitUntil(() => answered || lifetime.IsCancelled
                || aaChoicePopup == null || !aaChoicePopup.IsShowing);
        }

        internal static List<(UnitData, ArmyData)> CollectStrikeTargets(List<ArmyData> armies, PlayerSetupData striker)
            => AviationCombatOperation.CollectStrikeTargets(armies, striker);
        public static bool CanExplosionStrikeAt(ArmyData airArmy, HexCoord hex)
            => AviationCombatOperation.CanExplosionStrikeAt(airArmy, hex);
        public static List<ArmyData> FindAirStrikeTargetsAt(HexCoord hex, PlayerSetupData owner)
            => AviationCombatOperation.FindAirStrikeTargetsAt(hex, owner);
        public static List<ArmyData> FindAirStrikeTargetsAt(HexCoord hex, PlayerSetupData owner, int? exactTargetArmyId)
            => AviationCombatOperation.FindAirStrikeTargetsAt(hex, owner, exactTargetArmyId);
    }
}
