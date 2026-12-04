# S13b — Удалённые решения: ПВО и покупка инициативы по сети

| Поле | Значение |
|---|---|
| Цель | решение вне своего хода принимает владелец на своей машине; хост — арбитр (`DecisionClosed`); поздние ответы не применяются |
| Зависит от | S13a |
| Масштаб | изменение поведения |
| Объём | ~4 новых файла, ~4 изменённых, ~600 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
`Protocol.md` §3.5 (контекст, таблица исходов, жизненный цикл), §3.9 (единая политика отсутствующего); `Messages.md` §3.5;
результат S13a (`Decide` с `returnScreen`, `AaChoiceView`, `IInitiativePurchase`; `DecisionKind` объявлен один раз в `Game.Core`
(`Core/PlayerDecisionRouter.cs`) — байтовый `DecisionKind` из `Messages.md` только форма в сообщении, мост переводит одно в другое); `Turns/GameTurnController.cs:812–835` (раунд: `PrepareRound`,
`InitiativeCoordinatorV2.PlanAndApplyForAll`, `Phase = AwaitingOrder`, `turnOrderPopup.Show`).

Сверка с кодом при выполнении (2026-12-04, ответы владельца):
- границы расширены: `Turns/ITurnAuthority.cs` + `Multiplayer/OnlineTurnCoordinator.cs` (`CurrentDecisionContext`, шаг 2; фейк
  `RecordingTurnAuthority`); канал создаёт, тикает и освобождает координатор хода (подписки сессии не снимаются — канал живёт
  как координатор), `NetMatchContext.UseTurnCoordinator`/`End` ставят и снимают `PlayerDecisionRouter.Remote`; попапы владельца
  (`AaChoicePopupUI`, `TurnOrderPopupUI`) канал находит поиском по сцене; строка ожидания — существующие
  `ShowConnectionNotice`/`ShowOtherTurn`/`HideConnectionNotice` (в начале раунда, без текущего хода, строка не показывается);
- стоп-условие §9 сработало (у `TurnOrderPopupUI` нет ссылки на контроллер): `Show(players, onResolved, notify)` — контроллер
  передаёт `NotifyPlayer` (одна строка в `GameTurnController`), новой очереди нет;
- устаревание без аренды: фаза из контекста = фаза хоста и раунд тот же (ПВО самого хоста в свой ход/ход AI не отменяется;
  покупка инициативы идёт с фазой `AwaitingOrder`);
- `DecisionArbiter(clockMs, currentContext, peerOf)` + событие `Opened(request, requester, owner)` для пересылки; срок — часы хоста
  (`TimeoutMs` = 60 с), `DeadlineUtcMs` запроса переписывается им; владелец `Lost` (уже при `Open` или по `MemberLost`) —
  `CloseAllFor(owner, TimedOut)` (временно до S18b);
- `HostSession.HostPeer` (вне таблицы): пир хоста для канала; три старые копии «место 0 ростера» заменены им отдельным коммитом;
- запрос, чью корутину остановили снаружи (`StopAllCoroutines` в `TurnOrderPopupUI.Hide` не выполняет `finally`), отзывается в
  `Tick` канала по `cancelled()`; нечитаемый ответ владельца — политика AI; `ApplyContributions` — `internal static` в
  `TurnOrderPopupUI` (тест без сцены); окно владельца — `TurnOrderPopupUI.ShowRemotePurchase/HideRemotePurchase` (панель + Continue,
  без строк и броска); `RemoteDecisionWaitUI` не создавался (ручная проверка §8).

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/Messages/DecisionMessages.cs` | сообщения §3.5 + регистрация |
| `Assets/Scripts/Multiplayer/DecisionPayloads.cs` | кодирование видов и выборов |
| `Assets/Scripts/Multiplayer/RemoteDecisionChannel.cs` | запрашивающий и владелец |
| `Assets/Scripts/Multiplayer/DecisionArbiter.cs` | реестр хоста |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Core/IRemoteDecisionChannel.cs` | метод `Request` |
| `Core/PlayerDecisionRouter.cs` | ветка `Remote` в `Decide` → канал |
| `Aviation/AviationCombatPresenter.cs` | передать `remotePayload`/`decodeRemote` |
| `UI/Popups/TurnOrderPopupUI.cs` | удалённые покупатели параллельно |
### Запрещено трогать
Бой и испытания (S15b/S17b), пауза/замена AI (S18b).

## 3. Контракты (C#)
```csharp
namespace Game.Core
{
    public struct DecisionContext { public int Round; public Game.Turns.StrategicTurnPhase Phase; public string LeaseId; }
    public enum RemoteDecisionOutcome { Answered, TimedOut, Cancelled, OwnerReplacedByAi }
    public interface IRemoteDecisionChannel
    {
        bool IsAvailable { get; }
        System.Collections.IEnumerator Request(DecisionKind kind, Game.Players.PlayerSetupData owner, DecisionContext context,
            byte[] payload, float timeoutSeconds, System.Action<RemoteDecisionOutcome, byte[]> closed, System.Func<bool> cancelled);
    }
}
namespace Game.Multiplayer
{
    public static class DecisionPayloads
    {
        public static byte[] EncodeAa(Game.UI.AaChoiceView v);   public static Game.UI.AaChoiceView DecodeAa(byte[] b);
        public static byte[] EncodeBool(bool v);                 public static bool DecodeBool(byte[] b);
        public static byte[] EncodeInitiative(DraftState s);     public static DraftState DecodeInitiative(byte[] b);
        public static byte[] EncodeContributions(System.Collections.Generic.IReadOnlyList<Game.Economy.ResourceType> c);
        public static System.Collections.Generic.IReadOnlyList<Game.Economy.ResourceType> DecodeContributions(byte[] b);
        public sealed class DraftState { public System.Collections.Generic.Dictionary<Game.Economy.ResourceType, int> Stock; public Game.Economy.ResourceType[] Existing; }
    }
    public enum DecisionState { Open, Answered, TimedOut, Cancelled, OwnerReplacedByAi }
    public sealed class DecisionArbiter        // только хост
    {
        public DecisionArbiter(System.Func<long> clockMs, System.Func<DecisionContextCheck> currentContext);
        public void Open(Game.Net.DecisionRequest r, Game.Net.NetPeerId requester);
        public void OnResponse(Game.Net.DecisionResponse r, Game.Net.NetPeerId from);
        public void OnCancelled(string decisionId, Game.Net.NetPeerId from);
        public void Tick(long nowMs);                               // таймауты подключённых владельцев
        public void CloseAllFor(string ownerPlayerId, Game.Net.DecisionOutcome outcome);   // S18b: замена на AI
        public event System.Action<Game.Net.DecisionClosed, Game.Net.NetPeerId /*requester*/, Game.Net.NetPeerId /*owner*/> Closed;
    }
    public struct DecisionContextCheck { public int Round; public Game.Turns.StrategicTurnPhase HostPhase; public string ActiveLeaseId; }
}
```

## 4. Шаги
1. **Сообщения** `DecisionRequest`, `DecisionResponse`, `DecisionCancelled`, `DecisionClosed` (Messages.md §3.5).
2. **Ветка `Remote` в `Decide`:**
   ```csharp
   case DecisionRoute.Remote:
       if (Remote == null || !Remote.IsAvailable || remotePayload == null) { onChoice(aiChoice()); yield break; }
       RemoteDecisionOutcome outcome = RemoteDecisionOutcome.Cancelled; byte[] answer = null;
       yield return Remote.Request(kind, owner, CurrentContext(), remotePayload(), 60f, (o, b) => { outcome = o; answer = b; }, cancelled);
       switch (outcome)
       {
           case RemoteDecisionOutcome.Answered: onChoice(decodeRemote(answer)); break;
           case RemoteDecisionOutcome.TimedOut:
           case RemoteDecisionOutcome.OwnerReplacedByAi: onChoice(aiChoice()); break;
           case RemoteDecisionOutcome.Cancelled: break;          // никакого игрового действия
       }
       yield break;
   ```
   `CurrentContext()` — `{ Round = TurnNumber, Phase = Phase, LeaseId = мост.ActiveLeaseId }` через `ITurnAuthority` (добавить
   свойство `DecisionContext CurrentDecisionContext { get; }`).
3. **`RemoteDecisionChannel` (запрашивающий):** `DecisionRequest{ Id = Guid, Context, Kind, Owner, Deadline, Payload }` → хосту
   (у хоста — сразу в арбитр); показывает ожидание «Waiting for <ник>'s decision… 0:45» (`popupPanel.ShowForOther(owner, text)`
   с обновлением раз в секунду; отдельный `RemoteDecisionWaitUI` — только если `ShowForOther` перекрывается другим попапом
   этого места — проверить в ручном сценарии); ждёт `DecisionClosed` с тем же Id; `cancelled()` → `DecisionCancelled`, выйти
   с `Cancelled`.
4. **`RemoteDecisionChannel` (владелец):** по `DecisionRequest`:
   - `AntiAirFire` → `AaChoicePopupUI.Show(DecodeAa(payload), attack → Response(true), skip → Response(false))`;
   - `InitiativePurchase` → `InitiativeBuyPanelUI.Show(new DraftInitiativePurchase(stock, existing))` + кнопка Continue →
     `Response(EncodeContributions(draft.SessionContributions))`;
   - `DecisionClosed` с исходом ≠ `Answered` → закрыть попап без применения.
   Попап — модальный (`UIFocusUtility`), поверх карты владельца; если владелец рассматривает армию — окно решения выше.
5. **`DecisionArbiter` (хост):**
   ```text
   Open(r, requester): если контекст устарел → Close(Cancelled); иначе состояние Open, переслать владельцу
     устаревание: r.Context.LeaseId != null → (LeaseId == ActiveLeaseId && Round == текущий)   // фазу хоста НЕ сравнивать
                  r.Context.LeaseId == null → (HostPhase == AwaitingOrder && Round == текущий)
   OnResponse(r, from): если Open и from == владелец → Close(Answered, r.ChoicePayload); иначе лог и игнор
   OnCancelled(id, from): если Open и from == запрашивающий → Close(Cancelled)
   Tick(now): Open, владелец подключён, now > deadline → Close(TimedOut)
              (владелец Lost: S13b — временно сразу TimedOut; S18b — ждать в паузе)
   Close(outcome, payload): состояние фиксируется один раз; DecisionClosed → запрашивающему и владельцу
   ```
6. **Покупка инициативы на хосте.** В `TurnOrderPopupUI.Show`: локальный покупатель — как сейчас; для каждого
   `RemoteHuman` (живого) **параллельно** запустить `Decide<IReadOnlyList<ResourceType>>(…, InitiativePurchase,
   remotePayload: () => EncodeInitiative(снимок PlayerRoot игрока), decodeRemote: DecodeContributions,
   onChoice: list => ApplyContributions(player, list))`. `RollAll` — только когда все `Decide` завершены (счётчик).
   `ApplyContributions`: по одному `root.PurchaseInitiativeToken(type)`; первый `false` → откат уже применённых в обратном
   порядке (`RefundLastInitiativeToken`) и сообщение владельцу «Initiative purchase was rejected» через существующий
   `GameTurnController.NotifyPlayer(owner, text)` (`Turns/GameTurnController.Handoff.cs:145`; очередь сообщений игрока
   сохраняется в снимке и показывается в начале его хода).
7. **ПВО:** в `AviationCombatPresenter` передать `remotePayload`/`decodeRemote` (S13a оставил null).
8. PROGRESS.md: снять «Временное» «решения удалённого — политика AI (S05)», добавить «Владелец решения Lost → сразу AI (S13b → S18b)».

## 5. Тесты (`Assets/Editor/Tests/Core/` и `Net/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `DecisionArbiterTests.LateAnswerIgnored` | Open, Tick после дедлайна → `TimedOut`; затем Response → нет второго `Closed` |
| `…CancelAfterAnswerIgnored` | Answered, затем Cancelled → один `Closed(Answered)` |
| `…LeaseDecisionIgnoresHostPhase` | контекст с LeaseId активной аренды, `HostPhase = ExternalTurn` → не Cancelled |
| `…InitiativeOutsideAwaitingOrderCancelled` | контекст без LeaseId, `HostPhase = Ready` → `Cancelled` |
| `…WrongResponderIgnored` | ответ не от владельца → игнор |
| `DecideRemoteTests.OutcomesMapped` (фиктивный канал) | Answered → выбор; TimedOut/OwnerReplacedByAi → `aiChoice`; Cancelled → ни `onChoice`, ни `aiChoice` |
| `DecisionPayloadsTests.RoundTrip` | вид ПВО, черновик инициативы, список взносов → равны |
| `InitiativeApplyTests.RejectedRollsBack` | взносы, второй невозможен → запасы и жетоны как до применения |

## 6. Ожидаемый результат
Владелец ПВО решает сам; инициативу покупают все люди параллельно; таймаут → AI-выбор; отмена → ничего.

## 7. Критерии приёмки
- [x] Запрашивающий применяет только `DecisionClosed` (поиск обработчиков `DecisionResponse` вне арбитра — пусто).
- [x] Тесты §5 зелёные; офлайн/хотсит тесты зелёные.

## 8. Ручная проверка (владелец)
Dev: A летит над ПВО B в свой ход → у B попап поверх его карты, «Attack» → у A выстрел. Начало раунда: A и B покупают
жетоны одновременно (смешанная оплата, возврат последнего) → бросок после обоих. B не отвечает 60 с → решает AI.

## 9. Стоп-условия
`GameTurnController.NotifyPlayer` недоступен из `TurnOrderPopupUI` (нет ссылки на контроллер) → стоп, не добавлять новую
очередь сообщений.

## 10. Не делать
Применять `DecisionResponse` напрямую; сравнивать фазу хоста для решений под арендой; паузу при обрыве (S18b).

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] 8 - [x] тесты - [x] PROGRESS.md
