#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class KickTests
    {
        [Test]
        public void KickRevokesToken()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Join(2);
            string kickReason = null;
            var rejects = new List<RejectReason>();
            var left = new List<NetPeerId>();
            client.Subscribe<Kick>((m, from) => kickReason = m.Reason);
            client.Subscribe<Reject>((m, from) => rejects.Add(m.Reason));
            kit.Host.MemberLeft += p => left.Add(p);
            bool lost = false; client.ConnectionLost += () => lost = true;

            kit.Host.Kick(new NetPeerId(2), "bye");
            kit.Pump();

            Assert.That(kickReason, Is.EqualTo("bye"));
            Assert.That(client.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(client.RejectedReason, Is.EqualTo(RejectReason.Kicked));
            Assert.That(left, Is.EqualTo(new[] { new NetPeerId(2) }));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)), Is.Null);
            Assert.That(lost, Is.False);

            client.Reconnect(default); // same address and the revoked token
            kit.Pump();

            Assert.That(rejects, Is.EqualTo(new[] { RejectReason.Kicked }));
            Assert.That(client.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)), Is.Null);
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(1));
        }
    }
}
#endif
