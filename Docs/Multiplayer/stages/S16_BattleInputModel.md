# S16 — Единая модель ввода наземного боя (без сети)

**Цель.** Каждое действие в наземном бою (расстановка, атака, пропуск, взрыв, отступление, продвижение,
контратака, решения испытаний внутри боя) — объект `BattleInput`, исполняемый **одним** методом.
Игрок, AI и (в S17) сеть подают ввод одинаково. Доказать детерминизм: повтор записанных вводов с тем же
`BattleSeed` даёт тот же бой. Сеть на этом этапе не трогается.
**Зависит от:** S11. **Масштаб:** рефактор архитектуры боя (поведение не меняется).
**Читать:** `Combat/BattleEngine.cs`, `Combat/BattleEngine.Commands.cs` (`BattleCommandPhase`, `TryPass`,
`TryBeginAttack`, `CreateExplosionAttack`, `CompleteExplosionAction`, `PrepareGroundAttack`, `ApplyAttackPlan`),
`Combat/BattleState.cs`, `Combat/BattleAi.cs`, `UI/BattleScreen/BattleScreenUI*.cs` (все partials),
`UI/BattleScreen/BattleArrangePopupUI.cs`, `UI/BattleScreen/BattleGridCellUI.cs`, `UI/BattleScreen/BattleAttackPopupUI*.cs`,
`UI/BattleScreen/ExplosionAttackPresenter.cs`, `UI/BattleScreen/BattleHandUI.cs`, S15 (`ChallengeInput`).

## Шаги
1. **Инвентаризация (в отчёт, до кода):** таблица всех мест в `BattleScreenUI*`/попапах, где ввод игрока
   или решение AI меняет `BattleEngine`/`BattleState` (поиск вызовов методов движка и записи в состояние
   из UI). Колонки: место · действие · кто инициирует (игрок/AI/таймер простоя/быстрый бой) · вызов движка.
   Отдельно: все источники случайности в бою (`_random` движка; `BattleScreenUI.Combat.cs` и `BattleScreenUI.cs`
   создают `new System.Random(battleSeed)` — выяснить зачем; эффекты/фразы — только презентация).
2. `Combat/BattleInput.cs`:
   ```csharp
   public enum BattleInputKind { Arrange, ConfirmArrangement, Attack, Pass, ExplosionTarget, CompleteExplosion,
       Counterattack, DeclineCounterattack, Advance, DeclineAdvance, Retreat, PlayTactic, Challenge }
   public sealed class BattleInput { Kind; int ActorUnitId; int TargetUnitId; int Row, Col; long CardRuntimeId;
       ChallengeInput Challenge; bool DefenderSide; IReadOnlyList<(int unitId,int row,int col)> Arrangement; }
   ```
   (Состав видов — по таблице шага 1; лишних не вводить.) Юниты — по `UnitData` id, не по ссылке.
3. `BattleEngine.Execute(BattleInput input, out BattleInputResult result)` — **единственная** точка
   изменения боя извне движка; внутри — существующие команды. Если часть логики хода сейчас живёт в
   `BattleScreenUI` (например, выбор следующего действующего, применение плана после анимации) — перенести
   в движок/командный слой, UI оставить анимацию и показ. `event Action<BattleInput> InputExecuted`.
   `ulong Digest()` — хеш: фаза, действующий юнит, для каждого юнита (id, HP, row/col, статусы, жив, в плену),
   сторона отступления, раунд.
4. `BattleScreenUI`: все обработчики (клики по клеткам, кнопки, расстановка, таймер простоя, быстрый бой)
   строят `BattleInput` и вызывают `Execute`; AI-сторона — `BattleAi` возвращает `BattleInput` (переписать
   его выход, а не обёртку поверх). Анимация — по `BattleInputResult`/событиям, как сейчас.
5. Источник ввода стороны: `Combat/IBattleInputSource.cs` (`bool Owns(ArmyData side); IEnumerator NextInput(ArmyData side, Action<BattleInput>)`)
   с реализациями «локальный игрок» (UI) и «AI» — используется вместо развилок `IsHumanAction`/`IsAutomatedSide`
   (S11 `IsDecidedHere`) в одном месте «кто ходит сейчас». S17 добавит сетевой источник.
6. Ничего не менять в правилах, балансе, анимациях, раскладке UI.

## Тесты
- `BattleInputReplayTests`: фикстура боя (как в существующих тестах `BattleEngine*`), AI против AI с
  записью всех `BattleInput` → новый движок с тем же `BattleSeed` → повтор → `Digest` совпадает после каждого
  шага, итог (`BattleEndStatus`, потери) одинаков. 10 seed'ов, 3 состава (с героями/дуэлью, взрывом, отступлением).
- Все существующие тесты боя (`Battle*`, `TacticChallenge*`, `BattleFastResolve*`, `CaptureKill*`,
  `Explosion*`) — зелёные.

## Ручная проверка (владелец)
Офлайн: 5 боёв разных видов (обычный, с дуэлью героев, с взрывом, с отступлением, быстрый бой) — всё
как раньше. Хотсит H-H бой — как раньше.

## Не делать
Сеть, протокол — в S17. Не менять поведение, только путь исполнения.
