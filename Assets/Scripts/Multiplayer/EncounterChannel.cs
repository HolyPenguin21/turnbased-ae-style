using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using Game.UI;
using UnityEngine;

namespace Game.Multiplayer
{
    // How a mirror is shown to its owner (the scene's challenge popup; tests record).
    internal enum MirrorShow { Shown, Busy, Unavailable }

    internal interface IEncounterView
    {
        // Shown: the popup presents it now. Busy: the popup shows something else — again on the next Tick. Unavailable:
        // it cannot be shown here (no popup in the scene): the authority's AI takes the side.
        MirrorShow Show(ChallengeMirror mirror);
    }

    // The scene's BattleAttackPopupUI. It is free when hidden, or when it still shows the result of a closed mirror.
    internal sealed class SceneEncounterView : IEncounterView
    {
        public MirrorShow Show(ChallengeMirror mirror)
        {
            BattleAttackPopupUI popup = UnityEngine.Object.FindAnyObjectByType<BattleAttackPopupUI>(FindObjectsInactive.Include);
            if (popup == null) return MirrorShow.Unavailable;
            if (popup.IsShowing && !popup.ShowsClosedMirror) return MirrorShow.Busy;
            return popup.BeginMirror(mirror) ? MirrorShow.Shown : MirrorShow.Unavailable;
        }
    }

    // The network side of live encounters (Protocol.md §3.7), one per online match: created, ticked and disposed by the
    // turn coordinator (owner decision 2026-12-04). Every message goes through the host: it learns an encounter's
    // authority and participants from its EncounterOpen and passes the authority's messages to the participants and theirs
    // to the authority (a message from anyone else is ignored). Each machine keeps its own ends (ChallengeMirror) by
    // encounter id; an EncounterOpen for this machine's player starts a mirror and shows it in the scene's popup. Until
    // S18b a message for a dropped machine is not kept (S18b resends the open and the journal on its return), so a
    // challenge is opened only with a connected person; a machine that left the match is taken out of its encounters.
    public sealed class EncounterChannel : IDisposable
    {
        public const string DesyncArgument = "-mpdesync";   // Dev: every mirror goes astray once after its first step

        private sealed class Route
        {
            public NetPeerId Authority;
            public readonly List<NetPeerId> Participants = new List<NetPeerId>();
        }

        private sealed class Link : IEncounterLink
        {
            private readonly EncounterChannel channel;
            public Link(EncounterChannel channel) { this.channel = channel; }
            public void Send(INetMessage message) => channel.SendFromHere(message);
            public bool IsConnected(string playerId) => channel.IsConnected(playerId);
        }

        private readonly HostSession host;      // null on a client
        private readonly ClientSession client;  // null on the host
        private readonly Func<GameConfig> config;
        private readonly Func<string, NetPeerId> peerOf;
        private readonly Func<string> localPlayerId;
        private readonly IEncounterView view;
        private readonly Func<ChallengeSetup, BuiltChallenge> build;
        private readonly Func<NetPeerId, bool> mayOpen;
        private readonly Link link;
        private readonly bool debugDesync;
        private readonly Dictionary<string, ChallengeMirror> ends = new Dictionary<string, ChallengeMirror>(StringComparer.Ordinal);
        private readonly Dictionary<string, Route> routes = new Dictionary<string, Route>(StringComparer.Ordinal);
        private readonly List<ChallengeMirror> toShow = new List<ChallengeMirror>();
        private readonly HashSet<ChallengeMirror> desynced = new HashSet<ChallengeMirror>();
        private bool disposed;

        // config: this match's GameConfig (the coordinator's scene); peerOf / localPlayerId: NetMatchContext's by default;
        // build: how a mirror rebuilds a challenge (EncounterSetupCodec.Build on this match's config and players by default);
        // mayOpen (host): whether a machine may author an encounter now — the turn coordinator's lease (everyone when null).
        internal EncounterChannel(HostSession host, ClientSession client, Func<GameConfig> config,
            Func<string, NetPeerId> peerOf = null, Func<string> localPlayerId = null, IEncounterView view = null,
            bool? debugDesync = null, Func<ChallengeSetup, BuiltChallenge> build = null, Func<NetPeerId, bool> mayOpen = null)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.config = config ?? (() => null);
            this.peerOf = peerOf ?? NetMatchContext.PeerOf;
            this.localPlayerId = localPlayerId ?? (() => NetMatchContext.LocalPlayerId);
            this.view = view ?? new SceneEncounterView();
            this.build = build ?? BuildHere;
            this.mayOpen = mayOpen ?? (_ => true);
            this.debugDesync = debugDesync ?? Array.IndexOf(Environment.GetCommandLineArgs(), DesyncArgument) >= 0;
            link = new Link(this);
            Subscribe<EncounterOpen>();
            Subscribe<EncounterInput>();
            Subscribe<EncounterStep>();
            Subscribe<EncounterResync>();
            Subscribe<EncounterClose>();
            Subscribe<EncounterResyncRequest>();
            Subscribe<EncounterFallback>();
            Subscribe<EncounterResynced>();
            if (host != null) host.MemberLeft += OnMemberLeft;
        }

        private void Subscribe<T>() where T : INetMessage
        {
            if (host != null) host.Subscribe<T>((m, from) => { if (!disposed) Relay(m, from); });
            else client.Subscribe<T>((m, from) => { if (!disposed) Deliver(m); });
        }

        internal GameConfig Config => config();
        internal bool IsDisposed => disposed;
        internal ChallengeMirror Find(string encounterId) =>
            encounterId != null && ends.TryGetValue(encounterId, out ChallengeMirror end) ? end : null;

        private NetPeerId LocalPeer => host != null ? host.HostPeer : client.LocalPeer;

        // The machine playing the turn starts a challenge (ChallengeMirror.StartAuthority).
        internal ChallengeMirror StartAuthority(Game.Combat.BattleChallengeSession session, ChallengeSetup setup, string remotePlayerId)
        {
            if (!Reaches(remotePlayerId)) return null;
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, setup, remotePlayerId, link);
            ends[end.EncounterId] = end;
            return end;
        }

        // Whether a challenge with this person can be opened now: they are connected (the same reading as the input timer).
        // Until S18b an open for a dropped machine is not kept, so a person not connected never sees it: the AI decides.
        internal bool Reaches(string playerId) => !disposed && IsConnected(playerId);

        // An EncounterOpen for this machine's player: a mirror, shown in the popup as soon as it is free. An open for an
        // encounter this machine already follows is a repeat (the journal comes next).
        internal ChallengeMirror OpenMirror(EncounterOpen open)
        {
            if (disposed || open?.EncounterId == null) return null;
            if (ends.TryGetValue(open.EncounterId, out ChallengeMirror known)) return known;
            if (open.Kind != EncounterKind.Challenge)
            {
                Debug.LogWarning("[MP] Encounter " + open.EncounterId + " of kind " + open.Kind + " is not handled here yet");
                return null;
            }
            ChallengeMirror mirror = ChallengeMirror.StartMirror(open, link, localPlayerId(), build);
            ends[open.EncounterId] = mirror;
            toShow.Add(mirror);
            ShowWaitingMirrors();
            return mirror;
        }

        private BuiltChallenge BuildHere(ChallengeSetup s)
        {
            GameConfig cfg = config() ?? throw new InvalidOperationException("No game config here.");
            return EncounterSetupCodec.Build(s, cfg, EncounterSetupCodec.Magnitudes(cfg), NetMatchContext.FindPlayer);
        }

        // Every frame from the coordinator: the ends' timers, the popup for a waiting mirror; finished ends are let go.
        public void Tick(long nowMs)
        {
            if (disposed) return;
            foreach (ChallengeMirror end in new List<ChallengeMirror>(ends.Values))
            {
                end.Tick(nowMs);
                if (debugDesync && !end.IsAuthority && end.AppliedSteps >= 1 && desynced.Add(end)) end.DebugCorrupt();
            }
            ShowWaitingMirrors();
            var finished = new List<string>();
            foreach (KeyValuePair<string, ChallengeMirror> pair in ends)
                if (pair.Value.Ended && !toShow.Contains(pair.Value)) finished.Add(pair.Key);
            foreach (string id in finished) { desynced.Remove(ends[id]); ends.Remove(id); }
        }

        private void ShowWaitingMirrors()
        {
            while (toShow.Count > 0 && !disposed)
            {
                ChallengeMirror mirror = toShow[0];
                if (mirror.Ended && !mirror.IsClosed) { toShow.RemoveAt(0); continue; }
                MirrorShow shown;
                try { shown = view.Show(mirror); }
                catch (Exception ex) { Debug.LogException(ex); shown = MirrorShow.Unavailable; }
                if (shown == MirrorShow.Busy) return;
                toShow.RemoveAt(0);
                if (shown == MirrorShow.Unavailable) mirror.Abandon("the challenge cannot be shown here");
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (host != null) host.MemberLeft -= OnMemberLeft;
            foreach (ChallengeMirror end in ends.Values) end.Cancel();
            ends.Clear();
            routes.Clear();
            toShow.Clear();
            desynced.Clear();
        }

        // ---- Sending ----

        private void SendFromHere(INetMessage message)
        {
            if (disposed) return;
            if (host != null) Relay(message, host.HostPeer);
            else if (client.State == ClientState.Connected) client.Send(message);
        }

        // Until S18b (owner decision 2026-12-04): the host by its roster; a client by its own link to the host, another
        // client counting as connected.
        private bool IsConnected(string playerId)
        {
            if (client != null) return client.State == ClientState.Connected;
            return host.IsConnected(peerOf(playerId));
        }

        // ---- Host: passing messages on ----

        private void Relay(INetMessage message, NetPeerId from)
        {
            string id = IdOf(message);
            if (id == null) return;
            if (message is EncounterOpen open)
            {
                if (!mayOpen(from) || routes.TryGetValue(id, out Route known) && known.Authority != from) { Ignored(message, from); return; }
                var route = new Route { Authority = from };
                foreach (string playerId in open.ParticipantPlayerIds ?? Array.Empty<string>())
                {
                    NetPeerId peer = peerOf(playerId);
                    if (peer.IsValid && peer != from && !route.Participants.Contains(peer)) route.Participants.Add(peer);
                }
                routes[id] = route;
                foreach (NetPeerId peer in route.Participants) Forward(peer, message);
                return;
            }
            if (!routes.TryGetValue(id, out Route r)) { Ignored(message, from); return; }
            if (FromAuthority(message))
            {
                if (from != r.Authority) { Ignored(message, from); return; }
                foreach (NetPeerId peer in r.Participants) Forward(peer, message);
                if (message is EncounterClose) routes.Remove(id);
            }
            else
            {
                if (!r.Participants.Contains(from)) { Ignored(message, from); return; }
                Forward(r.Authority, message);
            }
        }

        // Host: a machine left the match (its seat is gone, it never returns). Its person's side in this machine's challenges
        // goes to the AI; an encounter it was the authority of closes without a result for the others (its world never
        // applies one, and nobody else would close it).
        private void OnMemberLeft(NetPeerId peer)
        {
            if (disposed || !peer.IsValid) return;
            foreach (ChallengeMirror end in new List<ChallengeMirror>(ends.Values))
                if (end.IsAuthority && peerOf(end.RemotePlayerId) == peer) end.RemoteLeft();
            var orphaned = new List<string>();
            foreach (KeyValuePair<string, Route> pair in routes)
            {
                pair.Value.Participants.Remove(peer);
                if (pair.Value.Authority == peer) orphaned.Add(pair.Key);
            }
            foreach (string id in orphaned)
            {
                Route r = routes[id];
                routes.Remove(id);
                Debug.Log("[MP] Encounter " + id + " closed: its authority " + peer + " left the match");
                var close = new EncounterClose { EncounterId = id, Result = null };
                foreach (NetPeerId participant in r.Participants) Forward(participant, close);
            }
        }

        private void Forward(NetPeerId peer, INetMessage message)
        {
            if (peer == host.HostPeer) Deliver(message);
            else if (host.IsConnected(peer)) host.SendTo(peer, message);
        }

        private static void Ignored(INetMessage message, NetPeerId from) =>
            Debug.Log("[MP] " + message.Type + " for " + (IdOf(message) ?? "null") + " from " + from + " ignored");

        // ---- This machine's ends ----

        private void Deliver(INetMessage message)
        {
            if (message is EncounterOpen open) { OpenMirror(open); return; }
            Find(IdOf(message))?.Receive(message);
        }

        private static bool FromAuthority(INetMessage m) =>
            m is EncounterOpen || m is EncounterStep || m is EncounterResync || m is EncounterClose;

        private static string IdOf(INetMessage m)
        {
            switch (m)
            {
                case EncounterOpen x: return x.EncounterId;
                case EncounterInput x: return x.EncounterId;
                case EncounterStep x: return x.EncounterId;
                case EncounterResync x: return x.EncounterId;
                case EncounterClose x: return x.EncounterId;
                case EncounterResyncRequest x: return x.EncounterId;
                case EncounterFallback x: return x.EncounterId;
                case EncounterResynced x: return x.EncounterId;
                default: return null;
            }
        }
    }
}
