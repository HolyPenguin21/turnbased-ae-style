# S13a — Единый маршрут решений и модели вида попапов (без сети)

| Поле | Значение |
|---|---|
| Цель | одно решение — один путь: `PlayerDecisionRouter.Decide` для AI / своего экрана / хотсита (и в S13b — сети); попапы ПВО и инициативы работают от модели вида, а не от объектов мира |
| Зависит от | S11a |
| Масштаб | изменение архитектуры (рефактор, поведение то же) |
| Объём | ~4 новых файла, ~6 изменённых, ~600 строк + тесты |
| Офлайн-поведение | не меняется (рефактор; хотсит-шторки и порядок покупок те же) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Core/PlayerDecisionRouter.cs` | `Route`, `TakeScreenFor`, `GiveScreenBack` |
| `Aviation/AviationCombatPresenter.cs:126–153` (до S13a) | ветка `AaDecisionRequest`: ручные `TakeScreenFor`/`GiveScreenBack`, `aaChoicePopup.Show(aaUnit, airArmy, …)` |
| `Aviation/AviationCombatOperation.cs` | `AaDecisionRequest`: `Complete(bool)`, `IsCompleted`, `SuggestedFire`, `Reaction.AaUnit/AirArmy/AaOwner` |
| `UI/Popups/AaChoicePopupUI.cs:34–85` (до S13a) | что показывает: арт юнита ПВО (`DetailArt ?? Art`), арт первого члена воздушной армии из `StealthSystem.TargetableMembersFor(airArmy, aaUnit.Owner)`, текст `"{aaUnit.Name} can fire on {airArmy.Name}."` |
| `UI/Panels/InitiativeBuyPanelUI.cs` | `Show(player, root)`, `OnBuy/OnRefund`, `RefreshRows` → `BuyTokenRowUI.Refresh(_root, _locked)` |
| `UI/Tokens/BuyTokenRowUI.cs` | что читает из `PlayerRoot` |
| `Map/PlayerRoot.cs:93–160` (до S13a) | `BonusInitiativeTokens`, `CurrentTokenUnitsContributed`, `NextInitiativeTokenCost`, `CanBuyMoreInitiativeTokens`, `CanBuyInitiativeToken`, `PurchaseInitiativeToken`, `CanRefundInitiativeToken`, `RefundLastInitiativeToken`, `GetResource` |
| `UI/Popups/TurnOrderPopupUI.cs:76–200` | `Show`, `ShowBuyPanel*`, `HotseatPurchases`, `RollAll` |
| `Core/MatchDecision.cs` | одноразовое решение с поколением |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/UI/Popups/AaChoiceView.cs` | модель вида ПВО |
| `Assets/Scripts/Map/IInitiativePurchase.cs` | интерфейс покупки + `PlayerRootInitiativePurchase` + `DraftInitiativePurchase` |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Core/PlayerDecisionRouter.cs` | метод `Decide<TChoice>` |
| `UI/Popups/AaChoicePopupUI.cs` | `Show(AaChoiceView, …)` |
| `UI/Panels/InitiativeBuyPanelUI.cs`, `BuyTokenRowUI` | работа через `IInitiativePurchase` |
| `Aviation/AviationCombatPresenter.cs` | решение ПВО через `Decide` |
| `UI/Popups/TurnOrderPopupUI.cs` | хотсит-покупки через `Decide` |
Сверка с кодом при выполнении (2026-12-04):
- `Decide` получил необязательный последний параметр `bool returnScreen = true` (ответ владельца 2026-12-04): `HotseatPurchases`
  экран между покупателями не возвращал (`TakeScreenFor(…, null)`) — следующая шторка покупателя, затем шторка хода; с `false`
  шторки те же. ПВО — по умолчанию (экран возвращается, как раньше);
- отмена в `Decide`: после `cancelled()` нет ни `onChoice`, ни новой шторки (в т.ч. возврата экрана) — так же вела себя ветка ПВО
  (возврат только при `aa.IsCompleted`); офлайн отмена — выход/конец матча, где `HandTo`/`ReturnTo` сами выходят по `_gameOver`;
- без попапа ПВО в сцене (`aaChoicePopup == null`) решает политика AI для всех, как раньше, — эта проверка осталась у вызывающего;
- `DecisionKind` объявлен в `Core/PlayerDecisionRouter.cs` рядом с `Decide` (в коде нет `Game.Net.DecisionKind`);
  `PlayerDecisionRouter` не `partial` — `Decide` в том же файле;
- одноразовость: `onChoice` вызывается не более одного раза по построению `Decide`; отмена покупок хотсита — существующий
  `MatchDecision` (`TurnOrderPopupUI._purchases`, поколение сессии), второго механизма нет;
- кроме файлов таблицы: `Turns/InitiativeRules.cs` + `Map/PlayerRoot.cs` (формулы ведомости взносов были встроены в `PlayerRoot` —
  вынесены в `InitiativeRules`, отдельный рефактор, `DraftInitiativePurchase` использует их же); `Turns/GameTurnController.cs`
  (`HideTurnPresentation` вызывает новый `TurnOrderPopupUI.Hide` — панель покупки не переживает применение снимка на месте со
  старым `PlayerRoot`, ответ владельца 2026-12-04);
- `BuyTokenRowUI` читал `GetResource`, `CanBuyInitiativeToken`, `CanRefundInitiativeToken` — всё есть в `IInitiativePurchase`
  (стоп-условие §9 не сработало); `PlayerRootInitiativePurchase.Changed` — только свои покупки/возвраты (корень не подписывается);
- `AaChoiceView.AirPortraitSource` (`internal`) — выбор портрета отдельно от ключа спрайта, чтобы тест шёл без ассетов манифеста;
- тест для сброса попапа инициативы не пишется (правило владельца: без тестов жизненного цикла UI) — ручная проверка §8.
### Запрещено трогать
Правила ПВО и цены инициативы; сеть (S13b); бой.

## 3. Контракты (C#)
```csharp
namespace Game.UI
{
    public sealed class AaChoiceView
    {
        public string AaUnitName, AirArmyName;
        public string AaUnitArtKey;        // ключ спрайта MatchSaveAssets.SpriteKey(DetailArt ?? Art) — переносимо по сети
        public string AirPortraitArtKey;   // первый видимый владельцу ПВО член; null — нет видимых
        public static AaChoiceView From(Game.Units.UnitData aaUnit, Game.Map.ArmyData airArmy);
    }
}
namespace Game.Map
{
    public interface IInitiativePurchase
    {
        int Stock(Game.Economy.ResourceType type);
        int BonusTokens { get; }
        int CurrentTokenUnits { get; }        // = CurrentTokenUnitsContributed
        int NextTokenCost { get; }
        bool CanBuyMore { get; }
        bool CanBuy(Game.Economy.ResourceType type);
        bool TryBuy(Game.Economy.ResourceType type);
        bool CanRefund(Game.Economy.ResourceType type);
        bool TryRefund(Game.Economy.ResourceType type);
        System.Collections.Generic.IReadOnlyList<Game.Economy.ResourceType> SessionContributions { get; } // взносы этого окна, по порядку
        event System.Action Changed;
    }
    public sealed class PlayerRootInitiativePurchase : IInitiativePurchase { public PlayerRootInitiativePurchase(PlayerRoot root); }
    // Черновик для удалённого владельца: стартует со снимка запасов/жетонов/взносов хоста; правила — те же формулы
    // InitiativeRules (NextBonusTokenCost, CumulativeUnitsForTokenCount, MaxBonusTokens), что в PlayerRoot.
    public sealed class DraftInitiativePurchase : IInitiativePurchase
    {
        public DraftInitiativePurchase(System.Collections.Generic.IReadOnlyDictionary<Game.Economy.ResourceType, int> stock,
            System.Collections.Generic.IReadOnlyList<Game.Economy.ResourceType> existingContributions);
    }
}
namespace Game.Core
{
    public static partial class PlayerDecisionRouter
    {
        public static System.Collections.IEnumerator Decide<TChoice>(
            Game.Players.PlayerSetupData owner, string handoffReason,
            DecisionKind kind,                                              // Game.Net.DecisionKind дублировать нельзя — объявить enum здесь и маппить в мосте
            System.Func<byte[]> remotePayload,                              // вызывается только для Remote (S13b)
            System.Func<System.Action<TChoice>, System.Collections.IEnumerator> presentLocally,
            System.Func<TChoice> aiChoice,
            System.Func<byte[], TChoice> decodeRemote,
            System.Action<TChoice> onChoice,
            System.Func<bool> cancelled,
            bool returnScreen = true);                                      // S13a: false — экран остаётся у владельца
    }
    public enum DecisionKind { AntiAirFire, InitiativePurchase, Acknowledge }
}
```
(Если `PlayerDecisionRouter` не `partial` — добавить метод в тот же файл.)

## 4. Шаги
1. **`Decide`:**
   ```csharp
   public static IEnumerator Decide<TChoice>(...)
   {
       switch (Route(owner))
       {
           case DecisionRoute.Ai:
               onChoice(aiChoice()); yield break;
           case DecisionRoute.Immediate:
           {
               bool done = false; TChoice choice = default;
               yield return presentLocally(c => { choice = c; done = true; });
               if (done && !cancelled()) onChoice(choice);
               yield break;
           }
           case DecisionRoute.Handoff:
           {
               PlayerSetupData returnTo = null;
               yield return TakeScreenFor(owner, handoffReason, p => returnTo = p);
               if (cancelled()) yield break;
               bool done = false; TChoice choice = default;
               yield return presentLocally(c => { choice = c; done = true; });
               if (done && returnTo != null) yield return GiveScreenBack(returnTo);
               if (done && !cancelled()) onChoice(choice);
               yield break;
           }
           case DecisionRoute.Remote:
               // S13b заменит на сетевой запрос; до этого — политика AI (временное S05)
               onChoice(aiChoice()); yield break;
       }
   }
   ```
2. **`AaChoiceView.From`** — перенести логику выбора портрета из `AaChoicePopupUI.Show` (включая стелс-фильтр).
   `AaChoicePopupUI.Show(AaChoiceView view, Action onAttack, Action onSkip, Action onCancelled = null)`: спрайты —
   `MatchSaveAssets.ResolveSprite(key, required: false)` (существующий резолвер ключей сейва); текст —
   `$"{view.AaUnitName} can fire on {view.AirArmyName}."`. Старую перегрузку удалить; вызывающий код строит вид через `From`.
   Если `ResolveSprite`/`SpriteKey` недоступны (internal в другой сборке) — они в Assembly-CSharp, доступны.
3. **ПВО через `Decide`** в `AviationCombatPresenter.Present` (ветка `AaDecisionRequest`):
   Было: ручной `TakeScreenFor` → `aaChoicePopup.Show(...)` → `WaitUntil` → `GiveScreenBack`; иначе `aa.Complete(aa.SuggestedFire)`.
   Стало:
   ```csharp
   lifetime.AaDecision = aa;
   var owner = aa.Reaction.AaOwner;
   yield return PlayerDecisionRouter.Decide<bool>(owner, $"Anti-air decision for {owner?.Nickname}", DecisionKind.AntiAirFire,
       remotePayload: () => DecisionPayloads.EncodeAa(AaChoiceView.From(aa.Reaction.AaUnit, aa.Reaction.AirArmy)),   // S13b
       presentLocally: done => ShowAaPopup(aa, done, lifetime),
       aiChoice: () => aa.SuggestedFire,
       decodeRemote: DecisionPayloads.DecodeBool,                                                                       // S13b
       onChoice: fire => aa.Complete(fire),
       cancelled: () => lifetime.IsCancelled);
   if (!aa.IsCompleted) { lifetime.Cancel(); yield break; }
   lifetime.AaDecision = null;
   ```
   `ShowAaPopup` — бывшее тело показа попапа (`Show(view, onAttack: () => done(true), onSkip: () => done(false), onCancelled: lifetime.Cancel)` +
   `WaitUntil`). Ручные `TakeScreenFor/GiveScreenBack` в этой ветке удалить. `DecisionPayloads` в этом этапе — заглушка
   не нужна: передать `remotePayload: null, decodeRemote: null` и добавить их в S13b.
4. **`IInitiativePurchase`:** `PlayerRootInitiativePurchase` — тонкая обёртка над методами `PlayerRoot` (поведение то же);
   `SessionContributions` — взносы, сделанные через эту обёртку с момента создания. `DraftInitiativePurchase` — та же
   арифметика на локальных словарях. `InitiativeBuyPanelUI.Show(IInitiativePurchase purchase)` и `BuyTokenRowUI.Refresh(IInitiativePurchase, bool locked)` —
   все обращения к `_root` заменить на `purchase`. Вызов из `TurnOrderPopupUI`: `new PlayerRootInitiativePurchase(root)`.
5. **Хотсит-покупки через `Decide`** (`TurnOrderPopupUI.HotseatPurchases`): для каждого покупателя
   `Decide<IReadOnlyList<ResourceType>>(buyer, $"Initiative purchase: {buyer.Nickname}", InitiativePurchase, …,
   presentLocally: done => ShowBuyPanelAndWaitContinue(buyer, done), aiChoice: () => Array.Empty<ResourceType>(), …)`.
   Порядок (по очереди) и шторки — как сейчас. Удалить ручной `TakeScreenFor` в этом методе.
6. Поиск `TakeScreenFor(` после правок — остаются только внутри `PlayerDecisionRouter` и бой/испытание (`BattleScreenUI`,
   `GameTurnController.Battles.cs` — шторка наблюдателя боя, ветка `ChallengeRequest` в `AviationCombatPresenter`) — их переводит S15b/S17b.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `DecideRoutingTests.AiUsesPolicy` | владелец AI → `onChoice(aiChoice())`, `presentLocally` не вызван |
| `…ImmediatePresents` | владелец = сиденье → `presentLocally` вызван, `onChoice` с его выбором |
| `…CancelledNoChoice` | `cancelled() = true` после показа → `onChoice` не вызван |
| `…RemoteFallsBackToAi` | владелец Remote → `aiChoice` (до S13b) |
| `InitiativePurchaseParityTests` | `PlayerRootInitiativePurchase` и `DraftInitiativePurchase` с одинаковым стартом; последовательность Buy(H), Buy(E), Refund(E), Buy(M) → одинаковые `BonusTokens`, `CurrentTokenUnits`, `NextTokenCost`, `SessionContributions` |
| `AaChoiceViewTests.HiddenMembersNotPortrayed` (фикстура юнитов как в тестах авиации) | первый член армии скрыт стелсом от владельца ПВО → портрет — следующий видимый; все скрыты → null |
| существующие `Aviation*`, `HotseatTurnFlowTests`, тесты инициативы | зелёные |

## 6. Ожидаемый результат
Поведение игры то же; код решений сведён к одному пути, попапы не читают мир напрямую.

## 7. Критерии приёмки
- [ ] `AaChoicePopupUI.Show` принимает только `AaChoiceView`; `InitiativeBuyPanelUI` не содержит `PlayerRoot`.
- [ ] Ручных `TakeScreenFor` в ветке ПВО и в `HotseatPurchases` нет.
- [ ] Тесты §5 зелёные.

## 8. Ручная проверка (владелец)
Офлайн: ПВО-попап (портреты, текст) и покупка инициативы — как раньше. Хотсит: шторки ПВО и покупка по очереди — как раньше.

## 9. Стоп-условия
`BuyTokenRowUI` читает из `PlayerRoot` что-то, чего нет в `IInitiativePurchase` → дополнить интерфейс и указать в отчёте; если
это меняет поведение → стоп.

## 10. Не делать
Сетевой код (S13b); новые попапы; менять цену/правила инициативы.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [ ] тесты - [ ] PROGRESS.md
