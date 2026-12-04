using System.Collections.Generic;
using UnityEngine;
using Game.Cards;
using Game.Units;

namespace Game.Combat
{
    // AI decision whether to spend Luck during a challenge turn. One policy for the live
    // session (BattleChallengeSession.ShouldAiSpend) and the simulation (BattleSimulationKernel).
    //
    // ---- Priority-cap model (per the user's own spec) ----
    // The defender keeps trying any damaging result while Luck and misses remain.
    // The attacker wants damage > 0; ability combos only change how many CURRENT
    // missed tokens it's willing to spend Luck rerolling toward it — `cap` = 2 when the attacker
    // carries ShockAttack, Splash, Scorcher, or a type-matched Hyperkinetic-vs-Armored/
    // Pyrokinetic-vs-Bio/Ionic-vs-Mechanical combo (see AttackerCap), else 1 (base — don't blow
    // the whole Luck pool on one attack).
    // `minRerolls` = fewest of the side's own current misses that need to flip to a hit for the
    // goal to be reached, found by literally trying k = 1, 2, ... against the SAME
    // ChallengeResult.ApplyAbilityModifiers the real roll resolves through (so this can never
    // disagree with what rerolling actually produces) — not just "how many misses exist". If no k
    // within the misses actually on the table gets there, the goal is physically unreachable and
    // spending is never worth it, regardless of cap.
    //
    // Attackers stop after a failed reroll; defenders re-evaluate and keep trying. Live and
    // simulated turn loops apply that rule after each spend.
    public static class AiLuckSpendPolicy
    {
        // isDefender: true when evaluating the DEFENDER's own spend, false for the ATTACKER's.
        // isCaptureKill: the target hero's own Luck spend during a Capture Kill Challenge (see
        // BattleAttackPopupUI.ResolveCaptureKill) — a TIED roll resolves as Killed there, not the
        // safe non-event a 0-damage tie is in Ground Combat, so the defending hero must keep
        // rerolling on a tie too. That challenge deals no HP damage, so none of the ability-cap
        // logic below applies to it.
        // Retreat and the defender's HP are not inputs: the decision depends only on the current
        // result and the rerolls available.
        public static bool ShouldSpendLuck(bool[] attackerTokens, bool[] defenderTokens, int luckAvailable, bool isDefender,
            UnitData attacker, UnitData defender, AbilityMagnitudes magnitudes, bool isCaptureKill = false,
            int attackerModifier = 0, int defenderModifier = 0) =>
            ShouldSpendLuck(attackerTokens, defenderTokens, luckAvailable, isDefender,
                attacker?.Abilities, defender?.TypeTags, defender?.Abilities, magnitudes,
                isCaptureKill, attackerModifier, defenderModifier);

        // The spend chain inside one decision turn: after a reroll the attacker stops on a miss,
        // the defender keeps going while ShouldSpendLuck allows. One rule for the live session,
        // the popup's animated AI turn and the simulation.
        public static bool ContinuesAfterReroll(bool isDefender, bool rerollHit) => isDefender || rerollHit;

        // The same decision on the ability/type facts alone — what the simulated battles carry
        // (no live UnitData). One spending policy for the real challenge and for the estimate.
        public static bool ShouldSpendLuck(bool[] attackerTokens, bool[] defenderTokens, int luckAvailable, bool isDefender,
            IEnumerable<string> attackerAbilities, IReadOnlyCollection<UnitTypeTag> defenderTypeTags,
            IEnumerable<string> defenderAbilities, AbilityMagnitudes magnitudes, bool isCaptureKill = false,
            int attackerModifier = 0, int defenderModifier = 0)
        {
            var m = new Matchup(attackerAbilities, defenderTypeTags, defenderAbilities, magnitudes);
            if (luckAvailable <= 0)
                return false;
            bool[] ownTokens = isDefender ? defenderTokens : attackerTokens;
            if (ownTokens == null || !ChallengeResolver.HasMiss(ownTokens))
                return false;

            // ChallengeResult's arithmetic on locals: this runs on every Luck decision of every
            // simulated exchange, so it allocates nothing.
            int attackerSuccesses = System.Math.Max(0, ChallengeResolver.CountHits(attackerTokens) + attackerModifier);
            int defenderSuccesses = System.Math.Max(0, ChallengeResolver.CountHits(defenderTokens) + defenderModifier);
            int rawDamage = System.Math.Max(0, attackerSuccesses - defenderSuccesses);

            if (isCaptureKill)
                return isDefender
                    ? attackerSuccesses >= defenderSuccesses
                    : rawDamage <= 0;

            int damage = m.Damage(rawDamage);

            return isDefender
                ? damage > 0
                : ShouldAttackerSpend(attackerTokens, attackerSuccesses, defenderSuccesses, m, damage);
        }

        // The attacker's abilities and the defender's type/abilities of one exchange — all the
        // policy below ever needs to read about the two units.
        private readonly struct Matchup
        {
            private readonly IEnumerable<string> _attackerAbilities;
            private readonly IReadOnlyCollection<UnitTypeTag> _defenderTypeTags;
            private readonly IEnumerable<string> _defenderAbilities;
            private readonly AbilityMagnitudes _magnitudes;

            public Matchup(IEnumerable<string> attackerAbilities,
                IReadOnlyCollection<UnitTypeTag> defenderTypeTags, IEnumerable<string> defenderAbilities,
                AbilityMagnitudes magnitudes)
            {
                // Membership reads only, no HashSet copy: this runs inside the Monte Carlo.
                _attackerAbilities = attackerAbilities ?? System.Array.Empty<string>();
                _defenderTypeTags = defenderTypeTags ?? System.Array.Empty<UnitTypeTag>();
                _defenderAbilities = defenderAbilities ?? System.Array.Empty<string>();
                _magnitudes = magnitudes;
            }

            public bool AttackerHas(string ability)
            {
                if (_attackerAbilities is IReadOnlyList<string> list)
                {
                    for (int i = 0; i < list.Count; i++)
                        if (list[i] == ability)
                            return true;
                    return false;
                }
                foreach (string a in _attackerAbilities)
                    if (a == ability)
                        return true;
                return false;
            }
            public bool DefenderIs(UnitTypeTag tag) => System.Linq.Enumerable.Contains(_defenderTypeTags, tag);
            public int Damage(int rawDamage) => ChallengeResult.ApplyAbilityModifiers(rawDamage,
                _attackerAbilities, _defenderTypeTags, _defenderAbilities, _magnitudes);
        }

        private static bool ShouldAttackerSpend(bool[] attackerTokens, int attackerSuccesses,
            int defenderSuccesses, Matchup m, int currentDamage)
        {
            if (currentDamage > 0)
                return false; // already lands, nothing to fix

            int ownMisses = ChallengeResolver.CountMisses(attackerTokens);
            if (!TryMinRerollsForAttackerDamage(attackerSuccesses, defenderSuccesses, m, ownMisses,
                    out int minRerolls))
                return false; // physically unreachable within the misses actually on the table
            return minRerolls <= AttackerCap(m);
        }

        // cap = 2 whenever the ATTACKER carries a combo that makes an eventual landed hit worth
        // more than a plain one — ShockAttack (knocks the target out of the rest of this round on
        // a hit) or a type-matched Hyperkinetic/Pyrokinetic bonus (the hit itself deals more once
        // it lands). Defensive spending does not use this cap.
        private static int AttackerCap(Matchup m)
        {
            bool boosted = m.AttackerHas(UnitAbilities.ShockAttack)
                || m.AttackerHas(UnitAbilities.Splash)   // a landed hit also spreads to neighbours
                || m.AttackerHas(UnitAbilities.Scorcher)
                || (m.AttackerHas(UnitAbilities.Hyperkinetic) && m.DefenderIs(UnitTypeTag.Armored))
                || (m.AttackerHas(UnitAbilities.Pyrokinetic) && m.DefenderIs(UnitTypeTag.Bio))
                || (m.AttackerHas(UnitAbilities.Ionic) && m.DefenderIs(UnitTypeTag.Mechanical));
            return boosted ? 2 : 1;
        }

        private static bool TryMinRerollsForAttackerDamage(int attackerSuccesses, int defenderSuccesses,
            Matchup m, int ownMisses, out int minRerolls)
        {
            for (int k = 1; k <= ownMisses; k++)
            {
                int rawDamage = Mathf.Max(0, (attackerSuccesses + k) - defenderSuccesses);
                int damage = m.Damage(rawDamage);
                if (damage > 0)
                {
                    minRerolls = k;
                    return true;
                }
            }
            minRerolls = 0;
            return false;
        }
    }
}
