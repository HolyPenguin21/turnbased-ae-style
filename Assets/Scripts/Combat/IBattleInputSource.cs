namespace Game.Combat
{
    // Where one side's inputs in a ground battle come from: the person at this screen, the AI here
    // (BattleAiInputSource), later a person on another machine (S17b). BattleFlowDriver asks the source
    // of the side that has to decide now; the source reads the engine to know what is asked:
    //   Phase Deployment and the side not yet deployed — its layout (SwapDeployment…, ArrangeAi), ending
    //     with ConfirmArrangement;
    //   Deployment (side deployed) or RoundReady — the round-start decision: Retreat, or nothing;
    //   Acting with the side's unit up — its action: MoveUnit, Pass or Attack.
    // Owns: this source plays that side now. NextInput: `got` is called at most once; the routine ends
    // without calling it when the side has nothing to give now (no retreat this round) or cancelled()
    // turns true. The driver executes the input on the engine.
    public interface IBattleInputSource
    {
        bool Owns(Game.Map.ArmyData side);
        System.Collections.IEnumerator NextInput(Game.Map.ArmyData side, System.Action<BattleInput> got, System.Func<bool> cancelled);
    }
}
