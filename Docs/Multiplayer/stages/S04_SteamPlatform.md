# S04 — Steam-платформа (Steamworks.NET)

**Цель.** Реализации `ITransport`, `ILobbyService`, `IPlatformIdentity` на Steam. Пока своего AppID
нет — используется тестовый **480 (Spacewar)**; смена на свой AppID — одна константа/файл.
**Зависит от:** S02. **Масштаб:** новый модуль + пакет.

## Выбор библиотеки
**Steamworks.NET** (rlabrecque, MIT): тонкая обёртка над официальным C++ API, совпадает с документацией
Valve, поддерживает Mono и IL2CPP, ставится Unity-пакетом из git. Facepunch.Steamworks удобнее, но
отстаёт от SDK и прячет API — не берём.

## Шаги
1. **Пакет** (согласовано этим планом): в `Packages/manifest.json` добавить
   `"com.rlabrecque.steamworks.net": "https://github.com/rlabrecque/Steamworks.NET.git?path=/com.rlabrecque.steamworks.net#<тег>"`.
   Тег — последний релиз со страницы https://github.com/rlabrecque/Steamworks.NET/releases (закрепить
   конкретный тег, не ветку). Записать тег и версию Steamworks SDK в `PROGRESS.md` → Примечания.
   Unity обновит `packages-lock.json` — закоммитить оба файла.
2. **AppID для разработки**: файл `steam_appid.txt` с текстом `480` в корне проекта (рядом с `Assets/`)
   — нужен редактору. В `.gitignore` его **не** добавлять (нужен всем разработчикам). Для сборок —
   post-build шаг (`Assets/Editor/Build/SteamAppIdPostBuild.cs`, `IPostprocessBuildWithReport`)
   копирует его рядом с exe **только для development-сборок**. В релиз (свой AppID) файл не кладётся,
   используется `SteamAPI.RestartAppIfNecessary(appId)`.
3. `Assets/Scripts/Net/Steam/Game.Net.Steam.asmdef`:
   ```json
   { "name": "Game.Net.Steam", "references": ["Game.Net.Core", "com.rlabrecque.steamworks.net"],
     "includePlatforms": ["Editor", "WindowsStandalone64", "LinuxStandalone64", "macOSStandalone"],
     "versionDefines": [ { "name": "com.rlabrecque.steamworks.net", "expression": "1.0.0", "define": "STEAMWORKS_NET" } ],
     "autoReferenced": true }
   ```
   Имя ссылки на сборку пакета сверить с его asmdef (`Library/PackageCache/com.rlabrecque.steamworks.net*/…`).
   **Каждый** `.cs` в папке целиком внутри `#if STEAMWORKS_NET … #endif` (иначе ai-verify, который
   компилирует все Assets без пакетов из git, получит ошибки).
4. `SteamConfig.cs`: `public const uint DevAppId = 480;` и `AppId` (пока = DevAppId). Ключ данных
   лобби `game=rustmarch` обязателен (480 общий для всех).
5. `SteamBootstrap : MonoBehaviour` (создаётся мостом S05, `DontDestroyOnLoad`): `Awake` →
   `if (!Packsize.Test() || !DllCheck.Test()) fail`; `SteamAPI.Init()`; при неудаче
   `IsAvailable=false` + причина («Steam is not running»); `SteamNetworkingUtils.InitRelayNetworkAccess()`;
   `Update` → `SteamAPI.RunCallbacks()`; `OnApplicationQuit`/`OnDestroy` → `SteamAPI.Shutdown()` один раз.
   Повторная инициализация при перезагрузке домена в редакторе — защищена статическим флагом.
6. `SteamPlatformIdentity`: `SteamUser.GetSteamID()`, `SteamFriends.GetPersonaName()`;
   `Texture2D TryGetAvatar(NetPeerId)` через `SteamFriends.GetLargeFriendAvatar` + `SteamUtils.GetImageRGBA`
   (кэш по peer; `AvatarImageLoaded_t` — дозагрузка). Аватар — только этот класс (UI берёт через мост).
7. `SteamSocketsTransport : ITransport` (ISteamNetworkingSockets, P2P через ретрансляторы Valve SDR):
   - хост: `SteamNetworkingSockets.CreateListenSocketP2P(0, 0, null)`;
   - клиент: `SteamNetworkingIdentity id; id.SetSteamID(new CSteamID(ulong))`, `ConnectP2P(ref id, 0, 0, null)`;
   - `Callback<SteamNetConnectionStatusChangedCallback_t>`: `Connecting` у хоста → `AcceptConnection`;
     `Connected` → событие с `RemotePeer` = `SteamNetConnectionInfo_t.m_identityRemote.GetSteamID64()`
     (из колбэка или `GetConnectionInfo`) — это подтверждённая Steam личность, сессия берёт peer отсюда;
     `ClosedByPeer`/`ProblemDetectedLocally` → `Disconnected` + `CloseConnection`;
   - отправка: `SendMessageToConnection(conn, ptr, len, k_nSteamNetworkingSend_Reliable, out _)`
     (Marshal/GCHandle, кадр ≤ 512 КБ — гарантирует `NetChunker`);
   - приём в `Poll`: `ReceiveMessagesOnConnection(conn, ptrs, 64)` в цикле до 0, копия в `byte[]`,
     `SteamNetworkingMessage_t.Release(ptr)` для каждого.
8. `SteamLobbyService : ILobbyService` (ISteamMatchmaking):
   - `Create`: `CreateLobby(ELobbyType: Public / FriendsOnly / Private, max)` → `LobbyCreated_t` →
     `SetLobbyData` всех ключей Protocol.md §4; `SetLobbyJoinable`.
   - `Search`: `AddRequestLobbyListStringFilter("game","rustmarch",Equal)`,
     `AddRequestLobbyListStringFilter("ver", buildHash16, Equal)`, `AddRequestLobbyListDistanceFilter(Worldwide)`,
     `AddRequestLobbyListResultCountFilter(50)`; при `!ShowFull` — `AddRequestLobbyListFilterSlotsAvailable(1)`;
     `RequestLobbyList()` → `LobbyMatchList_t` → `GetLobbyByIndex` + `GetLobbyData`.
   - `Join`: `JoinLobby` → `LobbyEnter_t` (проверить `EChatRoomEnterResponse`); адрес хоста =
     `GetLobbyOwner(lobby)` SteamID64.
   - приглашения: `Callback<GameLobbyJoinRequested_t>` → `JoinRequestedExternally`; при запуске игры
     через приглашение — аргумент `+connect_lobby <id>` (мост S05 читает его на старте).
   - `LobbyChatUpdate_t` — только как сигнал «участник ушёл» (чат идёт по своему каналу, S06).
9. `SteamInvites`: `ShowInviteOverlay(lobbyId)` → `SteamFriends.ActivateGameOverlayInviteDialog`.
10. **Лобби «только друзья» не приходят в `RequestLobbyList`** (так устроен Steam). `SteamLobbyService.Search`
    дополнительно собирает лобби друзей: `SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate)` →
    для каждого `GetFriendByIndex` → `GetFriendGamePlayed(friend, out FriendGameInfo_t info)`; если
    `info.m_gameID` = наш AppID и `info.m_steamIDLobby` валиден → `RequestLobbyData(lobby)` →
    `LobbyDataUpdate_t` → данные лобби (фильтр `game`/`ver` тот же). Результат помечается `IsFriendLobby`
    (поле в `LobbyInfo`). Лобби «по приглашению» в поиск не попадают вообще — только через приглашение.
11. `SteamNetPlatform : INetPlatform` + саморегистрация внутри `#if STEAMWORKS_NET`:
    ```csharp
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Register() => NetPlatformRegistry.Register("steam", () => new SteamNetPlatform());
    ```
    Нигде за пределами этой сборки `STEAMWORKS_NET` не проверяется.

## Тесты
Steam в тестах недоступен — автотестов на этот модуль нет. Компиляция проверяется:
(а) ai-verify — модуль компилируется как пустой (`#if`); (б) Unity — с пакетом, без ошибок.

## Ручная проверка (владелец, нужен Steam; лучше два ПК/аккаунта)
1. Запуск редактора при открытом Steam — в логе «Steam initialized, user <ник>».
2. Без Steam — игра запускается, мультиплеер показывает «Steam is not running» (после S07).
3. После S07: два ПК, создать лобби на одном, найти и войти на другом; приглашение через оверлей.

## Не делать
Не трогать игровой код, не ссылаться на Steamworks вне этой папки.
