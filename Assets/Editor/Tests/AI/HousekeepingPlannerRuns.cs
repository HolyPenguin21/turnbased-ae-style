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
        // Runs a paced AI routine to its end, nested routines included.
        internal static void Drain(IEnumerator routine)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                if (top.Current is IEnumerator nested) stack.Push(nested);
            }
        }

        // The day plan / night plan of one hex, run to the end.
        internal static ReorganizationPlan Plan(LocalForceGroup group)
        {
            var plan = new ReorganizationPlan();
            Drain(ArmyReorganizationPlanner.PlanRoutine(group, null, plan));
            return plan;
        }

        internal static NightFoldPlan PlanNight(LocalForceGroup group)
        {
            var plan = new NightFoldPlan();
            Drain(HousekeepingNightFold.PlanRoutine(group, null, plan));
            return plan;
        }
    }
}
#endif
