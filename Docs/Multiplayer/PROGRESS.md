# Прогресс реализации мультиплеера

Агент обновляет **свою** строку в последнем коммите этапа. Статусы: `TODO` → `IN PROGRESS` → `REVIEW` (код готов, ждёт
ручной проверки/слияния владельцем) → `DONE` (слит в master). `BLOCKED` — с причиной в «Примечаниях». Этап можно начинать,
только если все этапы из «Зависит от» в статусе `DONE`.

| Этап | Название | Зависит от | Статус | Ветка | Коммит(ы) | Дата | ai-verify (compile / tests) | Unity EditMode | Ручная проверка владельцем | Примечания |
|---|---|---|---|---|---|---|---|---|---|---|
| S00 | Убрать конец хода по Enter | — | DONE | feature/mp-s00-enter-end-turn | 408e50e9 | 2026-11-30 | unity: 0 / 0 новых ошибок; fast 3454/3465, 0 регрессий | полный EditMode на master 07b88aea: 5095/5119, 0 регрессий к 7a3af0b6 (2 падения общие с базой) | сценарии §8 S00 (5 пунктов) | номера строк в §1 этапа поправлены; перепроверка снизу вверх/по горизонтали — чисто |
| S01 | Core: сериализация, кадр, сжатие, куски | — | DONE | feature/mp-s01-net-core | 1b358537 | 2026-11-30 | unity: 0 / 0 новых ошибок; fast 3470/3481, 0 регрессий, +17 тестов Net | batchmode: Net + MatchStateInventory 24/24, `Game.Net.Core.dll` собрана; полный EditMode на master 07b88aea: 5095/5119, 0 регрессий к 7a3af0b6 (2 падения общие с базой) | открыть проект, `Game.Net.Core` видна (§8) | уточнения контракта — в файле этапа перед §4; перепроверка снизу вверх/по горизонтали — чисто |
| S02 | Core: транспорт, сессия, платформа | S01 | DONE | feature/mp-s02-net-session | df9c0ae9, 4ab12f2f (+Docs 80b5c28d) | 2026-11-30 | unity: 0 / 0 новых ошибок; fast к 1f2dd9ca 3484/3495, 0 регрессий, +13 тестов | полный EditMode head 4ab12f2f: 5108/5132, база 1f2dd9ca: 5095/5119, 0 новых падений (2 общие с базой) | нет (§8: сеть без игры) | контракт: `ClientSession(…, buildHash)`, `NetPlatformRegistry` → `Wiring` в `MatchStateInventory` (ответ владельца); уточнения — в файле этапа перед §4; перепроверка снизу вверх/по горизонтали — чисто; мутации ловятся тестами |
| S03 | Dev-платформа (TCP, файловое лобби) | S02 | DONE | feature/mp-s03-dev-platform | 592b8ecf | 2026-11-30 | unity: 0 / 0 новых ошибок; fast 3501/3512, 0 регрессий, +17 (позже +2: итого 19 тестов Dev) | полный EditMode head 592b8ecf: 5127/5151, база (S02 head) 5108/5132, 0 новых падений (2 общие с базой); `Game.Net.Dev.dll` собрана | нет (§8: появится в S07) | сокетные тесты идут в ai-verify и Unity — `Extended` не нужен; порт хоста выбирает ОС (`DevNetPlatform` → порт 0, адрес — из файла лобби); `clockMs` обязан быть реальным временем (важно для S05 `nowMs`); уточнения — в файле этапа перед §4; перепроверка снизу вверх/по горизонтали — чисто |
| S04 | Steam-платформа (Steamworks.NET) | S02 | DONE | feature/mp-s04-steam, feature/mp-s04-recheck | a434c5df, 8cf70b80, 7f382cb3 (перепроверка) | 2026-11-30 | unity: 0 / 0 новых ошибок (модуль пуст без пакета); fast 3503/3514, 0 регрессий | полный EditMode с пакетом head 8cf70b80: 5127/5151, база S03 5127/5151, 0 новых падений (2 общие с базой); `Game.Net.Steam.dll` собрана с `STEAMWORKS_NET`, без ошибок и предупреждений; `MatchStateInventoryTests` зелёные | §8 (после S07, два ПК/аккаунта) — не запускалась | пакет `com.rlabrecque.steamworks.net` тег **2025.165.0** (Steamworks SDK 1.65), lock — hash ea51b029; статических полей в `Game.Net.Steam` нет (`initialized` — поле экземпляра `SteamBootstrap`); `SendBufferSize` = 2×`MaxBytes` (в плане опции `null`); `Assets/Editor/Build/` под `.gitignore` `[Bb]uild/` — файлы добавлены `git add -f`; уточнения — в файле этапа перед §4; перепроверка снизу вверх/по горизонтали — чисто |
| S05 | Мост, роли, маршрут Remote, профиль Dev | S03 | DONE | feature/mp-s05-game-bridge, feature/mp-s05-recheck | a7f8e273, 0f398afa, 89eec659 (+Docs), f6a52a70 (перепроверка) | 2026-11-30 | unity: 0 / 0 новых ошибок; fast к 0e622deb 3516/3528, 0 регрессий, +14 тестов (`DefaultIsPersistentDataPath` вне Unity не идёт — нужен движок) | полный EditMode head 89eec659: 5141/5165, база S04 5127/5151, 0 новых падений (2 общие с базой, тексты те же); тесты §5, `HotseatModelTests`, `HotseatTurnFlowTests`, `MatchStateInventoryTests` — 39/39 | §8: офлайн-матч, кампания, коллекция — профиль на месте (не запускалась) | ответы владельца: записи `ProfileStorage` → `Profile`, `MultiplayerServices` → `Wiring` (контракт этапа сам заводит эту статику); в `HotseatModelTests` два ассерта исключения для `RemoteHuman` заменены на `Remote`/`null`; `NetMatchContext` → `Wiring` без `Reset`; инициативу за удалённого человека сейчас никто не покупает (замечание для S13a/S13b); уточнения — в файле этапа перед §4; перепроверка снизу вверх/по горизонтали — чисто |
| S06 | Чат (ядро + панель) | S05 | DONE | feature/mp-s06-chat, feature/mp-s06-recheck | 384eba5c, b8c60588, 30740dc7, 1ddc56ac (перепроверка) | 2026-12-01 | unity: 0 / 0 новых ошибок; fast к 796a6213 3530/3543, 0 регрессий, +14 тестов (`UiSubmitKeysTests` вне Unity не идёт — нужен движок) | полный EditMode head 1ddc56ac: 5156/5180, база S05 5141/5165, 0 новых падений (2 общие с базой, тексты те же); Chat 14/14, `UiSubmitKeysTests` 1/1, `MatchStateInventoryTests` 7/7 | §8 (два экземпляра Dev, после сборки префаба и подключения в S07/S08) — не запускалась | перепроверка (решения владельца 2026-12-01): ядро — сборка `Game.Net.Chat`, Enter — только чат во всей игре (`UiSubmitKeys`); расхождений плана с кодом нет (правка 1a2b7941 уже внесла `MultiplayerServices`/`MatchStateInventory` в границы); сверх контракта: `ChatService.LocalPeer/IsHost/VisibleReset/Detach`, `ChatBridge.PostSystem/IsMuted/SetMuted` — в файле этапа перед §4; для S08: `Kick` → `MemberLeft` → строка «left», а шаг 4 S08 сам пишет «<name> joined», хотя её уже пишет `ChatService` (задвоение); для сборки: `UnreadBadge` гаснет с панелью без своего `CanvasGroup` (Ignore Parent Groups); перепроверка снизу вверх/по горизонтали — чисто; мутации ловятся тестами |
| S07 | Окно выбора лобби | S05, S06 | DONE | feature/mp-s07-lobby-browser, feature/mp-s07-recheck | 023b511b (refactor), 84b8b5c7, 50ce491f, d6ea8e16, 816311b4, c801e91c, dca362fa (перепроверки) (+Docs 50a5f0a0) | 2026-12-01 | unity: 0 / 0 новых ошибок; fast к fe1ef74b 3533/3553, 0 регрессий, +10 тестов (с `NetBuildInfo`/`ChatBridge` вне Unity не идут — нужен движок) | полный EditMode head dca362fa: 5166/5190, база S06 5156/5180, 0 новых падений (2 общие с базой, тексты те же); `LobbyControllerTests` 9/9, `NetBuildInfoTests` 1/1, `MatchStateInventoryTests` 7/7 | §8 (Dev: создание/поиск/фильтры/пароль; Steam: видимость, приглашения, запуск по приглашению) — не запускалась: окна в сцене собирает владелец (UI_Assembly §1) | ответы владельца до начала: `MultiplayerServices.EndSession()`, `internal Initialize(platform, launchLobbyId, tickRunner)`, приглашения во время игры — `InviteReceived` в меню / сообщение вне меню, без второго `Listen`, `LobbyController.Tick`, Back = `Leave`; тестов `GameSetup*` нет; ранняя инициализация и при `+connect_lobby`; сверх контракта — в файле этапа перед §4; для S08: число игроков в данных лобби не обновляется, потеря соединения после входа не обрабатывается; перепроверка снизу вверх/по горизонтали — чисто |
| S08 | Детальное окно лобби | S07 | DONE | feature/mp-s08-lobby-room | 1c6507b6 (refactor), ee6b68e3, 2698eca4, fd165f70, 944d81e7, 8c01d3ca (перепроверка) (+Docs 6708f23f, cb4d5697) | 2026-12-01 | unity: 0 / 0 новых ошибок; fast к a36f7c9e 3548/3579, 0 регрессий, +26 тестов (`LoadoutTransferTests`, `LobbyRoomControllerTests` вне Unity не идут — нужен движок) | полный EditMode head 8c01d3ca: 5192/5216, база S07 5166/5190, 0 новых падений (2 общие с базой, тексты те же); `LobbyRulesTests` 9/9, `LobbyRoomControllerTests` 8/8, `LoadoutTransferTests` 3/3, `PlayerSlotRulesTests` 6/6, `LobbyControllerTests` 9/9, `DevLobbyServiceTests` 8/8, `MatchStateInventoryTests` 7/7 | §8 и сценарий вехи M2 (три экземпляра Dev, DevTesting §4) — не запускалась: окна в сцене собирает владелец (UI_Assembly §2) | ответы владельца до начала: границы + `LobbyBrowserUI`/`MainMenuController`/`LobbyController`, платформа (видимость, лимит, приглашение, аватар), `HostSession.MaxMembers/SetPassword`, прощание из комнаты, потерянный освобождает слот, 4 слота, без дублей строк чата, `System.Random`, AI — только авторские колоды; сверх контракта — в файле этапа перед §4; Steam-часть (видимость, лимит, оверлей, аватар) автотестами не покрыта; перепроверка снизу вверх/по горизонтали — исправлены дубль `Fill`, устаревший комментарий `AttackTargetRef`, DevTesting/S04 |
| S09 | Запуск онлайн-матча, расстановка, без Библиотеки | S08 | DONE | feature/mp-s09-match-launch | 1eeb2c62 (refactor), 0f98aef4, 6e42b5b0, ba33fb2e, eb3e5ebe, 23c94c0e, d009ddfe, 5cbbda81 (перепроверка), a4d1f30f (+Docs 2bde257e) | 2026-12-02 | unity: 0 / 0 новых ошибок; fast к 13678d57: 8 «регрессий» `AiMissileStockTests` — от незакоммиченной правки владельца `CardCatalog_Neutral.asset` (в Unity на коммитах не падают), иных нет; +14 тестов | полный EditMode head a4d1f30f: 5206/5230, база S08 5192/5216, 0 новых падений (2 общие с базой, тексты те же); `OnlineEventPlanTests` 2/2, `MapGenerationDeterminismTests` 2/2, `TryPrepareOnlineMatchTests` 2/2, `OnlineRosterTests` 3/3, `SetupMessagesTests` 3/3, `LobbyRoomControllerTests` 10/10, `MatchResourcePlacementTests` 16/16, `MatchStateInventoryTests` 7/7 | §8 (Dev: 2 человека + AI, одна карта, расстановка по очереди, «Waiting for the host…», нет Библиотеки онлайн / есть офлайн) — не запускалась: нужен собранный UI комнаты (UI_Assembly §2) | ответы владельца до начала: границы + `MatchResourcePlacement`, `LobbyRoomController`, `NetMessages`, `PauseMessages.cs`; лаунчер с `GameConfig`; `ISetupAuthority.OnSetupReady`; попап ищет мост; вход после старта — `MaxMembers` + `state=ingame`; сверх контракта (`TryStart(Func)`, возвраты лаунчера, `OnPlacementDone/OnPlacementsFinished`) — в файле этапа перед §4; офлайн-план событий закреплён снимком из Unity до правки; перепроверка — клиент выходит по `HostLeft` во время расстановки, DevTesting |
| S10a | Снимок: фазы, перспектива, конверт, приём | S09 | DONE | feature/mp-s10a-snapshot, feature/mp-s10a-recheck | 49c60186 (refactor), db5983b0, fb3285d8 (+Docs e2e61e65), 84100318, a958c5d3, f2ded129 (перепроверка) | 2026-12-02 | unity: 0 / 0 новых ошибок; fast к 6f8dd708 3556/3613, 0 регрессий, +15 тестов (7 на нативной фикстуре вне Unity не идут — нужен движок) | полный EditMode fb3285d8: 5215/5250, база 6f8dd708 5200/5235, 0 новых падений (13 общих с базой, тексты те же: 8 `AiMissileStockTests.AuthoredMutagens…` после правки каталога владельцем и др.); `SnapshotEnvelopeTests` 5/5, `SnapshotPerspectiveTests` 2/2, `MatchSaveEligibilityTests` 4/4, `MatchSaveSchemaHashUnchangedTest` 1/1, `CanonMessagesTests` 3/3, `MatchSaveIntegrationTests` 48/48, `MatchRestorePreparationTests` 14/14, `MatchStateInventoryTests` 7/7 | §8: офлайн сохранение/загрузка как раньше — не запускалась | ответ владельца до начала: `Settled` запрещает и `AwaitingConfirmation`; `GameConfig` — из `GameTurnController.SaveConfiguration` (+ internal перегрузки для тестов); запись `MatchStateInventory` `MatchSnapshotService` → `Wiring`; фикстура вынесена в `MatchSaveTestWorld`; сверх контракта — в файле этапа перед §4; хеш схемы закреплён тестом; перепроверка снизу вверх/по горизонтали — чисто |
| S10b | Возобновление, право действовать, публикация канона | S10a | DONE | feature/mp-s10b-resume | 572c844a, d56c7506, cf3e2359, 4262454f (ответ владельца), 119c6f2a (refactor), 41224275 (+Docs) | 2026-12-02 | unity: 0 / 0 новых ошибок; fast к be085050 3561/3634, 0 регрессий, +5 тестов (остальные 16 новых на движке — только Unity) | полный EditMode 41224275: 5236/5271, база be085050 5215/5250, 0 новых падений (13 общих с базой, тексты те же); `ResumeOnlineTests` 6/6, `CoordinatorLifetimeTests` 4/4, `RestoreFailureTests` 2/2, `ClientRestoreFailureTests` 5/5, `HostCanonRequestTests` 3/3, `MatchRestoreIntegrationTests` 7/7 (+`OnRestoreCompletedAfterMarkRunning`), `MatchSaveIntegrationTests` 48/48, `SnapshotEnvelopeTests` 5/5, `SnapshotPerspectiveTests` 2/2, `MatchSaveSchemaHashUnchangedTest` 1/1, `MatchStateInventoryTests` 7/7 | §8 (Dev, хост + клиент, три машины, `mp.debug.failNextRestore`) — не запускалась: нужен собранный UI комнаты; ход удалённого человека у хоста до S11a бросает `NotSupportedException` | ответы владельца по ходу: `EndApply(false)` тоже возвращает `EndsWithSession = true`; `CanonRequest` после отказа — один раз на номер; ошибка до загрузки сцены без авторитета — `FailReconstruction` + `MainMenu`; фикстура `MatchSaveTestWorld.AddLocalViewerForRemoteTurn` возобновляет мир до перевода человека в Remote; сверх контракта — в файле этапа перед §4; перепроверка — дубль `FindPlayer` (S09) убран, S12 шаг 4 (откат без throw), DevTesting §6 |
| S11a | Аренда хода: выдача, сдача, принятие | S10b | DONE | feature/mp-s11a-lease | 14f72250 (ответы владельца), f8833620, ef4e5054, 36c970de (refactor), +Docs, 50527095 (перепроверка) | 2026-12-03 | unity: 0 / 0 новых ошибок; fast к db6f01af 3575/3675, 0 регрессий (`HostCanonRequestTests.OnlyTheHostsOwnHumanTurnPublishes` переименован в `AnAiTurnPublishesNothing`), +14 проходящих (остальные новые — на движке, только Unity) | полный EditMode после перепроверки 50527095: 5278/5313, 0 новых падений (13 общих с базой, тексты те же); до неё ef4e5054: 5275/5312, база 49aeb288 5237/5272; 13 общих с базой падений (тексты те же) + 2 средовых (`AuthoredContentValidationTests.BuildGraphValidatesCurrentAuthoredData`, `DeckCollectionTests.AuthoredCatalogsHaveStableUniqueKeysAndCompatibleStarters`: «Missing runtime asset catalog» в worktree, падают и на db6f01af там же); после refactor 36c970de фильтр 60 тестов: 59/60 (провал — известный `HotseatTurnFlowTests.FinishWaitsForOpenOverlay…` базы); `TurnSubmissionIdempotencyTests` 18/18, `ClientLeaseTests` 6/6, `OnEndTurnOnlineTests` 3/3, `TurnLeaseRulesTests` 7/7, `LeaseJournalTests` 3/3, `PlayerControlRulesTests` 3/3, `ClientRestoreFailureTests` 6/6, `ResumeOnlineTests` 6/6, `HostCanonRequestTests` 3/3, `CoordinatorLifetimeTests` 4/4, `MatchSaveIntegrationTests` 51/51, `MatchRestoreIntegrationTests` 8/8, `MatchSaveSchemaHashUnchangedTest` 1/1 | §8 (Dev, хост A + клиент B + AI, 3 раунда, `mp.debug.failNextRestore`) — не запускалась: нужен собранный UI комнаты и две машины | ответы владельца: две развилки `IsHuman` вне таблицы — «О»; `OnTurnStarted` — после выдачи аренды; проверка сдачи — `TryAccept` (не `Decode`), номер резервируется до проверки; снимки координатора — `IMatchSnapshots`/`SceneMatchSnapshots` (S12 меняет `Apply`); `LeaseRecord.PlayerIds`; перепроверка — общие `TurnTestKit.TurnState` и `OnlineTurnTestKit.FailRestore` |
| S11b | Выбывание, финальная сдача, итог и финальная карта | S11a | DONE | feature/mp-s11b-result | 40344db5 (ответы владельца), cac248f5 (refactor), a31fa9ed, 8f9061c0, afe3c4c7, +Docs, 8498681b + 2ecdafc9 (перепроверка) | 2026-12-03 | unity: 0 / 0 новых ошибок; fast к eca99c1a 3579/3707, 0 регрессий, +4 проходящих (`TurnLeaseRulesTests` Final; остальные новые — на движке, только Unity) | полный EditMode после перепроверки 2ecdafc9: 5307/5344, 0 новых падений кода (13 общих с базой, тексты те же; 2 средовых в worktree); до неё 8f9061c0: 5306/5344, база 50527095 5278/5313; 13 общих с базой падений (тексты те же) + 2 средовых в worktree (`AuthoredContentValidationTests.BuildGraphValidatesCurrentAuthoredData`, `DeckCollectionTests.AuthoredCatalogs…`: «Missing runtime asset catalog», как в S11a) + `FinalTurnEndToEndTests` (тест без `MatchId`, исправлен afe3c4c7; фильтр 19 тестов: 18/19, провал — известный `HotseatTurnFlowTests.FinishWaitsForOpenOverlay…` базы); `FinalSubmissionValidationTests` 6/6, `FinalReviewValidationTests` 5/5, `FinalReviewApplyTests` 1/1, `FinalReviewExitTests` 1/1, `FinalTurnReconnectTests` 9/9, `RemoteEliminationTests` 5/5, `FinalTurnEndToEndTests` 1/1, `TurnLeaseRulesTests` 10/10, `HotseatTurnFlowTests` 3/4 (как база) | §8 (Dev, хост A + клиент B (+AI): победа клиента ракетой/бомбой, победа хоста/AI, переподключение проигравшего, выход хоста после доставки, выбывание одного из трёх) — не запускалась: нужен собранный UI комнаты и две машины | ответы владельца до шагов: границы расширены (`GameSession.Restore`, `GameTurnState`, `MatchSaveEligibility`, `MatchSaveApplication`, `NetMessages`); выбывший арендатор при ≥ 2 живых — автосдача `Final`; `MatchFinished` отправляется из `PresentFinishedMatch` (устойчивая граница), не из восстановления; уточнения реализации — в файле этапа перед §4; перепроверка — две копии `PrepareScene` в тестах → `NativeMatchTestWorld` |
| S11c | Чат и меню в матче, временное ожидание обрыва | S11a, S11b | DONE | feature/mp-s11c-chat-menu | af6980fc, 3db2cf42, 95634e28, ee5a2a61 (refactor), 9f5498f2 (перепроверка), +Docs, 659fe9e9 + e8f722f7 (refactor) + 53fe2d13 (перепроверка 2) | 2026-12-03 | unity: 0 / 0 новых ошибок; fast к b7f16bda 3580/3718, 0 регрессий, +1 проходящий (`SessionHeartbeatTests.MatchAbortedHostLeftIsHostLeft`; без исправления падает); остальные новые — на движке (`Debug.Log`), только Unity | полный EditMode после перепроверки 2 53fe2d13: 5321/5356, 0 новых падений, `ReconnectInterimTests` 8/8; до неё ee5a2a61: 5320/5355, база 2ecdafc9 5307/5344, 0 новых падений (13 общих с базой, тексты те же; 2 средовых `AuthoredContentValidationTests…`, `DeckCollectionTests.AuthoredCatalogs…` прошли); `ReconnectInterimTests` 7/7, `FinalTurnReconnectTests` 10/10, `FinalReviewExitTests` 3/3, `SessionHeartbeatTests` 7/7, `TurnSubmissionIdempotencyTests` 19/19, `ClientLeaseTests` 6/6. | §8 (чат в обе стороны, Save/Load неактивны онлайн, Exit клиента/хоста, обрыв клиента 20 с посреди хода, возврат наблюдателя после конца матча) — не запускалась: нужен объект чата в HUD (ставит владелец) | ответы владельца: выход онлайн — двойное нажатие Exit («Leave match?»), Save/Load онлайн неактивны без подсказки, `MatchAborted(HostLeft)` в `ClientSession`; `ReturnAfterMatchFinished` — в `FinalTurnReconnectTests`; уточнения и перепроверка 2 — в файле этапа перед §4; слит в master и отправлен (push по команде владельца) |
| S12 | Применение снимка без перезагрузки | S11a | DONE | feature/mp-s12-inplace-apply | 82f61f68 (ответ владельца), 6bb45794, 855008e4 (refactor), 82f499a3 (refactor), bb7c6daf, 8fe66d0e, +Docs, c815d576 (refactor, перепроверка), 4927ce8b (перепроверка) | 2026-12-03 | unity: 0 / 0 новых ошибок; fast к 2d64e6c7 3583/3729, 0 регрессий, +3 проходящих (`InPlaceApplyRulesTests`); остальные новые — на движке, только Unity | полный EditMode после перепроверки 4927ce8b: 5332/5367, 0 новых падений (13 общих, тексты те же), `InPlaceApplyTests.ErrorAfterTheCompletedRestoreKeepsTheWorld` без исправления падает; до неё 8fe66d0e: 5331/5366, база s11c-final 5322/5357, 0 новых падений (13 общих, тексты те же); `InPlaceApplyTests` 3/3 (`InPlaceApplyRestoresTheSameWorld`, `FallbackRedecodes`, `HostRollbackInPlaceAndFallback`), `FinalSubmissionApplyPathsTests` 2/2, `InPlaceApplyRulesTests` 3/3, `ReconnectInterimTests` 9/9 (+`EndDuringAnInPlaceApplyWaitsForIt`: без защиты в `TryEnd` падает), `MatchStateInventoryTests` 7/7 | §7 п.1 (команда `Tools/Multiplayer/Verify In-Place Apply`), §7 п.3 (замеры шага 1: малая/огромная карта, 2 и 4 игрока — `[MP] apply-by-reload` / `apply-in-place`), §8 — не запускались: нужен онлайн-матч в Play Mode / development-сборке (владелец) | ответ владельца: корни `PlayerRoot` отдаёт реестр (`PlayerRootRegistry.Roots`), применение на месте уничтожает их само; отклонения от плана и сдвиги строк — в файле этапа («Сверка с кодом при выполнении»); `DevTesting.md` — строки лога S12, `mp.debug.reloadApply` |
| S13a | Единый маршрут решений, модели вида (без сети) | S11a | DONE | feature/mp-s13a-decision-routing | 577717d9, 2800f44d, adedab52, 585b3d40 (refactor), 60c27beb, 73299043, 16a3b382 (+Docs), 1ee1acac (refactor, перепроверка), a31d29cd (.meta), +PROGRESS, 285d3f57 (refactor, перепроверка 2) | 2026-12-04 | unity: 0 / 0 новых ошибок; fast к c02583e3 3590/3739, 0 регрессий, +7 проходящих (`DecideRoutingTests` 6, `AaChoiceViewTests` 1); `InitiativePurchaseParityTests` 2 — на движке, только Unity | полный EditMode после перепроверки 2 285d3f57: 5341/5376, 0 новых падений (13 общих, тексты те же), фильтр затронутых классов 1012/1027 (1 общее падение); до неё 1ee1acac: 5341/5376, база s12-recheck 5332/5367, 0 новых падений (13 общих, тексты те же); новые 9/9 проходят; фильтр (ПВО/авиация/хотсит/инициатива/применение на месте/`MatchStateInventoryTests`) 262/263 — единственное падение общее с базой (`HotseatTurnFlowTests.FinishWaitsForOpenOverlay…`) | §8 не запускалась (владелец): офлайн ПВО-попап (портреты, текст) и покупка инициативы; хотсит — шторки ПВО и покупки по очереди; сброс попапа инициативы при применении снимка на месте — только онлайн, без автотеста (правило «без UI-тестов») | ответы владельца 2026-12-04: `Decide(…, returnScreen = true)` — хотсит-покупки без возврата экрана; `TurnOrderPopupUI.Hide` из `GameTurnController.HideTurnPresentation`; формулы ведомости взносов вынесены из `PlayerRoot` в `InitiativeRules`; отклонения и сдвиги строк — в файле этапа («Сверка с кодом при выполнении»); push не выполнялся |
| S13b | Удалённые решения (ПВО, инициатива) | S13a | DONE | feature/mp-s13b-remote-decisions | ed5ca128 (+Docs), d5885ea9, 90dc5331, 4603c012, cf2ae969 (refactor), 104f773d, e4cbda46 (перепроверка), +PROGRESS | 2026-12-04 | unity: 0 / 0 новых ошибок; fast к 62ffe581 3596/3759, 0 регрессий (8 «пропавших» — тесты Fate, переименованные в Luck после базы), +5 проходящих вне Unity; остальные новые используют `Debug.Log` — только Unity | полный EditMode cf2ae969: 5358/5396, база s13a-recheck 5341/5376; 13 общих падений (тексты те же), `LostOwnerDecidedByTheAiAtOnce` — исправлен (104f773d, фильтр 30/30), `AuthoredContentValidation…BuildGraph…` и `DeckCollection…AuthoredCatalogs…` — среда worktree (копия Library: «Missing runtime asset catalog»), на 62ffe581 в том же worktree падают так же; новые 18/18 | §8 не запускалась (владелец): Dev A/B — ПВО у B поверх карты, «Attack» → выстрел у A; начало раунда — покупка A и B одновременно, бросок после обоих; B молчит 60 с → AI; строка ожидания (`PopupPanelUI`) не перекрыта попапом; окно решения выше просмотра армии | ответы владельца 2026-12-04: границы (+`ITurnAuthority`, `OnlineTurnCoordinator`, `NetMatchContext`, поиск попапов по сцене), `NotifyPlayer` делегатом в `TurnOrderPopupUI.Show` (стоп §9), устаревание без аренды — фаза контекста = фаза хоста, `DecisionArbiter(…, peerOf)` + `Opened`; §1 строки 690–720 → 812–835; отклонения — в файле этапа; push не выполнялся |
| S14a | Лента: источник и фильтр тумана | S11a | DONE | feature/mp-s14a-feed-producer | 2e32b6d8 (+Docs), c51ccba1 (refactor), 2faa0da5, caee88c5 (refactor), 0420740b (перепроверка), 4fa36551, deefa49c (refactor перепроверки), 0ceadbf0 (перепроверка), +Docs | 2026-12-04 | unity: 0 / 0 новых ошибок; fast к d33121ed 3637/3802, 0 регрессий, +41 проходящих вне Unity (`TurnFeedRelayTests.OnlyTheLeaseHolder…` пишет в `Debug.Log` — только Unity); паритет `ArmyVisibilityParityTests`/`DepartureObservationTests` 32/32 и до выноса (на старом коде), и после | полный EditMode 0ceadbf0: 5404/5439 к базе 4fa36551 5402/5437 (до неё ui-style-base b1758bca 5366/5401); 13 общих падений (тексты те же), новых нет; новые 38/38 (Relay 2, Producer 9, Filter 8, Codec 2, Parity 9, Departure 6, + `AviationCombatOperationTests.StrikeEvents…` 2) | §8 не запускалась (владелец): debug-сборка, Dev A/B — во время хода A в логе `[MP] feed → <viewer>: <n> events`, события только из гексов, видимых зрителю; на экране зрителя ничего не меняется (S14b) | ответы владельца 2026-12-04: внешний вид — временная замороженная копия живого маркера; удары — `AviationCombatOperation.AnyStrikeCompleted` (обычная атака, оба пути) + `ExplosionAttack.Exploded`; `OnlineTurnCoordinator` владеет продюсером (как решениями) и пересылает пакеты; начало/итог боя — существующие события `BattleEngine`; отклонения — в файле этапа; push не выполнялся |
| S14b | Лента: показ у зрителя | S14a | IN PROGRESS | feature/mp-s14b-feed-presenter | | 2026-12-04 | | | | |
| S15a | Единый ввод испытания (без сети) | S11a | TODO | | | | | | | |
| S15b | Испытание по сети | S15a, S13b | TODO | | | | | | | |
| S16 | Единый ввод наземного боя (без сети) | S15a | TODO | | | | | | | |
| S17a | Отсоединённый бой, `IBattleWorld` | S16 | TODO | | | | | | | |
| S17b | Наземный бой по сети | S17a, S15b | TODO | | | | | | | |
| S18a | Таймер хода | S11b | TODO | | | | | | | |
| S18b | Отключения, пауза, переподключение, замена AI | S18a, S11c, S13b, S15b, S17b | TODO | | | | | | | |
| S19 | MP-сохранения и продолжение | S18b | TODO | | | | | | | |
| S20 | Конец матча, награды, полировка, релиз | S12, S14b, S19 | TODO | | | | | | | |

## Временное поведение (снимается указанным этапом)
| Временное | Введено | Снимается | Статус |
|---|---|---|---|
| Решения удалённого человека: ПВО — политика AI (`SuggestedFire`); инициатива — не покупается (0 жетонов: `InitiativeCoordinatorV2` покупает только за `!IsHuman`) | S05 | S13b | снято (S13b): ПВО и покупку инициативы решает владелец на своей машине (`RemoteDecisionChannel`, арбитр — хост); таймаут 60 с — политика AI; за удалённого человека AI по-прежнему не покупает |
| Сторону удалённого человека в испытании ведёт AI | S11a | S15b | действует (введено S11a) |
| Сторону удалённого человека в наземном бою ведёт AI | S11a | S17b | действует (введено S11a) |
| Снимок применяется перезагрузкой сцены | S10b | S12 | снято (S12): снимок применяется в открытой сцене (`MatchSnapshotApplier`); перезагрузка — откат (занятая сцена, другая карта, сбой после сброса) и режим `mp.debug.reloadApply` = `1` |
| Наблюдатель видит только итог хода (без ленты) | S11a | S14b | действует (введено S11a) |
| Лента собирается и доходит до адресата, но не показывается; пакет для игрока хоста хост отбрасывает (`OnlineTurnCoordinator.OnFeedBatch`), клиент `FeedBatch` не подписывает | S14a | S14b | действует (введено S14a) |
| Обрыв — ожидание без таймера и без замены на AI | S11c | S18b | действует (введено S11c): клиент переподключается каждые 5 с; хост ждёт арендатора без таймера; отказ хоста в возврате (`Rejected`) — только ошибка в логе; ушедший через меню клиент — его ход ждут без таймера |
| Владелец решения `Lost` → сразу политика AI | S13b | S18b | действует (введено S13b): `RemoteDecisionChannel` закрывает его открытые решения `TimedOut` при `MemberLost` и при `Open`, если владелец не подключён |
| Запрос решения, отправленный клиентом до обрыва, не повторяется после переподключения: операция ждёт до закрытия хостом (таймаут 60 с идёт только у хоста, если запрос до него дошёл) | S13b | S18b | действует (введено S13b) |
| Онлайн-награды не выдаются | S11b | S20 | действует (введено S11b): офлайн-награды онлайн не публикуются (`PublishOutcome` при `LocalSeat.IsOnline`) |
| Клиент после расстановки ждёт канон хоста («Waiting for the host…»): без руки, панелей, меню игры и ввода на карте; выйти можно только закрыв игру | S09 | S10b | снято (S10b): первый `CanonUpdate` хоста заменяет черновик перезагрузкой |
| Обрыв (`Lost`) во время расстановки — хост ждёт без таймаута (уход `MemberLeft` и `HostLeft` прерывают запуск) | S09 | S18b | |
| Сбой шага расстановки исключением возвращает в меню, но сетевую сессию не закрывает (её закрывает следующий вход в Multiplayer) | S09 | S11c | снято (после S11c, решение владельца 2026-12-03): `ISetupAuthority.TryAbortLaunch` — онлайн хост сообщает всем `MatchAborted(Error)`, клиент прощается, сессия и лобби закрываются; все сбои шагов идут через `CitadelSetupController.FailLaunchStep` |

## Ответы владельца на открытые вопросы (README §1)
| # | Ответ | Дата |
|---|---|---|
| Q1 | | |
| Q2 | | |
| Q3 | | |
| Q4 | | |
| Q5 | Публичные лобби оставить (→ MP-D11) | 2026-11-30 |
| Q6 | Событие «Библиотека» исключить из мультиплеера (→ MP-D12) | 2026-11-30 |

## Журнал (кратко, новые сверху)

- 2026-12-04 — S14a: лента хода — источник и фильтр тумана (только данные). Вынос без смены поведения (паритет-тесты до/после): `ArmyVisibility.CanSee` (правило живого маркера из `HexSelectionController.VisibleForLayout`) и `DepartureObservation.Compute` (список свидетелей `CaptureDeparture`). `FeedMessages` (80: `FeedBatch`, `FeedEventDto`, `FeedEventKind`/`ArmyGoneReason`/`StrikeKind`), `TurnFeedFilter` (шаг, удар, бой, удаление, постройка), `TurnFeedProducer` (подписки на мир, «видел до» по зрителю, склейка пути, пакет раз в 100 мс, сброс в конце хода; внешний вид — замороженная копия маркера через `MatchPresentationCodec.CaptureVisual`, теперь `internal`). Координатор: клиент кормит ленту от восстановления мира аренды до сдачи, хост — свои, AI и нейтральный ходы (стоп до канона следующего хода), хост пересылает пакеты держателя аренды. Новые статические события `AviationCombatOperation.AnyStrikeCompleted`, `ExplosionAttack.Exploded`. Перепроверка: бомба с самолёта давала два удара (Air + Bomb) — событие операции только для обычной атаки; `OnlineTurnTestKit.Record` подписывает `FeedBatch`; дубль `DestroyTemporary` → `UnityObjectLifetime.Destroy`.
- 2026-12-04 — S14a, перепроверка снизу вверх и по горизонтали. Refactor без смены поведения: общие `NetWriter.WriteArray`/`NetReader.ReadArray` для всех массивов сообщений (строки, ростер, чат, гексы, лобби, лента), `NetHex` (`HexCoord` ↔ `HexDto`, был в двух местах), `ArmyVisibility.HasMarker` (правило «у армии свой маркер» из карты и `ObservedEnemyArmiesAt`), `MatchPresentationCodec.CaptureLiveAppearance` (снимок живого маркера в кодеке, `CaptureVisual` снова private), тестовый `ArmyTestKit`. Исправления ленты: пустые оболочки армий не дают `ArmyGone`; потеря/возврат обзора зрителя (`VisionSystem.VisibilityChanged`) даёт `ArmyGone(LeftView)`/`ArmyAppeared`; взрыв идёт с гекса пусковой армии.
- 2026-12-04 — S13b, перепроверка снизу вверх и по горизонтали: применение взносов перенесено из UI в
  `PlayerRoot.TryPurchaseInitiativeContributions` (откат при отказе); окно покупки владельца переиспользует
  `ShowBuyPanelAndWaitContinue` (дубль снят); попап владельца, закрытый не хостом (сброс сцены, выход), сообщается каналу
  (`dismissed`), следующий запрос показывается в `Tick`; строка ожидания решения идёт через координатор и не перекрывает
  строку переподключения/ожидания выпавшего арендатора, картина хода после неё — одна `ShowTurnPicture` (и для `OnConnected`);
  перевод исхода — в `DecisionPayloads.FromWire`; `OnMemberLost` координатора — по `PlayerIdOf`; тесты: общие
  `TurnTestKit.Player`, `SessionTestKit.RoundTrip` (снято 4+3 копии и ручные в Chat/Lobby), паритет покупки — от
  `InitiativeDraftOf`, новый `DismissedPopupShowsTheNextAndTheHostTimesOut`; S18b — ссылка на `RemoteDecisionChannel`.
- 2026-12-04 — S13b: решения вне своего хода принимает владелец на своей машине. `DecisionMessages` (70–73), `DecisionPayloads` (вид ПВО,
  bool, черновик инициативы, взносы; перевод `Game.Core.DecisionKind` ↔ байт), `DecisionArbiter` (хост: одно закрытие, устаревание —
  аренда+раунд под арендой, фаза+раунд вне её; таймаут 60 с по часам хоста), `RemoteDecisionChannel` (запрашивающий — только
  `DecisionClosed`, строка ожидания, отзыв по `cancelled()` и из `Tick`; владелец — модальный попап, ответ, закрытие без применения;
  владелец `Lost` → `TimedOut` сразу, до S18b). Ветка `Remote` в `Decide`: Answered → выбор, TimedOut/OwnerReplacedByAi → AI,
  Cancelled → ничего. Покупка инициативы: удалённые люди параллельно, бросок после последнего, `ApplyContributions` через `PlayerRoot`
  с откатом и `NotifyPlayer`. Перепроверка: закрытие решений обрывавшегося владельца искало объект игрока в мире (→ `PlayerIdOf`),
  три копии «пир хоста = место 0» → `HostSession.HostPeer`, устаревшие комментарии, `Protocol.md` §3.5. ai-verify 0 регрессий;
  Unity EditMode 5358/5396, 0 новых падений кода.

- 2026-12-04 — перепроверка S13a снизу вверх и по горизонтали (по команде владельца). Исправлено: десять тестовых файлов держали
  одинаковые копии «прогнать корутину до конца», тесты роутера брали помощник модуля AI — один `TestRoutines.Drain` (Core тестов),
  копии с ограничителями/проверками/`Dispose` оставлены; помощник внесён в `_TEMPLATE.md`. Проверено без изменений: `SpriteKey`
  в `AaChoiceView` (манифест содержит весь арт контента, сейв уже ключует арт каждого юнита/здания, в т.ч. зенитчика здания),
  все читатели состояния инициативы (AI-координатор, `TurnOrderResolver`, восстановление) — через `PlayerRoot`/`InitiativeRules`,
  `PlayerControlRules.IsDecidedHere` не дублирует `Route` (другой вопрос), порядок `HideTurnPresentation` (шторка скрыта до
  `TurnOrderPopupUI.Hide`). ai-verify 0 регрессий; Unity EditMode 5341/5376, 0 новых падений.

- 2026-12-04 — S13a: одно решение — один путь: `PlayerDecisionRouter.Decide` (AI / свой экран / шторка хотсита; Remote — политика AI
  до S13b), `DecisionKind` в `Game.Core`. Отмена (`cancelled()`) — без `onChoice` и без новой шторки. ПВО: попап показывает
  `AaChoiceView` (имена, ключи спрайтов манифеста, портрет с фильтром стелса); ручные `TakeScreenFor` убраны из ветки ПВО и из
  `HotseatPurchases`. Инициатива: панель и строки работают через `IInitiativePurchase` (`PlayerRootInitiativePurchase`,
  `DraftInitiativePurchase` для S13b), формулы ведомости — в `InitiativeRules`; хотсит-покупки — `Decide(…, returnScreen: false)`,
  отмена — `MatchDecision`; `TurnOrderPopupUI.Hide` при сбросе S12 отпускает старый `PlayerRoot`. Перепроверка: дубли кнопок
  Roll/Continue и тестовой шторки, устаревшие комментарии (`AaChoicePopupUI`, `IRemoteDecisionChannel`), ссылка S13b на
  `Game.Core.DecisionKind`. ai-verify 0 регрессий; Unity EditMode 5341/5376, 0 новых падений.

- 2026-12-03 — перепроверка S12 снизу вверх и по горизонтали (по команде владельца). Исправлено: панель ресурсов держала
  уничтоженный `PlayerRoot` (ресурсы и номер раунда замирали после применения на месте) — сброс руки скрывает её с панелью,
  `Show` привязывает новый корень через `OnEnable`; ошибка слушателя после завершённого восстановления вела к лишней
  перезагрузке (повторное завершение) — теперь мир остаётся; источник проверяется (`ValidateRestore`) до сброса сцены;
  строка активности AI в баннере чужого хода сбрасывается с ходом. Дубли: `UnityObjectLifetime.Remove` (6 мест, в т.ч.
  старые), `MatchSaveEligibility.WorkInProgress` (правило сохранения и применения на месте),
  `MatchSnapshotService.TryAcceptForApply`; `OnRejected`/`ReportFailure`/`SceneConfiguration` снова `private`; комментарии
  «только перезагрузка» исправлены. Проверено без изменений: все места вызова применения в координаторе выставляют состояние
  до вызова; `ArmyRadioChatter`, туман, погода, рост карты, первый канон клиента (перезагрузкой — матч не запущен), шторка.
  ai-verify 0 регрессий; Unity EditMode 5332/5367, 0 новых падений.

- 2026-12-03 — S12: снимок (канон, сдача хода, откат хоста, финальная карта) применяется в открытой сцене без загрузочного
  экрана: компоненты сцены сбрасываются в фиксированном порядке (`IMatchSceneReset`), состояние матча — через
  `GameSession.InitializeWorld` после `TryPrepareRestore` (как при загрузке), старые `PlayerRoot` уничтожаются (ответ владельца:
  корни отдаёт `PlayerRootRegistry`), мир строит общий `MatchRestoreCoordinator.RestoreInto`. Камера, чат (панель остаётся
  привязанной — загрузки нет), HUD и туман не трогаются; `Attach` координатора сбрасывает строки обрыва и на месте;
  `EndsWithSession` — через те же `BeginApply`/`EndApply`; `TryEnd` ждёт применения на месте, как загрузки. Бой, движение,
  открытое решение, другая карта или сбой после сброса — откат на перезагрузку, которая декодирует конверт заново с тем же
  режимом и флагом. Рефакторы: `RestoreInto`, один помощник уничтожения и один сброс на модуль карты. Проверки: ai-verify
  0 регрессий; Unity EditMode 5331/5366, 0 новых падений. Замеры шага 1 и команда шага 6 — за владельцем (нужен онлайн-матч).
  Слит в master без push.

- 2026-12-03 — снята строка «Временное» S09 «Сбой шага расстановки…» (вариант владельца): `ISetupAuthority.TryAbortLaunch`,
  все сбои шагов расстановки через `CitadelSetupController.FailLaunchStep`; онлайн — `MatchAborted(Error)` от хоста,
  прощание клиента, закрытие сессии и лобби, затем меню с ошибкой; работает и после `OnPlacementsFinished` (упавший
  первый ход хоста). Тест `OnlineRosterTests.FailedSetupStepStopsTheLaunchForEveryone` (без исправления падает).
  Проверки: Unity EditMode 5322/5357, 0 новых падений к 53fe2d13 (13 общих); fast к bb9c770e 0 регрессий. Подробности — в файле S11c
  перед §4. Вместе с этим в master — правки владельца: объект чата в HUD (`Game.unity`), `Panel_Battle.png`.

- 2026-12-03 — перепроверка S11c снизу вверх и по горизонтали (по команде владельца): уход хоста во время перезагрузки
  ради канона терялся (шторка отбрасывала второй запрос сцены) — выход ждёт загрузку; строка обрыва у наблюдателя
  называла его самого; возврат отвалившегося арендатора после смены хода перерисовывал попап устаревшей строкой.
  Дубли: `HostStoppedText`, `MatchSceneAssembly.EndWithMessage`, `EndSessionAndLeaveLobby(leaving)`. ai-verify
  0 регрессий; Unity EditMode 5321/5356, 0 новых падений. Слит в master и отправлен. Следующий — S12.

- 2026-12-03 — S11c: чат матча (канал `Match` с `MatchStart`, панель сцены `Game` привязывается при каждой загрузке,
  офлайн скрыта); меню онлайн — Save/Load неактивны, Exit с двойным нажатием, выход клиента — `Disconnect`, хоста —
  `MatchAborted(HostLeft)`, затем `Shutdown`; меню не держит матч онлайн. `ClientSession`: `MatchAborted(HostLeft)` →
  `HostLeft`. Клиент: уход хоста / `MatchAborted(Error)` до итога — причина и главное меню, после итога — финальная карта
  остаётся; обрыв — состояние сохраняется, `Reconnect` каждые 5 с с `ResumeInfo`, повтор `pending`. Хост: ожидание
  арендатора, `MemberReturned` — сначала итог матча, затем ветки B, A, C (`RegrantWhenIdle` общий с `CanonRequest`).
  Refactor: `LeaveSession` для `Abort`, выхода через меню и конца от хоста. Перепроверка: смена канала при загрузке сцены
  стирала первые строки матча у клиента — перенесена в `OnMatchStart`. ai-verify 0 регрессий; Unity EditMode 5320/5355,
  0 новых падений. Слит в master (без push). Следующий — по `ROADMAP.md`.

- 2026-12-03 — перепроверка S11b снизу вверх и по горизонтали: ошибок поведения нет; дубли сведены без смены поведения
  (`GameTurnState.ValidateTurn`, `Survivors`, `PresentRestoredWorld`/`OnlineViewer` — со старой копией офлайн/онлайн,
  `MatchSnapshotService.TryDecode`/`PrepareAndReload`, `HandInValidation`; тесты — `TurnFlowGlobals`, `TurnTestKit.SetMatchId`,
  `OnlineTurnTestKit.Record/Of`, старые копии в хотсит-/движенческих/S11a-тестах); `FinalReviewApplyTests` проверяет
  `FinalResult`. Protocol §3.4 п. 6/§3.9 и S20 шаг 1 приведены к коду. ai-verify 0 регрессий; Unity EditMode 5307/5344,
  0 новых падений кода. Слит в master и отправлен (push по команде владельца). Следующий — S11c.
- 2026-12-03 — S11b готов: выбывание разделено на мир (`ApplyElimination`) и объявление (`ConcludeElimination`, хост рассылает
  `PlayerEliminated`); клиент-арендатор при конце матча у себя или собственном выбывании закрывает команды и сдаёт ход сам
  (`TurnSubmitted.Final`, режим `FinalTurnSubmission`); хост принимает его без канона (`AcceptedCanonSeq = 0`), заканчивает матч и
  с устойчивой границы рассылает один `MatchFinished` с финальной картой (`FinalReview`: без действующего, 0/1 живых, победа AI,
  ничья); возврат и `CanonRequest` после конца получают тот же итог (`TrySendFinished`). Клиент применяет карту один раз
  (`ResumeFinished`, без хода), повтор — только после ошибки. Офлайн/хотсит без изменений; формат сейва и хеш не менялись.
  ai-verify 0 ошибок, 0 регрессий; Unity EditMode 5306/5344, 0 новых падений кода. Слит в master (без push). Следующий — S11c.
- 2026-12-03 — S11b начат (`feature/mp-s11b-result`). Ответы владельца до шагов (ROADMAP §4): в границы добавлены
  `GameSession.Restore`, `GameTurnState`, `MatchSaveEligibility`, `MatchSaveApplication.CaptureScene` (режим проверки доходит до
  подготовки, восстановления и захвата) и регистрация сообщений; выбывание самого арендатора при ≥ 2 живых соперниках — тоже
  автосдача в режиме `FinalTurnSubmission` (`Final` = такой режим сдачи). Номера строк §1 сверены с master eca99c1a.
- 2026-12-03 — перепроверка S11a снизу вверх и по горизонтали: конец принятого хода и начало следующего идут внутри
  восстановления сцены — их ошибка больше не читается как сбой восстановления (`ConcludeAndAdvance`, иначе хост прерывал
  матч после уже принятого хода; тест `ErrorAfterAcceptanceDoesNotAbort` падает без исправления); `NetMatchContext.PeerOf(id)`
  вместо копии в координаторе; старый дубль S09 `OnlineSetupAuthority.IsLocal` → `IsDecidedHere`; заметка в S11b шаг 5.
  Unity EditMode 5278/5313, 0 новых падений. Слит в master и отправлен (push по команде владельца). Следующий — S11b.
- 2026-12-03 — S11a готов: хост выдаёт аренду удалённому человеку (`LeaseGranted`, остальным `CanonUpdate`), клиент сдаёт
  ход `TurnSubmitted` (Settled), хост принимает идемпотентно (журнал `LeaseJournal`, проверка `TurnLeaseRules`), отвечает
  `TurnAccepted` только после восстановления и передаёт ход `AdvanceToNextPlayer`; отказ/сбой — `TurnRejected` + `RegrantLease`
  через `RestoreHostCanon`. Развилки решений «Д» → `PlayerControlRules.IsDecidedHere` (офлайн = `IsHuman`). Перепроверка: других
  путей конца хода нет; оставшиеся `IsHuman` в бою/авиации — «О» по таблице; дубли тестовых помощников вынесены (36c970de).
  ai-verify 0 ошибок, 0 регрессий; Unity EditMode 5275/5312, 0 новых падений кода. Слит в master (без push). Следующий — S11b.
- 2026-12-03 — S11a начат (`feature/mp-s11a-lease`). Ответы владельца до шагов: две развилки `IsHuman` вне таблицы шага 1
  (`ArmyMovementOperation.Effects.cs:112`, `HumanVisualMemory.cs:42`) — «О», не трогаются; `OnTurnStarted` — после выдачи аренды
  (иначе `TurnStarted.LeaseId` пуст). Номера строк таблицы шага 1 сверены с master db6f01af.
- 2026-12-02 — перепроверка S10b снизу вверх и по горизонтали: проводка координатора — одна точка
  `NetMatchContext.UseTurnCoordinator` (координатор + `TurnAuthoritySlot`, сеттер закрыт); `CanonRequest` шлёт только
  `MatchSnapshotService.RequestCanon`, ветка отклонённого канона — `OnRejected` (её берёт S12 шаг 4); старые дубли прощаний
  сессии (лобби, лаунчер, расстановка, координатор) → `MultiplayerServices.SendLeaving/BroadcastMatchError/
  EndSessionAndLeaveLobby`; тестовые копии голого контроллера и `Human` → `TurnTestKit`. Исправление: ошибка слушателя
  `CanonApplied` больше не превращает завершённое восстановление в ошибку (+тест `ListenerErrorKeepsTheRestore`). Правки плана
  (ответы владельца): S11c — `MatchAborted` с любой причиной у клиента в матче → текст и выход в меню; кнопка Load онлайн
  неактивна. ai-verify: 0 ошибок, 0 регрессий к 824888b6; Unity EditMode 49aeb288 5237/5272, 0 новых падений (13 общих).

- 2026-12-02 — S10b → DONE: `Turns/ITurnAuthority` + `TurnAuthoritySlot`; `GameTurnController.TurnAuthority` (привязка в
  `OnEnable/OnDisable`), `PresentHumanTurnStart`, `OnHumanTurnStarting` до попапа; `ResumeGame(state, phase, mayAct)` —
  онлайн зритель всегда локальный, ход открывает только право моста (`LocalSeat.IsOnline`); `TryPrepareRestore(..., phase,
  mayAct)`, `PendingResumePhase/MayAct`; `RestorePending` → `OnRestoreCompleted` после `MarkRunning` (+ отладочный ключ
  `mp.debug.failNextRestore`); `MatchSnapshotService` — `ReserveCanonSeq/CommitCanon/PublishCanon`, `ApplyByReload`,
  `RestoreHostCanon`, `EndApply/ResetSession`, `IsApplying`, `CanonApplied`; `Multiplayer/OnlineTurnCoordinator` (один на
  матч: создаёт лаунчер, освобождает `NetMatchContext.End`, тик от `MultiplayerServices`; хост публикует начало своего хода
  и отвечает на `CanonRequest`, клиент применяет `CanonUpdate` с отложенным, после ошибки — запрос, после трёх — выход);
  ошибка восстановления онлайн передаётся координатору (`FailReconstructionOrHandOff`, `_restoreHandedOff`); записи
  `MatchStateInventory` без `Reset`. Ответы владельца — в файле этапа перед §4. Формат сейва и хеш схемы не изменились.
  ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5236/5271, 0 новых падений. Слит в master (без push). Следующий — S11a.

- 2026-12-02 — перепроверка S10a снизу вверх и по горизонтали (старые дубли — по разрешению владельца): одно чтение id/хеша
  сообщений `SessionWire.ReadId/ReadHash` (убраны `SetupWire` S09 и `CanonWire` S10a, константы `LobbyWire.MaxId/MaxHash`);
  один байтовый `MatchSaveCodec.Sha256(byte[])` (конверт снимка и хеш раскладки S09); снимок сцены —
  `MatchSaveApplication.CaptureScene` с тем же поиском владельцев, что `ForScene`, путь слотов в одном месте; общее ядро
  фикстур `NativeMatchTestWorld` для `MatchSaveTestWorld` и `MatchRestoreIntegrationTests`. Документы: README §4.3
  (`MatchSaveValidation` — S10a), границы S11b (+`MatchSaveValidation.cs` для `FinalReview`), шаблон этапа (базовые
  фикстуры). ai-verify: 0 ошибок, 0 регрессий; Unity EditMode f2ded129 5215/5250 — как до перепроверки. Слито в master (без push).
- 2026-12-02 — S10a → DONE: `Turns/SnapshotPhase`, `Saves/MatchSaveValidation`; `MatchSaveConditions.AwaitingConfirmation`,
  `UnavailableReason/CanSaveMatch/CaptureTurnState(phase)`; `MatchSaveCodec.Capture(..., phase, perspective, validation)`,
  режим проверки через `Decode` → `MatchFileRestoreSource` → `ValidateData` (везде `Settled`; правило финальной сдачи — S11b);
  `MatchPresentationCodec.Capture(..., perspective)` без смены зрителя; `Multiplayer/MatchSnapshotService` (`Capture`,
  `TryAccept` по Protocol §5, `LastAppliedCanonSeq`) + `MatchSnapshotEnvelope`; `CanonMessages` (Messages §3.4)
  зарегистрированы; фикстура сохранения → `MatchSaveTestWorld` (рефактор отдельным коммитом). Формат сейва и хеш схемы не
  изменились (тест). ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5215/5250, 0 новых падений. Слит в master (без push).
  Следующий — S10b.
- 2026-12-02 — правка плана S10a до начала шагов (ответ владельца, ROADMAP §4): `MatchSaveEligibility.UnavailableReason` в фазе
  `Settled` запрещает и `AwaitingConfirmation` (иначе существующий перебор полей `MatchRestorePreparationTests` красный; в игре
  флаги взаимоисключающие, офлайн не меняется); номера строк §1 сверены. Подробно — файл S10a перед §4.
- 2026-12-02 — S09 → DONE, **начата веха M3**: `GameSession.CommitNewLaunch(..., matchId)` (рефактор, отдельный коммит),
  `TryPrepareOnlineMatch`; `Terrain/MapGenerationRandomSource` (все генераторы карты, по умолчанию поток Unity, сброс в
  `ClearMatch`); `PlanEvents(..., includeCollectionRewardEvents)` — Библиотека онлайн не размещается, офлайн-план не изменился
  (снимок из Unity); `Setup/ISetupAuthority` + `OfflineSetupAuthority`, расстановка через неё; сообщения `MatchStart`,
  `MatchStartAck`, `PlacementTurn/Chosen/Done`, `MatchAborted`; `Multiplayer/OnlineMatchLauncher`, `OnlineSetupAuthority`
  (сверка хеша раскладки, очерёдность хоста, «Waiting for the host…»); комната передаёт сессию матчу без `Leave`.
  ai-verify: 0 ошибок; Unity EditMode 5206/5230, 0 новых падений. Слит в master (без push). Ручная проверка §8 — после
  сборки окон. Следующий — S10a.
- 2026-12-02 — правка плана S09 до начала шагов (ответы владельца, ROADMAP §4): в границы добавлены
  `MatchResourcePlacement` (короткие перегрузки → `MapGenerationRandomSource.Current`), `LobbyRoomController` (`TryStart`,
  клиент: `MatchStart` → `MatchStarting`, отсоединение без `Leave`), `NetMessages`, `PauseMessages.cs` (только `MatchAborted`);
  лаунчер получает `GameConfig`; `ISetupAuthority.OnSetupReady` (ожидание/отправка `MatchStartAck`); попап ищет мост;
  вход после старта — `MaxMembers` = состав + `state=ingame`. Подробно — файл S09 перед §4.
- 2026-12-02 — обновлён контракт S11b. Итог хоста включает снимок завершённого мира для осмотра всеми людьми.
  S11c и S18b повторяют тот же пакет при возврате, S20 показывает награду с возвратом на карту. Сетевые этапы
  остаются в очереди; локальный просмотр реализуется в общем контроллере матча.

- 2026-12-01 — UI вехи M2 собран в `MainMenu` поверх `13678d5`: кнопка, браузер, диалоги создания и пароля,
  комната, подтверждение выхода и чат. Четыре слота размещены экземплярами `LobbySlotRow` с вложенным `PlayerRow`.
  Строки поиска и сообщения используют существующие пулы префабов. Редактор колод открывается поверх комнаты.
  Перепроверка UI: Mute/Unmute доступен из слота игрока, черновик чата сбрасывается между комнатами, передача сессии и
  возврат фокуса явные, приглашения не прерывают активный диалог или сетевую операцию. Escape закрывает раскрытый список
  без закрытия окна, индексы цветов сохраняются до закрытия списка. Обе проверки Unity YAML пройдены, 72/72 сетевых тестов
  прошли под .NET 8. Проверка в Unity 6000.5.4f1 и сценарий в трёх экземплярах Dev (DevTesting §4) ожидаются.
- 2026-12-01 — S08 → DONE, **веха M2 закрыта по коду**: `Setup/PlayerSlotRules` + `GameSession.BuildLoadout` (рефактор,
  отдельный коммит); `Multiplayer/LoadoutTransfer`; ядро `Net/Core/Lobby` (`LobbyModel`, `LobbyRules` — единственное место
  изменения комнаты), `LobbyStateMsg`/`LobbyIntentMsg`; `HostSession.MaxMembers/SetPassword`; `ILobbyService.SetVisibility/
  SetMemberLimit/ShowInviteDialog`, `IPlatformIdentity.TryGetAvatar` (Dev, Steam); `Multiplayer/LobbyRoomController` +
  `GameLobbyRuleHooks`; окна `LobbyRoomUI`, `LobbySlotRowUI`, `LobbySettingsPanelUI`; `PlayerRowUI.SetEditable/ShowDeckLabel/
  DeckChanged`; браузер передаёт лобби комнате. ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5192/5216, 0 новых
  падений. Слит в master (без push). Окно в `MainMenu` собирает владелец; ручной сценарий M2 — DevTesting §4. Следующий — S09.
- 2026-12-01 — правка плана S08 до начала шагов (ответы владельца, ROADMAP §4): в границы добавлены `LobbyBrowserUI`,
  `MainMenuController`, `LobbyController` (общие данные лобби), `NetMessages`, платформа (`ILobbyService.SetVisibility/
  SetMemberLimit/ShowInviteDialog`, `IPlatformIdentity.TryGetAvatar` + Dev/Steam), `HostSession.MaxMembers/SetPassword`;
  прощание хоста/клиента — из `LobbyRoomController`; потерянный в комнате освобождает слот; слоты — всегда 4, `MaxSlots` =
  не-Closed; без своих строк чата «joined»/«was kicked»; `System.Random` в офлайн-настройке; AI онлайн — только авторские
  колоды. UI_Assembly §2: `leaveConfirm*`, `openSlotButton`, `closeSlotButton`. Подробно — файл S08 перед §4.
- 2026-12-01 — перепроверка S07 снизу вверх и по горизонтали: `StartHost` владеет транспортом до `HostSession.Start` (при
  ошибке `Listen` транспорт освобождается — раньше утекал), браузер не предлагает вход в своё лобби (`HostedLobbyId`) и не
  открывается во время загрузки сцены, ключ `game` оставлен модулю Steam, комментарий `ContentFingerprint`. Проверено без
  изменений: модальность вложенных диалогов, порядок профиля Dev, перезагрузка домена, чат только через `ChatBridge`.
  ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5166/5190, 0 новых падений. Слито в master (без push).
- 2026-12-01 — S07 → DONE: `UI/Utilities/MapOptionsDropdowns` (рефактор `GameSetupController.PopulateMapDropdowns`, отдельный
  коммит); `Multiplayer/NetBuildInfo` (sha256 схемы, отпечатка контента — `MatchSaveAssets.ContentFingerprint`, версии и
  протокола; `Short16` → ключ `ver`); `Multiplayer/LobbyController` (поиск по своей сборке, создание: хост + чат + лобби
  платформы, вход: лобби → сессия → чат в обработчике `Connected`, тексты отказов, таймаут 15 с, `Leave`);
  `MultiplayerServices` — `EndSession`, `internal Initialize`, `TakeLaunchLobbyId` (один раз за процесс), `InviteReceived`;
  окна `LobbyBrowserUI`, `LobbyBrowserRowUI`, `LobbyCreateDialogUI`, `LobbyPasswordPromptUI`; `MainMenuController` —
  `lobbyBrowser`, `OnMultiplayerClicked`, ранняя инициализация (`-mpdev`/`+connect_lobby`), приглашения. `DevTesting.md`,
  `UI_Assembly.md` (§1: `friendIcon`) обновлены. ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5165/5189, 0 новых
  падений. Слит в master (без push). Окна в `MainMenu` собирает владелец. Следующий — S08.
- 2026-12-01 — правка плана S07 до начала шагов (ответы владельца, ROADMAP §4): `MultiplayerServices.EndSession()` (закрыть
  сессию и чат, платформа остаётся; `LobbyController.Leave`, ошибка `Create`, отказ входа); `internal Initialize(platform,
  launchLobbyId, tickRunner)` для тестов; приглашения во время игры слушает `MultiplayerServices` (`InviteReceived` в
  меню, вне меню — «Finish or leave the current match to join»); мелкие уточнения (без второго `Listen`, `LobbyController.Tick`,
  потеря при входе — «Host is not responding.», чат клиента в обработчике `Connected`, `MatchSaveAssetManifest.cs` в границах,
  комментарий о Space, Back = `Leave`). Подробно — файл S07 перед §4.
- 2026-12-01 — перепроверка S06 снизу вверх и по горизонтали + решения владельца: (1) ядро чата вынесено в отдельную сборку `Game.Net.Chat` (`Assets/Scripts/Net/Chat/`, без UnityEngine, только → `Game.Net.Core`); публичны `ChatService`, `ChatMessage` (только чтение), `ChatMuteList`; `ChatTextRules`/`ChatRateLimiter` — internal; сообщения остаются в Core; `Visible` — снимок (чтение больше не переписывает общий список). (2) Enter — только чат во всей игре: `UI/Utilities/UiSubmitKeys` снимает клавиатуру с UI Submit всех сцен (геймпад остаётся; подтверждение с клавиатуры — пробел там, где окно его обрабатывает; офлайн/хотсит/кампания тоже — по решению владельца); панель открывает ввод по Enter в обоих режимах, в т.ч. при выбранной кнопке; проверка Enter в `GameTurnController.OnEndTurnClicked` удалена. README (MP-D9, §3.1, §4.1, §4.5) и файл S06 обновлены. ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5156/5180, 0 новых падений. Слито в master (без push).
- 2026-12-01 — S06 → DONE: `Game.Net.Core/Chat` — `ChatService` (хост: очистка текста, лимит 5/5 с с ответом только отправителю, нумерация, история 100 строк канала для вошедших/вернувшихся, системные строки joined/left/lost connection/reconnected; клиент: `ChatSend`, показ рассылки, замена по `ChatHistory`; заглушение локально, система не глушится), `ChatTextRules`, `ChatRateLimiter`, `ChatMuteList`; `ChatSend`/`ChatBroadcast`/`ChatHistory` в `NetMessages.RegisterAll`; `Multiplayer/ChatBridge` (заглушённые в PlayerPrefs `mp.chat.muted`, `PostSystem` для этапов S08+), `MultiplayerServices.Shutdown` → `ChatBridge.Stop` первым действием, запись `MatchStateInventory` (`Wiring`); `UI/Multiplayer/ChatPanelUI`, `ChatMessageRowUI` (Docked/Overlay, пул строк, меню заглушения), `UIFocusUtility.ConsumeEscapeThisFrame`. ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5155/5179, 0 новых падений. Слит в master (без push). Префаб `ChatPanel` собирает владелец (UI_Assembly §3). Замечание к плану S08: строку «<name> joined» уже пишет `ChatService` — шаг 4 S08 её задвоит. Следующий — S07.
- 2026-11-30 — правка плана после S05 (ответы владельца): S06 — в границы добавлены `MultiplayerServices.cs` (`Shutdown` → `ChatBridge.Stop`) и `MatchStateInventory.cs` (запись `ChatBridge` → `Wiring` без `Reset`); S07 — `MultiplayerServices.TakeLaunchLobbyId()`: вход по `+connect_lobby` один раз за процесс; S11c — панель чата в сцене `Game` скрывается при `!NetMatchContext.IsOnline` (а не `!MultiplayerServices.IsInitialized`: сервисы остаются инициализированы после выхода из браузера лобби), `ChatPanelUI.cs` добавлен в границы. `DevTesting.md`: до S07 `-mpdev`/`-mpid` игрой не читаются; общие логи экземпляров. «Временное»: инициатива удалённого — 0 жетонов, не политика AI.
- 2026-11-30 — перепроверка S05 снизу вверх и по горизонтали: разбор `-mpid` в мосте убран — профиль Dev выбирается по `Identity.LocalPeer` после `DevNetPlatform.TryInitialize` (единственный разбор — `DevPlatformIdentity`), предупреждение, если коллекция уже открыта; поправлены устаревшие описания `PlayerControl`, `INetPlatform.JoinRequestedExternally`, `Hotseat_MP_Prep_Spec.md` (ответ владельца). Проверено: прочие файловые корни (логи `AiDebugLog`/`AiMatchStats`/`BattleDebugLog` у папки сборки — диагностика, не профиль), `Shutdown` во время `Tick` (транспорты после `Dispose` — no-op), колбэки Steam не дублируются (`SteamNetPlatform.Tick` — только таймаут поиска). ai-verify к 0e622deb: 0 ошибок, 0 регрессий.
- 2026-11-30 — S05 → DONE (веха M2 начата): `Core/ProfileStorage` (единый корень профиля; Dev с `-mpid` — `DevProfiles/<mpid>`), коллекция/кампания/сейвы матча читают `ProfileStorage.Root`; `Multiplayer/MultiplayerServices` (выбор платформы Dev/Steam через реестр, кодек, одна сессия хоста или клиента, тик скрытым компонентом на Unix-мс, `LaunchLobbyId`), `NetMatchContext` (завершается из `GameSession.ClearMatch` только при `EndsWithSession`), `OnlineControlMapper`; `DecisionRoute.Remote` без исключений, `PlayerDecisionRouter.Remote` (`IRemoteDecisionChannel`), ПВО удалённого — `SuggestedFire` (временное до S13b). Ответы владельца: две дополнительные записи `MatchStateInventory` (`ProfileStorage` → `Profile`, `MultiplayerServices` → `Wiring`); два ассерта `HotseatModelTests` под новый маршрут. ai-verify: 0 ошибок, 0 регрессий; Unity EditMode 5141/5165, 0 новых падений. Слит в master (без push). Следующий — S06.
- 2026-11-30 — перепроверка S04 и всей вехи M1 (S01–S04) снизу вверх: S04 — у каждого вызова лобби Steam свой `CallResult`; брошенный `Create`/`Join` покидает созданное/вошедшее лобби; вызов, не запущенный Steam (`Invalid`), сразу отвечает ошибкой; убрано чтение `+connect_lobby` из `SteamLobbyService` (его читает мост S05 — был бы двойной вход). Ядро (кадр, куски, сессии) и три транспорта (Loopback, TCP, Steam) согласованы с семантикой `ITransport` S02; сессия режет кадры на куски ≤ 256 КБ < 512 КБ сообщения Steam. ai-verify к b4511b2a: 0 ошибок, 3503/3514, 0 регрессий; полный EditMode с пакетом на 9bdc0c41: 5127/5151, 0 новых падений. **Веха M1 закрыта по коду**; ручные проверки — лог Steam (§8 S04, после S07). Следующий — S05 (веха M2).
- 2026-11-30 — S04 → DONE: `Game.Net.Steam` (всё в `#if STEAMWORKS_NET`) — `SteamBootstrap`, `SteamPlatformIdentity` (аватары), `SteamSocketsTransport` (P2P через ретрансляторы, семантика `ITransport` S02), `SteamLobbyService` (+ лобби друзей, `game=rustmarch`), `SteamNetPlatform` (саморегистрация "steam", `ShowInviteOverlay`); пакет Steamworks.NET 2025.165.0 (SDK 1.65); `steam_appid.txt` (480) + `SteamAppIdPostBuild` (только development). Автотестов нет (по плану). Слит в master (без push). Ручная проверка §8 — после S07. Следующий — S05.
- 2026-11-30 — S03 → DONE: `Game.Net.Dev` — `TcpDevTransport` (преамбула peer, кадры с длиной, поток чтения на соединение), `DevLobbyService` (файлы `key=value`, heartbeat 2 с / устаревание 10 с), `DevPlatformIdentity` (`-mpname`/`-mpid`), `DevNetPlatform` ("dev"); 19 тестов на реальных сокетах; `DevTesting.md`. Слит в master (без push). Для S05: часы платформы — реальное время (Unix мс). Следующий — S04 или S05.
- 2026-11-30 — S02 → DONE: `Game.Net.Core` — транспорт + Loopback, сообщения сессии, `HostSession`/`ClientSession`/`SessionRoster`, интерфейсы платформы и `NetPlatformRegistry`; 13 тестов. Семантика `ITransport.Close`/неудачного `Connect` для S03/S04 — в файле S02 («Уточнения реализации»). Слит в master (без push). Следующий — S03 (∥ S04).
- 2026-11-30 — правка плана по ответу владельца (S02, ROADMAP §4): `ClientSession(ITransport, NetMessageCodec, string buildHash)` —
  `Hello.BuildHash` берётся из конструктора (S05 `StartClient(transport, buildHash)`, S07 `StartClient(transport, NetBuildInfo.Hash)`);
  `NetPlatformRegistry` — запись `Wiring` в `MatchStateInventory` (файл добавлен в границы S02).
- 2026-11-30 — итоговая проверка M0 + S01 на master 07b88aea: ai-verify к 7a3af0b6 — 0 ошибок, 0 регрессий; полный EditMode на master 07b88aea: 5095/5119, 0 регрессий к 7a3af0b6 (2 падения общие с базой). Следующий этап — S02.
- 2026-11-30 — S01 → DONE: модуль `Game.Net.Core` (кадр, gzip, куски, `Chunk`), 17 тестов; уточнения API для S02 — в файле S01 (`TryAdd(Chunk)`, `FlagChunk`, таймаут от последнего куска). Перепроверка чисто, слит в master (без push).
- 2026-11-30 — S00 → DONE: перепроверка снизу вверх и по горизонтали без замечаний, слит в master (без push).
- 2026-11-30 — S00 → REVIEW (`feature/mp-s00-enter-end-turn`, 408e50e9): Enter не завершает ход; ждёт ручной проверки и слияния.
- 2026-11-30 — ревизия 5.3 по ревью: `OnlineTurnCoordinator` — один на матч в сетевой сессии (`NetMatchContext.TurnCoordinator`,
  `TurnAuthoritySlot`), перепривязка к новому `GameTurnController` в `OnEnable`/`OnDisable`, тик от `MultiplayerServices`;
  записи `NetMatchContext`/`MatchSnapshotService` в `MatchStateInventory` без `Reset`; ошибка восстановления онлайн —
  явный `OnRestoreFailed` (сцена не чистит матч), сданный ход не остаётся в `Applying`; обработка `CanonRequest` на хосте;
  отложенный канон во время применения (S05, S09, S10b, S11a, S11b, Protocol §3.4).
- 2026-11-30 — ревизия 5.2 по ревью (2 замечания подтверждены): финальная сдача не делается каноном — `CommitCanon` не
  вызывается, `LastPublished` остаётся каноном начала хода, подтверждение — в журнале отправок, при возврате после конца
  матча повторяется `MatchFinished` (`TrySendFinished`; S11c теперь зависит от S11b) (Protocol §3.4/§3.9, S11a, S11b, S11c,
  S18b); откат мира хоста отделён от фильтра дубликатов — `RestoreHostCanon`/`hostRollback`, единый диспетчер
  `hostRestore` после `OnRestoreCompleted`, `RegrantLease`; новая `LeaseGranted` — только после отката хоста к `e2` (S10a, S10b, S11a, S12, S18a, S18b). Попутно: устаревшая/чужая
  сдача хода не перевыдаёт аренду (S11a).
- 2026-11-30 — ревизия 5.1 по ревью (4 замечания подтверждены): сборщик фрагментов на соединение (S01, S02);
  `ReserveCanonSeq`/`CommitCanon` — снимок становится каноном только после восстановления, сейв `CompleteTurn` только в
  `Accepted` (Protocol §3.4, S10b, S11a, S19); режим `MatchSaveValidation` протянут через все декодирования с S10a, приёмка
  финальной сдачи обоими путями применения (S10a, S10b, S11b, S12); живая замена арендатора на AI — после восстановления
  `StartCanon`, игрок по `PlayerId` из восстановленного мира (S18b).
- 2026-11-30 — **редакция 5**: все этапы переписаны по шаблону `stages/_TEMPLATE.md` (контракты C#, «было → стало», границы
  файлов, тесты «дано → действие → ожидание», стоп-условия); аналитика выполнена планировщиком и вписана в этапы (развилки
  `IsHuman` — S11a; вызовы движка из UI — S16; обращения движка к миру — S17a; рецепт замены руки на AI — S18b; список
  сброса сцены — S12; модель вида ПВО и инициативы — S13a; переиспользование кодека внешнего вида — S14a/b). Крупные этапы
  разделены: S10 → S10a/S10b, S11 → S11a/S11b/S11c, S13 → S13a/S13b, S14 → S14a/S14b, S15 → S15a/S15b, S17 → S17a/S17b,
  S18 → S18a/S18b. Добавлен `Messages.md` (определения C# сообщений). README/ROADMAP сведены в одну редакцию.
- 2026-11-30 — ревизия 4 (третье ревью): финальная сдача с `MatchSaveValidation.FinalTurnSubmission`; `ConnectionLost` ≠ `HostLeft`;
  приоритет ветки B; `ConcludeRemoteTurn` + `AdvanceToNextPlayer`; `eliminatedBefore` в MP-сейве.
- 2026-11-30 — ревизия 3 (второе ревью): выбывание от взрыва у клиента; порядок принятия хода; публикация канона вне
  `ResumeGame`; ветки возврата A/B/C; исходы решений; `EncounterResynced`; замена на AI после восстановления.
- 2026-11-30 — ответы владельца: Q5 → MP-D11; Q6 → MP-D12.
- 2026-11-29 — ревизия 2 (первое ревью): перспектива/зритель/право; нумерация канонов; итог сообщениями; MP-сейв;
  инициатива; единая политика обрыва; пересинхронизация; buildHash; реестр платформ; лобби друзей; профиль `-mpid`.
- 2026-11-29 — ROADMAP.md, ссылка в AGENTS.md.
- 2026-11-29 — план создан (master `606cf102`).
