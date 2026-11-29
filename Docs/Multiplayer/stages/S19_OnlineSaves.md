# S19 — MP-сохранения и продолжение онлайн-матча

**Цель.** Хост сохраняет онлайн-матч (авто и вручную), позже создаёт лобби из сохранения; игроки
занимают свои прежние слоты по SteamID; отсутствующих можно заменить AI.
**Зависит от:** S18. **Масштаб:** новая функция.
**Читать:** `Saves/MatchSaveStore.cs`, `Saves/MatchSaveApplication.cs`, `UI/Panels/MatchSaveSlotsUI.cs`,
`UI/Panels/GameMenuPanelUI.cs`, `Multiplayer/MatchSnapshotService.cs`, S07–S08, Protocol.md §4–§5.

## Шаги
1. Формат файла MP-сейва (не меняет одиночный формат): конверт JSON
   `{ mpFormat: 1, matchId, savedUtc, round, phase, currentPlayerId, roster: [{playerId, peer, nickname, wasAi}],
     settings: {mapSize, biome, timerSeconds}, saveBase64 }`, где `saveBase64` — байты
   `MatchSaveCodec.Capture` (тот же формат и хеш схемы). `Multiplayer/OnlineMatchSaveStore.cs` поверх
   **существующего** `MatchSaveStore` с каталогом `persistentDataPath/MpMatches` (класс уже принимает
   каталог — не писать второе хранилище файлов).
2. Автосохранение хоста: при каждом новом каноне фазы `Settled` (принятый ход клиента, ход своего
   человека в момент End Turn) — слот `auto` (один, перезаписывается). Фаза `AwaitingConfirmation` тоже
   пишется (конверт хранит фазу) — так продолжение начинается с начала хода текущего игрока.
3. Ручное сохранение: «Save» в меню паузы хоста → `MatchSaveSlotsUI` в режиме MP-каталога (тот же UI,
   параметр каталога/кодека); условие — `CanSaveMatch` текущей фазы. Клиенту — неактивно (S11).
4. Продолжение: `LobbyCreateDialogUI` → «Load saved online match…» → список MP-сейвов (название, раунд,
   игроки) → создаётся лобби с `mpsave=matchId`; комната лобби (S08) в режиме «продолжение»:
   слоты фиксированы из `roster` (фракции/цвета/колоды не меняются — только Ready); вошедший игрок с
   `peer` из ростера занимает свой слот автоматически; чужой peer — отказ `Reject(MatchInProgress)` с текстом
   «This lobby continues a saved match you are not part of»; хост может отметить отсутствующий слот «AI».
5. Start продолжения: хост декодирует сейв, `OnlineControlMapper` (с учётом «AI» для отсутствующих —
   через тот же `ReplaceWithAi` из S18), рассылает `MatchStart` в режиме продолжения (флаг + `firstCanonSeq`),
   все загружают сцену; хост применяет канон и рассылает `CanonUpdate`/`LeaseGranted` по фазе.
6. «Save and quit» в оверлее отключения (S18) — ручное сохранение + `MatchAborted(HostLeft)`.

## Тесты
- `OnlineMatchSaveStoreTests`: запись/чтение конверта; повреждённый файл → карантин (как у `MatchSaveStore`).
- `ContinueLobbyRulesTests`: слоты из ростера; чужой peer отклонён; отсутствующий → AI.
- Хеш схемы одиночного сейва не изменился.

## Ручная проверка (владелец)
Онлайн-матч 2 раунда → хост «Save» → все выходят → хост «Load saved online match» → клиент входит →
свой слот → Start → матч продолжается с того же хода, туман/руки/ресурсы на месте.
