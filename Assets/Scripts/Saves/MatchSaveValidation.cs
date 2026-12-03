namespace Game.Saves
{
    // How strictly a decoded match snapshot is validated (Docs/Multiplayer/Protocol.md §3.4 item 6, §3.10). Settled is every
    // save slot, load, MP save and canon. FinalTurnSubmission is only a client's turn handed in with the relaxed rule (S11b):
    // the last turn of an online match (one or no living participant left) or a turn in which the lease holder itself was
    // eliminated; and its acceptance by the host. FinalReview is only the host's finished-match map (MatchFinished): no
    // acting player, one or no survivor, an AI may have won. Every decode receives the mode explicitly: Capture's self-check,
    // Decode, MatchFileRestoreSource, ValidateData and the restore preparation (GameSession.TryPrepareRestore).
    public enum MatchSaveValidation
    {
        Settled = 0,
        FinalTurnSubmission = 1,
        FinalReview = 2,
    }
}
