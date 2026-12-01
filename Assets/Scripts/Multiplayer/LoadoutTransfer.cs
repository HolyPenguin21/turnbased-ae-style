using System;
using System.Text;
using Game.Cards;
using Game.Core;
using Game.Players;
using Game.Progression;
using Game.Saves;

namespace Game.Multiplayer
{
    // A player's deck on the wire (LobbyIntent SetDeck, later MatchStart): the frozen MatchLoadout state (SavedDeck) as
    // UTF-8 JSON, written by the same serializer that writes it into a match save (MatchWorldCapture/MatchWorldCodec).
    public static class LoadoutTransfer
    {
        // From the local collection, as an offline start builds it (GameSession.BuildLoadout); deckName is the deck's own.
        public static bool TryBuild(PlayerSetupData draft, out byte[] bytes, out string deckName, out string error)
        {
            bytes = null; deckName = null;
            if (draft == null) { error = "No player."; return false; }
            if (!GameSession.BuildLoadout(draft, out MatchLoadout loadout, out SavedDeck deck, out error)) return false;
            bytes = Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(loadout.CaptureState()));
            deckName = deck.name;
            return true;
        }

        // The host's check of a received deck: readable, every card known, and a legal deck (points, copies, faction
        // cards) by the current rules. The owner's collection is not visible here: the deck's own counts stand for it.
        public static bool TryRead(byte[] bytes, GameConfig config, out MatchLoadout loadout, out string error)
        {
            loadout = null; error = null;
            if (bytes == null || bytes.Length == 0) { error = "No deck."; return false; }
            if (config == null) throw new ArgumentNullException(nameof(config));
            try
            {
                var state = MatchSaveJson.Deserialize<SavedDeck>(Encoding.UTF8.GetString(bytes));
                var rules = new DeckRules(config.collectionDeckCatalog, config.collectionResearchCatalog);
                loadout = MatchLoadout.FromState(state, rules);
                if (!loadout.TryBuildPool(rules, out _, out error)) { loadout = null; return false; }
                return true;
            }
            catch (Exception ex)
            {
                loadout = null;
                error = ex.Message;
                return false;
            }
        }
    }
}
