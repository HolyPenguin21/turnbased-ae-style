# S14a — Лента хода: источник событий и фильтр тумана

| Поле | Значение |
|---|---|
| Цель | на машине, где идёт ход, события мира превращаются в пакеты ленты для каждого удалённого зрителя — строго в пределах его тумана |
| Зависит от | S11a |
| Масштаб | новая функция (только данные; показ — S14b) |
| Объём | ~4 новых файла, ~4 изменённых, ~600 строк + тесты |
| Офлайн-поведение | не меняется (рефактор `CaptureDeparture` и видимости армии — без смены поведения) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Map/MapObservationSystem.cs:55–80` | `CaptureDeparture(army, from, to)`: зрители `VisionSystem.ViewersOf(from)`, не видящие `to`, получают `ObservedArmy.Capture(army, from, viewer).AtObservedEndpoint(to)` |
| `Map/ArmyRegistry.cs:137–175` | `ArmyRelocated`, `ArmyRemoved`, `MoveArmy` (вызывает `CaptureDeparture`) |
| `Map/BuildingRegistry.cs:29–40` | `BuildingDestroyed`, `BaseCaptured`, `VisualStateChanged`, `StructureLost` |
| `Map/InfrastructureActions.cs:67` (`BaseFounded`), `Map/ArmyActions.cs:16` (`UnitDeployed`) | |
| `Aviation/AviationCombatOperation.cs:27` (`StrikeCompleted`) | удары |
| `Combat/BattleEncounterCoordinator.cs` | начало/итог столкновения (точку найти) |
| `Ai/AiActivityFeed.cs` | `Reported`, `Phrase` |
| `Map/VisionSystem.cs:86–105` | `IsVisible(player, hex)`, `ViewersOf` |
| `Map/StealthSystem.cs:302–345` | `IsHiddenFrom`, `HasAnyTargetableMember` |
| `Map/HexSelectionController.Visuals.cs` / `ArmyController.cs` | как карта решает показать армию зрителю (для шага 1) |
| `Saves/MatchPresentationVisualCodec.cs:12, 122` | `CaptureVisual(MapObjectVisual)` / `RestoreVisual(MatchFrozenVisualData)` (сейчас `private`) |
| `Protocol.md` §3.6, `Messages.md` §3.6 | |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Map/ArmyVisibility.cs` | единый предикат видимости армии зрителю |
| `Assets/Scripts/Map/DepartureObservation.cs` | чистая функция «кто и что видит при шаге армии» |
| `Assets/Scripts/Net/Core/Messages/FeedMessages.cs` | `FeedBatch`, `FeedEventDto` + регистрация |
| `Assets/Scripts/Multiplayer/TurnFeedFilter.cs` | чистый фильтр (тестируемый) |
| `Assets/Scripts/Multiplayer/TurnFeedProducer.cs` | подписки, накопление, отправка |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Map/MapObservationSystem.cs` | `CaptureDeparture` вызывает `DepartureObservation` |
| место, где визуал армии решает видимость | вызывает `ArmyVisibility.CanSee` |
| `Saves/MatchPresentationVisualCodec.cs` | `CaptureVisual`/`RestoreVisual` → `internal` |
| `Combat/BattleEncounterCoordinator.cs` | `public static event` начала и итога столкновения, если их нет |
### Запрещено трогать
Мир зрителя, `HumanVisualMemory`, правила видимости и скрытности (только вынос без изменения).

## 3. Контракты (C#)
```csharp
namespace Game.Map
{
    public static class ArmyVisibility
    {
        // Ровно то правило, по которому карта показывает армию текущему зрителю — вынесено без изменений.
        public static bool CanSee(Game.Players.PlayerSetupData viewer, ArmyData army, Game.HexGrid.HexCoord hex);
    }
    public readonly struct DepartureSighting { public readonly Game.Players.PlayerSetupData Viewer; public readonly ObservedArmy Payload; }
    public static class DepartureObservation
    {
        // Зрители, видевшие армию в from и не видящие to: что они запомнят (конечная точка — to, содержимое to не раскрыто).
        public static System.Collections.Generic.List<DepartureSighting> Compute(ArmyData army, Game.HexGrid.HexCoord from, Game.HexGrid.HexCoord to);
    }
}
namespace Game.Multiplayer
{
    public enum FeedVisibility { Hidden, Visible }
    public static class TurnFeedFilter
    {
        // Решения фильтра в чистом виде (входы — результаты предикатов), чтобы тестировать без мира.
        public static Game.Net.FeedEventDto? Step(int armyId, string ownerId, bool sawBefore, bool seesAfter,
            Game.HexGrid.HexCoord from, Game.HexGrid.HexCoord to, byte[] appearanceIfNew);
        public static Game.Net.FeedEventDto? Strike(bool seesFrom, bool seesTo, Game.HexGrid.HexCoord from, Game.HexGrid.HexCoord to, byte kind);
        public static Game.Net.FeedEventDto? Battle(bool seesHex, Game.HexGrid.HexCoord hex, string attacker, string defender, string winnerOrNull);
    }
    public sealed class TurnFeedProducer
    {
        public void Start();    // подписки; только на машине, где идёт ход (клиент-арендатор или хост)
        public void Stop();
        public void Tick(long nowMs);    // раз в 100 мс: FeedBatch каждому удалённому зрителю
    }
}
```

### Уточнения при выполнении (код и ответы владельца 2026-12-04)
- Правило видимости армии — `HexSelectionController.VisibleForLayout` (единственное место решения живого маркера;
  `ShowArmyDepartingVisibleHex`/`ProjectSightingsOfNewMarker` — память, не живой маркер). `ArmyVisibility.CanSee(viewer, army, hex)`
  читает `VisionSystem.IsVisible(viewer, hex)`; карта передаёт свой ответ по гексу (`IsVisibleToCurrentViewer`, с отладочным
  раскрытием) через `internal CanSee(viewer, army, bool hexVisible)`; «нет зрителя» и карта конца матча остаются в карте.
- `DepartureObservation.Compute` использует `MapObservationSystem.ObservedEnemyArmiesAt` (стал `internal`).
- Начало/итог боя — существующие `BattleEngine.EncounterStarted` / `EncounterFinalized`; `BattleEncounterCoordinator` не менялся.
- Удары (ответ владельца): `AviationCombatOperation.StrikeCompleted` — событие экземпляра; добавлено
  `public static event AnyStrikeCompleted(ArmyData, HexCoord)` — обычная атака авиации, и показанный, и безголовый путь
  (`AviationCombatPresenter.OperationCompleted` поднимается только на показываемом пути); взрывы — новое
  `ExplosionAttack.Exploded` (после `Complete`, если поражена хоть одна цель); оба поднимаются через
  `VisionSystem.PublishAfterMutation`, бомба с самолёта даёт одно событие (`Bomb`), а не два. Удар авиации — по одному
  гексу (from = to); взрыв идёт с гекса пусковой армии (`LauncherArmy.Hex`, иначе гекс взрыва): невидимое начало
  скрыто (`HasFrom = false`). Вид: авиация — `Air`, взрыв с самолёта — `Bomb`, иначе `Missile`.
- Внешний вид (ответ владельца): `MatchPresentationCodec.CaptureLiveAppearance(live)` (файл
  `MatchPresentationVisualCodec.cs`) делает `CreateFrozenSnapshot()`, снимает `CaptureVisual` (остался private) в JSON,
  уничтожает копию; продюсер: больше `FeedEventDto.MaxAppearance` или ошибка → `null`. Обратное — `internal RestoreVisual`.
- Подключение (ответ владельца): `OnlineTurnCoordinator` владеет `TurnFeedProducer` как `RemoteDecisionChannel`: клиент —
  `Start` после восстановления мира аренды (`OnRestoreCompleted`), `Stop` при сдаче хода, новом снимке, ошибке, итоге;
  хост — `Stop` в `OnHumanTurnStarting` (до канона) и `OnTurnStarted`, `Start` в `OnTurnStarted` для любого хода, кроме
  удалённого человека; `Tick` из `Tick`; `OnFeedBatch` пересылает пакет держателя активной аренды адресату.
- Формат события: место — `Hexes[0]`; `BattleAt.WinnerPlayerId`: `null` — бой начат, `""` — итог без победителя;
  `BuildingChanged`: вид — `Text` (`CatalogSource.authoredKey`), `PlayerId == null` — постройки нет. Источник зданий —
  `BaseFounded` и `BuildingRegistry.VisualStateChanged` (захват/разрушение); фасилити внутри базы в ленту не идут.
- Сверх плана: `TurnFeedFilter.Removed`/`Building`; продюсер также следит за `ArmyActions.UnitDeployed` и
  `StealthSystem.StealthChangedAt` (армия появилась/исчезла без шага). Конструктор продюсера принимает отправку, номер
  канона, текущего игрока, игроков, внешний вид, часы и лог (для тестов). `FeedVisibility` не создан (не используется).
- Лента следит только за армиями с собственным маркером (`ArmyVisibility.HasMarker`: не пустые, не тюрьма, не аэродром и
  не палуба) — то же правило, что у карты и `ObservedEnemyArmiesAt`. Потеря/возврат обзора зрителя без шага армии
  (`VisionSystem.VisibilityChanged`) сверяет все армии: `ArmyGone(LeftView)` / `ArmyAppeared`.
- Перепроверка (refactor без смены поведения): общие `NetWriter.WriteArray` / `NetReader.ReadArray` для всех массивов
  сообщений (строки, ростер, чат, гексы, лобби, лента); `NetHex` (`HexCoord` ↔ `HexDto`); тестовый `ArmyTestKit`.
- Не попадают в ленту (канон покажет): разделение армии без шага, постройка фасилити; причина `Merged` пока не выдаётся.

## 4. Шаги
1. **`ArmyVisibility.CanSee`:** найти в `ArmyController`/`HexSelectionController.Visuals` место, где армия показывается
   или прячется для `VisionSystem.CurrentViewer` (видимость гекса + скрытность членов). Вынести условие в метод с явным
   `viewer`; исходное место вызывает `CanSee(VisionSystem.CurrentViewer, army, hex)`. Отдельный коммит «refactor».
2. **`DepartureObservation.Compute`:** вынести из `CaptureDeparture` список наблюдений (цикл по `VisionSystem.ViewersOf(from)`
   с условиями `HumanVisualMemory.Tracks(viewer) && !VisionSystem.IsVisible(viewer, to) && ObservedEnemyArmiesAt(viewer, from).Contains(army)`).
   `CaptureDeparture` вызывает `Compute` и дальше делает то же. Поведение то же (существующие тесты наблюдения зелёные).
3. **`TurnFeedFilter.Step`:**
   ```text
   !sawBefore && !seesAfter → null
   !sawBefore &&  seesAfter → ArmyAppeared(armyId, owner, appearanceIfNew, to)
    sawBefore &&  seesAfter → ArmyPath(armyId, owner, appearance = null, hexes = [to])        // продюсер склеивает шаги
    sawBefore && !seesAfter → ArmyGone(armyId, LeftView, to)                                   // как CaptureDeparture: видно, КУДА шагнула
   ```
   `Strike`: `!seesFrom && !seesTo → null`; иначе `HasFrom = seesFrom`, `HasTo = seesTo`, в `Hexes` только видимые концы.
   `Battle`: `!seesHex → null`.
4. **`TurnFeedProducer`** (запускается: клиентом при получении аренды, хостом при начале любого хода, кроме хода удалённого
   клиента; останавливается при конце хода):
   ```text
   зрители = живые люди с Control == RemoteHuman, кроме текущего игрока (хост сам — не удалённый)
   ArmyRelocated(army, from, to):
     для каждого зрителя v:
       saw = ArmyVisibility.CanSee(v, army, from)  — вычислять ДО применения шага нельзя (событие после) →
             хранить множество «видимых армий» по зрителю, обновлять на каждом событии
       sees = ArmyVisibility.CanSee(v, army, to)
       appearance = (!saw && sees) ? AppearanceBytes(army) : null
       ev = TurnFeedFilter.Step(...) → в буфер v (подряд идущие ArmyPath одной армии склеить в один Hexes[])
   ArmyRemoved(army) → для видевших: ArmyGone(Destroyed | Merged — по причине события, иначе Destroyed)
   StrikeCompleted / удары взрывом → TurnFeedFilter.Strike
   столкновение начато/завершено → TurnFeedFilter.Battle
   BaseFounded / BuildingDestroyed / BaseCaptured / VisualStateChanged → BuildingChanged, если гекс виден зрителю
   AiActivityFeed.Reported(a) → TurnActivity всем зрителям (без координат)
   Tick: каждые 100 мс непустые буферы → FeedBatch{ ViewerPlayerId, CanonSeq = LastPublished/Applied, Events } → хосту
         (клиент) или напрямую зрителю (хост); хост пересылает адресату
   AppearanceBytes(army) = UTF8(MatchSaveJson.Serialize(MatchPresentationVisualCodec.CaptureVisual(army.Controller.Visual)))
   ```
5. **Не раскрывать лишнего:** внешний вид берётся только когда армия **стала видимой** зрителю (и тогда она видна целиком
   по правилам скрытности — `CanSee` уже учитывает); путь содержит только гексы, где зритель видит армию.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `TurnFeedFilterTests.FogToFogNothing` | saw=false, sees=false → null |
| `…EnterViewAppears` | saw=false, sees=true → `ArmyAppeared` с appearance |
| `…LeaveViewEndpoint` | saw=true, sees=false → `ArmyGone(LeftView)` с гексом `to` |
| `…StrikeFromFogHidesOrigin` | seesFrom=false, seesTo=true → `HasFrom=false`, в `Hexes` только `to` |
| `…BattleInFogNothing` | seesHex=false → null |
| `ArmyVisibilityParityTests` | для фикстуры видимости/скрытности: `CanSee(viewer, …)` = прежнее решение визуала (существующие тесты видимости зелёные) |
| `DepartureObservationTests` | существующие тесты `CaptureDeparture`/`HumanVisualMemory` зелёные; `Compute` даёт тот же список |
| `FeedBatchCodecTests.RoundTrip` | все виды событий → кодек → равны |

## 6. Ожидаемый результат
Во время хода удалённые зрители получают пакеты ленты; на их экране пока ничего не меняется (показ — S14b).

## 7. Критерии приёмки
- [x] Рефакторы шагов 1–2 — отдельный коммит, офлайн-тесты видимости и наблюдения зелёные.
- [x] Тесты §5 зелёные. - [x] Лента не формируется для зрителя, видящего только туман (тест).

## 8. Ручная проверка
Лог `[MP] feed → <viewer>: <n> events` в debug-сборке во время хода; события только из видимых зрителю гексов.

## 9. Стоп-условия
Правило видимости армии зрителю разбросано по нескольким местам с разной логикой → стоп с описанием мест.

## 10. Не делать
Своё правило видимости; отправку событий из тумана; изменение мира зрителя.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] тесты - [x] PROGRESS.md
