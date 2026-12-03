namespace Game.Setup
{
    // A scene component of the Game scene that the online in-place apply (S12, Multiplayer/MatchSnapshotApplier) resets
    // before another world of the same match is restored into the open scene. The applier calls the components in one
    // fixed order, before the match state is reset (the registries still hold the outgoing world).
    public interface IMatchSceneReset
    {
        // Remove everything the component created at runtime for the current world and stop its coroutines.
        // Serialized references and objects created in the editor stay.
        void ResetForSnapshot();
    }
}
