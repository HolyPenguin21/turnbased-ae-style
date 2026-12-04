using System;
using System.Collections.Generic;
using Game.Economy;
using Game.Map;
using Game.Net;
using Game.UI;

namespace Game.Multiplayer
{
    // The bodies of decision messages (Protocol.md §3.5): what the owner is shown and what the owner chose, plus the
    // translation between the game's decision kind and outcome (Game.Core) and their wire bytes. Decoders refuse malformed
    // data with NetProtocolException.
    public static class DecisionPayloads
    {
        // More than a player can ever pay in one window; a longer list is malformed.
        internal const int MaxContributions = 256;

        // The owner's starting point of an initiative purchase: the stock and the contributions already made this round.
        public sealed class DraftState
        {
            public Dictionary<ResourceType, int> Stock;
            public ResourceType[] Existing;
        }

        public static Game.Net.DecisionKind ToWire(Game.Core.DecisionKind kind)
        {
            switch (kind)
            {
                case Game.Core.DecisionKind.AntiAirFire: return Game.Net.DecisionKind.AntiAirFire;
                case Game.Core.DecisionKind.InitiativePurchase: return Game.Net.DecisionKind.InitiativePurchase;
                case Game.Core.DecisionKind.Acknowledge: return Game.Net.DecisionKind.Acknowledge;
                default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }

        public static Game.Core.DecisionKind FromWire(Game.Net.DecisionKind kind)
        {
            switch (kind)
            {
                case Game.Net.DecisionKind.AntiAirFire: return Game.Core.DecisionKind.AntiAirFire;
                case Game.Net.DecisionKind.InitiativePurchase: return Game.Core.DecisionKind.InitiativePurchase;
                case Game.Net.DecisionKind.Acknowledge: return Game.Core.DecisionKind.Acknowledge;
                default: throw new NetProtocolException("Unknown decision kind: " + kind);
            }
        }

        // How the host closed a decision, as the requester's game sees it.
        public static Game.Core.RemoteDecisionOutcome FromWire(DecisionOutcome outcome)
        {
            switch (outcome)
            {
                case DecisionOutcome.Answered: return Game.Core.RemoteDecisionOutcome.Answered;
                case DecisionOutcome.TimedOut: return Game.Core.RemoteDecisionOutcome.TimedOut;
                case DecisionOutcome.Cancelled: return Game.Core.RemoteDecisionOutcome.Cancelled;
                case DecisionOutcome.OwnerReplacedByAi: return Game.Core.RemoteDecisionOutcome.OwnerReplacedByAi;
                default: throw new NetProtocolException("Unknown decision outcome: " + outcome);
            }
        }

        public static byte[] EncodeAa(AaChoiceView v)
        {
            if (v == null) throw new ArgumentNullException(nameof(v));
            var w = new NetWriter();
            w.WriteString(v.AaUnitName);
            w.WriteString(v.AirArmyName);
            w.WriteString(v.AaUnitArtKey);
            w.WriteString(v.AirPortraitArtKey);
            return w.ToArray();
        }

        public static AaChoiceView DecodeAa(byte[] b)
        {
            NetReader r = Reader(b);
            var view = new AaChoiceView
            {
                AaUnitName = r.ReadString(),
                AirArmyName = r.ReadString(),
                AaUnitArtKey = r.ReadString(),
                AirPortraitArtKey = r.ReadString(),
            };
            End(r);
            return view;
        }

        public static byte[] EncodeBool(bool v) => new[] { v ? (byte)1 : (byte)0 };

        public static bool DecodeBool(byte[] b)
        {
            NetReader r = Reader(b);
            bool v = r.ReadBool();
            End(r);
            return v;
        }

        // The draft of `root`'s owner as the host holds it now (PlayerRoot's own economy capture).
        public static DraftState InitiativeDraftOf(PlayerRoot root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            PlayerEconomyState economy = root.CaptureEconomyState();
            var stock = new Dictionary<ResourceType, int>();
            foreach (ResourceType type in Enum.GetValues(typeof(ResourceType))) stock[type] = root.GetResource(type);
            return new DraftState { Stock = stock, Existing = economy.InitiativeContributions.ToArray() };
        }

        public static byte[] EncodeInitiative(DraftState s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            var w = new NetWriter();
            Dictionary<ResourceType, int> stock = s.Stock ?? new Dictionary<ResourceType, int>();
            w.WriteInt(stock.Count);
            foreach (KeyValuePair<ResourceType, int> entry in stock)
            {
                w.WriteByte((byte)entry.Key);
                w.WriteInt(entry.Value);
            }
            WriteTypes(w, s.Existing ?? Array.Empty<ResourceType>());
            return w.ToArray();
        }

        public static DraftState DecodeInitiative(byte[] b)
        {
            NetReader r = Reader(b);
            int count = r.ReadInt();
            int kinds = Enum.GetValues(typeof(ResourceType)).Length;
            if (count < 0 || count > kinds) throw new NetProtocolException("Bad stock count: " + count);
            var stock = new Dictionary<ResourceType, int>();
            for (int i = 0; i < count; i++)
            {
                ResourceType type = ReadType(r);
                int amount = r.ReadInt();
                if (amount < 0) throw new NetProtocolException("Negative stock: " + amount);
                stock[type] = amount;
            }
            var state = new DraftState { Stock = stock, Existing = ReadTypes(r) };
            End(r);
            return state;
        }

        public static byte[] EncodeContributions(IReadOnlyList<ResourceType> c)
        {
            var w = new NetWriter();
            var list = new ResourceType[c?.Count ?? 0];
            for (int i = 0; i < list.Length; i++) list[i] = c[i];
            WriteTypes(w, list);
            return w.ToArray();
        }

        public static IReadOnlyList<ResourceType> DecodeContributions(byte[] b)
        {
            NetReader r = Reader(b);
            ResourceType[] list = ReadTypes(r);
            End(r);
            return list;
        }

        private static void WriteTypes(NetWriter w, IReadOnlyList<ResourceType> types)
        {
            w.WriteInt(types.Count);
            foreach (ResourceType type in types) w.WriteByte((byte)type);
        }

        private static ResourceType[] ReadTypes(NetReader r)
        {
            int count = r.ReadInt();
            if (count < 0 || count > MaxContributions) throw new NetProtocolException("Bad contribution count: " + count);
            var types = new ResourceType[count];
            for (int i = 0; i < count; i++) types[i] = ReadType(r);
            return types;
        }

        private static ResourceType ReadType(NetReader r)
        {
            byte v = r.ReadByte();
            if (!Enum.IsDefined(typeof(ResourceType), (int)v)) throw new NetProtocolException("Unknown resource: " + v);
            return (ResourceType)v;
        }

        // A message body's reader and its end check (the decision and the encounter payloads, S15b).
        internal static NetReader Reader(byte[] b)
        {
            if (b == null) throw new NetProtocolException("Missing payload");
            return new NetReader(b);
        }

        internal static void End(NetReader r)
        {
            if (r.Remaining != 0) throw new NetProtocolException("Trailing payload bytes: " + r.Remaining);
        }
    }
}
