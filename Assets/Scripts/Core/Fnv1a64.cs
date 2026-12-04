namespace Game.Core
{
    // 64-bit FNV-1a — the one stable hash of the project (string.GetHashCode differs per process):
    // map art seeds, AI log fingerprints, the challenge/battle state digests that two machines compare.
    //     ulong h = Fnv1a64.Offset; h = Fnv1a64.Add(h, 42); h = Fnv1a64.Add(h, "text");
    public static class Fnv1a64
    {
        public const ulong Offset = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        // The four bytes of value, low byte first.
        public static ulong Add(ulong hash, int value)
        {
            unchecked
            {
                for (int i = 0; i < 4; i++)
                    hash = (hash ^ (byte)(value >> (8 * i))) * Prime;
            }
            return hash;
        }

        // One step per UTF-16 char (not per byte) — the form the existing seeds were built with.
        public static ulong Add(ulong hash, string text)
        {
            if (text == null) return hash;
            unchecked
            {
                foreach (char c in text)
                    hash = (hash ^ c) * Prime;
            }
            return hash;
        }

        public static ulong Of(string text) => Add(Offset, text);
    }
}
