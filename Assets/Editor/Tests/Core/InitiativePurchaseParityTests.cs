#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Economy;
using Game.Map;
using Game.Multiplayer;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13a: the purchase of a player of this world and the draft of a remote owner follow the same rules
    // (InitiativeRules): from the same start, the same clicks give the same state. The draft starts from what the host
    // sends the owner (DecisionPayloads.InitiativeDraftOf).
    public sealed class InitiativePurchaseParityTests
    {
        private PlayerRoot root;

        [TearDown] public void TearDown()
        {
            if (root != null) UnityEngine.Object.DestroyImmediate(root.gameObject);
            root = null;
        }

        private static readonly ResourceType[] Types =
            { ResourceType.Human, ResourceType.Energy, ResourceType.Materials, ResourceType.Tech };

        private (IInitiativePurchase live, IInitiativePurchase draft) Start(Dictionary<ResourceType, int> stock,
            params ResourceType[] earlier)
        {
            root = PlayerRoot.Create(new PlayerSetupData { PlayerId = "p", IsHuman = true }, "parity root");
            foreach (KeyValuePair<ResourceType, int> entry in stock) root.AddResource(entry.Key, entry.Value);
            foreach (ResourceType type in earlier) Assert.That(root.PurchaseInitiativeToken(type), Is.True);
            // The draft the host sends the owner (S13b) is built from the same root.
            DecisionPayloads.DraftState state = DecisionPayloads.InitiativeDraftOf(root);
            return (new PlayerRootInitiativePurchase(root), new DraftInitiativePurchase(state.Stock, state.Existing));
        }

        private static void AssertSame(IInitiativePurchase live, IInitiativePurchase draft, string step)
        {
            Assert.That(draft.BonusTokens, Is.EqualTo(live.BonusTokens), step + ": BonusTokens");
            Assert.That(draft.CurrentTokenUnits, Is.EqualTo(live.CurrentTokenUnits), step + ": CurrentTokenUnits");
            Assert.That(draft.NextTokenCost, Is.EqualTo(live.NextTokenCost), step + ": NextTokenCost");
            Assert.That(draft.CanBuyMore, Is.EqualTo(live.CanBuyMore), step + ": CanBuyMore");
            Assert.That(draft.SessionContributions, Is.EqualTo(live.SessionContributions), step + ": SessionContributions");
            foreach (ResourceType type in Types)
            {
                Assert.That(draft.Stock(type), Is.EqualTo(live.Stock(type)), step + ": Stock " + type);
                Assert.That(draft.CanBuy(type), Is.EqualTo(live.CanBuy(type)), step + ": CanBuy " + type);
                Assert.That(draft.CanRefund(type), Is.EqualTo(live.CanRefund(type)), step + ": CanRefund " + type);
            }
        }

        [Test] public void SameClicksSameState()
        {
            var (live, draft) = Start(new Dictionary<ResourceType, int>
                { { ResourceType.Human, 3 }, { ResourceType.Energy, 1 }, { ResourceType.Materials, 2 } });
            int liveChanged = 0, draftChanged = 0;
            live.Changed += () => liveChanged++;
            draft.Changed += () => draftChanged++;
            AssertSame(live, draft, "start");

            var steps = new (string name, bool buy, ResourceType type)[]
            {
                ("Buy(H)", true, ResourceType.Human), ("Buy(E)", true, ResourceType.Energy),
                ("Refund(E)", false, ResourceType.Energy), ("Buy(M)", true, ResourceType.Materials),
                ("Buy(T) without stock", true, ResourceType.Tech), ("Refund(H) not last", false, ResourceType.Human),
            };
            foreach (var step in steps)
            {
                bool a = step.buy ? live.TryBuy(step.type) : live.TryRefund(step.type);
                bool b = step.buy ? draft.TryBuy(step.type) : draft.TryRefund(step.type);
                Assert.That(b, Is.EqualTo(a), step.name);
                AssertSame(live, draft, step.name);
            }
            Assert.That(live.SessionContributions, Is.EqualTo(new[] { ResourceType.Human, ResourceType.Materials }));
            Assert.That(live.BonusTokens, Is.EqualTo(1), "1 unit pays the first die, 1 of 2 toward the second");
            Assert.That(live.CurrentTokenUnits, Is.EqualTo(1));
            Assert.That(draftChanged, Is.EqualTo(liveChanged));
            Assert.That(liveChanged, Is.EqualTo(4), "only the accepted clicks change the purchase");
        }

        [Test] public void EarlierContributionsCountTowardTheLadder()
        {
            var (live, draft) = Start(new Dictionary<ResourceType, int> { { ResourceType.Tech, 40 } },
                ResourceType.Tech, ResourceType.Tech, ResourceType.Tech);
            AssertSame(live, draft, "start");
            Assert.That(live.BonusTokens, Is.EqualTo(2));
            Assert.That(live.SessionContributions, Is.Empty);
            for (int i = 0; i < 40 && live.CanBuyMore; i++)
            {
                Assert.That(draft.TryBuy(ResourceType.Tech), Is.EqualTo(live.TryBuy(ResourceType.Tech)));
                AssertSame(live, draft, "buy " + i);
            }
            Assert.That(live.CanBuyMore, Is.False, "the ladder ends at MaxBonusTokens");
            Assert.That(draft.TryBuy(ResourceType.Tech), Is.False);
        }
    }
}
#endif
