# S08 — Детальное окно лобби (комната матча)

**Цель.** Окно, где собравшиеся игроки настраивают матч: слоты, фракции, цвета, колоды, AI,
готовность, настройки хоста, чат, старт. Хост — авторитет состояния лобби.
**Зависит от:** S07. **Масштаб:** новая функция + рефактор настройки матча.
**Читать:** `Setup/GameSetupModel.cs`, `Setup/GameSetupController.cs`, `UI/Rows/PlayerRowUI.cs`,
`Core/GameSession.cs` (`TryPrepareMatch`, `AssignAiDecks`), `Cards/MatchLoadout.cs`,
`Progression/` (коллекция, `DefaultDeck`, `GetDeck`), Protocol.md §3.2, UI_Assembly.md «LobbyRoomWindow».

## Поведение окна
```
┌ Lobby: <название> ───────────────────── [Invite] [Leave] ┐
│ Слоты (2–4)                                    │ Настройки (хост правит, другие видят) │
│ ★ [ава] Ник  Фракция▼ Цвет▼ Колода▼  ✔Ready  42ms │ Map size▼  Biome▼  Turn timer▼        │
│   [ава] Ник  …                       ✖       [Kick]│ Visibility▼  Password[____]          │
│   AI  Faction▼ Цвет▼ AI deck▼              [Remove]│                                       │
│   (open slot)                     [Add AI] (хост) │ Чат (ChatPanel, Docked)               │
│                                                    │                                       │
│                             [Ready] / [Start] (хост) │                                    │
└────────────────────────────────────────────────────────────────────────────────────────────┘
```
- Свой слот: ник (из платформы, только чтение), фракция (без Random — Random разрешается хостом при
  старте, как в `GameSetupController.ResolveRandomFactions`; допускается Random), цвет (только
  свободные), колода (из своей коллекции, фильтр по фракции, кнопка Edit decks → конструктор колод,
  как `MainMenuController.OpenDeckBuilderFromSetup`).
- Чужие слоты: всё только чтение; колода — название.
- Хост: Add AI в пустой слот, Remove AI, фракция/цвет/колода AI (как сейчас для AI в `PlayerRowUI`),
  Kick игрока, настройки справа, Start.
- Ready: игрок подтверждает готовность. **Любое** изменение настроек хостом или своего слота
  снимает Ready у затронутых (у всех — при смене настроек).
- Start активен, если: людей ≥ 1 кроме хоста или есть AI (всего ≥ 2 слота занято), все люди Ready,
  у всех людей валидная колода (хост проверил), цвета уникальны.
- Invite → оверлей Steam (Dev — скрыта). Leave: клиент выходит; хост — подтверждение «Close the lobby
  for everyone?» → `Disconnect(HostLeft)` всем.
- Вход нового игрока: свободный слот, случайный свободный цвет, фракция по умолчанию `IronConcord`.

## Шаги
1. **Рефактор (отдельный коммит, без смены поведения):** правила из `GameSetupModel` —
   `PickRandomNickname`, `PickColorIndexForNewPlayer`, `PickRandomUnusedColorIndex`, проверка
   уникальности цвета — вынести в статический класс `Setup/PlayerSlotRules.cs` (принимает список
   занятых значений и `System.Random`/функцию случайности). `GameSetupModel` вызывает его. Тесты
   `GameSetupModel*` зелёные.
2. Ядро лобби (`Game.Net.Core/Lobby/`, без типов игры): `LobbySettings { mapSize:int, biome:int,
   timerSeconds, visibility, hasPassword, maxSlots }`, `LobbySlotState { index; kind (Open, Closed, Human, Ai);
   peer; name; faction:int; colorIndex; deckName; deckValid; aiDeckName; ready; }`, `LobbyState`,
   `LobbyIntent` (Protocol.md §3.2), `LobbyRules.Apply(state, intent, fromPeer, isHost) → (newState, error)`
   — **единственное** место изменения состояния лобби (и для хоста, и для клиента-интента).
   Числа `faction`/`mapSize`/`biome` — значения enum игры, мост приводит типы.
   `LobbyRules` переиспользует `PlayerSlotRules` через делегат (ядро не видит игру) — либо
   `PlayerSlotRules` кладётся в ядро, если не зависит от типов игры (предпочтительно: только int).
3. Колода клиента: при выборе колоды клиент строит `MatchLoadout` из своей коллекции **тем же кодом**,
   что `GameSession.TryPrepareMatch` (шаг 4 S09 делит этот метод; на этом этапе вынести только
   «колода → MatchLoadout» в `GameSession.BuildLoadout(PlayerSetupData, out error)` и вызвать из
   `TryPrepareMatch`). Сериализация loadout в `byte[]` — тем же кодом, что пишет loadout в сейв
   (найти в `Saves/MatchWorldCapture.cs`/`MatchWorldCodec.cs`; вынести метод, не копировать).
   Хост: декодировать, проверить фракцию и `TryBuildPool` → `deckValid`.
4. `Multiplayer/LobbyRoomController.cs`: подписки на `LobbyStateMsg`/`LobbyIntentMsg`; хост
   применяет `LobbyRules`, рассылает `LobbyStateMsg`, обновляет данные лобби Steam (players/max/настройки);
   клиент отправляет интенты и рисует присланное состояние.
5. UI: `UI/Multiplayer/LobbyRoomUI.cs`, `LobbySlotRowUI.cs`, `LobbySettingsPanelUI.cs`.
   `LobbySlotRowUI` **включает существующий** `PlayerRowUI` (вложенный префаб) для ника/цвета/фракции/
   колоды и добавляет аватар, Ready, ping, звезду хоста, Kick/Remove. В `PlayerRowUI` добавить
   `SetEditable(bool nickname, bool color, bool faction, bool controller, bool deck, bool remove)` и
   `ShowDeckLabel(string)` (режим только чтения); изменения строки уходят через уже существующий
   колбэк `onChanged` → `LobbySlotRowUI` превращает разницу в `LobbyIntent`. Отдельного «второго»
   ряда игрока не создавать.
6. Чат: `ChatPanelUI` в режиме `Docked`, канал `Lobby`.
7. Start (хост): `LobbyRules.CanStart` → переход к S09 (`OnlineMatchLauncher.StartAsHost(state)`);
   до S09 кнопка показывает «Not implemented yet» в логе (без игровых последствий).

## Тесты
- `PlayerSlotRulesTests` (перенос существующих проверок `GameSetupModel`).
- `LobbyRulesTests`: вход в свободный слот; цвет занят → ошибка; смена настроек снимает Ready у всех;
  клиент не может менять чужой слот/настройки; Kick; AI-слот только хост; CanStart по всем условиям.
- `LoadoutTransferTests`: колода → bytes → loadout у «хоста» идентичен (кол-во и ключи карт); чужая
  фракция → `deckValid=false`.

## Ручная проверка (владелец)
Три экземпляра Dev: вход/выход, смена фракции/цвета видна всем, Ready снимается при смене настроек,
AI-слот, Kick, колода с неверной фракцией не даёт Start, чат.
