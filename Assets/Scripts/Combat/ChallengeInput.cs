namespace Game.Combat
{
    public enum ChallengeInputKind : byte { Roll, PlayTactic, BeginDecisionTurn, SpendLuck, EndDecisionTurn, Accept }

    // One action in a tokens/Luck challenge. Every change to a BattleChallengeSession from outside
    // goes through BattleChallengeSession.Execute with one of these, so the same stream of inputs
    // replayed on a session with the same token source reaches the same state (see Digest).
    // DefenderSide names the acting side (Roll, BeginDecisionTurn and Accept ignore it);
    // CardRuntimeId is the tactical card's CardData.RuntimeId in that side's hand (PlayTactic only).
    public readonly struct ChallengeInput
    {
        public readonly ChallengeInputKind Kind;
        public readonly bool DefenderSide;
        public readonly long CardRuntimeId;

        public ChallengeInput(ChallengeInputKind kind, bool defenderSide = false, long cardRuntimeId = 0)
        {
            Kind = kind;
            DefenderSide = defenderSide;
            CardRuntimeId = cardRuntimeId;
        }

        public override string ToString() => $"{Kind}({(DefenderSide ? "defender" : "attacker")}, card {CardRuntimeId})";
    }

    // What Execute did. Accepted: the session took the input (InputExecuted fired); otherwise Reason.
    // RerolledIndex/RerolledHit — the token a SpendLuck rerolled; DefenderTurn — the side a
    // BeginDecisionTurn opened.
    public readonly struct ChallengeInputResult
    {
        public readonly bool Accepted;
        public readonly string Reason;
        public readonly int RerolledIndex;
        public readonly bool RerolledHit;
        public readonly bool DefenderTurn;

        private ChallengeInputResult(bool accepted, string reason, int rerolledIndex, bool rerolledHit, bool defenderTurn)
        {
            Accepted = accepted;
            Reason = reason;
            RerolledIndex = rerolledIndex;
            RerolledHit = rerolledHit;
            DefenderTurn = defenderTurn;
        }

        internal static ChallengeInputResult Ok() => new ChallengeInputResult(true, null, -1, false, false);
        internal static ChallengeInputResult Spent(int index, bool hit) => new ChallengeInputResult(true, null, index, hit, false);
        internal static ChallengeInputResult Turn(bool defenderTurn) => new ChallengeInputResult(true, null, -1, false, defenderTurn);
        internal static ChallengeInputResult Fail(string reason) => new ChallengeInputResult(false, reason, -1, false, false);
    }
}
