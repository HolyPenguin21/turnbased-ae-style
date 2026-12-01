#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Players;
using Game.Setup;
using Game.Styles;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S08: the slot defaults moved out of GameSetupModel (nickname, colour by join order, Random faction) keep their
    // offline behaviour; GameSetupModel itself still builds the same default lineup through them.
    public sealed class PlayerSlotRulesTests
    {
        [Test] public void NicknameIsNotRepeatedWhileThePoolLasts()
        {
            var rng = new System.Random(1);
            var taken = new List<string>();
            for (int i = 0; i < PlayerSlotRules.NamePool.Length; i++)
                taken.Add(PlayerSlotRules.PickNickname(taken, rng));
            Assert.That(taken, Is.Unique);
            Assert.That(taken, Is.EquivalentTo(PlayerSlotRules.NamePool));
            Assert.That(PlayerSlotRules.NamePool, Does.Contain(PlayerSlotRules.PickNickname(taken, rng)));   // exhausted: repeats
        }

        [Test] public void ColourFollowsJoinOrderUnlessTaken()
        {
            var rng = new System.Random(2);
            Assert.That(PlayerSlotRules.PickColorIndex(0, new List<int>(), rng), Is.EqualTo(0));
            Assert.That(PlayerSlotRules.PickColorIndex(1, new List<int> { 0 }, rng), Is.EqualTo(4));
            Assert.That(PlayerSlotRules.PickColorIndex(2, new List<int> { 0, 4 }, rng), Is.EqualTo(1));

            var taken = new List<int> { 4, 0 };   // the second player's default is taken by hand
            for (int i = 0; i < 20; i++)
            {
                int picked = PlayerSlotRules.PickColorIndex(1, taken, rng);
                Assert.That(taken.Contains(picked), Is.False, "picked a taken colour " + picked);
                Assert.That(picked, Is.Not.EqualTo(PlayerColorPalette.NeutralColorIndex));
            }
        }

        [Test] public void ExhaustedPaletteNeverGivesNeutral()
        {
            var all = Enumerable.Range(0, PlayerColorPalette.Colors.Length).ToList();
            var rng = new System.Random(3);
            for (int i = 0; i < 50; i++)
                Assert.That(PlayerSlotRules.PickColorIndex(5, all, rng), Is.InRange(0, PlayerColorPalette.NeutralColorIndex - 1));
        }

        [Test] public void RandomResolvesToARealFaction()
        {
            var rng = new System.Random(4);
            var real = new[] { Faction.IronConcord, Faction.Ashen, Faction.Vessels };
            var seen = new HashSet<Faction>();
            for (int i = 0; i < 60; i++) seen.Add(PlayerSlotRules.ResolveRandomFaction(Faction.Random, rng));
            Assert.That(seen, Is.EquivalentTo(real));
            Assert.That(PlayerSlotRules.ResolveRandomFaction(Faction.Ashen, rng), Is.EqualTo(Faction.Ashen));
        }

        [Test] public void ColourIsFreeOnlyInThePaletteAndUntaken()
        {
            Assert.That(PlayerSlotRules.IsColorFree(2, new[] { 0, 4 }), Is.True);
            Assert.That(PlayerSlotRules.IsColorFree(4, new[] { 0, 4 }), Is.False);
            Assert.That(PlayerSlotRules.IsColorFree(PlayerColorPalette.NeutralColorIndex, new int[0]), Is.False);
            Assert.That(PlayerSlotRules.IsColorFree(-1, null), Is.False);
            Assert.That(PlayerSlotRules.IsColorFree(PlayerColorPalette.Colors.Length, null), Is.False);
        }

        [Test] public void SetupModelBuildsTheDefaultLineup()
        {
            var model = new GameSetupModel(2, 4);
            for (int i = 0; i < 4; i++) model.AddPlayer();
            Assert.That(model.AddPlayer(), Is.Null);
            Assert.That(model.Players.Select(p => p.Nickname), Is.Unique);
            Assert.That(model.Players.Take(3).Select(p => p.ColorIndex), Is.EqualTo(new[] { 0, 4, 1 }));
            Assert.That(model.Players.Select(p => p.ColorIndex), Is.Unique);
            Assert.That(model.Players[0].IsHuman && model.Players[0].Faction == Faction.IronConcord, Is.True);
            Assert.That(model.Players.Skip(1).All(p => !p.IsHuman && p.Faction == Faction.Random), Is.True);
        }
    }
}
#endif
