using System;
using System.Collections.Generic;
using Game.Net;

namespace Game.Multiplayer
{
    // The viewer's queue of turn feed events (S14b): kept in the order of their time at the playing machine (AtMs) and
    // played one after another. The lag is how late the next event is against the pace it happened at: the offset
    // between the two clocks is the smallest seen (arrival − AtMs, the fastest delivery), so the next event was due at
    // AtMs + offset. A lag over CatchUpLagMs plays at CatchUpFactor speed. Clear forgets the offset too: the next turn
    // may be played on another machine with another clock.
    public sealed class FeedQueue
    {
        public const long CatchUpLagMs = 3000;
        public const float CatchUpFactor = 3f;

        private readonly List<FeedEventDto> events = new List<FeedEventDto>();
        private long offsetMs;
        private bool hasOffset;

        public int Count => events.Count;

        // A batch's events, in AtMs order after the ones with the same or an earlier time.
        public void Enqueue(IReadOnlyList<FeedEventDto> batch, long nowMs)
        {
            if (batch == null) return;
            foreach (FeedEventDto e in batch)
            {
                long offset = nowMs - e.AtMs;
                offsetMs = hasOffset ? Math.Min(offsetMs, offset) : offset;
                hasOffset = true;
                int at = events.Count;
                while (at > 0 && events[at - 1].AtMs > e.AtMs) at--;
                events.Insert(at, e);
            }
        }

        public bool TryDequeue(out FeedEventDto e)
        {
            if (events.Count == 0) { e = default; return false; }
            e = events[0];
            events.RemoveAt(0);
            return true;
        }

        // How late the next event is now; 0 with nothing waiting.
        public long LagMs(long nowMs) => events.Count == 0 ? 0 : Math.Max(0, nowMs - (events[0].AtMs + offsetMs));

        public float Speed(long nowMs) => SpeedFor(LagMs(nowMs));

        public static float SpeedFor(long lagMs) => lagMs > CatchUpLagMs ? CatchUpFactor : 1f;

        public void Clear()
        {
            events.Clear();
            hasOffset = false;
            offsetMs = 0;
        }
    }
}
