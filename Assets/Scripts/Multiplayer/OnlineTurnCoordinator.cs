using System;
using System.Runtime.CompilerServices;
using Game.Net;
using Game.Players;
using Game.Turns;
using UnityEngine;

namespace Game.Multiplayer
{
    // The turn authority of one online match (Docs/Multiplayer, S10b; the lease comes with S11a). One instance per match,
    // created by OnlineMatchLauncher before the Game scene and disposed only by NetMatchContext.End: every canon reloads
    // the scene, and the coordinator outlives it, binding to each new GameTurnController (Attach/Detach). It keeps no
    // player or scene objects between loads. In this stage: the host publishes a canon at the start of its own human
    // turn and answers CanonRequest; a client applies every CanonUpdate (one waits while another apply runs) and handles
    // a failed restore (ask again, give up after MaxClientFailures in a row).
    public sealed class OnlineTurnCoordinator : ITurnAuthority, IDisposable
    {
        public const int MaxClientFailures = 3;
        public const string HostRestoreFailedText = "The host could not restore the match state";
        public const string ClientRestoreFailedText = "Could not load the match state";

        private readonly HostSession host;      // null on a client
        private readonly ClientSession client;  // null on the host
        private readonly Action<MatchSnapshotEnvelope, bool> apply;
        private GameTurnController turns;
        private MatchSnapshotEnvelope deferred; // client: the newest canon that came while another was being applied
        private int clientFailures;             // client: failed restores in a row
        private bool disposed;

        public OnlineTurnCoordinator() : this(MultiplayerServices.Host, MultiplayerServices.Client) { }

        // Explicit sessions and apply (tests: Loopback sessions and a recording apply instead of a scene reload).
        // Session subscriptions cannot be removed: after Dispose the handlers go idle.
        internal OnlineTurnCoordinator(HostSession host, ClientSession client, Action<MatchSnapshotEnvelope, bool> apply = null)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.apply = apply ?? ((e, mayAct) => MatchSnapshotService.ApplyByReload(e, mayAct));
            if (host != null) host.Subscribe<CanonRequest>(OnCanonRequest);
            else client.Subscribe<CanonUpdate>(OnCanonUpdate);
        }

        internal GameTurnController Turns => turns;
        internal bool IsDisposed => disposed;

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

        // Host: its own human's turn starts — this world is the canon everyone else shows. (A remote human: S11a.)
        public void OnHumanTurnStarting(PlayerSetupData player)
        {
            if (disposed || host == null || player == null || player.Control != PlayerControl.LocalHuman) return;
            try
            {
                MatchSnapshotEnvelope e = MatchSnapshotService.PublishCanon(
                    MatchSnapshotService.Capture(SnapshotPhase.AwaitingConfirmation, null));
                host.Broadcast(new CanonUpdate { Envelope = e.ToDto() });
                Debug.Log("[MP] Canon " + e.CanonSeq + " published: turn of " + player.Nickname);
            }
            catch (Exception ex)
            {
                // The host's turn goes on; the others keep the previous canon.
                Debug.LogException(ex);
            }
        }

        public void OnRestoreCompleted(SnapshotPhase phase)
        {
            MatchSnapshotService.EndApply(true);
            if (disposed) return;
            clientFailures = 0;
            ApplyDeferred();
        }

        public bool OnRestoreFailed(Exception error)
        {
            Debug.LogException(error);
            MatchSnapshotService.EndApply(false);
            if (disposed) return false;
            if (host != null) return Abort(HostRestoreFailedText);
            if (++clientFailures >= MaxClientFailures) return Abort(ClientRestoreFailedText);
            if (deferred != null) ApplyDeferred();
            else
            {
                Debug.Log("[MP] CanonRequest after a failed restore (last applied " + MatchSnapshotService.LastAppliedCanonSeq + ")");
                client.Send(new CanonRequest { LastKnownSeq = MatchSnapshotService.LastAppliedCanonSeq });
            }
            return true;
        }

        public void Dispose()
        {
            disposed = true;
            deferred = null;
            turns = null;
        }

        private void OnCanonUpdate(CanonUpdate msg, NetPeerId from)
        {
            if (disposed || msg?.Envelope == null) return;
            MatchSnapshotEnvelope e = MatchSnapshotEnvelope.FromDto(msg.Envelope);
            if (MatchSnapshotService.IsApplying)
            {
                if (deferred == null || e.CanonSeq > deferred.CanonSeq) deferred = e;
                return;
            }
            apply(e, false);
        }

        private void OnCanonRequest(CanonRequest msg, NetPeerId from)
        {
            if (disposed) return;
            MatchSnapshotEnvelope last = MatchSnapshotService.LastPublished;
            if (last != null && msg.LastKnownSeq < last.CanonSeq) host.SendTo(from, new CanonUpdate { Envelope = last.ToDto() });
        }

        private void ApplyDeferred()
        {
            MatchSnapshotEnvelope next = deferred;
            deferred = null;
            if (next != null) apply(next, false);
        }

        // This machine leaves the match: the host tells everyone first. false: the caller (the scene, or the snapshot
        // service) does its usual cleanup — FailReconstruction (ClearMatch → NetMatchContext.End) and the main menu.
        private bool Abort(string text)
        {
            Debug.LogWarning("[MP] Match aborted: " + text);
            if (host != null) host.Broadcast(new MatchAborted { Reason = AbortReason.Error, Text = text });
            else if (client.State == ClientState.Connected) client.Send(new Disconnect { Reason = DisconnectReason.Normal, Text = "Left" });
            NetMatchContext.EndsWithSession = true;
            MultiplayerServices.Shutdown();
            return false;
        }
    }
}
