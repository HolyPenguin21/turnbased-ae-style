using System;
using System.Collections.Generic;
using Game.Net;
using Game.Turns;
using UnityEngine;

namespace Game.Multiplayer
{
    public enum DecisionState { Open, Answered, TimedOut, Cancelled, OwnerReplacedByAi }

    // The host's state at the moment a request is checked (Protocol.md §3.5).
    public struct DecisionContextCheck
    {
        public int Round;
        public StrategicTurnPhase HostPhase;
        public string ActiveLeaseId;
    }

    // The host's registry of open decisions (Protocol.md §3.5): the only place a decision reaches its final state. Each
    // decision is closed once (DecisionClosed to the requester and the owner); whatever comes after — a late answer, a
    // cancel after the answer, a second timeout — is logged and ignored; only the requester's repeat of a closed request
    // gets the same close again (ClosedAgain). Pure state: the channel sends what it raises.
    public sealed class DecisionArbiter
    {
        // A connected owner's time to answer (Protocol.md §3.9). The deadline is the host's: the requester's clock may differ.
        public const long TimeoutMs = 60_000;

        private sealed class Entry
        {
            public DecisionRequest Request;
            public NetPeerId Requester, Owner;
            public long DeadlineMs;
            public DecisionState State;
            public DecisionClosed Close;   // what was sent when it closed (repeated to a requester that asks again)
        }

        private readonly Func<long> clockMs;
        private readonly Func<DecisionContextCheck> currentContext;
        private readonly Func<string, NetPeerId> peerOf;
        // Closed entries stay: a late message about them is recognised and ignored.
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

        // peerOf: the owner's connection by player id (NetMatchContext.PeerOf; owner decision 2026-12-04).
        public DecisionArbiter(Func<long> clockMs, Func<DecisionContextCheck> currentContext, Func<string, NetPeerId> peerOf)
        {
            this.clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
            this.currentContext = currentContext ?? throw new ArgumentNullException(nameof(currentContext));
            this.peerOf = peerOf ?? throw new ArgumentNullException(nameof(peerOf));
        }

        // A request passed its check and is open: forward it to the owner (its DeadlineUtcMs is the host's deadline).
        public event Action<DecisionRequest, NetPeerId /*requester*/, NetPeerId /*owner*/> Opened;
        public event Action<DecisionClosed, NetPeerId /*requester*/, NetPeerId /*owner*/> Closed;
        // The requester asked again for a decision that is already closed (its DecisionClosed was lost while it was away):
        // the same close, to the requester only.
        public event Action<DecisionClosed, NetPeerId /*requester*/> ClosedAgain;

        public DecisionState? StateOf(string decisionId) =>
            decisionId != null && entries.TryGetValue(decisionId, out Entry e) ? e.State : (DecisionState?)null;

        public void Open(DecisionRequest r, NetPeerId requester)
        {
            if (r == null || string.IsNullOrEmpty(r.DecisionId))
            {
                Debug.LogWarning("[MP] Decision request ignored: empty id");
                return;
            }
            // A known id: the requester's repeat after a return (S18b) gets the close it missed; one still open waits for its
            // owner; anyone else's is ignored. The decision is never opened twice.
            if (entries.TryGetValue(r.DecisionId, out Entry known))
            {
                if (requester == known.Requester && known.Close != null) ClosedAgain?.Invoke(known.Close, known.Requester);
                else Debug.Log("[MP] Decision request " + r.DecisionId + " from " + requester + " ignored: "
                    + (requester == known.Requester ? "still open" : "known"));
                return;
            }
            var e = new Entry
            {
                Request = r, Requester = requester, Owner = peerOf(r.OwnerPlayerId),
                DeadlineMs = clockMs() + TimeoutMs, State = DecisionState.Open,
            };
            r.DeadlineUtcMs = e.DeadlineMs;
            entries.Add(r.DecisionId, e);
            if (!IsCurrent(r.Context, currentContext()))
            {
                Debug.Log("[MP] Decision " + r.DecisionId + " cancelled: stale context");
                Close(e, DecisionOutcome.Cancelled, null);
                return;
            }
            Opened?.Invoke(r, e.Requester, e.Owner);
        }

        public void OnResponse(DecisionResponse r, NetPeerId from)
        {
            if (r == null || !TryOpen(r.DecisionId, out Entry e) || from != e.Owner)
            {
                Debug.Log("[MP] Decision response ignored: " + (r?.DecisionId ?? "null") + " from " + from);
                return;
            }
            Close(e, DecisionOutcome.Answered, r.ChoicePayload);
        }

        public void OnCancelled(string decisionId, NetPeerId from)
        {
            if (!TryOpen(decisionId, out Entry e) || from != e.Requester)
            {
                Debug.Log("[MP] Decision cancel ignored: " + (decisionId ?? "null") + " from " + from);
                return;
            }
            Close(e, DecisionOutcome.Cancelled, null);
        }

        public void Tick(long nowMs)
        {
            foreach (Entry e in OpenEntries())
                if (nowMs > e.DeadlineMs) Close(e, DecisionOutcome.TimedOut, null);
        }

        // Every open decision of this owner (S13b: the owner dropped — TimedOut at once; S18b: replaced by the AI).
        public void CloseAllFor(string ownerPlayerId, DecisionOutcome outcome)
        {
            foreach (Entry e in OpenEntries())
                if (string.Equals(e.Request.OwnerPlayerId, ownerPlayerId, StringComparison.Ordinal))
                    Close(e, outcome, null);
        }

        // Under a lease (an AA shot in a client's turn): the lease and the round; the host's phase is not compared — the
        // host shows ExternalTurn while the holder plays. Outside a lease (the initiative purchase, the host's own turn):
        // the requester's phase must still be the host's and the round the same (owner decision 2026-12-04).
        internal static bool IsCurrent(DecisionContextDto context, DecisionContextCheck host)
        {
            if (context.Round != host.Round) return false;
            if (context.LeaseId != null) return string.Equals(context.LeaseId, host.ActiveLeaseId, StringComparison.Ordinal);
            return context.Phase == (byte)host.HostPhase;
        }

        private bool TryOpen(string decisionId, out Entry e)
        {
            e = null;
            return decisionId != null && entries.TryGetValue(decisionId, out e) && e.State == DecisionState.Open;
        }

        // A copy: a Closed listener may open or close other decisions.
        private List<Entry> OpenEntries()
        {
            var open = new List<Entry>();
            foreach (Entry e in entries.Values)
                if (e.State == DecisionState.Open) open.Add(e);
            return open;
        }

        private static DecisionState StateOf(DecisionOutcome outcome)
        {
            switch (outcome)
            {
                case DecisionOutcome.Answered: return DecisionState.Answered;
                case DecisionOutcome.TimedOut: return DecisionState.TimedOut;
                case DecisionOutcome.Cancelled: return DecisionState.Cancelled;
                default: return DecisionState.OwnerReplacedByAi;
            }
        }

        private void Close(Entry e, DecisionOutcome outcome, byte[] payload)
        {
            if (e.State != DecisionState.Open) return;
            e.State = StateOf(outcome);
            Debug.Log("[MP] Decision " + e.Request.DecisionId + " closed: " + outcome);
            e.Close = new DecisionClosed
            {
                DecisionId = e.Request.DecisionId, Outcome = outcome,
                ChoicePayload = outcome == DecisionOutcome.Answered ? payload : null,
            };
            Closed?.Invoke(e.Close, e.Requester, e.Owner);
        }
    }
}
