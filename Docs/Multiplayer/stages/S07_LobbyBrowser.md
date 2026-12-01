# S07 — Окно выбора лобби в главном меню

| Поле | Значение |
|---|---|
| Цель | кнопка «Multiplayer» открывает браузер: список (включая лобби друзей), фильтры, обновление, создание, вход с паролем, приглашения |
| Зависит от | S05, S06 |
| Масштаб | новая функция + правка меню |
| Объём | ~6 новых файлов, 2 изменённых, ~700 строк; окна собирает владелец |
| Офлайн-поведение | не меняется (новая кнопка в меню) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Assets/Scripts/UI/Menus/MainMenuController.cs` | `Awake`, `OnNewGameClicked`, `Update` (Space = New Game), `OnSlotsClosed` (образец возврата в меню) |
| `Assets/Scripts/Setup/GameSetupController.cs` | `PopulateMapDropdowns` (вынести) |
| `Assets/Scripts/UI/Collection/CollectionScreensUI.cs:459` | `ShowMessage(Transform, string)` — единственный способ показать ошибку |
| `Assets/Scripts/UI/Utilities/UIFocusUtility.cs` | `SetModal(owner, root, ModalBlock, focus, sceneControls)` |
| `Assets/Scripts/Saves/MatchSaveSchema.cs`, `Saves/MatchSaveAssetManifest.cs` | `MatchSaveSchema.Hash`, `ContentFingerprint` |
| `Protocol.md` §2, §4; `UI_Assembly.md` §1 | buildHash, данные лобби, иерархия окна |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/NetBuildInfo.cs` | buildHash |
| `Assets/Scripts/Multiplayer/LobbyController.cs` | логика браузера (без MonoBehaviour) |
| `Assets/Scripts/UI/Multiplayer/LobbyBrowserUI.cs`, `LobbyBrowserRowUI.cs`, `LobbyCreateDialogUI.cs`, `LobbyPasswordPromptUI.cs` | окна |
| `Assets/Scripts/UI/Utilities/MapOptionsDropdowns.cs` | вынесенное заполнение выпадающих списков карты/биома |
| `Assets/Editor/Tests/Core/NetBuildInfoTests.cs`, `LobbyControllerTests.cs` | тесты |
### Изменить
| Файл | Что |
|---|---|
| `UI/Menus/MainMenuController.cs` | поле `lobbyBrowser`, `OnMultiplayerClicked`, ранняя Dev-инициализация в `Awake`, вход по приглашению |
| `Setup/GameSetupController.cs` | `PopulateMapDropdowns` → вызов `MapOptionsDropdowns.Populate(...)` (поведение то же) |
| `Multiplayer/MultiplayerServices.cs` | `TakeLaunchLobbyId()` — вход по `+connect_lobby` один раз за процесс (шаг 5); `EndSession()`, `internal Initialize(...)`, приглашения `InviteReceived` (уточнения ниже) |
| `Saves/MatchSaveAssetManifest.cs` | `MatchSaveAssets.ContentFingerprint` (одна строка, §3) |
### Запрещено трогать
Сцены (кнопку и окно собирает владелец), `GameSetupModel`, кампанию.

## 3. Контракты (C#)
```csharp
namespace Game.Multiplayer
{
    public static class NetBuildInfo
    {
        // sha256 hex от: MatchSaveSchema.Hash + "|" + ContentFingerprint + "|" + Application.version + "|" + NetProtocol.Version
        public static string Hash { get; }      // ленивый, кэшируется
        public static string Short16 => Hash.Substring(0, 16);
    }

    public sealed class LobbyController
    {
        public LobbyController(Game.Net.INetPlatform platform, System.Func<long> clockMs);
        public void Search(Game.Net.LobbySearchFilter filter, System.Action<System.Collections.Generic.IReadOnlyList<Game.Net.LobbyInfo>, string> done);
        public void Create(CreateLobbyOptions options, System.Action<bool, string> done);      // ok, error
        public void Join(Game.Net.LobbyInfo lobby, string password, System.Action<bool, string> done);
        public void Leave();
    }

    public sealed class CreateLobbyOptions
    {
        public string Name; public Game.Net.LobbyVisibility Visibility; public string Password; // null = без пароля
        public int MaxSlots; public Game.Terrain.MapSize MapSize; public Game.Terrain.Biome Biome; public int TurnTimerSeconds;
    }
}
namespace Game.UI
{
    public static class MapOptionsDropdowns
    {
        public static void Populate(TMPro.TMP_Dropdown size, TMPro.TMP_Dropdown biome,
            Game.Terrain.MapSize currentSize, Game.Terrain.Biome currentBiome,
            System.Action<Game.Terrain.MapSize> onSize, System.Action<Game.Terrain.Biome> onBiome);
    }
}
```
`ContentFingerprint`: манифест уже загружается в `Saves/MatchSaveAssetManifest.cs`, класс `MatchSaveAssets`,
приватное свойство `Manifest` (`Resources.Load<MatchSaveAssetManifest>(ResourceName)`). Добавить туда же одну строку
`internal static string ContentFingerprint => Manifest.ContentFingerprint;` и использовать её (путь ресурса не дублировать).
Файл `Saves/MatchSaveAssetManifest.cs` — в таблице «Изменить».

### Уточнения плана (ответы владельца 2026-12-01, до начала шагов)
- **Закрытие сессии:** `MultiplayerServices.EndSession()` (public) — `ChatBridge.Stop`, закрыть сессию хоста/клиента и её
  транспорт; платформа остаётся. `Shutdown` закрывает сессию через него (после отписки от приглашений и обнуления полей;
  `ChatBridge.Stop` по-прежнему первое действие с эффектом). `LobbyController.Leave()` = `EndSession` +
  `Lobbies.Leave()`; при ошибке `Lobbies.Create`, отказе входа или таймауте — то же, затем `done(false, текст)`.
- **Тестируемость:** хвост `TryInitialize` (кодек, платформа, `LaunchLobbyId`, подписка на приглашения, скрытый объект)
  вынесен в `internal static void Initialize(INetPlatform platform, string launchLobbyId, bool tickRunner)`. Игра вызывает
  его с `tickRunner: true`; тесты — с `false` (в EditMode `DontDestroyOnLoad` недоступен) и тикают `MultiplayerServices.Tick()`.
  Хост в тестах входа — отдельный `HostSession` на том же `LoopbackNetwork` (сервисы держат одну сессию).
- **Приглашения во время игры:** `MultiplayerServices` при инициализации подписывается на `Lobbies.JoinRequestedExternally`
  (отписка в `Shutdown`). В сцене `MainMenu` — `public static event Action<string> InviteReceived` (меню открывает браузер и
  входит); в любой другой сцене — `CollectionScreensUI.ShowMessage(..., "Finish or leave the current match to join")`,
  приглашение отбрасывается. `+connect_lobby` — через `TakeLaunchLobbyId()` (шаг 5).
- **Мелкие уточнения:** (1) в `Create` нет `transport.Listen()` — его вызывает `HostSession.Start` (S05). (2) `LobbyController`
  получает `public void Tick()` (зовёт `LobbyBrowserUI.Update`): у `ClientSession` нет события отказа (`State = Rejected`), а
  таймаут 15 с считается по часам контроллера. (3) `ConnectionLost` во время входа (обрыв или 10 с тишины сессии) — тоже
  `"Host is not responding."`. (4) Чат клиента запускается синхронно в обработчике `ClientSession.Connected` — он вызывается
  при разборе `Welcome`, раньше кадра `ChatHistory` из того же опроса, поэтому история не теряется. (5) Комментарий о Space
  в `MainMenuController.Update` устарел после S06 (клавиатура не даёт Submit) — поправить, поведение не менять. (6) Back в
  браузере = `Leave` (без комнаты S08 созданное лобби иначе осталось бы висеть).

### Уточнения реализации (S07, 2026-12-01) — дополняют контракт, не меняют его
- **`NetBuildInfo`:** кэш — вложенный класс с `static readonly string` и явным статическим конструктором (вычисляется при
  первом чтении); `MatchStateInventory` такую константу не учитывает — записи не нужно. Хеш — `MatchSaveCodec.Sha256`
  (тот же sha256 hex, что у сейвов). Тест `HashIsStable` требует движка (`Application.version`, манифест из `Resources`).
- **`LobbyController` сверх контракта:** `Tick()`, `IsJoining`, константы текстов (`HostNotRespondingText`, …,
  `RefusedText` = «The host refused the connection.» для `Kicked`/`Banned`/`TokenPeerMismatch`), `JoinTimeoutMs`,
  `HostedLobbyId`; `internal PasswordHash` (sha256 hex пароля — `Hello.PasswordHash` у клиента и хоста) и `RejectText`.
  `Search` копирует фильтр и подставляет `BuildHash = NetBuildInfo.Short16`, если он не задан. `Create` и `Join` сначала
  вызывают `Leave()` (прежнее лобби, сессия, ожидающий вход). Исключение при запуске хоста → `"Could not start the lobby: …"`.
  Таймаут 15 с отсчитывается от вызова `Join` (покрывает и вход в лобби платформы). После входа в лобби платформы
  `InGame` проверяется ещё раз по свежим данным. `HostLeft` во время входа — тоже «Host is not responding.». Поздние ответы
  платформы после `Leave` игнорируются (номер попытки создания, ссылка на ожидающий вход). Данные лобби — Protocol §4 без
  `game`: этот ключ ставит сам модуль Steam (`SteamConfig.GameKey`), Dev-реестру он не нужен.
- **`MultiplayerServices`:** `SteamPlatformName` стал public (подпись платформы в браузере), `InviteOutsideMenuText`;
  приглашение в сцене `MainMenu` без подписчиков — только строка в логе.
- **`MainMenuController`:** ранняя инициализация — при `-mpdev` **или** `+connect_lobby` (без неё вход по приглашению
  при запуске невозможен: `LaunchLobbyId` появляется только после `TryInitialize`). `Start` берёт `TakeLaunchLobbyId()` только при
  назначенном `lobbyBrowser`. Браузер открывается только из видимого главного меню (как `OnContinueClicked`); приглашение,
  пришедшее при другом открытом экране, — «Close the open screen to accept the invite.».
- **Окна:** фильтры по умолчанию — полные скрыты, с паролем показаны; `emptyText` — «Searching…»/«No lobbies found»; ошибка
  поиска — `ShowMessage`, ответ устаревшего поиска игнорируется. Окно пароля остаётся открытым во время входа и показывает
  «Wrong password» в `errorText`; приглашение в защищённое лобби — сначала без пароля, по отказу `WrongPassword` — окно пароля.
  Cancel/Esc в окне пароля или создания во время операции — `Leave`. Диалог создания: по умолчанию 4 слота, Medium/Arid,
  таймер Off; при Invite only пароль очищается и недоступен; пустое имя → «<ник>'s game». После создания список обновляется.
  Строке добавлено необязательное поле `friendIcon` (UI_Assembly §1 дополнен). Подписи таймера — одна функция
  `LobbyBrowserRowUI.TimerLabel`.
- **Тесты сверх §5:** `LobbyControllerTests.CreateFailureEndsTheSession`, `…JoinKeepsTheHostsChatHistory` (история чата
  хоста доходит до клиента), `…InGameLobbyIsNotJoined`, `…LaunchLobbyIsTakenOncePerProcess`, `…RejectReasonsHaveTheirTexts`.
  Тесты с `NetBuildInfo`/`ChatBridge` (PlayerPrefs) требуют движка — проходят только в Unity. Тестов `GameSetup*` в проекте нет:
  рефактор шага 1 проверен компиляцией, полным EditMode и сверкой кода.
- **Для S08:** число игроков в данных лобби остаётся 1 (обновление — S08); потеря соединения клиента после входа в S07 не
  обрабатывается; при запуске по приглашению окно наград коллекции (`CollectionRewardUI`), если открыто, блокирует вход
  (сообщение «Close the open screen…»).

### Перепроверка S07 (2026-12-01)
- **Утечка транспорта:** `MultiplayerServices.StartHost` присваивал `sessionTransport` после `HostSession.Start`; если `Listen`
  бросал исключение, транспорт (у Dev — TCP с потоком) не освобождался никем. Теперь сервисы владеют транспортом с начала
  вызова, `EndSession` его освобождает. Тест `LobbyControllerTests.HostStartFailureReleasesTheTransport`.
- **Своё лобби:** браузер не предлагает вход в лобби, созданное отсюда (`LobbyController.HostedLobbyId`): `Join` сначала
  вызывает `Leave` и уничтожил бы его.
- **Загрузка сцены:** браузер не открывается во время `SceneLoadCurtain.IsLoading` (приглашение в этот момент — сообщение).
- **Дубль ключа `game`:** `LobbyController.GameKey` удалён — ключ принадлежит модулю Steam.
- **Комментарий** `MatchSaveAssetManifest.ContentFingerprint` («только для сборщика») поправлен: отпечаток входит в хеш сборки.
- Проверено без изменений: вложенные диалоги внутри браузера остаются активными (`UIFocusUtility.SuspendBranch` гасит только
  соседние ветки); профиль Dev включается до всех читателей `ProfileStorage.Root` (MainMenu — первая сцена сборки, чтения
  идут после `InitializeMultiplayerAtLaunch`); перезагрузка домена при входе в Play Mode включена — кэш `NetBuildInfo` не
  устаревает; чат — только через `ChatBridge` (`Game.Net.Chat` вне моста, UI чата и тестов не используется); старые ответы
  поиска Steam («Cancelled by a newer search.») отбрасываются по номеру поиска; `Leave`/`EndSession` изнутри `Tick` сессии
  безопасны; `MatchStateInventory` — новые поля в записи `MultiplayerServices`, событие пропускается сканером.

## 4. Шаги
1. **`MapOptionsDropdowns.Populate`** — перенести тело `GameSetupController.PopulateMapDropdowns` (enum-значения
   `MapSize` по позиции массива, `Biome` по ординалу) в статический метод; `GameSetupController` вызывает его с
   `_model.MapSize/_model.Biome` и сеттерами модели. Отдельный коммит «refactor», поведение то же.
2. **`NetBuildInfo.Hash`** — см. §3; тест проверяет, что хеш 64 hex-символа и одинаков при повторном вызове.
3. **`LobbyController`:**
   ```text
   Create(o):
     transport = platform.CreateTransport(); transport.Listen()
     MultiplayerServices.StartHost(transport, o.Password == null ? null : Sha256(o.Password), o.MaxSlots, NetBuildInfo.Hash)
     data = { game=rustmarch, ver=NetBuildInfo.Short16, name, host=Identity.DisplayName, players=1, max=o.MaxSlots,
              map, biome, timer, pwd=(o.Password != null ? "1" : "0"), state=lobby }
     platform.Lobbies.Create({ Name, Visibility, MaxMembers = o.MaxSlots, Data = data }, (ok, id, err) => done(ok, err))
     ChatBridge.Start(MultiplayerServices.Host, isHost: true)
   Join(lobby, password):
     if lobby.InGame → done(false, "The match has already started.")
     platform.Lobbies.Join(lobby.Id, (ok, info, err) =>
        if !ok → done(false, err)
        transport = platform.CreateTransport(); MultiplayerServices.StartClient(transport, NetBuildInfo.Hash)
        Client.Connect(info.HostAddress, Identity.DisplayName, password == null ? null : Sha256(password), null, default)
        ждать Connected → ChatBridge.Start(Client, false); done(true)
             | Rejected(r) → Leave(); done(false, текст по r)
             | 15 с без ответа → Leave(); done(false, "Host is not responding."))
   Тексты ошибок: WrongPassword → "Wrong password", LobbyFull → "Lobby is full",
                  VersionMismatch → "Version mismatch: update the game", MatchInProgress → "The match has already started."
   ```
4. **UI-окна** (поля — UI_Assembly.md §1):
   - `LobbyBrowserUI.Show(Action onClosed)`: `UIFocusUtility.SetModal(this, root, ModalBlock.Full, refreshButton)`;
     заголовок `"<Steam|Dev>: <ник>"`; фильтры из PlayerPrefs (`mp.filter.full`, `mp.filter.pwd`); первый поиск сразу.
     Список: сортировка — лобби друзей, затем свободные, затем по названию; строка `LobbyBrowserRowUI.Bind(LobbyInfo)`:
     замок при `HasPassword`, значок друга при `IsFriendLobby`, «In game» серым при `InGame`.
     Join активна при выбранной строке, не полной и не `InGame`; при пароле — `LobbyPasswordPromptUI`.
     Esc/Back — `Hide()` + `onClosed`.
   - `LobbyCreateDialogUI`: название по умолчанию `"<ник>'s game"`; видимость Public/Friends only/Invite only; пароль
     активен только для Public/Friends; слоты 2–4; карта/биом через `MapOptionsDropdowns`; таймер Off/2/5/10 мин;
     кнопка «Load saved online match…» скрыта (S19). Create → `LobbyController.Create` → при успехе открыть комнату (S08;
     до S08 — лог «Lobby created»).
   - Ошибки — `CollectionScreensUI.ShowMessage(transform, text)`.
5. **`MainMenuController`:**
   ```csharp
   [SerializeField] private LobbyBrowserUI lobbyBrowser;   // optional: без него кнопка ничего не делает
   public void OnMultiplayerClicked()
   {
       if (lobbyBrowser == null || UIFocusUtility.HasOverlay) return;
       if (!Game.Multiplayer.MultiplayerServices.TryInitialize(out string error))
       { CollectionScreensUI.ShowMessage(transform, error); return; }
       mainMenuPanel.SetActive(false);
       lobbyBrowser.Show(onClosed: () => { mainMenuPanel.SetActive(true); settingsButton?.Select(); });
   }
   ```
   В начале `Awake`: если в аргументах есть `-mpdev` — `MultiplayerServices.TryInitialize(out _)` (Dev-профиль должен
   включиться до `ProgressionContext`, S05 шаг 2). Если `MultiplayerServices.TakeLaunchLobbyId()` вернул id или пришло
   `JoinRequestedExternally` — открыть браузер и сразу `Join`.
   **Один раз за процесс** (правка плана 2026-11-30, после S05): `LaunchLobbyId` — аргумент процесса, S05 перечитывает его
   при каждом `TryInitialize` и не гасит после входа, поэтому меню при каждом возврате из матча вошло бы в то же лобби.
   В `MultiplayerServices` добавить `public static string TakeLaunchLobbyId()`: возвращает `LaunchLobbyId` и запоминает
   (статический флаг в том же классе — запись `MultiplayerServices` в `MatchStateInventory` уже есть), что аргумент
   использован; дальше — `null`, в том числе после `Shutdown` + повторного `TryInitialize`. Тест в `LobbyControllerTests`
   или отдельный: второй `TakeLaunchLobbyId()` → `null`. В тактическом матче приглашение показывает
   «Finish or leave the current match to join».
6. `MainMenuController.Update` (Space = New Game) уже не срабатывает при модальном окне (`UIFocusUtility.HasOverlay`) —
   проверить чтением; изменений не требуется.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `NetBuildInfoTests.HashIsStable` | два вызова → равны, длина 64 |
| `LobbyControllerTests.CreateThenSearchFinds` | фиктивная `INetPlatform` с Loopback-транспортом и in-memory `ILobbyService` (класс в тесте) → Create → Search → 1 лобби с `pwd` |
| `…WrongPasswordMessage` | Join с неверным паролем → `done(false, "Wrong password")` |
| `…HostSilentTimesOut` | хост не отвечает, clock += 15 001 → `"Host is not responding."` |
| существующие тесты `GameSetup*` | зелёные (рефактор шага 1) |

## 6. Ожидаемый результат
Меню → Multiplayer → список лобби; создание и вход работают в Dev и Steam.

## 7. Критерии приёмки
- [x] Шаг 1 отдельным коммитом; тесты `GameSetup*` зелёные (таких тестов нет — см. уточнения). - [x] Тесты §5 зелёные.
- [x] Без назначенного `lobbyBrowser` меню работает как раньше.

## 8. Ручная проверка (владелец)
Dev: A создаёт лобби (с паролем и без), B видит, фильтры работают, вход с паролем, неверный пароль — сообщение.
Steam (2 ПК): Public виден; Friends only — у друга; Invite only — только приглашением через оверлей; запуск по приглашению.

## 9. Стоп-условия
Манифест контента загружается не через `Resources` → стоп (не придумывать путь).

## 10. Не делать
Комнату лобби (S08); создавать UI кодом; менять поведение Space/Esc в меню.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] тесты - [x] PROGRESS.md
