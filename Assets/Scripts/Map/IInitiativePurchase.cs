using System;
using System.Collections.Generic;
using Game.Economy;
using Game.Turns;

namespace Game.Map
{
    // One window of initiative purchases (InitiativeBuyPanelUI): 1-unit contributions of any resource toward the die
    // being assembled. The rules are InitiativeRules'; a purchase only holds whose ledger and stock they act on.
    public interface IInitiativePurchase
    {
        int Stock(ResourceType type);
        int BonusTokens { get; }
        int CurrentTokenUnits { get; }        // = PlayerRoot.CurrentTokenUnitsContributed
        int NextTokenCost { get; }
        bool CanBuyMore { get; }
        bool CanBuy(ResourceType type);
        bool TryBuy(ResourceType type);
        bool CanRefund(ResourceType type);
        bool TryRefund(ResourceType type);
        // The contributions made through this window, in order (a refund takes back the last one).
        IReadOnlyList<ResourceType> SessionContributions { get; }
        // A buy or a refund went through.
        event Action Changed;
    }

    // The purchase of a player of this world: a thin wrapper over PlayerRoot's purchase API (the same path the AI
    // buys through). It holds the root only while the window is open; the panel lets it go when it closes.
    public sealed class PlayerRootInitiativePurchase : IInitiativePurchase
    {
        private readonly PlayerRoot _root;
        private readonly List<ResourceType> _session = new List<ResourceType>();

        public PlayerRootInitiativePurchase(PlayerRoot root)
        {
            _root = root != null ? root : throw new ArgumentNullException(nameof(root));
        }

        public int Stock(ResourceType type) => _root.GetResource(type);
        public int BonusTokens => _root.BonusInitiativeTokens;
        public int CurrentTokenUnits => _root.CurrentTokenUnitsContributed;
        public int NextTokenCost => _root.NextInitiativeTokenCost;
        public bool CanBuyMore => _root.CanBuyMoreInitiativeTokens;
        public bool CanBuy(ResourceType type) => _root.CanBuyInitiativeToken(type);
        public bool CanRefund(ResourceType type) => _root.CanRefundInitiativeToken(type);
        public IReadOnlyList<ResourceType> SessionContributions => _session;
        public event Action Changed;

        public bool TryBuy(ResourceType type)
        {
            if (!_root.PurchaseInitiativeToken(type))
                return false;
            _session.Add(type);
            Changed?.Invoke();
            return true;
        }

        public bool TryRefund(ResourceType type)
        {
            if (!_root.RefundLastInitiativeToken(type))
                return false;
            if (_session.Count > 0)
                _session.RemoveAt(_session.Count - 1);
            Changed?.Invoke();
            return true;
        }
    }

    // The purchase of an owner whose world is on another machine (S13b): starts from the host's snapshot of the
    // stock and of the contributions already made this round, and applies the same InitiativeRules to local copies.
    public sealed class DraftInitiativePurchase : IInitiativePurchase
    {
        private readonly Dictionary<ResourceType, int> _stock;
        private readonly List<ResourceType> _ledger;
        private readonly List<ResourceType> _session = new List<ResourceType>();

        public DraftInitiativePurchase(IReadOnlyDictionary<ResourceType, int> stock,
            IReadOnlyList<ResourceType> existingContributions)
        {
            _stock = new Dictionary<ResourceType, int>();
            if (stock != null)
                foreach (KeyValuePair<ResourceType, int> entry in stock)
                    _stock[entry.Key] = entry.Value;
            _ledger = existingContributions != null
                ? new List<ResourceType>(existingContributions) : new List<ResourceType>();
        }

        public int Stock(ResourceType type) => _stock.TryGetValue(type, out int amount) ? amount : 0;
        public int BonusTokens => InitiativeRules.BonusTokensForUnits(_ledger.Count);
        public int CurrentTokenUnits => InitiativeRules.UnitsTowardNextToken(_ledger.Count);
        public int NextTokenCost => InitiativeRules.NextBonusTokenCost(BonusTokens);
        public bool CanBuyMore => InitiativeRules.CanBuyMoreTokens(_ledger.Count);
        public bool CanBuy(ResourceType type)
            => _stock.TryGetValue(type, out int amount) && InitiativeRules.CanPayUnit(_ledger.Count, amount);
        public bool CanRefund(ResourceType type) => InitiativeRules.CanRefundUnit(_ledger, type);
        public IReadOnlyList<ResourceType> SessionContributions => _session;
        public event Action Changed;

        public bool TryBuy(ResourceType type)
        {
            if (!CanBuy(type))
                return false;
            _stock[type]--;
            _ledger.Add(type);
            _session.Add(type);
            Changed?.Invoke();
            return true;
        }

        public bool TryRefund(ResourceType type)
        {
            if (!CanRefund(type))
                return false;
            _ledger.RemoveAt(_ledger.Count - 1);
            _stock[type] = Stock(type) + 1;
            if (_session.Count > 0)
                _session.RemoveAt(_session.Count - 1);
            Changed?.Invoke();
            return true;
        }
    }
}
