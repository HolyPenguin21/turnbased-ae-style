namespace Game.Combat
{
    // THE turn order of a challenge's decisions (one owner for the live session,
    // BattleChallengeSession, and the simulation, BattleSimulationKernel.ResolveLuckDuel): the
    // defender decides first, the sides alternate, a side that is done is skipped, and a side
    // whose turn changed the result (a Luck reroll or a tactical card) re-opens the other one.
    // The exchange ends when both sides are done. A plain mutable struct on purpose — the
    // simulation plays it inside a Monte-Carlo loop and must not allocate:
    //     var order = new ChallengeDecisionOrder();
    //     while (order.TryNext(out bool defenderTurn)) { ...one side's turn...; order.Report(changed); }
    public struct ChallengeDecisionOrder
    {
        private bool _defenderDone;
        private bool _attackerDone;
        private bool _attackerTurn;   // default false: the defender opens the duel

        // The three flags for BattleChallengeSession.Digest; read-only.
        internal int StateBits => (_defenderDone ? 1 : 0) | (_attackerDone ? 2 : 0) | (_attackerTurn ? 4 : 0);

        // The side that decides next; false once both are done.
        public bool TryNext(out bool isDefenderTurn)
        {
            while (!_defenderDone || !_attackerDone)
            {
                if (_attackerTurn ? _attackerDone : _defenderDone)
                {
                    _attackerTurn = !_attackerTurn;
                    continue;
                }
                isDefenderTurn = !_attackerTurn;
                return true;
            }
            isDefenderTurn = false;
            return false;
        }

        // The side TryNext named has finished its turn; `changed` — its turn changed the result.
        public void Report(bool changed)
        {
            if (_attackerTurn) _attackerDone = true; else _defenderDone = true;
            if (changed)
            {
                if (_attackerTurn) _defenderDone = false; else _attackerDone = false;
            }
            _attackerTurn = !_attackerTurn;
        }
    }
}
