#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Economy;
using Game.Multiplayer;
using Game.Net;
using Game.UI;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: what the owner is shown and what the owner chose survive the wire; malformed bodies are refused.
    public sealed class DecisionPayloadsTests
    {
        [Test] public void RoundTrip()
        {
            AaChoiceView aa = DecisionPayloads.DecodeAa(DecisionPayloads.EncodeAa(new AaChoiceView
                { AaUnitName = "Flak", AirArmyName = "Wing", AaUnitArtKey = "art/flak", AirPortraitArtKey = null }));
            Assert.That(aa.AaUnitName, Is.EqualTo("Flak"));
            Assert.That(aa.AirArmyName, Is.EqualTo("Wing"));
            Assert.That(aa.AaUnitArtKey, Is.EqualTo("art/flak"));
            Assert.That(aa.AirPortraitArtKey, Is.Null, "no visible aircraft stays no portrait");

            Assert.That(DecisionPayloads.DecodeBool(DecisionPayloads.EncodeBool(true)), Is.True);
            Assert.That(DecisionPayloads.DecodeBool(DecisionPayloads.EncodeBool(false)), Is.False);

            var draft = new DecisionPayloads.DraftState
            {
                Stock = new Dictionary<ResourceType, int> { { ResourceType.Human, 3 }, { ResourceType.Tech, 0 }, { ResourceType.Energy, 12 } },
                Existing = new[] { ResourceType.Energy, ResourceType.Human },
            };
            DecisionPayloads.DraftState back = DecisionPayloads.DecodeInitiative(DecisionPayloads.EncodeInitiative(draft));
            Assert.That(back.Stock, Is.EquivalentTo(draft.Stock));
            Assert.That(back.Existing, Is.EqualTo(draft.Existing));

            var contributions = new List<ResourceType> { ResourceType.Materials, ResourceType.Human, ResourceType.Materials };
            Assert.That(DecisionPayloads.DecodeContributions(DecisionPayloads.EncodeContributions(contributions)), Is.EqualTo(contributions));
            Assert.That(DecisionPayloads.DecodeContributions(DecisionPayloads.EncodeContributions(new ResourceType[0])), Is.Empty);

            foreach (Game.Core.DecisionKind kind in System.Enum.GetValues(typeof(Game.Core.DecisionKind)))
                Assert.That(DecisionPayloads.FromWire(DecisionPayloads.ToWire(kind)), Is.EqualTo(kind));
        }

        [Test] public void MalformedRefused()
        {
            Assert.Throws<NetProtocolException>(() => DecisionPayloads.DecodeBool(null));
            Assert.Throws<NetProtocolException>(() => DecisionPayloads.DecodeBool(new byte[] { 2 }));
            Assert.Throws<NetProtocolException>(() => DecisionPayloads.DecodeBool(new byte[] { 1, 0 }), "trailing bytes");
            var w = new NetWriter();
            w.WriteInt(1);
            w.WriteByte(9);   // no such resource
            Assert.Throws<NetProtocolException>(() => DecisionPayloads.DecodeContributions(w.ToArray()));
            var big = new NetWriter();
            big.WriteInt(DecisionPayloads.MaxContributions + 1);
            Assert.Throws<NetProtocolException>(() => DecisionPayloads.DecodeContributions(big.ToArray()));
        }
    }
}
#endif
