using System;
using System.Collections.Generic;

namespace Game.Net.Chat
{
    // At most maxMessages per sender in any windowMs (Protocol.md §3.8: 5 in 5 s). A refused line is not counted.
    internal sealed class ChatRateLimiter
    {
        private readonly int maxMessages;
        private readonly long windowMs;
        private readonly Dictionary<NetPeerId, Queue<long>> accepted = new Dictionary<NetPeerId, Queue<long>>();

        internal ChatRateLimiter(int maxMessages = 5, long windowMs = 5000)
        {
            if (maxMessages <= 0) throw new ArgumentOutOfRangeException(nameof(maxMessages));
            if (windowMs <= 0) throw new ArgumentOutOfRangeException(nameof(windowMs));
            this.maxMessages = maxMessages;
            this.windowMs = windowMs;
        }

        internal bool TryAccept(NetPeerId sender, long nowMs)
        {
            if (!accepted.TryGetValue(sender, out Queue<long> times))
                accepted.Add(sender, times = new Queue<long>(maxMessages));
            while (times.Count > 0 && nowMs - times.Peek() >= windowMs) times.Dequeue();
            if (times.Count >= maxMessages) return false;
            times.Enqueue(nowMs);
            return true;
        }
    }
}
