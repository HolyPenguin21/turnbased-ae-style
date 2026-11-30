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
3. `PresentHumanTurnStart(player)` (S10): если `player.Control == RemoteHuman` → вместо попапа:
   `Phase` остаётся `AwaitingConfirmation` на время снимка → `TurnAuthority.BeginRemoteTurn(player)` →
   затем `Phase = ExternalTurn`, `popupPanel.ShowForOther(player, "Waiting for the turn…")`.
   Удалить `NotSupportedException` для `RemoteHuman` в `BeginPlayerTurn`.
4. `OnEndTurnClicked()`: после существующих guard — если `TurnAuthority != null && !NetMatchContext.IsHost`:
   `TrySubmitLocalTurn(CurrentPlayer, out reason)`; при неуспехе — показать `reason`
   (`popupPanel.ShowHint` или существующий способ подсказок) и выйти; при успехе — `TurnConfirmed = false`,
   `Phase = ExternalTurn`, `RefreshEndTurnInteractable()`, `popupPanel.ShowForOther(CurrentPlayer, "Ending turn…")`,
   **не** вызывать `AdvanceToNextPlayer`. Хост и офлайн — как сейчас.
5. Метод хоста для продолжения: `internal void CompleteRemoteTurn(PlayerSetupData player)` —
   проверяет `CurrentPlayer == player && Phase == ExternalTurn`, затем `AdvanceToNextPlayer()`.
   Единственный путь конца хода — `AdvanceToNextPlayer` (как у человека и AI).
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
     хеш раскладки карты, perspective = арендатор); новый `canonSeq` назначает хост после принятия;
     `TurnAccepted` арендатору; применить у себя (перезагрузкой; S12 — на месте) с продолжением
     «после возобновления вызвать `CompleteRemoteTurn(арендатор)`» (выполняется ровно один раз — флаг в журнале).
     Отказ → `TurnRejected` + **новая** аренда (новый leaseId, канон начала хода с новым canonSeq).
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
11. **Итог матча (минимум, нужен для приёмки этапа).** Выбывание и победа случаются только на хосте
    (`EliminatePlayer` из `BeginPlayerTurn`), а снимок при `_gameOver` не снимается. Хост через
    `ITurnAuthority.OnPlayerEliminated(player)` / `OnMatchFinished(winner)` (вызовы в `EliminatePlayer`)
    рассылает `PlayerEliminated` / `MatchFinished` (Protocol.md §3.10). Клиент: `PlayerEliminated` →
    сообщение `ShowSpawnHint`-текстом и системное сообщение чата; `MatchFinished` → попап «<ник> wins» /
    «You win» → кнопка в меню (`MultiplayerServices.Shutdown`). Награды — S20; до S20 онлайн-награды не
    выдаются: в онлайне `EliminatePlayer` не вызывает `PublishOutcome(_accountOutcome…)` (хотсит-правило считает
    всех людей, включая удалённых, и экран награды через `CollectionRewardUI.returnToMenu` выкинул бы хоста
    из матча) — проверить, что экран награды не открывается ни у кого.
12. **Библиотека** в онлайне не размещается (MP-D12, S09 шаг 9), поэтому записи в профиль коллекции во время
    чужого или отменённого хода нет. Проверить поиском, что другого пути записи в постоянную коллекцию во время
    хода нет (`ProgressionContext` из `Map/`, `Turns/`, `Combat/`, `Aviation/`); найден — стоп, вопрос владельцу.

## Тесты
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
Одиночная игра и хотсит — без изменений.
