using System;
using Game.Core;
using Game.Map;
using Game.Saves;
using Game.Turns;
using UnityEngine;

namespace Game.Setup
{
    public static class MatchRestoreCoordinator
    {
        // Development builds only (manual check of S10b §8): fail the next restore once.
        internal const string DebugFailNextRestoreKey = "mp.debug.failNextRestore";

        // The prepared restore in a freshly loaded scene (CitadelSetupController).
        public static void RestorePending(GameConfig config, HexMap map, GameTurnController turns, HexSelectionController selection) =>
            RestoreInto(GameSession.PendingRestore, config, map, turns, selection,
                GameSession.PendingResumePhase, GameSession.PendingResumeMayAct);

        // The one restore of a prepared source into a scene: a loaded one (RestorePending) or the open one after its
        // reset (the online in-place apply, S12). source must be GameSession.PendingRestore (CompleteRestore checks it);
        // its validation mode is the prepared one. Ends in the turn authority's OnRestoreCompleted.
        internal static void RestoreInto(IMatchRestoreSource source, GameConfig config, HexMap map,
            GameTurnController turns, HexSelectionController selection, SnapshotPhase phase, bool mayAct)
        {
            if (Debug.isDebugBuild && PlayerPrefs.GetInt(DebugFailNextRestoreKey) == 1)
            {
                PlayerPrefs.DeleteKey(DebugFailNextRestoreKey);
                throw new InvalidOperationException("Debug: forced restore failure.");
            }
            if (source == null || !ReferenceEquals(source, GameSession.PendingRestore))
                throw new InvalidOperationException("No saved match is prepared.");
            if (map == null || turns == null || selection == null) throw new ArgumentException("Saved match scene dependencies are missing.");
            // CompleteRestore clears the pending resume values: read them first.
            MatchSaveValidation validation = GameSession.PendingResumeValidation;
            GameSession.ValidateRestore(source, config, validation);
            using (MatchRestoreScope.Begin())
            {
                source.Identity.Reserve();
                selection.ClearGrowthPresentation();
                source.RestoreWorld(map);
                source.RestoreKnowledge();
                GameSession.BeginPresentationBinding();
                source.RestorePresentation(selection);
                selection.ValidateRememberedVisualCoverage();
                // Generation ran before restored bonuses/events existed. Rebuild their derived
                // markers now, with complete knowledge, without publishing gameplay events.
                map.GetComponent<MapResourceDisplay>()?.RefreshAll();
                map.GetComponent<MapEventDisplay>()?.RefreshAll();
            }
            // One presentation bind after complete world+knowledge. This resumes a settled
            // turn rather than performing any of the new-game / new-round side effects.
            // The online finished match's map (S11b) enters the finished view instead: no turn at all.
            if (validation == MatchSaveValidation.FinalReview) turns.ResumeFinished(source.Turn);
            else turns.ResumeGame(source.Turn, phase, mayAct, validation);
            selection.RefreshGrowthVisibility();
            GameSession.CompleteRestore(source);
            GameSession.MarkRunning();
            // The one point after a complete restore (online: S10b and the stages after it).
            turns.TurnAuthority?.OnRestoreCompleted(phase);
        }
    }
}
