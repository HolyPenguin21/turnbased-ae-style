# S05 — Мост в игру: сервисы, роль машины, маршрут Remote, профиль Dev

| Поле | Значение |
|---|---|
| Цель | единственная точка, где игра знает о сети: выбор платформы, контекст онлайн-матча, отображение `PlayerControl`, маршрут `Remote`, отдельный профиль Dev-экземпляра |
| Зависит от | S03 (S04 желателен, мост обязан работать без пакета Steam) |
| Масштаб | изменение архитектуры |
| Объём | ~5 новых файлов, ~5 изменённых, ~400 строк + тесты |
| Офлайн-поведение | не меняется (единственное отличие — `ProfileStorage.Root`, который офлайн равен `persistentDataPath`) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Assets/Scripts/Players/LocalSeat.cs`, `PlayerControl.cs`, `PlayerSetupData.cs` | сиденье и роли |
| `Assets/Scripts/Core/PlayerDecisionRouter.cs` | развилки `RemoteHuman` (бросают исключение) |
| `Assets/Scripts/Core/GameSession.cs` (`ClearMatch`) | сброс матча |
| `Assets/Scripts/Setup/MatchStateInventory.cs` + тест `MatchStateInventoryTests` | правило: каждый статический держатель — в таблице |
| `Assets/Scripts/Progression/ProgressionContext.cs:18`, `Campaign/CampaignMatchBridge.cs:65`, `Saves/MatchSaveApplication.cs:24-27` | прямые `persistentDataPath` |
| вызовы `PlayerDecisionRouter.`: `Aviation/AviationCombatPresenter.cs:126-170`, `UI/BattleScreen/BattleScreenUI.cs:383-423`, `UI/Popups/TurnOrderPopupUI.cs:103-170` | места маршрутизации |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/MultiplayerServices.cs` | статический фасад + скрытый MonoBehaviour |
| `Assets/Scripts/Multiplayer/NetMatchContext.cs` | роль машины в онлайн-матче |
| `Assets/Scripts/Multiplayer/OnlineControlMapper.cs` | Local/Remote/Ai по ростеру |
| `Assets/Scripts/Core/IRemoteDecisionChannel.cs` | точка расширения (наполнит S13b) |
| `Assets/Scripts/Core/ProfileStorage.cs` | единый корень профиля |
| `Assets/Editor/Tests/Core/OnlineControlMapperTests.cs`, `LocalSeatOnlineTests.cs`, `PlayerDecisionRouterRemoteTests.cs`, `ProfileStorageTests.cs` | тесты |
### Изменить
| Файл | Что |
|---|---|
| `Core/PlayerDecisionRouter.cs` | `DecisionRoute.Remote`; `Route` и `EncounterHandoffTarget` без исключений; свойство `Remote` |
| `Aviation/AviationCombatPresenter.cs`, `UI/Popups/TurnOrderPopupUI.cs`, `UI/BattleScreen/BattleScreenUI.cs` | только ветка `Remote` → поведение ветки `Ai` (временно, до S13b/S15b/S17b) |
| `Progression/ProgressionContext.cs`, `Campaign/CampaignMatchBridge.cs`, `Saves/MatchSaveApplication.cs` | `Application.persistentDataPath` → `ProfileStorage.Root` |
| `Core/GameSession.cs` (`ClearMatch`) | вызвать `NetMatchContext.End()` **только** если `NetMatchContext.EndsWithSession` (см. §3) |
| `Setup/MatchStateInventory.cs` | запись для `NetMatchContext` |
### Запрещено трогать
`GameTurnController` (исключение для `RemoteHuman` в `BeginPlayerTurn` остаётся до S11a), сцены, UI.

## 3. Контракты (C#)
```csharp
namespace Game.Core
{
    public static class ProfileStorage
    {
        // Офлайн и Steam: persistentDataPath. Dev-экземпляр с -mpid: persistentDataPath/DevProfiles/<mpid>.
        // Лениво: Application.persistentDataPath нельзя трогать в статическом инициализаторе (и вне Unity в тестах).
        private static string overrideRoot;
        public static string Root => overrideRoot ?? UnityEngine.Application.persistentDataPath;
        internal static void UseDevProfile(string mpid);   // overrideRoot = persistentDataPath/DevProfiles/<mpid>; создать каталог
        internal static void ResetForTests() => overrideRoot = null;
    }

    public interface IRemoteDecisionChannel { bool IsAvailable { get; } }   // S13b добавит Request(...)

    public enum DecisionRoute { Ai, Immediate, Handoff, Remote }
}

namespace Game.Multiplayer
{
    public static class MultiplayerServices
    {
        public static bool IsInitialized { get; }
        public static Game.Net.INetPlatform Platform { get; }
        public static Game.Net.NetMessageCodec Codec { get; }
        public static Game.Net.HostSession Host { get; }            // null у клиента
        public static Game.Net.ClientSession Client { get; }        // null у хоста
        public static bool TryInitialize(out string error);         // выбор платформы, см. шаг 2
        public static void StartHost(Game.Net.ITransport transport, string passwordHash, int maxMembers, string buildHash);
        public static void StartClient(Game.Net.ITransport transport, string buildHash);   // → new ClientSession(transport, Codec, buildHash)
        public static void Shutdown();                              // закрыть сессию, транспорт, лобби
        public static string LaunchLobbyId { get; }                 // из +connect_lobby
    }

    public static class NetMatchContext
    {
        public static bool IsOnline { get; private set; }
        public static bool IsHost { get; private set; }
        public static string MatchId { get; private set; }
        public static string LocalPlayerId { get; private set; }
        public static Game.Players.PlayerSetupData LocalPlayer { get; }   // поиск по GameSession.Players
        public static bool EndsWithSession { get; set; }                   // false во время перезагрузки ради канона (S10b)
        public static Game.Net.NetPeerId PeerOf(Game.Players.PlayerSetupData player);
        public static Game.Players.PlayerSetupData PlayerOf(Game.Net.NetPeerId peer);
        public static void Begin(string matchId, string localPlayerId,
            System.Collections.Generic.IReadOnlyDictionary<string, Game.Net.NetPeerId> peersByPlayerId, bool isHost);
        public static void End();
    }

    public static class OnlineControlMapper
    {
        // Каждый IsHuman: свой LocalPlayerId → LocalHuman, иначе RemoteHuman. AI не трогает.
        public static void Apply(System.Collections.Generic.IEnumerable<Game.Players.PlayerSetupData> players, string localPlayerId);
    }
}
```

### Уточнения реализации (S05, 2026-11-30) — дополняют контракт, не меняют его
- **`MatchStateInventory` (ответ владельца 2026-11-30):** кроме `NetMatchContext` контракт заводит ещё два статических
  держателя — добавлены `Game.Core.ProfileStorage` → `Profile` и `Game.Multiplayer.MultiplayerServices` → `Wiring`
  (обе без `Reset`). `NetMatchContext` → `Wiring` (как `NetPlatformRegistry`: настраивается владельцем, не пишется в
  сейв), `reset: null`, `resetNote` — как в шаге 3. S10b: записи `MatchSnapshotService`/`TurnAuthoritySlot` — тот же вид `Wiring`.
- **`HotseatModelTests` (ответ владельца 2026-11-30):** два старых ассерта `Assert.Throws<NotSupportedException>` для
  `RemoteHuman` (`RouterRoutesByControlAndSeat`, `EncounterOfAnotherHumanIsHandedOverButAnOpenHumanFightIsNot`) заменены
  на `Route == Remote` и `EncounterHandoffTarget(...) == null`; остальное в файле не менялось.
- **`MultiplayerServices`:** `TryInitialize` при уже инициализированных сервисах — `true` без повторной инициализации.
  Скрытый компонент — `internal sealed class MultiplayerServicesRunner` в том же файле (`HideInHierarchy`,
  `DontDestroyOnLoad`): `Update` → `MultiplayerServices.Tick()` (`platform.Tick()`, затем `Host/Client.Tick(nowMs)`),
  `OnApplicationQuit` → `Shutdown()`. Часы — `internal static long NowMs()` = `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()`
  (общие для процессов; их же получает `DevNetPlatform`, каталог лобби `null` → `DevLobbyService.DefaultDirectory()`).
  Логи сессий — `Debug.Log("[MP] …")`. Константы: `DevArgument = "-mpdev"`, `ConnectLobbyArgument = "+connect_lobby"`,
  `PlatformPreference = "mp.platform"`, `SteamNotRunning`.
- **Dev-профиль (порядок отличается от псевдокода шага 2):** профиль переключается после успешного
  `DevNetPlatform.TryInitialize`, а не до создания платформы, — `-mpid` разбирает только `DevPlatformIdentity` (без второго
  разбора в мосте). Папка — `DevProfiles/<Identity.LocalPeer.Value>`; без `-mpid` (случайный id) профиль обычный; неверный
  `-mpid` — `TryInitialize` возвращает ошибку платформы, профиль не меняется. Это по-прежнему внутри `TryInitialize`, т.е.
  до первого чтения коллекции (S07 вызывает его в начале `MainMenuController.Awake`); если коллекция уже открыта —
  предупреждение в лог. `UseDevProfile` сам отклоняет id, не являющийся именем папки (`ArgumentException`).
- **Устаревшие описания (ответ владельца 2026-11-30):** поправлены комментарии `PlayerControl` (кто создаёт `RemoteHuman`),
  `INetPlatform.JoinRequestedExternally` (`+connect_lobby` читает мост) и строка `RemoteHuman` в `Docs/Hotseat_MP_Prep_Spec.md`.
- **Сессия — одна:** `StartHost`/`StartClient` закрывают предыдущую сессию (`Dispose` её транспорта). `StartHost` создаёт
  `HostSession(transport, Codec, Identity.LocalPeer, Identity.DisplayName)` и вызывает `Start` (он сам вызывает `Listen`).
  Без `TryInitialize` оба бросают `InvalidOperationException`. Вежливого прощания (`Disconnect(HostLeft)`, `Leave`) в
  S05 нет — это S08.
- **`Shutdown`:** обнуляет всё (включая `LaunchLobbyId`; `IsInitialized` → `false`), `Dispose` транспорта сессии,
  `Platform.Shutdown()` (Dev — удалить свой файл лобби; Steam — покинуть лобби), уничтожает скрытый объект. Повторный
  `TryInitialize` создаёт платформу заново. `NetMatchContext` не трогает (его закрывает `End`).
- **`LaunchLobbyId`:** значение `+connect_lobby` из аргументов процесса, читается при каждом успешном `TryInitialize`
  (аргументы те же) — S07 сам помнит, что по нему уже входил.
- **`NetMatchContext`:** `Begin` копирует словарь пиров и требует непустой `localPlayerId`; `PeerOf` неизвестного →
  `NetPeerId.None`; `PlayerOf` ищет игрока по `PlayerId` в текущем `GameSession.Players` (объекты игроков после
  перезагрузки сцены — новые). `End()` возвращает и `EndsWithSession = true`.
- **Шаг 7:** `TurnOrderPopupUI` — покупатели фильтруются `IsLocalHuman`, панель — по `LocalSeat` (только `LocalHuman`):
  изменений нет. `BattleScreenUI.ShowEncounter` и `GameTurnController.Battles` (`TakeScreenFor(PresentationObserver)`) —
  изменений нет: `EncounterHandoffTarget` пропускает удалённого, `TakeScreenFor` для `Remote` ничего не делает.
  Замечание для S13a/S13b: инициативу за удалённого человека сейчас никто не покупает (`InitiativeCoordinatorV2`
  покупает только за `!IsHuman`) — фактически «0 жетонов», а не политика AI.
- Тесты сверх §5: `OnlineControlMapperTests.RemappingMovesTheLocalSeatAndSkipsNulls`,
  `LocalSeatOnlineTests.ContextFindsPlayersAndPeersInTheSession`, `…ClearMatchEndsTheContextOnlyWhenItEndsWithTheSession`,
  `…EndRestoresEndsWithSession`, `PlayerDecisionRouterRemoteTests.TakeScreenForARemoteOwnerDoesNothing`,
  `ProfileStorageTests.DevProfileRejectsIdsThatAreNotAFolderName`. `ProfileStorageTests.DefaultIsPersistentDataPath`
  требует движка (вне Unity `Application` не инициализируется) — проходит только в Unity.

## 4. Шаги
1. **`ProfileStorage`** и замена прямых `persistentDataPath`:
   - `ProgressionContext.cs:18`: `new CollectionProfileStore(UnityEngine.Application.persistentDataPath)` → `new CollectionProfileStore(ProfileStorage.Root)`.
   - `CampaignMatchBridge.cs:65`: `new CampaignStore(Application.persistentDataPath)` → `new CampaignStore(ProfileStorage.Root)`.
   - `MatchSaveApplication.cs` (`ForScene`, `HasSavedMatches`): `Path.Combine(Application.persistentDataPath,"Matches")` →
     `Path.Combine(ProfileStorage.Root,"Matches")`.
   - Повторный поиск `persistentDataPath` по `Assets/Scripts` — остаётся только `ProfileStorage`.
2. **`MultiplayerServices.TryInitialize`:**
   ```text
   args = Environment.GetCommandLineArgs()
   dev = args содержит "-mpdev" || ((Application.isEditor || Debug.isDebugBuild) && PlayerPrefs.GetString("mp.platform") == "dev")
   if dev:
       mpid = значение "-mpid" (если есть) → ProfileStorage.UseDevProfile(mpid)
       NetPlatformRegistry.Register("dev", () => new DevNetPlatform(args, devLobbyDir, () => nowMs))
       name = "dev"
   else name = "steam"
   if !NetPlatformRegistry.TryCreate(name, out platform) → error = "Steam is not running."; return false
   if !platform.TryInitialize(out error) → return false
   Codec = new NetMessageCodec(); NetMessages.RegisterAll(Codec)
   создать скрытый GameObject "MultiplayerServices" (DontDestroyOnLoad) с компонентом, чей Update:
       platform.Tick(); Host?.Tick(nowMs); Client?.Tick(nowMs)
   LaunchLobbyId = значение "+connect_lobby" (если есть)
   ```
   **Никаких `#if STEAMWORKS_NET` в Assembly-CSharp** — define существует только внутри `Game.Net.Steam`.
   Важно: `ProfileStorage.UseDevProfile` вызывается до первого обращения к коллекции — `TryInitialize` вызывается из
   `MainMenuController.Awake` **до** `ProgressionContext` при наличии `-mpdev` в аргументах (это одна строка в S07; здесь —
   только метод).
3. **`NetMatchContext`** — статические поля; `End()` всё обнуляет. Запись в `MatchStateInventory` (вид — тот же, что у
   других держателей сессии вне мира; выбрать по комментариям таблицы и добиться зелёного `MatchStateInventoryTests`)
   **без `Reset`** (`reset: null`, `resetNote: "Online session: cleared by NetMatchContext.End from GameSession.ClearMatch when
   EndsWithSession."`): `ResetForNewMatch` выполняется при каждой загрузке сцены, а онлайн-контекст обязан пережить
   перезагрузку ради канона (S10b).
   В `GameSession.ClearMatch()` добавить в конце: `if (Game.Multiplayer.NetMatchContext.EndsWithSession) Game.Multiplayer.NetMatchContext.End();`
   (`EndsWithSession = true` по умолчанию; S10b выключает его на время перезагрузки сцены ради канона).
4. **`OnlineControlMapper.Apply`:**
   ```csharp
   foreach (var p in players)
       if (p != null && p.IsHuman)
           p.Control = p.PlayerId == localPlayerId ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
   ```
5. **`LocalSeat`** не меняется: `SoleLocalHuman()` возвращает единственного `LocalHuman` → в онлайне сиденье = локальный игрок.
6. **`PlayerDecisionRouter`** (переписать развилки):
   Было (`Route`):
   ```csharp
   if (owner.Control == PlayerControl.RemoteHuman)
       throw new NotSupportedException("Decisions of a remote player need the network layer.");
   ```
   Стало:
   ```csharp
   if (owner.Control == PlayerControl.RemoteHuman) return DecisionRoute.Remote;
   ```
   Было (`EncounterHandoffTarget`, в цикле): `if (owner.Control == PlayerControl.RemoteHuman) throw …;`
   Стало: `if (owner.Control == PlayerControl.RemoteHuman) continue;` (экран удалённому не передают).
   Добавить `public static IRemoteDecisionChannel Remote { get; set; }`. `TakeScreenFor` при `Route == Remote` — `yield break`.
7. **Временная ветка `Remote` = политика AI** в трёх местах (строки из §1):
   - `AviationCombatPresenter.Present`: условие `aa.Reaction.AaOwner?.IsHuman == true && aaChoicePopup != null` →
     добавить `&& PlayerDecisionRouter.Route(aa.Reaction.AaOwner) != DecisionRoute.Remote`; иначе `aa.Complete(aa.SuggestedFire)`.
   - `TurnOrderPopupUI`: покупка — только `LocalHuman` (уже `IsLocalHuman`) — проверить, что `RemoteHuman` не попадает в buyers; изменений, вероятно, не нужно (зафиксировать в отчёте).
   - `BattleScreenUI.cs:383`: `EncounterHandoffTarget` больше не бросает — изменений не требуется (проверить).
   Добавить строку «Временное: решения удалённого человека — политика AI (S05 → S13b)» в PROGRESS.md.

## 5. Тесты (`Assets/Editor/Tests/Core/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `OnlineControlMapperTests.MapsByLocalId` | люди a, b, c + AI d; local = b → a Remote, b Local, c Remote, d Ai |
| `LocalSeatOnlineTests.SeatIsTheLocalHuman` | `GameSession.Players` = Local b + Remote a → `LocalSeat.Current == b` |
| `PlayerDecisionRouterRemoteTests.RemoteRouteDoesNotThrow` | owner Remote → `Route == Remote`; `EncounterHandoffTarget([remote, local])` с сиденьем local → null |
| `ProfileStorageTests.DefaultIsPersistentDataPath` | без Dev → `Root == Application.persistentDataPath` |
| существующие `HotseatModelTests`, `HotseatTurnFlowTests`, `MatchStateInventoryTests` | зелёные |

Образец:
```csharp
[Test] public void MapsByLocalId()
{
    var a = Human("a"); var b = Human("b"); var c = Human("c"); var d = new PlayerSetupData { PlayerId = "d" };
    OnlineControlMapper.Apply(new[] { a, b, c, d }, "b");
    Assert.That(a.Control, Is.EqualTo(PlayerControl.RemoteHuman));
    Assert.That(b.Control, Is.EqualTo(PlayerControl.LocalHuman));
    Assert.That(c.Control, Is.EqualTo(PlayerControl.RemoteHuman));
    Assert.That(d.Control, Is.EqualTo(PlayerControl.Ai));
}
```

## 6. Ожидаемый результат
Офлайн всё как раньше; мост готов к лобби (S07).

## 7. Критерии приёмки
- [x] `grep -rn "using Game.Net" Assets/Scripts | grep -v "Scripts/Multiplayer/\|Scripts/UI/Multiplayer/\|Scripts/Net/"` — пусто.
- [x] `grep -rn "persistentDataPath" Assets/Scripts` — только `Core/ProfileStorage.cs`.
- [x] `grep -rn "NotSupportedException" Assets/Scripts/Core/PlayerDecisionRouter.cs` — пусто.
- [x] Тесты §5 зелёные; регрессий нет.

## 8. Ручная проверка
Офлайн-матч, кампания, коллекция — как раньше (профиль на месте).

## 9. Стоп-условия
`MatchStateInventoryTests` требует вид держателя, которого нет в `MatchStateKind` → стоп.

## 10. Не делать
Менять `BeginPlayerTurn`; создавать UI; трогать `LocalSeat`.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
