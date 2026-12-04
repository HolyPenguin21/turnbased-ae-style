#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;

namespace Game.EditorTests
{
    // Coroutines of the code under test, run to their end without a player loop.
    internal static class TestRoutines
    {
        // Runs a routine and every routine it yields, depth first, to the end. Other yielded values (null, waits)
        // are stepped over at once.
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
    }
}
#endif
