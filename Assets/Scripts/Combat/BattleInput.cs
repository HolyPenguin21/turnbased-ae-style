using System;
using System.IO;

namespace Game.Combat
{
    public enum BattleInputKind : byte
    {
        StartRound, AdvanceTurn, SpawnSummons, ArrangeAi, SwapDeployment, MoveUnit, ConfirmArrangement,
        Pass, Attack, ApplyAttack, ExplosionBegin, ExplosionResolve, ExplosionComplete,
        Challenge, Retreat, CompleteRetreat, CaptureKill, ApplyCaptureKill, CompleteBattle,
    }

    // One change to a ground battle from outside BattleEngine. BattleEngine.Execute is the only way
    // such a change is made, so the stream of executed inputs replayed on an engine built from the
    // same BattleState (same BattleSeed) reaches the same battle (see BattleEngine.Digest).
    // Fields by kind (unused fields stay 0/false/null):
    //   SpawnSummons, ArrangeAi, ConfirmArrangement, Retreat — DefenderSide names the side;
    //   ArrangeAi — Arrangement: the side's complete layout, computed by BattleAi before the input;
    //   ConfirmArrangement — Flag: remember the layout in ArmyData.SavedArrangement (a person's Ready);
    //   SwapDeployment — DefenderSide, ActorUnitId (the dragged unit), Row/Col (the drop cell);
    //   MoveUnit — ActorUnitId, Row/Col; Pass — ActorUnitId;
    //   Attack — ActorUnitId, TargetUnitId, Flag (a Counterattack answer); ExplosionBegin — ActorUnitId;
    //   ExplosionResolve — Index (the blast's target); CaptureKill — Index (the step of the capture queue);
    //   Challenge — Challenge (an input of the open challenge session).
    // Unit ids are UnitData.RuntimeId.
    public sealed class BattleInput
    {
        private const byte Version = 1;

        public BattleInputKind Kind;
        public bool DefenderSide;
        public int ActorUnitId, TargetUnitId, OtherUnitId, Row, Col, Index;
        public bool Flag;
        public ChallengeInput Challenge;
        public (int unitId, int row, int col)[] Arrangement;

        public BattleInput() { }
        public BattleInput(BattleInputKind kind) => Kind = kind;

        public byte[] Serialize()
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Version);
                w.Write((byte)Kind);
                w.Write(DefenderSide);
                w.Write(ActorUnitId);
                w.Write(TargetUnitId);
                w.Write(OtherUnitId);
                w.Write(Row);
                w.Write(Col);
                w.Write(Index);
                w.Write(Flag);
                w.Write((byte)Challenge.Kind);
                w.Write(Challenge.DefenderSide);
                w.Write(Challenge.CardRuntimeId);
                w.Write(Arrangement?.Length ?? -1);
                if (Arrangement != null)
                    foreach (var (unitId, row, col) in Arrangement)
                    {
                        w.Write(unitId);
                        w.Write(row);
                        w.Write(col);
                    }
            }
            return stream.ToArray();
        }

        public static BattleInput Deserialize(byte[] b)
        {
            if (b == null) throw new ArgumentNullException(nameof(b));
            using var r = new BinaryReader(new MemoryStream(b));
            byte version = r.ReadByte();
            if (version != Version) throw new InvalidDataException($"Unknown battle input version {version}.");
            var input = new BattleInput
            {
                Kind = (BattleInputKind)r.ReadByte(),
                DefenderSide = r.ReadBoolean(),
                ActorUnitId = r.ReadInt32(),
                TargetUnitId = r.ReadInt32(),
                OtherUnitId = r.ReadInt32(),
                Row = r.ReadInt32(),
                Col = r.ReadInt32(),
                Index = r.ReadInt32(),
                Flag = r.ReadBoolean(),
            };
            var challengeKind = (ChallengeInputKind)r.ReadByte();
            bool challengeSide = r.ReadBoolean();
            input.Challenge = new ChallengeInput(challengeKind, challengeSide, r.ReadInt64());
            int count = r.ReadInt32();
            if (count >= 0)
            {
                input.Arrangement = new (int, int, int)[count];
                for (int i = 0; i < count; i++)
                    input.Arrangement[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            }
            return input;
        }

        public override string ToString() => Kind switch
        {
            BattleInputKind.Challenge => $"Challenge {Challenge}",
            BattleInputKind.ArrangeAi => $"ArrangeAi({(DefenderSide ? "defender" : "attacker")}, {Arrangement?.Length ?? 0} units)",
            _ => $"{Kind}(side {(DefenderSide ? "defender" : "attacker")}, actor {ActorUnitId}, target {TargetUnitId}, "
                 + $"cell {Row},{Col}, index {Index}, flag {Flag})",
        };
    }

    // What Execute did. Accepted: the engine took the input (InputExecuted fired); otherwise Reason.
    // Payload — what presentation shows for it: BattleAttackRequest (Attack), BattleAttackApplication
    // (ApplyAttack), ExplosionAttack (ExplosionBegin), BattleExplosionChallenge (ExplosionResolve),
    // BattlePostActionResolution (ExplosionComplete), BattleTurnAdvance (AdvanceTurn),
    // BattleSummonApplication (SpawnSummons), BattleRetreatApplication (CompleteRetreat),
    // BattleCaptureKillChallenge (CaptureKill), BattleCaptureKillStep (ApplyCaptureKill),
    // ChallengeInputResult (Challenge).
    public readonly struct BattleInputResult
    {
        public readonly bool Accepted;
        public readonly string Reason;
        public readonly object Payload;

        private BattleInputResult(bool accepted, string reason, object payload)
        {
            Accepted = accepted;
            Reason = reason;
            Payload = payload;
        }

        public static BattleInputResult Ok(object payload = null) => new BattleInputResult(true, null, payload);
        public static BattleInputResult Fail(string reason) => new BattleInputResult(false, reason, null);

        public override string ToString() => Accepted ? "Ok" : $"Fail({Reason})";
    }
}
