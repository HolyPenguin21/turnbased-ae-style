#if STEAMWORKS_NET
namespace Game.Net.Steam
{
    public static class SteamConfig
    {
        public const uint DevAppId = 480;          // Spacewar: the shared Steam test AppID
        public static uint AppId => DevAppId;      // replaced by the game's own AppID at release (S20)
        public const string GameKey = "rustmarch"; // required in lobby data: AppID 480 is shared by every developer
    }
}
#endif
