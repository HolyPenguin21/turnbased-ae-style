namespace Game.Turns
{
    // The turn's extension point for an online match (Docs/Multiplayer, S10b, S11a, S11b). Offline the
    // controller has none (TurnAuthority == null) and every call below is skipped.
    public interface ITurnAuthority
    {
        // Only from BeginPlayerTurn (a fresh start of a human's turn), after Phase = AwaitingConfirmation and BEFORE
        // PresentHumanTurnStart: the "Your turn" popup opens a MatchDecision, which would forbid the snapshot.
        void OnHumanTurnStarting(Game.Players.PlayerSetupData player);
        // Any turn's start (a human, an AI, the neutrals = null), from BeginPlayerTurn: for a human after
        // OnHumanTurnStarting (an online lease is granted by then), for the others at the start of their branch (S11a).
        void OnTurnStarted(Game.Players.PlayerSetupData player);
        // End Turn of an online client: true — the turn was handed in (the controller waits for the host); false with a
        // reason — refused (a client never ends a turn in its own world, also without a lease); false without a reason —
        // the host: the controller ends the turn itself (S11a). Offline there is no authority.
        bool TrySubmitLocalTurn(Game.Players.PlayerSetupData player, out string reason);
        // This machine is a client holding an active lease (S11b): an elimination at it stays in its world only.
        bool IsLeaseHolderClient { get; }
        // Where a decision asked now stands (S13b): the round, the phase and this machine's active lease (null for none).
        Game.Core.DecisionContext CurrentDecisionContext { get; }
        // Hand the turn in as soon as the match can be saved (each frame of the authority's tick). final: with the relaxed
        // check FinalTurnSubmission — the match ended at this machine or the holder itself fell (S11b); false: an ordinary
        // hand-in (the turn timer, S18a).
        void RequestAutoSubmit(bool final);
        // Host only (S11b): an elimination was concluded (the network announces it).
        void OnPlayerEliminated(Game.Players.PlayerSetupData player);
        // Host only (S11b): the match has finished and its world is stable (PresentFinishedMatch); null winner = a draw.
        void OnMatchFinished(Game.Players.PlayerSetupData winner);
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
