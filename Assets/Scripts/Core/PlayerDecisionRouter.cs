using System;
using Game.Players;

namespace Game.Core
{
    public enum DecisionRoute
    {
        // The AI policy decides (SuggestedFire, ChooseAiTactic, ...).
        Ai,
        // The owner already holds this screen: show the decision UI right away.
        Immediate,
        // Another local human holds the screen: curtain to the owner, decide, curtain back.
        Handoff,
        // A human at another machine decides (online): asked over IRemoteDecisionChannel, the host closes it (S13b).
        Remote,
    }

    // Single point for "player X must decide D while it may not be X's screen". Pure routing
    // here; the curtain itself is presentation (GameTurnController registers it as IDecisionHandoff).
    // A RemoteHuman decides on their own machine (Remote route); their screen is never taken here.
    public static class PlayerDecisionRouter
    {
        public static DecisionRoute Route(PlayerSetupData owner) => Route(owner, LocalSeat.Current);

        public static DecisionRoute Route(PlayerSetupData owner, PlayerSetupData seat)
        {
            if (owner == null || owner.Control == PlayerControl.Ai) return DecisionRoute.Ai;
            if (owner.Control == PlayerControl.RemoteHuman) return DecisionRoute.Remote;
            // No seat at all (curtain up, or a screen that never seated anyone): the owner must
            // still take the screen first, otherwise the decision would show on an open map.
            return ReferenceEquals(owner, seat) ? DecisionRoute.Immediate : DecisionRoute.Handoff;
        }

        // An interactive encounter (battle, challenge) between these owners: the local human who
        // must hold the screen first, or null when the seat already takes part (owner decision
        // D3: a human-vs-human fight is open, both sides on one screen) or no local human takes
        // part (a remote human is never handed this screen).
        public static PlayerSetupData EncounterHandoffTarget(System.Collections.Generic.IEnumerable<PlayerSetupData> owners)
            => EncounterHandoffTarget(owners, LocalSeat.Current);

        public static PlayerSetupData EncounterHandoffTarget(System.Collections.Generic.IEnumerable<PlayerSetupData> owners, PlayerSetupData seat)
        {
            PlayerSetupData first = null;
            if (owners == null) return null;
            foreach (var owner in owners)
            {
                if (owner == null || !owner.IsHuman) continue;
                if (seat != null && ReferenceEquals(owner, seat)) return null;
                if (owner.Control == PlayerControl.RemoteHuman) continue;
                if (first == null) first = owner;
            }
            return first;
        }

        // Presentation hook, set by the turn controller of the running match.
        public static IDecisionHandoff Handoff { get; set; }

        // Network hook for Remote decisions, set by the bridge (S13b); null offline.
        public static IRemoteDecisionChannel Remote { get; set; }

        // How long a connected owner has to answer before the host closes the decision TimedOut (Protocol.md §3.9).
        public const float RemoteTimeoutSeconds = 60f;

        // The requester's round, phase and lease, from the match's turn authority (online only).
        private static DecisionContext CurrentContext() =>
            Game.Turns.TurnAuthoritySlot.Current?.CurrentDecisionContext ?? default;

        // Coroutine helper: take the screen for `owner` when the route says so (Handoff only; an
        // Immediate, Ai or Remote route does nothing). `returnTo` receives the player to give the
        // screen back to afterwards (null = nothing to return).
        public static System.Collections.IEnumerator TakeScreenFor(PlayerSetupData owner, string reason, Action<PlayerSetupData> returnTo)
        {
            if (owner == null || Handoff == null || Route(owner) != DecisionRoute.Handoff) yield break;
            PlayerSetupData previous = null;
            yield return Handoff.HandTo(owner, reason, p => previous = p);
            if (!ReferenceEquals(previous, owner)) returnTo?.Invoke(previous);
        }

        public static System.Collections.IEnumerator GiveScreenBack(PlayerSetupData player)
        {
            if (player == null || Handoff == null) yield break;
            yield return Handoff.ReturnTo(player);
        }

        // One decision of `owner`, one path for every route: the AI policy, the owner's own screen, the hotseat
        // curtain to the owner and back, and (S13b) the owner's machine. `onChoice` runs at most once, and never
        // after `cancelled()` turned true: a cancelled decision takes no game action and shows nothing more (no
        // curtain back either; the canceller — exit, match end, in-place apply — owns the screen from then on).
        // `presentLocally` shows the decision on this screen and ends when its callback is given the choice or the
        // decision is cancelled. `returnScreen` false keeps the screen with the owner after a hotseat curtain (a
        // series of decisions whose next step curtains the screen itself, e.g. the initiative purchases).
        // `kind`, `remotePayload` and `decodeRemote` are the network side (S13b): a remote owner is asked through
        // `Remote`, and only the host's close counts — Answered gives the owner's choice, TimedOut and OwnerReplacedByAi
        // the AI policy, Cancelled nothing. Without a channel (offline) or without a payload (none to send, or nothing to
        // show the owner) the AI policy decides; so does an answer that cannot be read.
        public static System.Collections.IEnumerator Decide<TChoice>(
            PlayerSetupData owner, string handoffReason,
            DecisionKind kind,
            Func<byte[]> remotePayload,
            Func<Action<TChoice>, System.Collections.IEnumerator> presentLocally,
            Func<TChoice> aiChoice,
            Func<byte[], TChoice> decodeRemote,
            Action<TChoice> onChoice,
            Func<bool> cancelled,
            bool returnScreen = true)
        {
            if (cancelled()) yield break;
            switch (Route(owner))
            {
                case DecisionRoute.Ai:
                    onChoice(aiChoice());
                    yield break;
                case DecisionRoute.Remote:
                {
                    IRemoteDecisionChannel remote = Remote;
                    byte[] payload = remote != null && remote.IsAvailable && decodeRemote != null ? remotePayload?.Invoke() : null;
                    if (payload == null)
                    {
                        onChoice(aiChoice());
                        yield break;
                    }
                    RemoteDecisionOutcome outcome = RemoteDecisionOutcome.Cancelled; byte[] answer = null;
                    yield return remote.Request(kind, owner, CurrentContext(), payload, RemoteTimeoutSeconds,
                        (o, b) => { outcome = o; answer = b; }, cancelled);
                    if (cancelled()) yield break;
                    switch (outcome)
                    {
                        case RemoteDecisionOutcome.Answered:
                        {
                            TChoice choice;
                            try { choice = decodeRemote(answer); }
                            catch (Exception ex)
                            {
                                // A malformed answer is no answer: the AI policy decides, as after a timeout.
                                UnityEngine.Debug.LogWarning("[MP] Remote decision answer unreadable: " + ex.Message);
                                choice = aiChoice();
                            }
                            onChoice(choice);
                            break;
                        }
                        case RemoteDecisionOutcome.TimedOut:
                        case RemoteDecisionOutcome.OwnerReplacedByAi: onChoice(aiChoice()); break;
                        case RemoteDecisionOutcome.Cancelled: break;   // no game action
                    }
                    yield break;
                }
                case DecisionRoute.Immediate:
                {
                    bool done = false; TChoice choice = default;
                    yield return presentLocally(c => { if (done) return; choice = c; done = true; });
                    if (done && !cancelled()) onChoice(choice);
                    yield break;
                }
                case DecisionRoute.Handoff:
                {
                    PlayerSetupData returnTo = null;
                    yield return TakeScreenFor(owner, handoffReason, p => returnTo = p);
                    if (cancelled()) yield break;
                    bool done = false; TChoice choice = default;
                    yield return presentLocally(c => { if (done) return; choice = c; done = true; });
                    if (!done || cancelled()) yield break;
                    if (returnScreen && returnTo != null) yield return GiveScreenBack(returnTo);
                    if (!cancelled()) onChoice(choice);
                    yield break;
                }
            }
        }
    }

    // What a routed decision is about. The network bridge (S13b) maps it to its message; declared once, here.
    public enum DecisionKind { AntiAirFire, InitiativePurchase, Acknowledge }

    public interface IDecisionHandoff
    {
        // Covers the screen, asks `owner` to take it, seats them. Completes when confirmed.
        // Returns the player to hand the screen back to (may be null).
        System.Collections.IEnumerator HandTo(PlayerSetupData owner, string reason, Action<PlayerSetupData> previousSeat);
        // Covers the screen and gives it back to `player` (no-op when null or already seated).
        System.Collections.IEnumerator ReturnTo(PlayerSetupData player);
    }
}
