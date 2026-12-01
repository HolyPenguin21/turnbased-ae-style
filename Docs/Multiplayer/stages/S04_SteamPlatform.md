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

### Уточнения реализации (S04, 2026-11-30) — дополняют контракт, не меняют его
- **Пакет:** тег `2025.165.0` (версия пакета `2025.165.0`, Steamworks SDK 1.65). Имя asmdef пакета —
  `com.rlabrecque.steamworks.net` (как в §3); `versionDefines` `1.0.0` срабатывает. Пакет сам объявляет
  `DISABLESTEAMWORKS`, если активная платформа сборки не Standalone/Android: редактор должен стоять на Windows/Linux/macOS
  Standalone, иначе `Game.Net.Steam` не скомпилируется.
- **Статики:** в `Game.Net.Steam` статических полей нет (только константы) — новая запись в `MatchStateInventory` не нужна.
  Поэтому флаг `initialized` из шага 3 — поле **экземпляра** `SteamBootstrap`: `internal static SteamBootstrap Ensure()`
  находит существующий объект (`FindAnyObjectByType`) или создаёт `new GameObject("SteamBootstrap")` + `DontDestroyOnLoad`;
  `TryInit`/`IsInitialized` — методы экземпляра. `SteamAPI.Shutdown` — в `OnApplicationQuit` и в `OnDestroy` (следующий
  `Ensure` инициализирует Steam заново). Саморегистрация (`Register`, лямбда фабрики) статических полей не заводит.
- **`SteamNetPlatform`:** `Identity`/`Lobbies` — `null` до успешного `TryInitialize`; повторный `TryInitialize` — `true` без
  повторной инициализации; лог `Steam initialized: <ник>` / `Steam not initialized: <ошибка>`. `CreateTransport` без
  инициализации → `InvalidOperationException`. `Shutdown` покидает лобби (пока Steam жив) и снимает колбэки; сам Steam API
  живёт до выхода. Аватары: `SteamNetPlatform.SteamIdentity.TryGetAvatar(peer)`. `ShowInviteOverlay` с неверным id ничего
  не делает. (S08: аватар — `IPlatformIdentity.TryGetAvatar`, приглашение — `ILobbyService.ShowInviteDialog`;
  `SteamIdentity` и `ShowInviteOverlay` удалены.) Ник обрезается `NetProtocol.ClampNickname` (как у Dev).
- **`SteamSocketsTransport`:** id соединений — свой счётчик (неудачный `Connect` тоже получает id). Колбэк статуса общий на
  процесс: транспорт берёт только свои исходящие и входящие на **свой** listen-сокет. `Listen`/`ConnectP2P` — с опцией
  `SendBufferSize = 2 × NetProtocol.MaxBytes` (по умолчанию 512 КБ — пачка кусков снимка была бы отклонена); в плане
  опции `null`. `Close` — `CloseConnection(…, reason, linger: true)`: удалённая сторона получает все кадры, затем
  `Disconnected(reason)`. Конец соединения со стороны Steam (`ClosedByPeer`/`ProblemDetectedLocally`) помечается в колбэке,
  а `Disconnected` выдаётся в `Poll` **после** уже принятых кадров; причина — `m_szEndDebug` (пусто → `"closed"`), до
  `Connected` — `"unreachable"`/`"unreachable: <текст>"`. Входящее соединение, не дошедшее до `Connected`, закрывается
  без событий. Кадры читаются только после выдачи `Connected`. Кадр > 512 КБ (`k_cbMaxSteamNetworkingSocketsMessageSizeSend`)
  → `ArgumentException` (сессия режет на куски по 256 КБ). Отказ Steam принять кадр на открытом соединении →
  соединение завершается, локально `Disconnected("send failed: <EResult>")`. `Dispose` переносит уже остановленный Steam.
- **`SteamLobbyService`:** `game` всегда `rustmarch` (`SetData("game")` игнорируется); лобби без него не попадает в поиск и
  не входится (`Join` → `"Not a Rustmarch lobby."`). `Search`: фильтр `ver` — только при непустом `BuildHash`;
  `ShowPassworded = false` и (для лобби друзей) `ShowFull`, `ver`, `game` проверяются на клиенте; лобби друзей ждут ответа
  `RequestLobbyData` не дольше 5 с (`Tick`); дубль по Id получает `IsFriendLobby = true`; результат сортируется по Id.
  `Owner`/`HostAddress` известны только участнику — заполняются в `Join`. `players`/`max` — из данных лобби, иначе
  `GetNumLobbyMembers`/`GetLobbyMemberLimit`. Новый запрос того же рода (и `Leave` для `Create`/`Join`) завершает прежний
  ошибкой (`"Cancelled…"`); у каждого вызова Steam свой `CallResult`, и если брошенный `Create`/`Join` всё же завершился
  успешно, созданное/вошедшее лобби сразу покидается (кроме лобби, в которое клиент входит или уже вошёл заново).
  Вызов, который Steam не запустил (`SteamAPICall_t.Invalid`, нет связи), сразу отвечает ошибкой. `JoinRequestedExternally` —
  только приглашения во время игры (`GameLobbyJoinRequested_t`); `+connect_lobby` при запуске читает мост (S05
  `MultiplayerServices.LaunchLobbyId`), не сервис — иначе вход по приглашению случился бы дважды.
- **`SteamAppIdPostBuild`:** только `BuildOptions.Development` и Standalone Win64/Linux64/macOS; файл кладётся в папку exe
  (macOS — рядом с `.app`). Правило `.gitignore` `[Bb]uild/` скрывает `Assets/Editor/Build/` — файлы добавлены
  `git add -f`; новые файлы в этой папке тоже нужно добавлять с `-f`.
- Для ручной проверки §8 п. 3: видно ли лобби Invite only через `GetFriendGamePlayed` у друзей — проверить; вход в него без
  приглашения Steam всё равно отклоняет.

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
- [x] `grep -rln "Steamworks" Assets/Scripts | grep -v "Net/Steam"` — пусто.
- [x] Все файлы `Net/Steam/*.cs` начинаются с `#if STEAMWORKS_NET`.
- [x] ai-verify compile без новых ошибок; Unity компилирует с пакетом.

## 8. Ручная проверка (владелец; после S07, два ПК/аккаунта)
1. Запуск при открытом Steam → лог инициализации.
2. Без Steam → «Steam is not running», игра не падает.
3. Лобби Public видно на другом ПК; Friends only — только другу (через список друзей); Invite only — только по приглашению.

## 9. Стоп-условия
Пакет не устанавливается в Unity 6000.5 / API отличается от описанного → стоп с выводом ошибки.

## 10. Не делать
Facepunch.Steamworks; `ISteamNetworkingMessages` вместо Sockets; Steam lobby chat вместо своего чата; хранить пароль лобби в данных лобби.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] PROGRESS.md
