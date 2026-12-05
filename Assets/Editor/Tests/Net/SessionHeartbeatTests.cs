#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class SessionHeartbeatTests
    {
        private static NetMessageCodec Codec() { var c = new NetMessageCodec(); NetMessages.RegisterAll(c); return c; }

        [Test]
        public void DropMakesLost()
        {
            var net = new LoopbackNetwork(); long now = 0;
            var host = new HostSession(net.Create("host", new NetPeerId(1)), Codec(), new NetPeerId(1), "H");
            host.Start(null, 4, "b");
            var client = new ClientSession(net.Create("c", new NetPeerId(2)), Codec(), "b");
            bool lost = false, left = false; client.ConnectionLost += () => lost = true; client.HostLeft += () => left = true;
            client.Connect("host", "C", null, null, default);
            for (int i = 0; i < 5; i++) { host.Tick(now); client.Tick(now); }
            Assert.That(host.IsConnected(new NetPeerId(2)), Is.True);
            net.DropConnection(new NetPeerId(2));
            now += 10_001; host.Tick(now); client.Tick(now);
            Assert.That(host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Lost));
            Assert.That(host.IsConnected(new NetPeerId(2)), Is.False);
            Assert.That(host.IsConnected(new NetPeerId(1)), Is.True, "the host itself");
            Assert.That(host.IsConnected(new NetPeerId(9)), Is.False, "not a member");
            Assert.That(lost, Is.True); Assert.That(left, Is.False);
            Assert.That(client.State, Is.EqualTo(ClientState.Lost));
        }

        [Test]
        public void SilenceMakesLost()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Join(2);
            var lostOnHost = new List<NetPeerId>();
            kit.Host.MemberLost += p => lostOnHost.Add(p);
            bool lost = false; client.ConnectionLost += () => lost = true;

            kit.Net.SetPaused(true); // nothing is delivered: both sides hear silence
            kit.Now += NetSession.SilenceTimeoutMs;
            kit.Pump(1);

            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Lost));
            Assert.That(lostOnHost, Is.EqualTo(new[] { new NetPeerId(2) }));
            Assert.That(lost, Is.True);
            Assert.That(client.State, Is.EqualTo(ClientState.Lost));
        }

        [Test]
        public void PingKeepsConnectionAlive()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Join(2);
            bool lost = false; client.ConnectionLost += () => lost = true;

            for (int step = 0; step < 60; step++) { kit.Now += 500; kit.Pump(1); }

            Assert.That(lost, Is.False);
            Assert.That(client.State, Is.EqualTo(ClientState.Connected));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Connected));
        }

        [Test]
        public void ReconnectSameSlot()
        {
            var kit = new SessionTestKit();
            ClientSession a = kit.Join(2);
            kit.Join(3);
            int slot = kit.Host.Roster.Find(new NetPeerId(2)).SlotIndex;
            string token = a.ReconnectToken;
            int joins = 0; kit.Host.MemberJoined += p => joins++;
            NetPeerId returnedPeer = default; ResumeInfo returnedResume = default;
            kit.Host.MemberReturned += (p, r) => { returnedPeer = p; returnedResume = r; };

            kit.Net.DropConnection(new NetPeerId(2));
            kit.Pump();
            Assert.That(a.State, Is.EqualTo(ClientState.Lost));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Lost));

            var resume = new ResumeInfo
            {
                LastAppliedCanonSeq = 7, ActiveLeaseId = "lease", PendingSubmissionId = "sub",
                ActiveEncounterIds = new[] { "e1" },
            };
            a.Reconnect(resume);
            kit.Pump();

            SessionMember member = kit.Host.Roster.Find(new NetPeerId(2));
            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(a.ReconnectToken, Is.EqualTo(token));
            Assert.That(member.State, Is.EqualTo(MemberState.Connected));
            Assert.That(member.SlotIndex, Is.EqualTo(slot));
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(3));
            Assert.That(joins, Is.Zero);
            Assert.That(returnedPeer, Is.EqualTo(new NetPeerId(2)));
            Assert.That(returnedResume.LastAppliedCanonSeq, Is.EqualTo(7));
            Assert.That(returnedResume.ActiveLeaseId, Is.EqualTo("lease"));
            Assert.That(returnedResume.PendingSubmissionId, Is.EqualTo("sub"));
            Assert.That(returnedResume.ActiveEncounterIds, Is.EqualTo(new[] { "e1" }));
        }

        [Test]
        public void TokenWithOtherPeerRejected()
        {
            var kit = new SessionTestKit();
            ClientSession a = kit.Join(2);
            ClientSession impostor = kit.Client(3);

            impostor.Connect("host", "B", null, a.ReconnectToken, default);
            kit.Pump();

            Assert.That(impostor.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(impostor.RejectedReason, Is.EqualTo(RejectReason.TokenPeerMismatch));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(3)), Is.Null);
            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Connected));
        }

        [Test]
        public void HostLeftIsDistinct()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Join(2);
            bool lost = false, left = false;
            client.ConnectionLost += () => lost = true;
            client.HostLeft += () => left = true;

            kit.Host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft, Text = "bye" });
            kit.Pump();
            kit.Now += NetSession.SilenceTimeoutMs * 2;
            kit.Pump();

            Assert.That(left, Is.True);
            Assert.That(lost, Is.False);
            Assert.That(client.State, Is.EqualTo(ClientState.Idle));
        }

        // S11c: in a match the host leaves with MatchAborted(HostLeft) — the same HostLeft; the message still reaches
        // its subscribers. MatchAborted with another reason is only a message.
        [Test]
        public void MatchAbortedHostLeftIsHostLeft()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Join(2);
            bool lost = false, left = false;
            var aborted = new List<AbortReason>();
            client.ConnectionLost += () => lost = true;
            client.HostLeft += () => left = true;
            client.Subscribe<MatchAborted>((m, from) => aborted.Add(m.Reason));

            kit.Host.Broadcast(new MatchAborted { Reason = AbortReason.Error, Text = "error" });
            kit.Pump();
            Assert.That(left, Is.False);
            Assert.That(client.State, Is.EqualTo(ClientState.Connected));

            kit.Host.Broadcast(new MatchAborted { Reason = AbortReason.HostLeft, Text = "bye" });
            kit.Pump();
            kit.Now += NetSession.SilenceTimeoutMs * 2;
            kit.Pump();

            Assert.That(left, Is.True);
            Assert.That(lost, Is.False);
            Assert.That(client.State, Is.EqualTo(ClientState.Idle));
            Assert.That(aborted, Is.EqualTo(new[] { AbortReason.Error, AbortReason.HostLeft }));
        }
    }
}
#endif
