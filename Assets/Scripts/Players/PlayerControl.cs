namespace Game.Players
{
    // Who drives a player. RemoteHuman is a person at another machine of an online match
    // (Game.Multiplayer.OnlineControlMapper assigns it); every fork on control must treat it as
    // "a person who is not at this screen".
    public enum PlayerControl
    {
        Ai = 0,
        LocalHuman = 1,
        RemoteHuman = 2,
    }

    public static class PlayerControlRules
    {
        // A person at THIS machine decides for the owner (single player, every hotseat human, the local online player).
        // RemoteHuman is decided elsewhere (its decisions on its own machine since S13b; its side of a challenge or a
        // battle by the AI policy until S15b/S17b); AI by its policy. Offline it is
        // exactly IsHuman (there is no RemoteHuman). Rules that ask "is this a person" keep reading IsHuman.
        public static bool IsDecidedHere(PlayerSetupData owner) => owner != null && owner.IsLocalHuman;
    }
}
