#if UNITY_INCLUDE_TESTS
using Game.Economy;
using Game.Map;
using Game.Players;
using Game.UI;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: the host applies a remote buyer's contributions one by one through PlayerRoot; a choice that does not fit is
    // rejected whole — the stock and the tokens are as before it.
    public sealed class InitiativeApplyTests
    {
        private PlayerRoot root;

        [SetUp] public void SetUp()
        {
            root = PlayerRoot.Create(new PlayerSetupData { PlayerId = "p", IsHuman = true }, "apply root");
            root.AddResource(ResourceType.Human, 2);
            root.AddResource(ResourceType.Energy, 1);
        }

        [TearDown] public void TearDown()
        {
            if (root != null) UnityEngine.Object.DestroyImmediate(root.gameObject);
            root = null;
        }

        [Test] public void RejectedRollsBack()
        {
            Assert.That(root.PurchaseInitiativeToken(ResourceType.Human), Is.True, "an earlier purchase this round stays");
            int tokens = root.BonusInitiativeTokens, units = root.CurrentTokenUnitsContributed;

            // Energy, Human, then a second Energy the stock no longer has.
            bool applied = TurnOrderPopupUI.ApplyContributions(root,
                new[] { ResourceType.Energy, ResourceType.Human, ResourceType.Energy });

            Assert.That(applied, Is.False);
            Assert.That(root.GetResource(ResourceType.Human), Is.EqualTo(1));
            Assert.That(root.GetResource(ResourceType.Energy), Is.EqualTo(1));
            Assert.That(root.BonusInitiativeTokens, Is.EqualTo(tokens));
            Assert.That(root.CurrentTokenUnitsContributed, Is.EqualTo(units));
            Assert.That(root.CanRefundInitiativeToken(ResourceType.Human), Is.True, "the earlier contribution is still the last one");
        }

        [Test] public void FittingChoiceApplied()
        {
            Assert.That(TurnOrderPopupUI.ApplyContributions(root, new[] { ResourceType.Energy, ResourceType.Human }), Is.True);
            Assert.That(root.GetResource(ResourceType.Human), Is.EqualTo(1));
            Assert.That(root.GetResource(ResourceType.Energy), Is.EqualTo(0));
            Assert.That(root.CaptureEconomyState().InitiativeContributions, Is.EqualTo(new[] { ResourceType.Energy, ResourceType.Human }));
        }
    }
}
#endif
