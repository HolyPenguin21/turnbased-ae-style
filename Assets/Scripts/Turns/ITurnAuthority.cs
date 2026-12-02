namespace Game.Turns
{
    // The turn's extension point for an online match (Docs/Multiplayer, S10b; S11a/S11b fill it further). Offline the
    // controller has none (TurnAuthority == null) and every call below is skipped.
    public interface ITurnAuthority
    {
        // Only from BeginPlayerTurn (a fresh start of a human's turn), after Phase = AwaitingConfirmation and BEFORE
        // PresentHumanTurnStart: the "Your turn" popup opens a MatchDecision, which would forbid the snapshot.
        void OnHumanTurnStarting(Game.Players.PlayerSetupData player);
        // Only from MatchRestoreCoordinator, AFTER GameSession.CompleteRestore and MarkRunning: the one point for work
        // that needs the fully restored match (S11a, S12, S19).
        void OnRestoreCompleted(SnapshotPhase phase);
        // A restore failed (an exception in the scene or a failed preparation before the load). true: the authority took
        // the restore over (the scene neither clears the match nor goes to the menu); false: the scene's usual handling.
        bool OnRestoreFailed(System.Exception error);
        // Binding to the current scene's controller (GameTurnController.OnEnable / OnDisable). The authority's own state
        // is not touched.
        void Attach(GameTurnController turns);
        void Detach(GameTurnController turns);
    }

    // The match's authority that outlives scene reloads. Only its owner sets and clears it (NetMatchContext: created with
    // the online match, cleared by NetMatchContext.End).
    public static class TurnAuthoritySlot
    {
        public static ITurnAuthority Current { get; private set; }
        public static void Set(ITurnAuthority authority) => Current = authority;
        public static void Clear() => Current = null;
    }
}
