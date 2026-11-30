# S15a — Единый ввод испытания (без сети)

| Поле | Значение |
|---|---|
| Цель | каждое действие в испытании (бросок, тактика, судьба, конец хода судьбы, принятие) — объект `ChallengeInput`, исполняемый одним методом `BattleChallengeSession.Execute`; детерминизм по seed доказан тестом |
| Зависит от | S11a |
| Масштаб | изменение архитектуры (рефактор, поведение то же) |
| Объём | ~2 новых файла, ~5 изменённых, ~400 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Combat/BattleChallengeSession.cs` | конструктор (`Func<int,bool[]> rollTokens`), `Roll`, `ResolveAiDecisions`, `TryPlayTactic`, `TrySpend`, `TryNextFateTurn`, `ReportFateTurn`, `TryAccept`, `ChooseAiTactic`, `ShouldAiSpend` |
| `Combat/ChallengeResolver.cs` | `RollTokens` (`UnityEngine.Random.value`) |
| `UI/BattleScreen/BattleAttackPopupUI.Duel.cs` | вызовы `_challengeSession`: `Roll`, `TrySpend` ×3, `CanSpend`, `TryPlayTactic`, `TryNextFateTurn`, `ReportFateTurn`, `TryAccept`, `ShouldAiSpend`, `ChooseAiTactic` |
| `UI/BattleScreen/BattleAttackPopupUI.Tactics.cs` | `TryPlayTactic`, `TacticUnavailableReason`, `HasTactic` |
| `UI/BattleScreen/BattleAttackPopupUI.ResearchProduction.cs` | `session.Roll`, `TrySpendWithModifiers` (испытание производства — свой ход, без удалённой стороны) |
| `Aviation/AviationCombatHeadlessAdapter.cs` | `ResolveAiDecisions` без попапа |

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
### Запрещено трогать
Правила испытания, `ChallengeResolver.RollTokens` (офлайн остаётся источником), испытание производства (кроме перевода на `Execute`, если оно
пользуется теми же методами — по желанию; обязательно только для Duel/Tactics).

## 3. Контракты (C#)
```csharp
namespace Game.Combat
{
    public enum ChallengeInputKind : byte { Roll, PlayTactic, SpendFate, EndFateTurn, Accept }
    public readonly struct ChallengeInput
    {
        public readonly ChallengeInputKind Kind; public readonly bool DefenderSide; public readonly long CardRuntimeId; public readonly bool Spent;
        public ChallengeInput(ChallengeInputKind kind, bool defenderSide = false, long cardRuntimeId = 0, bool spent = false);
    }
    public readonly struct ChallengeInputResult
    { public readonly bool Accepted; public readonly string Reason; public readonly int RerolledIndex; public readonly bool RerolledHit; }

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
        public bool TryNextFateTurn(out bool defenderTurn);               // остаётся запросом (не меняет состояние вне протокола) — см. шаг 2
    }
}
```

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
           case ChallengeInputKind.SpendFate:
               result = TrySpend(input.DefenderSide, out int idx, out bool hit) ? Ok(idx, hit) : Fail("Cannot spend"); break;
           case ChallengeInputKind.EndFateTurn: ReportFateTurn(input.Spent); result = Ok(); break;
           case ChallengeInputKind.Accept: result = TryAccept(out _) ? Ok() : Fail("Cannot accept"); break;
           default: result = Fail("Unknown input"); break;
       }
       if (result.Accepted) InputExecuted?.Invoke(input, result);
       return result;
   }
   ```
   `TryNextFateTurn` вызывается обеими сторонами одинаково (детерминированная очередь), но если он меняет внутреннее
   состояние (`_fateOrder`) — тогда это часть протокола: проверить чтением; если меняет — добавить вид `ChallengeInputKind.NextFateTurn`
   и исполнять через `Execute`.
3. **`Digest`** — FNV-1a 64 по: `AttackerTokens`, `DefenderTokens`, `AttackerFateRemaining`, `DefenderFateRemaining`,
   `AttackerModifier`, `DefenderModifier`, флаги тактик (`_attackerTacticUsed`, `_defenderTacticUsed`), `_rolled`, `_accepted`, `_cancelled`.
4. **`ResolveAiDecisions`** переписать на `Execute` (тот же порядок вызовов):
   ```csharp
   while (TryNextFateTurn(out bool defenderTurn))
   {
       bool spent = false;
       while (ShouldAiSpend(defenderTurn) && Execute(new ChallengeInput(ChallengeInputKind.SpendFate, defenderTurn)) is var r && r.Accepted)
       { spent = true; if (!defenderTurn && !r.RerolledHit) break; }
       var tactic = ChooseAiTactic(defenderTurn, interceptor);
       if (tactic != null && Execute(new ChallengeInput(ChallengeInputKind.PlayTactic, defenderTurn, tactic.RuntimeId)).Accepted) spent = true;
       Execute(new ChallengeInput(ChallengeInputKind.EndFateTurn, defenderTurn, spent: spent));
   }
   ```
5. **Попап:** в `BattleAttackPopupUI.Duel.cs` и `.Tactics.cs` каждый вызов `_challengeSession.Roll/TrySpend/TryPlayTactic/ReportFateTurn/TryAccept`
   заменить на `Execute(new ChallengeInput(...))` с тем же смыслом (результаты — из `ChallengeInputResult`). Запросы
   (`CanSpend`, `HasTactic`, `TacticUnavailableReason`, `ShouldAiSpend`, `ChooseAiTactic`, `ToRollResult`, `Resolve*Outcome`) — без изменений.

## 5. Тесты (`Assets/Editor/Tests/Combat/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `ChallengeInputReplayTests.SameSeedSameDigests` | сессия A (`SeededTokenRoller(42)`), AI решает обе стороны, вводы записываются через `InputExecuted`; сессия B с тем же seed и той же фикстурой → проиграть записанные вводы → `Digest` после каждого шага и итог (`ToRollResult`) равны |
| `…DifferentSeedDiffers` | seed 43 → хотя бы один digest отличается |
| `ChallengeExecuteParityTests` | существующие `TacticChallenge*`, `FateDuel*`, `BattleFastResolve*`, `Aviation*` — зелёные |

Фикстура юнитов — по образцу `Combat/BattleCommandOwnershipTests.Create` (юниты с `Owner`, без сцены).

## 6. Ожидаемый результат
Поведение испытаний то же; поток вводов воспроизводим по seed.

## 7. Критерии приёмки
- [ ] Вне `BattleChallengeSession` нет вызовов `Roll/TrySpend/TryPlayTactic/ReportFateTurn/TryAccept` (поиск в `UI/BattleScreen/`, `Aviation/`), кроме испытания производства, если оно не переводилось.
- [ ] Тесты §5 зелёные.

## 8. Ручная проверка (владелец)
Офлайн: дуэль героев с тактикой и судьбой, авиаудар с испытанием — как раньше.

## 9. Стоп-условия
Сессия использует случайность не через `rollTokens` → стоп с описанием.

## 10. Не делать
Сеть (S15b); замену `ChallengeResolver.RollTokens` офлайн.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] тесты - [ ] PROGRESS.md
