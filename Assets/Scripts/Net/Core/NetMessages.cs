using System;

namespace Game.Net
{
    // The message catalogue: every message that exists is registered here (Messages.md §1).
    public static class NetMessages
    {
        public static void RegisterAll(NetMessageCodec codec)
        {
            if (codec == null) throw new ArgumentNullException(nameof(codec));
            codec.Register(NetMessageType.Hello, Hello.Read);
            codec.Register(NetMessageType.Welcome, Welcome.Read);
            codec.Register(NetMessageType.Reject, Reject.Read);
            codec.Register(NetMessageType.Disconnect, Disconnect.Read);
            codec.Register(NetMessageType.Chunk, Chunk.Read);
            codec.Register(NetMessageType.Ping, Ping.Read);
            codec.Register(NetMessageType.Pong, Pong.Read);
            codec.Register(NetMessageType.RosterUpdate, RosterUpdate.Read);
            codec.Register(NetMessageType.Kick, Kick.Read);
            codec.Register(NetMessageType.LobbyStateMsg, LobbyStateMsg.Read);
            codec.Register(NetMessageType.LobbyIntentMsg, LobbyIntentMsg.Read);
            codec.Register(NetMessageType.MatchStart, MatchStart.Read);
            codec.Register(NetMessageType.MatchStartAck, MatchStartAck.Read);
            codec.Register(NetMessageType.PlacementTurn, PlacementTurn.Read);
            codec.Register(NetMessageType.PlacementChosen, PlacementChosen.Read);
            codec.Register(NetMessageType.PlacementDone, PlacementDone.Read);
            codec.Register(NetMessageType.CanonUpdate, CanonUpdate.Read);
            codec.Register(NetMessageType.LeaseGranted, LeaseGranted.Read);
            codec.Register(NetMessageType.TurnSubmitted, TurnSubmitted.Read);
            codec.Register(NetMessageType.TurnRejected, TurnRejected.Read);
            codec.Register(NetMessageType.LeaseRevoked, LeaseRevoked.Read);
            codec.Register(NetMessageType.TurnTimer, TurnTimer.Read);
            codec.Register(NetMessageType.CanonRequest, CanonRequest.Read);
            codec.Register(NetMessageType.TurnStarted, TurnStarted.Read);
            codec.Register(NetMessageType.TurnAccepted, TurnAccepted.Read);
            codec.Register(NetMessageType.DecisionRequest, DecisionRequest.Read);
            codec.Register(NetMessageType.DecisionResponse, DecisionResponse.Read);
            codec.Register(NetMessageType.DecisionCancelled, DecisionCancelled.Read);
            codec.Register(NetMessageType.DecisionClosed, DecisionClosed.Read);
            codec.Register(NetMessageType.FeedBatch, FeedBatch.Read);
            codec.Register(NetMessageType.EncounterOpen, EncounterOpen.Read);
            codec.Register(NetMessageType.EncounterInput, EncounterInput.Read);
            codec.Register(NetMessageType.EncounterStep, EncounterStep.Read);
            codec.Register(NetMessageType.EncounterResync, EncounterResync.Read);
            codec.Register(NetMessageType.EncounterClose, EncounterClose.Read);
            codec.Register(NetMessageType.EncounterResyncRequest, EncounterResyncRequest.Read);
            codec.Register(NetMessageType.EncounterFallback, EncounterFallback.Read);
            codec.Register(NetMessageType.EncounterResynced, EncounterResynced.Read);
            codec.Register(NetMessageType.ChatSend, ChatSend.Read);
            codec.Register(NetMessageType.ChatBroadcast, ChatBroadcast.Read);
            codec.Register(NetMessageType.ChatHistory, ChatHistory.Read);
            codec.Register(NetMessageType.MatchAborted, MatchAborted.Read);
            codec.Register(NetMessageType.PlayerEliminated, PlayerEliminated.Read);
            codec.Register(NetMessageType.MatchFinished, MatchFinished.Read);
        }
    }
}
