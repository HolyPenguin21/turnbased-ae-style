using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Game.Core;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using Game.UI;
using UnityEngine;

namespace Game.Multiplayer
{
    // What the host does after the next OnRestoreCompleted that it started itself (S11a). One field, null = nothing (a
    // restore of an incoming snapshot, the first load). Only ids are kept: the player objects are new after a restore.
    public enum HostRestoreKind { AcceptSubmission, Regrant, SkipTurn /* S18a */, ReplaceWithAi /* S18b */ }

    public sealed class HostRestoreContext
    {
        public HostRestoreKind Kind;
        public string PlayerId;
        public LeaseRecord Lease;
        public TurnSubmitted Msg;                    // AcceptSubmission
        public MatchSnapshotEnvelope Envelope;       // AcceptSubmission: the handed-in turn with its reserved number
        public MatchSaveValidation Validation;       // AcceptSubmission
    }

    // The snapshots the coordinator takes, checks and applies. The match's is the scene (MatchSnapshotService: capture
    // in the active scene, apply in it or by reloading it, S12); tests record instead.
    internal interface IMatchSnapshots
    {
        // validation: Settled, or FinalTurnSubmission for a lease holder's relaxed hand-in (S11b).
        MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, MatchSaveValidation validation);
        // The checks on receipt without applying (MatchSnapshotService.TryAccept).
        MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error);
        // An incoming snapshot, with the duplicate filter: a client's CanonUpdate / LeaseGranted, a turn handed in at the host.
        void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation);
        // The host's return of its own world to its own canon (no duplicate filter).
        void RestoreHostCanon(MatchSnapshotEnvelope e);
        // The finished match's map (S11b): the host's capture (FinalReview), the client's checks and apply.
        FinalSnapshotDto CaptureFinal(string perspectivePlayerId);
        MatchSnapshotService.AcceptResult CheckFinal(MatchFinished m, out string error);
        void ApplyFinal(MatchFinished m);
    }

    internal sealed class SceneMatchSnapshots : IMatchSnapshots
    {
        public MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, MatchSaveValidation validation) =>
            MatchSnapshotService.Capture(phase, leaseHolderPlayerId, validation);

        public MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error) =>
            MatchSnapshotService.TryAccept(e, validation, out source, out error);

        public void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation) =>
            MatchSnapshotService.Apply(e, mayAct, validation);

        public void RestoreHostCanon(MatchSnapshotEnvelope e) => MatchSnapshotService.RestoreHostCanon(e);

        public FinalSnapshotDto CaptureFinal(string perspectivePlayerId) =>
            MatchSnapshotService.CaptureFinal(NetMatchContext.FindPlayer(perspectivePlayerId));

        public MatchSnapshotService.AcceptResult CheckFinal(MatchFinished m, out string error) =>
            MatchSnapshotService.TryAcceptFinal(m, out _, out error);

        public void ApplyFinal(MatchFinished m) => MatchSnapshotService.ApplyFinal(m);
    }

    // The turn authority of one online match (Docs/Multiplayer, S10b, S11a). One instance per match, created by
    // OnlineMatchLauncher before the Game scene and disposed only by NetMatchContext.End: a canon is applied in the open
    // scene (S12; the same controller is attached again, its picture is new) or by reloading it, and the coordinator
    // outlives every reload, binding to each new GameTurnController (Attach/Detach). It keeps no player or scene objects
    // between applies — only ids, the lease journal, the host's restore context and the client's lease. An in-place apply
    // may end (OnRestoreCompleted) inside the call that started it.
    // Host: publishes a canon at the start of its own human turn; grants a remote human's turn as a lease; accepts the
    // handed-in turn in one idempotent operation (Applying → restore → Accepted → the same AdvanceToNextPlayer → Completed);
    // regrants the lease after a refusal; answers CanonRequest; announces eliminations and keeps the one MatchFinished
    // with the final map (S11b), which it repeats to whoever asks after the end. Client: applies every CanonUpdate and
    // LeaseGranted (one waits while another apply runs), hands in its turn on End Turn or automatically (S11b), handles a
    // failed restore (ask again, give up after MaxClientFailures in a row), applies the host's final map once.
    // Connection (S11c, until S18b): a dropped client keeps everything and returns every ReconnectIntervalMs with its
    // Hello.resume; the host waits for a dropped lease holder without a timer and answers a return by the branches of
    // Protocol.md §3.9. A host that leaves (or aborts) sends a client back to the menu, except after the result.
    // Decisions outside one's turn (S13b): the match's RemoteDecisionChannel lives and ends with the coordinator, checks
    // a request against the coordinator's round, phase and lease, and shows its waiting line through it.
    // Turn feed (S14a): the match's TurnFeedProducer runs while a turn is played on this machine — the client's lease
    // (from its world being up to the hand-in), the host's own, AI and neutral turns — and is ticked here; the host passes
    // the lease holder's batches on to their viewers. A batch for this machine's player goes to the scene's
    // TurnFeedPresenter (S14b; OnlineMatchLauncher binds it in every loaded Game scene).
    // Live challenges (S15b): the match's EncounterChannel lives, is ticked and ends with the coordinator.
    public sealed class OnlineTurnCoordinator : ITurnAuthority, IDisposable
    {
        public const int MaxClientFailures = 3;
        public const string HostRestoreFailedText = "The host could not restore the match state";
        public const string ClientRestoreFailedText = "Could not load the match state";
        public const string ApplyFailedText = "The host could not apply the turn";
        public const string FinalFailedText = "Could not load the final map of the match";
        public const string FinalCaptureFailedText = "The host could not create the final map of the match";
        public const string TurnStartFailedText = "The host could not start the next turn";
        public const int MaxFinalCaptureAttempts = 3;
        public const string ReconnectingText = "Connection lost — reconnecting…";
        public const string HolderLostText = "Connection lost — waiting";
        public const long ReconnectIntervalMs = 5000;

        // A client's handling of the host's result (S11b).
        private enum ResultState { None, Waiting /* another apply runs */, Applying, Applied, Failed }

        // A snapshot that came while another one was being applied: only the newest is kept; a lease wins over a canon
        // with the same number (LeaseGranted carries its start canon).
        private sealed class Incoming
        {
            public MatchSnapshotEnvelope Envelope;
            public LeaseGranted Lease;      // null: a CanonUpdate
        }

        private readonly HostSession host;      // null on a client
        private readonly ClientSession client;  // null on the host
        private readonly IMatchSnapshots snapshots;
        private readonly Action<string> exitToMenu;
        private readonly RemoteDecisionChannel decisions;   // the match's decisions outside one's turn (S13b)
        private readonly TurnFeedProducer feed;              // the turn played here, for the remote viewers (S14a)
        private readonly EncounterChannel encounters;        // live challenges with a person on another machine (S15b)
        private Action<FeedBatch> feedView;                  // the scene's picture of the others' turns (S14b)
        private GameTurnController turns;
        private bool disposed;
        private long nowMs;                     // the last Tick

        // Host
        private readonly LeaseJournal journal = new LeaseJournal();
        private HostRestoreContext hostRestore;
        // Repeats of a submission that came while it was Applying: each gets the answer once it is known.
        private readonly Dictionary<(string, string), List<NetPeerId>> waiting = new Dictionary<(string, string), List<NetPeerId>>();
        // The one result of the match with its final map (S11b): sent to everyone once, repeated to whoever asks.
        private MatchFinished finished;
        private bool finalPending;              // the match has finished here and its final map is still to be captured
        private string finalWinnerId;
        private int finalAttempts;
        private string waitingNoticeFor;        // the dropped holder whose line the host shows (S11c)

        // Client
        private Incoming deferred;              // the newest snapshot that came while another was being applied
        private int clientFailures;             // failed restores in a row
        private LeaseGranted myLease;           // the lease this machine plays; null = none
        private TurnSubmitted pending;          // the handed-in turn until TurnAccepted / TurnRejected
        private TurnStarted startedSinceCanon;  // the last turn start after the last canon (shown once a restore ends)
        private bool autoSubmit;                // RequestAutoSubmit: hand the turn in once the match can be saved (Tick)
        private bool autoSubmitFinal;           // ... with the relaxed check FinalTurnSubmission
        private MatchFinished result;           // the host's result (its first valid header); then nothing else is taken
        private string resultId;                // matchId + SHA-256 of the final map: a repeat is recognised by it
        private ResultState resultState;
        private bool reconnecting;              // the connection dropped: Reconnect every ReconnectIntervalMs (S11c)
        private long reconnectAtMs;
        private bool reconnectNoticeShown;
        private string endingText;              // the match ends here (the host left or stopped it, or the host's own
                                                // failure): leave once no scene load runs (S11c)

        public OnlineTurnCoordinator() : this(MultiplayerServices.Host, MultiplayerServices.Client) { }

        // Explicit sessions and snapshots (tests: Loopback sessions and a recording fake instead of the scene; exitToMenu
        // records instead of leaving the scene; clockMs and decisionView replace the wall clock and the scene's decision
        // popups). Message subscriptions cannot be removed: after Dispose the handlers go idle; the session events are
        // released by Dispose.
        internal OnlineTurnCoordinator(HostSession host, ClientSession client, IMatchSnapshots snapshots = null,
            Action<string> exitToMenu = null, Func<long> clockMs = null, IDecisionOwnerView decisionView = null)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.snapshots = snapshots ?? new SceneMatchSnapshots();
            this.exitToMenu = exitToMenu ?? ExitToMenu;
            decisions = new RemoteDecisionChannel(host, client, clockMs ?? MultiplayerServices.NowMs, HostDecisionContext,
                ShowDecisionWait, EndDecisionWait, decisionView);
            feed = new TurnFeedProducer(SendFeed, () => CanonSeqHere, () => turns?.CurrentPlayer,
                clockMs: clockMs ?? MultiplayerServices.NowMs);
            encounters = new EncounterChannel(host, client, () => turns != null ? turns.SaveConfiguration : null,
                mayOpen: host != null ? MayAuthorEncounter : (Func<NetPeerId, bool>)null);
            if (host != null)
            {
                host.Subscribe<CanonRequest>(OnCanonRequest);
                host.Subscribe<FeedBatch>(OnFeedBatch);
                host.Subscribe<TurnSubmitted>(AcceptSubmission);
                host.MemberLost += OnMemberLost;
                host.MemberReturned += OnMemberReturned;
            }
            else
            {
                client.Subscribe<MatchAborted>(OnMatchAborted);
                client.HostLeft += OnHostLeft;
                client.ConnectionLost += OnConnectionLost;
                client.Connected += OnConnected;
                client.Subscribe<CanonUpdate>(OnCanonUpdate);
                client.Subscribe<LeaseGranted>(OnLeaseGranted);
                client.Subscribe<TurnAccepted>(OnTurnAccepted);
                client.Subscribe<TurnRejected>(OnTurnRejected);
                client.Subscribe<TurnStarted>(OnTurnStartedMessage);
                client.Subscribe<PlayerEliminated>(OnPlayerEliminatedMessage);
                client.Subscribe<MatchFinished>(OnMatchFinishedMessage);
                client.Subscribe<FeedBatch>((m, from) => ShowFeed(m));
            }
        }

        // The canon this machine's world stands on: the host's last published one, the client's last applied one.
        private long CanonSeqHere =>
            host != null ? MatchSnapshotService.LastPublished?.CanonSeq ?? 0 : MatchSnapshotService.LastAppliedCanonSeq;

        internal GameTurnController Turns => turns;
        // PlayerDecisionRouter.Remote of the match (NetMatchContext.UseTurnCoordinator sets it).
        internal RemoteDecisionChannel Decisions => decisions;
        internal TurnFeedProducer Feed => feed;
        internal EncounterChannel Encounters => encounters;
        internal bool IsDisposed => disposed;
        internal LeaseJournal Journal => journal;
        internal HostRestoreContext HostRestore => hostRestore;
        internal LeaseGranted ClientLease => myLease;
        internal TurnSubmitted PendingSubmission => pending;
        internal MatchFinished Finished => finished;
        internal MatchFinished Result => result;
        internal bool ResultApplied => resultState == ResultState.Applied;
        internal bool Reconnecting => reconnecting;

        // A client holding an active lease: an elimination at this machine stays in its world (S11b).
        public bool IsLeaseHolderClient => !disposed && client != null && myLease != null;

        // A decision asked here now (S13b): this world's round and phase, and the lease this client plays (the host asks
        // only in its own turn, the AI turns and the round start — never under a lease).
        public DecisionContext CurrentDecisionContext => new DecisionContext
        {
            Round = turns != null ? turns.TurnNumber : 0,
            Phase = turns != null ? turns.Phase : StrategicTurnPhase.Inactive,
            LeaseId = client != null ? myLease?.LeaseId : null,
        };

        // The host's side of the decision check (DecisionArbiter): its round, its phase, the active lease.
        private DecisionContextCheck HostDecisionContext() => new DecisionContextCheck
        {
            Round = turns != null ? turns.TurnNumber : 0,
            HostPhase = turns != null ? turns.Phase : StrategicTurnPhase.Inactive,
            ActiveLeaseId = journal.Active?.LeaseId,
        };

        // Host: the match has ended (the result is out, or this world has just entered Finished and sends it next).
        private bool MatchOver => finished != null || (turns != null && turns.IsMatchFinished);

        public void Attach(GameTurnController controller)
        {
            turns = controller;
            // A new scene (or the same one after an in-place apply) shows its own picture: the connection lines of the old
            // one are gone.
            reconnectNoticeShown = false;
            waitingNoticeFor = null;
            if (Debug.isDebugBuild && controller != null)
                Debug.Log("[MP] coordinator " + RuntimeHelpers.GetHashCode(this) + " attached to " + RuntimeHelpers.GetHashCode(controller));
        }

        public void Detach(GameTurnController controller)
        {
            if (ReferenceEquals(turns, controller)) turns = null;
        }

        // Every frame from MultiplayerServices, after the session ticks: the return after a dropped connection (S11c) and
        // the automatic hand-in (S11b; S18a adds the timer).
        public void Tick(long nowMs)
        {
            this.nowMs = nowMs;
            TryEnd();
            TryPublishFinal();
            TryReconnect();
            TryAutoSubmit();
            decisions.Tick(nowMs);
            feed.Tick(nowMs);
            encounters.Tick(nowMs);
        }

        // Host: a human's turn starts. Its own human: this world is the canon everyone else shows. A remote human: the
        // same canon is that player's lease (S11a).
        public void OnHumanTurnStarting(PlayerSetupData player)
        {
            if (disposed || host == null || player == null || !player.IsHuman) return;
            feed.Stop();   // the previous turn's last events go out before the canon that already holds them
            bool remote = player.Control == PlayerControl.RemoteHuman;
            try
            {
                MatchSnapshotEnvelope e = MatchSnapshotService.PublishCanon(
                    snapshots.Capture(SnapshotPhase.AwaitingConfirmation, remote ? player.PlayerId : null, MatchSaveValidation.Settled));
                if (remote) GrantLease(player.PlayerId, e);
                else host.Broadcast(new CanonUpdate { Envelope = e.ToDto() });
                Debug.Log("[MP] Canon " + e.CanonSeq + " published: turn of " + player.Nickname);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                // The host's own turn goes on and the others keep the previous canon. A remote turn cannot start without
                // its lease (the capture of a turn start is possible only now): the host's canon failed — the match stops
                // for everyone (Protocol.md §3.4: MatchAborted(Error)).
                if (remote) FailMatch(TurnStartFailedText);
            }
        }

        // Host: every turn start goes to everyone (the lease id with a remote human's turn) and to the chat.
        public void OnTurnStarted(PlayerSetupData player)
        {
            if (disposed || host == null) return;
            waitingNoticeFor = null;   // the new turn's own picture replaced the line about a dropped holder
            // The feed of the turn played here (its own, an AI's, the neutral one); a remote human's turn is fed by its
            // lease holder.
            feed.Stop();
            if (player?.Control != PlayerControl.RemoteHuman && !MatchOver) feed.Start();
            LeaseRecord lease = journal.Active;
            int round = turns != null ? turns.TurnNumber : 0;
            host.Broadcast(new TurnStarted
            {
                PlayerId = player?.PlayerId, Round = round,
                LeaseId = player != null && lease != null && lease.PlayerId == player.PlayerId ? lease.LeaseId : null,
            });
            ChatBridge.PostSystem("Turn " + round + ": " + (player != null ? player.Nickname : "Neutral"));
        }

        // Client End Turn: the turn goes to the host as a Settled snapshot; the answer is TurnAccepted or TurnRejected
        // (then a new lease). Only the host: false without a reason — the controller ends the turn. A client never ends a
        // turn in its own world: without a lease (or after the match's coordinator ended) it refuses with a reason and
        // waits for the host.
        public bool TrySubmitLocalTurn(PlayerSetupData player, out string reason)
        {
            reason = null;
            if (client == null) return false;
            if (disposed || myLease == null || player == null) { reason = OnlineSetupAuthority.WaitingForHostText; return false; }
            if (pending != null) return true;   // already handed in, waiting for the host
            if (turns != null && !turns.CanSaveMatch(out reason)) return false;
            return Submit(player, false, out reason);
        }

        // The check of a handed-in turn on both sides: TurnSubmitted.Final = the relaxed FinalTurnSubmission (S11b) — only
        // here, in the capture of the automatic final hand-in and in its acceptance.
        private static MatchSaveValidation HandInValidation(bool final) =>
            final ? MatchSaveValidation.FinalTurnSubmission : MatchSaveValidation.Settled;

        // Client: the turn goes to the host as soon as the match can be saved (TryAutoSubmit, every Tick). final: the
        // relaxed check FinalTurnSubmission — the match ended at this machine or the holder itself fell (S11b).
        public void RequestAutoSubmit(bool final)
        {
            if (disposed || client == null || myLease == null) return;
            autoSubmit = true;
            autoSubmitFinal |= final;
            Debug.Log("[MP] Automatic hand-in requested" + (final ? " (final)" : ""));
        }

        private void TryAutoSubmit()
        {
            if (disposed || !autoSubmit) return;
            // The lease ended (a new canon, the result) or a hand-in is already out: nothing to hand in any more.
            if (myLease == null || pending != null) { autoSubmit = autoSubmitFinal = false; return; }
            if (turns == null || turns.CurrentPlayer == null) return;
            MatchSaveValidation validation = HandInValidation(autoSubmitFinal);
            // Not settled yet: a launched blast, a battle, a report the player still has to close.
            if (!turns.CanSaveMatch(out _, SnapshotPhase.Settled, validation)) return;
            bool final = autoSubmitFinal;
            autoSubmit = autoSubmitFinal = false;
            if (Submit(turns.CurrentPlayer, final, out string reason)) turns.ShowTurnHandedIn();
            else Debug.LogError("[MP] The automatic hand-in failed: " + reason);
        }

        // The turn as a Settled snapshot to the host; kept until TurnAccepted / TurnRejected. final: TurnSubmitted.Final,
        // captured and checked with FinalTurnSubmission.
        private bool Submit(PlayerSetupData player, bool final, out string reason)
        {
            reason = null;
            MatchSnapshotEnvelope e;
            try { e = snapshots.Capture(SnapshotPhase.Settled, player.PlayerId, HandInValidation(final)); }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                reason = "The turn could not be handed in: " + ex.Message;
                return false;
            }
            feed.Stop();   // the turn's last events before the turn itself
            pending = new TurnSubmitted
            {
                LeaseId = myLease.LeaseId, SubmissionId = NewId(), BaseCanonSeq = myLease.BaseCanonSeq, Final = final,
                Envelope = e.ToDto(),
            };
            client.Send(pending);
            Debug.Log("[MP] Turn handed in on lease " + pending.LeaseId + (final ? " (final)" : ""));
            return true;
        }

        public void OnRestoreCompleted(SnapshotPhase phase)
        {
            MatchSnapshotService.EndApply(true);
            if (disposed) return;
            if (host != null)
            {
                HostRestoreContext ctx = hostRestore;
                hostRestore = null;
                if (ctx != null) CompleteHostRestore(ctx);
                return;
            }
            if (resultState == ResultState.Applying)
            {
                // The final map is up and the controller is in Finished: nothing else is taken from now on, and a return
                // that started while it loaded stops — the map stays without the host (§3.10).
                resultState = ResultState.Applied;
                clientFailures = 0;
                reconnecting = false;
                reconnectNoticeShown = false;
                Debug.Log("[MP] Final map applied");
                return;
            }
            clientFailures = 0;
            if (resultState == ResultState.Waiting) { turns?.CloseCommands(); StartResult(); return; }
            ApplyDeferred();
            // The lease's world is up: the turn played here is fed to the others.
            if (!MatchSnapshotService.IsApplying && myLease != null && pending == null) feed.Start();
            if (!MatchSnapshotService.IsApplying && myLease == null) ShowStartedTurn();
            // The connection dropped while this world was loading: its line goes over the new picture.
            if (!MatchSnapshotService.IsApplying) ShowReconnectNotice();
        }

        public bool OnRestoreFailed(Exception error)
        {
            Debug.LogException(error);
            MatchSnapshotService.EndApply(false);
            if (disposed) return false;
            if (host != null)
            {
                HostRestoreContext ctx = hostRestore;
                hostRestore = null;
                // A handed-in turn that could not be applied: refused, and the holder plays the turn again.
                if (ctx != null && ctx.Kind == HostRestoreKind.AcceptSubmission) { SubmissionApplyFailed(ctx); return true; }
                // The host's own canon did not come back (a regrant, S18a, S18b, or no context): the match cannot go on.
                return Abort(HostRestoreFailedText);
            }
            myLease = null;   // the lease's world did not load
            feed.Stop();
            if (resultState == ResultState.Applying)
            {
                // The final map did not load: no commands; the host repeats its result on CanonRequest, within the budget.
                resultState = ResultState.Failed;
                turns?.CloseCommands();
                if (++clientFailures >= MaxClientFailures) { Debug.LogError("[MP] " + FinalFailedText); turns?.ShowSpawnHint(FinalFailedText); }
                else MatchSnapshotService.RequestCanon(client, "failed final map");
                return true;
            }
            // A canon that came before the result failed: the result replaces it anyway.
            if (resultState == ResultState.Waiting) { turns?.CloseCommands(); StartResult(); return true; }
            if (++clientFailures >= MaxClientFailures) return Abort(ClientRestoreFailedText);
            if (deferred != null) ApplyDeferred();
            else MatchSnapshotService.RequestCanon(client, "failed restore");
            return true;
        }

        public void Dispose()
        {
            if (!disposed && host != null)
            {
                host.MemberLost -= OnMemberLost;
                host.MemberReturned -= OnMemberReturned;
            }
            if (!disposed && client != null)
            {
                client.HostLeft -= OnHostLeft;
                client.ConnectionLost -= OnConnectionLost;
                client.Connected -= OnConnected;
            }
            disposed = true;
            decisions.Dispose();
            feed.Stop();
            encounters.Dispose();
            reconnecting = false;
            endingText = null;
            deferred = null;
            turns = null;
            hostRestore = null;
            myLease = null;
            pending = null;
            startedSinceCanon = null;
            autoSubmit = autoSubmitFinal = false;
            result = null;
            waiting.Clear();
        }

        // ---- Host: lease, submission, acceptance ----

        // Host: e (just published, the remote player's turn start) becomes that player's lease; the others get it as a
        // canon. The turn data comes from the canon itself, so the submission is checked against what the holder got.
        internal void GrantLease(string playerId, MatchSnapshotEnvelope e)
        {
            if (snapshots.Check(e, MatchSaveValidation.Settled, out IMatchRestoreSource start, out string error)
                != MatchSnapshotService.AcceptResult.Accepted)
                throw new InvalidOperationException("The lease canon cannot be read: " + error);
            LeaseRecord lease = journal.Grant(new LeaseRecord
            {
                LeaseId = NewId(), PlayerId = playerId, BaseCanonSeq = e.CanonSeq, StartCanon = e,
                Round = start.Turn.Round, CurrentPlayerIndex = start.Turn.CurrentPlayerIndex,
                PlayerOrder = start.Turn.PlayerOrder?.ToArray() ?? Array.Empty<string>(),
                LayoutHash = OnlineSetupAuthority.LayoutHash(start.Map),
                EliminatedBefore = start.Players.Where(p => p.IsEliminated).Select(p => p.PlayerId).ToArray(),
                PlayerIds = start.Players.Select(p => p.PlayerId).ToArray(),
            });
            NetPeerId holder = NetMatchContext.PeerOf(playerId);
            host.SendTo(holder, LeaseOf(lease));
            host.Broadcast(new CanonUpdate { Envelope = e.ToDto() }, holder);
            Debug.Log("[MP] Lease " + lease.LeaseId + " granted to " + playerId + " on canon " + e.CanonSeq);
        }

        // Host: a TurnSubmitted (Protocol.md §3.4 "Завершение аренды"). A known submission gets its recorded answer (or
        // waits while it is Applying); a stale or foreign one gets TurnRejected without a journal entry and without a new
        // lease; the holder's one on the active lease is checked, applied and accepted only after the restore.
        private void AcceptSubmission(TurnSubmitted m, NetPeerId from)
        {
            if (disposed || m == null) return;
            if (journal.TryGetSubmission(m.LeaseId, m.SubmissionId, out SubmissionState state, out INetMessage answer))
            {
                if (state == SubmissionState.Applying) Wait((m.LeaseId, m.SubmissionId), from);
                else host.SendTo(from, answer);
                return;
            }
            LeaseRecord lease = journal.Active;
            // After the end of the match only a known submission is answered (above); anything else is ignored.
            if (MatchOver) return;
            NetPeerId holder = lease != null ? NetMatchContext.PeerOf(lease.PlayerId) : NetPeerId.None;
            if (lease == null || m.LeaseId != lease.LeaseId)
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongLease, "No such active lease.")); return; }
            if (from != holder)
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongSender, "Not the lease holder.")); return; }
            // A second submission while the lease's first one is applied, or while the host restores its own world.
            if (hostRestore != null || journal.HasSubmission(lease.LeaseId))
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongLease, "The lease is being applied.")); return; }

            // Final: the match ended at the holder's machine or the holder fell there (S11b) — the relaxed check all the way.
            MatchSaveValidation validation = HandInValidation(m.Final);
            // The number is reserved before the checks (TryAccept's duplicate filter); a refusal skips it. LastPublished
            // stays the start canon until the restore completes.
            MatchSnapshotEnvelope e = MatchSnapshotEnvelope.FromDto(m.Envelope);
            e.CanonSeq = MatchSnapshotService.ReserveCanonSeq();
            if (snapshots.Check(e, validation, out IMatchRestoreSource source, out string error) != MatchSnapshotService.AcceptResult.Accepted)
            { Reject(lease, m, LeaseRejectReason.DecodeFailed, error); return; }
            LeaseRejectReason? reason = TurnLeaseRules.Validate(lease, m, from, holder, source,
                OnlineSetupAuthority.LayoutHash(source.Map));
            if (reason != null) { Reject(lease, m, reason.Value, "The turn does not match its lease: " + reason.Value); return; }

            journal.SetSubmission(m.LeaseId, m.SubmissionId, SubmissionState.Applying, null);
            // Set before the apply: an in-place apply (S12) may complete inside the call.
            hostRestore = new HostRestoreContext
            {
                Kind = HostRestoreKind.AcceptSubmission, PlayerId = lease.PlayerId, Lease = lease, Msg = m, Envelope = e,
                Validation = validation,
            };
            Debug.Log("[MP] Applying the turn of " + lease.PlayerId + " as canon " + e.CanonSeq);
            snapshots.Apply(e, false, validation);
        }

        // After the host's own restore (OnRestoreCompleted): the one dispatcher of what the host started.
        private void CompleteHostRestore(HostRestoreContext ctx)
        {
            switch (ctx.Kind)
            {
                case HostRestoreKind.AcceptSubmission:
                {
                    // Only now the snapshot is the canon (a return and a save get it). A Final hand-in never is (S11b): its
                    // world fails the Settled check of a returning player; LastPublished stays this turn's start canon
                    // and the reserved number is skipped.
                    if (!ctx.Msg.Final) MatchSnapshotService.CommitCanon(ctx.Envelope);
                    var accepted = new TurnAccepted
                    {
                        LeaseId = ctx.Msg.LeaseId, SubmissionId = ctx.Msg.SubmissionId,
                        AcceptedCanonSeq = ctx.Msg.Final ? 0 : ctx.Envelope.CanonSeq,
                    };
                    journal.SetSubmission(ctx.Msg.LeaseId, ctx.Msg.SubmissionId, SubmissionState.Accepted, accepted);
                    Answer(ctx, accepted);
                    ConcludeAndAdvance(ctx);
                    journal.SetSubmission(ctx.Msg.LeaseId, ctx.Msg.SubmissionId, SubmissionState.Completed, accepted);
                    journal.Close(ctx.Lease.LeaseId);
                    break;
                }
                case HostRestoreKind.Regrant:
                    // The host's world is on the new start canon: only now it becomes the canon and the holder gets it with
                    // the lease (until here a return got the previous number, so the lease is always newer than what the
                    // holder applied). A lease withdrawn meanwhile (S18a, S18b) is not sent; its reserved number is skipped.
                    if (!ReferenceEquals(journal.Active, ctx.Lease)) return;
                    MatchSnapshotService.CommitCanon(ctx.Lease.StartCanon);
                    host.SendTo(NetMatchContext.PeerOf(ctx.PlayerId), LeaseOf(ctx.Lease));
                    Debug.Log("[MP] Lease " + ctx.Lease.LeaseId + " regranted to " + ctx.PlayerId);
                    break;
                default:
                    Debug.LogError("[MP] No handling for the host restore " + ctx.Kind);
                    break;
            }
        }

        // The accepted turn ends the way every turn ends and the next one starts. This runs inside the scene's restore
        // (OnRestoreCompleted): an error of the next turn is the game's own, as offline, and must not read as a failed
        // restore (that would abort the match after the turn was already accepted). The eliminations of the turn are
        // announced here (PlayerEliminated); when the match ended, the controller presents it once outside this stack and
        // only then sends MatchFinished (OnMatchFinished, S11b) — no next turn, no canon.
        private void ConcludeAndAdvance(HostRestoreContext ctx)
        {
            if (turns == null) { Debug.LogError("[MP] No turn controller to conclude the turn of " + ctx.PlayerId); return; }
            try
            {
                // The restored world's player, not one from before the restore.
                PlayerSetupData player = NetMatchContext.FindPlayer(ctx.PlayerId);
                if (turns.ConcludeRemoteTurn(player, ctx.Lease.EliminatedBefore)) turns.AdvanceAfterRemoteTurn();
            }
            catch (Exception ex) { Debug.LogException(ex); }
        }

        // The holder's submission on the active lease failed its checks: recorded, refused, and the turn is granted again.
        private void Reject(LeaseRecord lease, TurnSubmitted m, LeaseRejectReason reason, string text)
        {
            TurnRejected answer = Refusal(m, reason, text);
            journal.SetSubmission(m.LeaseId, m.SubmissionId, SubmissionState.Rejected, answer);
            host.SendTo(NetMatchContext.PeerOf(lease.PlayerId), answer);
            Debug.LogWarning("[MP] Turn of " + lease.PlayerId + " rejected: " + reason + " (" + text + ")");
            RegrantLease(lease);
        }

        // The restore of a handed-in turn failed (preparation or scene): the record leaves Applying with its refusal, the
        // reserved number is skipped, and the regrant's rollback brings the host's world back to the start canon.
        private void SubmissionApplyFailed(HostRestoreContext ctx)
        {
            TurnRejected answer = Refusal(ctx.Msg, LeaseRejectReason.ApplyFailed, ApplyFailedText);
            journal.SetSubmission(ctx.Msg.LeaseId, ctx.Msg.SubmissionId, SubmissionState.Rejected, answer);
            Answer(ctx, answer);
            RegrantLease(ctx.Lease);
        }

        // The one way to grant a turn again (a refusal, a failed apply, the holder's CanonRequest or return): the start canon
        // gets a new reserved number, the host returns its own world to it (RestoreHostCanon, never the incoming path), and
        // only after that restore it becomes the canon and LeaseGranted goes out (the Regrant branch of CompleteHostRestore)
        // — the same reserve → restore → commit as an accepted turn.
        private void RegrantLease(LeaseRecord lease)
        {
            MatchSnapshotEnvelope e2 = MatchSnapshotEnvelope.FromDto(lease.StartCanon.ToDto());
            e2.CanonSeq = MatchSnapshotService.ReserveCanonSeq();
            LeaseRecord next = journal.Grant(lease.Regranted(NewId(), e2));
            hostRestore = new HostRestoreContext { Kind = HostRestoreKind.Regrant, PlayerId = lease.PlayerId, Lease = next };
            Debug.Log("[MP] Regranting the turn of " + lease.PlayerId + " on canon " + e2.CanonSeq);
            snapshots.RestoreHostCanon(e2);
        }

        private void OnCanonRequest(CanonRequest msg, NetPeerId from)
        {
            if (disposed) return;
            // After the end only the result is repeated: no canon, no lease (S11b).
            if (TrySendFinished(from) || MatchOver) return;
            LeaseRecord lease = journal.Active;
            if (lease != null && from == NetMatchContext.PeerOf(lease.PlayerId)) { RegrantWhenIdle(lease); return; }
            SendCanonIfBehind(from, msg.LastKnownSeq);
        }

        // The holder lost its lease's world: a new lease carries the start canon. While the host restores (a submission
        // being applied, a regrant) the holder gets its answer when that restore ends.
        private void RegrantWhenIdle(LeaseRecord lease)
        {
            if (hostRestore == null && !journal.HasSubmission(lease.LeaseId)) RegrantLease(lease);
        }

        // Never to the active lease's holder: its canon comes only inside LeaseGranted (a CanonUpdate would take its right to
        // act, and one with the lease's own number would make the lease a duplicate there).
        private void SendCanonIfBehind(NetPeerId peer, long lastKnownSeq)
        {
            if (IsActiveHolder(peer)) return;
            MatchSnapshotEnvelope last = MatchSnapshotService.LastPublished;
            if (last != null && lastKnownSeq < last.CanonSeq) host.SendTo(peer, new CanonUpdate { Envelope = last.ToDto() });
        }

        // ---- Host: a member drops and returns (S11c; the timer, the pause and the AI replacement are S18b's) ----

        // A dropped lease holder: the lease stays and the host waits without a timer.
        private void OnMemberLost(NetPeerId peer)
        {
            if (disposed || MatchOver) return;
            LeaseRecord lease = journal.Active;
            string playerId = NetMatchContext.PlayerIdOf(peer);
            if (lease == null || playerId == null || lease.PlayerId != playerId) return;
            Debug.LogWarning("[MP] Lease holder " + playerId + " lost: waiting for the return");
            if (turns != null && turns.ShowConnectionNotice(HolderLostText)) waitingNoticeFor = playerId;
        }

        // A member is back with its Hello.resume (Protocol.md §3.9). After the end only the result goes again (S11b).
        // Otherwise: the holder still on the active lease — playing it (A) or with its hand-in (B, the client repeats
        // TurnSubmitted and the journal answers) — gets nothing; a holder without the active lease (C, or a hand-in and a
        // lease that are older: the new lease was lost in the cut) gets the turn again the way a refusal regrants it; anyone
        // else gets the last canon when behind (a repeated old hand-in is answered by the journal).
        private void OnMemberReturned(NetPeerId peer, ResumeInfo resume)
        {
            if (disposed || TrySendFinished(peer) || MatchOver) return;
            PlayerSetupData player = NetMatchContext.PlayerOf(peer);
            LeaseRecord lease = journal.Active;
            bool isHolder = lease != null && player != null && lease.PlayerId == player.PlayerId;
            Debug.Log("[MP] " + (player?.PlayerId ?? peer.ToString()) + " returned" + (isHolder ? " (lease holder)" : ""));
            if (isHolder && waitingNoticeFor == player.PlayerId)
            {
                waitingNoticeFor = null;
                turns?.ShowOtherTurn(player, GameTurnController.WaitingForTurnText);
            }
            if (isHolder && resume.ActiveLeaseId == lease.LeaseId) return;
            if (isHolder) RegrantWhenIdle(lease);
            else SendCanonIfBehind(peer, resume.LastAppliedCanonSeq);
        }

        // Host (S11b): an elimination concluded in this world goes to everyone and to the chat.
        public void OnPlayerEliminated(PlayerSetupData player)
        {
            if (disposed || host == null || player == null) return;
            host.Broadcast(new PlayerEliminated { PlayerId = player.PlayerId, Round = turns != null ? turns.TurnNumber : 0 });
            ChatBridge.PostSystem(player.Nickname + " is defeated");
        }

        // Host (S11b): the match has finished in this world and the world is stable (PresentFinishedMatch). Its map,
        // captured once (FinalReview, this machine's player as the perspective), goes with the result to every human,
        // the eliminated included. A failed capture is tried again on the next ticks (MaxFinalCaptureAttempts in all), never
        // replaced by LastPublished; then the others are told the match stopped (MatchAborted(Error)) instead of waiting for
        // a result that never comes, and this machine keeps its finished map.
        public void OnMatchFinished(PlayerSetupData winner)
        {
            if (disposed || host == null || finished != null || finalPending) return;
            feed.Stop();
            finalPending = true;
            finalWinnerId = winner?.PlayerId;
            finalAttempts = 0;
            TryPublishFinal();
        }

        private void TryPublishFinal()
        {
            if (disposed || host == null || !finalPending) return;
            FinalSnapshotDto map;
            try { map = snapshots.CaptureFinal(NetMatchContext.LocalPlayerId); }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                if (++finalAttempts < MaxFinalCaptureAttempts)
                {
                    Debug.LogWarning("[MP] The final map could not be captured: trying again");
                    return;
                }
                finalPending = false;
                Debug.LogError("[MP] The final map could not be captured: the match stops for the others");
                Abort(FinalCaptureFailedText);
                return;
            }
            finalPending = false;
            PlayerSetupData winner = NetMatchContext.FindPlayer(finalWinnerId);
            finished = new MatchFinished
            {
                MatchId = NetMatchContext.MatchId, WinnerPlayerId = finalWinnerId, Round = turns != null ? turns.TurnNumber : 0,
                Snapshot = map,
            };
            host.Broadcast(finished);
            ChatBridge.PostSystem(finalWinnerId != null ? (winner?.Nickname ?? finalWinnerId) + " wins the match" : "The match ends in a draw");
            Debug.Log("[MP] Match finished: " + (finalWinnerId != null ? finalWinnerId + " wins" : "draw"));
        }

        // Host: the match is over — the peer gets the same MatchFinished again and true; the first check of a return
        // (S11c, S18b) and of a CanonRequest. false: the match goes on.
        internal bool TrySendFinished(NetPeerId peer)
        {
            if (disposed || host == null || finished == null) return false;
            host.SendTo(peer, finished);
            return true;
        }

        private void Wait((string, string) key, NetPeerId from)
        {
            if (!waiting.TryGetValue(key, out List<NetPeerId> peers)) waiting[key] = peers = new List<NetPeerId>();
            peers.Add(from);
        }

        // The answer to the holder and to every repeat that waited while the submission was Applying.
        private void Answer(HostRestoreContext ctx, INetMessage answer)
        {
            host.SendTo(NetMatchContext.PeerOf(ctx.PlayerId), answer);
            var key = (ctx.Msg.LeaseId, ctx.Msg.SubmissionId);
            if (!waiting.TryGetValue(key, out List<NetPeerId> peers)) return;
            waiting.Remove(key);
            foreach (NetPeerId peer in peers) host.SendTo(peer, answer);
        }

        private static TurnRejected Refusal(TurnSubmitted m, LeaseRejectReason reason, string text) =>
            new TurnRejected { LeaseId = m.LeaseId, SubmissionId = m.SubmissionId, Reason = reason, Text = text };

        private static LeaseGranted LeaseOf(LeaseRecord lease) => new LeaseGranted
        {
            LeaseId = lease.LeaseId, BaseCanonSeq = lease.BaseCanonSeq, DeadlineUtcMs = 0 /* S18a */,
            Envelope = lease.StartCanon.ToDto(),
        };

        private static string NewId() => Guid.NewGuid().ToString("N");

        // ---- Turn feed (S14a) ----

        // A batch of the turn played here: a client sends it to the host, the host straight to its viewer.
        private void SendFeed(FeedBatch batch)
        {
            if (disposed) return;
            if (client != null) { client.Send(batch); return; }
            NetPeerId peer = NetMatchContext.PeerOf(batch.ViewerPlayerId);
            if (peer.IsValid) host.SendTo(peer, batch);
        }

        // Host: the lease holder's batch goes on to its viewer. Only the holder of the active lease feeds; a batch for
        // the host's own player is shown here, one for the holder itself is dropped.
        private void OnFeedBatch(FeedBatch msg, NetPeerId from)
        {
            if (disposed || msg == null || !IsActiveHolder(from)) return;
            if (msg.ViewerPlayerId == NetMatchContext.LocalPlayerId) { ShowFeed(msg); return; }
            NetPeerId to = NetMatchContext.PeerOf(msg.ViewerPlayerId);
            if (to.IsValid && to != from) host.SendTo(to, msg);
        }

        // Host: the machine of the active lease's holder.
        private bool IsActiveHolder(NetPeerId peer)
        {
            LeaseRecord lease = journal.Active;
            return lease != null && NetMatchContext.PeerOf(lease.PlayerId) == peer;
        }

        // Host: the machine playing the turn now authors its encounters (Protocol.md §3.7) — the lease holder's, or the
        // host itself when no lease is out.
        private bool MayAuthorEncounter(NetPeerId peer) => journal.Active != null ? IsActiveHolder(peer) : peer == host.HostPeer;

        // The scene's picture of the others' turns (TurnFeedPresenter.Enqueue, S14b); the last bound scene's wins.
        public void ShowFeedIn(Action<FeedBatch> view) => feedView = view;

        // A batch for this machine's player goes to the picture — not while this machine plays its own turn, not after
        // the match's result, and not one of a turn a newer canon here already holds.
        private void ShowFeed(FeedBatch msg)
        {
            if (disposed || feedView == null || msg?.Events == null || msg.ViewerPlayerId != NetMatchContext.LocalPlayerId) return;
            if (myLease != null || result != null || msg.CanonSeq < CanonSeqHere) return;
            feedView(msg);
        }

        // ---- Client ----

        private void OnCanonUpdate(CanonUpdate msg, NetPeerId from)
        {
            if (disposed || msg?.Envelope == null) return;
            Receive(new Incoming { Envelope = MatchSnapshotEnvelope.FromDto(msg.Envelope) });
        }

        private void OnLeaseGranted(LeaseGranted msg, NetPeerId from)
        {
            if (disposed || msg?.Envelope == null) return;
            Receive(new Incoming { Envelope = MatchSnapshotEnvelope.FromDto(msg.Envelope), Lease = msg });
        }

        private void Receive(Incoming next)
        {
            // The match is over here (S11b) or ends (S11c): a late canon or lease is ignored.
            if (result != null || endingText != null) return;
            if (IsStale(next)) return;
            long seq = next.Envelope.CanonSeq;
            startedSinceCanon = null;
            if (MatchSnapshotService.IsApplying)
            {
                if (deferred == null || seq > deferred.Envelope.CanonSeq || (next.Lease != null && seq == deferred.Envelope.CanonSeq))
                    deferred = next;
                return;
            }
            Start(next);
        }

        private void Start(Incoming next)
        {
            autoSubmit = autoSubmitFinal = false;   // whatever was to be handed in belongs to the replaced world
            feed.Stop();                            // ... and so does the turn it was feeding
            if (next.Lease != null)
            {
                myLease = next.Lease;
                pending = null;
                Debug.Log("[MP] Lease " + myLease.LeaseId + " received on canon " + next.Envelope.CanonSeq);
            }
            else myLease = null;   // a canon replaces the lease's world: the right to act comes only with a lease
            snapshots.Apply(next.Envelope, next.Lease != null, MatchSaveValidation.Settled);
        }

        // Protocol.md §5: a duplicate or an older snapshot (not newer than the applied one, nor than the one being applied)
        // is ignored before anything of this machine's lease, hand-in or feed changes.
        private static bool IsStale(Incoming next)
        {
            long seq = next.Envelope.CanonSeq;
            if (!MatchSnapshotService.IsStaleCanon(seq) && seq > MatchSnapshotService.ApplyingCanonSeq) return false;
            Debug.Log("[MP] " + (next.Lease != null ? "Lease" : "Canon") + " " + seq + " ignored: not newer than this machine's");
            return true;
        }

        // The deferred snapshot is checked again: the apply that ended meanwhile may already hold its number.
        private void ApplyDeferred()
        {
            Incoming next = deferred;
            deferred = null;
            if (next != null && !IsStale(next)) Start(next);
        }

        private void OnTurnAccepted(TurnAccepted msg, NetPeerId from)
        {
            if (disposed || msg == null || pending == null || msg.LeaseId != pending.LeaseId || msg.SubmissionId != pending.SubmissionId) return;
            Debug.Log("[MP] Turn accepted as canon " + msg.AcceptedCanonSeq);
            pending = null;
            myLease = null;
        }

        private void OnTurnRejected(TurnRejected msg, NetPeerId from)
        {
            if (disposed || msg == null || pending == null || msg.LeaseId != pending.LeaseId || msg.SubmissionId != pending.SubmissionId) return;
            // A new lease with the turn's start canon follows.
            Debug.LogWarning("[MP] Turn rejected: " + msg.Reason + " " + msg.Text);
            pending = null;
        }

        // Another player's turn starts: shown now, or once the restore in progress ends.
        private void OnTurnStartedMessage(TurnStarted msg, NetPeerId from)
        {
            if (disposed || msg == null || result != null) return;
            startedSinceCanon = msg;
            if (!MatchSnapshotService.IsApplying && myLease == null) ShowStartedTurn();
        }

        // The host announces it in the chat too; the world shows it with the next canon or the final map.
        private void OnPlayerEliminatedMessage(PlayerEliminated msg, NetPeerId from)
        {
            if (disposed || msg == null) return;
            Debug.Log("[MP] " + msg.PlayerId + " eliminated in round " + msg.Round);
        }

        // The host's result (Protocol.md §3.10). The first valid header ends the match here: no lease, no hand-in, no
        // late canon; then the final map is applied once (after an apply already in progress). A repeat of the same
        // result (matchId + SHA-256) applies and shows nothing again, except after a failed apply; another result for
        // the same match is a protocol error and is ignored.
        private void OnMatchFinishedMessage(MatchFinished msg, NetPeerId from)
        {
            if (disposed || msg == null) return;
            string id = FinalId(msg);
            if (result != null)
            {
                if (id != resultId) { Debug.LogError("[MP] Another result for the same match: ignored"); return; }
                if (resultState == ResultState.Failed) StartResult();
                return;
            }
            if (snapshots.CheckFinal(msg, out string error) != MatchSnapshotService.AcceptResult.Accepted)
            {
                Debug.LogWarning("[MP] Match result rejected: " + error);
                return;
            }
            result = msg;
            resultId = id;
            pending = null;
            myLease = null;
            feed.Stop();
            deferred = null;
            startedSinceCanon = null;
            autoSubmit = autoSubmitFinal = false;
            turns?.CloseCommands();
            Debug.Log("[MP] Match result received: " + (string.IsNullOrEmpty(msg.WinnerPlayerId) ? "draw" : msg.WinnerPlayerId + " wins"));
            StartResult();
        }

        private void StartResult()
        {
            if (MatchSnapshotService.IsApplying) { resultState = ResultState.Waiting; return; }
            resultState = ResultState.Applying;
            snapshots.ApplyFinal(result);
        }

        private static string FinalId(MatchFinished m) =>
            m.MatchId + ":" + (m.Snapshot.Sha256 != null ? BitConverter.ToString(m.Snapshot.Sha256) : "");

        // ---- Client: the host leaves, the connection drops (S11c; S18b brings the timer and the pause) ----

        // The setup authority answers the host while the placement runs (S09): the match has not started yet.
        private static bool LaunchHandlesSession =>
            CitadelSetupController.AuthorityOverride is OnlineSetupAuthority setup && setup.IsActive;

        // The host left on purpose (Disconnect or MatchAborted with HostLeft).
        private void OnHostLeft()
        {
            if (disposed || client == null || LaunchHandlesSession) return;
            EndedByHost(OnlineSetupAuthority.HostLeftText);
        }

        // Any other end the host announces (Error: its failed restore, S10b, S11a) is answered the same way.
        private void OnMatchAborted(MatchAborted msg, NetPeerId from)
        {
            if (disposed || msg == null || msg.Reason == AbortReason.HostLeft || LaunchHandlesSession) return;   // OnHostLeft
            Debug.Log("[MP] The host aborted the match: " + msg.Text);
            EndedByHost(string.IsNullOrEmpty(msg.Text) ? OnlineSetupAuthority.HostStoppedText : msg.Text);
        }

        // Before the result: back to the menu with the reason. After it (the header taken, Protocol.md §3.10) the final
        // map stays; only the session closes, and the game menu leaves the match.
        private void EndedByHost(string text)
        {
            reconnecting = false;
            if (result != null)
            {
                Debug.Log("[MP] The host is gone after the result: the final map stays (" + text + ")");
                MultiplayerServices.Shutdown();
                return;
            }
            if (endingText != null) return;
            Debug.LogWarning("[MP] Leaving the match: " + text);
            endingText = text;
            TryEnd();
        }

        // A reload for a canon may be under way (the curtain takes one scene request at a time and would drop the
        // menu's), or an in-place apply may be rebuilding the scene (S12: the menu's exit would clear the match under
        // it): the exit waits for either and runs on the next Tick. The session stays open until then so that Tick keeps
        // coming; nothing is taken from it meanwhile.
        private void TryEnd()
        {
            if (disposed || endingText == null || SceneLoadCurtain.IsLoading || MatchSnapshotService.IsApplyingInPlace) return;
            string text = endingText;
            endingText = null;
            LeaveSession();
            exitToMenu(text);
        }

        // The scene's way out: the match is cleared (NetMatchContext.End with it), the menu shows the reason.
        private void ExitToMenu(string text)
        {
            MatchSceneAssembly.EndWithMessage(text, turns);
            SceneLoadCurtain.LoadScene(SceneNames.MainMenu);
        }

        // The transport dropped (not the host leaving): nothing of this machine's match is cleared — the world, the lease,
        // the handed-in turn stay — and the same token returns every ReconnectIntervalMs with them (Hello.resume). No
        // timer and no AI replacement (S18b). Once the final map is applied it stays without the host (§3.10); before that
        // (it is being applied, or it failed and needs the host's repeat) the return goes on.
        private void OnConnectionLost()
        {
            // Until the final map is up the host may still be needed: a return gets its result again (§3.9), a failed apply asks.
            if (disposed || LaunchHandlesSession || endingText != null || resultState == ResultState.Applied) return;
            if (!reconnecting) Debug.LogWarning("[MP] Connection lost — reconnecting");
            reconnecting = true;
            reconnectAtMs = nowMs + ReconnectIntervalMs;
            ShowReconnectNotice();
        }

        private void ShowReconnectNotice()
        {
            if (reconnecting && !reconnectNoticeShown && turns != null)
                reconnectNoticeShown = turns.ShowConnectionNotice(ReconnectingText);
        }

        private void TryReconnect()
        {
            if (disposed || !reconnecting || nowMs < reconnectAtMs) return;
            reconnectAtMs = nowMs + ReconnectIntervalMs;
            if (client.State == ClientState.Rejected)
            {
                // The host no longer takes this seat back: nothing to wait for until S18b decides what follows.
                reconnecting = false;
                Debug.LogError("[MP] The host refused the return: " + client.RejectedReason);
                return;
            }
            if (client.State != ClientState.Lost) return;   // an attempt is still under way
            client.Reconnect(CurrentResume());
        }

        // What this machine still has, for the host's branches A/B/C.
        internal ResumeInfo CurrentResume() => new ResumeInfo
        {
            LastAppliedCanonSeq = MatchSnapshotService.LastAppliedCanonSeq,
            ActiveLeaseId = myLease?.LeaseId, PendingSubmissionId = pending?.SubmissionId,
            ActiveEncounterIds = Array.Empty<string>(),   // S15b, S17b
        };

        // Back in the session: a turn handed in before or during the cut goes again (the journal answers it once), and the
        // picture from before the cut comes back.
        private void OnConnected()
        {
            if (disposed || !reconnecting) return;
            reconnecting = false;
            Debug.Log("[MP] Reconnected" + (pending != null ? ": the handed-in turn goes again" : ""));
            if (pending != null) client.Send(pending);
            if (!reconnectNoticeShown) return;
            reconnectNoticeShown = false;
            ShowTurnPicture();
        }

        // The current turn's own picture here, without a connection line: a client shows the others' turn, its handed-in
        // turn or its own map; the host shows the turn of an AI or a remote human, or its own map.
        private void ShowTurnPicture()
        {
            if (turns == null) return;
            if (client != null)
            {
                if (myLease == null) turns.ShowOtherTurn(turns.CurrentPlayer);
                else if (pending != null) turns.ShowTurnHandedIn();
                else turns.HideConnectionNotice();
                return;
            }
            PlayerSetupData current = turns.CurrentPlayer;
            if (current == null || current.IsLocalHuman) turns.HideConnectionNotice();
            else turns.ShowOtherTurn(current, current.Control == PlayerControl.RemoteHuman ? GameTurnController.WaitingForTurnText : null);
        }

        // The decisions channel's waiting line (S13b): never over the line of a lost connection (the client's reconnect,
        // the host's wait for a dropped holder), nor at the round start (no current turn to show it under).
        private bool ShowDecisionWait(string text) =>
            !disposed && turns != null && turns.CurrentPlayer != null && !reconnecting && waitingNoticeFor == null
            && turns.ShowConnectionNotice(text);

        // ... and after it the turn's own picture, unless a connection line has taken the place meanwhile.
        private void EndDecisionWait()
        {
            if (!disposed && !reconnecting && waitingNoticeFor == null) ShowTurnPicture();
        }

        private void ShowStartedTurn()
        {
            TurnStarted started = startedSinceCanon;
            if (started == null || turns == null || started.PlayerId == NetMatchContext.LocalPlayerId) return;
            turns.ShowOtherTurn(NetMatchContext.FindPlayer(started.PlayerId));
        }

        // This machine leaves through the game menu (S11c): a client says goodbye and the others go on; the host ends the
        // match for everyone (MatchAborted HostLeft — a MatchFinished already sent arrives first: the transport closes only
        // after every frame sent, Protocol.md §3.10). Then the session closes; the menu's exit clears the match.
        public void LeaveMatch()
        {
            if (disposed) return;
            Debug.Log("[MP] Leaving the match through the menu");
            host?.Broadcast(new MatchAborted { Reason = AbortReason.HostLeft, Text = OnlineSetupAuthority.HostLeftText });
            LeaveSession();
        }

        // Host: an error outside a restore that the match cannot go past: everyone is told (MatchAborted(Error)) and this
        // machine leaves for the menu once no scene load or in-place apply runs (TryEnd, as a client leaves).
        private void FailMatch(string text)
        {
            Debug.LogError("[MP] Match stopped: " + text);
            MultiplayerServices.BroadcastMatchError(host, text);
            if (endingText == null) endingText = text;
        }

        // This machine leaves the match: the host tells everyone first. false: the caller (the scene, or the snapshot
        // service) does its usual cleanup — FailReconstruction (ClearMatch → NetMatchContext.End) and the main menu.
        private bool Abort(string text)
        {
            Debug.LogWarning("[MP] Match aborted: " + text);
            MultiplayerServices.BroadcastMatchError(host, text);
            LeaveSession();
            return false;
        }

        // The end of this machine's session (after the host told the others why): a client says goodbye while still
        // connected, nothing is retried, and the next GameSession.ClearMatch ends the online match.
        private void LeaveSession()
        {
            reconnecting = false;
            MultiplayerServices.SendLeaving(client);
            NetMatchContext.EndsWithSession = true;
            MultiplayerServices.Shutdown();
        }
    }
}
