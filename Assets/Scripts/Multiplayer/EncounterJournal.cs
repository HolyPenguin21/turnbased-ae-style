using System;
using System.Collections.Generic;
using Game.Net;

namespace Game.Multiplayer
{
    // The authority's record of an encounter (Protocol.md §3.7): every accepted input in order, numbered from 1, with the
    // digest after it. A mirror that went astray rebuilds from it (EncounterResync); a mirror's EncounterResynced is
    // checked against it. Shared by challenges (S15b) and battles (S17b).
    public sealed class EncounterJournal
    {
        private readonly List<JournalEntryDto> entries = new List<JournalEntryDto>();

        public int Count => entries.Count;

        // stepSeq must be the next number (Count + 1): the journal has no gaps.
        public void Append(int stepSeq, byte[] input, ulong digest)
        {
            if (stepSeq != entries.Count + 1)
                throw new ArgumentOutOfRangeException(nameof(stepSeq), stepSeq, "The next step is " + (entries.Count + 1));
            entries.Add(new JournalEntryDto { StepSeq = stepSeq, Input = (byte[])input?.Clone(), Digest = digest });
        }

        // Steps 1..upTo (clamped to what is recorded), each its own copy.
        public JournalEntryDto[] Snapshot(int upTo)
        {
            int n = Math.Max(0, Math.Min(upTo, entries.Count));
            var copy = new JournalEntryDto[n];
            for (int i = 0; i < n; i++)
                copy[i] = new JournalEntryDto { StepSeq = entries[i].StepSeq, Input = (byte[])entries[i].Input?.Clone(), Digest = entries[i].Digest };
            return copy;
        }

        public ulong DigestAt(int stepSeq)
        {
            if (stepSeq < 1 || stepSeq > entries.Count) throw new ArgumentOutOfRangeException(nameof(stepSeq));
            return entries[stepSeq - 1].Digest;
        }
    }
}
