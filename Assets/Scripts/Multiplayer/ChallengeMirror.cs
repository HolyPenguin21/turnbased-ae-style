using System;
using System.Collections;
using System.Collections.Generic;
using Game.Cards;
using Game.Combat;
using Game.Net;
using Game.Players;
using Game.Units;
using UnityEngine;

namespace Game.Multiplayer
{
    // What a challenge end sends through and asks of the network (EncounterChannel; tests join two ends directly).
    // IsConnected: whether a participant counts as connected for the input timer (Protocol.md §3.9; until S18b the host
    // reads its roster, a client its own link to the host — owner decision 2026-12-04).
    internal interface IEncounterLink
    {
        void Send(INetMessage message);
        bool IsConnected(string playerId);
    }

    // One live challenge between two machines (Protocol.md §3.7), at either end.
    // Authority (the machine playing the turn): runs the session in its popup; the remote person's side reads its inputs
    // from here (IChallengeInputSource). Every input the session executes (any side, Roll and the refused BeginDecisionTurn
    // that closes the exchange included — S15a) goes to the journal and out as EncounterStep; the accepted Accept sends
    // EncounterClose with the result. Only the authority's ordinary challenge path applies the result to its world. A
    // connected participant that sends nothing for InputTimeoutMs, a failed mirror (EncounterFallback, or silent for
    // ResyncSilenceMs while the challenge waits for it), a Resynced that does not match: the AI plays that side to the end.
    // Mirror (the remote side's owner): rebuilds the session from the setup as detached copies (its world never changes),
    // repeats each step with Execute and compares the digest; a difference asks for EncounterResync, rebuilds from the
    // setup and the journal and answers Resynced, or Fallback when the replay differs too. The person's own inputs are
    // not executed here: they go to the authority and come back as steps. The popup takes what happened, in order, from
    // TryTakeEvent.
    public sealed class ChallengeMirror : IChallengeInputSource
    {
        public const long InputTimeoutMs = DecisionArbiter.TimeoutMs;   // 60 s (Protocol.md §3.9)
        public const long ResyncSilenceMs = 30_000;

        internal enum EventKind { Step, Rebuilt, FellBack, Closed }

        // What the popup presents, in the order it happened. Card: the tactic a PlayTactic step played (it has left the
        // hand by the time the popup looks).
        internal readonly struct Event
        {
            public readonly EventKind Kind;
            public readonly ChallengeInput Input;
            public readonly ChallengeInputResult Result;
            public readonly CardData Card;

            public Event(EventKind kind, ChallengeInput input = default, ChallengeInputResult result = default, CardData card = null)
            {
                Kind = kind; Input = input; Result = result; Card = card;
            }
        }

        private enum MirrorState { Live, AwaitingResync, Fallback }

        private readonly IEncounterLink link;
        private readonly bool isAuthority;
        private readonly ChallengeSetup setup;
        private readonly byte[] setupBytes;
        private bool closed;

        // Authority
        private readonly BattleChallengeSession session;
        private readonly EncounterJournal journal = new EncounterJournal();
        private readonly string remotePlayerId;
        private readonly bool remoteAttacker, remoteDefender;
        private readonly Queue<ChallengeInput> inputs = new Queue<ChallengeInput>();
        private readonly ulong initialDigest;
        private bool aiPlaysRemote, paused, waiting;
        private long waitedMs, silentMs, lastTickMs = -1;

        // Mirror
        private readonly Func<ChallengeSetup, BuiltChallenge> build;
        private readonly string localPlayerId;
        private readonly List<Event> events = new List<Event>();
        private BuiltChallenge built;
        private MirrorState state;
        private int applied, lastSentBase = -1;
        private bool? openTurn;
        private bool abandoned;

        public string EncounterId { get; }
        public bool IsAuthority => isAuthority;
        // Authority: the result went out (or the challenge ended without one). Mirror: the authority's close came.
        public bool IsClosed => closed;
        // The authority's result (mirror; null before the close, or when it ended without one).
        public BattleChallengeRollResult? Result { get; private set; }
        internal bool Ended => closed || abandoned;
        internal bool AiPlaysRemote => aiPlaysRemote;
        internal bool Paused => paused;
        internal EncounterJournal Journal => journal;
        internal ChallengeSetup Setup => setup;
        internal BuiltChallenge Built => built;
        internal int AppliedSteps => applied;
        internal bool FellBack => state == MirrorState.Fallback;

        // The session this end runs: the authority's own, the mirror's rebuilt copy (replaced by every rebuild).
        public BattleChallengeSession Session => isAuthority ? session : built?.Session;

        private ChallengeMirror(IEncounterLink link, string encounterId, ChallengeSetup setup, byte[] setupBytes)
        {
            this.link = link ?? throw new ArgumentNullException(nameof(link));
            EncounterId = encounterId;
            this.setup = setup;
            this.setupBytes = setupBytes;
        }

        private ChallengeMirror(IEncounterLink link, string encounterId, ChallengeSetup setup, byte[] setupBytes,
            BattleChallengeSession session, string remotePlayerId) : this(link, encounterId, setup, setupBytes)
        {
            isAuthority = true;
            this.session = session;
            this.remotePlayerId = remotePlayerId;
            remoteAttacker = string.Equals(setup.AttackerOwnerId, remotePlayerId, StringComparison.Ordinal);
            remoteDefender = string.Equals(setup.DefenderOwnerId, remotePlayerId, StringComparison.Ordinal);
            initialDigest = session.Digest();
        }

        private ChallengeMirror(IEncounterLink link, string encounterId, ChallengeSetup setup, byte[] setupBytes,
            Func<ChallengeSetup, BuiltChallenge> build, string localPlayerId) : this(link, encounterId, setup, setupBytes)
        {
            this.build = build;
            this.localPlayerId = localPlayerId;
        }

        // ---- Starting ----

        // The machine playing the turn, the challenge's session not rolled yet; null offline or without the match's channel
        // (the remote side then stays with the AI).
        public static ChallengeMirror StartAuthority(BattleChallengeSession session, ChallengeSetup setup, string remotePlayerId)
            => NetMatchContext.TurnCoordinator?.Encounters?.StartAuthority(session, setup, remotePlayerId);

        // The remote side's owner, on the authority's EncounterOpen (the match's channel opens the popup for it).
        public static ChallengeMirror StartMirror(EncounterOpen open)
            => NetMatchContext.TurnCoordinator?.Encounters?.OpenMirror(open);

        // The aviation challenge on the machine playing the turn: a live challenge when exactly one side belongs to a
        // person on another machine — its seed goes to useRoller before the roll. Null: no remote person, offline, or the
        // setup could not be taken (the remote side stays with the AI).
        public static ChallengeMirror TryStartAuthority(BattleChallengeSession session, UnitData attacker, UnitData attackerHero,
            UnitData defender, UnitData defenderHero, string title, Action<SeededTokenRoller> useRoller)
        {
            EncounterChannel channel = NetMatchContext.TurnCoordinator?.Encounters;
            string remote = RemoteParticipant(attacker?.Owner, defender?.Owner);
            if (channel == null || remote == null || session == null) return null;
            // A person not connected now would not see the challenge (until S18b nothing resends the open on a return).
            if (!channel.Reaches(remote)) { Debug.Log("[MP] " + remote + " is not connected: the AI decides the challenge"); return null; }
            int seed = new System.Random().Next();
            ChallengeSetup setup;
            try
            {
                setup = EncounterSetupCodec.CaptureChallenge(session, attacker, attackerHero, defender, defenderHero,
                    defenderRetreating: false, title, seed, channel.Config ?? throw new InvalidOperationException("No game config here."));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MP] Challenge setup not taken (" + ex.Message + "): the AI decides for " + remote);
                return null;
            }
            useRoller?.Invoke(new SeededTokenRoller(seed));
            return channel.StartAuthority(session, setup, remote);
        }

        // The one person of another machine among the two owners; null when there is none (or two different ones).
        internal static string RemoteParticipant(PlayerSetupData attackerOwner, PlayerSetupData defenderOwner)
        {
            string a = attackerOwner?.Control == PlayerControl.RemoteHuman ? attackerOwner.PlayerId : null;
            string d = defenderOwner?.Control == PlayerControl.RemoteHuman ? defenderOwner.PlayerId : null;
            if (a != null && d != null && !string.Equals(a, d, StringComparison.Ordinal)) return null;
            return a ?? d;
        }

        internal static ChallengeMirror StartAuthority(BattleChallengeSession session, ChallengeSetup setup,
            string remotePlayerId, IEncounterLink link)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (setup == null) throw new ArgumentNullException(nameof(setup));
            var m = new ChallengeMirror(link, Guid.NewGuid().ToString("N"), setup, EncounterSetupCodec.EncodeChallenge(setup),
                session, remotePlayerId);
            session.InputExecuted += m.OnExecuted;
            m.SendOpen();
            return m;
        }

        // A mirror from the authority's open; a setup that cannot be rebuilt here falls back at once (the authority's AI
        // takes the side, the popup shows only the result).
        internal static ChallengeMirror StartMirror(EncounterOpen open, IEncounterLink link, string localPlayerId,
            Func<ChallengeSetup, BuiltChallenge> build)
        {
            if (open == null) throw new ArgumentNullException(nameof(open));
            ChallengeSetup setup = null;
            Exception failure = null;
            try { setup = EncounterSetupCodec.DecodeChallenge(open.Setup); }
            catch (Exception ex) { failure = ex; }
            var m = new ChallengeMirror(link, open.EncounterId, setup, open.Setup, build, localPlayerId);
            if (failure == null)
            {
                try { m.built = build(setup); }
                catch (Exception ex) { failure = ex; }
            }
            if (failure != null) m.FallBack("setup: " + failure.Message);
            return m;
        }

        // ---- Authority ----

        private void SendOpen() => link.Send(new EncounterOpen
        {
            EncounterId = EncounterId, Kind = EncounterKind.Challenge, Seed = setup.Seed, Setup = setupBytes,
            ParticipantPlayerIds = new[] { remotePlayerId },
        });

        private bool RemoteSide(bool defenderSide) => defenderSide ? remoteDefender : remoteAttacker;

        public bool Owns(bool defenderSide) => isAuthority && !closed && !aiPlaysRemote && RemoteSide(defenderSide);

        public IEnumerator NextInput(bool defenderSide, Action<ChallengeInput> got, Func<bool> cancelled)
        {
            if (got == null) throw new ArgumentNullException(nameof(got));
            if (!Owns(defenderSide)) yield break;
            waiting = true;
            waitedMs = 0;
            try
            {
                while (Owns(defenderSide) && cancelled?.Invoke() != true)
                {
                    if (!paused && inputs.Count > 0)
                    {
                        ChallengeInput input = inputs.Dequeue();
                        if (input.DefenderSide != defenderSide) continue;
                        got(input);
                        yield break;
                    }
                    if (waitedMs >= InputTimeoutMs)
                    {
                        PlayRemoteByAi("no input for " + InputTimeoutMs / 1000 + " s");
                        yield break;
                    }
                    yield return null;
                }
            }
            finally { waiting = false; }
        }

        private void OnExecuted(ChallengeInput input, ChallengeInputResult result)
        {
            if (closed) return;
            // An input of the remote side counts only inside its own decision turn: the person acts after seeing the
            // turn open, so anything queued before belongs to an earlier one.
            if (input.Kind == ChallengeInputKind.BeginDecisionTurn && result.Accepted && RemoteSide(result.DefenderTurn)
                || input.Kind == ChallengeInputKind.EndDecisionTurn && RemoteSide(input.DefenderSide))
                inputs.Clear();
            byte[] bytes = EncounterSetupCodec.EncodeInput(input);
            ulong digest = session.Digest();
            int step = journal.Count + 1;
            journal.Append(step, bytes, digest);
            link.Send(new EncounterStep { EncounterId = EncounterId, StepSeq = step, Input = bytes, Digest = digest });
            if (input.Kind == ChallengeInputKind.Accept && result.Accepted) Close(session.ToRollResult());
        }

        private void Close(BattleChallengeRollResult? roll)
        {
            if (closed) return;
            closed = true;
            session.InputExecuted -= OnExecuted;
            inputs.Clear();
            link.Send(new EncounterClose
            {
                EncounterId = EncounterId, Result = roll.HasValue ? EncounterSetupCodec.EncodeResult(roll.Value) : null,
            });
        }

        // The authority's challenge ended without a result (its presentation was cancelled): the mirror closes too.
        internal void Cancel()
        {
            if (isAuthority) Close(null);
            else Abandon("cancelled");
        }

        private void PlayRemoteByAi(string reason)
        {
            if (aiPlaysRemote || closed) return;
            aiPlaysRemote = true;
            paused = false;
            inputs.Clear();
            Debug.Log("[MP] Challenge " + EncounterId + ": the AI plays " + remotePlayerId + "'s side (" + reason + ")");
        }

        private void PauseForResync()
        {
            paused = true;
            silentMs = 0;
            inputs.Clear();
            int upTo = journal.Count;
            link.Send(new EncounterResync { EncounterId = EncounterId, UpToStepSeq = upTo, Journal = journal.Snapshot(upTo) });
        }

        // A participant whose process restarted (S18b calls it): the same open again, then the whole journal; the challenge
        // waits for its Resynced as after a mismatch.
        public void ResendOpenAndJournal()
        {
            if (!isAuthority || closed || aiPlaysRemote) return;
            SendOpen();
            PauseForResync();
        }

        // The remote person left the match (the host's channel): nobody will answer, the AI plays their side to the end.
        internal void RemoteLeft()
        {
            if (isAuthority) PlayRemoteByAi(remotePlayerId + " left the match");
        }

        internal string RemotePlayerId => remotePlayerId;

        // Each frame (the channel): the timers count only while the participant is connected; a cancelled session closes.
        internal void Tick(long nowMs)
        {
            long dt = lastTickMs < 0 ? 0 : Math.Max(0, nowMs - lastTickMs);
            lastTickMs = nowMs;
            if (!isAuthority || closed) return;
            if (session.IsCancelled) { Close(null); return; }
            if (aiPlaysRemote || !link.IsConnected(remotePlayerId)) return;
            if (paused)
            {
                silentMs += dt;
                if (silentMs >= ResyncSilenceMs) PlayRemoteByAi("the mirror stayed silent while resyncing");
            }
            else if (waiting) waitedMs += dt;
        }

        // ---- Both: messages from the other end ----

        internal void Receive(INetMessage message)
        {
            if (isAuthority) ReceiveAtAuthority(message);
            else ReceiveAtMirror(message);
        }

        private void ReceiveAtAuthority(INetMessage message)
        {
            if (closed) return;
            switch (message)
            {
                case EncounterInput m:
                    // InputSeq: the step the input follows — the last one the person saw, plus their inputs sent since (a
                    // tactic and Accept go together). Each queued input will make one step. An input made on another
                    // state (a step it had not seen yet, a restarted mirror's old one) or while the mirror resyncs is dropped.
                    if (aiPlaysRemote || paused || m.InputSeq != journal.Count + inputs.Count) return;
                    ChallengeInput input;
                    try { input = EncounterSetupCodec.DecodeInput(m.Input); }
                    catch (Exception ex) { Debug.LogWarning("[MP] Challenge input dropped: " + ex.Message); return; }
                    // The person decides only their own side's turn: Roll, the turn order and Accept are the authority's.
                    if (!RemoteSide(input.DefenderSide) || input.Kind != ChallengeInputKind.SpendLuck
                        && input.Kind != ChallengeInputKind.PlayTactic && input.Kind != ChallengeInputKind.EndDecisionTurn) return;
                    inputs.Enqueue(input);
                    return;
                case EncounterResyncRequest m:
                    if (aiPlaysRemote) return;
                    Debug.Log("[MP] Challenge " + EncounterId + ": mirror differs at step " + m.MismatchStepSeq + ", resync");
                    PauseForResync();
                    return;
                case EncounterResynced m:
                    if (!paused) return;
                    bool known = m.RestoredStepSeq >= 0 && m.RestoredStepSeq <= journal.Count;
                    if (!known || m.Digest != (m.RestoredStepSeq == 0 ? initialDigest : journal.DigestAt(m.RestoredStepSeq)))
                    { PlayRemoteByAi("resynced to a different state"); return; }
                    paused = false;
                    return;
                case EncounterFallback m:
                    PlayRemoteByAi("the mirror fell back: " + m.Reason);
                    return;
            }
        }

        // ---- Mirror ----

        // The popup's own side(s): this machine's player's.
        internal bool OwnsSide(bool defenderSide) => !isAuthority && setup != null && string.Equals(
            defenderSide ? setup.DefenderOwnerId : setup.AttackerOwnerId, localPlayerId, StringComparison.Ordinal);

        // The person may act now (in step with the authority, not closed).
        internal bool Interactive => !isAuthority && !closed && !abandoned && state == MirrorState.Live && built != null;

        // The decision turn open after the last executed step (the popup opens its own side's controls on it).
        internal bool? OpenTurn => openTurn;

        // The person's own input: to the authority only; it comes back as a step. It follows the last step seen here, or
        // the person's previous input not echoed yet (a tactic, then Accept).
        internal void Submit(ChallengeInput input)
        {
            if (!Interactive) return;
            lastSentBase = Math.Max(applied, lastSentBase + 1);
            link.Send(new EncounterInput { EncounterId = EncounterId, InputSeq = lastSentBase, Input = EncounterSetupCodec.EncodeInput(input) });
        }

        internal bool TryTakeEvent(out Event e)
        {
            if (events.Count == 0) { e = default; return false; }
            e = events[0];
            events.RemoveAt(0);
            return true;
        }

        // The popup went away without the close (a scene reset, it could not be shown): the authority's AI takes the side.
        internal void Abandon(string reason)
        {
            if (isAuthority || closed || abandoned) return;
            abandoned = true;
            if (state != MirrorState.Fallback) link.Send(new EncounterFallback { EncounterId = EncounterId, Reason = reason });
            state = MirrorState.Fallback;
        }

        private void ReceiveAtMirror(INetMessage message)
        {
            if (closed) return;
            switch (message)
            {
                case EncounterStep m:
                    if (abandoned || state != MirrorState.Live || m.StepSeq <= applied) return;
                    if (m.StepSeq != applied + 1) { RequestResync(m.StepSeq, Session.Digest()); return; }
                    ChallengeInput input;
                    try { input = EncounterSetupCodec.DecodeInput(m.Input); }
                    catch (Exception) { RequestResync(m.StepSeq, Session.Digest()); return; }
                    CardData card = input.Kind == ChallengeInputKind.PlayTactic ? Session.FindTactic(input.DefenderSide, input.CardRuntimeId) : null;
                    ChallengeInputResult result = Apply(input);
                    applied = m.StepSeq;
                    ulong digest = Session.Digest();
                    if (digest != m.Digest) { RequestResync(m.StepSeq, digest); return; }
                    events.Add(new Event(EventKind.Step, input, result, card));
                    return;
                case EncounterResync m:
                    if (abandoned || state == MirrorState.Fallback) return;
                    Rebuild(m);
                    return;
                case EncounterClose m:
                    closed = true;
                    try { Result = m.Result == null ? (BattleChallengeRollResult?)null : EncounterSetupCodec.DecodeResult(m.Result); }
                    catch (Exception ex) { Debug.LogWarning("[MP] Challenge result unreadable: " + ex.Message); Result = null; }
                    events.Add(new Event(EventKind.Closed));
                    return;
            }
        }

        // Execute and follow the open decision turn.
        private ChallengeInputResult Apply(ChallengeInput input)
        {
            ChallengeInputResult result = Session.Execute(input);
            if (input.Kind == ChallengeInputKind.BeginDecisionTurn) openTurn = result.Accepted ? result.DefenderTurn : (bool?)null;
            else if (input.Kind == ChallengeInputKind.EndDecisionTurn && result.Accepted || input.Kind == ChallengeInputKind.Accept)
                openTurn = null;
            return result;
        }

        // Debug (tests, the -mpdesync launch option): the mirror's session goes back to before the roll; the mirror finds
        // its state differs from the last step's at once (the next step may wait for this person) and the resync path runs.
        internal void DebugCorrupt()
        {
            if (isAuthority || setup == null || state != MirrorState.Live) return;
            Debug.LogWarning("[MP] Challenge " + EncounterId + ": mirror state corrupted on purpose (debug)");
            built = build(setup);
            openTurn = null;
            RequestResync(applied, Session.Digest());
        }

        private void RequestResync(int step, ulong local)
        {
            state = MirrorState.AwaitingResync;
            link.Send(new EncounterResyncRequest { EncounterId = EncounterId, MismatchStepSeq = step, LocalDigest = local });
        }

        // From the setup and the seed again, then the journal step by step, each digest compared.
        private void Rebuild(EncounterResync m)
        {
            JournalEntryDto[] entries = m.Journal ?? Array.Empty<JournalEntryDto>();
            try
            {
                if (setup == null) throw new InvalidOperationException("no setup");
                if (entries.Length != m.UpToStepSeq) throw new InvalidOperationException("incomplete journal");
                built = build(setup);
                openTurn = null;
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i].StepSeq != i + 1) throw new InvalidOperationException("journal gap at " + (i + 1));
                    Apply(EncounterSetupCodec.DecodeInput(entries[i].Input));
                    if (Session.Digest() != entries[i].Digest) throw new InvalidOperationException("replay differs at step " + (i + 1));
                }
            }
            catch (Exception ex)
            {
                FallBack(ex.Message);
                return;
            }
            applied = entries.Length;
            lastSentBase = -1;   // the authority dropped what was on the way
            state = MirrorState.Live;
            events.Add(new Event(EventKind.Rebuilt));
            link.Send(new EncounterResynced { EncounterId = EncounterId, RestoredStepSeq = applied, Digest = Session.Digest() });
        }

        private void FallBack(string reason)
        {
            Debug.LogWarning("[MP] Challenge " + EncounterId + " mirror fell back: " + reason);
            state = MirrorState.Fallback;
            link.Send(new EncounterFallback { EncounterId = EncounterId, Reason = reason });
            events.Add(new Event(EventKind.FellBack));
        }
    }
}
