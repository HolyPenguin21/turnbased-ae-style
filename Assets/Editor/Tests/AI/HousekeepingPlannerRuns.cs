#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using Game.Ai.V2;

namespace Game.EditorTests
{
    // The pure Housekeeping planners run to their end, for unit tests of the planners. Kept out of
    // the stands (Stands/), so the stand folder can be removed without touching these tests.
    internal static class HousekeepingPlannerRuns
    {
        // The day plan / night plan of one hex, run to the end.
        internal static ReorganizationPlan Plan(LocalForceGroup group)
        {
            var plan = new ReorganizationPlan();
            TestRoutines.Drain(ArmyReorganizationPlanner.PlanRoutine(group, null, plan));
            return plan;
        }

        internal static NightFoldPlan PlanNight(LocalForceGroup group)
        {
            var plan = new NightFoldPlan();
            TestRoutines.Drain(HousekeepingNightFold.PlanRoutine(group, null, plan));
            return plan;
        }
    }
}
#endif
