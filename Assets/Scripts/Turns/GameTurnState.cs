using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Turns
{
    [Serializable]
    public sealed class PlayerTurnCount
    {
        public string PlayerId;
        public long CompletedTurns;
    }
    [Serializable]
    public sealed class PlayerTurnMessages
    {
        public string PlayerId;
        public string[] Messages;
    }

    // Settled human-turn position. Resuming this record must never call BeginPlayerTurn:
    // that method refills movement, AA and activation and may eliminate a player.
    [Serializable]
    public sealed class GameTurnState
    {
        public int Round;
        public string[] PlayerOrder;
        public int CurrentPlayerIndex;
        public PlayerTurnCount[] Completed;
        public string[] GreetingsShown;
        public PlayerTurnMessages[] PendingMessages;

        // The player whose settled turn this is (null when the index is out of range).
        public string CurrentPlayerId => PlayerOrder != null && CurrentPlayerIndex >= 0
            && CurrentPlayerIndex < PlayerOrder.Length ? PlayerOrder[CurrentPlayerIndex] : null;

        // Hotseat: the settled turn may belong to ANY living human, not one fixed player.
        // Returns that human after the full structural validation. FinalTurnSubmission (online, S11b): the acting human
        // may be eliminated — the lease holder lost on its own machine and hands its turn in. FinalReview has no acting
        // player: ValidateFinished.
        public Game.Players.PlayerSetupData ValidateHumanTurn(IEnumerable<Game.Players.PlayerSetupData> players,
            Game.Saves.MatchSaveValidation validation = Game.Saves.MatchSaveValidation.Settled)
        {
            if (validation == Game.Saves.MatchSaveValidation.FinalReview)
                throw new ArgumentException("A finished match has no acting player.", nameof(validation));
            var list = Participants(players);
            string currentId = CurrentPlayerId;
            var current = currentId == null ? null : list.FirstOrDefault(p => p.PlayerId == currentId);
            if (current == null || !current.IsHuman
                || (current.IsEliminated && validation != Game.Saves.MatchSaveValidation.FinalTurnSubmission))
                throw new ArgumentException("Saved turn is not a settled human turn.");
            Validate(list.Select(p => p.PlayerId), current.PlayerId);
            return current;
        }

        // The finished match's map (FinalReview, S11b): the same structure, but nobody acts — the index only keeps the
        // position the match ended on, and any participant (an AI, an eliminated one) may stand there.
        public void ValidateFinished(IEnumerable<Game.Players.PlayerSetupData> players)
        {
            var list = Participants(players);
            ValidatePosition(list.Select(p => p.PlayerId).ToArray(), null);
        }

        // The check of a decoded or prepared position in its validation mode: the acting human, or null for FinalReview.
        public Game.Players.PlayerSetupData ValidateTurn(IEnumerable<Game.Players.PlayerSetupData> players,
            Game.Saves.MatchSaveValidation validation)
        {
            if (validation != Game.Saves.MatchSaveValidation.FinalReview) return ValidateHumanTurn(players, validation);
            ValidateFinished(players);
            return null;
        }

        private static Game.Players.PlayerSetupData[] Participants(IEnumerable<Game.Players.PlayerSetupData> players)
        {
            var list = players?.ToArray() ?? throw new ArgumentNullException(nameof(players));
            if (list.Any(p => p == null)) throw new ArgumentException("Invalid match player identities.");
            return list;
        }

        public void Validate(IEnumerable<string> playerIds, string humanPlayerId)
        {
            var ids = playerIds?.ToArray() ?? throw new ArgumentNullException(nameof(playerIds));
            if (string.IsNullOrWhiteSpace(humanPlayerId) || !ids.Contains(humanPlayerId))
                throw new ArgumentException("Invalid match player identities.");
            ValidatePosition(ids, humanPlayerId);
        }

        // actingPlayerId null: no acting player (FinalReview).
        private void ValidatePosition(string[] ids, string actingPlayerId)
        {
            if (ids.Length == 0 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct().Count() != ids.Length)
                throw new ArgumentException("Invalid match player identities.");
            var known = new HashSet<string>(ids, StringComparer.Ordinal);
            if (Round < 1 || PlayerOrder == null || PlayerOrder.Length == 0
                || PlayerOrder.Distinct().Count() != PlayerOrder.Length
                || PlayerOrder.Any(id => id == null || !known.Contains(id))
                || CurrentPlayerIndex < 0 || CurrentPlayerIndex >= PlayerOrder.Length
                || (actingPlayerId != null && PlayerOrder[CurrentPlayerIndex] != actingPlayerId))
                throw new ArgumentException("Saved turn is not a settled human turn.");
            if (Completed == null || Completed.Length != ids.Length
                || Completed.Any(c => c == null || c.PlayerId == null || !known.Contains(c.PlayerId) || c.CompletedTurns < 0)
                || Completed.Select(c => c.PlayerId).Distinct().Count() != ids.Length)
                throw new ArgumentException("Invalid completed-turn history.");
            if (GreetingsShown == null || GreetingsShown.Any(id => id == null || !known.Contains(id))
                || GreetingsShown.Distinct().Count() != GreetingsShown.Length)
                throw new ArgumentException("Invalid greeting history.");
            if (PendingMessages == null || PendingMessages.Any(m => m == null || m.PlayerId == null
                    || !known.Contains(m.PlayerId) || m.Messages == null || m.Messages.Any(x => x == null))
                || PendingMessages.Select(m => m.PlayerId).Distinct().Count() != PendingMessages.Length)
                throw new ArgumentException("Invalid pending turn reports.");
        }
    }
}
