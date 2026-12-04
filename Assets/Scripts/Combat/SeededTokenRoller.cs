namespace Game.Combat
{
    // A challenge token source from a seed: the same 50/50-per-token roll as
    // ChallengeResolver.RollTokens (the offline source), drawn from System.Random(seed) so two
    // machines with the same seed roll the same tokens. Pass Roll as BattleChallengeSession's rollTokens.
    public sealed class SeededTokenRoller
    {
        private readonly System.Random _random;

        public SeededTokenRoller(int seed) => _random = new System.Random(seed);

        public bool[] Roll(int count) => BattleSimulationKernel.RollTokens(count, _random);
    }
}
