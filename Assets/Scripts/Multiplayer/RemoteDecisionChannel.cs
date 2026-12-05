using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Net;
using Game.Players;
using Game.Turns;
using Game.UI;
using UnityEngine;

namespace Game.Multiplayer
{
    // How the owner of a decision is shown it (the scene's popups; tests record). Show: false — it cannot be shown here
    // (no popup in the scene). `dismissed`: the popup closed without an answer by something else than Close (a scene
    // reset, the exit). Either way the host closes the decision by its timeout.
    internal interface IDecisionOwnerView
    {
        bool Show(DecisionRequest request, Action<byte[]> answer, Action dismissed);
        void Close(DecisionRequest request);
    }

    // The scene's popups: the AA choice (AaChoicePopupUI) and the initiative purchase on a draft (TurnOrderPopupUI).
    internal sealed class SceneDecisionOwnerView : IDecisionOwnerView
    {
        public bool Show(DecisionRequest request, Action<byte[]> answer, Action dismissed)
        {
            switch (request.Kind)
            {
                case Game.Net.DecisionKind.AntiAirFire:
                {
                    AaChoicePopupUI popup = Find<AaChoicePopupUI>();
                    if (popup == null) return false;
                    popup.Show(DecisionPayloads.DecodeAa(request.Payload),
                        onAttack: () => answer(DecisionPayloads.EncodeBool(true)),
                        onSkip: () => answer(DecisionPayloads.EncodeBool(false)), onCancelled: dismissed);
                    return popup.IsShowing;
                }
                case Game.Net.DecisionKind.InitiativePurchase:
                {
                    TurnOrderPopupUI popup = Find<TurnOrderPopupUI>();
                    if (popup == null) return false;
                    DecisionPayloads.DraftState draft = DecisionPayloads.DecodeInitiative(request.Payload);
                    popup.ShowRemotePurchase(new DraftInitiativePurchase(draft.Stock, draft.Existing),
                        contributions => answer(DecisionPayloads.EncodeContributions(contributions)), dismissed);
                    return true;
                }
                default:
                    return false;
            }
        }

        public void Close(DecisionRequest request)
        {
            switch (request.Kind)
            {
                case Game.Net.DecisionKind.AntiAirFire: Find<AaChoicePopupUI>()?.Hide(); break;
                case Game.Net.DecisionKind.InitiativePurchase: Find<TurnOrderPopupUI>()?.HideRemotePurchase(); break;
            }
        }

        private static T Find<T>() where T : UnityEngine.Object =>
            UnityEngine.Object.FindAnyObjectByType<T>(FindObjectsInactive.Include);
    }

    // The network side of PlayerDecisionRouter's Remote route (Protocol.md §3.5), one per online match: created with the
    // turn coordinator, ticked and disposed by it (a session's subscriptions cannot be removed; after Dispose they idle).
    // Requester (any machine): DecisionRequest to the host (the host's own straight into its arbiter), a waiting line,
    // then only DecisionClosed with the same id ends the request; cancelled() sends DecisionCancelled and ends Cancelled.
    // Owner (any machine): the request is shown in a modal popup, the choice goes back as DecisionResponse; a close the
    // owner did not answer hides the popup without applying anything. Host: the arbiter (DecisionArbiter) checks, forwards
    // and closes; until S18b a dropped owner's decisions (or a departed one's) close TimedOut at once (the AI policy
    // decides). A client requester sends its open requests again when its connection comes back: a close it missed comes
    // again.
    public sealed class RemoteDecisionChannel : IRemoteDecisionChannel, IDisposable
    {
        public const string WaitingText = "Waiting for {0}'s decision… {1}:{2:00}";

        private sealed class Pending
        {
            public string Id;
            public Func<bool> Cancelled;
            public string OwnerName;
            public long DeadlineMs;
            public bool Done;
            public RemoteDecisionOutcome Outcome = RemoteDecisionOutcome.Cancelled;
            public byte[] Payload;
            public DecisionRequest Request;   // sent again after a return (a client's requests only)
        }

        private readonly HostSession host;      // null on a client
        private readonly ClientSession client;  // null on the host
        private readonly Func<long> clockMs;
        private readonly Func<string, bool> showWaitLine;   // the coordinator's line under the current turn; null: none
        private readonly Action endWaitLine;
        private readonly IDecisionOwnerView ownerView;
        private readonly DecisionArbiter arbiter;   // host only
        private readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        private readonly List<DecisionRequest> ownerQueue = new List<DecisionRequest>();
        private DecisionRequest shown;              // the owner's decision on screen
        private bool waitShown;
        private string waitText;
        private bool disposed;

        // hostContext: the host's round, phase and active lease; showWaitLine / endWaitLine: the waiting line under the
        // current turn and the turn's own picture after it (all three the coordinator's; the lines may be null: none).
        internal RemoteDecisionChannel(HostSession host, ClientSession client, Func<long> clockMs,
            Func<DecisionContextCheck> hostContext, Func<string, bool> showWaitLine = null, Action endWaitLine = null,
            IDecisionOwnerView ownerView = null)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
            this.showWaitLine = showWaitLine;
            this.endWaitLine = endWaitLine;
            this.ownerView = ownerView ?? new SceneDecisionOwnerView();
            if (host != null)
            {
                arbiter = new DecisionArbiter(clockMs, hostContext ?? throw new ArgumentNullException(nameof(hostContext)),
                    NetMatchContext.PeerOf);
                arbiter.Opened += Forward;
                arbiter.Closed += Deliver;
                arbiter.ClosedAgain += DeliverAgain;
                host.Subscribe<DecisionRequest>((m, from) => { if (!disposed) arbiter.Open(m, from); });
                host.Subscribe<DecisionResponse>((m, from) => { if (!disposed) arbiter.OnResponse(m, from); });
                host.Subscribe<DecisionCancelled>((m, from) => { if (!disposed) arbiter.OnCancelled(m?.DecisionId, from); });
                host.MemberLost += OnMemberLost;
                host.MemberLeft += OnMemberLost;
            }
            else
            {
                client.Subscribe<DecisionRequest>((m, from) => { if (!disposed) OnOwnerRequest(m); });
                client.Subscribe<DecisionClosed>((m, from) => { if (!disposed) OnClosed(m); });
                client.Connected += ResendOpenRequests;
            }
        }

        public bool IsAvailable => !disposed && (host != null || client.State == ClientState.Connected);
        internal DecisionArbiter Arbiter => arbiter;
        internal bool IsDisposed => disposed;
        internal DecisionRequest ShownToOwner => shown;

        private NetPeerId LocalPeer => host != null ? host.HostPeer : client.LocalPeer;

        public IEnumerator Request(Game.Core.DecisionKind kind, PlayerSetupData owner, DecisionContext context,
            byte[] payload, float timeoutSeconds, Action<RemoteDecisionOutcome, byte[]> closed, Func<bool> cancelled)
        {
            if (closed == null) throw new ArgumentNullException(nameof(closed));
            if (disposed || owner == null) { closed(RemoteDecisionOutcome.Cancelled, null); yield break; }
            string id = Guid.NewGuid().ToString("N");
            var p = new Pending
            {
                Id = id, Cancelled = cancelled, OwnerName = owner.Nickname,
                DeadlineMs = clockMs() + (long)(timeoutSeconds * 1000f),
            };
            pending[id] = p;
            var request = p.Request = new DecisionRequest
            {
                DecisionId = id, Kind = DecisionPayloads.ToWire(kind), OwnerPlayerId = owner.PlayerId,
                DeadlineUtcMs = p.DeadlineMs, Payload = payload,
                Context = new DecisionContextDto { Round = context.Round, Phase = (byte)context.Phase, LeaseId = context.LeaseId },
            };
            Debug.Log("[MP] Decision " + id + " (" + kind + ") asked of " + owner.PlayerId);
            try
            {
                if (host != null) arbiter.Open(request, LocalPeer);
                else client.Send(request);
                RefreshWait();
                while (!p.Done && !disposed)
                {
                    if (WithdrawIfCancelled(p)) break;
                    yield return null;
                }
            }
            finally
            {
                pending.Remove(id);
                RefreshWait();
            }
            closed(p.Done ? p.Outcome : RemoteDecisionOutcome.Cancelled, p.Done ? p.Payload : null);
        }

        // From the coordinator's Tick: the host's timeouts, the owner's next popup after a dismissed one, the waiting
        // line's countdown. A request whose coroutine was
        // stopped from outside (StopAllCoroutines of its owner: no finally runs) is withdrawn here once cancelled() turns
        // true, and a closed one is let go here.
        public void Tick(long nowMs)
        {
            if (disposed) return;
            arbiter?.Tick(nowMs);
            ShowNextOwnerDecision();
            foreach (Pending p in pending.Values.ToList())
            {
                WithdrawIfCancelled(p);
                if (p.Done) pending.Remove(p.Id);
            }
            RefreshWait();
        }

        // The requester gave the decision up: the host closes it Cancelled; nothing is applied here.
        private bool WithdrawIfCancelled(Pending p)
        {
            if (p.Done || p.Cancelled == null || !p.Cancelled()) return false;
            p.Done = true;
            p.Outcome = RemoteDecisionOutcome.Cancelled;
            p.Payload = null;
            if (host != null) arbiter.OnCancelled(p.Id, LocalPeer);
            else client.Send(new DecisionCancelled { DecisionId = p.Id });
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (host != null) { host.MemberLost -= OnMemberLost; host.MemberLeft -= OnMemberLost; }
            else client.Connected -= ResendOpenRequests;
            DecisionRequest onScreen = shown;
            shown = null;
            ownerQueue.Clear();
            if (onScreen != null) ownerView.Close(onScreen);
            // The open requests end Cancelled on their next step; the waiting line goes with the match.
        }

        // ---- Host: the arbiter's outputs ----

        private void Forward(DecisionRequest r, NetPeerId requester, NetPeerId owner)
        {
            if (owner == LocalPeer) { OnOwnerRequest(r); return; }
            if (host.IsConnected(owner)) host.SendTo(owner, r);
            else arbiter.CloseAllFor(r.OwnerPlayerId, DecisionOutcome.TimedOut);   // until S18b: the AI decides at once
        }

        private void Deliver(DecisionClosed closed, NetPeerId requester, NetPeerId owner)
        {
            if (requester == LocalPeer || owner == LocalPeer) OnClosed(closed);
            if (requester != LocalPeer) host.SendTo(requester, closed);
            if (owner != LocalPeer && owner != requester) host.SendTo(owner, closed);
        }

        // A requester's repeat of a decision closed while it was away: the same close, to it only.
        private void DeliverAgain(DecisionClosed closed, NetPeerId requester)
        {
            if (requester == LocalPeer) OnClosed(closed);
            else host.SendTo(requester, closed);
        }

        // Until S18b: a dropped owner, or one that left the match, is not waited for — the AI policy decides its open
        // decisions now.
        private void OnMemberLost(NetPeerId peer)
        {
            if (disposed) return;
            string playerId = NetMatchContext.PlayerIdOf(peer);
            if (playerId != null) arbiter.CloseAllFor(playerId, DecisionOutcome.TimedOut);
        }

        // ---- Client requester: back on the host ----

        // The connection came back (or a request went out while it was down): every request still open here is sent
        // again with its id. The host opens one it never got, answers one it closed meanwhile with the same
        // DecisionClosed (DecisionArbiter.ClosedAgain), and ignores one still open.
        private void ResendOpenRequests()
        {
            if (disposed) return;
            foreach (Pending p in pending.Values.ToList())
            {
                if (p.Done || p.Request == null) continue;
                Debug.Log("[MP] Decision " + p.Id + " asked again after the return");
                client.Send(p.Request);
            }
        }

        // ---- Both roles: the host's close ----

        private void OnClosed(DecisionClosed m)
        {
            if (m == null || m.DecisionId == null) return;
            if (pending.TryGetValue(m.DecisionId, out Pending p) && !p.Done)
            {
                p.Done = true;
                p.Outcome = DecisionPayloads.FromWire(m.Outcome);
                p.Payload = m.Outcome == DecisionOutcome.Answered ? m.ChoicePayload : null;
            }
            ownerQueue.RemoveAll(r => r.DecisionId == m.DecisionId);
            if (shown != null && shown.DecisionId == m.DecisionId)
            {
                DecisionRequest closed = shown;
                shown = null;
                ownerView.Close(closed);
                ShowNextOwnerDecision();
            }
        }

        // ---- Owner ----

        private void OnOwnerRequest(DecisionRequest r)
        {
            if (r == null || r.DecisionId == null) return;
            ownerQueue.Add(r);
            ShowNextOwnerDecision();
        }

        // One decision on screen at a time, in the order they came.
        private void ShowNextOwnerDecision()
        {
            while (shown == null && ownerQueue.Count > 0 && !disposed)
            {
                DecisionRequest r = ownerQueue[0];
                ownerQueue.RemoveAt(0);
                shown = r;
                bool ok;
                try { ok = ownerView.Show(r, payload => Answer(r, payload), () => Dismissed(r)); }
                catch (Exception ex) { Debug.LogException(ex); ok = false; }
                if (ok) return;
                if (ReferenceEquals(shown, r)) shown = null;
                Debug.LogWarning("[MP] Decision " + r.DecisionId + " cannot be shown here: the host decides by its timeout");
            }
        }

        // The popup went away unanswered (not by the host's close): the host decides by its timeout. The next one shows
        // on the next Tick, not inside the popup's own Hide (a local Show may be replacing it right now).
        private void Dismissed(DecisionRequest r)
        {
            if (disposed || !ReferenceEquals(shown, r)) return;
            shown = null;
            Debug.LogWarning("[MP] Decision " + r.DecisionId + " closed here without an answer: the host decides by its timeout");
        }

        private void Answer(DecisionRequest r, byte[] payload)
        {
            if (disposed || !ReferenceEquals(shown, r)) return;
            shown = null;
            var response = new DecisionResponse { DecisionId = r.DecisionId, ChoicePayload = payload };
            if (host != null) arbiter.OnResponse(response, LocalPeer);
            else client.Send(response);
            ShowNextOwnerDecision();
        }

        // ---- Requester: the waiting line ----

        // "Waiting for <owner>'s decision… 0:45" under the current turn while requests of this machine are open (the
        // coordinator refuses it over another line or decision, and at the round start); afterwards the turn's own
        // picture comes back.
        private void RefreshWait()
        {
            if (showWaitLine == null) return;
            if (disposed || !pending.Values.Any(p => !p.Done))
            {
                if (!waitShown) return;
                waitShown = false;
                waitText = null;
                endWaitLine?.Invoke();
                return;
            }
            long now = clockMs();
            List<Pending> open = pending.Values.Where(p => !p.Done).ToList();
            long remainingMs = open.Max(p => p.DeadlineMs) - now;
            long seconds = Math.Max(0, (remainingMs + 999) / 1000);
            string names = string.Join(", ", open.Select(p => p.OwnerName).Distinct());
            string text = string.Format(WaitingText, names, seconds / 60, seconds % 60);
            if (waitShown && text == waitText) return;
            if (showWaitLine(text)) { waitShown = true; waitText = text; }
        }
    }
}
