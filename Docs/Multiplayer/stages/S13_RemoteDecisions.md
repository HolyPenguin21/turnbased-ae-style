# S13 — Удалённые решения: ПВО и покупка инициативы

**Цель.** Решение игрока вне его хода принимает он сам на своей машине: арендатор/хост отправляет
запрос, владелец видит попап поверх своей карты, ответ возвращается. Один путь маршрутизации для
AI / свой экран / хотсит / сеть. Снимает временное «решения удалённого — политика AI» (S05).
**Зависит от:** S11. **Масштаб:** изменение поведения + рефактор двух попапов.
**Читать:** `Core/PlayerDecisionRouter.cs`, `Core/MatchDecision.cs`, `Aviation/AviationCombatPresenter.cs`
(`Present`, ветка `AaDecisionRequest`), `Aviation/AviationCombatOperation.cs` (`AaDecisionRequest`,
`SuggestedFire`), `UI/Popups/AaChoicePopupUI.cs`, `UI/Popups/TurnOrderPopupUI.cs` (`HotseatPurchases`,
`ShowBuyPanel*`, `RollAll`), `UI/Panels/InitiativeBuyPanelUI.cs`, `Map/PlayerRoot*.cs`
(`PurchaseInitiativeToken`), `Ai/V2/Initiative/InitiativeCoordinatorV2.cs` (как покупает AI), Protocol.md §3.5.

## Шаги
1. **Модели вида (рефактор, отдельный коммит, офлайн тот же):**
   - `AaChoicePopupUI.Show(...)` сейчас берёт `UnitData aaUnit, ArmyData airArmy`. Ввести
     `UI/Popups/AaChoiceView.cs` (только данные, которые попап реально показывает — выписать их
     чтением `AaChoicePopupUI`: имена, ключи арта, числа, шансы) и `static AaChoiceView From(UnitData, ArmyData)`.
     `Show(AaChoiceView view, Action onAttack, Action onSkip, Action onCancelled)`. Вызов в
     `AviationCombatPresenter` строит вид через `From`. Сериализация вида — `DecisionPayloadCodec` (шаг 3).
   - То же для `InitiativeBuyPanelUI.Show(human, root)` → `InitiativeBuyView` (ресурсы, цена жетона,
     текущие жетоны, максимум — по фактическому использованию в панели) + `From(PlayerSetupData, PlayerRoot)`.
     Применение покупки остаётся **одним** методом `PlayerRoot.PurchaseInitiativeToken` (как у AI).
2. **Единый маршрут решения** — `PlayerDecisionRouter`:
   ```csharp
   public static IEnumerator Decide<TChoice>(PlayerSetupData owner, string handoffReason,
       DecisionKind kind, Func<byte[]> remotePayload,        // вызывается только для Remote
       Func<Action<TChoice>, IEnumerator> presentLocally,     // показать попап на этом экране
       Func<TChoice> aiChoice,                                 // политика AI (и таймаут)
       Func<byte[], TChoice> decodeRemote,
       Action<TChoice> onChoice, Func<bool> cancelled)
   ```
   Ветки: `Ai` → `aiChoice`; `Immediate` → `presentLocally`; `Handoff` → `TakeScreenFor` + `presentLocally`
   + `GiveScreenBack` (перенести сюда логику, которая сейчас написана вручную в `AviationCombatPresenter`
   и `TurnOrderPopupUI.HotseatPurchases`); `Remote` → `Remote.Request(...)`, при недоступности канала,
   отключении владельца или таймауте → `aiChoice`. Ожидание — объекта решения (`MatchDecision`), не попапа.
   `AviationCombatPresenter.Present` и `TurnOrderPopupUI` переписать на `Decide` — ручные
   `TakeScreenFor/GiveScreenBack` в этих местах удалить (одна реализация).
3. `Multiplayer/DecisionPayloadCodec.cs`: `Encode/Decode` для `AaChoiceView`, `bool` (fire), `InitiativeBuyView`,
   `int` (жетоны). `NetWriter/NetReader`.
4. `Core/IRemoteDecisionChannel.cs` (из S05) дополнить:
   `IEnumerator Request(DecisionKind kind, PlayerSetupData owner, byte[] payload, float timeoutSeconds,
   Action<byte[]> onResponse, Func<bool> cancelled)`. Реализация `Multiplayer/RemoteDecisionChannel.cs`:
   - арендатор: `DecisionRequest` (через хоста) → ждёт `DecisionResponse` с тем же `decisionId`;
     показывает ожидание «Waiting for <ник>'s decision… 0:45» (`RemoteDecisionWaitUI`, или
     `PopupPanelUI`, если умеет показать сообщение без кнопки поверх карты — проверить и переиспользовать);
     отмена (`cancelled()`, смена поколения матча) → `DecisionCancelled`.
   - владелец: по `DecisionRequest` показывает попап по виду (`AaChoicePopupUI.Show(view,…)`,
     `InitiativeBuyPanelUI.Show(view,…)`) поверх своей карты (модально, `UIFocusUtility`), отвечает;
     `DecisionCancelled` закрывает попап.
   - хост: ретранслирует; если владелец `Lost` — сразу отвечает арендатору «нет ответа» → `aiChoice`.
   - таймаут по умолчанию 60 с (`GameConfig`-поле не вводить; константа в `RemoteDecisionChannel`).
5. **Инициатива на хосте:** в `TurnOrderPopupUI` все люди, кроме локального, покупают **параллельно**
   (запустить `Decide` для каждого удалённого одновременно; локальный — своей панелью); бросок
   (`RollAll`) — только когда все завершены. Хотсит-порядок «по очереди» — без изменений.
6. Проверить остальные `PlayerDecisionRouter.TakeScreenFor`/`EncounterHandoffTarget`-места: бой и
   испытание остаются за S15/S17 (там пока политика AI для `Remote`).

## Тесты
- `PlayerDecisionRouterDecideTests` (с фиктивным каналом): Ai/Immediate/Handoff/Remote; Remote без
  канала → aiChoice; таймаут → aiChoice; отмена → onChoice не вызывается.
- `DecisionPayloadCodecTests`: круговой проход видов.
- `AaChoiceViewTests`: `From` заполняет поля из фикстуры юнитов (как существующие тесты авиации).
- Существующие `Aviation*`, `InitiativeBuy*`, `TurnOrder*` — зелёные.

## Ручная проверка (владелец)
Dev: A летит авиацией над ПВО B в ход A → у B попап ПВО поверх его карты, решение «Attack» доходит,
бой авиации у A идёт с выстрелом. Начало раунда: A и B покупают жетоны одновременно, бросок после обоих.
Хотсит: ПВО и инициатива — как раньше.
