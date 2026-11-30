# S17a — Отсоединённый бой: движок пишет в мир только через `IBattleWorld`

| Поле | Значение |
|---|---|
| Цель | движок боя можно запустить на копиях армий, не трогая мир машины (нужно зеркалу); финализация «итог боя → мир» отделена от «итога боя» |
| Зависит от | S16 |
| Масштаб | изменение архитектуры боя (рефактор, поведение то же) |
| Объём | ~4 новых файла, ~4 изменённых, ~700 строк + тесты |
| Офлайн-поведение | не меняется (живая реализация мира вызывает те же методы) |

## 1. Прочитать перед началом
**Обращения движка к миру (2026-11-30, `Combat/BattleEngine.cs`, проверено поиском):**
| Строка | Вызов | Метод `IBattleWorld` |
|---|---|---|
| 511 | `ArmyActions.AddBattleSummon(army, unit)` | `AddSummon` |
| 546, 1038, 1056, 1085 | `BuildingRegistry.FindAt(hex)` | `BuildingAt` |
| 752–753, 1158, 1302 | `ArmyActions.RemoveMember(army, unit, cleanup:false, …)` | `RemoveMember` |
| 756, 1159, 1304 | `StealthSystem.OnUnitRemoved(...)` | `OnUnitRemoved` |
| 1013–1014, 1131 | `ArmyActions.DeleteArmyIfEmptied(army)` | `DeleteArmyIfEmpty` |
| 1042, 1316, 1392 | `ArmyRegistry.AllAt(hex)` | `ArmiesAt` |
| 1046, 1396 | `BuildingRegistry.CaptureOrDestroy(building, owner, selection)` | `CaptureOrDestroy` |
| 1066, 1370 | `map.CanEnter(candidate, army)` | `CanEnter` |
| 1105 | `ArmyRegistry.MoveArmy(army, destination)` | `MoveArmy` |
| 1107 | `StealthSystem.RunChecksForArrival(army, destination)` | `OnArrival` |
| 1109 | `BuildingRegistry.CaptureOrDestroyIfUndefended(...)` | `CaptureOrDestroyIfUndefended` |
| 1113 | `DelayedBattleRegistry.IsHexPending(destination)` | `IsDelayedBattleAt` |
| 1130 | `ArmyActions.ClearMembers(army)` | `ClearMembers` |
| 1323 | `ArmyActions.ImprisonMember(hero, army, prison)` | `Imprison` |
| 1346 | `BuildingRegistry.AllBuildings()` | `AllBuildings` |
| `SandstormState.Snapshot` (2 места) | погода | `Weather` |
Также `VisionSystem.BeginMutation/PublishAfterMutation/NotifyContentChanged` — оборачиваются живой реализацией; в
отсоединённой — пустые. Перед правкой — повторный поиск по `Combat/BattleEngine*.cs`; новая строка вне таблицы → стоп.

Дополнительно: `Combat/BattleEncounterCoordinator.cs` (`Engine.ApplyEncounterResult`, `PublishFinalization`,
`BuildCaptureKillQueue`) и `UI/BattleScreen/BattleScreenUI.Combat.cs` (`HandleBuildingOnArmyDefeat`) — применение итога в мир.

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Combat/IBattleWorld.cs` | интерфейс |
| `Assets/Scripts/Combat/LiveBattleWorld.cs` | делегирует в текущие статические вызовы (поведение то же) |
| `Assets/Scripts/Combat/DetachedBattleWorld.cs` | работает только со списками членов копий армий |
| `Assets/Scripts/Multiplayer/BattleSetupCodec.cs` | снимок участников боя (расширение `EncounterSetupCodec`, S15b) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Combat/BattleEngine.cs` | конструктор принимает `IBattleWorld` (по умолчанию `LiveBattleWorld`); все строки таблицы → методы мира |
| `Combat/BattleEncounterCoordinator.cs`, `UI/BattleScreen/BattleScreenUI.Combat.cs` | применение итога — только при `world.AppliesResults` |
### Запрещено трогать
Правила боя; сеть (S17b).

## 3. Контракты (C#)
```csharp
namespace Game.Combat
{
    public interface IBattleWorld
    {
        bool AppliesResults { get; }   // Live: true; Detached: false (итог в мир не применяется)
        BuildingData BuildingAt(Game.HexGrid.HexCoord hex);
        System.Collections.Generic.IReadOnlyList<ArmyData> ArmiesAt(Game.HexGrid.HexCoord hex);
        System.Collections.Generic.IEnumerable<BuildingData> AllBuildings();
        bool CanEnter(Game.HexGrid.HexCoord hex, ArmyData army);
        bool IsDelayedBattleAt(Game.HexGrid.HexCoord hex);
        Game.Map.SandstormSnapshot Weather();                       // тип — тот, что возвращает SandstormState.Snapshot
        bool AddSummon(ArmyData army, UnitData unit);
        bool RemoveMember(ArmyData army, UnitData unit, bool cleanup, bool publish);
        void OnUnitRemoved(UnitData unit, bool deferCarrierCleanup = false, bool deferNotifications = false);
        void DeleteArmyIfEmpty(ArmyData army);
        void ClearMembers(ArmyData army);
        void MoveArmy(ArmyData army, Game.HexGrid.HexCoord destination);
        void OnArrival(ArmyData army, Game.HexGrid.HexCoord destination);
        void CaptureOrDestroy(BuildingData building, Game.Players.PlayerSetupData owner);
        void CaptureOrDestroyIfUndefended(Game.HexGrid.HexCoord hex, Game.Players.PlayerSetupData owner);
        void Imprison(UnitData hero, ArmyData source, ArmyData prison);
        System.IDisposable BeginMutation();
    }
    public sealed class LiveBattleWorld : IBattleWorld { public LiveBattleWorld(Game.Map.HexMap map, Game.Map.HexSelectionController selection); }
    public sealed class DetachedBattleWorld : IBattleWorld
    {
        // Копии армий и (если бой у постройки) копия постройки; карта — проходимость гексов из setup.
        public DetachedBattleWorld(System.Collections.Generic.IReadOnlyList<ArmyData> armies, BuildingData buildingOrNull,
            System.Func<Game.HexGrid.HexCoord, ArmyData, bool> canEnter, Game.Map.SandstormSnapshot weather);
    }
}
```
Точные типы погоды, постройки и сигнатуры сверить с кодом; имена методов интерфейса — как здесь.

## 4. Шаги
1. **`LiveBattleWorld`** — каждый метод вызывает ровно тот статический метод из таблицы §1 (с тем же `hexSelectionController`).
2. **`BattleEngine`**: новый параметр конструктора `IBattleWorld world = null` (`null` → `new LiveBattleWorld(map, selection)`);
   заменить все строки таблицы на `world.<метод>`. Отдельный коммит «refactor»; все тесты боя зелёные.
3. **`DetachedBattleWorld`**: `RemoveMember` — убрать из `army.Members` (через тот же `ArmyData` API, что `ArmyActions` использует для
   отсоединённых армий; без реестров); `DeleteArmyIfEmpty`, `MoveArmy`, `OnArrival`, `CaptureOrDestroy*`, `Imprison` — только
   изменения копий, без реестров; `BeginMutation` — пустой `IDisposable`; `AppliesResults = false`.
4. **Разделение финализации:** в `BattleEncounterCoordinator` и `BattleScreenUI.Combat` каждое применение итога в мир
   (`ApplyEncounterResult`, `PublishFinalization`, `HandleBuildingOnArmyDefeat`, создание отложенных боёв, удаление пустых
   армий, награды) выполняется только при `engine.World.AppliesResults`. Итог боя для показа (`BattleEndStatus`, потери)
   считается одинаково в обоих случаях. Инвентаризация вызовов финализации — список в отчёте (по поиску в этих двух файлах).
5. **`BattleSetupCodec`** (расширение `EncounterSetupCodec`): армии целиком (юниты в порядке ростера, экипировка — DTO сейва),
   постройка гекса (DTO сейва) или null, проходимость соседних гексов (для отступления — список `HexCoord` с флагом),
   погода, руки тактик сторон, `BattleSeed`, вид столкновения, инициатор. `BuildDetached(setup) → (BattleState, DetachedBattleWorld)`.

## 5. Тесты (`Assets/Editor/Tests/Combat/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `DetachedBattleParityTests` | один setup: бой на живом мире (тестовая сцена мира, как в существующих тестах захвата постройки) и на отсоединённом с тем же seed и потоком вводов → одинаковые digest на каждом шаге и одинаковый итог |
| `DetachedBattleIsolationTests` | бой на отсоединённых копиях до конца → реестры (`ArmyRegistry`, `BuildingRegistry`), владельцы построек, члены исходных армий не изменились |
| `BattleSetupCodecTests.RoundTrip` | армии/постройка/погода → bytes → копии с теми же id, HP, экипировкой |
| существующие тесты боя | зелёные |

## 6. Ожидаемый результат
Офлайн всё как раньше; бой можно воспроизвести на копиях без побочных эффектов.

## 7. Критерии приёмки
- [ ] В `BattleEngine*.cs` нет прямых обращений к реестрам/`ArmyActions`/`StealthSystem` (поиск по таблице §1).
- [ ] Тесты §5 зелёные.

## 8. Ручная проверка
Офлайн: бой у постройки с захватом, отступление, захват героя в плен, призыв — как раньше.

## 9. Стоп-условия
Найдено обращение к миру вне таблицы §1 → стоп. `ArmyData` не позволяет менять членов без реестра → стоп.

## 10. Не делать
Сеть; изменения правил.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] тесты - [ ] PROGRESS.md
