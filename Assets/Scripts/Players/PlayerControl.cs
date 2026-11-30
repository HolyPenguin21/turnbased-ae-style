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
}
