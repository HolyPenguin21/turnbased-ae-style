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
- `buildHash` = sha256 от строки `MatchSaveSchema.Hash + "|" + Application.version + "|" + NetProtocol.Version`.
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
| 24 | `MatchStartAck` | C→H | matchId | сцена клиента готова к расстановке |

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
| 51 | `LeaseGranted` | H→C | leaseId, deadlineUtcMs(0 = без таймера), envelope | начало хода этого клиента |
| 52 | `TurnSubmitted` | A→H | leaseId, envelope(Settled) | клиент нажал End Turn |
| 53 | `TurnRejected` | H→A | leaseId, reason, text | проверка не прошла → хост возвращает канон начала хода |
| 54 | `LeaseRevoked` | H→A | leaseId, reason(Timeout, Disconnected, HostDecision) | аренда снята |
| 55 | `TurnTimer` | H→* | playerId, deadlineUtcMs, paused(bool) | таймер изменился/пауза |
| 56 | `CanonRequest` | C→H | lastKnownSeq | клиент обнаружил разрыв `seq` или переподключился |
| 57 | `TurnStarted` | H→* | playerId, round, leaseId (пусто для хоста/AI) | начало хода любого игрока |

### 3.5 Решения (70–79)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 70 | `DecisionRequest` | A→H→владелец | decisionId(guid), leaseId, kind(enum DecisionKind), ownerPlayerId, deadlineUtcMs, payload |
| 71 | `DecisionResponse` | владелец→H→A | decisionId, choicePayload |
| 72 | `DecisionCancelled` | A→H→владелец | decisionId |

`DecisionKind`: `AntiAirFire`, `InitiativePurchase`, `ChallengeTurn` (резерв, испытание идёт через §3.7),
`Acknowledge` (сообщение владельцу, ответ не ждётся). Полезную нагрузку пишет `DecisionPayloadCodec`.
Таймаут или владелец `Lost` → арендатор применяет политику AI (`aa.SuggestedFire`, 0 жетонов и т.п.).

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
| `Strike` | fromQ, fromR, toQ, toR, kind(Air, Missile, Bomb) |
| `BuildingChanged` | q, r, ownerPlayerId, kindKey |
| `Notice` | text (короткое сообщение в ленту) |

Фильтр делает арендатор: событие попадает зрителю только если видно его туманом
(`VisionSystem.IsVisible(viewer, hex)` + тот же предикат скрытности, что у отображения армий).

### 3.7 Испытание и бой (100–129)
| id | Имя | Напр. | Поля |
|---|---|---|---|
| 100 | `EncounterOpen` | A→H→участник | encounterId, kind(Challenge, GroundBattle), seed, setupPayload, participants(playerIds) |
| 101 | `EncounterInput` | участник→H→A | encounterId, inputSeq, inputPayload |
| 102 | `EncounterStep` | A→H→участник | encounterId, stepSeq, inputPayload (принятый ввод любой стороны), digest(ulong) |
| 103 | `EncounterResync` | A→H→участник | encounterId, stepSeq, fullStatePayload |
| 104 | `EncounterClose` | A→H→участник | encounterId, resultPayload |

Авторитет — арендатор. Зеркало исполняет **тот же** ввод тем же методом (`ExecuteInput`) со своим
движком на том же seed и сверяет `digest`. Несовпадение → `EncounterResync`.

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
long   canonSeq          // растёт на 1 при каждом новом каноне
byte   phase             // 0 = Settled, 1 = AwaitingConfirmation
string currentPlayerId
string leaseHolderPlayerId
string schemaHash        // MatchSaveSchema.Hash
byte[] sha256            // от несжатого saveBytes
byte[] saveBytes         // MatchSaveCodec.Capture(...) — существующий формат сейва (сжимается кадром)
```
Проверка на приёме (в этом порядке, отказ = отбросить, запросить `CanonRequest`):
`matchId` совпадает → `schemaHash` совпадает → `canonSeq` > последнего применённого →
sha256 совпадает → `MatchSaveCodec.Decode` + `Validate` без исключений.
