using Game.HexGrid;

namespace Game.Map
{
    // Map growth presentation hooks. All drawing lives in MapGrowthPresenter; this partial only
    // forwards the controller's lifecycle and visibility events to it.
    public partial class HexSelectionController
    {
        private MapGrowthPresenter growthPresenter;

        private void BindGrowthPresentation()
        {
            if (map == null)
                return;
            growthPresenter ??= new MapGrowthPresenter(() => turnController != null && turnController.IsGrowthAnimationCovered);
            growthPresenter.Bind(map, gameConfig);
        }

        private void UnbindGrowthPresentation() => growthPresenter?.Unbind();
        internal void ClearGrowthPresentation() => growthPresenter?.Clear();
        internal void RefreshGrowthVisibility() => growthPresenter?.RefreshVisibility();
        internal void FinishGrowthAnimations() => growthPresenter?.FinishAnimations();
        private void OnGrowthTurnStateChanged() => growthPresenter?.OnTurnStateChanged();
        private void UpdateGrowthAnimations() => growthPresenter?.Update();
        private void RefreshGrowthSourcePosition(HexCoord hex) => growthPresenter?.RefreshSourcePosition(hex);
    }
}
