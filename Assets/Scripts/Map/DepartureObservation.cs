using System.Collections.Generic;
using Game.HexGrid;
using Game.Players;

namespace Game.Map
{
    public readonly struct DepartureSighting
    {
        public readonly PlayerSetupData Viewer;
        public readonly ObservedArmy Payload;

        public DepartureSighting(PlayerSetupData viewer, ObservedArmy payload)
        {
            Viewer = viewer;
            Payload = payload;
        }
    }

    // Who sees an army step out of their sight, and what they may keep of it: every tracked viewer that saw the army at
    // `from` and does not see `to` remembers it as observed at `from`, standing at `to` — WHERE it went, never what is
    // on the hidden destination. Must run before the step is applied (it reads the army at `from`).
    // MapObservationSystem.CaptureDeparture stores the result in the viewers' memory.
    public static class DepartureObservation
    {
        public static List<DepartureSighting> Compute(ArmyData army, HexCoord from, HexCoord to)
        {
            var sightings = new List<DepartureSighting>();
            foreach (var viewer in VisionSystem.ViewersOf(from))
                if (HumanVisualMemory.Tracks(viewer) && !VisionSystem.IsVisible(viewer, to)
                    && MapObservationSystem.ObservedEnemyArmiesAt(viewer, from).Contains(army))
                    sightings.Add(new DepartureSighting(viewer, ObservedArmy.Capture(army, from, viewer).AtObservedEndpoint(to)));
            return sightings;
        }
    }
}
