# S16 — Единая модель ввода наземного боя (без сети)

| Поле | Значение |
|---|---|
| Цель | всё, что меняет `BattleEngine`/`BattleState` извне движка, — объект `BattleInput`, исполняемый одним методом `BattleEngine.Execute`; системные шаги (раунд, очередь хода) — тоже вводы; повтор потока по `BattleSeed` воспроизводит бой |
| Зависит от | S15a |
| Масштаб | изменение архитектуры боя (рефактор, поведение то же) |
| Объём | ~3 новых файла, ~8 изменённых, ~1200 строк + тесты; самый крупный рефактор плана |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Combat/BattleEngine.cs`, `BattleEngine.Commands.cs` | публичные методы (перечень ниже), `_random = random ?? new System.Random(state.BattleSeed)` |
| `UI/BattleScreen/BattleScreenUI.cs:460–490` | сборка `BattleState` (seed = f(hex, id армий)), `new BattleEngine(state, magnitudes, new System.Random(battleSeed), map)` |
| `UI/BattleScreen/BattleScreenUI.cs:726` | `unchecked(_battleSeed * 31 + _round)` — назначение выяснить в шаге 1 (вероятно, отдельный `Random` для AI/презентации) |
| `UI/BattleScreen/BattleScreenUI.Combat.cs:393–402` | охота: отдельный `BattleEngine` с `new System.Random(_battleState.BattleSeed)` |
| `UI/BattleScreen/BattleScreenUI.Grid.cs`, `.Retreat.cs`, `ExplosionAttackPresenter.cs`, `BattleAttackPopupUI*.cs` | вызовы движка |
| `Combat/BattleAi.cs` | `ChooseAiAction`, `ArrangeAiArmy*`, `AssessAiRetreat` |
| `Editor/Tests/Combat/BattleCommandOwnershipTests.cs:15–26` | образец сборки движка в тесте |

**Перечень вызовов, меняющих бой извне движка (2026-11-30, проверено поиском):**
| Вызов | Где | Станет вводом |
|---|---|---|
| `StartRound` | BattleScreenUI.cs | `StartRound` (системный) |
| `AdvanceTurn` | BattleScreenUI.cs | `AdvanceTurn` (системный) |
| `TrySwapDeployment` | BattleScreenUI.Grid.cs | `SwapDeployment(unitA, unitB)` |
| `TryMoveUnit` | BattleScreenUI.Grid.cs | `MoveUnit(unit, row, col)` |
| `ArrangeAiArmyRoutine` | BattleScreenUI.cs | `ArrangeAi(side)` (результат расстановки — список `Arrangement`, чтобы повтор не зависел от AI) |
| `TryPass` | BattleScreenUI.cs | `Pass(actor)` |
| `TryBeginAttack` → `PrepareGroundAttack(request, roll)` → `ApplyAttackPlan` | BattleScreenUI.Combat.cs | `Attack(actor, target, counter)` + `Challenge(ChallengeInput)`… + `ApplyAttack` |
| `CreateExplosionAttack` → `ExplosionAttack.Resolve(target, …)` → `Complete` | Combat.cs, ExplosionAttackPresenter.cs | `ExplosionBegin(actor)`, `ExplosionResolve(targetIndex)` + `Challenge`…, `ExplosionComplete` |
| `SpawnBattleSummons` | BattleScreenUI.Combat.cs | `SpawnSummons` (системный) |
| `EvaluatePostAction` | BattleScreenUI.Combat.cs | вызывается внутри `Execute` после действий (не отдельный ввод) |
| `CommitRetreat`, `CompleteRetreat`, `PerformRetreat` | BattleScreenUI.cs, .Retreat.cs | `Retreat(side)`, `CompleteRetreat` |
| `CompleteBattle` | BattleScreenUI.Combat.cs | `CompleteBattle` (системный) |
| capture/kill: `CreateCaptureKillSequence`, `ResolveCurrent` | Combat.cs, BattleEncounterCoordinator | `CaptureKill(stepIndex)` + `Challenge`… + `ApplyCaptureKill` (ответ владельца 2026-12-05: исход решает испытание, выбора «kill» в коде нет) |
| `StripSummonedUnits` | BattleScreenUI.cs | внутри `CompleteBattle` |
Запросы (`CanMoveUnit`, `CanGroundAttack`, `GetDefenseBreakdown`, `PreviewGroundHitEffects`, `FindInterceptingBodyguard`,
`ChooseAiAction`, `AssessAiRetreat`, `Rules`, `Magnitudes`) остаются прямыми вызовами.

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Combat/BattleInput.cs` | ввод, результат, сериализация |
| `Assets/Scripts/Combat/IBattleInputSource.cs` | источник ввода стороны |
| `Assets/Scripts/Combat/BattleFlowDriver.cs` | ход боя: какие системные вводы и когда (перенос из `BattleScreenUI`) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Combat/BattleEngine.cs`, `BattleEngine.Commands.cs` | `Execute`, `InputExecuted`, `Digest` |
| `Combat/BattleAi.cs` | возвращает `BattleInput` (вместо прямых вызовов движка, если такие есть) |
| `UI/BattleScreen/BattleScreenUI*.cs`, `ExplosionAttackPresenter.cs`, `BattleAttackPopupUI*.cs` | все изменения боя — через `Execute`; порядок системных шагов — через `BattleFlowDriver` |
| `Combat/BattleState.cs` | `FindUnit(id)`, признак критического боя для тактик (ответ владельца 2026-12-05) |
| `Combat/ExplosionAttack.cs` | сессия испытания цели — у движка, правила не меняются (ответ владельца 2026-12-05) |
| `UI/BattleScreen/BattleAttackPopupUI.cs` | `CreateCaptureKillSession` → в Combat (сессию открывает движок) (ответ владельца 2026-12-05) |
### Запрещено трогать
Правила боя, баланс, анимации, раскладку UI, сеть (S17b), финализацию в мир (S17a).

## 3. Контракты (C#)
```csharp
namespace Game.Combat
{
    public enum BattleInputKind : byte
    {
        StartRound, AdvanceTurn, SpawnSummons, ArrangeAi, SwapDeployment, MoveUnit, ConfirmArrangement,
        Pass, Attack, ApplyAttack, ExplosionBegin, ExplosionResolve, ExplosionComplete,
        Challenge, Retreat, CompleteRetreat, CaptureKill, ApplyCaptureKill, CompleteBattle,
    }
    public sealed class BattleInput
    {
        public BattleInputKind Kind; public bool DefenderSide;
        public int ActorUnitId, TargetUnitId, OtherUnitId, Row, Col, Index; public bool Flag;
        public ChallengeInput Challenge;
        public (int unitId, int row, int col)[] Arrangement;
        public byte[] Serialize(); public static BattleInput Deserialize(byte[] b);
    }
    public readonly struct BattleInputResult      // Payload: BattleAttackApplication, BattlePostActionResolution и т.п. для анимации
    {
        public readonly bool Accepted; public readonly string Reason; public readonly object Payload;
        public static BattleInputResult Ok(object payload = null);
        public static BattleInputResult Fail(string reason);
    }
    public interface IBattleInputSource
    {
        bool Owns(ArmyData side);
        System.Collections.IEnumerator NextInput(ArmyData side, System.Action<BattleInput> got, System.Func<bool> cancelled);
    }
    public sealed partial class BattleEngine
    {
        public BattleInputResult Execute(BattleInput input);   // единственная точка изменения боя извне
        public event System.Action<BattleInput, BattleInputResult> InputExecuted;
        public ulong Digest();   // FNV-1a через общий Game.Core.Fnv1a64 (S15a): Phase, CurrentActor id, раунд, по каждому юниту (id, HP, row, col, жив, в плену, статусы), RetreatingArmy
    }
    public sealed class BattleFlowDriver
    {
        // Порядок системных вводов, перенесённый из BattleScreenUI без изменений: StartRound → (ArrangeAi/Deployment) →
        // цикл (ход стороны → EvaluatePostAction внутри Execute → AdvanceTurn) → CompleteBattle.
        public BattleFlowDriver(BattleEngine engine, System.Func<ArmyData, IBattleInputSource> sourceOf);
        public System.Collections.IEnumerator Run(System.Func<bool> cancelled);
    }
}
```

### Уточнения по ответам владельца (2026-12-05)
- **Жетоны испытаний боя** — из `_random` движка (`BattleEngine.RollChallengeTokens`, как у взрыва): испытание наземной атаки и
  захвата/убийства раньше бросали `ChallengeResolver.RollTokens` (`UnityEngine.Random`) — стоп-условие §9. Вероятности те же,
  конкретные броски офлайн другие (правила и баланс не меняются).
- **Сессия испытания — у движка:** `Attack`, `ExplosionResolve`, `CaptureKill` открывают сессию (пулы, бонусы защиты, удача
  героев, критичность тактик — в движке); попап и `ChallengeMirror` по-прежнему зовут `session.Execute` (единая точка S15a), а
  движок публикует каждое `session.InputExecuted` как `BattleInput{Challenge}` в своём `InputExecuted`. Повтор:
  `Execute(Challenge)` → `session.Execute` активной сессии.
- **Захват/убийство:** `CaptureKillChoice(stepIndex, kill)` заменён на `CaptureKill(Index = шаг)` (открыть сессию текущего героя)
  + `Challenge`… + `ApplyCaptureKill` (принятый бросок → `TryResolveCurrent`).
- §2 расширен: `BattleState.cs`, `ExplosionAttack.cs`, `BattleAttackPopupUI.cs` (см. таблицу).
- Шаг 1: `BattleScreenUI.cs:727` `unchecked(_battleSeed * 31 + _round)` — tie-break превью инициативы в попапе начала раунда
  (то же значение, что `StartRound` передаёт `BattleTurnOrder.BuildOrder`); не `Random` AI, презентация — оставлен.

### Сделано сверх контракта §3 (2026-12-05, по ходу переноса)
- `IBattleFlowPresenter` (`BattleFlowDriver.cs`): `BeforeRound`, `PlayChallenge` (играет открытое движком испытание; без
  презентера — `ResolveHeadless`), `Present` (показ принятого ввода по `Payload`). Его реализует `BattleScreenUI`
  (`BattleScreenUI.Flow.cs`); драйвер «плоский»: вложенные корутины идут в том же кадре, хосту отдаются только реальные ожидания.
- `BattleFlowDriver.RunCaptureKills` — шаги захвата/убийства без боя (охота героя, `BeginCaptureKillEncounter`).
- Развёртывание и решения начала раунда опрашивают обе стороны вместе (атакующий первым), как раньше UI: ход AI атакующего,
  затем защитника; решения AI раньше людей; в H-H защитник не спрашивается, если атакующий отступил.
- `BattleAiInputSource` (`BattleAi.cs`): расстановка (`ArrangeAi` + `ConfirmArrangement`), решение отступить, действие юнита;
  его память (серии ожидания, прошлые клетки, «выгодный бой» раунда) — на бой. `BattleEngine.ArrangeAiArmyRoutine` только ищет
  расстановку на копии сетки и отдаёт ввод (синхронный `ArrangeAiArmy` удалён).
- `ConfirmArrangement.Flag` — запомнить расстановку в `ArmyData.SavedArrangement` (кнопка «Готов» человека).
- `ApplyAttack` применяет и попадание по цели взрыва (принятый бросок открытой цели), `ExplosionComplete` возвращает
  `BattlePostActionResolution`; `BattleAttackApplication.PostAction` — итог после попадания.
- `BattleEngine.PreviewAttack` (проекция результата для попапа), `Abandon` (снять призванных при уходе из незавершённого боя),
  свойства `Map`/`Selection` (коллабораторы карты для отступления, захвата, завершения), `ConfigureSummons` (карта и фабрика
  `RaiseTheRots`; ничья армия не призывает), `IsDeployed`, `CaptureKillStep`, `ActiveChallenge`; `CurrentActor` — только в
  фазе действия.
- `ExplosionAttackPresenter.Run` → `PlayTarget` (попап одной цели); `BattleAttackPopupUI.BeginCaptureKill` принимает сессию движка.
- Перепроверка: мутаторы движка, которые не зовёт игровой код (`StartRound`, `AdvanceTurn`, `TryMoveUnit`, `TryPass`,
  `TryBeginAttack`, `TrySwapDeployment`, `CommitRetreat`, `CompleteRetreat`, `CompleteBattle`, `SpawnBattleSummons`,
  `CreateExplosionAttack`, `PrepareGroundAttack`, `ApplyAttackPlan`, …), — `internal` (тесты видят через `InternalsVisibleTo`);
  снаружи бой меняется только через `Execute`. Не вводы (настройка до первого ввода): `ConfigureSummons`, `Map`/`Selection`,
  `BattleEngine.CreateTargetOnlyCaptureKillSequence` (охота), `Abandon` (локальная уборка) — повторяющая сторона делает то же.
- Ход человека: клик → `RequestLocalAction`, анимация хода карты идёт в источнике перед `MoveUnit` (тот же кадр); перестановка
  при развёртывании — `Execute(SwapDeployment)` сразу (без драйвера, ответ немедленный).

## 4. Шаги
1. **Выяснить `BattleScreenUI.cs:726`** (`_battleSeed * 31 + _round`): если это `System.Random` для решений AI в бою —
   AI-решение должно попадать в поток как ввод (тогда зеркалу seed AI не нужен); если для презентации — оставить как есть.
   Записать вывод в отчёт.
2. **`BattleInput`** + сериализация (`NetWriter` нельзя — Combat в Assembly-CSharp видит `Game.Net.Core`, но держать бой
   независимым от сети: сериализация через `System.IO.BinaryWriter` в `BattleInput.Serialize`).
3. **`BattleEngine.Execute`:** `switch (input.Kind)` → существующие методы (таблица §1); юниты по id —
   `_state.FindUnit(id)` (добавить, если нет: поиск по армиям состояния). После действий, где UI сейчас вызывает
   `EvaluatePostAction`, — вызвать его внутри `Execute` и вернуть результат в `Payload`. Только принятые вводы поднимают
   `InputExecuted`. Образец (остальные виды — по таблице §1 тем же способом):
   ```csharp
   public BattleInputResult Execute(BattleInput input)
   {
       BattleInputResult result;
       switch (input.Kind)
       {
           case BattleInputKind.StartRound:
               StartRound(); result = BattleInputResult.Ok(); break;
           case BattleInputKind.MoveUnit:
           {
               var unit = _state.FindUnit(input.ActorUnitId);
               result = unit != null && TryMoveUnit(unit, input.Row, input.Col) ? BattleInputResult.Ok() : BattleInputResult.Fail("Illegal move");
               break;
           }
           case BattleInputKind.Pass:
           {
               var actor = _state.FindUnit(input.ActorUnitId);
               result = actor != null && TryPass(actor) ? BattleInputResult.Ok(EvaluatePostAction()) : BattleInputResult.Fail("Cannot pass");
               break;
           }
           case BattleInputKind.Attack:
           {
               var actor = _state.FindUnit(input.ActorUnitId); var target = _state.FindUnit(input.TargetUnitId);
               result = actor != null && target != null && TryBeginAttack(actor, target, out var request, input.Flag)
                   ? BattleInputResult.Ok(request) : BattleInputResult.Fail("Cannot attack");
               break;
           }
           // … остальные виды по таблице §1 …
           default: result = BattleInputResult.Fail("Unknown input"); break;
       }
       if (result.Accepted) InputExecuted?.Invoke(input, result);
       return result;
   }
   ```
   Сигнатуры существующих методов (`TryMoveUnit`, `TryPass`, `TryBeginAttack`, `EvaluatePostAction`) сверить с кодом; аргументы
   брать ровно те, что сейчас передаёт `BattleScreenUI`.
4. **`BattleAi`** возвращает `BattleInput` (`ChooseAiAction` → ввод `Attack/Pass/ExplosionBegin…`); расстановка AI —
   ввод `ArrangeAi` с готовым списком `Arrangement` (вычисленным AI до ввода), чтобы повтор не вызывал AI.
5. **`BattleFlowDriver`:** перенести из `BattleScreenUI` логику «что дальше» (начало раунда, чей ход, конец боя) без изменения
   порядка; `BattleScreenUI` подписывается на `InputExecuted` для анимации и показывает результат из `Payload`.
   Источник ввода стороны: «локальный игрок» (клики UI → `got(input)`) и «AI» (`BattleAi`) — выбор по
   `PlayerControlRules.IsDecidedHere(side.Owner)` и `_fastResolve` (как сейчас).
6. **Испытания внутри боя:** `Challenge` — ввод, который исполняет `Execute` активной сессии испытания (S15a) через движок
   (сессия принадлежит текущей атаке). Отдельного `ChallengeMirror` в наземном бою нет.
7. Охота (`BattleScreenUI.Combat.cs:393–402`) — тот же путь `Execute` на своём движке.

## 5. Тесты (`Assets/Editor/Tests/Combat/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `BattleInputReplayTests.AiVsAiReplays` | фикстура по образцу `BattleCommandOwnershipTests.Create` (обе стороны AI); `BattleFlowDriver.Run` с записью `InputExecuted`; новый движок с тем же `BattleSeed` → проиграть вводы через `Execute` → `Digest` после каждого шага и итог (`EvaluateBattleEnd`, потери) равны. 10 seed × 3 состава: (а) обычный, (б) герои с дуэлью, (в) взрыв + отступление |
| `…RejectedInputNoEvent` | недопустимый `MoveUnit` → `Accepted == false`, `InputExecuted` не вызван, digest не изменился |
| существующие `Battle*`, `TacticChallenge*`, `BattleFastResolve*`, `CaptureKill*`, `Explosion*`, `CombatReactionSkills*` | зелёные |

## 6. Ожидаемый результат
Бой выглядит и работает как раньше; поток вводов воспроизводим.

## 7. Критерии приёмки
- [x] Вне `BattleEngine` нет вызовов методов из таблицы §1 (поиск по `UI/BattleScreen/`, `Combat/BattleAi.cs`).
- [x] Тест повтора зелёный на 30 случаях. - [x] Все существующие тесты боя зелёные.

## 8. Ручная проверка (владелец)
Офлайн: 5 боёв (обычный, дуэль героев, взрыв, отступление, быстрый бой) и охота — как раньше; хотсит H-H бой — как раньше.

## 9. Стоп-условия
Движок использует случайность не из `_random` (например, `UnityEngine.Random` или новый `System.Random` внутри) → стоп с
перечнем мест. Перенос порядка шагов в `BattleFlowDriver` меняет поведение (тест повтора не сходится с офлайн-боем) → стоп.

## 10. Не делать
Сеть; изменение мира из боя (S17a разделит); правки баланса и анимаций.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
