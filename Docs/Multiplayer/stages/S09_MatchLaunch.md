# S09 — Запуск онлайн-матча и расстановка цитаделей

| Поле | Значение |
|---|---|
| Цель | Start в лобби → у всех сцена Game с одной картой (seed хоста); каждый человек ставит свою цитадель у себя; хост финализирует и начинает матч; Библиотека онлайн не размещается |
| Зависит от | S08 |
| Масштаб | изменение архитектуры запуска |
| Объём | ~5 новых файлов, ~6 изменённых, ~900 строк + тесты |
| Офлайн-поведение | не меняется (новый параметр/источник случайности со значением по умолчанию = прежнее поведение) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Core/GameSession.cs` | `TryPrepareMatch` (после S08 — с `BuildLoadout`), `AssignAiDecks`, `AssignPlayerIdentities`, `ResolveWeather`, `SelectedMapSize/Biome/Weather` |
| `Core/GameSession.Lifecycle.cs` | `CommitNewLaunch(players, rewardsEligible)` |
| `Terrain/IMapGenerationRandom.cs` | `IMapGenerationRandom`, `UnityMapGenerationRandom.Shared` |
| `Tools/HexMapGenerator.cs:59` | `Create(Settings, radius, biome, UnityMapGenerationRandom.Shared, …)` |
| `Setup/CitadelSetupController.cs` | `BeginPlayerTurn` (287), `BeginHumanPlacement` (315), `FinalizePlayer` (351), `AdvanceToNextPlayer` (471), `OnConfirmClicked` (610), `FinishAllPlacements`/`CompleteNewMatchAssembly` (630–688), `PlayIntro` (220), `:501` (`CitadelPlacementPlanner.Plan(... UnityMapGenerationRandom.Shared)`) |
| `Setup/CitadelSetupController.MapContent.cs` | 4 вызова `UnityMapGenerationRandom.Shared` (32, 54, 64, 72) |
| `Setup/MatchMapContentPlanner.cs:187–250` | `PlanEvents`: обязательная Библиотека (`library`, резерв бюджета, запасной гекс, фильтр `e != library`) |
| `Protocol.md` §3.2–§3.3, `Messages.md` §3.2–§3.3 | сообщения запуска и расстановки |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Terrain/MapGenerationRandomSource.cs` | единый источник + `SeededMapGenerationRandom` |
| `Assets/Scripts/Setup/ISetupAuthority.cs` | развилка расстановки офлайн/онлайн |
| `Assets/Scripts/Multiplayer/OnlineMatchLauncher.cs` | старт на хосте и у клиентов |
| `Assets/Scripts/Multiplayer/OnlineSetupAuthority.cs` | `ISetupAuthority` по сети |
| `Assets/Scripts/Net/Core/Messages/SetupMessages.cs` (+ `MatchStart`, `MatchStartAck` в `LobbyMessages.cs`) | сообщения |
| `Assets/Scripts/Net/Core/Messages/PauseMessages.cs` | только `MatchAborted` + `AbortReason` (ответ владельца 2026-12-02) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Core/GameSession.cs`, `Core/GameSession.Lifecycle.cs` | `CommitNewLaunch(..., matchId)`, `TryPrepareOnlineMatch` |
| `Tools/HexMapGenerator.cs`, `Setup/CitadelSetupController.cs`, `Setup/CitadelSetupController.MapContent.cs` | `UnityMapGenerationRandom.Shared` → `MapGenerationRandomSource.Current` |
| `Setup/CitadelSetupController.cs` | `BeginPlayerTurn`, `OnConfirmClicked`, `CompleteNewMatchAssembly` — через `ISetupAuthority` |
| `Setup/MatchMapContentPlanner.cs` | параметр `includeCollectionRewardEvents` в `PlanEvents` |
| `Core/GameSession.cs` (`ClearMatch`) | `MapGenerationRandomSource.UseUnity()` |
| `Setup/MatchStateInventory.cs` | запись для `MapGenerationRandomSource` |
| `UI/Multiplayer/LobbyRoomUI.cs` | Start → `OnlineMatchLauncher.StartAsHost` |
| `Setup/MatchResourcePlacement.cs` | короткие `Plan`/`PlanFar`: `UnityMapGenerationRandom.Shared` → `MapGenerationRandomSource.Current` (ответ владельца 2026-12-02) |
| `Multiplayer/LobbyRoomController.cs` | `RequestStart` → `TryStart`; клиент: `MatchStart` → `MatchStarting` (ответ владельца 2026-12-02) |
| `Net/Core/NetMessages.cs` | регистрация новых сообщений |
### Запрещено трогать
Ход матча (`GameTurnController` — кроме чтения), сохранения, AI.

## 3. Контракты (C#)
```csharp
namespace Game.Terrain
{
    public static class MapGenerationRandomSource
    {
        public static IMapGenerationRandom Current { get; private set; } = UnityMapGenerationRandom.Shared;
        public static void UseSeed(int seed) => Current = new SeededMapGenerationRandom(seed);
        public static void UseUnity() => Current = UnityMapGenerationRandom.Shared;
    }
    internal sealed class SeededMapGenerationRandom : IMapGenerationRandom
    {
        private readonly System.Random r;
        public SeededMapGenerationRandom(int seed) { r = new System.Random(seed); }
        public int Range(int minimum, int maximum) => maximum <= minimum ? minimum : r.Next(minimum, maximum);       // max исключён, как у Unity
        public float Range(float minimum, float maximum) => minimum + (float)r.NextDouble() * (maximum - minimum);
        public float Value => (float)r.NextDouble();
    }
}
namespace Game.Setup
{
    public interface ISetupAuthority
    {
        bool IncludeCollectionRewardEvents { get; }                 // офлайн true, онлайн false (MP-D12)
        bool IsLocal(Game.Players.PlayerSetupData player);          // ставит ли этот человек цитадель на этой машине
        bool DecidesPlacements { get; }                             // офлайн и хост: true; клиент: false
        void OnPlacementTurn(Game.Players.PlayerSetupData player, System.Collections.Generic.IReadOnlyList<Game.HexGrid.HexCoord> validHexes);
        void OnLocalPlacementChosen(Game.Players.PlayerSetupData player, Game.HexGrid.HexCoord hex);
        bool StartsMatch { get; }                                    // офлайн и хост: true; клиент: false
    }
    public sealed class OfflineSetupAuthority : ISetupAuthority { /* всё локально, true/true/true */ }
}
namespace Game.Multiplayer
{
    public static class OnlineMatchLauncher
    {
        public static void StartAsHost(Game.Net.LobbyState lobby);     // MatchStart всем + свой старт
        public static void OnMatchStart(Game.Net.MatchStart message);  // у всех: подготовка и загрузка сцены
    }
}
```
`GameSession`:
```csharp
private static void CommitNewLaunch(List<PlayerSetupData> players, bool rewardsEligible, string matchId = null);  // null → Guid
public static bool TryPrepareOnlineMatch(List<PlayerSetupData> roster, IProgressionContent content, string matchId, out string error);
```
`MatchMapContentPlanner.PlanEvents(..., IMapGenerationRandom random, bool includeCollectionRewardEvents = true)`.

### Уточнения плана (ответы владельца 2026-12-02, до начала шагов)
- **Источник случайности:** кроме 6 мест шага 3 `UnityMapGenerationRandom.Shared` был в коротких перегрузках
  `MatchResourcePlacement.Plan`/`PlanFar` (их вызывают только тесты) — тоже `MapGenerationRandomSource.Current`
  (по умолчанию тот же поток Unity); файл добавлен в границы.
- **Передача комнаты матчу (`LobbyRoomController` — в границах):** `RequestStart()` заменён на `bool TryStart(out LobbyState lobby)`
  (хост: `CanStart` → комната отсоединяется **без** `Leave` → состояние с байтами колод); клиент подписан на `MatchStart` →
  отсоединение без `Leave` → `event Action<MatchStart> MatchStarting`. После отсоединения комната не кикает `Lost`, не
  публикует `LobbyStateMsg` и не закрывает сессию клиента. `LobbyRoomUI`: Start → `TryStart` → `StartAsHost`;
  `MatchStarting` → `OnMatchStart`.
- **Контракт лаунчера:** лаунчеру нужен `GameConfig` (проверка колод, каталог AI, картинка загрузки) —
  `StartAsHost(LobbyState lobby, GameConfig config)`, `OnMatchStart(MatchStart message, GameConfig config)`.
- **`ISetupAuthority` + `void OnSetupReady(CitadelSetupController setup, HexMapLayout layout, Action begin)`:** вызывается
  после интро вместо прямого `BeginPlayerTurn(0)`. Офлайн — сразу `begin()`; хост — ждёт `MatchStartAck` от всех людей
  и сверяет хеш раскладки со своим; клиент — шлёт `MatchStartAck` и начинает (ждёт `PlacementTurn`/`PlacementDone`). Так
  мост получает ссылку на контроллер.
- **`MatchAborted`:** класса не было — создан `PauseMessages.cs` только с `MatchAborted { AbortReason Reason; string Text }`
  и `AbortReason` (Messages.md §2, §3.9), регистрация в `NetMessages`. Остальные сообщения §3.9 — их этапы.
- **Попап:** у `CitadelSetupController` нет ссылки на `PopupPanelUI` (поле есть только у `GameTurnController`) —
  `OnlineSetupAuthority` находит его в сцене (`FindAnyObjectByType`, включая неактивные). `ShowForOther(A, "Placing the
  citadel…")`, ожидание канона — `ShowForOther(хост, "Waiting for the host…")`.
- **Вход после старта:** `HostSession` не меняется: при старте `MaxMembers` = текущий состав (новичок — `LobbyFull`,
  возврат по токену работает) + ключ лобби `state=ingame` (браузер сам отвечает «The match has already started.»).
- **Мелкое (без вопроса):** `CommitNewLaunch` очищает `SelectedMapSize/Biome/Weather` — лаунчер ставит их **после**
  `TryPrepareOnlineMatch` (как `CampaignMatchBridge`); номера строк §1 поправлены.

## 4. Шаги
1. **Рефактор `GameSession` (отдельный коммит, офлайн то же):** `CommitNewLaunch` получает `matchId` (null → новый Guid).
2. **`TryPrepareOnlineMatch`:** у людей уже есть `MatchLoadout` (из лобби, `LoadoutTransfer.TryRead`) и `PlayerId` от хоста —
   не переназначать; `BlueprintQuota = new BlueprintQuota(loadout)` для людей; `AssignAiDecks` — только если
   `NetMatchContext.IsHost` (клиент получает `AiDeckName` в ростере); `collection.SelectDeck` — только для своей колоды;
   `Tactics.Clear()` у всех; `CommitNewLaunch(roster, rewardsEligible: true, matchId)`.
3. **Источник случайности генерации:** создать `MapGenerationRandomSource`; заменить все 6 вхождений
   `UnityMapGenerationRandom.Shared` (HexMapGenerator:59, CitadelSetupController:501, MapContent:32/54/64/72) на
   `MapGenerationRandomSource.Current`. `GameSession.ClearMatch` → `MapGenerationRandomSource.UseUnity()`. Запись в
   `MatchStateInventory` (держатель сессии; добиться зелёного `MatchStateInventoryTests`).
4. **Библиотека исключена онлайн (MP-D12).** `PlanEvents(..., bool includeCollectionRewardEvents = true)`:
   Было (фрагменты):
   ```csharp
   EventDefinition library = eventCatalog.events.FirstOrDefault(e => e?.grantsRandomCollectionCard == true);
   ...
   int target = Mathf.Clamp(random.Range(min, max + 1), guaranteedHexes.Count,
       Mathf.Min(candidates.Count + guaranteedHexes.Count, eventCatalog.events.Count));
   List<EventDefinition> chosenEvents = PickRandomDistinct(
       eventCatalog.events.Where(e => e != library).ToList(), target - (library != null ? 1 : 0), random);
   ```
   Стало:
   ```csharp
   var pool = eventCatalog.events.Where(e => e != null
       && (includeCollectionRewardEvents || !e.grantsRandomCollectionCard)).ToList();
   EventDefinition library = includeCollectionRewardEvents
       ? pool.FirstOrDefault(e => e.grantsRandomCollectionCard) : null;
   ...
   int target = Mathf.Clamp(random.Range(min, max + 1), guaranteedHexes.Count,
       Mathf.Min(candidates.Count + guaranteedHexes.Count, pool.Count));
   List<EventDefinition> chosenEvents = PickRandomDistinct(
       pool.Where(e => e != library).ToList(), target - (library != null ? 1 : 0), random);
   ```
   Важно: при офлайне `pool` содержит те же элементы, что `eventCatalog.events` без null, — убедиться, что
   `PickRandomDistinct` раньше не получал null-элементы (если получал — сохранить прежнее поведение и указать в отчёте).
   `CitadelSetupController.GenerateRandomEvents` передаёт `setupAuthority.IncludeCollectionRewardEvents`.
5. **`ISetupAuthority` в `CitadelSetupController`:** поле `ISetupAuthority setupAuthority` (по умолчанию
   `new OfflineSetupAuthority()`; мост подменяет на `OnlineSetupAuthority` до `Start` сцены через статическое
   `CitadelSetupController.AuthorityOverride`, сбрасываемое `GameSession.ClearMatch`). Переписать `BeginPlayerTurn(index)`:
   ```csharp
   private void BeginPlayerTurn(int index)
   {
       _currentPlayerIndex = index;
       PlayerSetupData player = _allPlayers[index];
       _currentCandidate = _startHexes[player];
       if (!setupAuthority.DecidesPlacements) return;                    // клиент ждёт PlacementDone (шаг 7)
       if (!player.IsHuman)
       {
           FinalizeAndAnnounce(player, _currentCandidate);               // офлайн = FinalizePlayer + AdvanceToNextPlayer
           return;
       }
       var options = PlacementOptions(player, _currentCandidate);
       setupAuthority.OnPlacementTurn(player, options);                  // онлайн: PlacementTurn всем
       if (setupAuthority.IsLocal(player))
       {
           // прежняя ветка хотсита/локальная расстановка — без изменений
           if (turnController != null && turnController.IsHotseat && !LocalSeat.Is(player)) { /* ShowSetupHandoff как было */ return; }
           BeginHumanPlacement(player);
       }
       // удалённый человек: хост ждёт PlacementChosen (OnlineSetupAuthority вызовет ApplyRemotePlacement)
   }
   ```
   `FinalizeAndAnnounce(player, hex)` = `FinalizePlayer(player, hex)` + (онлайн-хост) `PlacementDone` всем + `AdvanceToNextPlayer()`.
   `OnConfirmClicked`: вместо прямых `FinalizePlayer + AdvanceToNextPlayer` →
   `if (setupAuthority.DecidesPlacements) FinalizeAndAnnounce(...) else setupAuthority.OnLocalPlacementChosen(player, hex)`.
   Новые методы для моста: `internal void ApplyRemotePlacement(PlayerSetupData p, HexCoord hex)` (хост: hex ∈ `PlacementOptions`,
   иначе кандидат → `FinalizeAndAnnounce`) и `internal void ApplyPlacementDone(PlayerSetupData p, HexCoord hex)`
   (клиент: `FinalizePlayer` + `AdvanceToNextPlayer`), `internal void BeginRemoteChosenPlacement(PlayerSetupData p, IReadOnlyList<HexCoord> valid)`
   (клиент: `BeginHumanPlacement`, но список подсветки — из сообщения).
   `CompleteNewMatchAssembly`: `if (setupAuthority.StartsMatch) turnController.BeginGame(); else popupPanel.ShowForOther(null, "Waiting for the host…")`.
6. **`OnlineMatchLauncher.StartAsHost(lobby)`:**
   ```text
   roster = для каждого занятого слота:
       PlayerSetupData { PlayerId = Guid, Nickname, ColorIndex, Faction = PlayerSlotRules.ResolveRandomFaction(...),
                         Control = (слот хоста ? LocalHuman : человек ? RemoteHuman : Ai),
                         MatchLoadout = LoadoutTransfer.TryRead(slot.LoadoutBytes), AiDeckName = slot.AiDeckName }
   GameSession.AssignAiDecks(roster, catalog)
   mapSeed = new System.Random().Next(); weather = GameSession.ResolveWeather()
   msg = MatchStart { MatchId = Guid, Roster = DTO(roster), MapSize, Biome, WeatherProfile/Seed = weather, MapSeed, TurnTimerSeconds, FirstCanonSeq = 1 }
   Host.Broadcast(msg); Lobbies.SetData("state", "ingame"); OnMatchStart(msg)   // хост проходит тот же путь
   ```
7. **`OnlineMatchLauncher.OnMatchStart(msg)`** (у всех):
   ```text
   players = из msg.Roster (LoadoutBytes → LoadoutTransfer.TryRead; ошибка → MatchAborted локально и сообщение)
   NetMatchContext.Begin(msg.MatchId, localPlayerId = игрок с Peer == мой peer, peers, isHost)
   (S10b добавит сюда создание единственного OnlineTurnCoordinator — до загрузки сцены)
   OnlineControlMapper.Apply(players, localPlayerId)
   GameSession.SelectedMapSize/Biome/SelectedWeather = из msg
   MapGenerationRandomSource.UseSeed(msg.MapSeed)
   CitadelSetupController.AuthorityOverride = new OnlineSetupAuthority(...)
   GameSession.TryPrepareOnlineMatch(players, gameConfig, msg.MatchId, out err)
   SceneLoadCurtain.LoadScene(SceneNames.Game, gameConfig.PickLoadingScreenImage())
   ```
   Клиент после генерации карты (в `CitadelSetupController`, когда раскладка готова) → `MatchStartAck { MatchId, LayoutHash }`,
   где `LayoutHash = sha256(MatchSaveJson.Serialize(map.Layout))`. Хост сравнивает со своим; несовпадение →
   `MatchAborted(Error, "Map generation mismatch")` всем. Хост ждёт ack от всех (≤ 90 с; до S18b — без таймаута) и только
   потом вызывает `BeginPlayerTurn(0)` расстановки.
8. **Что синхронно, а что — только с хоста.** Общий seed синхронизирует лишь то, что идёт через `IMapGenerationRandom`
   (карта, кандидаты цитаделей, ресурсы, нейтралы, события). Стартовые руки (`DeckDraw` — `UnityEngine.Random`), доход,
   инициатива формирует **только хост**; копия клиента после расстановки — черновик, который целиком заменит первый канон
   (S10b). До первого канона клиент не показывает руку, ресурсы и панели хода и не принимает ввод на карте (проверить
   `CardHandUI`/`ResourceBarUI` в фазе расстановки; если они видны — скрыть через существующий путь наблюдателя, не новым кодом).
9. `PlayIntro` и начальный зритель: заменить `_allPlayers.FirstOrDefault(p => p.IsHuman)` на `LocalSeat.Current ?? _allPlayers.FirstOrDefault(p => p.IsHuman)`.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `MapGenerationDeterminismTests.SameSeedSameLayout` (Core, EditMode) | `MapGenerationRandomSource.UseSeed(7)` → `HexMapGenerator.Create(...)` дважды → сериализованные раскладки равны; seed 8 → отличается (если `Create` требует движка — `[Category("Extended")]`) |
| `OnlineEventPlanTests.NoLibraryOnline` (Map) | `PlanEvents(..., includeCollectionRewardEvents: false)` на 20 seed → ни одного `grantsRandomCollectionCard` |
| `…OfflinePlanUnchanged` | `true` с seed X → план совпадает с планом до изменения (зафиксировать ожидаемый список ключей в тесте до правки шага 4) |
| `OnlineRosterTests.RandomResolvedIdsUnique` | лобби с Random-фракцией и AI → ростер: фракции конкретные, PlayerId уникальны, Control по peer |
| `TryPrepareOnlineMatchTests.KeepsIdsAndMatchId` | ростер с PlayerId → после вызова Id и MatchId те же; у людей есть квота |
| существующие `CitadelSetup*`, `GameSession*`, `MatchSessionLifecycle*`, `MatchResourcePlacementTests` | зелёные |

## 6. Ожидаемый результат
У всех машин одинаковая карта; расстановка по очереди; клиент после расстановки ждёт канон («Waiting for the host…»).

## 7. Критерии приёмки
- [ ] `grep -rn "UnityMapGenerationRandom.Shared" Assets/Scripts` — только внутри `MapGenerationRandomSource.cs` и `IMapGenerationRandom.cs`.
- [ ] Тесты §5 зелёные; офлайн-план событий не изменился.
- [ ] Клиент не вызывает `BeginGame`.

## 8. Ручная проверка (владелец)
Dev, 2 человека + 1 AI: одинаковая карта у обоих; A ставит цитадель — B видит «A is choosing…» и затем маркер; B ставит у
себя; хост начинает матч; у клиента «Waiting for the host…». На карте онлайн-матча нет Библиотеки; офлайн она есть.

## 9. Стоп-условия
Генерация карты расходится при одном seed (тест шага 5 красный) → стоп, найти источник случайности мимо `IMapGenerationRandom`
и сообщить (не исправлять заменой в чужих системах без согласования).

## 10. Не делать
Синхронизировать руки/доход сидом; менять офлайн-расстановку; удалять код Библиотеки.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] 8 - [ ] 9 - [ ] тесты - [ ] PROGRESS.md
