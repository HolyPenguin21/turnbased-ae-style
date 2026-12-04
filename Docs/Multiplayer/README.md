# Мультиплеер через Steam — главный документ плана

Редакция 5 (2026-11-30): этапы переписаны по единому шаблону с контрактами C#, примерами кода «было → стало»,
границами файлов и тестами «дано → действие → ожидание»; аналитика выполнена заранее и вписана в этапы.
База: master `e486153a`. Unity 6000.5.4f1, Mono backend (Standalone).

| Файл | Что в нём |
|---|---|
| `ROADMAP.md` | вехи и протокол агента-исполнителя — **сверяться перед каждым этапом и после него** |
| `README.md` (этот) | решения владельца, архитектура, модули, перечень классов, правила и инварианты |
| `PROGRESS.md` | трекер этапов — агент обновляет свою строку в каждом этапе |
| `Protocol.md` | смысл и порядок сетевого обмена (аренда, решения, бой, обрывы, итог) |
| `Messages.md` | определения C# всех сетевых сообщений |
| `UI_Assembly.md` | иерархии окон и префабов для ручной сборки |
| `stages/_TEMPLATE.md` | обязательная структура файла этапа и общие соглашения по тестам |
| `stages/Sxx*.md` | по одному файлу на этап |

Опора: `Docs/Hotseat_MP_Prep_Spec.md` (хотсит; `PlayerControl`, `LocalSeat`, `PlayerDecisionRouter` уже в master).
Код — источник истины: номера строк в документах могут сдвинуться, имена — нет (если сдвинулись — найти поиском).

---

## 1. Решения владельца

| # | Решение |
|---|---|
| MP-D1 | **Хост** — игрок, создавший лобби; гарант достоверности: только он принимает, проверяет, хранит и рассылает каноничный снимок, ведёт ходы AI и переходы раундов, хранит MP-сохранение. |
| MP-D2 | **Свой ход игрок считает на своей машине** («аренда хода»). По окончании хода клиент отдаёт снимок хосту; хост проверяет и рассылает. Детерминизм мира не нужен. Защиты от модифицированного клиента нет; **туман ограничивает интерфейс, а не данные** (снимок содержит весь мир). |
| MP-D3 | Бой человек-против-человека по сети — **живой**: повтор ввода по seed боя, контрольная сумма, пересинхронизация по журналу. |
| MP-D4 | Колода — своя (из своей коллекции, хост проверяет); награда — своя, локально, по собственному результату. |
| MP-D5 | Отключение: пауза + ожидание 3 мин + переподключение; затем хост: «заменить AI» или «ждать». Выход хоста прерывает матч; миграции хоста нет. |
| MP-D6 | Чужой ход — **живая лента** в своём тумане. |
| MP-D7 | Лобби: AI-слоты (2–4 игрока), таймер хода (выкл/2/5/10 мин), видимость (публичное/друзья/по приглашению) + пароль, продолжение MP-сохранения. |
| MP-D8 | Чат: общий канал (лобби и матч), системные сообщения, «заглушить». Без личных сообщений и фильтра Steam. |
| MP-D9 | Конец хода по Enter убирается (S00): Enter нужен чату. Enter — **только** чат во всей игре: клавиатура снята с UI Submit (`UiSubmitKeys`, S06; подтверждение с клавиатуры — пробел, где окно его обрабатывает). |
| MP-D10 | Не плодить параллельных реализаций: существующие методы переписываются так, чтобы один путь работал офлайн и онлайн. Рефактор ради мультиплеера разрешён. |
| MP-D11 | Публичные лобби остаются при модели «доверенные участники»; ограничение указывается в описании игры. |
| MP-D12 | Событие «Библиотека» (`EventDefinition.grantsRandomCollectionCard`) в онлайне **не размещается** (S09). Офлайн, хотсит, кампания — без изменений. |

Вне объёма: кампания онлайн, смешанный хотсит+онлайн, миграция хоста, античит, личные сообщения, голосовой чат.

### Открытые вопросы (до ответа — значение по умолчанию)
| # | Вопрос | По умолчанию |
|---|---|---|
| Q1 | Шрифт чата и ников Steam (Unicode): отдельный динамический или статический атлас Latin+Cyrillic? | отдельный динамический `ChatFont SDF` только для чата |
| Q2 | Выбывший игрок: наблюдать или только выйти? | экран поражения → «Watch» (свой последний туман) / «Leave» |
| Q3 | Возвращать управление вернувшемуся после замены на AI? | нет: вернувшийся — наблюдатель |
| Q4 | Кто собирает UI-окна: владелец руками или агент правкой YAML? | владелец руками по `UI_Assembly.md` |

---

## 2. Почему такая модель

- Мир **не детерминирован** (`UnityEngine.Random` в `DeckDraw`, `ChallengeResolver`, `UnitRepair`; AI с разбивкой по кадрам).
  Lockstep потребовал бы переписать мир — отказ.
- Сохранение снимает **весь** матч и проверяется хешем схемы: `MatchSaveCodec.Capture` → `byte[]` (~430 КБ JSON, ~50 КБ gzip),
  `Decode` → `IMatchRestoreSource`. **Снимок = сохранение.**
- В бою детерминизм достижим: `BattleEngine` берёт `new System.Random(state.BattleSeed)`; после S16 все изменения боя идут
  через `Execute(BattleInput)`.

---

## 3. Архитектура

### 3.1 Модули (зависимости только сверху вниз)
```
                    ┌────────────────────────────────────────────────┐
                    │ Assembly-CSharp (игра)                          │
                    │  Assets/Scripts/Multiplayer/   (Game.Multiplayer)│ ← мост: единственное место,
                    │  Assets/Scripts/UI/Multiplayer/ (Game.UI)        │   где игра знает о сети
                    │  Turns/, Core/, Saves/, Combat/, Map/ …          │   (точки расширения: ITurnAuthority,
                    └───────┬────────────────────────┬────────────────┘    IRemoteDecisionChannel, ISetupAuthority,
                            │                        │                     IBattleWorld, IBattleInputSource…)
              ┌─────────────▼────────────┐   ┌───────▼───────────────────┐
              │ Game.Net.Steam (asmdef)   │   │ Game.Net.Dev (asmdef)      │
              │ #if STEAMWORKS_NET        │   │ TCP localhost + файлы лобби│
              │ саморегистрация в реестре │   │                            │
              └─────────────┬────────────┘   └───────┬───────────────────┘
                     ┌──────▼─────────────────────────▼──────┐
                     │ Game.Net.Core (без UnityEngine)        │
                     │ кадр, сообщения, сессия, лобби,        │
                     │ интерфейсы платформы, таймер           │
                     └────────────────────────────────────────┘
  Game.Net.Chat (asmdef, без UnityEngine) → Game.Net.Core: сервис чата (S06)
```
Правила:
1. `Game.Net.Core` — чистый C#, без типов игры; тестируется без Unity.
2. Steamworks — только в `Game.Net.Steam`, каждый файл в `#if STEAMWORKS_NET` (define действует только внутри этой сборки;
   игра получает платформу через `NetPlatformRegistry`).
3. Вне `Multiplayer/`, `UI/Multiplayer/` и `Net/` нет `using Game.Net`.
4. Офлайн и хотсит идут по прежним веткам (проверяется существующими тестами); онлайн определяется `LocalSeat.IsOnline`
   (есть `RemoteHuman`) — игра не ссылается на мост.

### 3.2 Ход клиента (аренда)
```
 Хост H                                   Клиент C (арендатор)            Наблюдатель W
 BeginPlayerTurn(C): стартовые эффекты
   Phase=AwaitingConfirmation
   OnHumanTurnStarting → снимок S (перспектива C), PublishCanon (seq n)
   ── LeaseGranted(S, base n) ─────────────▶ применить S, mayAct
   ── CanonUpdate(S) ──────────────────────────────────────────────────────▶ применить, наблюдатель
                                          «Your turn» → ход …
                    ◀── FeedBatch ───────  лента (по туману каждого) ──────▶ анимация
                    ◀── DecisionRequest ── решение чужого (ПВО W) ─────────▶ попап W ── Response ─▶ H
                    ── DecisionClosed ───▶ (арбитр — хост)
                                          End Turn: снимок S' (Settled, seq 0)
                    ◀── TurnSubmitted(S', submissionId) ──
 AcceptSubmission: журнал → проверки (аренда, peer, base, снимок) → Applying → PublishCanon(S') (seq n+1)
   → применить у себя → OnRestoreCompleted → Accepted → TurnAccepted ─▶ C
   → ConcludeRemoteTurn (итоги выбывания) → AdvanceToNextPlayer → Completed
```

### 3.3 Снимок, зритель, право
| Понятие | Где задаётся |
|---|---|
| Фаза снимка `Settled` / `AwaitingConfirmation` | параметр захвата; в конверте (сейв не меняется) |
| Перспектива снимка (`CurrentViewerId` в сейве) | всегда текущий игрок — этого требует проверка сейва; параметр захвата, зритель не меняется |
| Локальный зритель | всегда локальный игрок машины; ставит `ResumeGame` онлайн |
| Право действовать | только активная аренда этой машины или собственный ход хоста (`mayAct`), не совпадение id |
| Номер канона | только хост: `ReserveCanonSeq` + `CommitCanon` (`PublishCanon` — оба сразу для снимка текущего мира хоста); дубликаты входящих снимков игнорируются; откат мира хоста к своему канону — `RestoreHostCanon`, без фильтра дубликатов |
| Режим проверки снимка | `MatchSaveValidation` передаётся в каждое декодирование (`Capture`, `Decode`, `TryAccept`, `ApplyByReload`, `ApplyInPlace`, откат) |
| Итог матча | `PlayerEliminated`; затем `MatchFinished` хоста с финальной картой для всех людей, включая выбывших |
| MP-сейв | только устойчивые точки начала хода; принятый ход клиента — с `resumeAction = CompleteTurn` |

### 3.4 Что считает каждая машина
| Что | Где |
|---|---|
| Ход человека | машина этого человека |
| Ход AI, нейтралы, переход раунда, итог выбывания и победа | хост |
| Решение вне своего хода | владелец, по запросу; арбитр — хост |
| Бой/испытание с человеком другой машины | авторитет — машина, где идёт ход; второй — зеркало (отсоединённые копии) |
| Лента | машина, где идёт ход (фильтр по туману), хост пересылает |
| Чат, лобби, таймер, пауза | хост |

---

## 4. Перечень классов
Колонка «Этап» — где создаётся/меняется. Полные контракты — в файлах этапов и `Messages.md`.

### 4.1 Сеть (`Assets/Scripts/Net/`)
| Класс | Ответственность | Этап |
|---|---|---|
| `NetPeerId`, `NetWriter`, `NetReader`, `NetProtocol`, `NetMessageType`, `INetMessage`, `NetMessageCodec`, `NetCompression`, `NetChunker`, `NetChunkAssembler` | кадр и сериализация | S01 |
| `ITransport`, `TransportEvent` (с `RemotePeer`), `LoopbackTransport` | транспорт | S02 |
| `IPlatformIdentity`, `ILobbyService`, `INetPlatform`, `NetPlatformRegistry`, `LobbyInfo` | платформа | S02 |
| `NetSession`, `HostSession`, `ClientSession` (`HostLeft` ≠ `ConnectionLost`), `SessionRoster` | сессия | S02 |
| `TcpDevTransport` (преамбула peer), `DevLobbyService`, `DevPlatformIdentity`, `DevNetPlatform` | Dev | S03 |
| `SteamBootstrap`, `SteamPlatformIdentity`, `SteamSocketsTransport`, `SteamLobbyService` (+ лобби друзей), `SteamNetPlatform` | Steam | S04 |
| `ChatService`, `ChatMessage`, `ChatMuteList` (публичные), `ChatTextRules`, `ChatRateLimiter` (internal) — сборка `Game.Net.Chat` | чат | S06 |
| `LobbyState`, `LobbySlot`, `LobbyIntent`, `LobbyRules` | лобби | S08 |
| `TurnTimerState` | таймер | S18a |
| `NetConditionsSimulator` | отладка сети | S20 |

### 4.2 Мост (`Assets/Scripts/Multiplayer/`)
| Класс | Ответственность | Этап |
|---|---|---|
| `MultiplayerServices`, `NetMatchContext`, `OnlineControlMapper` | сервисы, роль машины, роли игроков | S05 |
| `ChatBridge` | чат ↔ игра | S06 |
| `NetBuildInfo`, `LobbyController` | версия сборки, браузер | S07 |
| `LoadoutTransfer`, `LobbyRoomController` | колоды, комната | S08 |
| `OnlineMatchLauncher`, `OnlineSetupAuthority` | старт, расстановка | S09 |
| `MatchSnapshotService` (`Capture`, `TryAccept`, `PublishCanon`, `ApplyByReload`, `RestoreHostCanon`), `MatchSnapshotEnvelope` | снимки | S10a/S10b |
| `OnlineTurnCoordinator` (`ITurnAuthority`), `LeaseJournal`, `TurnLeaseRules` | аренда хода | S10b/S11a/S11b |
| `MatchSnapshotApplier` | применение на месте | S12 |
| `DecisionPayloads`, `RemoteDecisionChannel`, `DecisionArbiter` | решения | S13b |
| `TurnFeedFilter`, `TurnFeedProducer`, `TurnFeedPresenter`, `FeedGhostRegistry`, `FeedQueue` | лента | S14a/S14b |
| `EncounterSetupCodec`, `EncounterJournal`, `ChallengeMirror` | испытание по сети | S15b |
| `BattleSetupCodec` | снимок участников боя | S17a |
| `BattleNetSession`, `NetworkBattleInputSource`, `MirrorBattleDriver` | бой по сети | S17b |
| `DisconnectPolicy`, `DisconnectCoordinator`, `AiTakeover` | обрывы, замена AI | S18b |
| `OnlineMatchSave`, `OnlineMatchSaveStore`, `OnlineMatchContinuation` | MP-сейвы | S19 |
| `OnlineMatchOutcome`, `WindowAttention`, `MpDebugLog` | итог, полировка | S20 |

### 4.3 Новое в коде игры (точки расширения и общие помощники)
| Класс | Этап |
|---|---|
| `Core/ProfileStorage`, `Core/IRemoteDecisionChannel`, `DecisionRoute.Remote` | S05 |
| `UI/Utilities/MapOptionsDropdowns` | S07 |
| `Setup/PlayerSlotRules` | S08 |
| `Terrain/MapGenerationRandomSource`, `Setup/ISetupAuthority` | S09 |
| `Turns/SnapshotPhase` | S10a |
| `Turns/ITurnAuthority`, `LocalSeat.IsOnline` | S10b |
| `Players/PlayerControlRules.IsDecidedHere` | S11a |
| `Saves/MatchSaveValidation` | S10a (`FinalReview` — S11b) |
| `Setup/IMatchSceneReset` | S12 |
| `UI/Popups/AaChoiceView`, `Map/IInitiativePurchase` (+ две реализации), `PlayerDecisionRouter.Decide` | S13a |
| `Map/ArmyVisibility`, `Map/DepartureObservation` | S14a |
| `GameTurnController.ShowOtherTurnActivity`, `MoveArrowMarker.ShowRoute`/`Create`/`RoutePoints`, `MatchPresentationCodec.RestoreAppearance`, `Map/MapGround`, `HexShaderHighlight.CreateSelectionMarker`, `HexSelectionController.RememberedArmyMarker` | S14b |
| `Combat/ChallengeInput`, `Combat/SeededTokenRoller`, `BattleChallengeSession.Execute`/`InputExecuted`/`Digest`/`ResolveHeadless`, `Core/Fnv1a64` (общий стабильный хеш), `TacticRules.NotInHandReason` | S15a |
| `Combat/IChallengeInputSource` | S15b |
| `Combat/BattleInput`, `Combat/IBattleInputSource`, `Combat/BattleFlowDriver`, `BattleEngine.Execute` | S16 |
| `Combat/IBattleWorld`, `LiveBattleWorld`, `DetachedBattleWorld` | S17a |
| `MatchHands.ConvertHumanToAi`, `GameTurnController.PresentAiTurnStart` | S18b |

### 4.4 UI (`Assets/Scripts/UI/Multiplayer/`)
| Класс | Этап |
|---|---|
| `ChatPanelUI`, `ChatMessageRowUI` | S06 |
| `LobbyBrowserUI`, `LobbyBrowserRowUI`, `LobbyCreateDialogUI`, `LobbyPasswordPromptUI` | S07 |
| `LobbyRoomUI`, `LobbySlotRowUI` (с вложенным `PlayerRowUI`), `LobbySettingsPanelUI` | S08 |
| `TurnTimerUI` | S18a |
| `DisconnectOverlayUI` | S18b |
| «Ходит X», активность AI, ожидание решения — существующий `PopupPanelUI.ShowForOther` | S11a, S13b, S14b |

### 4.5 Переписываемые существующие методы (главное)
| Где | Что | Этап |
|---|---|---|
| `GameTurnController.Update`, `OnEndTurnClicked` | без Enter; Submit не завершает ход (с S06 клавиатура не даёт Submit вовсе) | S00, S06 |
| `PlayerDecisionRouter.Route`, `EncounterHandoffTarget` | `Remote` без исключений | S05 |
| `GameSetupModel`, `GameSetupController.ResolveRandomFactions`, `PlayerRowUI` | общие правила, строка игрока для лобби | S08 |
| `GameSession.TryPrepareMatch`, `CommitNewLaunch`, `MatchMapContentPlanner.PlanEvents`, `CitadelSetupController.BeginPlayerTurn` | онлайн-старт, seed, без Библиотеки | S09 |
| `MatchSaveEligibility`, `CaptureTurnState`, `MatchSaveCodec.Capture`, `MatchPresentationCodec.Capture` | фаза и перспектива снимка | S10a |
| `ResumeGame`, `BeginPlayerTurn` (`PresentHumanTurnStart`), `MatchRestoreCoordinator.RestorePending` | `mayAct`, публикация вне `ResumeGame`, `OnRestoreCompleted` | S10b |
| `BeginPlayerTurn` (Remote, зритель онлайн), `OnEndTurnClicked` (сдача), `IsHuman`-развилки боя (таблица в S11a) | аренда | S11a |
| `EliminatePlayer` → `ApplyElimination` + `ConcludeElimination`; `ValidateData` (режим) | итог матча | S11b |
| `GameMenuPanelUI` | онлайн-меню | S11c |
| `MatchRestoreCoordinator` → `RestoreInto` | применение на месте | S12 |
| `AviationCombatPresenter.Present`, `AaChoicePopupUI`, `InitiativeBuyPanelUI`, `TurnOrderPopupUI` | `Decide`, модели вида | S13a |
| `MapObservationSystem.CaptureDeparture`, видимость армии в визуале | общие функции с лентой | S14a |
| `BattleAttackPopupUI*`, `ResolveAiDecisions` | `ChallengeInput` | S15a |
| `BattleScreenUI*`, `BattleAi` | `BattleInput`, `BattleFlowDriver` | S16 |
| `BattleEngine` (обращения к миру), финализация `BattleEncounterCoordinator`/`BattleScreenUI.Combat` | `IBattleWorld`, `AppliesResults` | S17a |
| `MatchSaveSlotsUI` | источник слотов | S19 |
| `MatchAccountOutcome`, `CollectionRewardUI` | награды онлайн | S20 |

---

## 5. Порядок этапов
```
S00 ───────────────────────────────────────────── независим
S01 ─▶ S02 ─┬▶ S03 ─▶ S05 ─▶ S06 ─▶ S07 ─▶ S08 ─▶ S09 ─▶ S10a ─▶ S10b ─▶ S11a ─┬▶ S11b ─▶ S18a ─▶ S18b ─▶ S19 ─┐
            └▶ S04 (параллельно S03)                                            ├▶ S11c (после S11b)            │
                                                                                ├▶ S12                          │
                                                                                ├▶ S13a ─▶ S13b                 │
                                                                                ├▶ S14a ─▶ S14b                 │
                                                                                └▶ S15a ─▶ S16 ─▶ S17a          │
                                                           S13b + S15a ─▶ S15b; S15b + S17a ─▶ S17b             │
                                                                            все S12–S19 ─▶ S20 ◀────────────────┘
```
Точные зависимости — колонка «Зависит от» в `PROGRESS.md`.

---

## 6. Правила для агента-исполнителя
Полный протокол — `ROADMAP.md` §2. Кратко:
1. Один этап за задачу; зависимости — `DONE`; файл этапа читается целиком; работа только в его границах (§2 файла).
2. Не создавать дубликатов (MP-D10): сначала поиск; существующий путь переписывается под оба режима.
3. Офлайн-поведение не меняется; формат сейва и `MatchSaveSchema.Hash` не меняются; иначе — стоп.
4. UI — только скрипты с `[SerializeField]`; окна собирает владелец; UI-тестов нет.
5. ai-verify baseline до изменений; после каждого шага — compile + test_regress; baseline не обновлять ради зелёного.
6. Рефактор без смены поведения — отдельным коммитом; последний коммит этапа обновляет `PROGRESS.md`.
7. Слияние и push — только по команде владельца; `git add` — только свои файлы.

---

## 7. Инварианты (нарушение = ошибка этапа)
- Правила игры читают `Control`/`IsHuman`, не мост и не `LocalSeat`; исключения — только точки, названные в этапах.
- `VisionSystem.CurrentViewer` онлайн — всегда локальный игрок; никогда `null`.
- `LocalSeat` онлайн — локальный игрок; `LocalSeat.Set` только для `LocalHuman`.
- Интерактивность — только при активной аренде или в собственный ход хоста.
- Канон меняет и нумерует только хост; дубликат канона на клиенте игнорируется без `CanonRequest`.
- Снимок становится каноном (`LastPublished`) только после успешного восстановления у хоста; до этого его не получают
  переподключившиеся и он не пишется в сейв. Финальная сдача (один живой) каноном не становится никогда; вернувшийся после
  конца матча получает повтор `MatchFinished` с финальным снимком.
- Координатор хода — один на онлайн-матч, живёт в сетевой сессии (`NetMatchContext.TurnCoordinator`), переживает перезагрузку
  сцены и перепривязывается к новому `GameTurnController` (`Attach`/`Detach`); ошибка восстановления онлайн передаётся ему
  (`OnRestoreFailed`), сцена сама матч не очищает и в меню не уходит.
- Хост откатывает свой мир к своему канону (повторная выдача аренды, ошибка применения, таймаут, замена на AI) только через
  `RestoreHostCanon`; фильтр дубликатов (`canonSeq <= lastApplied`) — только для входящих снимков.
- Устаревшая или чужая сдача хода получает `TurnRejected` без новой аренды; перевыдача — только при отказе отправки
  арендатора по активной аренде.
- Сборщик фрагментов — на соединение (`TransferId` уникален только у отправителя).
- Замена арендатора на AI во время его хода: сначала восстановить канон начала хода, затем найти игрока по `PlayerId` в
  восстановленном мире и конвертировать.
- Сдача хода идемпотентна (`submissionId`); `TurnAccepted` — только после полного восстановления у хоста.
- Публикация канона — только из `BeginPlayerTurn` (`OnHumanTurnStarting`) или после `OnRestoreCompleted`; никогда из `ResumeGame`.
- Итог выбывания и конец матча объявляет только хост; клиент-арендатор применяет выбывание в мире и сдаёт ход, `_gameOver` не ставит.
- Законченный матч нельзя загрузить из обычного сейва. Сеть использует `FinalTurnSubmission` для финальной сдачи
  клиента и `FinalReview` для подтверждённой карты после матча (§3.10 протокола).
- Решение вне хода закрывает только хост (`DecisionClosed`); `Cancelled` — без игрового действия; поздние ответы игнорируются.
- Обрыв — единая политика `Protocol.md` §3.9; транспортный обрыв у клиента не стирает его состояние; матч завершает только `HostLeft`.
- Возврат игрока разбирается по `Hello.resume` до отправки канона (ветки A/B/C, приоритет B).
- Личность участника — из транспорта; токен возврата привязан к ней.
- Итог боя/испытания в мир применяет только авторитет; зеркало работает на отсоединённых копиях.
- Лента не раскрывает больше, чем видит зритель (правила видимости и `CaptureDeparture`; невидимые концы удара скрыты).
- Замена на AI при продолжении сейва — после восстановления и до начала следующего хода; замещающему AI на старте хода
  торговля открывается отдельно (`BeginTradeTurn`), `BeginPlayer` повторно не вызывается.
- Ни одного `UnityEngine.Random` в новом коде, влияющем на мир; seed — от авторитета.

---

## 8. Что добавлено к исходному запросу
| Тема | Зачем | Этап |
|---|---|---|
| Dev-платформа и отдельный профиль на `-mpid` | Steam нельзя запустить дважды; экземпляры не должны делить коллекцию | S03, S05 |
| Версия сборки (схема + отпечаток контента + версия + протокол) | разные правила/контент = рассинхрон | S07 |
| AppID 480 и чек-лист своего AppID | ключа пока нет | S04, S20 |
| Seed карты, онлайн-расстановка, проверка раскладки | одна карта у всех | S09 |
| Применение снимка без перезагрузки | без загрузочного экрана на каждом ходу | S12 |
| Таймер, пауза, переподключение, замена AI | MP-D5, MP-D7 | S18a, S18b |
| MP-сохранения | MP-D7 | S19 |
| Шрифт чата (Q1), Enter = чат | Unicode, MP-D9 | S00, S06 |
| Уведомление «твой ход», rich presence, лог сети, симулятор задержек | удобство и отладка | S20 |
| Меню паузы онлайн | клиент не должен ломать канон | S11c |
| Быстрый бой недоступен в онлайн-H-H | он автоматизирует людей | S17b |
