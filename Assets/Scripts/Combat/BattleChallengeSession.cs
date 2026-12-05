using System;
using Game.Cards;
using Game.Units;

namespace Game.Combat
{
    public enum BattleChallengeMode
    {
        GroundCombat,
        CaptureKill,
    }

    // Presentation-neutral mutable state for one tokens/Luck challenge. The popup may animate and
    // ask a human what to do, but tokens, remaining Luck, rerolls and the decision order live here.
    // From outside the session changes only through Execute(ChallengeInput); the token source
    // (rollTokens) is its only randomness, so the same inputs over the same source replay exactly.
    public sealed class BattleChallengeSession : IDisposable
    {
        private readonly UnitData _attacker;
        private readonly UnitData _defender;
        private readonly AbilityMagnitudes _magnitudes;
        private readonly Func<int, bool[]> _rollTokens;
        private ChallengeDecisionOrder _decisionOrder;
        private bool? _decisionSide;
        private bool _attackerTacticUsed, _defenderTacticUsed;
        private bool _rolled, _cancelled, _accepted, _duelComplete;
        // The open decision turn changed the result (a Luck reroll or an accepted tactical card);
        // EndDecisionTurn re-opens the other side on it.
        private bool _turnChangedResult;
        public bool IsAccepted => _accepted;
        public bool IsCancelled => _cancelled;
        private bool Closed => _accepted || _cancelled;
        public int AttackerModifier { get; private set; }
        public int DefenderModifier { get; private set; }
        public bool TacticsCritical { get; }

        public BattleChallengeMode Mode { get; }
        public int AttackerPoolSize { get; }
        public int DefenderPoolSize { get; }
        private bool[] _attackerTokens;
        public bool[] AttackerTokens => _attackerTokens == null ? null : (bool[])_attackerTokens.Clone();
        private bool[] _defenderTokens;
        public bool[] DefenderTokens => _defenderTokens == null ? null : (bool[])_defenderTokens.Clone();
        public int AttackerLuckRemaining { get; private set; }
        public int DefenderLuckRemaining { get; private set; }
        public bool LastSpendHit { get; private set; }

        public BattleChallengeSession(BattleChallengeMode mode,
            UnitData attacker, UnitData defender,
            int attackerPoolSize, int defenderPoolSize,
            int attackerLuck, int defenderLuck,
            AbilityMagnitudes magnitudes, bool defenderIsRetreating = false,
            Func<int, bool[]> rollTokens = null, bool tacticsCritical = false)
        {
            // defenderIsRetreating is part of the battle screen's call; the Luck policy does not read it.
            Mode = mode;
            _attacker = attacker;
            _defender = defender;
            AttackerPoolSize = Math.Max(0, attackerPoolSize);
            DefenderPoolSize = Math.Max(0, defenderPoolSize);
            AttackerLuckRemaining = Math.Max(0, attackerLuck);
            DefenderLuckRemaining = Math.Max(0, defenderLuck);
            _magnitudes = magnitudes;
            _rollTokens = rollTokens ?? ChallengeResolver.RollTokens;
            TacticsCritical = tacticsCritical;
        }

        // False when already rolled or closed (nothing happens).
        public bool Roll()
        {
            if (_rolled || Closed) return false;
            _rolled = true;
            try
            {
                _attackerTokens = (bool[])(_rollTokens(AttackerPoolSize) ?? Array.Empty<bool>()).Clone();
                _defenderTokens = (bool[])(_rollTokens(DefenderPoolSize) ?? Array.Empty<bool>()).Clone();
                LastSpendHit = false;
            }
            catch { Dispose(); throw; }
            return true;
        }

        // Every input that changed the session, in order, with its result: the accepted ones, and
        // the BeginDecisionTurn that finds the order complete — refused ("No decision turn"), yet it
        // closes the exchange (Accept needs that), so a replay must play it too.
        public event Action<ChallengeInput, ChallengeInputResult> InputExecuted;

        // The one way to change the session from outside: the popup, the headless paths and the
        // AI policy all hand their actions here. An input the session refuses changes nothing.
        public ChallengeInputResult Execute(ChallengeInput input)
        {
            ChallengeInputResult result;
            bool closesExchange = false;
            switch (input.Kind)
            {
                case ChallengeInputKind.Roll:
                    result = Roll() ? ChallengeInputResult.Ok() : ChallengeInputResult.Fail("Already rolled");
                    break;
                case ChallengeInputKind.PlayTactic:
                {
                    var card = FindTactic(input.DefenderSide, input.CardRuntimeId);
                    string reason = TacticRules.NotInHandReason;
                    result = card != null && TryPlayTactic(input.DefenderSide, card, out reason)
                        ? ChallengeInputResult.Ok() : ChallengeInputResult.Fail(reason);
                    break;
                }
                case ChallengeInputKind.BeginDecisionTurn:
                {
                    bool wasComplete = _duelComplete;
                    result = TryBeginDecisionTurn(out bool defenderTurn)
                        ? ChallengeInputResult.Turn(defenderTurn) : ChallengeInputResult.Fail("No decision turn");
                    closesExchange = !wasComplete && _duelComplete;
                    break;
                }
                case ChallengeInputKind.SpendLuck:
                    result = TrySpend(input.DefenderSide, out int index, out bool hit)
                        ? ChallengeInputResult.Spent(index, hit) : ChallengeInputResult.Fail("Cannot spend");
                    break;
                case ChallengeInputKind.EndDecisionTurn:
                    result = EndDecisionTurn() ? ChallengeInputResult.Ok() : ChallengeInputResult.Fail("No open decision turn");
                    break;
                case ChallengeInputKind.Accept:
                    result = TryAccept(out _) ? ChallengeInputResult.Ok() : ChallengeInputResult.Fail("Cannot accept");
                    break;
                default:
                    result = ChallengeInputResult.Fail("Unknown input");
                    break;
            }
            if (result.Accepted || closesExchange) InputExecuted?.Invoke(input, result);
            return result;
        }

        // The card of this side's tactic hand with that runtime id (null when it is not there).
        public CardData FindTactic(bool defenderSide, long runtimeId)
        {
            var hand = HandOf(defenderSide);
            if (hand == null) return null;
            foreach (var card in hand.Cards)
                if (card != null && card.RuntimeId == runtimeId) return card;
            return null;
        }

        // FNV-1a 64 over the whole challenge state: tokens, Luck, modifiers, tactic flags, the
        // lifecycle flags and the decision order. Equal digests after each input = the same challenge.
        public ulong Digest()
        {
            ulong h = Game.Core.Fnv1a64.Offset;
            void Add(int value) => h = Game.Core.Fnv1a64.Add(h, value);
            void AddTokens(bool[] tokens)
            {
                Add(tokens == null ? -1 : tokens.Length);
                if (tokens != null) foreach (bool t in tokens) Add(t ? 1 : 0);
            }
            AddTokens(_attackerTokens);
            AddTokens(_defenderTokens);
            Add(AttackerLuckRemaining);
            Add(DefenderLuckRemaining);
            Add(AttackerModifier);
            Add(DefenderModifier);
            Add((_attackerTacticUsed ? 1 : 0) | (_defenderTacticUsed ? 2 : 0) | (_rolled ? 4 : 0) | (_accepted ? 8 : 0)
                | (_cancelled ? 16 : 0) | (_duelComplete ? 32 : 0) | (_turnChangedResult ? 64 : 0)
                | (LastSpendHit ? 128 : 0));
            Add(_decisionSide.HasValue ? (_decisionSide.Value ? 2 : 1) : 0);
            Add(_decisionOrder.StateBits);
            return h;
        }

        // Headless presentation runs the same Luck/tactic state machine as the popup.
        // interceptor: the Bodyguard that takes this hit, as the popup passes to ChooseAiTactic.
        public void ResolveAiDecisions(UnitData interceptor = null)
        {
            while (Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn)) is var turn && turn.Accepted)
            {
                PlayAiTurn(turn.DefenderTurn, interceptor);
                Execute(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, turn.DefenderTurn));
            }
        }

        // The AI's Luck spends and tactic inside one open decision turn of that side (the turn is not ended here).
        public void PlayAiTurn(bool defenderTurn, UnitData interceptor = null)
        {
            while (ShouldAiSpend(defenderTurn)
                && Execute(new ChallengeInput(ChallengeInputKind.SpendLuck, defenderTurn)) is var spend && spend.Accepted)
                if (!AiLuckSpendPolicy.ContinuesAfterReroll(defenderTurn, spend.RerolledHit)) break;
            var tactic = ChooseAiTactic(defenderTurn, interceptor);
            if (tactic != null) Execute(new ChallengeInput(ChallengeInputKind.PlayTactic, defenderTurn, tactic.RuntimeId));
        }

        // The whole challenge without a popup (off-screen fights, explosions, aviation): roll,
        // the AI Luck/tactic decisions, accept. The popup runs the same steps with presentation.
        public BattleChallengeRollResult ResolveHeadless(UnitData interceptor = null)
        {
            Execute(new ChallengeInput(ChallengeInputKind.Roll));
            ResolveAiDecisions(interceptor);
            Execute(new ChallengeInput(ChallengeInputKind.Accept));
            return ToRollResult();
        }

        public bool HasAnyLuck => AttackerLuckRemaining > 0 || DefenderLuckRemaining > 0;
        public bool HasAnyDecision => !Closed && (HasAnyLuck || HasTactic(false) || HasTactic(true));
        public ChallengeResult CurrentResult => new ChallengeResult(
            _attackerTokens ?? Array.Empty<bool>(), _defenderTokens ?? Array.Empty<bool>(),
            AttackerModifier, DefenderModifier);

        private TacticHand HandOf(bool defenderSide) => (defenderSide ? _defender : _attacker)?.Owner?.Tactics;

        public string TacticUnavailableReason(bool defenderSide, CardData card)
        {
            if (Closed) return "This challenge is closed.";
            string reason = TacticRules.SideUnavailableReason(HandOf(defenderSide), card,
                _attackerTokens != null && _defenderTokens != null, defenderSide ? _defenderTacticUsed : _attackerTacticUsed);
            if (reason != null) return reason;
            var result = CurrentResult;
            return TacticRules.UnavailableReason(card.Definition,
                defenderSide ? result.AttackerSuccesses : result.DefenderSuccesses);
        }

        public bool CanPlayTactic(bool defenderSide, CardData card) => TacticUnavailableReason(defenderSide, card) == null;

        public bool HasTactic(bool defenderSide) => TacticRules.HasPlayable(HandOf(defenderSide), c => CanPlayTactic(defenderSide, c));

        public bool TryPlayTactic(bool defenderSide, CardData card)
            => TryPlayTactic(defenderSide, card, out _);

        public bool TryPlayTactic(bool defenderSide, CardData card, out string reason)
        {
            reason = _decisionSide != defenderSide ? "Wait for your challenge turn; the defender acts first."
                : TacticUnavailableReason(defenderSide, card);
            if (reason != null) return false;
            var result = CurrentResult;
            int a = AttackerModifier, d = DefenderModifier;
            TacticRules.Apply(card.Definition, defenderSide,
                defenderSide ? result.AttackerSuccesses : result.DefenderSuccesses, ref a, ref d);
            if (defenderSide) _defenderTacticUsed = true; else _attackerTacticUsed = true;
            AttackerModifier = a; DefenderModifier = d;
            _turnChangedResult = true;
            try { HandOf(defenderSide).Consume(card); }
            catch { Dispose(); throw; }
            return true;
        }

        // Scarce cards are considered only in an admitted critical encounter, after the Luck
        // policy finishes. Compare real ability-modified damage, not just tokens differences.
        public CardData ChooseAiTactic(bool defenderSide, UnitData interceptor = null)
        {
            if (!TacticsCritical) return null;
            if (!defenderSide && _attacker?.Owner == _defender?.Owner) return null;
            // A human's cards are spent only by that human. An automated human side (Fast Resolve,
            // headless strikes) keeps its inventory; the AI policy is for AI owners.
            if (Game.Players.PlayerControlRules.IsDecidedHere((defenderSide ? _defender : _attacker)?.Owner)) return null;
            var hand = HandOf(defenderSide);
            if (hand == null) return null;
            CardData best = null;
            int bestScore = 0;
            foreach (var card in hand.Cards)
            {
                if (!CanPlayTactic(defenderSide, card)) continue;
                int a = AttackerModifier, d = DefenderModifier;
                var before = CurrentResult;
                TacticRules.Apply(card.Definition, defenderSide,
                    defenderSide ? before.AttackerSuccesses : before.DefenderSuccesses, ref a, ref d);
                int score = Mode == BattleChallengeMode.CaptureKill
                    ? ScoreCaptureKillTactic(defenderSide, a, d)
                    : ScoreGroundTactic(defenderSide, a, d, interceptor);
                if (score > bestScore) { best = card; bestScore = score; }
            }
            return best;
        }

        // The target hero wants out (Escaped); the hunter wants a Capture, and a Kill over an Escape.
        private int ScoreCaptureKillTactic(bool defenderSide, int a, int d)
        {
            var oldOutcome = ResolveCaptureKillOutcome();
            var next = BattleRules.ResolveCaptureKill(_attackerTokens, _defenderTokens, a, d);
            if (next == oldOutcome) return 0;
            if (defenderSide) return next == CaptureKillOutcome.Escaped ? 100 : 0;
            return next == CaptureKillOutcome.Captured ? 100
                : oldOutcome == CaptureKillOutcome.Escaped ? 60 : 0;
        }

        private int ScoreGroundTactic(bool defenderSide, int a, int d, UnitData interceptor)
        {
            int oldDamage = ProjectDamage(AttackerModifier, DefenderModifier, interceptor, out var oldVictim);
            int nextDamage = ProjectDamage(a, d, interceptor, out var nextVictim);
            int oldHp = oldVictim?.HitPointsCurrent ?? int.MaxValue;
            int nextHp = nextVictim?.HitPointsCurrent ?? int.MaxValue;
            if (defenderSide)
                return oldDamage >= oldHp && nextDamage < nextHp ? 100
                    : oldDamage > 0 && nextDamage == 0 ? 20 : 0;
            return nextDamage >= nextHp && oldDamage < oldHp ? 100
                : oldDamage == 0 && nextDamage > 0 && _attacker.HasAbility(UnitAbilities.ShockAttack) ? 20 : 0;
        }

        private int ProjectDamage(int a, int d, UnitData interceptor, out UnitData victim)
        {
            var outcome = BattleRules.ResolveGroundAttack(_attackerTokens, _defenderTokens,
                _attacker, _defender, _magnitudes, a, d);
            victim = outcome.Damage > 0 && interceptor != null ? interceptor : _defender;
            return victim == interceptor && interceptor != null
                ? ChallengeResult.ApplyAbilityModifiers(outcome.RawDamage, _attacker, interceptor, _magnitudes)
                : outcome.Damage;
        }

        public bool HasMiss(bool defenderSide) => ChallengeResolver.HasMiss(defenderSide ? _defenderTokens : _attackerTokens);

        public bool CanSpend(bool defenderSide)
            => !Closed && (defenderSide ? DefenderLuckRemaining : AttackerLuckRemaining) > 0
                && HasMiss(defenderSide);

        public bool ShouldAiSpend(bool defenderSide)
        {
            int luck = defenderSide ? DefenderLuckRemaining : AttackerLuckRemaining;
            if (luck <= 0 || !HasMiss(defenderSide))
                return false;

            return AiLuckSpendPolicy.ShouldSpendLuck(
                _attackerTokens, _defenderTokens, luck, defenderSide,
                _attacker, _defender, _magnitudes,
                Mode == BattleChallengeMode.CaptureKill, AttackerModifier, DefenderModifier);
        }

        public bool TrySpend(bool defenderSide, out int rerolledIndex, out bool rerolledHit)
        {
            rerolledIndex = -1;
            rerolledHit = false;
            if (_decisionSide != defenderSide || !CanSpend(defenderSide))
                return false;

            // Rerolls the first missed token; an empty roll from the source counts as a miss.
            bool[] tokens = defenderSide ? _defenderTokens : _attackerTokens;
            int i = ChallengeResolver.FirstMiss(tokens);
            if (i < 0)
                return false;
            bool[] reroll;
            try { reroll = _rollTokens(1); } catch { Dispose(); throw; }
            bool hit = reroll != null && reroll.Length > 0 && reroll[0];
            tokens[i] = hit;
            rerolledIndex = i;
            rerolledHit = hit;
            LastSpendHit = hit;
            _turnChangedResult = true;
            if (defenderSide)
                DefenderLuckRemaining--;
            else
                AttackerLuckRemaining--;
            return true;
        }

        // Opens the next side's decision turn (defender first). While a turn is open, a repeated
        // call returns that same side; false once the challenge is closed or both sides are done.
        public bool TryBeginDecisionTurn(out bool defenderTurn)
        {
            defenderTurn = false;
            if (!_rolled || Closed || _duelComplete) return false;
            if (_decisionSide.HasValue) { defenderTurn = _decisionSide.Value; return true; }
            bool hasTurn = _decisionOrder.TryNext(out defenderTurn);
            _decisionSide = hasTurn ? defenderTurn : (bool?)null;
            _turnChangedResult = false;
            if (!hasTurn) _duelComplete = true;
            return hasTurn;
        }

        // Closes the open turn. A turn that changed the result re-opens the other side.
        // False when no turn is open (nothing happens).
        public bool EndDecisionTurn()
        {
            if (Closed || !_decisionSide.HasValue) return false;
            _decisionSide = null;
            _decisionOrder.Report(_turnChangedResult);
            return true;
        }

        public bool TryAccept(out BattleChallengeRollResult result)
        {
            result = default;
            if (!_rolled || Closed || _decisionSide.HasValue || (!_duelComplete && HasAnyDecision)) return false;
            _accepted = true;
            result = ToRollResult();
            return true;
        }

        public void Dispose()
        {
            if (!_accepted) _cancelled = true;
            _decisionSide = null;
        }

        public BattleRules.GroundAttackOutcome ResolveGroundOutcome() =>
            BattleRules.ResolveGroundAttack(
                _attackerTokens ?? Array.Empty<bool>(),
                _defenderTokens ?? Array.Empty<bool>(),
                _attacker, _defender, _magnitudes, AttackerModifier, DefenderModifier);

        public CaptureKillOutcome ResolveCaptureKillOutcome() =>
            BattleRules.ResolveCaptureKill(
                _attackerTokens ?? Array.Empty<bool>(),
                _defenderTokens ?? Array.Empty<bool>(), AttackerModifier, DefenderModifier);

        public int RawDamage =>
            new ChallengeResult(
                _attackerTokens ?? Array.Empty<bool>(),
                _defenderTokens ?? Array.Empty<bool>(), AttackerModifier, DefenderModifier).Damage;

        public BattleChallengeRollResult ToRollResult() =>
            new BattleChallengeRollResult(
                (bool[])(_attackerTokens ?? Array.Empty<bool>()).Clone(),
                (bool[])(_defenderTokens ?? Array.Empty<bool>()).Clone(),
                AttackerLuckRemaining, DefenderLuckRemaining, AttackerModifier, DefenderModifier);
    }
}
