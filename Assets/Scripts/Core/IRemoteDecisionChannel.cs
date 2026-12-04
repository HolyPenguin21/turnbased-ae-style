namespace Game.Core
{
    // Where a decision was asked (Protocol.md §3.5): the host checks it against its own state before forwarding the
    // request. LeaseId: the requester's active lease; null outside a lease (the initiative purchase, the host's own turn).
    public struct DecisionContext
    {
        public int Round;
        public Game.Turns.StrategicTurnPhase Phase;
        public string LeaseId;
    }

    // How the host closed a remote decision. Only Answered carries the owner's choice; TimedOut and OwnerReplacedByAi
    // take the AI policy; Cancelled takes no game action at all.
    public enum RemoteDecisionOutcome { Answered, TimedOut, Cancelled, OwnerReplacedByAi }

    // How a decision of a remote human reaches their machine (the bridge implements it, S13b); null offline.
    public interface IRemoteDecisionChannel
    {
        bool IsAvailable { get; }

        // Asks the owner and ends once the host closed the decision: `closed` gets the outcome and, for Answered, the
        // owner's choice. `cancelled()` turning true withdraws the request and ends with Cancelled.
        System.Collections.IEnumerator Request(DecisionKind kind, Game.Players.PlayerSetupData owner, DecisionContext context,
            byte[] payload, float timeoutSeconds, System.Action<RemoteDecisionOutcome, byte[]> closed, System.Func<bool> cancelled);
    }
}
