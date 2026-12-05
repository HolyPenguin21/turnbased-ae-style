using System;
using System.Collections;
using System.Collections.Generic;
using Game.Map;
using Game.Units;

namespace Game.Combat
{
    // What a battle shows while BattleFlowDriver runs it (the battle screen). Without one the driver
    // plays every challenge headless and waits for nothing.
    public interface IBattleFlowPresenter
    {
        // The round-start calls of the sides are about to be asked (then StartRound).
        IEnumerator BeforeRound();
        // Plays the challenge `opening` opened (Attack, ExplosionResolve, CaptureKill — the session is
        // in opened.Payload) until it is accepted; its steps go through BattleChallengeSession.Execute.
        IEnumerator PlayChallenge(BattleInput opening, BattleInputResult opened);
        // Shows what an accepted input did; the battle goes on when the routine ends (null: nothing to wait for).
        IEnumerator Present(BattleInput input, BattleInputResult result);
    }

    // The order of a ground battle, moved out of the battle screen without change: summons, both sides'
    // deployment, then rounds — each side's round-start call (retreat or fight), StartRound, the acting
    // unit's action, its attack (challenge, hit, counterattack) or blast, AdvanceTurn — until the
    // battle ends (capture/kill of the losing heroes, CompleteBattle) or the retreat completes.
    // System steps are inputs the driver executes itself; side decisions come from the side's
    // IBattleInputSource. Deployment and round-start calls of both sides are asked together (each
    // source stepped in turn, attacker first; a source waits there by yielding null or a nested
    // routine), the acting unit's source alone. Nested steps run in the same frame: the routine hands
    // the host only real waits (a source's or presenter's null / YieldInstruction).
    public sealed class BattleFlowDriver
    {
        private readonly BattleEngine _engine;
        private readonly Func<ArmyData, IBattleInputSource> _sourceOf;
        private bool _finished;

        public IBattleFlowPresenter Presenter { get; set; }

        public BattleFlowDriver(BattleEngine engine, Func<ArmyData, IBattleInputSource> sourceOf)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _sourceOf = sourceOf ?? (_ => null);
        }

        public IEnumerator Run(Func<bool> cancelled) => Flatten(RunCore(cancelled ?? (() => false)));

        // The capture/kill challenges of the losing heroes still queued (the battle's end or a
        // hero-only hunt), one at a time.
        public IEnumerator RunCaptureKills(Func<bool> cancelled) => Flatten(CaptureKills(cancelled ?? (() => false)));

        private IEnumerator RunCore(Func<bool> cancelled)
        {
            BattleState state = _engine.State;
            foreach (bool defenderSide in new[] { false, true })
                yield return Step(new BattleInput(BattleInputKind.SpawnSummons) { DefenderSide = defenderSide }, null);
            yield return AskSides(deployment: true, cancelled);
            _finished = false;
            while (!_finished && !cancelled())
            {
                switch (_engine.Phase)
                {
                    case BattleCommandPhase.Deployment:
                    case BattleCommandPhase.RoundReady:
                    {
                        if (Presenter != null) yield return Presenter.BeforeRound();
                        if (cancelled()) yield break;
                        yield return AskSides(deployment: false, cancelled);
                        if (cancelled()) yield break;
                        var started = new Box();
                        yield return Step(new BattleInput(BattleInputKind.StartRound), started);
                        if (!started.Result.Accepted) yield break;
                        break;
                    }
                    case BattleCommandPhase.Acting:
                    {
                        UnitData actor = _engine.CurrentActor;
                        ArmyData side = state.OwningArmy(actor);
                        IBattleInputSource source = side != null ? _sourceOf(side) : null;
                        if (source == null) yield break;
                        BattleInput input = null;
                        yield return source.NextInput(side, i => input = i, cancelled);
                        if (cancelled()) yield break;
                        if (input == null) { yield return null; break; }
                        var acted = new Box();
                        yield return Step(input, acted);
                        if (!acted.Result.Accepted) { yield return null; break; }
                        if (input.Kind == BattleInputKind.Attack)
                            yield return AttackFlow(input, (BattleAttackRequest)acted.Result.Payload, cancelled);
                        break;
                    }
                    case BattleCommandPhase.AwaitingAdvance:
                    {
                        var advanced = new Box();
                        yield return Step(new BattleInput(BattleInputKind.AdvanceTurn), advanced);
                        if (!advanced.Result.Accepted) yield break;
                        break;
                    }
                    case BattleCommandPhase.RetreatReady:
                        yield return Step(new BattleInput(BattleInputKind.CompleteRetreat)
                            { DefenderSide = state.RetreatingArmy == state.Defender }, null);
                        yield break;
                    default:
                        // An action left half-done (a refused hit) or a finished battle: nothing to drive.
                        yield break;
                }
            }
        }

        private IEnumerator CaptureKills(Func<bool> cancelled)
        {
            while (!cancelled() && _engine.CaptureSequence != null && _engine.CaptureSequence.HasPending)
            {
                var input = new BattleInput(BattleInputKind.CaptureKill) { Index = _engine.CaptureKillStep };
                var opened = new Box();
                yield return Step(input, opened);
                if (!opened.Result.Accepted) yield break;
                yield return PlayChallenge(input, opened.Result);
                if (cancelled()) yield break;
                var applied = new Box();
                yield return Step(new BattleInput(BattleInputKind.ApplyCaptureKill), applied);
                if (!applied.Result.Accepted) yield break;
            }
        }

        // An admitted attack to its end: challenge, hit, a Counterattack answer (itself an attack), or
        // a blast; then the battle end if it came.
        private IEnumerator AttackFlow(BattleInput input, BattleAttackRequest request, Func<bool> cancelled)
        {
            BattlePostActionResolution post;
            while (true)
            {
                if (request.IsExplosionAttack)
                {
                    var blast = new Box();
                    yield return ExplosionFlow(request.Attacker, blast, cancelled);
                    if (!blast.Result.Accepted) yield break;
                    post = (BattlePostActionResolution)blast.Result.Payload;
                    break;
                }
                yield return PlayChallenge(input, BattleInputResult.Ok(request));
                if (cancelled()) yield break;
                var hit = new Box();
                yield return Step(new BattleInput(BattleInputKind.ApplyAttack), hit);
                if (!hit.Result.Accepted || cancelled()) yield break;
                var application = (BattleAttackApplication)hit.Result.Payload;
                post = application.PostAction;
                if (post.Ended || application.Counterattacker == null) break;
                input = new BattleInput(BattleInputKind.Attack)
                {
                    ActorUnitId = application.Counterattacker.RuntimeId, TargetUnitId = request.Attacker.RuntimeId, Flag = true,
                };
                var counter = new Box();
                yield return Step(input, counter);
                if (!counter.Result.Accepted) yield break;
                request = (BattleAttackRequest)counter.Result.Payload;
            }
            if (!post.Ended || cancelled()) yield break;
            _finished = true;
            yield return CaptureKills(cancelled);
            if (cancelled()) yield break;
            yield return Step(new BattleInput(BattleInputKind.CompleteBattle), null);
        }

        // One launched blast: each living selected target's challenge and hit, then the completion.
        private IEnumerator ExplosionFlow(UnitData launcher, Box completed, Func<bool> cancelled)
        {
            var begun = new Box();
            yield return Step(new BattleInput(BattleInputKind.ExplosionBegin) { ActorUnitId = launcher.RuntimeId }, begun);
            if (!begun.Result.Accepted) yield break;
            var explosion = (ExplosionAttack)begun.Result.Payload;
            for (int i = 0; i < explosion.Targets.Count; i++)
            {
                if (cancelled()) yield break;
                if (!explosion.Targets[i].IsAlive) continue;
                var input = new BattleInput(BattleInputKind.ExplosionResolve) { Index = i };
                var opened = new Box();
                yield return Step(input, opened);
                if (!opened.Result.Accepted) continue;
                yield return PlayChallenge(input, opened.Result);
                if (cancelled()) yield break;
                yield return Step(new BattleInput(BattleInputKind.ApplyAttack), null);
            }
            if (cancelled()) yield break;
            yield return Step(new BattleInput(BattleInputKind.ExplosionComplete), completed);
        }

        // Deployment (each side until it is deployed) or the round-start calls (each side once).
        private IEnumerator AskSides(bool deployment, Func<bool> cancelled)
        {
            BattleState state = _engine.State;
            var tasks = new List<SideTask>();
            foreach (ArmyData side in new[] { state.Attacker, state.Defender })
            {
                IBattleInputSource source = side != null ? _sourceOf(side) : null;
                if (source != null) tasks.Add(new SideTask { Side = side, Source = source });
            }
            while (true)
            {
                if (cancelled()) yield break;
                bool progressed = false, pending = false;
                foreach (SideTask task in tasks)
                {
                    if (task.Done) continue;
                    if (task.Routine.Count == 0)
                    {
                        if (deployment ? _engine.IsDeployed(task.Side) || _engine.Phase != BattleCommandPhase.Deployment : task.Asked)
                        {
                            task.Done = progressed = true;
                            continue;
                        }
                        task.Asked = true;
                        task.Routine.Push(task.Source.NextInput(task.Side, i => task.Got = i, cancelled));
                    }
                    StepOnce(task.Routine);
                    if (task.Got != null)
                    {
                        BattleInput input = task.Got;
                        task.Got = null;
                        progressed = true;
                        yield return Step(input, null);
                        if (cancelled()) yield break;
                    }
                    if (!task.Done) pending = true;
                }
                if (!pending) yield break;
                if (!progressed) yield return null;
            }
        }

        private sealed class SideTask
        {
            public ArmyData Side;
            public IBattleInputSource Source;
            public readonly Stack<IEnumerator> Routine = new Stack<IEnumerator>();
            public BattleInput Got;
            public bool Asked, Done;
        }

        // Nested routines run inline; only a real wait (null or a YieldInstruction) reaches the host.
        private static IEnumerator Flatten(IEnumerator root)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                if (top.Current is IEnumerator nested) stack.Push(nested);
                else yield return top.Current;
            }
        }

        // Runs the routine to its next frame wait (nested routines included); false once it has ended.
        private static bool StepOnce(Stack<IEnumerator> routine)
        {
            while (routine.Count > 0)
            {
                IEnumerator top = routine.Peek();
                if (!top.MoveNext()) { routine.Pop(); continue; }
                if (top.Current is IEnumerator nested) { routine.Push(nested); continue; }
                return true;
            }
            return false;
        }

        private IEnumerator PlayChallenge(BattleInput opening, BattleInputResult opened)
        {
            if (Presenter != null) { yield return Presenter.PlayChallenge(opening, opened); yield break; }
            switch (opened.Payload)
            {
                case BattleAttackRequest request: request.Session?.ResolveHeadless(request.Interceptor); break;
                case BattleExplosionChallenge blast: blast.Session.ResolveHeadless(); break;
                case BattleCaptureKillChallenge capture: capture.Session.ResolveHeadless(); break;
            }
        }

        // Executes one input and, when the engine took it, lets the presenter show it.
        private IEnumerator Step(BattleInput input, Box result)
        {
            BattleInputResult executed = _engine.Execute(input);
            if (result != null) result.Result = executed;
            IEnumerator shown = executed.Accepted ? Presenter?.Present(input, executed) : null;
            if (shown != null) yield return shown;
        }

        private sealed class Box { public BattleInputResult Result; }
    }
}
