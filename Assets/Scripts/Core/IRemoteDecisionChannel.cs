namespace Game.Core
{
    // How a decision of a remote human reaches their machine (the bridge implements it in S13b). Until then a
    // remote human's decision falls back to the AI policy (PlayerDecisionRouter.Decide, Remote route).
    public interface IRemoteDecisionChannel
    {
        bool IsAvailable { get; }
    }
}
