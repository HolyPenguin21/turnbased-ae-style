using System;
using System.Collections.Generic;
using Game.HexGrid;
using Game.Map;
using Game.Players;

namespace Game.Setup
{
    // Who decides citadel placement (S09). Offline (single player, hotseat, campaign) everything is local and this
    // machine starts the match. Online the host decides every placement and starts the match; a client places only its
    // own citadel when the host asks, then waits for the host's canon. The bridge sets the online authority through
    // CitadelSetupController.AuthorityOverride before the Game scene starts; GameSession.ClearMatch clears it.
    public interface ISetupAuthority
    {
        bool IncludeCollectionRewardEvents { get; }   // offline true, online false (MP-D12)
        bool IsLocal(PlayerSetupData player);         // does this person place the citadel on this machine
        bool DecidesPlacements { get; }               // offline and host: true; client: false
        bool StartsMatch { get; }                     // offline and host: true; client: false

        // After the intro, before the first placement turn; begin() starts the turn order (the host once every
        // client's map matches its own, a client after telling the host it is ready). Beyond the plan's contract
        // (owner's answer 2026-12-02): the bridge gets the controller here.
        void OnSetupReady(CitadelSetupController setup, HexMapLayout layout, Action begin);
        // A human's placement turn on the deciding machine (offline: nothing to tell).
        void OnPlacementTurn(PlayerSetupData player, IReadOnlyList<HexCoord> validHexes);
        // A client's own confirmed hex, for the host to decide.
        void OnLocalPlacementChosen(PlayerSetupData player, HexCoord hex);
        // The deciding machine finalized a placement (the host tells everyone).
        void OnPlacementDone(PlayerSetupData player, HexCoord hex);
        // Every citadel is placed and the map content is generated.
        void OnPlacementsFinished();
        // A launch step failed on this machine. Online: the launch stops for every machine (the host tells the others,
        // a client says goodbye, the session and the platform lobby close) and ends here through
        // setup.AbortLaunch(error); true. Offline, or once the online launch was already stopped: false, the caller
        // ends the launch itself.
        bool TryAbortLaunch(CitadelSetupController setup, Exception error);
    }

    // Single player, hotseat and campaign: every placement is decided here, as before S09.
    public sealed class OfflineSetupAuthority : ISetupAuthority
    {
        public bool IncludeCollectionRewardEvents => true;
        public bool IsLocal(PlayerSetupData player) => true;
        public bool DecidesPlacements => true;
        public bool StartsMatch => true;
        public void OnSetupReady(CitadelSetupController setup, HexMapLayout layout, Action begin) => begin();
        public void OnPlacementTurn(PlayerSetupData player, IReadOnlyList<HexCoord> validHexes) { }
        public void OnLocalPlacementChosen(PlayerSetupData player, HexCoord hex) =>
            throw new InvalidOperationException("Offline placements are decided on this machine.");
        public void OnPlacementDone(PlayerSetupData player, HexCoord hex) { }
        public void OnPlacementsFinished() { }
        public bool TryAbortLaunch(CitadelSetupController setup, Exception error) => false;
    }
}
