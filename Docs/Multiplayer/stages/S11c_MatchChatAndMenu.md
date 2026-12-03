# S11c — Чат в матче, меню паузы онлайн, временная реакция на обрыв

| Поле | Значение |
|---|---|
| Цель | в матче работает чат (Overlay), меню паузы ведёт себя по-онлайн, обрыв клиента не роняет матч (ожидание до S18b) |
| Зависит от | S11a, S11b (`TrySendFinished` — повтор итога при возврате) |
| Масштаб | изменение поведения UI |
| Объём | ~0–1 новый файл, ~4 изменённых, ~250 строк |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `UI/Panels/GameMenuPanelUI.cs` | кнопки Save/Load/Exit, путь выхода |
| поиск «hold» в `Turns/GameTurnController.cs` и `UI/Panels/GameMenuPanelUI.cs` | удержание AI при открытом меню (память владельца: observer game menu) |
| результат S06 (`ChatPanelUI`, `ChatBridge`), S11a (`OnlineTurnCoordinator`, `RegrantLease`), S11b (`TrySendFinished`) | |
| `UI_Assembly.md` §3–§4 | объект `ChatPanel (match)` |

## 2. Границы
### Изменить
| Файл | Что |
|---|---|
| `UI/Panels/GameMenuPanelUI.cs` | онлайн-поведение Save/Load/Exit |
| место удержания AI при открытом меню (найти поиском) | онлайн — не удерживать |
| `Multiplayer/OnlineTurnCoordinator.cs` | подписки `ConnectionLost`/`MemberLost` (временное ожидание), `MatchAborted` у клиента (шаг 3) |
| `Multiplayer/OnlineMatchLauncher.cs` | после загрузки сцены — `ChatPanelUI.Bind` (канал Match) |
| `UI/Multiplayer/ChatPanelUI.cs` | `Awake`: в сцене `Game` вне онлайн-матча скрыть себя (шаг 1) |
| `Net/Core/Session/ClientSession.cs` | `MatchAborted(HostLeft)` → `HostLeft`, как `Disconnect(HostLeft)` (шаг 3; ответ владельца 2026-12-03) |
| `Turns/GameTurnController.cs` | место удержания (`SetAiObserverMenuHold`); строки обрыва поверх картинки хода: `ShowConnectionNotice`/`HideConnectionNotice`, `ShowOtherTurn(player, activity)`, `WaitingForTurnText` (шаг 4) |
| тесты | `Core/ReconnectInterimTests.cs` (новый), `Core/FinalTurnReconnectTests.cs`, `Core/FinalReviewExitTests.cs`, `Net/SessionHeartbeatTests.cs` |
### Запрещено трогать
Сцены (объект чата в HUD ставит владелец), логику хода.

## 3. Контракты
Новых типов нет. Используются `ChatPanelUI.Bind/Unbind`, `ChatService.SetChannel(ChatChannel.Match)`.

### Уточнения плана (ответы владельца 2026-12-03, до начала шагов)
- **Подтверждение выхода онлайн** — двойное нажатие на самой кнопке Exit (как Overwrite в `MatchSaveSlotsUI`): первое
  нажатие меняет надпись на «Leave match?», второе выходит; закрытие меню (Continue, Esc) сбрасывает. `ShowHandoff` не
  используется: у него нет Cancel.
- **Save/Load онлайн** — неактивны, без подсказки: у кнопок меню нет механизма подсказок. Тексты — константы
  `GameMenuPanelUI.OnlineSaveHint`/`OnlineLoadHint` для будущей подсказки.
- **`MatchAborted(HostLeft)`** обрабатывается в `ClientSession` (файл добавлен в §2).

### Уточнения реализации (S11c, 2026-12-03) — дополняют план, не меняют его
- Канал `Match` включается в `OnlineMatchLauncher.OnMatchStart` (до загрузки сцены), а `BindMatchChat`
  (`SceneManager.sceneLoaded`, каждая загрузка `Game` онлайн, в том числе перезагрузка ради канона) только привязывает
  панель: клиент может загрузить сцену позже первых строк матча от хоста, и смена канала при загрузке стёрла бы их
  (найдено при перепроверке). Скрытие офлайн — по `gameObject.scene.name` (сцена самой панели), а не по активной сцене.
- Клиентские обработчики уходят в меню через `OnlineTurnCoordinator.EndedByHost` → `LeaveSession` (общий для `Abort`,
  выхода через меню и конца от хоста) → `GameSession.SetupError` = текст причины, `MatchStateInventory.EndMatch`, главное
  меню. Во время расстановки (активный `OnlineSetupAuthority`) уход хоста и обрыв по-прежнему обрабатывает он (S09).
- После принятого итога (`result != null`) уход хоста и `MatchAborted` любой причины оставляют финальную карту и
  закрывают только сессию; обрыв связи после итога не запускает переподключение (кроме неудачного применения итога).
- Строка обрыва не показывается поверх открытого решения (подтверждение «Your turn», подсказка): `ShowForOther` отменил
  бы его. Тогда она только в логе. После возврата картинка восстанавливается: не-арендатор — «Current turn», арендатор
  со сдачей — «Ending turn…», арендатор в ходе — попап скрыт; хост — снова «Waiting for the turn…».
- Хост в `MemberReturned` после ветки «конец матча» проверяет `MatchOver` (как `OnCanonRequest`) и перевыдаёт ход
  только вне восстановления (`RegrantWhenIdle`, общий с `OnCanonRequest`).
- Отказ хоста принять возврат (`ClientState.Rejected`) останавливает попытки с ошибкой в логе; дальнейшее — S18b.
- Ушедший через меню клиент (`MemberLeft`) освобождает место; если до него дойдёт ход, хост ждёт без таймера — до S18b.
- §5 `ReturnAfterMatchFinished` — в `FinalTurnReconnectTests` (там уже есть завершение матча финальной сдачей; без копии
  помощников). Добавлены тесты исправленных сбоев: `ReconnectInterimTests.AbortWithErrorSendsTheClientToTheMenuWithItsText`,
  `…HostLeavingSendsTheClientToTheMenu`, `…NonHolderGetsCanonOnlyWhenBehind`, `…LostConnectionKeepsTheMatch`,
  `FinalReviewExitTests.HostEndingTheMatchAfterTheFinalMapKeepsTheView`, `…LostConnectionAfterTheFinalMapKeepsTheView`,
  `SessionHeartbeatTests.MatchAbortedHostLeftIsHostLeft`.
- Шаг 5: отладочные виды AI онлайн уже выключены (`watchAi = !online && …` в `BeginPlayerTurn` — рука AI и ресурсы
  только при `watchAi`; награда `PublishOutcome` онлайн выходит раньше `debugWatchAiTurns`); правок не потребовалось.
- Номера строк в этом файле не указаны — сдвигов нет.
- **Перепроверка (2026-12-03, после слияния, по команде владельца).** Исправлено:
  - уход хоста / `MatchAborted` во время перезагрузки ради канона: `SceneLoadCurtain.LoadScene` берёт один запрос за
    раз и молча отбрасывал переход в меню (клиент попадал в пустую сцену `Game` с текстом «No prepared match»). Выход
    теперь ждёт конца загрузки (`TryEnd` на `Tick`), сессию до этого не закрывает, каноны и переподключение не берёт
    (`ReconnectInterimTests.EndDuringASceneLoadWaitsForIt`);
  - строка обрыва у наблюдателя называла его самого («Current turn: <я>»): `ShowConnectionNotice(text)` подписывает
    текущий ход; обрыв во время перезагрузки показывает строку после неё (`OnRestoreCompleted`);
  - хост: арендатор отвалился после сдачи, ход ушёл дальше — его возврат перерисовывал попап нового хода старой
    строкой «Waiting for the turn»; строка сбрасывается в начале каждого хода и восстанавливается только у
    действующего арендатора (UI, без теста).
  - Дубли: `OnlineSetupAuthority.HostStoppedText` (одна формулировка), `MatchSceneAssembly.EndWithMessage` (провал
    запуска/восстановления и конец от хоста), `MultiplayerServices.EndSessionAndLeaveLobby(leaving)` — прощание клиента
    внутри (лаунчер, `OnlineSetupAuthority.Abort`; refactor без смены поведения).
  - Проверено без правок: попап чужого хода не модален (`SetModal(null)`) — Enter открывает чат в Overlay; лобби и
    комната отписываются от событий сессии при старте матча; транспорты доставляют отправленное до закрытия (Dev ждёт
    `DisposeWaitMs`, Steam — linger), поэтому `MatchFinished`/`MatchAborted` хоста доходят до `Shutdown`;
    `SetAiObserverMenuHold`: онлайн `_aiObserverMatch` всегда false (есть локальный человек) — условие этапа только
    страховка.

### Сбой шага расстановки онлайн (после S11c, решение владельца 2026-12-03) — снимает строку «Временное» S09
- `ISetupAuthority.TryAbortLaunch(setup, error)`: офлайн — false (поведение прежнее); онлайн — `OnlineSetupAuthority.Abort`
  с `tellOthers`: хост рассылает `MatchAborted(Error, текст ошибки)`, клиент прощается, сессия и лобби платформы
  закрываются (`EndSessionAndLeaveLobby`), затем эта машина уходит в меню с исходным исключением (`AbortLaunch(error)`;
  `finally` — даже если закрытие сессии упало).
- Все места «шаг упал → меню» в `CitadelSetupController` (генерация до интро, `Guarded`, подтверждение хекса,
  `FinishAllPlacements`) сведены в `FailLaunchStep`; `AbortLaunch(string)` → `AbortLaunch(Exception)` (стек исходной
  ошибки в логе). Действует и после `OnPlacementsFinished`: хост, у которого упал первый ход (`BeginGame`), останавливает
  клиентов, ждущих его канон (их координатор отвечает на `MatchAborted`); после конца запуска (`ClearMatch` снял
  override) — false.
- Тест `OnlineRosterTests.FailedSetupStepStopsTheLaunchForEveryone` (через `Guarded` контроллера; без исправления
  клиенты ничего не получают).

## 4. Шаги
1. **Чат в матче.** После загрузки сцены Game в онлайне: найти `ChatPanelUI` в сцене (`FindFirstObjectByType<ChatPanelUI>()`,
   null → лог и пропуск), `ChatBridge.Service.SetChannel(ChatChannel.Match)`, `Bind(service, peer => NetMatchContext.PlayerOf(peer)?.ColorIndex)`.
   Офлайн: в сцене `Game` панель скрывает себя (`gameObject.SetActive(false)` в `Awake`, если
   `SceneManager.GetActiveScene().name == SceneNames.Game && !NetMatchContext.IsOnline`). Не `!MultiplayerServices.IsInitialized`:
   после захода в Multiplayer и возврата в меню сервисы остаются инициализированными (S05), и чат появился бы в
   офлайн-матче. В лобби (сцена меню) панель не скрывается. Правка плана 2026-11-30 (после S05).
   При перезагрузке сцены ради канона панель создаётся заново из сцены и снова привязывается — история приходит из
   `ChatService.Visible` (не теряется: сервис живёт в `DontDestroyOnLoad`).
2. **Меню паузы онлайн** (`GameMenuPanelUI`):
   - «Save»: клиент — `interactable = false`, подсказка «Only the host saves an online match»; хост — тоже неактивна до S19.
   - «Load» (`OpenLoad` → `MatchSaveApplication.Load`): онлайн `interactable = false` у всех, подсказка «Leave the online
     match to load a save». Иначе офлайн-слот откроется с координатором онлайн-матча (слот `TurnAuthoritySlot` жив, пока
     `NetMatchContext.End` не вызван): хост публиковал бы «каноны» чужого мира. Правка плана 2026-12-02 (перепроверка S10b).
   - «Exit to menu»: подтверждение «Leave the online match?» (существующий способ подтверждения в меню; если его нет —
     `CollectionScreensUI.ShowMessage` с двумя кнопками нельзя → использовать `PopupPanelUI.ShowHandoff(text, onConfirm)`
     как модальное подтверждение) → клиент: `MultiplayerServices.SendLeaving(client)`; хост: `Broadcast(MatchAborted{HostLeft})`;
     затем `MultiplayerServices.Shutdown()` и обычный выход в меню.
   - Открытое меню **не** держит AI и не ставит матч на паузу для других: в найденном месте удержания добавить условие
     `!Game.Players.LocalSeat.IsOnline`.
3. **`MatchAborted(HostLeft)` у клиента** → `ClientSession` поднимает `HostLeft` (подписаться в `ClientSession`, S02 шаг 5) →
   до получения финального снимка показать «The host left the match» и вернуться в меню. После получения снимка
   оставить финальную карту, закрыть сетевую сессию и сохранить локальный выход через меню. Хост при выходе после
   финала завершает отправку `MatchFinished` по §3.10 протокола.
   **`MatchAborted` с любой другой причиной у клиента в матче** (`Error`: `Abort` хоста S10b при ошибке восстановления,
   откат S11a) — показать её `Text` и вернуться в меню, как при `HostLeft` до финального снимка (`EndsWithSession = true`,
   `GameSession.ClearMatch`, `MultiplayerServices.Shutdown`). Без этого хост закрывает транспорт, клиент получает
   `ConnectionLost` и висит в «reconnecting…» (п.4). Правка плана 2026-12-02 (перепроверка S10b).
4. **Временное ожидание при обрыве (до S18b):**
   - клиент `ConnectionLost`: состояние **не** сбрасывать; показать «Connection lost — reconnecting…»; `Reconnect(resume)`
     каждые 5 с с `ResumeInfo { LastAppliedCanonSeq, ActiveLeaseId = myLease?.LeaseId, PendingSubmissionId = pending?.SubmissionId }`.
   - хост `MemberLost(peer)`: если это арендатор — `popupPanel.ShowForOther(player, "Connection lost — waiting")`; ждать без таймера.
   - хост `MemberReturned(peer, resume)`: если матч окончен → `MatchFinished` с финальным снимком (`TrySendFinished`, S11b), дальше ничего;
     если `resume.PendingSubmissionId != null` → ничего не слать (клиент повторит
     `TurnSubmitted`, журнал ответит); если `resume.ActiveLeaseId == активная аренда` → ничего не слать; иначе —
     `CanonUpdate(LastPublished)` и, если он арендатор, новая аренда (как отказ в S11a).
   - клиент после `Connected` повторно шлёт `pending` (если есть).
   Добавить строку в PROGRESS.md «Временное»: «Обрыв — ожидание без таймера и без замены на AI (S11c → S18b)».
   Образец (хост, `OnlineTurnCoordinator`):
   ```csharp
   private void OnMemberReturned(NetPeerId peer, ResumeInfo resume)
   {
       if (TrySendFinished(peer)) return;                                           // итог с финальным снимком (S11b)
       var player = NetMatchContext.PlayerOf(peer);
       var lease = journal.Active;
       bool isHolder = lease != null && lease.PlayerId == player?.PlayerId;
       if (resume.PendingSubmissionId != null) return;                              // ветка B: клиент повторит TurnSubmitted
       if (isHolder && resume.ActiveLeaseId == lease.LeaseId) return;                // ветка A: ход продолжается у клиента
       var last = MatchSnapshotService.LastPublished;
       if (last != null && resume.LastAppliedCanonSeq < last.CanonSeq)
           MultiplayerServices.Host.SendTo(peer, new CanonUpdate { Envelope = last.ToDto() });   // ветка C / отставший
       if (isHolder) RegrantLease(lease);                                            // новая аренда — тем же путём, что отказ (S11a)
   }
   ```
   Клиент:
   ```csharp
   private void OnConnectionLost()
   {
       popupPanel?.ShowForOther(NetMatchContext.LocalPlayer, "Connection lost — reconnecting…");
       reconnectAtMs = clock() + 5000;      // Update: если now >= reconnectAtMs → Client.Reconnect(CurrentResume()); reconnectAtMs += 5000
   }
   private ResumeInfo CurrentResume() => new ResumeInfo
   {
       LastAppliedCanonSeq = MatchSnapshotService.LastAppliedCanonSeq,
       ActiveLeaseId = myLease?.LeaseId, PendingSubmissionId = pending?.SubmissionId,
       ActiveEncounterIds = System.Array.Empty<string>(),     // заполнят S15b/S17b
   };
   ```
5. **Отладочные флаги** (`debugWatchAiTurns`, наблюдатель AI) в онлайне игнорируются (часть уже сделана в S11a шаг 2;
   проверить показ отладочной руки AI).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `ReconnectInterimTests.PendingSubmissionResentAfterReconnect` (Loopback) | клиент сдал ход, обрыв до `TurnAccepted`, `Reconnect` → тот же `TurnSubmitted` повторно; хост принял один раз |
| `…AliveLeaseNotOverwritten` | обрыв посреди хода (`ActiveLeaseId` совпадает) → хост не шлёт `CanonUpdate`/`LeaseGranted` |
| `…RestartedGetsCanonAndLease` | `resume` пустой у арендатора → `CanonUpdate` + новая `LeaseGranted` (после `OnRestoreCompleted` отката хоста, S11a `RegrantLease`) |
| `…ReturnAfterMatchFinished` | матч окончен финальной сдачей; возвращаются (а) не-арендатор с отставшим `LastAppliedCanonSeq`, (б) арендатор с пустым `resume` → каждому `MatchFinished` с тем же финальным снимком; `CanonUpdate` и `LeaseGranted` не отправлены |
UI-тестов нет.

## 6. Ожидаемый результат
Чат работает в матче; меню не ломает онлайн; обрыв клиента — ожидание и переподключение без потери хода.

## 7. Критерии приёмки
- [x] Тесты §5 зелёные (Unity EditMode: `ReconnectInterimTests` 7/7, `FinalTurnReconnectTests` 10/10).
- [x] Офлайн-меню работает как раньше (сохранение, выход): офлайн-ветки не изменены (`NetMatchContext.IsOnline` = false);
  полный EditMode без новых падений. Ручная проверка — владелец.
- [x] Офлайн-матч после захода в Multiplayer и возврата в меню — панели чата нет: скрытие по `!NetMatchContext.IsOnline`
  (сбрасывается `NetMatchContext.End`), не по `MultiplayerServices.IsInitialized`. Ручная проверка — владелец.

## 8. Ручная проверка (владелец)
Чат в матче в обе стороны, сворачивается в Overlay; Enter открывает чат (вне модальных окон); Save у клиента неактивна;
Exit клиента — остальные продолжают; Exit хоста — у клиентов «The host left the match». Выдернуть сеть у клиента посреди хода
на 20 с → после возврата ход продолжается с теми же действиями. Три игрока: у наблюдателя C выдернуть сеть, B побеждает взрывом
последней цитадели, вернуть сеть C → у C «B wins», ошибок канона в логе нет.

## 9. Стоп-условия
Нет способа модального подтверждения в меню без нового UI → стоп (спросить владельца о префабе).

## 10. Не делать
Таймер, паузу с кнопками хоста, замену на AI (S18a/b).

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] тесты - [x] PROGRESS.md
