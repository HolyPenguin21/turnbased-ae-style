using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.UI;
using UnityEngine;

namespace Game.Multiplayer
{
    // Citadel placement of an online match (S09, Protocol.md §3.2–§3.3). The host decides: it waits until every
    // client's map matches its own (MatchStartAck), runs the placement order, tells everyone each human's turn
    // (PlacementTurn) and every final hex (PlacementDone), and starts the match. A client tells the host it is ready,
    // places its own citadel when asked (PlacementChosen) and applies the host's placements; afterwards it waits for
    // the host's first canon (S10b). Created by OnlineMatchLauncher for one match and handed to the setup controller
    // through CitadelSetupController.AuthorityOverride; session subscriptions cannot be removed, so the handlers of an
    // authority that is no longer the override go idle.
    public sealed class OnlineSetupAuthority : ISetupAuthority
    {
        public const string PlacingText = "Placing the citadel…";
        public const string WaitingForHostText = "Waiting for the host…";
        public const string MismatchText = "Map generation mismatch";
        public const string LeftText = "A player left before the match started.";
        public const string HostLeftText = "The host left the match.";
        public const string HostStoppedText = "The host stopped the match.";   // MatchAborted without a text

        private readonly HostSession host;          // null on a client
        private readonly ClientSession client;      // null on the host
        private readonly string matchId;
        private readonly string hostPlayerId;
        private readonly HashSet<NetPeerId> expectedAcks = new HashSet<NetPeerId>();   // host: every client
        private readonly Dictionary<NetPeerId, byte[]> acks = new Dictionary<NetPeerId, byte[]>();
        private readonly Queue<Action> early = new Queue<Action>();                     // client: before the scene is ready
        private CitadelSetupController setup;
        private byte[] ownHash;
        private Action begin;
        private bool started, finished;
        private string pendingAbort;
        private PopupPanelUI popup;
        private bool popupShown;

        // host: the host session and its clients' peers; client: the client session. hostPlayerId names the host's
        // player for the waiting line.
        internal OnlineSetupAuthority(HostSession host, ClientSession client, string matchId, string hostPlayerId,
            IEnumerable<NetPeerId> clientPeers)
        {
            if ((host == null) == (client == null)) throw new ArgumentException("Exactly one session is required.");
            this.host = host;
            this.client = client;
            this.matchId = matchId ?? throw new ArgumentNullException(nameof(matchId));
            this.hostPlayerId = hostPlayerId;
            if (host != null)
            {
                if (clientPeers != null)
                    foreach (NetPeerId peer in clientPeers)
                        if (peer.IsValid) expectedAcks.Add(peer);
                host.Subscribe<MatchStartAck>(OnAck);
                host.Subscribe<PlacementChosen>(OnChosen);
                host.MemberLeft += OnMemberLeft;
            }
            else
            {
                client.Subscribe<PlacementTurn>(OnTurn);
                client.Subscribe<PlacementDone>(OnDone);
                client.Subscribe<MatchAborted>(OnAborted);
                client.HostLeft += OnHostLeft;   // the room went idle at MatchStart; S11c answers it in the match
            }
        }

        public bool IncludeCollectionRewardEvents => false;   // MP-D12
        public bool IsLocal(PlayerSetupData player) => PlayerControlRules.IsDecidedHere(player);
        public bool DecidesPlacements => host != null;
        public bool StartsMatch => host != null;
        internal bool IsActive => !finished && ReferenceEquals(CitadelSetupController.AuthorityOverride, this);

        // sha256 of the layout as a save writes it: equal on every machine that generated the same map.
        internal static byte[] LayoutHash(HexMapLayout layout) =>
            MatchSaveCodec.Sha256(Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(layout)));

        public void OnSetupReady(CitadelSetupController setup, HexMapLayout layout, Action begin)
        {
            this.setup = setup;
            popup = UnityEngine.Object.FindAnyObjectByType<PopupPanelUI>(FindObjectsInactive.Include);
            if (pendingAbort != null) { Abort(pendingAbort, tellOthers: false); return; }   // the others were told
            if (host != null)
            {
                ownHash = LayoutHash(layout);
                this.begin = begin;
                TryBegin();
                return;
            }
            client.Send(new MatchStartAck { MatchId = matchId, LayoutHash = LayoutHash(layout) });
            Debug.Log("[MP] Map ready, waiting for the host's placement order");
            begin();
            while (early.Count > 0 && IsActive) early.Dequeue()();
        }

        public void OnPlacementTurn(PlayerSetupData player, IReadOnlyList<HexCoord> validHexes)
        {
            if (host == null || player == null) return;
            var hexes = new HexDto[validHexes?.Count ?? 0];
            for (int i = 0; i < hexes.Length; i++) hexes[i] = new HexDto(validHexes[i].Q, validHexes[i].R);
            host.Broadcast(new PlacementTurn { PlayerId = player.PlayerId, ValidHexes = hexes });
            if (IsLocal(player)) HidePopup();
            else ShowPopup(player, PlacingText);
        }

        public void OnLocalPlacementChosen(PlayerSetupData player, HexCoord hex)
        {
            if (client == null) throw new InvalidOperationException("The host decides its own placements.");
            client.Send(new PlacementChosen { PlayerId = player.PlayerId, Hex = new HexDto(hex.Q, hex.R) });
        }

        public void OnPlacementDone(PlayerSetupData player, HexCoord hex)
        {
            if (host == null || player == null) return;
            host.Broadcast(new PlacementDone { PlayerId = player.PlayerId, Hex = new HexDto(hex.Q, hex.R) });
            HidePopup();
        }

        public void OnPlacementsFinished()
        {
            finished = true;
            Unsubscribe();
            if (host != null)
            {
                HidePopup();
                return;
            }
            // The client's world is a draft until the host's first canon replaces it (S10b).
            ShowPopup(NetMatchContext.FindPlayer(hostPlayerId), WaitingForHostText);
        }

        // Also after OnPlacementsFinished: a host whose first turn fails still stops the clients waiting for its canon
        // (their turn coordinators answer MatchAborted). Not once this launch ended (GameSession.ClearMatch cleared the
        // override). Before OnSetupReady (map generation) the controller comes from the caller.
        public bool TryAbortLaunch(CitadelSetupController setup, Exception error)
        {
            if (setup == null || error == null || !ReferenceEquals(CitadelSetupController.AuthorityOverride, this))
                return false;
            if (this.setup == null) this.setup = setup;
            Abort(error.Message, tellOthers: true, error);
            return true;
        }

        // --- host ---------------------------------------------------------------------------------------------------

        private void OnAck(MatchStartAck msg, NetPeerId from)
        {
            if (!IsActive || started || msg.MatchId != matchId || !expectedAcks.Contains(from)) return;
            acks[from] = msg.LayoutHash ?? Array.Empty<byte>();
            TryBegin();
        }

        // The placement order starts once the host's own map and every client's are ready and equal.
        private void TryBegin()
        {
            if (started || begin == null || !IsActive) return;
            foreach (NetPeerId peer in expectedAcks)
                if (!acks.ContainsKey(peer)) return;
            foreach (KeyValuePair<NetPeerId, byte[]> ack in acks)
                if (ack.Value == null || ownHash == null || !ack.Value.SequenceEqual(ownHash))
                {
                    Debug.LogError("[MP] Map of " + ack.Key + " differs from the host's");
                    Abort(MismatchText, tellOthers: true);
                    return;
                }
            started = true;
            Debug.Log("[MP] Every map matches; placement starts");
            begin();
        }

        private void OnChosen(PlacementChosen msg, NetPeerId from)
        {
            if (!IsActive || setup == null || !started) return;
            PlayerSetupData player = NetMatchContext.PlayerOf(from);
            if (player == null || player.PlayerId != msg.PlayerId
                || !setup.ApplyRemotePlacement(player, new HexCoord(msg.Hex.Q, msg.Hex.R)))
                Debug.LogWarning("[MP] Placement of " + msg.PlayerId + " from " + from + " refused: not its turn");
        }

        // Before the match a member that leaves cannot come back (Protocol §3.9 starts with the match): stop for all.
        private void OnMemberLeft(NetPeerId peer)
        {
            if (!IsActive || !expectedAcks.Contains(peer)) return;
            Abort(LeftText, tellOthers: true);
        }

        // --- client -------------------------------------------------------------------------------------------------

        private void OnTurn(PlacementTurn msg, NetPeerId from) => RunWhenReady(() =>
        {
            PlayerSetupData player = NetMatchContext.FindPlayer(msg.PlayerId);
            if (player == null) { Debug.LogWarning("[MP] Placement turn of unknown player " + msg.PlayerId); return; }
            if (!IsLocal(player)) { ShowPopup(player, PlacingText); return; }
            HidePopup();
            var hexes = new List<HexCoord>();
            foreach (HexDto hex in msg.ValidHexes ?? Array.Empty<HexDto>()) hexes.Add(new HexCoord(hex.Q, hex.R));
            if (!setup.BeginRemoteChosenPlacement(player, hexes))
                Debug.LogWarning("[MP] Placement turn of " + msg.PlayerId + " is out of order");
        });

        private void OnDone(PlacementDone msg, NetPeerId from) => RunWhenReady(() =>
        {
            PlayerSetupData player = NetMatchContext.FindPlayer(msg.PlayerId);
            HidePopup();   // before the last placement shows the waiting line
            if (player == null || !setup.ApplyPlacementDone(player, new HexCoord(msg.Hex.Q, msg.Hex.R)))
                Debug.LogWarning("[MP] Placement of " + msg.PlayerId + " is out of order");
        });

        private void OnAborted(MatchAborted msg, NetPeerId from)
        {
            if (!IsActive) return;
            Debug.Log("[MP] The host aborted the match: " + msg.Text);
            Abort(string.IsNullOrEmpty(msg.Text) ? HostStoppedText : msg.Text, tellOthers: false);
        }

        private void OnHostLeft()
        {
            if (!IsActive) return;
            Abort(HostLeftText, tellOthers: false);
        }

        private void RunWhenReady(Action action)
        {
            if (!IsActive) return;
            if (setup == null) early.Enqueue(action);
            else action();
        }

        // --- both ---------------------------------------------------------------------------------------------------

        // The launch ends for this machine (and, from the host, for everyone): the session and the platform lobby are
        // closed, then this machine goes back to the menu with the reason (or its own error), also if closing failed.
        private void Abort(string reason, bool tellOthers, Exception error = null)
        {
            if (tellOthers && pendingAbort == null) MultiplayerServices.BroadcastMatchError(host, reason);
            if (setup == null) { pendingAbort = reason; return; }   // this scene is still loading: OnSetupReady ends it
            finished = true;
            Unsubscribe();
            HidePopup();
            try { MultiplayerServices.EndSessionAndLeaveLobby(client); }
            finally { setup.AbortLaunch(error ?? new InvalidOperationException(reason)); }
        }

        private void Unsubscribe()
        {
            if (host != null) host.MemberLeft -= OnMemberLeft;
            else client.HostLeft -= OnHostLeft;
        }

        private void ShowPopup(PlayerSetupData player, string text)
        {
            if (popup == null) return;
            popup.ShowForOther(player, text);
            popupShown = true;
        }

        private void HidePopup()
        {
            if (!popupShown || popup == null) return;
            popupShown = false;
            popup.Hide();
        }
    }
}
