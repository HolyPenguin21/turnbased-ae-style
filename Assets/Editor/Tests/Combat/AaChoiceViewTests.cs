#if UNITY_INCLUDE_TESTS
using Game.Map;
using Game.Players;
using Game.UI;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13a: the AA popup's view is read from the world once; a portrait never shows an aircraft the AA owner cannot see.
    public sealed class AaChoiceViewTests
    {
        [SetUp] public void SetUp() => StealthSystem.Clear();
        [TearDown] public void TearDown() => StealthSystem.Clear();

        [Test] public void HiddenMembersNotPortrayed()
        {
            var aaOwner = new PlayerSetupData { PlayerId = "aa", IsHuman = true };
            var enemy = new PlayerSetupData { PlayerId = "air" };
            var aa = new UnitData { Owner = aaOwner, Name = "Flak" };
            var hidden = new UnitData { Owner = enemy, IsAviation = true, IsHidden = true, Name = "Ghost" };
            var visible = new UnitData { Owner = enemy, IsAviation = true, Name = "Bomber" };
            var wing = new ArmyData { Owner = enemy, Name = "Wing", IsAirArmy = true };
            wing.Members.Add(hidden);
            wing.Members.Add(visible);

            Assert.That(AaChoiceView.AirPortraitSource(aa, wing), Is.SameAs(visible));

            visible.IsHidden = true;
            Assert.That(AaChoiceView.AirPortraitSource(aa, wing), Is.Null);
            AaChoiceView view = AaChoiceView.From(aa, wing);
            Assert.That(view.AirPortraitArtKey, Is.Null);
            Assert.That(view.AaUnitName, Is.EqualTo("Flak"));
            Assert.That(view.AirArmyName, Is.EqualTo("Wing"));
            Assert.That(AaChoiceView.From(null, wing), Is.Null);
            Assert.That(AaChoiceView.From(aa, null), Is.Null);
        }
    }
}
#endif
