using System.Collections.Generic;
using Game.Players;
using Game.Terrain;

namespace Game.Setup
{
    // Plain data/logic manager for the pre-game setup screen — deliberately has no UI
    // references, so the rules (random nickname, random unused colour, first player is
    // human) are easy to reason about independently of how the panel presents them.
    // The nickname/colour rules themselves are PlayerSlotRules (shared with the online lobby room).
    public class GameSetupModel
    {
        // Map-shape choices — passed to GameSession by GameSetupController.OnStartGameClicked,
        // then read by HexMapGenerator once the Game scene loads. Medium/Arid match
        // MapGenerationSettings' own design-time defaults, so a setup panel that never touches
        // these dropdowns still produces the same map as before this feature existed.
        public MapSize MapSize { get; set; } = MapSize.Medium;
        public Biome Biome { get; set; } = Biome.Arid;

        private readonly System.Random rng = new System.Random();

        public List<PlayerSetupData> Players { get; } = new List<PlayerSetupData>();
        public int MinPlayers { get; }
        public int MaxPlayers { get; }

        public bool CanAddPlayer => Players.Count < MaxPlayers;
        public bool CanRemovePlayer => Players.Count > MinPlayers;

        public GameSetupModel(int minPlayers, int maxPlayers)
        {
            MinPlayers = minPlayers;
            MaxPlayers = maxPlayers;
        }

        public PlayerSetupData AddPlayer()
        {
            if (!CanAddPlayer)
                return null;

            // First player (the human) defaults to the one real faction; everyone else
            // defaults to Random — the project owner's own call on the default lineup.
            var data = new PlayerSetupData
            {
                Nickname = PlayerSlotRules.PickNickname(Players.ConvertAll(p => p.Nickname), rng),
                ColorIndex = PlayerSlotRules.PickColorIndex(Players.Count, Players.ConvertAll(p => p.ColorIndex), rng),
                Faction = Players.Count == 0 ? Faction.IronConcord : Faction.Random,
                IsHuman = Players.Count == 0 // first player added defaults to human, the rest AI
            };
            Players.Add(data);
            return data;
        }

        public void RemovePlayer(PlayerSetupData data)
        {
            if (!CanRemovePlayer)
                return;
            Players.Remove(data);
        }
    }
}
