namespace Game.Combat
{
    // Where one side's inputs in a challenge come from when that side is decided neither by a person at this screen nor by
    // the AI here: a person on another machine (S15b, Game.Multiplayer.ChallengeMirror on the machine playing the turn).
    // Owns: this source plays that side now (false once the side has gone to the AI — a timeout, a failed mirror).
    // NextInput: waits for the side's next input; `got` is called at most once; the routine ends without calling it when
    // cancelled() turns true or the side has gone to the AI meanwhile. The caller executes the input on its session; an
    // EndDecisionTurn input means "this side is done with its decision turn".
    public interface IChallengeInputSource
    {
        bool Owns(bool defenderSide);
        System.Collections.IEnumerator NextInput(bool defenderSide, System.Action<ChallengeInput> got, System.Func<bool> cancelled);
    }
}
