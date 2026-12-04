# S15a — Единый ввод испытания (без сети)

| Поле | Значение |
|---|---|
| Цель | каждое действие в испытании (бросок, тактика, начало хода решения, трата удачи, конец хода решения, принятие) — объект `ChallengeInput`, исполняемый одним методом `BattleChallengeSession.Execute`; детерминизм по seed доказан тестом |
| Зависит от | S11a |
| Масштаб | изменение архитектуры (рефактор, поведение то же) |
| Объём | ~2 новых файла, ~5 изменённых, ~400 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Combat/BattleChallengeSession.cs` | конструктор (`Func<int,bool[]> rollTokens`), `Roll`, `ResolveAiDecisions`, `TryPlayTactic`, `TrySpend`, `TryBeginDecisionTurn`, `EndDecisionTurn`, `TryAccept`, `ChooseAiTactic`, `ShouldAiSpend`; флаг `_turnChangedResult` (сессия сама отмечает, что переброс или принятая тактика изменили результат хода) |
| `Combat/ChallengeResolver.cs` | `RollTokens` (`UnityEngine.Random.value`) |
| `UI/BattleScreen/BattleAttackPopupUI.Duel.cs` | вызовы `_challengeSession`: `Roll`, `TrySpend` ×3, `CanSpend`, `TryPlayTactic`, `TryBeginDecisionTurn`, `EndDecisionTurn`, `TryAccept`, `ShouldAiSpend`, `ChooseAiTactic` |
| `UI/BattleScreen/BattleAttackPopupUI.Tactics.cs` | `TryPlayTactic`, `TacticUnavailableReason`, `HasTactic` |
| `UI/BattleScreen/BattleAttackPopupUI.ResearchProduction.cs` | `session.Roll`, `TrySpendWithModifiers` (испытание производства — свой ход, без удалённой стороны) |
| `Aviation/AviationCombatOperation.cs` | `AviationCombatHeadlessAdapter.Resolve` (`Roll` → `ResolveAiDecisions` → `Complete`), `ChallengeRequest.Complete` (`TryAccept`) |
| `UI/BattleScreen/BattleScreenUI.Combat.cs`, `UI/BattleScreen/ExplosionAttackPresenter.cs` | то же испытание без попапа (`Roll` → `ResolveAiDecisions` → `TryAccept` → `ToRollResult`) |
| `Combat/ChallengeDecisionOrder.cs` | приватные флаги порядка решений (для `Digest`) |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Combat/ChallengeInput.cs` | ввод и результат |
| `Assets/Scripts/Combat/SeededTokenRoller.cs` | бросок по seed |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Combat/BattleChallengeSession.cs` | `Execute`, `InputExecuted`, `Digest`; `ResolveAiDecisions` через `Execute` |
| `UI/BattleScreen/BattleAttackPopupUI.Duel.cs`, `.Tactics.cs` | все изменения сессии — через `Execute` |
| `Combat/ChallengeDecisionOrder.cs` | `internal` чтение флагов для `Digest` (ответ владельца 2026-12-04) |
| `Aviation/AviationCombatOperation.cs`, `UI/BattleScreen/BattleScreenUI.Combat.cs`, `UI/BattleScreen/ExplosionAttackPresenter.cs` | отдельный refactor-коммит: 4 копии испытания без попапа → общий `BattleChallengeSession.ResolveHeadless`; `ChallengeRequest.Complete` → `Execute(Accept)` (ответ владельца 2026-12-04) |
### Запрещено трогать
Правила испытания, `ChallengeResolver.RollTokens` (офлайн остаётся источником), испытание производства (кроме перевода на `Execute`, если оно
пользуется теми же методами — по желанию; обязательно только для Duel/Tactics).

## 3. Контракты (C#)
```csharp
namespace Game.Combat
{
    public enum ChallengeInputKind : byte { Roll, PlayTactic, BeginDecisionTurn, SpendLuck, EndDecisionTurn, Accept }
    public readonly struct ChallengeInput
    {
        public readonly ChallengeInputKind Kind; public readonly bool DefenderSide; public readonly long CardRuntimeId;
        public ChallengeInput(ChallengeInputKind kind, bool defenderSide = false, long cardRuntimeId = 0);
    }
    public readonly struct ChallengeInputResult
    { public readonly bool Accepted; public readonly string Reason; public readonly int RerolledIndex; public readonly bool RerolledHit; public readonly bool DefenderTurn; }

    public sealed class SeededTokenRoller
    {
        public SeededTokenRoller(int seed);
        public bool[] Roll(int count);      // тот же смысл, что ChallengeResolver.RollTokens: 50/50 на жетон
    }

    public sealed partial class BattleChallengeSession
    {
        public ChallengeInputResult Execute(ChallengeInput input);        // единственная точка изменения сессии извне
        public event System.Action<ChallengeInput, ChallengeInputResult> InputExecuted;
        public ulong Digest();                                            // FNV-1a по состоянию (шаг 3)
        // TryBeginDecisionTurn(out bool defenderTurn) меняет состояние (_decisionOrder, сброс _turnChangedResult),
        // поэтому извне вызывается только через Execute(BeginDecisionTurn) — см. шаг 2
    }
}
```

### Уточнения по ходу выполнения (2026-12-04)
- `CardData.RuntimeId` — `int`; `ChallengeInput.CardRuntimeId` оставлен `long` по контракту.
- `InputExecuted` публикует каждый ввод, **изменивший** сессию: принятые и `BeginDecisionTurn`, который находит очередь
  завершённой — он отклонён («No decision turn»), но ставит `_duelComplete` (без него `TryAccept` отказывает), поэтому
  повтор должен проиграть и его (найдено тестом `SameSeedSameDigests`, ответ владельца 2026-12-04).
- `Execute(Roll)` после броска или закрытия и `Execute(EndDecisionTurn)` без открытого хода отклоняются (сессия и так ничего
  не делала) — в поток не попадают пустые вводы; вызывающие результат этих вводов не читают.
- `ResolveAiDecisions` сохраняет `AiLuckSpendPolicy.ContinuesAfterReroll` (в псевдокоде шага 4 — её развёрнутое условие).
- `SeededTokenRoller.Roll` — обёртка над существующим `BattleSimulationKernel.RollTokens(count, System.Random)` (MP-D10).
- Испытание производства (`ResearchProductionChallengeSession`, свой класс) не переводилось.
- Перепроверка (снизу вверх и по горизонтали): общий `Game.Core.Fnv1a64` заменил три копии FNV-1a 64 (`ForceNeedModel`,
  `MapGrowth.Seed`, `Digest`; посимвольная форма сохранена — сиды карты те же); `Roll`/`EndDecisionTurn` возвращают `bool`, и
  `Execute` не повторяет их проверки; `TacticRules.NotInHandReason` — общий текст отказа; тестовые копии безголового испытания
  (`CombatSystemAlignmentTests` ×5, `AviationCombatOperationTests` ×2, `ArmyMovementLifecyclePlayModeTests`) — через
  `ResolveHeadless`/`AviationCombatHeadlessAdapter.Resolve`. Новый тест `Fnv1a64Tests` (опубликованные векторы).

## 4. Шаги
1. **`SeededTokenRoller`:** `System.Random(seed)`; `Roll(count)`: `tokens[i] = r.NextDouble() < 0.5`.
2. **`Execute`** — раздаёт вызовы существующим методам:
   ```csharp
   public ChallengeInputResult Execute(ChallengeInput input)
   {
       ChallengeInputResult result;
       switch (input.Kind)
       {
           case ChallengeInputKind.Roll: Roll(); result = Ok(); break;
           case ChallengeInputKind.PlayTactic:
           {
               var card = FindTactic(input.DefenderSide, input.CardRuntimeId);   // по RuntimeId в руке стороны (HandOf)
               result = card != null && TryPlayTactic(input.DefenderSide, card, out string reason) ? Ok() : Fail(reason ?? "No such tactic");
               break;
           }
           case ChallengeInputKind.BeginDecisionTurn:
               result = TryBeginDecisionTurn(out bool defenderTurn) ? OkTurn(defenderTurn) : Fail("No decision turn"); break;
           case ChallengeInputKind.SpendLuck:
               result = TrySpend(input.DefenderSide, out int idx, out bool hit) ? Ok(idx, hit) : Fail("Cannot spend"); break;
           case ChallengeInputKind.EndDecisionTurn: EndDecisionTurn(); result = Ok(); break;
           case ChallengeInputKind.Accept: result = TryAccept(out _) ? Ok() : Fail("Cannot accept"); break;
           default: result = Fail("Unknown input"); break;
       }
       if (result.Accepted) InputExecuted?.Invoke(input, result);
       return result;
   }
   ```
   Открытие хода меняет состояние сессии: `TryBeginDecisionTurn` продвигает `_decisionOrder` (`ChallengeDecisionOrder`)
   и сбрасывает `_turnChangedResult`, поэтому это отдельный вид ввода `BeginDecisionTurn`, исполняемый через `Execute`.
   Повторный вызов при уже открытом ходе возвращает ту же сторону, после завершения очереди — `false` (поведение сессии).
   `EndDecisionTurn` не принимает флаг расхода извне: сессия сама знает, изменил ли ход результат (переброс или принятая тактика).
3. **`Digest`** — FNV-1a 64 по: `AttackerTokens`, `DefenderTokens`, `AttackerLuckRemaining`, `DefenderLuckRemaining`,
   `AttackerModifier`, `DefenderModifier`, флаги тактик (`_attackerTacticUsed`, `_defenderTacticUsed`), `_rolled`, `_accepted`, `_cancelled`, состояние `_decisionOrder` и `_turnChangedResult`.
4. **`ResolveAiDecisions`** переписать на `Execute` (тот же порядок вызовов):
   ```csharp
   while (Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn)) is var turn && turn.Accepted)
   {
       bool defenderTurn = turn.DefenderTurn;
       while (ShouldAiSpend(defenderTurn) && Execute(new ChallengeInput(ChallengeInputKind.SpendLuck, defenderTurn)) is var r && r.Accepted)
       { if (!defenderTurn && !r.RerolledHit) break; }
       var tactic = ChooseAiTactic(defenderTurn, interceptor);
       if (tactic != null) Execute(new ChallengeInput(ChallengeInputKind.PlayTactic, defenderTurn, tactic.RuntimeId));
       Execute(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, defenderTurn));
   }
   ```
5. **Попап:** в `BattleAttackPopupUI.Duel.cs` и `.Tactics.cs` каждый вызов `_challengeSession.Roll/TryBeginDecisionTurn/TrySpend/TryPlayTactic/EndDecisionTurn/TryAccept`
   заменить на `Execute(new ChallengeInput(...))` с тем же смыслом (результаты — из `ChallengeInputResult`). Запросы
   (`CanSpend`, `HasTactic`, `TacticUnavailableReason`, `ShouldAiSpend`, `ChooseAiTactic`, `ToRollResult`, `Resolve*Outcome`) — без изменений.

## 5. Тесты (`Assets/Editor/Tests/Combat/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `ChallengeInputReplayTests.SameSeedSameDigests` | сессия A (`SeededTokenRoller(42)`), AI решает обе стороны, вводы записываются через `InputExecuted`; сессия B с тем же seed и той же фикстурой → проиграть записанные вводы → `Digest` после каждого шага и итог (`ToRollResult`) равны |
| `…DifferentSeedDiffers` | seed 43 → хотя бы один digest отличается |
| `ChallengeExecuteParityTests` | существующие `TacticChallenge*`, `FateDuel*` (тестовые имена сохранены с прежним термином), `BattleFastResolve*`, `Aviation*` — зелёные |

Фикстура юнитов — по образцу `Combat/BattleCommandOwnershipTests.Create` (юниты с `Owner`, без сцены).

## 6. Ожидаемый результат
Поведение испытаний то же; поток вводов воспроизводим по seed.

## 7. Критерии приёмки
- [x] Вне `BattleChallengeSession` нет вызовов `Roll/TryBeginDecisionTurn/TrySpend/TryPlayTactic/EndDecisionTurn/TryAccept` (поиск в `UI/BattleScreen/`, `Aviation/`), кроме испытания производства, если оно не переводилось.
- [x] Тесты §5 зелёные.

## 8. Ручная проверка (владелец)
Офлайн: дуэль героев с тактикой и удачей (Luck), авиаудар с испытанием — как раньше.

## 9. Стоп-условия
Сессия использует случайность не через `rollTokens` → стоп с описанием.

## 10. Не делать
Сеть (S15b); замену `ChallengeResolver.RollTokens` офлайн.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] тесты - [x] PROGRESS.md
