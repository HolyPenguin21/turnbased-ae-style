# Сетевой протокол

Все сообщения идут по одному надёжному упорядоченному каналу (Steam Sockets reliable / TCP).
Топология — звезда: клиент ↔ хост. Клиент никогда не шлёт другому клиенту напрямую; хост
ретранслирует. Значения `NetMessageType` **не переиспользуются и не перенумеровываются**: новое
сообщение — новое число в конце своего диапазона.

## 1. Кадр

```
ushort protocolVersion   // NetProtocol.Version, растёт при любом несовместимом изменении
ushort messageType       // NetMessageType
byte   flags             // bit0 = gzip, bit1 = chunk
int    payloadLength
byte[] payload           // NetWriter; при gzip — сжатый
```
- Кадр > 256 КБ после сжатия режется `NetChunker`: тип `Chunk` (5), поля
  `transferId:uint, index:ushort, count:ushort, totalLength:int, sha256:byte[32] (только в index 0), data:byte[]`.
  Сборщик отдаёт исходный кадр целиком; неполная передача удаляется через 30 с.
- Строки — UTF-8 с длиной `ushort`. Максимум: ник 32 символа, сообщение чата 200, название лобби 40.
- Чтение всегда с проверкой границ; ошибка разбора = закрыть соединение с `Disconnect(ProtocolError)`.

## 2. Идентичность и совместимость
- `NetPeerId` = SteamID64 (Steam) или случайный ulong (Dev).
- `PlayerId` (строка-GUID из `PlayerSetupData.PlayerId`) назначает **хост** при старте матча.
- `buildHash` = sha256 от строки `MatchSaveSchema.Hash + "|" + MatchSaveAssetManifest.ContentFingerprint
  + "|" + Application.version + "|" + NetProtocol.Version`. Хеш схемы сам по себе **не** ловит разный
  баланс: сохранение v2 намеренно переживает балансные правки (перебазирование каталога), поэтому нужен
  отпечаток контента. Правила, заданные кодом, отпечаток не покрывает → `Application.version` обязано
  меняться при каждой сборке с изменёнными правилами (пункт чек-листа релиза S20).
  Разные `buildHash` — вход в лобби запрещён (`Reject(VersionMismatch)`). То же значение пишется
  в данные лобби Steam ключом `ver`, и браузер фильтрует по нему.

## 3. Каталог сообщений

Направление: C→H клиент хосту, H→C хост клиенту, H→* всем клиентам, A→H арендатор хосту.

### 3.1 Сессия (1–19)
| id | Имя | Напр. | Поля | Когда |
|---|---|---|---|---|
| 1 | `Hello` | C→H | buildHash, displayName, passwordHash(sha256 или пусто), reconnectToken(или пусто), activeLeaseId(или пусто; S18) | сразу после соединения |
| 2 | `Welcome` | H→C | yourPeerId, sessionId, reconnectToken, rosterSnapshot | рукопожатие принято |
| 3 | `Reject` | H→C | reason(enum: VersionMismatch, WrongPassword, LobbyFull, Kicked, MatchInProgress, Banned), text | рукопожатие отклонено, затем закрытие |
| 4 | `Disconnect` | любое | reason, text | вежливое закрытие |
| 5 | `Chunk` | любое | см. §1 | служебное |
| 6 | `Ping` | H→C | sentAtMs | раз в 2 с |
| 7 | `Pong` | C→H | sentAtMs | ответ |
| 8 | `RosterUpdate` | H→* | members[]: peer, name, slotIndex, pingMs, state(Connected/Lost) | изменение состава/пинга |
| 9 | `Kick` | H→C | reason | хост исключил игрока |

Обрыв: нет данных 10 с → `Lost`; хост рассылает `RosterUpdate` + системное сообщение чата.

### 3.2 Лобби (20–39)
| id | Имя | Напр. | Поля | Когда |
|---|---|---|---|---|
| 20 | `LobbyStateMsg` | H→* | LobbyState целиком (settings + slots + mpSaveInfo) | после любого изменения |
| 21 | `LobbyIntentMsg` | C→H | intent(enum) + аргументы: SetFaction, SetColor, SetDeck(loadoutBytes), SetReady(bool), SetNickname | действие игрока в комнате |
| 22 | `LobbyHostIntent` | локально у хоста | AddAi, RemoveSlot, SetAiFaction, SetAiDeck, OpenSlot, CloseSlot, ChangeSettings, Kick | действия хоста (исполняются тем же `LobbyRules`, что и `LobbyIntent`) |
| 23 | `MatchStart` | H→* | matchId, roster[] (PlayerSetup DTO: playerId, peer или 0 для AI, nickname, colorIndex, faction, aiDeckName, selectedDeckId, loadoutBytes), mapSize, biome, weather(profile, seed), mapSeed, turnTimerSeconds, firstCanonSeq | хост нажал Start |
| 24 | `MatchStartAck` | C→H | matchId, layoutHash | сцена клиента готова к расстановке; хост сверяет раскладку карты |

`loadoutBytes` — `MatchLoadout`, сериализованный тем же кодом, что пишет его в сейв
(`MatchWorldCodec`/данные loadout). Хост проверяет: фракция = фракции слота,
`MatchLoadout.TryBuildPool(rules)` успешен.

### 3.3 Расстановка цитаделей (40–49)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 40 | `PlacementTurn` | H→* | playerId, validHexes[](q,r) |
| 41 | `PlacementChosen` | C→H | playerId, q, r |
| 42 | `PlacementDone` | H→* | playerId, q, r |

### 3.4 Канон и аренда хода (50–69)
| id | Имя | Напр. | Поля | Когда |
|---|---|---|---|---|
| 50 | `CanonUpdate` | H→* | `MatchSnapshotEnvelope` | новый канон (начало каждого хода человека, после принятия хода) |
| 51 | `LeaseGranted` | H→C | leaseId, baseCanonSeq, deadlineUtcMs(0 = без таймера), envelope (его canonSeq = baseCanonSeq) | начало хода этого клиента; повторная выдача после отказа/переподключения — **новый** leaseId и **новый** canonSeq |
| 52 | `TurnSubmitted` | A→H | leaseId, submissionId(guid), baseCanonSeq, envelope(Settled, canonSeq = 0) | клиент нажал End Turn; повтор той же отправки — тот же submissionId |
| 53 | `TurnRejected` | H→A | leaseId, submissionId, reason, text | проверка не прошла; следом хост выдаёт новую аренду с каноном начала хода |
| 54 | `LeaseRevoked` | H→A | leaseId, reason(Timeout, Disconnected, HostDecision) | аренда снята |
| 55 | `TurnTimer` | H→* | playerId, deadlineUtcMs, paused(bool) | таймер изменился/пауза |
| 56 | `CanonRequest` | C→H | lastKnownSeq | клиент обнаружил разрыв `seq` или переподключился |
| 57 | `TurnStarted` | H→* | playerId, round, leaseId (пусто для хоста/AI) | начало хода любого игрока |
| 58 | `TurnAccepted` | H→A | leaseId, submissionId, acceptedCanonSeq | ход принят; клиент снимает «Ending turn…» |

**Завершение аренды — одна операция хоста** (`OnlineTurnCoordinator.AcceptSubmission`):
1. Журнал отправок `(leaseId, submissionId) → результат`. Повтор уже обработанной отправки → тот же
   `TurnAccepted`/`TurnRejected` повторно, **без** повторного применения (EndPlayer и переход хода — один раз).
2. Проверки: аренда активна и `leaseId` совпадает; отправитель = peer арендатора; `baseCanonSeq` = выданному;
   конверт: `matchId`, фаза `Settled`, `perspectivePlayerId` = арендатор; **декодированный** снимок сверяется
   с конвертом и арендой: `MatchId`, набор `PlayerId` ростера, `Round`, `PlayerOrder`, `CurrentPlayerIndex`
   (= позиция арендатора), хеш раскладки карты (`HexMapLayout`) — равны выданному канону.
3. Успех: хост присваивает **новый** `canonSeq` (только хост нумерует каноны), записывает журнал, применяет
   снимок у себя, `TurnAccepted` арендатору, затем `CompleteRemoteTurn` → дальше обычный ход матча
   (следующий `CanonUpdate` получит следующий номер).
4. Отказ: запись в журнал, `TurnRejected`, новая `LeaseGranted` (новый leaseId, канон начала хода с новым
   `canonSeq`) — проверка «seq строго больше» на клиенте её пропускает.

### 3.5 Решения (70–79)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 70 | `DecisionRequest` | A→H→владелец | decisionId(guid), context{round, phase(StrategicTurnPhase), leaseId или пусто}, kind(enum DecisionKind), ownerPlayerId, deadlineUtcMs, payload |
| 71 | `DecisionResponse` | владелец→H | decisionId, choicePayload |
| 72 | `DecisionCancelled` | A→H | decisionId |
| 73 | `DecisionClosed` | H→A и H→владелец | decisionId, outcome(Answered, TimedOut, Cancelled, OwnerReplacedByAi), choicePayload (для Answered) |

`DecisionKind`: `AntiAirFire` (выбор: bool), `InitiativePurchase` (выбор: **упорядоченный список взносов**
`ResourceType[]` — ровно то, что игрок нажимал; хост применяет по одному
`PlayerRoot.PurchaseInitiativeToken(type)` и отклоняет весь выбор, если любой взнос не прошёл),
`Acknowledge` (сообщение владельцу, ответ не ждётся). Полезную нагрузку пишет `DecisionPayloadCodec`.

Контекст: решения вне аренды бывают (покупка инициативы идёт на хосте в фазе `AwaitingOrder`, аренды нет) —
поэтому `leaseId` необязателен, а устаревание проверяется по `round + phase + leaseId`.

**Жизненный цикл решения — арбитр хост.** Состояния `Open → Answered | TimedOut | Cancelled | OwnerReplacedByAi`.
Только хост переводит решение в конечное состояние и рассылает `DecisionClosed` обеим сторонам; запрашивающий
применяет **только** `DecisionClosed` (не сам `DecisionResponse`), поэтому поздний ответ после таймаута ничего не меняет.
Таймаут (владелец подключён, но не отвечает 60 с) → `TimedOut` → запрашивающий применяет политику AI.
Владелец `Lost` → решение остаётся `Open`, матч на паузе по правилу §3.9; закрывается по возвращению
(ответ) или по решению хоста «заменить AI» (`OwnerReplacedByAi`).

### 3.6 Лента хода (80–99)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 80 | `FeedBatch` | A→H→зритель | viewerPlayerId, canonSeq, events[] |

События (`FeedEventKind`, у каждого `atMs`):
| Kind | Поля |
|---|---|
| `TurnActivity` | playerId, activity(AiActivity или Human) |
| `ArmyPath` | armyId, ownerPlayerId, appearance(flag/colorIndex, isAir, isHidden=false), hexes[] (только видимые зрителю отрезки; разрыв = прыжок) |
| `ArmyAppeared` | armyId, ownerPlayerId, appearance, q, r |
| `ArmyGone` | armyId, q, r, reason(Destroyed, LeftView, Merged) |
| `BattleAt` | q, r, attackerOwnerId, defenderOwnerId, started(bool) / winnerOwnerId |
| `Strike` | from(q,r) **или пусто**, to(q,r) **или пусто**, kind(Air, Missile, Bomb) — каждый конец передаётся, только если виден зрителю; невидимый конец не раскрывается (стрелка «из тумана»/«в туман») |
| `BuildingChanged` | q, r, ownerPlayerId, kindKey |
| `Notice` | text (короткое сообщение в ленту) |

Фильтр делает арендатор: событие попадает зрителю только если видно его туманом
(`VisionSystem.IsVisible(viewer, hex)` + тот же предикат скрытности, что у отображения армий).
Уход армии в туман — по правилу `MapObservationSystem.CaptureDeparture`: зритель видит, **куда** армия
шагнула (конечная точка шага), но не содержимое гекса назначения; лента не раскрывает больше, чем это правило.

### 3.7 Испытание и бой (100–129)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 100 | `EncounterOpen` | A→H→участник | encounterId, kind(Challenge, GroundBattle), seed, setupPayload, participants(playerIds) |
| 101 | `EncounterInput` | участник→H→A | encounterId, inputSeq, inputPayload |
| 102 | `EncounterStep` | A→H→участник | encounterId, stepSeq, inputPayload (принятый ввод любой стороны), digest(ulong) |
| 103 | `EncounterResync` | A→H→участник | encounterId, upToStepSeq, journal[] (все принятые вводы 1..upToStepSeq с их digest) |
| 104 | `EncounterClose` | A→H→участник | encounterId, resultPayload |
| 105 | `EncounterResyncRequest` | участник→H→A | encounterId, mismatchStepSeq, localDigest |
| 106 | `EncounterFallback` | участник→H→A | encounterId, reason — зеркало не восстановилось, сторону берёт AI |

Авторитет — арендатор. Зеркало исполняет **тот же** ввод тем же методом (`Execute`) со своим
движком на том же seed и сверяет `digest`. **Пересинхронизация:** несовпадение → зеркало шлёт
`EncounterResyncRequest`, авторитет приостанавливает бой и отвечает `EncounterResync` (журнал), зеркало
**пересобирает** бой с нуля из исходного setup и того же seed и проигрывает журнал, сверяя каждый digest.
Совпало — бой продолжается, управление у игрока. Не совпало (системное расхождение setup/кода) →
`EncounterFallback`: авторитет ведёт эту сторону через AI до конца, зеркало показывает ход боя и итог.
**Итог боя в мир** (потери, отступление, захват/убийство, смена владельца построек, награды) применяет
**только** авторитет; зеркало никогда не вызывает финализацию столкновения и не меняет свой мир.

### 3.8 Чат (130–139)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 130 | `ChatSend` | C→H | clientMsgId, text |
| 131 | `ChatBroadcast` | H→* | msgId, senderPeer (0 = система), senderName, text, kind(Player, System), channel(Lobby, Match), timeUtcMs |
| 132 | `ChatHistory` | H→C | messages[] (последние 100 текущего канала) |

Хост: обрезка до 200 символов, удаление управляющих символов, лимит 5 сообщений за 5 с на игрока
(лишние отбрасываются с системным ответом только отправителю). Заглушение — локально у получателя.

### 3.9 Пауза и отключения (140–149)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 140 | `MatchPaused` | H→* | reason(PlayerLost), playerId, resumeDeadlineUtcMs |
| 141 | `MatchResumed` | H→* | — |
| 142 | `PlayerReplacedByAi` | H→* | playerId |
| 143 | `MatchAborted` | H→* | reason(HostLeft, Error), text |

**Единая политика отсутствующего игрока** (S13, S15, S17, S18 обязаны следовать ей):
| Ситуация | Поведение |
|---|---|
| Игрок подключён, но не отвечает (решение/ввод боя) | таймаут вида (решение 60 с, действие юнита 90 с) → политика AI для этого решения/действия |
| Игрок `Lost`, и он **нужен сейчас** (арендатор; владелец открытого решения; участник идущего боя/испытания; наступил его ход) | `MatchPaused`; всё связанное с ним ждёт (решения `Open`, бой приостановлен) до возвращения или решения хоста |
| Игрок `Lost`, но сейчас не нужен | без паузы; пауза начнётся, когда он понадобится |
| Хост выбрал «Replace with AI» | `PlayerReplacedByAi`; открытые решения → `DecisionClosed(OwnerReplacedByAi)` + политика AI; стороны боёв → AI |
| Игрок вернулся до решения хоста | `MatchResumed`; открытые решения переотправляются владельцу; бой — `EncounterResync` |

### 3.10 Итог матча (150–159)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 150 | `PlayerEliminated` | H→* | playerId, round |
| 151 | `MatchFinished` | H→* | winnerPlayerId (пусто = ничья), round |

Выбывание и победа в коде достижимы только на хосте (`EliminatePlayer` из `BeginPlayerTurn`; путь через
разрушение цитадели пока недостижим), а снимок в состоянии `_gameOver` снять нельзя (`MatchSaveEligibility`:
GameOver) — поэтому итог передаётся **этими сообщениями**, а не каноном.

## 4. Данные лобби Steam (для браузера; источник истины — `LobbyStateMsg`)
| Ключ | Значение |
|---|---|
| `game` | `rustmarch` (обязательно: AppID 480 общий для всех разработчиков) |
| `ver` | buildHash (первые 16 hex) |
| `name` | название лобби |
| `host` | ник хоста |
| `players` / `max` | занято / всего слотов |
| `map`, `biome`, `timer` | настройки |
| `pwd` | `1`, если задан пароль (сам пароль в данные лобби не пишется) |
| `state` | `lobby` / `ingame` |
| `mpsave` | matchId, если лобби продолжает MP-сохранение |

## 5. `MatchSnapshotEnvelope`
```
string matchId
long   canonSeq            // назначает ТОЛЬКО хост при публикации канона; в TurnSubmitted = 0
byte   phase               // 0 = Settled, 1 = AwaitingConfirmation
string perspectivePlayerId // = текущий игрок = CurrentViewerId внутри сейва (этого требует проверка сейва)
string leaseHolderPlayerId // пусто, если ход хоста/AI
string schemaHash          // MatchSaveSchema.Hash
byte[] sha256              // от несжатого saveBytes
byte[] saveBytes           // MatchSaveCodec.Capture(...) — существующий формат сейва (сжимается кадром)
```
**Три разных понятия — не смешивать:**
- *перспектива снимка* (`perspectivePlayerId`) — чей `CurrentViewerId` записан в сейв. `MatchSaveCodec.ValidateData`
  требует `CurrentViewerId == текущий игрок`, поэтому снимок всегда снимается с перспективой текущего игрока,
  даже если на машине-авторе зритель другой (параметр захвата, а не смена `VisionSystem.CurrentViewer`);
- *локальный зритель* — после применения всегда локальный игрок машины; в снимок не входит;
- *право действовать* — определяется **арендой** (есть активная `LeaseGranted` для этой машины) или тем, что это
  собственный ход хоста; не выводится из совпадения `PlayerId` текущего игрока с локальным.

Проверка на приёме (в этом порядке, отказ = отбросить, запросить `CanonRequest`):
`matchId` совпадает → `schemaHash` совпадает → `canonSeq` > последнего применённого →
sha256 совпадает → `MatchSaveCodec.Decode` + `Validate` без исключений → декодированные `MatchId`,
текущий игрок = `perspectivePlayerId`.
