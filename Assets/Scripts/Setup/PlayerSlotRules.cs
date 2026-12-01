using System.Collections.Generic;
using Game.Players;
using Game.Styles;

namespace Game.Setup
{
    // The defaults of a player slot, shared by the offline setup panel (GameSetupModel, GameSetupController) and the
    // online lobby room: a nickname nobody has yet, a colour by join order, and Random resolved to a real faction.
    // Randomness is the caller's System.Random, so the rules hold no state of their own.
    public static class PlayerSlotRules
    {
        public static readonly string[] NamePool =
        {
            "Vex", "Kryll", "Draven", "Mordak", "Sable", "Rurik", "Thane", "Vashti",
            "Korrin", "Halden", "Ysolde", "Grimm", "Cassia", "Orlan", "Tessek", "Brynn"
        };

        // Default colour for the first three players, in join order — just what a new player
        // starts with, not a reservation; anyone can still repick via their row's own colour
        // dropdown (PlayerRowUI). Players beyond this bag fall back to a random unused colour.
        // Indices are into PlayerColorPalette.Colors (0=Cobalt, 4=Brick Red, 1=Sage Green).
        public static readonly int[] DefaultColorIndicesByOrder = { 0, 4, 1 };

        // "Random" is a setup-time placeholder, never itself a real faction (see Faction's own
        // comment): it becomes one of these exactly once, before the Game scene sees the players.
        private static readonly Faction[] RandomizableFactions = { Faction.IronConcord, Faction.Ashen, Faction.Vessels };

        // A name from the pool that nobody has yet; once the pool is exhausted, repeats are allowed.
        public static string PickNickname(IEnumerable<string> taken, System.Random rng)
        {
            var available = new List<string>(NamePool);
            if (taken != null)
                foreach (string name in taken)
                    available.Remove(name);

            if (available.Count == 0)
                return NamePool[rng.Next(0, NamePool.Length)];

            return available[rng.Next(0, available.Count)];
        }

        // The new player's join-order position picks its default colour, as long as that
        // default isn't already taken (e.g. an earlier player repicked into it by hand) — in
        // which case, same as running past the end of DefaultColorIndicesByOrder, it just
        // falls back to a random unused colour.
        public static int PickColorIndex(int order, ICollection<int> taken, System.Random rng)
        {
            if (order >= 0 && order < DefaultColorIndicesByOrder.Length)
            {
                int candidate = DefaultColorIndicesByOrder[order];
                if (taken == null || !taken.Contains(candidate))
                    return candidate;
            }

            var available = new List<int>();
            for (int i = 0; i < PlayerColorPalette.Colors.Length; i++)
                if (IsColorFree(i, taken))
                    available.Add(i);

            if (available.Count == 0)
                // Pool exhausted, allow repeats — still never Neutral's reserved slot, which
                // NeutralColorIndex guarantees sits last in the array.
                return rng.Next(0, PlayerColorPalette.NeutralColorIndex);

            return available[rng.Next(0, available.Count)];
        }

        // Random → one of IronConcord/Ashen/Vessels; any other faction is returned as it is.
        public static Faction ResolveRandomFaction(Faction faction, System.Random rng) =>
            faction == Faction.Random ? RandomizableFactions[rng.Next(0, RandomizableFactions.Length)] : faction;

        // A player colour of the palette (never Neutral's) that no other player holds.
        public static bool IsColorFree(int colorIndex, IEnumerable<int> takenByOthers)
        {
            if (colorIndex < 0 || colorIndex >= PlayerColorPalette.Colors.Length
                || colorIndex == PlayerColorPalette.NeutralColorIndex) return false;
            if (takenByOthers != null)
                foreach (int taken in takenByOthers)
                    if (taken == colorIndex) return false;
            return true;
        }
    }
}
