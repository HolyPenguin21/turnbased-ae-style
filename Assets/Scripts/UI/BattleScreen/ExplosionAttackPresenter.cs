using System;
using System.Collections;
using Game.Combat;

namespace Game.UI
{
    // One blast target's challenge in the attack popup, played in sequence by BattleFlowDriver
    // (ExplosionResolve opens it, ApplyAttack applies it). No nested attacks, extra battle screen,
    // alternate tokens roller or per-victim equipment consumption.
    public static class ExplosionAttackPresenter
    {
        // popup null: the challenge resolves headless (an off-screen fight).
        public static IEnumerator PlayTarget(BattleExplosionChallenge blast, BattleAttackPopupUI popup,
            bool fastResolve, Func<bool> cancelled)
        {
            if (popup == null)
            {
                blast.Session.ResolveHeadless();
                yield break;
            }
            bool resolved = false;
            popup.Begin(blast.Attack.Actor, blast.AttackerHero, blast.Defender, blast.DefenderHero, null, null,
                _ => resolved = true,
                attackerPoolSize: ExplosionAttack.AttackTokens, defenderPoolSize: blast.DefensePool,
                automateHumanSides: fastResolve, tacticsCritical: blast.Session.TacticsCritical,
                challengeTitle: $"EXPLOSION ({blast.Index + 1}/{blast.Count})", session: blast.Session);
            while (!resolved && !(cancelled?.Invoke() ?? false)) yield return null;
        }
    }
}
