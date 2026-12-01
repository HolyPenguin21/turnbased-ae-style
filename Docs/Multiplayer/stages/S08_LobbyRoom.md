# S08 — Детальное окно лобби (комната матча)

| Поле | Значение |
|---|---|
| Цель | собравшиеся игроки настраивают матч: слоты, фракции, цвета, колоды, AI, готовность, настройки хоста, чат, старт |
| Зависит от | S07 |
| Масштаб | новая функция + рефактор правил настройки матча |
| Объём | ~8 новых файлов, 4 изменённых, ~1000 строк + тесты |
| Офлайн-поведение | не меняется (рефактор правил проверяется существующими тестами) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Assets/Scripts/Setup/GameSetupModel.cs` | `PickRandomNickname`, `PickColorIndexForNewPlayer`, `PickRandomUnusedColorIndex`, `NamePool`, `DefaultColorIndicesByOrder` |
| `Assets/Scripts/Setup/GameSetupController.cs` | `ResolveRandomFactions`, `RandomizableFactions`, `RefreshAllColorOptions` |
| `Assets/Scripts/UI/Rows/PlayerRowUI.cs` | `Bind`, `ConfigureDeckSelection`, `RefreshDeckOptions`, `RefreshAvailableColors`, поля `nicknameField, colorDropdown, factionDropdown, controllerDropdown, removeButton, deckSelectionRoot, deckDropdown, editDecksButton` |
| `Assets/Scripts/Core/GameSession.cs` | `TryPrepareMatch` (как колода → `MatchLoadout`) |
| `Assets/Scripts/Cards/MatchLoadout.cs` | `CaptureState()` → `SavedDeck`, `FromState(SavedDeck, DeckRules)`, `TryBuildPool` |
| `Assets/Scripts/Saves/MatchSaveJson.cs` | `Serialize<T>` / `Deserialize<T>` (internal, доступны из Assembly-CSharp) |
| `Assets/Scripts/Saves/MatchWorldCodec.cs:76` | как сейв восстанавливает loadout: `MatchLoadout.FromState(x.loadout, new DeckRules(config.collectionDeckCatalog, config.collectionResearchCatalog))` |
| `Protocol.md` §3.2, `Messages.md` §3.2, `UI_Assembly.md` §2 | сообщения и окно |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Setup/PlayerSlotRules.cs` | вынесенные правила ника/цвета/фракции |
| `Assets/Scripts/Net/Core/Lobby/LobbyModel.cs` | `LobbySettings`, `LobbySlot`, `LobbyState`, `LobbyIntent` (типы ядра) |
| `Assets/Scripts/Net/Core/Lobby/LobbyRules.cs` | единственное место изменения состояния лобби |
| `Assets/Scripts/Net/Core/Messages/LobbyMessages.cs` | `LobbyStateMsg`, `LobbyIntentMsg` (+ DTO), регистрация |
| `Assets/Scripts/Multiplayer/LoadoutTransfer.cs` | колода ↔ байты |
| `Assets/Scripts/Multiplayer/LobbyRoomController.cs` | связка сессии, правил и UI |
| `Assets/Scripts/UI/Multiplayer/LobbyRoomUI.cs`, `LobbySlotRowUI.cs`, `LobbySettingsPanelUI.cs` | окно |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Setup/GameSetupModel.cs` | вызывать `PlayerSlotRules` вместо своих приватных методов |
| `Setup/GameSetupController.cs` | `ResolveRandomFactions` → `PlayerSlotRules.ResolveRandomFaction` |
| `UI/Rows/PlayerRowUI.cs` | `SetEditable(...)`, `ShowDeckLabel(...)` |
| `Core/GameSession.cs` | вынести «колода → MatchLoadout» в `BuildLoadout` |
| `UI/Multiplayer/LobbyBrowserUI.cs` | успех Create/Join → браузер закрывается без `Leave` и отдаёт `LobbyController` комнате (ответ владельца) |
| `UI/Menus/MainMenuController.cs` | поле `lobbyRoom`; порядок окон браузер → комната → браузер (ответ владельца) |
| `Multiplayer/LobbyController.cs` | одна функция данных лобби Protocol §4 для `Create` и комнаты (ответ владельца) |
| `Net/Core/NetMessages.cs` | регистрация `LobbyStateMsg`, `LobbyIntentMsg` |
| `Net/Core/INetPlatform.cs` | `ILobbyService.SetVisibility/SetMemberLimit/ShowInviteDialog`, `IPlatformIdentity.TryGetAvatar` (ответ владельца) |
| `Net/Core/Session/HostSession.cs` | `MaxMembers` (get/set), `SetPassword` (ответ владельца) |
| `Net/Dev/DevLobbyService.cs`, `Net/Dev/DevPlatformIdentity.cs` | реализации новых членов интерфейсов |
| `Net/Steam/SteamLobbyService.cs`, `Net/Steam/SteamPlatformIdentity.cs`, `Net/Steam/SteamNetPlatform.cs` | то же; `ShowInviteOverlay` → `SteamLobbyService.ShowInviteDialog`, свойство `SteamIdentity` удалить |
| `Editor/Tests/Core/LobbyControllerTests.cs`, `Editor/Tests/Net/DevLobbyServiceTests.cs` | заглушки платформы получают новые члены интерфейсов (ассерты не меняются) |
| `Docs/Multiplayer/UI_Assembly.md` §2 | новые поля окна и строки |
### Запрещено трогать
Сцены (окно собирает владелец), правила баланса, `MatchLoadout`.

## 3. Контракты (C#)
```csharp
namespace Game.Setup
{
    public static class PlayerSlotRules
    {
        public static readonly string[] NamePool;                         // перенос из GameSetupModel
        public static string PickNickname(System.Collections.Generic.IEnumerable<string> taken, System.Random rng);
        public static int PickColorIndex(int order, System.Collections.Generic.ICollection<int> taken, System.Random rng);
        public static Game.Players.Faction ResolveRandomFaction(Game.Players.Faction faction, System.Random rng); // Random → одна из IronConcord/Ashen/Vessels
        public static bool IsColorFree(int colorIndex, System.Collections.Generic.IEnumerable<int> takenByOthers);
    }
}
namespace Game.Net
{
    public enum LobbySlotKind : byte { Open, Closed, Human, Ai }
    public sealed class LobbySettings { public string Name; public int MapSize, Biome, TimerSeconds, MaxSlots; public LobbyVisibility Visibility; public bool HasPassword; }
    public sealed class LobbySlot
    {
        public int Index; public LobbySlotKind Kind; public NetPeerId Peer; public string Name;
        public int Faction, ColorIndex; public string DeckName; public bool DeckValid; public byte[] LoadoutBytes;
        public string AiDeckName; public bool Ready;
    }
    public sealed class LobbyState { public LobbySettings Settings; public LobbySlot[] Slots; public string MpSaveMatchId; public LobbyState Clone(); }
    public sealed class LobbyIntent
    { public LobbyIntentKind Kind; public int SlotIndex; public int IntValue; public string StringValue; public byte[] Payload; public LobbySettings Settings; }

    public interface ILobbyRuleHooks   // правила, которым нужны данные игры (ядро не видит типов игры)
    {
        bool ValidateLoadout(byte[] loadoutBytes, int faction, out string deckName);
        int PickColor(LobbyState state, int slotIndex);
        int RandomFaction();            // значение enum Faction для Random
    }

    public static class LobbyRules
    {
        public static bool Apply(LobbyState state, LobbyIntent intent, NetPeerId from, NetPeerId host, ILobbyRuleHooks hooks, out string error);
        public static bool CanStart(LobbyState state, out string reason);
        public static int Join(LobbyState state, NetPeerId peer, string name, ILobbyRuleHooks hooks);   // → индекс слота или -1
        public static void Leave(LobbyState state, NetPeerId peer);
    }
}
namespace Game.Multiplayer
{
    public static class LoadoutTransfer
    {
        public static bool TryBuild(Game.Players.PlayerSetupData draft, out byte[] bytes, out string deckName, out string error); // из своей коллекции
        public static bool TryRead(byte[] bytes, Game.Core.GameConfig config, out Game.Cards.MatchLoadout loadout, out string error);
    }
}
```
`PlayerRowUI` (добавить):
```csharp
public void SetEditable(bool nickname, bool color, bool faction, bool controller, bool deck, bool remove);
public void ShowDeckLabel(string deckName);   // режим только чтения: скрыть deckDropdown/editDecksButton, показать имя
```

### Уточнения плана (ответы владельца 2026-12-01, до начала шагов)
- **Границы (дополнены, таблица §2):** без `LobbyBrowserUI`/`MainMenuController` комната не открывается (Back/Hide браузера
  = `LobbyController.Leave` уничтожал лобби); данные лобби Protocol §4 собирает `LobbyController` — комната использует ту же
  функцию (без второй копии ключей).
- **Прощание:** хост при закрытии комнаты — `HostSession.Broadcast(Disconnect{HostLeft})`, затем `LobbyController.Leave`;
  клиент — `ClientSession.Send(Disconnect{Normal})`, затем `Leave` (хост получает `MemberLeft`, а не `Lost`). Делает
  `LobbyRoomController`; `MultiplayerServices` не меняется: Loopback, TCP и Steam доставляют кадры, отправленные до `Dispose`.
- **Ёмкость:** `HostSession.MaxMembers` (get/set, считает хоста); комната держит его = люди + Open-слоты, лишний вход получает
  `Reject(LobbyFull)` до `Welcome` (без строк чата). Участник, потерявший связь в комнате (до старта матча), сразу освобождает
  слот: `HostSession.Kick` → строки чата «lost connection» и «left» (вернуться без токена он всё равно не может).
- **Платформа (расширена):** `ILobbyService.SetVisibility(LobbyVisibility)`, `SetMemberLimit(int)`, `bool ShowInviteDialog()`
  (Steam — оверлей приглашения в текущее лобби; Dev — `false`, кнопка скрыта); `IPlatformIdentity.TryGetAvatar(NetPeerId)` →
  `object` (Steam — `Texture2D`, Dev — `null`; UI приводит к `Texture`, нет — аватар скрыт). `SteamNetPlatform.ShowInviteOverlay`
  переносится в `SteamLobbyService.ShowInviteDialog` (без дубля), `SteamNetPlatform.SteamIdentity` удаляется (аватары — через
  интерфейс). `HostSession.SetPassword(passwordHash)` — пароль для следующих входов (вошедших не касается).
- **Настройки комнаты:** хост меняет карту, биом, таймер, видимость, пароль и число слотов (`ChangeSettings`); при Invite only
  пароль очищается (как в диалоге создания). Сам пароль в `LobbyState` не хранится (только `HasPassword`): локальный интент
  хоста несёт его в `StringValue`, мост применяет `HostSession.SetPassword` и ключ `pwd`. Ключи `players`, `max`, `map`,
  `biome`, `timer`, `pwd` обновляются после каждого изменения состояния.
- **Слоты:** всегда 4 строки (`LobbyRules.SlotCount`); `Settings.MaxSlots` = число не-Closed слотов; `SlotsDropdown` (2–4) и
  кнопки Open/Close слота меняют одну величину (меньше занятых и меньше 2 — нельзя); лимит лобби платформы —
  `SetMemberLimit(MaxSlots)`. В строку добавлены `openSlotButton`, `closeSlotButton` (UI_Assembly §2).
- **Чат:** своих строк «joined»/«was kicked» шаг 4 не пишет — их пишет `ChatService` («joined»; Kick → «left»).
- **Случайность:** `PlayerSlotRules` берёт `System.Random` (и в офлайн-настройке) — подтверждено.
- **Тесты:** `GameSetupModel*` в проекте нет — поведение рефактора шага 1 закрепляют `PlayerSlotRulesTests` (+ полный EditMode).
- **AI-колоды онлайн:** только авторские колоды AI (`SetAiDeck` — имя, `null` = Random); колоды коллекции хоста AI-строке
  комнаты не предлагаются.

### Уточнения реализации (S08, 2026-12-01) — дополняют контракт, не меняют его
- **`ILobbyRuleHooks` сверх контракта:** `IsSelectableFaction(faction, human)` (человек не может взять Random: колода
  строится до матча — `SetFaction` на Random отклоняется), `IsSelectableColor`, `HumanFaction()` (первая фракция
  вошедшего — Iron Concord), `PickAiName(state)` (`PlayerSlotRules.PickNickname`). Реализация — `GameLobbyRuleHooks` в
  `LobbyRoomController.cs` (internal); `PickColor` — `PlayerSlotRules.PickColorIndex(slotIndex, цвета других занятых)`.
- **`LobbyRules` сверх контракта:** `SlotCount = 4`, `MinSlots = 2`, `HumanCapacity(state)` (люди + Open — значение
  `HostSession.MaxMembers`); `LobbyState.Create(settings)`, `SlotAt`, `SlotOf`, `Count`, `Occupied`; `LobbySlot.IsOccupied`.
  `SetDeck` с колодой, не прошедшей проверку, применяется (`DeckValid = false`, байты не хранятся) — слот не может быть
  Ready, Start недоступен. `SetFaction` человека сбрасывает колоду (её надо прислать заново), AI — `AiDeckName`.
  `SetColor` — человек свой слот / хост AI-слот. `CanStart` проверяет «хост — человек» как «слот 0 — Human» (хост
  садится первым). `ChangeSettings` не меняет имя лобби (пустое имя — прежнее).
- **Сообщения:** `LobbyIntentKind`/`LobbySlotKind` объявлены в `LobbyModel.cs`; DTO — `From`/`ToState`/`ToIntent`;
  в `Read` — не больше `SlotCount` слотов по порядку индексов, имя колоды ≤ 64, колода ≤ 64 КБ. `LoadoutBytes` по сети
  не рассылаются (остаются у хоста); `StringValue` у `ChangeSettings` (пароль) в сообщение не попадает.
- **`LobbyRoomController` сверх контракта:** `State`, `LocalSlot`, `LocalPeer`, `IsHost`, `IsOpen`, `Password`, `Version`
  (меняется только при изменении состояния — пинги не пересобирают выпадающие списки), события `Changed`/`Closed(reason)`,
  `Send(intent, out error)`, `ChangeSettings(settings, password, out error)`, `CanStart`, `RequestStart` (лог
  «[MP] Start requested»), `PingOf`, `Tick` (отказ клиента — `State = Rejected` — без события), `Leave`. Отклонённый
  интент клиента — хост отвечает ему `LobbyStateMsg` (окно отбрасывает показанное). Тексты закрытия: «The host closed
  the lobby.», «Connection to the host was lost.», «You were removed from the lobby.».
- **`LobbyController`:** `SettingsOf(options)`, `UpdateLobbyData(state)` (ключи + `SetMemberLimit` + `SetVisibility`;
  только для своего лобби), `RoomData` — общие ключи для `Create` и комнаты.
- **`PlayerRowUI` сверх контракта:** событие `DeckChanged` (выбор колоды и закрытие редактора колод; офлайн не
  подписан), `OfferCollectionDecksToAi` (комната — `false`), необязательное поле `deckLabel` (без него имя показывает
  неактивный список). `SetEditable` хранит право на колоду для `RefreshDeckOptions`.
- **Окно:** колода своего слота отправляется при первом показе и при смене фракции/колоды/закрытии редактора
  (`LoadoutTransfer.TryBuild`; ошибка сборки → `SetDeck` без колоды + текст в `statusText` на 4 с). Хост тоже нажимает
  Ready (CanStart: все люди). Пароль видит только хост (поле показывает текущий); при Invite only поле недоступно.
  `LobbyCreateDialogUI`: таблицы видимости/слотов/таймера, `Labels` и `Fill` стали internal — панель настроек
  использует их (без второй копии). Браузер: `Show(onClosed, onRoomEntered)`; без комнаты в сцене — поведение S07.
- **Тесты сверх §5:** `LobbyRulesTests.SlotsFollowMaxSlotsAndCapacity`, `…KickAndLeaveFreeTheSlot`,
  `…LobbyMessagesRoundTrip`, `…SessionFollowsCapacityAndPassword`; `LoadoutTransferTests.GarbageIsNotADeck`,
  `…ForeignFactionIsRefusedByTheLobbyHook` (чужая фракция → `ValidateLoadout == false`); `LobbyRoomControllerTests` (8:
  рассадка и данные лобби, отказ/применение интента, ёмкость с AI и Closed → `LobbyFull`, Kick и потеря освобождают
  слот, выход хоста → `HostLeft` без `ConnectionLost`, пароль/видимость/Invite only, вежливый выход клиента → `MemberLeft`,
  закрытие комнаты клиента по `HostLeft` и Kick). `LoadoutTransferTests` и `LobbyRoomControllerTests` требуют движка
  (`AssetDatabase`, `NetBuildInfo`, PlayerPrefs) — проходят только в Unity. Заглушки платформы `LobbyControllerTests`
  стали internal (общие с `LobbyRoomControllerTests`), `MemoryLobbies` запоминает данные/лимит/видимость.
- **Перепроверка:** устаревший комментарий `AttackTargetRef` (ссылка на удалённый `PickColorIndexForNewPlayer`), строки
  `DevTesting.md` (сценарий комнаты), примечание в S04 о перенесённых `ShowInviteOverlay`/`SteamIdentity`.

## 4. Шаги
1. **Рефактор (отдельный коммит, поведение офлайн то же):** перенести `NamePool`, `DefaultColorIndicesByOrder` и три
   приватных метода `GameSetupModel` в `PlayerSlotRules` (случайность — параметр `System.Random`; `GameSetupModel`
   передаёт `new System.Random()`; было `UnityEngine.Random` — для офлайна разница несущественна, поведение по смыслу то же).
   `GameSetupController.ResolveRandomFactions` → `PlayerSlotRules.ResolveRandomFaction`.
   `GameSession.TryPrepareMatch`: тело цикла «колода → `new MatchLoadout(deck, collection.Rules, collection.Owned)`» →
   `internal static bool BuildLoadout(PlayerSetupData p, out MatchLoadout loadout, out SavedDeck deck, out string error)`.
2. **`LoadoutTransfer`:**
   ```csharp
   public static bool TryBuild(PlayerSetupData draft, out byte[] bytes, out string deckName, out string error)
   {
       bytes = null; deckName = null;
       if (!GameSession.BuildLoadout(draft, out var loadout, out var deck, out error)) return false;
       bytes = System.Text.Encoding.UTF8.GetBytes(Game.Saves.MatchSaveJson.Serialize(loadout.CaptureState()));
       deckName = deck.name; return true;
   }
   public static bool TryRead(byte[] bytes, GameConfig config, out MatchLoadout loadout, out string error)
   {
       loadout = null; error = null;
       try
       {
           var state = Game.Saves.MatchSaveJson.Deserialize<Game.Progression.SavedDeck>(System.Text.Encoding.UTF8.GetString(bytes));
           var rules = new DeckRules(config.collectionDeckCatalog, config.collectionResearchCatalog);
           loadout = MatchLoadout.FromState(state, rules);
           if (!loadout.TryBuildPool(rules, out _, out error)) { loadout = null; return false; }
           return true;
       }
       catch (System.Exception ex) { error = ex.Message; return false; }
   }
   ```
   (Имя поля названия колоды в `SavedDeck` сверить с классом; если оно иное — использовать его.)
3. **`LobbyRules.Apply`** — таблица разрешений:
   | Интент | Кто может | Проверки | Эффект |
   |---|---|---|---|
   | `SetFaction` | владелец слота (человек) / хост (AI-слот) | значение — enum `Faction` | `Faction`, `DeckValid = false`, `Ready = false` |
   | `SetColor` | то же | `IsColorFree` | `ColorIndex`, `Ready = false` |
   | `SetDeck` | владелец слота | `hooks.ValidateLoadout(payload, faction)` | `LoadoutBytes`, `DeckName`, `DeckValid`, `Ready = false` |
   | `SetReady` | владелец слота | для `true`: `DeckValid` | `Ready` |
   | `AddAi` | хост | слот `Open` | `Kind = Ai`, цвет `hooks.PickColor`, фракция Random |
   | `RemoveSlot` | хост | слот `Ai` | `Kind = Open` |
   | `SetAiFaction`, `SetAiDeck` | хост | слот `Ai` | поле |
   | `OpenSlot`, `CloseSlot` | хост | слот не `Human` | `Kind` |
   | `ChangeSettings` | хост | — | `Settings`, у **всех** людей `Ready = false` |
   | `Kick` | хост | слот `Human`, не хост | `Kind = Open` (сессия кикает сама) |
   `CanStart`: занято ≥ 2 слотов (люди + AI); все люди `Ready` и `DeckValid`; цвета уникальны; хост — человек.
4. **`LobbyRoomController`:**
   ```text
   хост:  state = new LobbyState(settings из S07, слот 0 = хост)
          MemberJoined(peer) → LobbyRules.Join → Broadcast(LobbyStateMsg) → ChatBridge.PostSystem("<name> joined")
          MemberLeft/Kick     → LobbyRules.Leave → Broadcast
          LobbyIntentMsg(i, from) → if LobbyRules.Apply(state, i, from, hostPeer, hooks, out err) → Broadcast; else лог
          свои действия хоста → те же Apply локально (тот же код, from = hostPeer)
          после каждого изменения: Lobbies.SetData("players", занято); SetData настроек
   клиент: LobbyStateMsg → показать; действия → LobbyIntentMsg
   hooks (реализация в мосте): ValidateLoadout → LoadoutTransfer.TryRead; PickColor → PlayerSlotRules.PickColorIndex
   ```
5. **UI** (поля — UI_Assembly.md §2): `LobbySlotRowUI` содержит **существующий** `PlayerRowUI` (вложенный префаб) и
   добавляет аватар, звезду хоста, Ready, ping, Kick/Remove/Add AI. Строка привязывает к `PlayerRowUI` черновик
   `PlayerSetupData`, собранный из `LobbySlot`; колбэк `onChanged` строки сравнивает черновик со слотом и шлёт
   соответствующий `LobbyIntent`. Права редактирования: свой слот — фракция, цвет, колода; хост для AI — фракция, цвет,
   AI-колода; остальное — `SetEditable(false…)` и `ShowDeckLabel(slot.DeckName)`. Ник всегда только для чтения (из платформы).
   Колода своего слота: при выборе → `LoadoutTransfer.TryBuild` → `SetDeck`; «Edit decks» → как сейчас через
   `MainMenuController.OpenDeckBuilderFromSetup`.
   Чат — `ChatPanelUI` в режиме Docked, канал `Lobby`. Start (хост) — `CanStart`; до S09 — лог «Start requested».
   Leave: клиент → `Leave()`; хост → подтверждение «Close the lobby for everyone?» → `Disconnect(HostLeft)` всем.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `PlayerSlotRulesTests.*` | перенос проверок `GameSetupModel` (имя не повторяется, цвет по порядку, Random → реальная фракция) |
| `LobbyRulesTests.ClientCannotEditOthers` | клиент B шлёт SetFaction слоту A → false |
| `…ColorTaken` | SetColor на занятый → false |
| `…SettingsResetReady` | все Ready, хост ChangeSettings → все Ready == false |
| `…OnlyHostAddsAi` | клиент AddAi → false; хост → слот Ai |
| `…CanStartRules` | (нет Ready) false; (всё готово) true; (1 слот) false |
| `LoadoutTransferTests.RoundTrip` (EditMode, коллекция из фикстуры коллекции проекта) | колода → bytes → loadout: ключи и количества карт равны; чужая фракция → `ValidateLoadout == false` |
| существующие `GameSetupModel*` | зелёные |

## 6. Ожидаемый результат
Комната лобби полностью работает с 2–4 участниками и AI; Start готов к подключению в S09.

## 7. Критерии приёмки
- [x] Рефактор шага 1 — отдельный коммит, офлайн-тесты зелёные. - [x] Тесты §5 зелёные.
- [x] Вся логика изменения лобби — только в `LobbyRules.Apply/Join/Leave`.

## 8. Ручная проверка (владелец)
Три экземпляра Dev: вход/выход, смена фракции/цвета видна всем, Ready снимается при смене настроек, AI-слот,
Kick, колода чужой фракции не даёт Start, чат в комнате.

## 9. Стоп-условия
`SavedDeck` не сериализуется `MatchSaveJson` (ошибка проверки структуры) → стоп.

## 10. Не делать
Второй класс «строка игрока»; правки `MatchLoadout`; изменение баланса колод.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] тесты - [x] PROGRESS.md
