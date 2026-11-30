namespace Game.Net
{
    // Message numbers from Docs/Multiplayer/Protocol.md §3. Never renumber: the value is on the wire.
    public enum NetMessageType : ushort
    {
        Hello = 1, Welcome = 2, Reject = 3, Disconnect = 4, Chunk = 5, Ping = 6, Pong = 7, RosterUpdate = 8, Kick = 9,
        LobbyStateMsg = 20, LobbyIntentMsg = 21, /*22 is the host's local intent, never sent*/ MatchStart = 23, MatchStartAck = 24,
        PlacementTurn = 40, PlacementChosen = 41, PlacementDone = 42,
        CanonUpdate = 50, LeaseGranted = 51, TurnSubmitted = 52, TurnRejected = 53, LeaseRevoked = 54,
        TurnTimer = 55, CanonRequest = 56, TurnStarted = 57, TurnAccepted = 58,
        DecisionRequest = 70, DecisionResponse = 71, DecisionCancelled = 72, DecisionClosed = 73,
        FeedBatch = 80,
        EncounterOpen = 100, EncounterInput = 101, EncounterStep = 102, EncounterResync = 103, EncounterClose = 104,
        EncounterResyncRequest = 105, EncounterFallback = 106, EncounterResynced = 107,
        ChatSend = 130, ChatBroadcast = 131, ChatHistory = 132,
        MatchPaused = 140, MatchResumed = 141, PlayerReplacedByAi = 142, MatchAborted = 143,
        PlayerEliminated = 150, MatchFinished = 151,
    }
}
