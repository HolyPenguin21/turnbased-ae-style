# S04 — Steam-платформа (Steamworks.NET)

| Поле | Значение |
|---|---|
| Цель | `INetPlatform` на Steam: личность, лобби (включая лобби друзей), P2P-транспорт через ретрансляторы Valve, приглашения |
| Зависит от | S02 |
| Масштаб | изменение архитектуры (новый модуль + пакет) |
| Объём | пакет + ~7 файлов, ~800 строк; автотестов нет (Steam в тестах недоступен) |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Источник | Зачем |
|---|---|
| https://steamworks.github.io/installation/ | установка пакета по git URL |
| https://github.com/rlabrecque/Steamworks.NET/releases | выбрать последний тег |
| `Protocol.md` §3.1 (идентичность), §4 (данные лобби) | ключи данных лобби |
| результат S02 | интерфейсы |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Steam/Game.Net.Steam.asmdef` | см. §3 |
| `Assets/Scripts/Net/Steam/SteamConfig.cs` | AppID |
| `Assets/Scripts/Net/Steam/SteamBootstrap.cs` | инициализация и колбэки |
| `Assets/Scripts/Net/Steam/SteamPlatformIdentity.cs` | личность и аватары |
| `Assets/Scripts/Net/Steam/SteamSocketsTransport.cs` | транспорт |
| `Assets/Scripts/Net/Steam/SteamLobbyService.cs` | лобби |
| `Assets/Scripts/Net/Steam/SteamNetPlatform.cs` | `INetPlatform` + саморегистрация |
| `Assets/Editor/Build/SteamAppIdPostBuild.cs` | копирование `steam_appid.txt` в development-сборки |
| `steam_appid.txt` (корень проекта, рядом с `Assets/`) | текст `480` |
### Изменить
| Файл | Что |
|---|---|
| `Packages/manifest.json`, `Packages/packages-lock.json` | пакет Steamworks.NET (lock обновит Unity) |
### Запрещено трогать
Код игры; любые ссылки на Steamworks вне `Assets/Scripts/Net/Steam/`.

## 3. Контракты
```json
// manifest.json, в "dependencies":
"com.rlabrecque.steamworks.net": "https://github.com/rlabrecque/Steamworks.NET.git?path=/com.rlabrecque.steamworks.net#<ТЕГ>"
```
```json
// Game.Net.Steam.asmdef
{ "name": "Game.Net.Steam",
  "references": ["Game.Net.Core", "com.rlabrecque.steamworks.net"],
  "includePlatforms": ["Editor", "WindowsStandalone64", "LinuxStandalone64", "macOSStandalone"],
  "versionDefines": [ { "name": "com.rlabrecque.steamworks.net", "expression": "1.0.0", "define": "STEAMWORKS_NET" } ],
  "autoReferenced": true }
```
Имя ссылки на сборку пакета сверить с asmdef пакета в `Library/PackageCache/com.rlabrecque.steamworks.net*/`.
**Каждый** `.cs` в папке — целиком внутри `#if STEAMWORKS_NET … #endif`: ai-verify компилирует все `Assets/` без
git-пакетов, и без обёртки получит ошибки.
```csharp
#if STEAMWORKS_NET
namespace Game.Net.Steam
{
    public static class SteamConfig
    {
        public const uint DevAppId = 480;          // Spacewar — общий тестовый AppID
        public static uint AppId => DevAppId;      // заменить на свой AppID при релизе (S20)
        public const string GameKey = "rustmarch"; // обязателен в данных лобби: 480 общий для всех
    }
}
#endif
```

## 4. Шаги
1. **Пакет.** Добавить строку в manifest с конкретным тегом (последний релиз). Записать тег и версию Steamworks SDK в
   PROGRESS.md → «Примечания». Открыть Unity — `packages-lock.json` обновится; закоммитить оба файла.
2. **`steam_appid.txt`** = `480` в корне проекта (нужен редактору; в `.gitignore` не добавлять).
   `SteamAppIdPostBuild : IPostprocessBuildWithReport` копирует его рядом с exe **только** если
   `report.summary.options` содержит `BuildOptions.Development`.
3. **`SteamBootstrap : MonoBehaviour`** (создаёт `SteamNetPlatform.TryInitialize`, `DontDestroyOnLoad`):
   ```csharp
   private static bool initialized;
   internal static bool TryInit(out string error)
   {
       error = null; if (initialized) return true;
       if (!Packsize.Test() || !DllCheck.Test()) { error = "Steamworks library mismatch."; return false; }
       try { if (!SteamAPI.Init()) { error = "Steam is not running."; return false; } }
       catch (System.DllNotFoundException) { error = "Steam is not available."; return false; }
       SteamNetworkingUtils.InitRelayNetworkAccess();
       initialized = true; return true;
   }
   private void Update() { if (initialized) SteamAPI.RunCallbacks(); }
   private void OnApplicationQuit() { if (initialized) { SteamAPI.Shutdown(); initialized = false; } }
   ```
4. **`SteamPlatformIdentity`:** `LocalPeer = new NetPeerId(SteamUser.GetSteamID().m_SteamID)`,
   `DisplayName = SteamFriends.GetPersonaName()`. Метод `UnityEngine.Texture2D TryGetAvatar(NetPeerId peer)`:
   `SteamFriends.GetLargeFriendAvatar` → `SteamUtils.GetImageSize/GetImageRGBA` → `Texture2D` (RGBA32, перевернуть по
   вертикали); кэш по peer; при `-1` (ещё грузится) — подписка на `AvatarImageLoaded_t`, вернуть null.
5. **`SteamSocketsTransport : ITransport`:**
   ```text
   Listen():  listen = SteamNetworkingSockets.CreateListenSocketP2P(0, 0, null)
   Connect(address): var id = new SteamNetworkingIdentity(); id.SetSteamID(new CSteamID(ulong.Parse(address)));
                     conn = SteamNetworkingSockets.ConnectP2P(ref id, 0, 0, null)
   Callback<SteamNetConnectionStatusChangedCallback_t>:
     state Connecting && это входящее на listen → SteamNetworkingSockets.AcceptConnection(conn)
     state Connected → RemotePeer = new NetPeerId(info.m_identityRemote.GetSteamID64()); событие Connected(conn, RemotePeer)
     state ClosedByPeer | ProblemDetectedLocally → событие Disconnected(conn, info.m_szEndDebug); CloseConnection(conn)
   Send(conn, frame):   GCHandle.Alloc(frame, Pinned) → SendMessageToConnection(conn, ptr, (uint)frame.Length,
                        Constants.k_nSteamNetworkingSend_Reliable, out _) → Free
   Poll(into): для каждого открытого conn: n = ReceiveMessagesOnConnection(conn, ptrs, 64) пока n > 0:
               msg = Marshal.PtrToStructure<SteamNetworkingMessage_t>(ptrs[i]); копия m_pData[0..m_cbSize] →
               Data-событие; SteamNetworkingMessage_t.Release(ptrs[i])
   ```
   Личность берётся **только** из `m_identityRemote` — сессия доверяет ей (Protocol.md §3.1).
6. **`SteamLobbyService : ILobbyService`:**
   - `Create`: `SteamMatchmaking.CreateLobby(type, max)` (`Public` → `k_ELobbyTypePublic`, `FriendsOnly` →
     `k_ELobbyTypeFriendsOnly`, `InviteOnly` → `k_ELobbyTypePrivate`) → `LobbyCreated_t` → `SetLobbyData` всех ключей
     Protocol.md §4 (`game` = `SteamConfig.GameKey` обязательно).
   - `Search`: фильтры `AddRequestLobbyListStringFilter("game", GameKey, Equal)`,
     `AddRequestLobbyListStringFilter("ver", buildHash16, Equal)`, `AddRequestLobbyListDistanceFilter(Worldwide)`,
     `AddRequestLobbyListResultCountFilter(50)`, при `!ShowFull` — `AddRequestLobbyListFilterSlotsAvailable(1)` →
     `RequestLobbyList()` → `LobbyMatchList_t` → `GetLobbyByIndex` + `GetLobbyData`.
   - **Лобби друзей** (их нет в `RequestLobbyList` — так устроен Steam): в том же `Search` перебрать
     `GetFriendCount(k_EFriendFlagImmediate)` → `GetFriendByIndex` → `GetFriendGamePlayed(friend, out FriendGameInfo_t g)`;
     если `g.m_gameID.AppID() == SteamConfig.AppId` и `g.m_steamIDLobby.IsValid()` → `RequestLobbyData(lobby)` →
     `LobbyDataUpdate_t` → тот же разбор, `IsFriendLobby = true`. Итог — объединение без дублей (по Id).
   - `Join`: `JoinLobby` → `LobbyEnter_t` (`m_EChatRoomEnterResponse == k_EChatRoomEnterResponseSuccess`) →
     `HostAddress = GetLobbyOwner(lobby).m_SteamID.ToString()`.
   - Приглашения: `Callback<GameLobbyJoinRequested_t>` → `JoinRequestedExternally(lobbyId)`.
   - `LobbyChatUpdate_t` — не используется для чата (чат идёт своим каналом, S06).
7. **`SteamNetPlatform : INetPlatform`** + саморегистрация:
   ```csharp
   [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
   private static void Register() => NetPlatformRegistry.Register("steam", () => new SteamNetPlatform());
   public void ShowInviteOverlay(string lobbyId) => SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(ulong.Parse(lobbyId)));
   ```
   `TryInitialize` создаёт `SteamBootstrap` (`new GameObject("SteamBootstrap")`, `DontDestroyOnLoad`) и вызывает `TryInit`.

## 5. Тесты
Автотестов нет. Компиляция: (а) ai-verify — модуль пустой благодаря `#if`; (б) Unity с пакетом — без ошибок.

## 6. Ожидаемый результат
В редакторе при запущенном Steam: лог `Steam initialized: <ник>`; без Steam игра работает, платформа сообщает
«Steam is not running».

## 7. Критерии приёмки
- [ ] `grep -rln "Steamworks" Assets/Scripts | grep -v "Net/Steam"` — пусто.
- [ ] Все файлы `Net/Steam/*.cs` начинаются с `#if STEAMWORKS_NET`.
- [ ] ai-verify compile без новых ошибок; Unity компилирует с пакетом.

## 8. Ручная проверка (владелец; после S07, два ПК/аккаунта)
1. Запуск при открытом Steam → лог инициализации.
2. Без Steam → «Steam is not running», игра не падает.
3. Лобби Public видно на другом ПК; Friends only — только другу (через список друзей); Invite only — только по приглашению.

## 9. Стоп-условия
Пакет не устанавливается в Unity 6000.5 / API отличается от описанного → стоп с выводом ошибки.

## 10. Не делать
Facepunch.Steamworks; `ISteamNetworkingMessages` вместо Sockets; Steam lobby chat вместо своего чата; хранить пароль лобби в данных лобби.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] PROGRESS.md
