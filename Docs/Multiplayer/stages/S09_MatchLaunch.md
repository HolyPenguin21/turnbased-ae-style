# S09 — Запуск онлайн-матча и расстановка цитаделей

**Цель.** Start в лобби → у всех загружается сцена Game с одинаковой картой (seed хоста), каждый
человек ставит свою цитадель на своей машине, хост финализирует и начинает матч.
**Зависит от:** S08. **Масштаб:** изменение архитектуры запуска.
**Читать:** `Core/GameSession.cs` (`TryPrepareMatch`, `CommitNewLaunch` в `GameSession.Lifecycle.cs`,
`AssignAiDecks`, `AssignPlayerIdentities`, `ResolveWeather`), `Setup/GameSetupController.cs`
(`OnStartGameClicked`, `ResolveRandomFactions`), `Setup/CitadelSetupController.cs` (+ `.MapContent.cs`),
`Terrain/IMapGenerationRandom.cs`, `Tools/HexMapGenerator.cs`, `Turns/GameTurnController.cs` (`BeginGame`),
Protocol.md §3.2–§3.3.

## Шаги
1. **Рефактор `GameSession` (отдельный коммит, офлайн-поведение то же):**
   - `CommitNewLaunch(players, rewardsEligible)` → `CommitNewLaunch(players, rewardsEligible, string matchId = null)`
     (null → новый Guid, как сейчас).
   - Тело `TryPrepareMatch` разделить на шаги-методы: `BuildLoadout` (уже из S08),
     `ApplyLoadouts(players, snapshots)`, `AssignAiDecks` (есть), `AssignPlayerIdentities` (есть).
     `TryPrepareMatch` = их композиция, как сейчас. Тесты `GameSession*`/`MatchSessionLifecycle*` зелёные.
2. `GameSession.TryPrepareOnlineMatch(List<PlayerSetupData> roster, IProgressionContent content,
   string matchId, out string error)`: роли уже проставлены (`OnlineControlMapper`), у людей уже есть
   `MatchLoadout` (из лобби), `PlayerId` назначены хостом — **не** переназначать; квоты
   (`BlueprintQuota`) строить тем же `ApplyLoadouts`; AI-колоды — `AssignAiDecks` только на хосте
   (клиент получает `AiDeckName` в ростере); `collection.SelectDeck` — только для своей колоды;
   `CommitNewLaunch(roster, rewardsEligible: true, matchId)`.
3. **Единый источник случайности генерации:** `Terrain/MapGenerationRandomSource.cs`:
   ```csharp
   public static class MapGenerationRandomSource {
       public static IMapGenerationRandom Current { get; private set; } = UnityMapGenerationRandom.Shared;
       public static void UseSeed(int seed) => Current = new SeededMapGenerationRandom(seed);
       public static void UseUnity() => Current = UnityMapGenerationRandom.Shared;
   }
   internal sealed class SeededMapGenerationRandom : IMapGenerationRandom { System.Random _r; ...
       // Range(int min, int max): max exclusive, как Unity; Range(float min, float max): inclusive по смыслу Unity — min + (max-min)*NextDouble()
   }
   ```
   Заменить **все** `UnityMapGenerationRandom.Shared` в `HexMapGenerator`, `CitadelSetupController`,
   `CitadelSetupController.MapContent` на `MapGenerationRandomSource.Current`. Сброс в `UseUnity()` —
   в `GameSession.ClearMatch` и запись в `MatchStateInventory`. Тест: две генерации `HexMapGenerator.Create`
   с одним seed → одинаковый `HexMapLayout` (сравнить сериализацией тем же кодеком, что сейв).
4. `Multiplayer/OnlineMatchLauncher.cs`:
   - хост `StartAsHost(LobbyState)`: построить ростер (`PlayerSetupData` на занятые слоты: ник, цвет,
     фракция — Random разрешить здесь тем же кодом, что `GameSetupController.ResolveRandomFactions`
     (вынести его в `PlayerSlotRules.ResolveRandomFaction`), `Control`, loadout из лобби, `PlayerId = Guid`),
     `AssignAiDecks`, выбрать `mapSeed` и погоду (`GameSession.ResolveWeather()` на хосте), разослать
     `MatchStart`; данные лобби `state=ingame`.
   - все (включая хоста): по `MatchStart` → `NetMatchContext.Begin(...)` → `OnlineControlMapper.Apply` →
     `GameSession.SelectedMapSize/Biome/SelectedWeather` из сообщения → `MapGenerationRandomSource.UseSeed(mapSeed)`
     → `TryPrepareOnlineMatch` → `SceneLoadCurtain.LoadScene(SceneNames.Game, …)`.
   - клиент после загрузки сцены и генерации карты → `MatchStartAck` с полем `layoutHash` (sha256
     сериализованного `HexMapLayout` — тем же кодеком, что сейв; добавить поле в Protocol.md §3.2). Хост сравнивает
     со своим; несовпадение → `MatchAborted(Error, "Map generation mismatch")` всем (значит, сборки различаются
     в обход buildHash — ошибка, а не штатная ситуация). Хост ждёт ack от всех (баннер «Waiting for players
     to load (n/m)»; таймаут 90 с → игрок считается отключившимся → правило S18; до S18 — ждать).
5. `CitadelSetupController` — **переписать** `BeginPlayerTurn(index)` под три случая:
   | Игрок | Офлайн (как сейчас) | Онлайн-хост | Онлайн-клиент |
   |---|---|---|---|
   | AI | `FinalizePlayer(candidate)` | то же + `PlacementDone` всем | ждать `PlacementDone` |
   | локальный человек | `BeginHumanPlacement` | `PlacementTurn` всем, локальная расстановка, по подтверждению → `PlacementDone` | по `PlacementTurn` — локальная расстановка по присланному списку `validHexes`, подтверждение → `PlacementChosen` |
   | удалённый человек | — | `PlacementTurn` всем, ждать `PlacementChosen`, проверить hex ∈ `PlacementOptions`, иначе кандидат; → `PlacementDone` | показать «<ник> is choosing a citadel», ждать `PlacementDone` |
   Все машины по `PlacementDone` вызывают `FinalizePlayer(player, hex)` и `AdvanceToNextPlayer()` —
   один путь. Сетевые вызовы — через интерфейс `ISetupAuthority` (в `Setup/`), реализуемый мостом;
   офлайн — реализация по умолчанию «всё локально» (никаких `if online` в разных местах контроллера,
   только выбор реализации).
6. `PlayIntro` и начальный зритель (`CitadelSetupController` ~`:225`, `:673`): в онлайне — локальный игрок
   (`LocalSeat.Current` уже даёт его после маппера; заменить `FirstOrDefault(p => p.IsHuman)` на
   `LocalSeat.Current ?? первый человек`).
7. Конец расстановки: хост → `turnController.BeginGame()` как сейчас. Клиент → `BeginGame` **не**
   вызывается; показывается «Waiting for the host…» (`popupPanel.ShowForOther`), пока не придёт первый
   канон (S10). Проверить, что у клиента до канона ничего не стартует (AI, ходы).
8. **Что общее, а что — только с хоста.** Общий seed синхронизирует лишь генерацию карты и расстановку
   (всё, что идёт через `IMapGenerationRandom`). Стартовые руки (`DeckDraw` берёт `UnityEngine.Random`),
   содержимое мира после расстановки (нейтралы, ресурсы, события — если хоть что-то идёт мимо
   `IMapGenerationRandom`), доход и инициатива формирует **только хост**; локальная копия клиента после
   расстановки — черновик, который целиком заменяет первый канон. Поэтому клиент до первого канона не
   показывает руку, ресурсы и панели хода (HUD скрыт или пуст — проверить `CardHandUI`/`ResourceBarUI` при
   `Phase` расстановки) и не принимает ввод на карте.

9. **Библиотека исключена из мультиплеера (MP-D12).** Размещает события `MatchMapContentPlanner.PlanEvents`
   (вызов — `CitadelSetupController.GenerateRandomEvents`). Сейчас Библиотека обязательна: берётся первой записью
   с `grantsRandomCollectionCard`, под неё резервируются место в бюджете и запасной гекс. Добавить параметр
   `bool includeCollectionRewardEvents = true`; при `false`:
   - `library = null` (резерв места и запасного гекса не выполняется);
   - из списка выбора исключить **все** записи с `grantsRandomCollectionCard` (сейчас фильтр `e != library` —
     при `library == null` он пропустил бы Библиотеку в обычную выборку);
   - верхнюю границу `target` считать по числу оставшихся записей.
   Её место в бюджете занимает обычное событие. Значение параметра задаёт единая точка настройки расстановки
   (`ISetupAuthority` из шага 5): офлайн — `true`, онлайн — `false` на всех машинах. Существующие вызовы и тест
   `MatchResourcePlacementTests` используют значение по умолчанию. Продолжение MP-сейва новых событий не генерирует.
   Остальной код Библиотеки (выдача награды, попапы, справка) не менять — без размещения он в онлайне не вызывается.

## Тесты
- `OnlineEventPlanTests`: `includeCollectionRewardEvents: false` на нескольких seed → в плане нет ни одной записи с
  `grantsRandomCollectionCard`; `true` → Библиотека есть, план совпадает с прежним (офлайн не изменился).
- `MapGenerationDeterminismTests` (шаг 3) — если `HexMapGenerator.Create` требует движка, пометить
  `Extended` и проверить в Unity.
- `OnlineRosterTests`: ростер из `LobbyState` — PlayerId уникальны, Random разрешён, контроль по peer.
- `TryPrepareOnlineMatchTests`: PlayerId и matchId не меняются; квота у людей; AI-колоды не
  перевыбираются на клиенте.
- Существующие `CitadelSetup*`, `GameSession*`, `MatchSessionLifecycle*` — зелёные (офлайн не изменился).

## Ручная проверка (владелец)
Dev, 2 человека + 1 AI: у обоих одна и та же карта; A ставит цитадель — B видит «A is choosing…»,
затем маркер; B ставит у себя; хост начинает матч; клиент ждёт канон.
