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
   - Покупка инициативы — **не число жетонов**: панель (`InitiativeBuyPanelUI.OnBuy/OnRefund`) вносит по одной
     единице конкретного ресурса (`PlayerRoot.PurchaseInitiativeToken(ResourceType)`), допускает смешанную оплату
     H/E/M/T и возврат последнего взноса (`RefundLastInitiativeToken(type)`); порядок взносов хранится в
     `PlayerRoot` (`InitiativeContributions`). Ввести `Map/IInitiativePurchase.cs`
     (`bool TryBuy(ResourceType)`, `bool TryRefundLast(ResourceType)`, `int Stock(ResourceType)`,
     `int BonusTokens`, `int NextTokenCost`, `IReadOnlyList<ResourceType> Contributions`, `event Changed`) с двумя
     реализациями: `PlayerRootInitiativePurchase` (офлайн/хотсит/локальный хост — прямо поверх `PlayerRoot`,
     поведение как сейчас) и `DraftInitiativePurchase` (у удалённого владельца — черновик поверх присланного
     состояния: запасы, текущие жетоны, взносы; цена по `InitiativeRules.NextBonusTokenCost`, как в `PlayerRoot`).
     `InitiativeBuyPanelUI.Show(IInitiativePurchase purchase)` — одна панель для обоих. Ответ владельца —
     **упорядоченный список взносов** этого окна; хост применяет его по одному `PurchaseInitiativeToken(type)` к
     настоящему `PlayerRoot`; если любой взнос не прошёл — откат применённых (`RefundLastInitiativeToken`) в
     обратном порядке, покупка считается пустой (0 жетонов), владельцу — сообщение «Initiative purchase was rejected». Применение покупки остаётся
     методами `PlayerRoot` (как у AI) — второй логики цены не появляется.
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
3. `Multiplayer/DecisionPayloadCodec.cs`: `Encode/Decode` для `AaChoiceView`, `bool` (fire), состояния
   `DraftInitiativePurchase` (запасы, жетоны, взносы), `ResourceType[]` (выбор). `NetWriter/NetReader`.
4. `Core/IRemoteDecisionChannel.cs` (из S05) дополнить:
   `IEnumerator Request(DecisionKind kind, PlayerSetupData owner, byte[] payload, float timeoutSeconds,
   Action<byte[]> onResponse, Func<bool> cancelled)` + контекст `DecisionContext { int Round; StrategicTurnPhase Phase;
   string LeaseId /* null вне аренды */ }`. Реализация `Multiplayer/RemoteDecisionChannel.cs`, строго по
   Protocol.md §3.5 (жизненный цикл, арбитр — хост):
   - запрашивающий (арендатор **или хост вне аренды** — покупка инициативы идёт на хосте в фазе
     `AwaitingOrder`, где аренды нет): `DecisionRequest(context, …)` → ждёт **`DecisionClosed`** (не сам
     ответ владельца) и применяет только его по таблице исходов Protocol.md §3.5: `Answered` → выбор;
     `TimedOut` и `OwnerReplacedByAi` → `aiChoice`; `Cancelled` → **никакого действия** (`onChoice` не
     вызывается: ожидавшая операция уже отменена своей логикой); показывает ожидание
     «Waiting for <ник>'s decision… 0:45» (`RemoteDecisionWaitUI`, или `PopupPanelUI`, если умеет показать
     сообщение без кнопки поверх карты — проверить и переиспользовать); отмена (`cancelled()`, смена поколения
     матча) → `DecisionCancelled`.
   - владелец: по `DecisionRequest` показывает попап по виду (`AaChoicePopupUI.Show(view,…)`,
     `InitiativeBuyPanelUI.Show(draft)`) поверх своей карты (модально, `UIFocusUtility`), отвечает
     `DecisionResponse`; `DecisionClosed` с иным исходом закрывает попап без применения.
   - хост: реестр решений `decisionId → состояние`; первый пришедший конечный исход (ответ / таймаут 60 с /
     отмена) фиксируется и рассылается `DecisionClosed` обеим сторонам; всё, что приходит после, — лог и игнор.
     Устаревший контекст → `Cancelled`. Проверка зависит от вида (Protocol.md §3.5): под арендой — `leaseId`
     активной аренды и `round` (фазу хоста **не** сравнивать: у хоста `ExternalTurn`, у арендатора уже
     `OpeningTurn`/`Ready`); без аренды (инициатива) — фаза хоста `AwaitingOrder` и `round`.
   - владелец `Lost`: по единой политике Protocol.md §3.9 решение остаётся `Open` и ждёт паузы/решения хоста —
     это реализует S18. **До S18 (временно):** `Lost` → немедленно `TimedOut` → `aiChoice`; строка в
     PROGRESS.md «Временное».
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
- `DecisionLifecycleTests` (реестр хоста): ответ после таймаута игнорируется; отмена после ответа игнорируется;
  устаревший раунд → Cancelled; запрашивающий применяет только `DecisionClosed`; `Cancelled` не вызывает ни
  `onChoice`, ни `aiChoice`; `TimedOut`/`OwnerReplacedByAi` вызывают `aiChoice`; ПВО под арендой проходит
  проверку контекста при фазе хоста `ExternalTurn`; инициатива вне `AwaitingOrder` → Cancelled.
- `InitiativeContributionsTests`: черновик со смешанной оплатой и возвратом → список взносов → применение на
  `PlayerRoot` хоста даёт те же жетоны и запасы, что та же последовательность кликов офлайн; невыполнимый
  взнос → полный откат.
- `AaChoiceViewTests`: `From` заполняет поля из фикстуры юнитов (как существующие тесты авиации).
- Существующие `Aviation*`, `InitiativeBuy*`, `TurnOrder*` — зелёные.

## Ручная проверка (владелец)
Dev: A летит авиацией над ПВО B в ход A → у B попап ПВО поверх его карты, решение «Attack» доходит,
бой авиации у A идёт с выстрелом. Начало раунда: A и B покупают жетоны одновременно, бросок после обоих.
Хотсит: ПВО и инициатива — как раньше.
