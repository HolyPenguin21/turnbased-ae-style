using System;
using System.Collections.Generic;
using System.Text;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Units;

namespace Game.Multiplayer
{
    // Who takes part in a challenge, as the authority starts it (Protocol.md §3.7): the units and the side heroes in the
    // save's unit DTO, the owners by player id, the pools, Luck and tactic hands as they stand before the roll, the seed.
    public sealed class ChallengeSetup
    {
        public int Mode; public byte[] AttackerUnit, DefenderUnit;          // DTO юнита сейва
        public string AttackerOwnerId, DefenderOwnerId;
        public int AttackerPool, DefenderPool, AttackerLuck, DefenderLuck;
        public bool DefenderRetreating, TacticsCritical;
        public byte[] AttackerTactics, DefenderTactics;                     // DTO руки тактик
        public int Seed;
        public byte[] AttackerHero, DefenderHero;                           // DTO юнита; null = без героя
        public string Title;
    }

    // A challenge rebuilt on another machine: the session and what the popup shows. Every object is a detached copy —
    // nothing here is registered in, or points into, the mirror's own world (its world never changes by a mirror).
    internal sealed class BuiltChallenge
    {
        public BattleChallengeSession Session;
        public UnitData Attacker, AttackerHero, Defender, DefenderHero;
        public string Title;
    }

    // The challenge's bodies on the wire: the setup, an input, the result. The units and cards go through the save's own
    // DTO capture and restore (MatchWorldCapture.CaptureUnit/CaptureCard, MatchWorldGraph.RestoreUnit/RestoreCard) and the
    // save's JSON. Decoders refuse malformed data with NetProtocolException (structure) or InvalidOperationException
    // (content the save would refuse too).
    public static class EncounterSetupCodec
    {
        // A tactic hand in the setup: the cards' save DTOs in hand order and the hand's version.
        [Serializable]
        internal sealed class TacticsData
        {
            public int version;
            public List<CardState> cards = new List<CardState>();
        }

        // ---- The authority: what the session and the units are now ----

        internal static ChallengeSetup CaptureChallenge(BattleChallengeSession session, UnitData attacker, UnitData attackerHero,
            UnitData defender, UnitData defenderHero, bool defenderRetreating, string title, int seed, IMatchCardContent config)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (attacker?.Owner == null || defender?.Owner == null) throw new ArgumentException("Both sides need an owner.");
            var content = new MatchContentResolver(config);
            return new ChallengeSetup
            {
                Mode = (int)session.Mode,
                AttackerUnit = UnitBytes(attacker, content), DefenderUnit = UnitBytes(defender, content),
                AttackerOwnerId = attacker.Owner.PlayerId, DefenderOwnerId = defender.Owner.PlayerId,
                AttackerPool = session.AttackerPoolSize, DefenderPool = session.DefenderPoolSize,
                AttackerLuck = session.AttackerLuckRemaining, DefenderLuck = session.DefenderLuckRemaining,
                DefenderRetreating = defenderRetreating, TacticsCritical = session.TacticsCritical,
                AttackerTactics = TacticsBytes(attacker.Owner.Tactics, content),
                DefenderTactics = TacticsBytes(defender.Owner.Tactics, content),
                Seed = seed,
                AttackerHero = attackerHero == null ? null : UnitBytes(attackerHero, content),
                DefenderHero = defenderHero == null ? null : UnitBytes(defenderHero, content),
                Title = title,
            };
        }

        private static byte[] UnitBytes(UnitData unit, MatchContentResolver content)
            => Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(MatchWorldCapture.CaptureUnit(unit, content)));

        private static byte[] TacticsBytes(TacticHand hand, MatchContentResolver content)
        {
            var data = new TacticsData { version = hand.Version };
            foreach (CardData card in hand.Cards) data.cards.Add(MatchWorldCapture.CaptureCard(card, content));
            return Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(data));
        }

        // ---- The wire form of the setup ----

        public static byte[] EncodeChallenge(ChallengeSetup s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            var w = new NetWriter(1024);
            w.WriteInt(s.Mode);
            w.WriteBytes(s.AttackerUnit); w.WriteBytes(s.DefenderUnit);
            w.WriteString(s.AttackerOwnerId); w.WriteString(s.DefenderOwnerId);
            w.WriteInt(s.AttackerPool); w.WriteInt(s.DefenderPool); w.WriteInt(s.AttackerLuck); w.WriteInt(s.DefenderLuck);
            w.WriteBool(s.DefenderRetreating); w.WriteBool(s.TacticsCritical);
            w.WriteBytes(s.AttackerTactics); w.WriteBytes(s.DefenderTactics);
            w.WriteInt(s.Seed);
            w.WriteBytes(s.AttackerHero); w.WriteBytes(s.DefenderHero);
            w.WriteString(s.Title);
            return w.ToArray();
        }

        public static ChallengeSetup DecodeChallenge(byte[] b)
        {
            NetReader r = DecisionPayloads.Reader(b);
            var s = new ChallengeSetup
            {
                Mode = r.ReadInt(),
                AttackerUnit = r.ReadBytes(), DefenderUnit = r.ReadBytes(),
                AttackerOwnerId = r.ReadString(), DefenderOwnerId = r.ReadString(),
                AttackerPool = r.ReadInt(), DefenderPool = r.ReadInt(), AttackerLuck = r.ReadInt(), DefenderLuck = r.ReadInt(),
                DefenderRetreating = r.ReadBool(), TacticsCritical = r.ReadBool(),
                AttackerTactics = r.ReadBytes(), DefenderTactics = r.ReadBytes(),
                Seed = r.ReadInt(),
                AttackerHero = r.ReadBytes(), DefenderHero = r.ReadBytes(),
                Title = r.ReadString(),
            };
            DecisionPayloads.End(r);
            if (!Enum.IsDefined(typeof(BattleChallengeMode), s.Mode)) throw new NetProtocolException("Unknown challenge mode: " + s.Mode);
            if (s.AttackerUnit == null || s.DefenderUnit == null || s.AttackerTactics == null || s.DefenderTactics == null
                || string.IsNullOrEmpty(s.AttackerOwnerId) || string.IsNullOrEmpty(s.DefenderOwnerId))
                throw new NetProtocolException("Incomplete challenge setup");
            return s;
        }

        // ---- The mirror: detached copies ----

        // Detached copies: UnitData/CardData through the save's own restore, nothing registered in the world. The owners
        // are copies of this world's players by PlayerId (for the tactic rules and who decides a side), holding the
        // setup's tactic hands, so a played tactic never touches this world's hand.
        public static BattleChallengeSession BuildSession(ChallengeSetup s, GameConfig config,
            Func<string, PlayerSetupData> playerById)
            => Build(s, config, Magnitudes(config), playerById).Session;

        internal static AbilityMagnitudes Magnitudes(GameConfig config) =>
            config != null && config.abilityCatalog != null ? config.abilityCatalog.Magnitudes : AbilityMagnitudes.Default;

        internal static BuiltChallenge Build(ChallengeSetup s, IMatchCardContent config, AbilityMagnitudes magnitudes,
            Func<string, PlayerSetupData> playerById)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            if (playerById == null) throw new ArgumentNullException(nameof(playerById));
            var content = new MatchContentResolver(config);
            var owners = new Dictionary<string, PlayerSetupData>(StringComparer.Ordinal);
            PlayerSetupData Owner(string id, byte[] tactics)
            {
                if (owners.TryGetValue(id, out PlayerSetupData known)) return known;
                PlayerSetupData world = playerById(id) ?? throw new InvalidOperationException("Unknown challenge participant: " + id);
                PlayerSetupData copy = world.CopySetupDraft();
                copy.PlayerId = world.PlayerId; copy.IsNeutral = world.IsNeutral;
                var hand = MatchSaveJson.Deserialize<TacticsData>(Encoding.UTF8.GetString(tactics));
                if (hand?.cards == null) throw new InvalidOperationException("Invalid challenge tactics.");
                var cards = new List<CardData>();
                foreach (CardState state in hand.cards) cards.Add(MatchWorldGraph.RestoreCard(state, content));
                copy.Tactics.RestoreCanonical(cards, hand.version);
                owners.Add(id, copy);
                return copy;
            }
            PlayerSetupData Player(string id)
            {
                if (owners.TryGetValue(id, out PlayerSetupData owner)) return owner;
                return playerById(id) ?? throw new InvalidOperationException("Unknown player: " + id);   // a captor: a name only
            }
            Owner(s.AttackerOwnerId, s.AttackerTactics);
            Owner(s.DefenderOwnerId, s.DefenderTactics);
            var units = new Dictionary<int, UnitData>();
            UnitData Unit(byte[] bytes)
            {
                if (bytes == null) return null;
                var dto = MatchSaveJson.Deserialize<MatchUnitData>(Encoding.UTF8.GetString(bytes));
                if (dto == null || dto.id <= 0) throw new InvalidOperationException("Invalid challenge unit.");
                if (units.TryGetValue(dto.id, out UnitData same)) return same;
                UnitData unit = UnitData.CreateDetached(dto.id);
                MatchWorldGraph.RestoreUnit(dto, unit, content, Player);
                unit.RebaseOnCatalog();
                units.Add(dto.id, unit);
                return unit;
            }
            UnitData attacker = Unit(s.AttackerUnit), defender = Unit(s.DefenderUnit);
            if (attacker.Owner?.PlayerId != s.AttackerOwnerId || defender.Owner?.PlayerId != s.DefenderOwnerId)
                throw new InvalidOperationException("The challenge units' owners differ from the setup.");
            return new BuiltChallenge
            {
                Attacker = attacker, Defender = defender,
                AttackerHero = Unit(s.AttackerHero), DefenderHero = Unit(s.DefenderHero), Title = s.Title,
                Session = new BattleChallengeSession((BattleChallengeMode)s.Mode, attacker, defender,
                    s.AttackerPool, s.DefenderPool, s.AttackerLuck, s.DefenderLuck, magnitudes, s.DefenderRetreating,
                    new SeededTokenRoller(s.Seed).Roll, s.TacticsCritical),
            };
        }

        // ---- An input and the result ----

        // Kind, side, card (the spend flag is not sent: EndDecisionTurn takes it from the session).
        public static byte[] EncodeInput(ChallengeInput input)
        {
            var w = new NetWriter(16);
            w.WriteByte((byte)input.Kind);
            w.WriteBool(input.DefenderSide);
            w.WriteLong(input.CardRuntimeId);
            return w.ToArray();
        }

        public static ChallengeInput DecodeInput(byte[] b)
        {
            NetReader r = DecisionPayloads.Reader(b);
            byte kind = r.ReadByte();
            if (kind > (byte)ChallengeInputKind.Accept) throw new NetProtocolException("Unknown challenge input: " + kind);
            var input = new ChallengeInput((ChallengeInputKind)kind, r.ReadBool(), r.ReadLong());
            DecisionPayloads.End(r);
            return input;
        }

        public static byte[] EncodeResult(BattleChallengeRollResult roll)
        {
            var w = new NetWriter(64);
            WriteTokens(w, roll.AttackerTokens); WriteTokens(w, roll.DefenderTokens);
            w.WriteInt(roll.AttackerLuckRemaining); w.WriteInt(roll.DefenderLuckRemaining);
            w.WriteInt(roll.AttackerModifier); w.WriteInt(roll.DefenderModifier);
            return w.ToArray();
        }

        public static BattleChallengeRollResult DecodeResult(byte[] b)
        {
            NetReader r = DecisionPayloads.Reader(b);
            bool[] attacker = ReadTokens(r), defender = ReadTokens(r);
            var roll = new BattleChallengeRollResult(attacker, defender, r.ReadInt(), r.ReadInt(), r.ReadInt(), r.ReadInt());
            DecisionPayloads.End(r);
            return roll;
        }

        private static void WriteTokens(NetWriter w, bool[] tokens) => w.WriteArray(tokens ?? Array.Empty<bool>(), (x, t) => x.WriteBool(t));
        private static bool[] ReadTokens(NetReader r) => r.ReadArray(x => x.ReadBool(), 1, "tokens", 1024) ?? Array.Empty<bool>();
    }
}
