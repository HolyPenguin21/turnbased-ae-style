using System;
using System.Linq;
using Game.Campaign;
using Game.Setup;

namespace Game.Core
{
    public static partial class GameSession
    {
        public static IMatchRestoreSource PendingRestore { get; private set; }
        public static string RestoreNotice { get; set; }

        // How the prepared restore resumes online (S10b): the snapshot's phase and this machine's right to act. They
        // belong to PendingRestore and read as the offline defaults (Settled, true) whenever another request or none
        // is pending, so every path that replaces or clears PendingRestore also resets them.
        internal static Game.Turns.SnapshotPhase PendingResumePhase =>
            PendingRestore != null && ReferenceEquals(resumeSource, PendingRestore) ? resumePhase : Game.Turns.SnapshotPhase.Settled;
        internal static bool PendingResumeMayAct =>
            PendingRestore == null || !ReferenceEquals(resumeSource, PendingRestore) || resumeMayAct;
        // The validation mode of the prepared restore (S11b): FinalTurnSubmission resumes a turn whose acting human may be
        // eliminated, FinalReview restores the finished match's map without a turn. Settled otherwise, as above.
        internal static Game.Saves.MatchSaveValidation PendingResumeValidation =>
            PendingRestore != null && ReferenceEquals(resumeSource, PendingRestore) ? resumeValidation : Game.Saves.MatchSaveValidation.Settled;
        private static IMatchRestoreSource resumeSource;
        private static Game.Turns.SnapshotPhase resumePhase;
        private static bool resumeMayAct = true;
        private static Game.Saves.MatchSaveValidation resumeValidation;

        public static bool TryPrepareRestore(IMatchRestoreSource source, GameConfig config, out string error,
            Game.Turns.SnapshotPhase phase = Game.Turns.SnapshotPhase.Settled, bool mayAct = true,
            Game.Saves.MatchSaveValidation validation = Game.Saves.MatchSaveValidation.Settled)
        {
            try
            {
                ValidateRestore(source, config, validation);
                CommitPreparedRestore(source);
                resumeSource = source;
                resumePhase = phase;
                resumeMayAct = mayAct;
                resumeValidation = validation;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not prepare the saved match: " + ex.Message;
                return false;
            }
        }

        internal static void CommitPreparedRestore(IMatchRestoreSource source)
        {
            // Commit only after the entire detached input is accepted. No reset, deck
            // validation against today's profile, new MatchId or reward transaction here.
            Players = source.Players.ToList();
            Game.Players.LocalSeat.Reset();
            MatchId = source.MatchId;
            RewardsEligible = source.RewardsEligible;
            CampaignContext = source.CampaignContext;
            FinalResult = null;
            SetupError = null;
            RestoreNotice = null;
            ClearMapConditions();
            PendingRestore = source;
            PreparedLaunch = null;
            Stage = MatchSessionStage.Prepared;
        }

        // validation (S11b): the source was decoded in this mode. FinalTurnSubmission takes an eliminated acting human,
        // FinalReview has no acting player; both may leave no living human (an AI won).
        internal static void ValidateRestore(IMatchRestoreSource source, GameConfig config,
            Game.Saves.MatchSaveValidation validation = Game.Saves.MatchSaveValidation.Settled)
        {
            if (source == null || config == null) throw new ArgumentException("Missing saved match or game configuration.");
            if (string.IsNullOrWhiteSpace(source.MatchId) || source.Map == null || source.Turn == null || source.Identity == null
                || source.Players == null || source.Players.Count == 0 || source.Players.Any(p => p == null || p.IsNeutral))
                throw new ArgumentException("Incomplete saved match.");
            // Hotseat saves carry several humans; the campaign is strictly one. Every human keeps
            // a hand (an eliminated one too); the settled turn belongs to a living human.
            var humans = source.Players.Where(p => p.IsHuman).ToArray();
            bool settled = validation == Game.Saves.MatchSaveValidation.Settled;
            if (humans.Length == 0 || (source.CampaignContext != null && humans.Length != 1)
                || humans.Any(h => h.Hand == null) || (settled && humans.All(h => h.IsEliminated)))
                throw new ArgumentException("A saved match requires a living human and the restored human hands.");
            source.Identity.Validate();
            if (validation == Game.Saves.MatchSaveValidation.FinalReview) source.Turn.ValidateFinished(source.Players);
            else source.Turn.ValidateHumanTurn(source.Players, validation);
            if (source.CampaignContext != null && source.CampaignContext.MatchId != source.MatchId)
                throw new ArgumentException("Campaign and match identities differ.");
            Game.Terrain.HexMapLayoutPlanner.Validate(source.Map, config.mapGeneration);
            if (!CampaignMatchBridge.CanRestoreContext(source.CampaignContext, out string error))
                throw new ArgumentException(error);
            source.Validate(config);
        }

        internal static void CompleteRestore(IMatchRestoreSource source)
        {
            if (!ReferenceEquals(source, PendingRestore)) throw new InvalidOperationException("Saved match request changed during loading.");
            PendingRestore = null;
            resumeSource = null;
        }
    }
}
