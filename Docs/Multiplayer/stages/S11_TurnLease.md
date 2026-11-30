# S11 — Аренда хода: ход клиента на его машине, хост продолжает

**Цель.** Полный цикл онлайн-матча: хост выдаёт аренду хода клиенту (канон `AwaitingConfirmation`),
клиент играет ход у себя, End Turn отправляет `Settled`-снимок, хост проверяет, принимает и
продолжает матч **тем же** `AdvanceToNextPlayer`. Чат в матче. Меню паузы онлайн.
После этапа онлайн-матч играбелен от начала до конца (с временными ограничениями из PROGRESS.md).
**Зависит от:** S10. **Масштаб:** изменение архитектуры хода.
**Читать:** `Turns/GameTurnController.cs` (`BeginPlayerTurn`, `PresentHumanTurnStart` из S10,
`OnEndTurnClicked`, `AdvanceToNextPlayer`, `RunAiTurnAfterTurnStartAntiAir`), `Turns/ITurnAuthority.cs` (S10),
`UI/Popups/PopupPanelUI.cs` (`ShowForOther(player, activity)`), `UI/Panels/GameMenuPanelUI.cs`,
`UI/BattleScreen/BattleScreenUI.cs` (`IsInteractiveSide`, `IsHumanAction`, `IsAutomatedSide`),
`UI/BattleScreen/BattleAttackPopupUI*.cs` (`IsHumanSide`, `RunsAutomatically`, `CanSpend`),
`Combat/BattleChallengeSession.cs` (`ChooseAiTactic`), Protocol.md §3.4.

## Шаги
1. **Предикат «решает эта машина»** — `Players/PlayerControl.cs`:
   ```csharp
   public static class PlayerControlRules {
       // A person at THIS machine decides for the owner (single player, every hotseat human, the
       // local online player). A RemoteHuman is decided elsewhere; an AI by its policy.
       public static bool IsDecidedHere(PlayerSetupData owner) => owner != null && owner.Control == PlayerControl.LocalHuman;
   }
   ```
   Пройти **все** вхождения `Owner.IsHuman` / `Owner?.IsHuman` в `UI/BattleScreen/`, `Combat/`,
   `Aviation/`, `Map/HexSelectionController*.cs` и классифицировать (таблица в отчёт):
   **Д** — решение/интерактивность/автоматизация стороны → `PlayerControlRules.IsDecidedHere`;
   **О** — отображение/правила «человек ли это» → оставить `IsHuman`.
   Офлайн все люди `LocalHuman` → поведение не меняется (тесты подтверждают). Онлайн сторона
   `RemoteHuman` в бою и испытании автоматизируется политикой AI (временное → S15/S17).
2. `ITurnAuthority` (S10) дополнить:
   ```csharp
   void BeginRemoteTurn(PlayerSetupData player);     // хост: выдать аренду
   bool TrySubmitLocalTurn(PlayerSetupData player, out string reason); // клиент: отправить ход
   ```
   `GameTurnController` держит `ITurnAuthority TurnAuthority { get; set; }` (null офлайн), задаёт мост.
3. `BeginPlayerTurn` для `RemoteHuman`: `Phase = AwaitingConfirmation` → `TurnAuthority.OnHumanTurnStarting(player)`
   (S10; для удалённого игрока мост внутри вызывает `BeginRemoteTurn` — снимок и выдача аренды) → затем
   `PresentHumanTurnStart(player)`, который для удалённого игрока не показывает попап, а ставит
   `Phase = ExternalTurn` и `popupPanel.ShowForOther(player, "Waiting for the turn…")`. Захват снимка внутри
   `PresentHumanTurnStart` запрещён (его вызывает и `ResumeGame`, где захват невозможен — S10 шаг 6).
   Удалить `NotSupportedException` для `RemoteHuman` в `BeginPlayerTurn`.
4. `OnEndTurnClicked()`: после существующих guard — если `TurnAuthority != null && !NetMatchContext.IsHost`:
   `TrySubmitLocalTurn(CurrentPlayer, out reason)`; при неуспехе — показать `reason`
   (`popupPanel.ShowHint` или существующий способ подсказок) и выйти; при успехе — `TurnConfirmed = false`,
   `Phase = ExternalTurn`, `RefreshEndTurnInteractable()`, `popupPanel.ShowForOther(CurrentPlayer, "Ending turn…")`,
   **не** вызывать `AdvanceToNextPlayer`. Хост и офлайн — как сейчас.
5. Завершение принятого хода на хосте — **два** метода, чтобы между ними можно было выполнить замены на AI (S19):
   - `internal bool ConcludeRemoteTurn(PlayerSetupData player, IReadOnlyCollection<string> eliminatedBefore)` —
     проверяет `CurrentPlayer == player && Phase == ExternalTurn`; для каждого игрока, у которого `IsEliminated`
     теперь `true`, а в каноне начала хода не был (`eliminatedBefore`), выполняет «итог выбывания» (шаг 13);
     возвращает `false`, если матч закончен;
   - затем, если матч продолжается, — `AdvanceToNextPlayer()` (существующий метод). Единственный путь конца хода —
     `AdvanceToNextPlayer` (как у человека и AI). В обычном принятии хода (шаг 6) оба вызываются подряд; ниже по
     тексту «`CompleteRemoteTurn`» = эта пара. `eliminatedBefore` хост берёт из канона начала хода, выданного в аренду
     (хранится в записи аренды).
6. `Multiplayer/OnlineTurnCoordinator.cs : ITurnAuthority`:
   - хост `BeginRemoteTurn`: `leaseId = Guid`, `Capture(AwaitingConfirmation)` → `LeaseGranted` арендатору,
     `CanonUpdate` остальным, `TurnStarted` всем (новое сообщение 57, добавить в Protocol.md §3.4:
     `playerId, round, leaseId`), системное сообщение чата «Turn <round>: <ник>».
   - хост, свой ход и ход AI: `TurnStarted` всем при начале хода (хук в `BeginPlayerTurn` через
     `ITurnAuthority.OnTurnStarted(player)` — добавить в интерфейс; клиент показывает `ShowForOther(player, activity)`).
   - клиент `LeaseGranted` → `MatchSnapshotService.TryAccept` → применить с `mayAct = true` (фаза
     AwaitingConfirmation, текущий — локальный) → обычный «Your turn». Клиент запоминает `leaseId` и `baseCanonSeq`.
   - клиент `TrySubmitLocalTurn`: `CanSaveMatch(out reason)` (Settled) обязателен; `Capture(Settled)` (canonSeq = 0) →
     `TurnSubmitted(leaseId, submissionId = новый Guid, baseCanonSeq, envelope)`. Снимок и `submissionId`
     хранятся до `TurnAccepted`/`TurnRejected`; при обрыве/переподключении (S18) отправляется **тот же**
     `TurnSubmitted` повторно.
   - хост `TurnSubmitted` → `AcceptSubmission` — **одна операция**, строго по Protocol.md §3.4
     («Завершение аренды»): журнал `(leaseId, submissionId)` для идемпотентности; проверки конверта **и
     декодированного снимка** против выданной аренды (matchId, ростер, Round, PlayerOrder, CurrentPlayerIndex,
     хеш раскладки карты, perspective = арендатор). Порядок — строго Protocol.md §3.4 п. 3:
     `Applying` (новый `canonSeq`) → применить у себя (перезагрузкой; S12 — на месте) → в
     `ITurnAuthority.OnRestoreCompleted` (сцена восстановлена и привязана): `Accepted`, `TurnAccepted` арендатору →
     `ConcludeRemoteTurn(арендатор, eliminatedBefore)` + `AdvanceToNextPlayer` (шаг 5) → `Completed`. Повтор той же отправки в `Applying` ждёт
     результата. Ошибка применения → `Rejected(ApplyFailed)`, хост заново применяет канон начала хода из байтов,
     `TurnRejected` + новая аренда. Каждый шаг выполняется ровно один раз (состояние в журнале).
     Отказ проверки → `TurnRejected` + **новая** аренда (новый leaseId, канон начала хода с новым canonSeq).
     Проверки вынести в чистый `TurnLeaseRules` (тестируется без Unity).
   - Устаревшие сообщения (чужой `leaseId`, старый `seq`) — отбросить с записью в лог.
7. **Чат в матче:** `ChatPanelUI` в режиме `Overlay`, канал `Match` (объект в HUD сцены Game —
   UI_Assembly.md «ChatPanel (match)»). Остаётся в сцене при перезагрузке, история — из `ChatService`.
8. **Меню паузы** (`GameMenuPanelUI`), онлайн: «Save» — у клиента неактивна с подсказкой
   «Only the host saves an online match» (у хоста — S19, до S19 тоже неактивна); «Exit to menu» —
   подтверждение «Leave the online match?» → `MultiplayerServices.Shutdown()` (клиент: `Disconnect`;
   хост: `MatchAborted(HostLeft)` всем) → меню. Открытое меню **не** ставит матч на паузу для других и
   не держит AI (поиском найти «AI hold while menu open» — в онлайне отключить).
9. Отладочные флаги (`debugWatchAiTurns`, наблюдатель AI) — в онлайне игнорировать.
10. До S18: обрыв клиента во время его аренды — хост показывает `ShowForOther(player, "Connection lost — waiting")`,
    ждёт без таймера; переподключение по токену → если у клиента есть неподтверждённый `TurnSubmitted` — он
    отправляется повторно (журнал вернёт тот же ответ); иначе — новая `LeaseGranted` с каноном начала хода.
11. **Итог матча (минимум, нужен для приёмки этапа).** Итог выбывания и победу объявляет только хост (выбывание
    в мире может случиться и у арендатора — шаг 13), а снимок при `_gameOver` не снимается. Хост через
    `ITurnAuthority.OnPlayerEliminated(player)` / `OnMatchFinished(winner)` (вызовы в `ConcludeElimination`, шаг 13)
    рассылает `PlayerEliminated` / `MatchFinished` (Protocol.md §3.10). Клиент: `PlayerEliminated` →
    сообщение `ShowSpawnHint`-текстом и системное сообщение чата; `MatchFinished` → попап «<ник> wins» /
    «You win» → кнопка в меню (`MultiplayerServices.Shutdown`). Награды — S20; до S20 онлайн-награды не
    выдаются: в онлайне `EliminatePlayer` не вызывает `PublishOutcome(_accountOutcome…)` (хотсит-правило считает
    всех людей, включая удалённых, и экран награды через `CollectionRewardUI.returnToMenu` выкинул бы хоста
    из матча) — проверить, что экран награды не открывается ни у кого.
12. **Библиотека** в онлайне не размещается (MP-D12, S09 шаг 9), поэтому записи в профиль коллекции во время
    чужого или отменённого хода нет. Проверить поиском, что другого пути записи в постоянную коллекцию во время
    хода нет (`ProgressionContext` из `Map/`, `Turns/`, `Combat/`, `Aviation/`); найден — стоп, вопрос владельцу.

13. **Выбывание на машине арендатора** (Protocol.md §3.10). Путь `ExplosionAttack.Complete` →
    `BuildingRegistry.Unregister` → `BuildingDestroyed` → `OnBuildingDestroyed` → `EliminatePlayer` работает и у
    клиента в его ход: если он уничтожит последнюю вражескую стартовую цитадель, его игра поставит `_gameOver`,
    снимок станет невозможен (`GameOver`), хост итога не получит. Исправление:
    - `EliminatePlayer` разделить на `ApplyElimination(player)` (= `StrategicTurnEffects.Eliminate`; результат
      попадает в снимок) и `ConcludeElimination(player)` (объявление `ShowSpawnHint`, награда, хуки
      `OnPlayerEliminated`/`OnMatchFinished`, проверка выживших, `_gameOver`). Офлайн и на хосте —
      оба подряд, как сейчас.
    - Онлайн-клиент под арендой: только `ApplyElimination` + локальное сообщение; если не осталось живых
      соперников — `TurnAuthority.RequestAutoSubmit(final: true)`: сдать ход, как только `CanSaveMatch(out _)` истинно
      (дождаться окончания взрыва/боя). Этот же метод потом использует таймер S18 — не писать второй.
    - Хост: `ConcludeElimination` для новых выбывших — в `ConcludeRemoteTurn` (шаг 5).
    - **Финальная сдача проходит проверку сейва** (Protocol.md §3.4 п. 6). `MatchSaveCodec.Capture` вызывает
      `Decode` для самопроверки, а `ValidateData` отклоняет снимок с одним живым участником. Ввести режим проверки
      `Saves/MatchSaveValidation.cs` (`enum { Settled, FinalTurnSubmission }`) и протащить параметром (по умолчанию
      `Settled`): `MatchSaveCodec.Capture(..., MatchSaveValidation validation)` → `Decode(bytes, config, validation)` →
      `new MatchFileRestoreSource(data, config, validation)` → `ValidateData(data, config, validation)` (проверка
      выполняется в конструкторе источника). В `FinalTurnSubmission` вместо условия «живых ≥ 2» — «живой ровно один, и
      это текущий человек»; остальные проверки без изменений. Используют режим только `RequestAutoSubmit(final: true)`
      у клиента и приём этой отправки у хоста (`TurnLeaseRules` разрешает его, только если в каноне начала хода
      живых было ≥ 2, а в снимке остался один — арендатор). Все прочие вызовы — `Settled`.

## Тесты
- `FinalSubmissionValidationTests`: снимок с одним живым (текущий человек) — `Settled` отклоняет (офлайн-сейв по-прежнему
  невозможен), `FinalTurnSubmission` принимает; один живой, но не текущий — отклоняет в обоих режимах; хеш схемы не изменился.
- `FinalTurnEndToEndTests` (приёмка блокера): взрыв уничтожает последнюю вражескую стартовую цитадель в ход клиента →
  `ApplyElimination` → `RequestAutoSubmit(final: true)` → `Capture` (самопроверка `Decode` проходит) → `TurnSubmitted` →
  хост `AcceptSubmission` → `TurnAccepted` → `ConcludeRemoteTurn` → ровно **один** `MatchFinished`, следующий ход не начат,
  канон не опубликован.
- `RemoteEliminationTests`: снимок, где у игрока `IsEliminated` стал `true` в ход клиента → хост после принятия
  рассылает `PlayerEliminated`; если выживший один — `MatchFinished`, `AdvanceToNextPlayer` не вызывается.
  Клиент после уничтожения цитадели: `_gameOver` не выставлен, `CanSaveMatch` разрешает снимок.
- `TurnAcceptOrderTests`: `TurnAccepted` уходит только после `OnRestoreCompleted`; повтор в состоянии
  `Applying` не применяет снимок второй раз; ошибка применения → канон начала хода и новая аренда.
- `PlayerControlRulesTests`; существующие тесты боя/ПВО/испытаний — зелёные (офлайн не изменился).
- `TurnLeaseValidationTests` (`TurnLeaseRules`): чужой отправитель, другой раунд, другой индекс, фаза
  AwaitingConfirmation, неверный leaseId, иной `baseCanonSeq`, иной ростер/раскладка карты в декодированном
  снимке → отказ.
- `TurnSubmissionIdempotencyTests`: ответ хоста «потерян», та же отправка пришла повторно → тот же
  `TurnAccepted`, `CompleteRemoteTurn` (а значит `StrategicTurnEffects.EndPlayer` и переход хода) — ровно один раз;
  после отказа новая аренда принимается клиентом (новый canonSeq > старого).
- `OnEndTurnOnlineTests` (если фикстура контроллера позволяет): клиент не вызывает `AdvanceToNextPlayer`.

## Ручная проверка (владелец) — главный сценарий
Dev, хост A + клиент B + AI: A ходит → B видит начало хода A (канон). Ход AI на хосте, B видит
«Current turn: AI». Ход B: у B «Your turn», B двигает армию, играет карту, атакует нейтрала, End Turn →
у A мир с изменениями B. 3 полных раунда, затем победа одного из игроков. Чат работает всё время.
Отдельно: **клиент побеждает прямым уничтожением последней вражеской цитадели взрывом** (ракета/бомба) в
свой ход — ход сдаётся сам, у всех «<ник> wins», без зависания.
Одиночная игра и хотсит — без изменений.
