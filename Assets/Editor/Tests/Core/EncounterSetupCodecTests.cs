#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Units;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.EditorTests
{
    // S15b: the challenge's bodies on the wire and the encounter journal. The rebuild from real content (a GameConfig and
    // a catalog: engine-bound, Unity only) gives the same challenge, and a mirror's play leaves its world's hands alone.
    public sealed class EncounterSetupCodecTests
    {
        [Test] public void InputAndResultRoundTrip()
        {
            var input = new ChallengeInput(ChallengeInputKind.PlayTactic, true, 1234567890123L);
            ChallengeInput back = EncounterSetupCodec.DecodeInput(EncounterSetupCodec.EncodeInput(input));
            Assert.That((back.Kind, back.DefenderSide, back.CardRuntimeId), Is.EqualTo((input.Kind, input.DefenderSide, input.CardRuntimeId)));
            Assert.Throws<NetProtocolException>(() => EncounterSetupCodec.DecodeInput(new byte[] { 99, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.Throws<NetProtocolException>(() => EncounterSetupCodec.DecodeInput(
                EncounterSetupCodec.EncodeInput(input).Concat(new byte[] { 0 }).ToArray()), "trailing bytes");

            var roll = new BattleChallengeRollResult(new[] { true, false, true }, new[] { false }, 2, 1, 1, -1);
            BattleChallengeRollResult r = EncounterSetupCodec.DecodeResult(EncounterSetupCodec.EncodeResult(roll));
            Assert.That(r.AttackerTokens, Is.EqualTo(roll.AttackerTokens));
            Assert.That(r.DefenderTokens, Is.EqualTo(roll.DefenderTokens));
            Assert.That((r.AttackerLuckRemaining, r.DefenderLuckRemaining, r.AttackerModifier, r.DefenderModifier),
                Is.EqualTo((2, 1, 1, -1)));
        }

        [Test] public void SetupWireRoundTrip()
        {
            var s = new ChallengeSetup
            {
                Mode = (int)BattleChallengeMode.CaptureKill, AttackerUnit = new byte[] { 1 }, DefenderUnit = new byte[] { 2 },
                AttackerOwnerId = "a", DefenderOwnerId = "b", AttackerPool = 4, DefenderPool = 3, AttackerLuck = 2, DefenderLuck = 1,
                DefenderRetreating = true, TacticsCritical = true, AttackerTactics = new byte[] { 3 }, DefenderTactics = new byte[0],
                Seed = -5, AttackerHero = null, DefenderHero = new byte[] { 4 }, Title = "Raid",
            };
            ChallengeSetup b = EncounterSetupCodec.DecodeChallenge(EncounterSetupCodec.EncodeChallenge(s));
            Assert.That((b.Mode, b.AttackerOwnerId, b.DefenderOwnerId, b.AttackerPool, b.DefenderPool, b.AttackerLuck, b.DefenderLuck),
                Is.EqualTo((s.Mode, "a", "b", 4, 3, 2, 1)));
            Assert.That((b.DefenderRetreating, b.TacticsCritical, b.Seed, b.Title), Is.EqualTo((true, true, -5, "Raid")));
            Assert.That(b.AttackerUnit, Is.EqualTo(s.AttackerUnit));
            Assert.That(b.DefenderUnit, Is.EqualTo(s.DefenderUnit));
            Assert.That(b.AttackerTactics, Is.EqualTo(s.AttackerTactics));
            Assert.That(b.DefenderTactics, Is.Empty);
            Assert.That(b.AttackerHero, Is.Null);
            Assert.That(b.DefenderHero, Is.EqualTo(s.DefenderHero));

            s.DefenderTactics = null;
            Assert.Throws<NetProtocolException>(() => EncounterSetupCodec.DecodeChallenge(EncounterSetupCodec.EncodeChallenge(s)));
            s.DefenderTactics = new byte[0]; s.Mode = 99;
            Assert.Throws<NetProtocolException>(() => EncounterSetupCodec.DecodeChallenge(EncounterSetupCodec.EncodeChallenge(s)));
        }

        [Test] public void JournalKeepsCopiesWithoutGaps()
        {
            var journal = new EncounterJournal();
            var input = new byte[] { 1 };
            journal.Append(1, input, 10);
            input[0] = 9;
            journal.Append(2, new byte[] { 2 }, 20);
            Assert.Throws<ArgumentOutOfRangeException>(() => journal.Append(4, new byte[0], 0));
            JournalEntryDto[] all = journal.Snapshot(5);
            Assert.That(all.Select(e => e.StepSeq), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(all[0].Input, Is.EqualTo(new byte[] { 1 }), "the journal keeps its own copy");
            all[1].Input[0] = 7;
            Assert.That(journal.Snapshot(2)[1].Input, Is.EqualTo(new byte[] { 2 }), "a snapshot is a copy");
            Assert.That(journal.Snapshot(1).Length, Is.EqualTo(1));
            Assert.That(journal.DigestAt(2), Is.EqualTo(20UL));
            Assert.Throws<ArgumentOutOfRangeException>(() => journal.DigestAt(0));
        }

        // Engine-bound (ScriptableObject): Unity only.
        [Test] public void ChallengeRoundTrip()
        {
            var config = ScriptableObject.CreateInstance<GameConfig>();
            var faction = ScriptableObject.CreateInstance<FactionCardCatalog>();
            var catalog = ScriptableObject.CreateInstance<StartingDeckCatalog>();
            try
            {
                var add = new CardDefinition { authoredKey = "s15b.add", cardType = CardType.Tactic, tacticEffect = TacticEffect.AddSuccess, tacticAmount = 1 };
                var suppress = new CardDefinition { authoredKey = "s15b.suppress", cardType = CardType.Tactic, tacticEffect = TacticEffect.SuppressSuccess, tacticAmount = 1 };
                faction.cards.Add(add); faction.cards.Add(suppress);
                catalog.catalogs.Add(faction);
                config.collectionDeckCatalog = catalog;

                var a = new PlayerSetupData { PlayerId = "a", Nickname = "A", Control = PlayerControl.LocalHuman };
                var b = new PlayerSetupData { PlayerId = "b", Nickname = "B", Control = PlayerControl.RemoteHuman };
                a.Tactics.Add(new CardData(add)); b.Tactics.Add(new CardData(suppress));
                var attacker = new UnitData { Owner = a, Name = "Raider", Attack = 4, Defense = 1, HitPointsCurrent = 2, HitPointsMax = 2 };
                var defender = new UnitData { Owner = b, Name = "Guard", Attack = 2, Defense = 3, HitPointsCurrent = 1, HitPointsMax = 1 };
                var hero = new UnitData { Owner = b, Name = "Warden", LuckMax = 3, LuckCurrent = 2 };
                var players = new Dictionary<string, PlayerSetupData> { { "a", a }, { "b", b } };
                BattleChallengeSession Authority() => new BattleChallengeSession(BattleChallengeMode.GroundCombat, attacker, defender,
                    4, 3, 3, 3, AbilityMagnitudes.Default, rollTokens: new SeededTokenRoller(42).Roll, tacticsCritical: true);

                BattleChallengeSession session = Authority();
                ChallengeSetup setup = EncounterSetupCodec.CaptureChallenge(session, attacker, null, defender, hero,
                    defenderRetreating: false, "Guard post", 42, config);
                ChallengeSetup wire = EncounterSetupCodec.DecodeChallenge(EncounterSetupCodec.EncodeChallenge(setup));
                BuiltChallenge built = EncounterSetupCodec.Build(wire, config, AbilityMagnitudes.Default, id => players[id]);

                Assert.That(built.Title, Is.EqualTo("Guard post"));
                Assert.That(built.AttackerHero, Is.Null);
                Assert.That((built.DefenderHero.Name, built.DefenderHero.LuckCurrent), Is.EqualTo(("Warden", 2)));
                Assert.That((built.Attacker.Name, built.Attacker.Attack, built.Defender.Defense, built.Defender.HitPointsCurrent),
                    Is.EqualTo(("Raider", 4, 3, 1)));
                Assert.That(built.Attacker, Is.Not.SameAs(attacker));
                Assert.That(built.Attacker.Owner, Is.Not.SameAs(a), "a detached copy of the owner");
                Assert.That((built.Attacker.Owner.PlayerId, built.Defender.Owner.Control), Is.EqualTo(("a", PlayerControl.RemoteHuman)));
                Assert.That(built.Defender.Owner.Tactics.Cards.Select(c => (c.RuntimeId, c.Definition)),
                    Is.EqualTo(b.Tactics.Cards.Select(c => (c.RuntimeId, c.Definition))), "same cards, same ids");
                Assert.That(built.Session.Digest(), Is.EqualTo(session.Digest()));

                // The mirror's play leaves the world's hands; both ends give the same steps and result.
                var mirrorDigests = new List<ulong>();
                built.Session.InputExecuted += (i, r) => mirrorDigests.Add(built.Session.Digest());
                BattleChallengeRollResult mirrored = built.Session.ResolveHeadless();
                Assert.That(built.Session.IsAccepted, Is.True);
                Assert.That(built.Attacker.Owner.Tactics.Version + built.Defender.Owner.Tactics.Version,
                    Is.GreaterThan(a.Tactics.Version + b.Tactics.Version), "the fixture plays a tactic (it leaves the copy's hand)");
                Assert.That((a.Tactics.Cards.Count, b.Tactics.Cards.Count, a.Tactics.Version, b.Tactics.Version),
                    Is.EqualTo((1, 1, 1, 1)), "the world's hands are untouched by the mirror");
                var authorityDigests = new List<ulong>();
                session.InputExecuted += (i, r) => authorityDigests.Add(session.Digest());
                BattleChallengeRollResult played = session.ResolveHeadless();
                Assert.That(mirrorDigests, Is.EqualTo(authorityDigests));
                Assert.That(mirrored.AttackerTokens, Is.EqualTo(played.AttackerTokens));
                Assert.That(mirrored.DefenderTokens, Is.EqualTo(played.DefenderTokens));
                Assert.That((mirrored.AttackerModifier, mirrored.DefenderModifier), Is.EqualTo((played.AttackerModifier, played.DefenderModifier)));

                players.Remove("b");
                Assert.Throws<InvalidOperationException>(() => EncounterSetupCodec.Build(wire, config, AbilityMagnitudes.Default,
                    id => players.TryGetValue(id, out PlayerSetupData p) ? p : null), "a participant unknown here");
            }
            finally
            {
                Object.DestroyImmediate(catalog); Object.DestroyImmediate(faction); Object.DestroyImmediate(config);
            }
        }
    }
}
#endif
