#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Multiplayer;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S14b: the viewer's feed queue — events in the order they happened, the lag against that pace and the catch-up speed.
    public sealed class FeedQueueTests
    {
        private static FeedEventDto At(long atMs, int armyId = 0) =>
            new FeedEventDto { Kind = FeedEventKind.ArmyPath, AtMs = atMs, ArmyId = armyId };

        [Test] public void CatchUpSpeed()
        {
            Assert.That(FeedQueue.SpeedFor(4000), Is.EqualTo(3f));
            Assert.That(FeedQueue.SpeedFor(2999), Is.EqualTo(1f));
            Assert.That(FeedQueue.SpeedFor(0), Is.EqualTo(1f));

            // Arrived at once (the clocks differ by 100 000 ms): the event is due when it arrives.
            var queue = new FeedQueue();
            queue.Enqueue(new[] { At(5000) }, 105000);
            Assert.That(queue.LagMs(105000), Is.EqualTo(0));
            Assert.That(queue.Speed(107000), Is.EqualTo(1f), "2 s behind");
            Assert.That(queue.LagMs(109000), Is.EqualTo(4000));
            Assert.That(queue.Speed(109000), Is.EqualTo(3f), "4 s behind");
        }

        [Test] public void EventsPlayInTheOrderTheyHappened()
        {
            var queue = new FeedQueue();
            queue.Enqueue(new[] { At(100, 1), At(300, 3) }, 1000);
            queue.Enqueue(new[] { At(200, 2), At(300, 4) }, 1000);
            var order = new List<int>();
            while (queue.TryDequeue(out FeedEventDto e)) order.Add(e.ArmyId);
            Assert.That(order, Is.EqualTo(new[] { 1, 2, 3, 4 }), "by time; the same time keeps the arrival order");
            Assert.That(queue.LagMs(5000), Is.EqualTo(0), "nothing waits");
        }

        [Test] public void TheFastestDeliverySetsThePaceAndClearForgetsIt()
        {
            var queue = new FeedQueue();
            queue.Enqueue(new[] { At(0) }, 3000);        // a slow first delivery
            queue.Enqueue(new[] { At(1000) }, 3100);     // a fast one: the offset is 2100
            Assert.That(queue.LagMs(3100), Is.EqualTo(1000), "the first event was due at 2100");

            queue.Clear();
            Assert.That(queue.Count, Is.EqualTo(0));
            queue.Enqueue(new[] { At(0) }, 9000);         // another machine's clock
            Assert.That(queue.LagMs(9000), Is.EqualTo(0));
        }
    }
}
#endif
