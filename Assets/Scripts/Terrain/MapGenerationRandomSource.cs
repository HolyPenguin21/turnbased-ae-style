namespace Game.Terrain
{
    // The one random stream of a new match's map generation: terrain (HexMapGenerator), citadel candidates and the
    // content passes (resources, neutral armies, events). Offline it is Unity's own stream, as before. An online match
    // seeds it from the host's MatchStart (S09) so every machine builds the same map; GameSession.ClearMatch returns it
    // to Unity's stream.
    public static class MapGenerationRandomSource
    {
        public static IMapGenerationRandom Current { get; private set; } = UnityMapGenerationRandom.Shared;
        public static void UseSeed(int seed) => Current = new SeededMapGenerationRandom(seed);
        public static void UseUnity() => Current = UnityMapGenerationRandom.Shared;
    }

    // Unity's range semantics on System.Random: the int maximum is exclusive, the float range inclusive-ish.
    internal sealed class SeededMapGenerationRandom : IMapGenerationRandom
    {
        private readonly System.Random r;
        public SeededMapGenerationRandom(int seed) { r = new System.Random(seed); }
        public int Range(int minimum, int maximum) => maximum <= minimum ? minimum : r.Next(minimum, maximum);
        public float Range(float minimum, float maximum) => minimum + (float)r.NextDouble() * (maximum - minimum);
        public float Value => (float)r.NextDouble();
    }
}
