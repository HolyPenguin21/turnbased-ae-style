using Game.Saves;
using Game.Turns;

namespace Game.Setup
{
    // A transient projection of owner state. This is a policy, not another match-state store.
    public struct MatchSaveConditions
    {
        // AwaitingConfirmation: the current human's turn has started and waits for its confirmation (S10a).
        // HumanTurn: the current player is a human; ActorEliminated: that player is eliminated (S11b).
        public bool HasMatch, HumanTurn, ActorEliminated, TurnConfirmed, AwaitingConfirmation;
        public bool GameOver, Restoring, Combat, Moving, Production, BlockingDecision, CardOperation;
    }

    public static class MatchSaveEligibility
    {
        // Settled is every offline save; AwaitingConfirmation only an online snapshot at the start of a turn.
        // validation (S11b): FinalTurnSubmission also takes an eliminated acting human (a lease holder that lost on its own
        // machine hands the turn in); FinalReview is the finished match's map — it needs the finished match, nothing else
        // (the end of the match has already stopped every action).
        public static string UnavailableReason(MatchSaveConditions state, SnapshotPhase phase = SnapshotPhase.Settled,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            if (!state.HasMatch) return "No active match to save.";
            if (validation == MatchSaveValidation.FinalReview)
                return !state.GameOver ? "The match has not finished." : state.Restoring ? "Wait for the match to finish loading." : null;
            if (state.GameOver) return "The match has finished.";
            if (state.Restoring) return "Wait for the match to finish loading.";
            if (!state.HumanTurn || (state.ActorEliminated && validation != MatchSaveValidation.FinalTurnSubmission))
                return "Save is available only on your turn.";
            if (phase == SnapshotPhase.Settled && (!state.TurnConfirmed || state.AwaitingConfirmation))
                return "Confirm your turn and wait for its opening actions.";
            if (phase == SnapshotPhase.AwaitingConfirmation && !state.AwaitingConfirmation) return "The turn has not reached its start.";
            return WorkInProgress(state);
        }

        // Work under way in the scene that a save would cut in half: an encounter, a movement, a Research / Production
        // challenge, an open decision, a card operation. Also the online in-place apply's rule (S12,
        // MatchSnapshotApplier.BlockingReason): the scene's reset would cut it off the same way. null = none.
        public static string WorkInProgress(MatchSaveConditions state)
        {
            if (state.Combat) return "Finish the encounter before saving.";
            if (state.Moving) return "Wait for every army to finish moving.";
            if (state.Production) return "Finish the Research / Production challenge.";
            if (state.BlockingDecision) return "Close the current decision or report before saving.";
            if (state.CardOperation) return "Finish or cancel the card operation before saving.";
            return null;
        }
    }
}
