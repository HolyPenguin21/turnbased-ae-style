#if UNITY_INCLUDE_TESTS
using System.Linq;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S08: every lobby change goes through LobbyRules; the room's messages carry the state; the session follows the
    // room's capacity and password. Pure core: no game types (hooks are a fake).
    public sealed class LobbyRulesTests
    {
        private const int Random = 1, Iron = 0, Ashen = 4;
        private static readonly NetPeerId Host = new NetPeerId(1), A = new NetPeerId(2), B = new NetPeerId(3);

        private sealed class Hooks : ILobbyRuleHooks
        {
            public bool DeckOk = true;
            public bool ValidateLoadout(byte[] bytes, int faction, out string deckName)
            {
                deckName = "Deck" + bytes.Length;
                return DeckOk && bytes[0] == faction;   // the fake deck's first byte is its faction
            }
            public int PickColor(LobbyState state, int slotIndex)
            {
                for (int c = 0; ; c++)
                    if (!state.Slots.Any(s => s.Index != slotIndex && s.IsOccupied && s.ColorIndex == c)) return c;
            }
            public int RandomFaction() => Random;
            public bool IsSelectableFaction(int faction, bool human) => faction == Iron || faction == Ashen || (!human && faction == Random);
            public bool IsSelectableColor(int colorIndex) => colorIndex >= 0 && colorIndex < 5;
            public int HumanFaction() => Iron;
            public string PickAiName(LobbyState state) => "Bot";
        }

        private Hooks hooks;
        private LobbyState state;

        [SetUp] public void SetUp()
        {
            hooks = new Hooks();
            state = LobbyState.Create(new LobbySettings { Name = "Room", MaxSlots = 4 });
            Assert.That(LobbyRules.Join(state, Host, "H", hooks), Is.EqualTo(0));
            Assert.That(LobbyRules.Join(state, A, "A", hooks), Is.EqualTo(1));
            Assert.That(LobbyRules.Join(state, B, "B", hooks), Is.EqualTo(2));
        }

        private bool Apply(NetPeerId from, LobbyIntentKind kind, int slot, int value = 0, byte[] payload = null,
                           LobbySettings settings = null) =>
            LobbyRules.Apply(state, new LobbyIntent { Kind = kind, SlotIndex = slot, IntValue = value, Payload = payload,
                Settings = settings }, from, Host, hooks, out _);

        private void AllReady()
        {
            foreach (var (peer, slot) in new[] { (Host, 0), (A, 1), (B, 2) })
            {
                Assert.IsTrue(Apply(peer, LobbyIntentKind.SetDeck, slot, payload: new byte[] { Iron }));
                Assert.IsTrue(Apply(peer, LobbyIntentKind.SetReady, slot, 1));
            }
        }

        [Test] public void ClientCannotEditOthers()
        {
            Assert.IsFalse(Apply(B, LobbyIntentKind.SetFaction, 1, Ashen));
            Assert.IsFalse(Apply(B, LobbyIntentKind.SetColor, 1, 4));
            Assert.IsFalse(Apply(B, LobbyIntentKind.SetDeck, 1, payload: new byte[] { Iron }));
            Assert.IsFalse(Apply(Host, LobbyIntentKind.SetFaction, 1, Ashen));   // the host neither: a human's own slot
            Assert.That(state.Slots[1].Faction, Is.EqualTo(Iron));
            Assert.IsTrue(Apply(A, LobbyIntentKind.SetFaction, 1, Ashen));
            Assert.That(state.Slots[1].Faction, Is.EqualTo(Ashen));
            Assert.IsFalse(Apply(A, LobbyIntentKind.SetFaction, 1, Random));      // a human cannot be Random
        }

        [Test] public void ColorTaken()
        {
            int hostColor = state.Slots[0].ColorIndex;
            Assert.IsFalse(Apply(A, LobbyIntentKind.SetColor, 1, hostColor));
            Assert.IsTrue(Apply(A, LobbyIntentKind.SetColor, 1, 4));
            Assert.That(state.Slots[1].ColorIndex, Is.EqualTo(4));
            Assert.IsFalse(Apply(A, LobbyIntentKind.SetColor, 1, 99));
        }

        [Test] public void SettingsResetReady()
        {
            AllReady();
            Assert.That(state.Slots.Take(3).All(s => s.Ready), Is.True);
            var settings = state.Settings.Clone();
            settings.MapSize = 7;
            Assert.IsFalse(Apply(A, LobbyIntentKind.ChangeSettings, 0, settings: settings));
            Assert.That(state.Slots[1].Ready, Is.True);
            Assert.IsTrue(Apply(Host, LobbyIntentKind.ChangeSettings, 0, settings: settings));
            Assert.That(state.Settings.MapSize, Is.EqualTo(7));
            Assert.That(state.Slots.Where(s => s.Kind == LobbySlotKind.Human).All(s => !s.Ready), Is.True);
        }

        [Test] public void OnlyHostAddsAi()
        {
            Assert.IsFalse(Apply(A, LobbyIntentKind.AddAi, 3));
            Assert.That(state.Slots[3].Kind, Is.EqualTo(LobbySlotKind.Open));
            Assert.IsTrue(Apply(Host, LobbyIntentKind.AddAi, 3));
            LobbySlot ai = state.Slots[3];
            Assert.That(ai.Kind, Is.EqualTo(LobbySlotKind.Ai));
            Assert.That(ai.Faction, Is.EqualTo(Random));
            Assert.That(state.Slots.Take(3).Any(s => s.ColorIndex == ai.ColorIndex), Is.False);
            Assert.IsFalse(Apply(A, LobbyIntentKind.SetAiFaction, 3, Ashen));
            Assert.IsTrue(Apply(Host, LobbyIntentKind.SetAiFaction, 3, Ashen));
            Assert.IsFalse(Apply(Host, LobbyIntentKind.AddAi, 3));                 // not open any more
            Assert.IsTrue(Apply(Host, LobbyIntentKind.RemoveSlot, 3));
            Assert.That(state.Slots[3].Kind, Is.EqualTo(LobbySlotKind.Open));
        }

        [Test] public void CanStartRules()
        {
            Assert.IsFalse(LobbyRules.CanStart(state, out string reason));          // nobody ready
            Assert.That(reason, Is.Not.Empty);
            AllReady();
            Assert.IsTrue(LobbyRules.CanStart(state, out reason), reason);
            Assert.IsTrue(Apply(B, LobbyIntentKind.SetDeck, 2, payload: new byte[] { Ashen }));   // another faction's deck
            Assert.That(state.Slots[2].DeckValid, Is.False);
            Assert.IsFalse(Apply(B, LobbyIntentKind.SetReady, 2, 1));
            Assert.IsFalse(LobbyRules.CanStart(state, out _));

            var alone = LobbyState.Create(new LobbySettings { MaxSlots = 2 });
            LobbyRules.Join(alone, Host, "H", hooks);
            LobbyRules.Apply(alone, new LobbyIntent { Kind = LobbyIntentKind.SetDeck, SlotIndex = 0, Payload = new byte[] { Iron } }, Host, Host, hooks, out _);
            LobbyRules.Apply(alone, new LobbyIntent { Kind = LobbyIntentKind.SetReady, SlotIndex = 0, IntValue = 1 }, Host, Host, hooks, out _);
            Assert.IsFalse(LobbyRules.CanStart(alone, out _));                       // one slot taken
        }

        [Test] public void SlotsFollowMaxSlotsAndCapacity()
        {
            Assert.That(LobbyRules.HumanCapacity(state), Is.EqualTo(4));
            Assert.IsTrue(Apply(Host, LobbyIntentKind.CloseSlot, 3));
            Assert.That(state.Settings.MaxSlots, Is.EqualTo(3));
            Assert.That(LobbyRules.HumanCapacity(state), Is.EqualTo(3));
            Assert.IsFalse(Apply(Host, LobbyIntentKind.CloseSlot, 2));               // a human sits there
            var two = state.Settings.Clone(); two.MaxSlots = 2;
            Assert.IsFalse(Apply(Host, LobbyIntentKind.ChangeSettings, 0, settings: two));   // three players
            LobbyRules.Leave(state, B);
            Assert.IsTrue(Apply(Host, LobbyIntentKind.ChangeSettings, 0, settings: two));
            Assert.That(state.Count(LobbySlotKind.Closed), Is.EqualTo(2));
            var four = state.Settings.Clone(); four.MaxSlots = 4;
            Assert.IsTrue(Apply(Host, LobbyIntentKind.ChangeSettings, 0, settings: four));
            Assert.That(state.Count(LobbySlotKind.Closed), Is.EqualTo(0));
            Assert.IsTrue(Apply(Host, LobbyIntentKind.AddAi, 2));
            Assert.That(LobbyRules.HumanCapacity(state), Is.EqualTo(3));             // the AI seat is no human seat
        }

        [Test] public void KickAndLeaveFreeTheSlot()
        {
            Assert.IsFalse(Apply(A, LobbyIntentKind.Kick, 2));
            Assert.IsFalse(Apply(Host, LobbyIntentKind.Kick, 0));
            Assert.IsTrue(Apply(Host, LobbyIntentKind.Kick, 2));
            Assert.That(state.Slots[2].Kind, Is.EqualTo(LobbySlotKind.Open));
            LobbyRules.Leave(state, A);
            Assert.That(state.Slots[1].Kind, Is.EqualTo(LobbySlotKind.Open));
            Assert.That(LobbyRules.Join(state, A, "A", hooks), Is.EqualTo(1));
            Assert.That(LobbyRules.Join(state, A, "A", hooks), Is.EqualTo(1));      // already seated
        }

        [Test] public void LobbyMessagesRoundTrip()
        {
            Assert.IsTrue(Apply(Host, LobbyIntentKind.AddAi, 3));
            Assert.IsTrue(Apply(A, LobbyIntentKind.SetDeck, 1, payload: new byte[] { Iron }));
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsTrue(codec.TryDecode(codec.Encode(LobbyStateMsg.From(state)), out INetMessage decoded, out string error), error);
            LobbyState copy = ((LobbyStateMsg)decoded).State.ToState();
            Assert.That(copy.Settings.Name, Is.EqualTo("Room"));
            Assert.That(copy.Slots.Select(s => s.Kind), Is.EqualTo(state.Slots.Select(s => s.Kind)));
            Assert.That(copy.Slots[1].Peer, Is.EqualTo(A));
            Assert.That(copy.Slots[1].DeckName, Is.EqualTo(state.Slots[1].DeckName));
            Assert.That(copy.Slots[1].DeckValid, Is.True);
            Assert.That(copy.Slots[1].LoadoutBytes, Is.Null);                        // decks stay on the host
            Assert.That(copy.Slots[3].Name, Is.EqualTo("Bot"));

            var intent = new LobbyIntent { Kind = LobbyIntentKind.SetDeck, SlotIndex = 1, Payload = new byte[] { 9, 8 } };
            Assert.IsTrue(codec.TryDecode(codec.Encode(LobbyIntentMsg.From(intent)), out decoded, out error), error);
            LobbyIntent back = ((LobbyIntentMsg)decoded).ToIntent();
            Assert.That(back.Kind, Is.EqualTo(LobbyIntentKind.SetDeck));
            Assert.That(back.Payload, Is.EqualTo(new byte[] { 9, 8 }));
            Assert.That(back.Settings, Is.Null);

            var settings = new LobbyIntent { Kind = LobbyIntentKind.ChangeSettings, StringValue = "secret",
                Settings = new LobbySettings { Name = "R", MaxSlots = 3, Visibility = LobbyVisibility.FriendsOnly } };
            Assert.IsTrue(codec.TryDecode(codec.Encode(LobbyIntentMsg.From(settings)), out decoded, out error), error);
            back = ((LobbyIntentMsg)decoded).ToIntent();
            Assert.That(back.StringValue, Is.Null);                                  // a password never travels
            Assert.That(back.Settings.MaxSlots, Is.EqualTo(3));
            Assert.That(back.Settings.Visibility, Is.EqualTo(LobbyVisibility.FriendsOnly));
        }

        [Test] public void SessionFollowsCapacityAndPassword()
        {
            var kit = new SessionTestKit(maxMembers: 4);
            kit.Join(2);
            kit.Host.MaxMembers = 2;
            ClientSession late = kit.Client(3);
            late.Connect("host", "C", null, null, default);
            kit.Pump();
            Assert.That(late.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(late.RejectedReason, Is.EqualTo(RejectReason.LobbyFull));

            kit.Host.MaxMembers = 4;
            kit.Host.SetPassword("hash");
            ClientSession guest = kit.Client(4);
            guest.Connect("host", "D", null, null, default);
            kit.Pump();
            Assert.That(guest.RejectedReason, Is.EqualTo(RejectReason.WrongPassword));
            ClientSession friend = kit.Client(5);
            friend.Connect("host", "E", "hash", null, default);
            kit.Pump();
            Assert.That(friend.State, Is.EqualTo(ClientState.Connected));
        }
    }
}
#endif
