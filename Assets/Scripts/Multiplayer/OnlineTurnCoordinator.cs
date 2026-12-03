using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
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
    // in the active scene, apply by reloading it); tests record instead.
    internal interface IMatchSnapshots
    {
        MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId);
        // The checks on receipt without applying (MatchSnapshotService.TryAccept).
        MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error);
        // An incoming snapshot, with the duplicate filter: a client's CanonUpdate / LeaseGranted, a turn handed in at the host.
        void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation);
        // The host's return of its own world to its own canon (no duplicate filter).
        void RestoreHostCanon(MatchSnapshotEnvelope e);
    }

    internal sealed class SceneMatchSnapshots : IMatchSnapshots
    {
        public MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId) =>
            MatchSnapshotService.Capture(phase, leaseHolderPlayerId);

        public MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error) =>
            MatchSnapshotService.TryAccept(e, validation, out source, out error);

        public void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation) =>
            MatchSnapshotService.ApplyByReload(e, mayAct, validation);

        public void RestoreHostCanon(MatchSnapshotEnvelope e) => MatchSnapshotService.RestoreHostCanon(e);
    }

    // The turn authority of one online match (Docs/Multiplayer, S10b, S11a). One instance per match, created by
    // OnlineMatchLauncher before the Game scene and disposed only by NetMatchContext.End: every canon reloads the scene,
    // and the coordinator outlives it, binding to each new GameTurnController (Attach/Detach). It keeps no player or
    // scene objects between loads — only ids, the lease journal, the host's restore context and the client's lease.
    // Host: publishes a canon at the start of its own human turn; grants a remote human's turn as a lease; accepts the
    // handed-in turn in one idempotent operation (Applying → restore → Accepted → the same AdvanceToNextPlayer → Completed);
    // regrants the lease after a refusal; answers CanonRequest. Client: applies every CanonUpdate and LeaseGranted (one
    // waits while another apply runs), hands in its turn on End Turn, handles a failed restore (ask again, give up after
    // MaxClientFailures in a row).
    public sealed class OnlineTurnCoordinator : ITurnAuthority, IDisposable
    {
        public const int MaxClientFailures = 3;
        public const string HostRestoreFailedText = "The host could not restore the match state";
        public const string ClientRestoreFailedText = "Could not load the match state";
        public const string ApplyFailedText = "The host could not apply the turn";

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
        private GameTurnController turns;
        private bool disposed;

        // Host
        private readonly LeaseJournal journal = new LeaseJournal();
        private HostRestoreContext hostRestore;
        // Repeats of a submission that came while it was Applying: each gets the answer once it is known.
        private readonly Dictionary<(string, string), List<NetPeerId>> waiting = new Dictionary<(string, string), List<NetPeerId>>();

        // Client
        private Incoming deferred;              // the newest snapshot that came while another was being applied
        private int clientFailures;             // failed restores in a row
        private LeaseGranted myLease;           // the lease this machine plays; null = none
        private TurnSubmitted pending;          // the handed-in turn until TurnAccepted / TurnRejected
        private TurnStarted startedSinceCanon;  // the last turn start after the last canon (shown once a restore ends)

        public OnlineTurnCoordinator() : this(MultiplayerServices.Host, MultiplayerServices.Client) { }

        // Explicit sessions and snapshots (tests: Loopback sessions and a recording fake instead of the scene).
        // Session subscriptions cannot be removed: after Dispose the handlers go idle.
        internal OnlineTurnCoordinator(HostSession host, ClientSession client, IMatchSnapshots snapshots = null)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.snapshots = snapshots ?? new SceneMatchSnapshots();
            if (host != null)
            {
                host.Subscribe<CanonRequest>(OnCanonRequest);
                host.Subscribe<TurnSubmitted>(AcceptSubmission);
            }
            else
            {
                client.Subscribe<CanonUpdate>(OnCanonUpdate);
                client.Subscribe<LeaseGranted>(OnLeaseGranted);
                client.Subscribe<TurnAccepted>(OnTurnAccepted);
                client.Subscribe<TurnRejected>(OnTurnRejected);
                client.Subscribe<TurnStarted>(OnTurnStartedMessage);
            }
        }

        internal GameTurnController Turns => turns;
        internal bool IsDisposed => disposed;
        internal LeaseJournal Journal => journal;
        internal HostRestoreContext HostRestore => hostRestore;
        internal LeaseGranted ClientLease => myLease;
        internal TurnSubmitted PendingSubmission => pending;

        public void Attach(GameTurnController controller)
        {
            turns = controller;
            if (Debug.isDebugBuild && controller != null)
                Debug.Log("[MP] coordinator " + RuntimeHelpers.GetHashCode(this) + " attached to " + RuntimeHelpers.GetHashCode(controller));
        }

        public void Detach(GameTurnController controller)
        {
            if (ReferenceEquals(turns, controller)) turns = null;
        }

        // Every frame from MultiplayerServices, after the session ticks. Nothing per frame yet (S11b, S18a).
        public void Tick(long nowMs) { }

        // Host: a human's turn starts. Its own human: this world is the canon everyone else shows. A remote human: the
        // same canon is that player's lease (S11a).
        public void OnHumanTurnStarting(PlayerSetupData player)
        {
            if (disposed || host == null || player == null || !player.IsHuman) return;
            bool remote = player.Control == PlayerControl.RemoteHuman;
            try
            {
                MatchSnapshotEnvelope e = MatchSnapshotService.PublishCanon(
                    snapshots.Capture(SnapshotPhase.AwaitingConfirmation, remote ? player.PlayerId : null));
                if (remote) GrantLease(player.PlayerId, e);
                else host.Broadcast(new CanonUpdate { Envelope = e.ToDto() });
                Debug.Log("[MP] Canon " + e.CanonSeq + " published: turn of " + player.Nickname);
            }
            catch (Exception ex)
            {
                // The host's own turn goes on and the others keep the previous canon; a remote turn waits (S18a: timer).
                Debug.LogException(ex);
            }
        }

        // Host: every turn start goes to everyone (the lease id with a remote human's turn) and to the chat.
        public void OnTurnStarted(PlayerSetupData player)
        {
            if (disposed || host == null) return;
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
        // (then a new lease). The host and a client without a lease: false without a reason — the controller ends the turn.
        public bool TrySubmitLocalTurn(PlayerSetupData player, out string reason)
        {
            reason = null;
            if (disposed || client == null || myLease == null || player == null) return false;
            if (pending != null) return true;   // already handed in, waiting for the host
            if (turns != null && !turns.CanSaveMatch(out reason)) return false;
            MatchSnapshotEnvelope e;
            try { e = snapshots.Capture(SnapshotPhase.Settled, player.PlayerId); }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                reason = "The turn could not be handed in: " + ex.Message;
                return false;
            }
            pending = new TurnSubmitted
            {
                LeaseId = myLease.LeaseId, SubmissionId = NewId(), BaseCanonSeq = myLease.BaseCanonSeq, Final = false,
                Envelope = e.ToDto(),
            };
            client.Send(pending);
            Debug.Log("[MP] Turn handed in on lease " + pending.LeaseId);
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
            clientFailures = 0;
            ApplyDeferred();
            if (!MatchSnapshotService.IsApplying && myLease == null) ShowStartedTurn();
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
            if (++clientFailures >= MaxClientFailures) return Abort(ClientRestoreFailedText);
            if (deferred != null) ApplyDeferred();
            else MatchSnapshotService.RequestCanon(client, "failed restore");
            return true;
        }

        public void Dispose()
        {
            disposed = true;
            deferred = null;
            turns = null;
            hostRestore = null;
            myLease = null;
            pending = null;
            startedSinceCanon = null;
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
            NetPeerId holder = lease != null ? NetMatchContext.PeerOf(lease.PlayerId) : NetPeerId.None;
            if (lease == null || m.LeaseId != lease.LeaseId)
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongLease, "No such active lease.")); return; }
            if (from != holder)
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongSender, "Not the lease holder.")); return; }
            // A second submission while the lease's first one is applied, or while the host restores its own world.
            if (hostRestore != null || journal.HasSubmission(lease.LeaseId))
            { host.SendTo(from, Refusal(m, LeaseRejectReason.WrongLease, "The lease is being applied.")); return; }

            MatchSaveValidation validation = MatchSaveValidation.Settled;   // S11b: m.Final ? FinalTurnSubmission : Settled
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
                    // Only now the snapshot is the canon (a return and a save get it).
                    MatchSnapshotService.CommitCanon(ctx.Envelope);
                    var accepted = new TurnAccepted
                    {
                        LeaseId = ctx.Msg.LeaseId, SubmissionId = ctx.Msg.SubmissionId, AcceptedCanonSeq = ctx.Envelope.CanonSeq,
                    };
                    journal.SetSubmission(ctx.Msg.LeaseId, ctx.Msg.SubmissionId, SubmissionState.Accepted, accepted);
                    Answer(ctx, accepted);
                    ConcludeAndAdvance(ctx);
                    journal.SetSubmission(ctx.Msg.LeaseId, ctx.Msg.SubmissionId, SubmissionState.Completed, accepted);
                    journal.Close(ctx.Lease.LeaseId);
                    break;
                }
                case HostRestoreKind.Regrant:
                    // The host's world is on the new start canon: only now the holder gets the lease. A lease withdrawn
                    // meanwhile (S18a, S18b) is not sent.
                    if (!ReferenceEquals(journal.Active, ctx.Lease)) return;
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
        // restore (that would abort the match after the turn was already accepted).
        private void ConcludeAndAdvance(HostRestoreContext ctx)
        {
            if (turns == null) { Debug.LogError("[MP] No turn controller to conclude the turn of " + ctx.PlayerId); return; }
            try
            {
                // The restored world's player, not one from before the reload.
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

        // The one way to grant a turn again (a refusal, a failed apply, the holder's CanonRequest; S11c branch C): the start
        // canon gets a new number, the host returns its own world to it (RestoreHostCanon, never the incoming path), and
        // LeaseGranted goes out only after that restore (the Regrant branch of CompleteHostRestore).
        private void RegrantLease(LeaseRecord lease)
        {
            MatchSnapshotEnvelope e2 = MatchSnapshotService.PublishCanon(MatchSnapshotEnvelope.FromDto(lease.StartCanon.ToDto()));
            LeaseRecord next = journal.Grant(lease.Regranted(NewId(), e2));
            hostRestore = new HostRestoreContext { Kind = HostRestoreKind.Regrant, PlayerId = lease.PlayerId, Lease = next };
            Debug.Log("[MP] Regranting the turn of " + lease.PlayerId + " on canon " + e2.CanonSeq);
            snapshots.RestoreHostCanon(e2);
        }

        private void OnCanonRequest(CanonRequest msg, NetPeerId from)
        {
            if (disposed) return;
            LeaseRecord lease = journal.Active;
            if (lease != null && from == NetMatchContext.PeerOf(lease.PlayerId))
            {
                // The holder lost its lease's world: a new lease carries the start canon. While the host restores (a
                // submission being applied, a regrant) the holder gets its answer when that restore ends.
                if (hostRestore == null && !journal.HasSubmission(lease.LeaseId)) RegrantLease(lease);
                return;
            }
            MatchSnapshotEnvelope last = MatchSnapshotService.LastPublished;
            if (last != null && msg.LastKnownSeq < last.CanonSeq) host.SendTo(from, new CanonUpdate { Envelope = last.ToDto() });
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
            startedSinceCanon = null;
            if (MatchSnapshotService.IsApplying)
            {
                long seq = next.Envelope.CanonSeq;
                if (deferred == null || seq > deferred.Envelope.CanonSeq || (next.Lease != null && seq == deferred.Envelope.CanonSeq))
                    deferred = next;
                return;
            }
            Start(next);
        }

        private void Start(Incoming next)
        {
            if (next.Lease != null)
            {
                myLease = next.Lease;
                pending = null;
                Debug.Log("[MP] Lease " + myLease.LeaseId + " received on canon " + next.Envelope.CanonSeq);
            }
            else myLease = null;   // a canon replaces the lease's world: the right to act comes only with a lease
            snapshots.Apply(next.Envelope, next.Lease != null, MatchSaveValidation.Settled);
        }

        private void ApplyDeferred()
        {
            Incoming next = deferred;
            deferred = null;
            if (next != null) Start(next);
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
            if (disposed || msg == null) return;
            startedSinceCanon = msg;
            if (!MatchSnapshotService.IsApplying && myLease == null) ShowStartedTurn();
        }

        private void ShowStartedTurn()
        {
            TurnStarted started = startedSinceCanon;
            if (started == null || turns == null || started.PlayerId == NetMatchContext.LocalPlayerId) return;
            turns.ShowOtherTurn(NetMatchContext.FindPlayer(started.PlayerId));
        }

        // This machine leaves the match: the host tells everyone first. false: the caller (the scene, or the snapshot
        // service) does its usual cleanup — FailReconstruction (ClearMatch → NetMatchContext.End) and the main menu.
        private bool Abort(string text)
        {
            Debug.LogWarning("[MP] Match aborted: " + text);
            MultiplayerServices.BroadcastMatchError(host, text);
            MultiplayerServices.SendLeaving(client);
            NetMatchContext.EndsWithSession = true;
            MultiplayerServices.Shutdown();
            return false;
        }
    }
}
