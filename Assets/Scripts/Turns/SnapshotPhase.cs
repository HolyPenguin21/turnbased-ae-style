namespace Game.Turns
{
    // When a match snapshot is taken (Docs/Multiplayer/Protocol.md §5). Settled: the current human's turn is confirmed and
    // its opening actions are done (the only phase of an offline save). AwaitingConfirmation: the turn has reached its
    // start and waits for the "Your turn" confirmation (an online canon at the start of a turn). Travels in the
    // snapshot envelope only; the save format does not carry it. The values are on the wire (SnapshotPhaseByte).
    public enum SnapshotPhase
    {
        Settled = 0,
        AwaitingConfirmation = 1,
    }
}
