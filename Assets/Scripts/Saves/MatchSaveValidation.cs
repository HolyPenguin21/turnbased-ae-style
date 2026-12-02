namespace Game.Saves
{
    // How strictly a decoded match snapshot is validated (Docs/Multiplayer/Protocol.md §3.4 item 6). Settled is every
    // save slot, load, MP save and canon. FinalTurnSubmission is only the client's last turn of an online match (one or no
    // living participant left) and its acceptance by the host; its rule comes with S11b. Every decode receives the mode
    // explicitly: Capture's self-check, Decode, MatchFileRestoreSource and ValidateData.
    public enum MatchSaveValidation
    {
        Settled = 0,
        FinalTurnSubmission = 1,
    }
}
