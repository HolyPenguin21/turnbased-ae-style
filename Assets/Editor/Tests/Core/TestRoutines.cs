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
            var frames = new Frames(routine);
            while (frames.Step()) { }
        }

        // A routine frame by frame: each Step runs it (and the routines it yields, depth first) to its next frame (a
        // yielded null or wait). False once it has ended.
        internal sealed class Frames
        {
            private readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();

            public Frames(IEnumerator routine) => stack.Push(routine);

            public bool Done => stack.Count == 0;

            public bool Step()
            {
                while (stack.Count > 0)
                {
                    IEnumerator top = stack.Peek();
                    if (!top.MoveNext()) { stack.Pop(); continue; }
                    if (top.Current is IEnumerator nested) { stack.Push(nested); continue; }
                    return true;
                }
                return false;
            }
        }
    }
}
#endif
