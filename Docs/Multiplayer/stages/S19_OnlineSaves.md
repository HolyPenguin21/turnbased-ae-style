# S19 — MP-сохранения и продолжение онлайн-матча

**Цель.** Хост сохраняет онлайн-матч (авто и вручную), позже создаёт лобби из сохранения; игроки
занимают свои прежние слоты по SteamID; отсутствующих можно заменить AI.
**Зависит от:** S18. **Масштаб:** новая функция.
**Читать:** `Saves/MatchSaveStore.cs`, `Saves/MatchSaveApplication.cs`, `UI/Panels/MatchSaveSlotsUI.cs`,
`UI/Panels/GameMenuPanelUI.cs`, `Multiplayer/MatchSnapshotService.cs`, S07–S08, Protocol.md §4–§5.

## Шаги
1. Формат файла MP-сейва (не меняет одиночный формат): конверт JSON
   `{ mpFormat: 1, matchId, savedUtc, round, phase, currentPlayerId, resumeAction, roster: [{playerId, peer, nickname, wasAi}],
     settings: {mapSize, biome, timerSeconds}, saveBase64 }`, где `saveBase64` — байты
   `MatchSaveCodec.Capture` (тот же формат и хеш схемы; перспектива — текущий игрок, S10).
   `resumeAction`: `"none"` | `"completeTurn"` (см. шаг 2). `Multiplayer/OnlineMatchSaveStore.cs` поверх
   **существующего** `MatchSaveStore` с каталогом `ProfileStorage.Root/MpMatches` (класс уже принимает
   каталог — не писать второе хранилище файлов).
2. **Точки сохранения.** Принятый `Settled`-снимок клиента снят **до** завершающих эффектов хода
   (`StrategicTurnEffects.EndPlayer`, переход к следующему игроку выполняет хост после принятия). Если записать
   его как обычный `Settled`, после загрузки игрок снова получит управление на уже сданном ходу. Поэтому:
   - **автосохранение** — только в устойчивых точках начала хода: каждый опубликованный канон фазы
     `AwaitingConfirmation` (начало хода любого человека) и `Settled` собственного хода хоста при ручном сохранении;
     слот `auto` (один, перезаписывается); `resumeAction = "none"`;
   - принятый снимок клиента **никогда** не пишется как есть; если сохранение нужно между принятием и следующим
     началом хода (например, «Save and quit» в этот момент) — пишется он же с `resumeAction = "completeTurn"`:
     при продолжении хост применяет снимок и **сразу** вызывает `CompleteRemoteTurn` (без выдачи аренды);
   - «Save and quit» во время обрыва — последний опубликованный канон (S18).
3. Ручное сохранение: «Save» в меню паузы хоста → `MatchSaveSlotsUI` в режиме MP-каталога (тот же UI,
   параметр каталога/кодека). Сохраняется: в собственный ход хоста — текущее состояние (`CanSaveMatch`,
   Settled); в остальное время — последний опубликованный канон (с его фазой и `resumeAction`). Клиенту — неактивно (S11).
4. Продолжение: `LobbyCreateDialogUI` → «Load saved online match…» → список MP-сейвов (название, раунд,
   игроки) → создаётся лобби с `mpsave=matchId`; комната лобби (S08) в режиме «продолжение»:
   слоты фиксированы из `roster` (фракции/цвета/колоды не меняются — только Ready); вошедший игрок с
   `peer` из ростера занимает свой слот автоматически; чужой peer — отказ `Reject(MatchInProgress)` с текстом
   «This lobby continues a saved match you are not part of»; хост может отметить отсутствующий слот «AI».
5. Start продолжения — строгий порядок (замена на AI **после** восстановления: если заменить текущего игрока до
   него, `GameTurnState.ValidateHumanTurn` отклонит снимок — текущий обязан быть живым человеком):
   а) хост декодирует сейв, `OnlineControlMapper` — **все** люди из ростера остаются людьми (отсутствующие —
      `RemoteHuman`); рассылает `MatchStart` в режиме продолжения (флаг + `firstCanonSeq`), все загружают сцену;
   б) хост восстанавливает снимок как человеческий ход с `mayAct = false` (ввод заблокирован у всех);
   в) в `ITurnAuthority.OnRestoreCompleted` (S10 шаг 6): выполнить `resumeAction` (`completeTurn` →
      `CompleteRemoteTurn`);
   г) затем замены на AI отмеченных хостом слотов (`ReplaceWithAi` из S18): если заменяется игрок, чей ход сейчас
      начинается (фаза `AwaitingConfirmation`), — его ход идёт как ход AI через `PresentAiTurnStart` с открытием
      торговли (S18 шаг 7); остальные заменяются без влияния на текущий ход;
   д) дальше по фазе: `AwaitingConfirmation` текущего удалённого человека → `LeaseGranted`; своего — свой ход;
      остальным — `CanonUpdate`. Нумерация канонов продолжается с `firstCanonSeq`.
6. «Save and quit» в оверлее отключения (S18) — ручное сохранение + `MatchAborted(HostLeft)`.

## Тесты
- `OnlineMatchSaveStoreTests`: запись/чтение конверта; повреждённый файл → карантин (как у `MatchSaveStore`).
- `ContinueWithReplacedCurrentTests`: сейв фазы `AwaitingConfirmation`, текущий игрок отмечен «AI» → снимок
  проходит проверку (замена после восстановления), ход идёт как ход AI, стартовые эффекты не применены дважды;
  первый обмен ресурсов замещающего AI проходит (торговля открыта).
- `OnlineResumePointTests`: сейв с `resumeAction = completeTurn` → после продолжения ход сдавшего игрока не
  возобновляется, `CompleteRemoteTurn` вызван один раз; сейв фазы AwaitingConfirmation → текущий игрок получает
  аренду с начала хода; автосохранение не пишет принятый `Settled` клиента.
- `ContinueLobbyRulesTests`: слоты из ростера; чужой peer отклонён; отсутствующий → AI.
- Хеш схемы одиночного сейва не изменился.

## Ручная проверка (владелец)
Онлайн-матч 2 раунда → хост «Save» → все выходят → хост «Load saved online match» → клиент входит →
свой слот → Start → матч продолжается с того же хода, туман/руки/ресурсы на месте.
