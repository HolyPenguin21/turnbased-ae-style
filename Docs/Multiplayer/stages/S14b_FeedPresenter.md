# S14b — Лента хода: показ у зрителя

| Поле | Значение |
|---|---|
| Цель | зритель видит чужой ход вживую в своём тумане: призрачные токены идут по гексам, маркеры боёв, удары, строка активности; канон всё выравнивает |
| Зависит от | S14a |
| Масштаб | новая функция (представление) |
| Объём | ~2 новых файла, ~2 изменённых, ~500 строк |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Map/MapObjectVisual.cs:53, 118` | `CreateFrozenSnapshot`, `CopyAppearanceFrom`, `SetVisible` |
| `Map/HexSelectionController.Visuals.cs:110–160` | как создаётся призрак «запомненной» армии (`CreateFrozenSnapshot`, размещение по `HexObjectLayout`) |
| `Saves/MatchPresentationVisualCodec.cs` | `RestoreVisual(MatchFrozenVisualData)` (стал `internal` в S14a) |
| `Map/MoveArrowMarker.cs` | стрелка движения |
| `Map/HexMap.cs` | `HexToWorld` |
| `UI/Popups/PopupPanelUI.cs` | `ShowForOther(player, activity)` |
| `UI_Assembly.md` §4 | объект `TurnFeedPresenter` |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/TurnFeedPresenter.cs` | MonoBehaviour в сцене Game |
| `Assets/Scripts/Multiplayer/FeedGhostRegistry.cs` | призраки по `armyId` (чистый учёт для тестов) |
### Изменить
| Файл | Что |
|---|---|
| `Multiplayer/MatchSnapshotService.cs` | событие `CanonApplied` → очистка призраков (уже есть из S10b) |
| `Multiplayer/OnlineMatchLauncher.cs` | привязать презентер после загрузки сцены |
### Запрещено трогать
Мир зрителя (реестры, `VisionSystem`, `HumanVisualMemory`), камеру, сцену (объект ставит владелец).

## 3. Контракты (C#)
```csharp
namespace Game.Multiplayer
{
    public sealed class TurnFeedPresenter : UnityEngine.MonoBehaviour
    {
        // SerializeField (UI_Assembly.md §4): ghostRoot (Transform), battleMarkerPrefab (GameObject), stepSeconds = 0.35f
        public void Enqueue(Game.Net.FeedBatch batch);
        public void ClearAll();             // вызывается по CanonApplied
    }
    public sealed class FeedGhostRegistry
    {
        public bool TryGet(int armyId, out Game.Map.MapObjectVisual ghost);
        public void Add(int armyId, Game.Map.MapObjectVisual ghost);
        public void Remove(int armyId);
        public System.Collections.Generic.IEnumerable<int> Ids { get; }
    }
}
```

### От S14a
- Пакеты приходят: клиенту — `FeedBatch` от хоста (подписки ещё нет); хосту для своего игрока — в
  `OnlineTurnCoordinator.OnFeedBatch` (сейчас отбрасывается).
- `BattleAt.WinnerPlayerId`: `null` — начат, `""` — итог без победителя. Место события — `Hexes[0]`.
- Класс кодека — `MatchPresentationCodec` (файл `MatchPresentationVisualCodec.cs`): снимок — `CaptureLiveAppearance(live)`
  (JSON UTF-8 замороженной копии), обратное — `internal RestoreVisual`; симметричный `RestoreAppearance(bytes)` добавить
  рядом, а не разбирать JSON в презентере.
- `ArmyGone(LeftView)` приходит и без шага армии — зритель потерял обзор (`VisionSystem.VisibilityChanged`); `Strike` взрыва
  начинается с гекса пусковой армии (`HasFrom = false`, если зритель его не видит).

### Уточнения при выполнении (код и ответы владельца 2026-12-04)
- Активность (ответ владельца): у презентера нет `popupPanel`, а прямой `ShowForOther` отменяет открытое решение. Логика
  локального AI вынесена refactor-коммитом в `internal GameTurnController.ShowOtherTurnActivity(player, phrase)` (только поверх
  баннера «чужой ход», без повтора фразы); её зовут и `OnAiActivityReported`, и презентер. `ShowOtherTurn` (только онлайн)
  теперь запоминает показанную строку — следующая фраза ленты сравнивается с ней.
- Стрелки (ответ владельца): `MoveArrowMarker.Show` всегда рисует бейджи стоимости; добавлен `ShowRoute(points, color)` — та же
  стрелка без бейджей (`Show` не изменился по поведению). Цвета — `GameConfig.moveArrowMoveColor` (путь) и
  `moveArrowAttackColor` (удар).
- Подключение: `OnlineMatchLauncher.BindMatchScene` (бывший `BindMatchChat`) при каждой загрузке сцены Game привязывает чат и
  `TurnFeedPresenter.Enqueue` через `OnlineTurnCoordinator.ShowFeedIn`. Координатор (заметка S14a) показывает пакет своего
  игрока: хост — из `OnFeedBatch` (держатель активной аренды), клиент — подписка `FeedBatch`; не во время своей аренды, не
  после итога, не пакет с `CanonSeq` меньше канона этой машины (`CanonSeqHere`, общий с продюсером).
- Очередь — чистый `FeedQueue` (третий новый файл): порядок по `AtMs`; смещение часов — наименьшее (прибытие − `AtMs`);
  отставание = насколько следующее событие позже своего срока; `Clear` забывает смещение (следующий ход — другие часы).
  Между событиями пауз нет: события играются одно за другим.
- Призрак: живой маркер (`ArmyRegistry.AllArmies` → `Controller.Visual`, только чтение) → `CreateFrozenSnapshot(ghostRoot)`,
  живой скрыт с запоминанием прежней видимости (повторно скрывается перед каждым событием, если карта его показала); иначе
  `MatchPresentationCodec.RestoreAppearance(bytes)` (рядом с `RestoreVisual`; ошибка разбора — без призрака). Шаг — на соседний
  гекс за `stepSeconds`, дальше — перенос (`HexGridMath.Distance` от `map.WorldToHex` позиции призрака); высота призрака
  сохраняется. `ArmyAppeared` при существующем призраке — шаг к гексу.
- `Destroyed`: `ArmyDestructionEffect.Capture(ghost)` + `Play` — эффект строится по призраку (мировые объекты не нужны).
- Удар: невидимый конец — точка края экрана на луче из центра экрана через видимый конец (на плоскости земли); стрелка
  держится два шага.
- Ошибка в картинке одного события пишется в лог, очередь идёт дальше (`Play` сам прогоняет вложенные шаги).
- `Notice` не показывается (в шагах его нет).

### Перепроверка (снизу вверх и по горизонтали, 2026-12-04)
- Очистка (ответ владельца): финальная карта на месте (`ApplyFinal`) не поднимала `CanonApplied` (номера канона нет) —
  призраки последнего хода оставались на ней. Презентер — `IMatchSceneReset` в `MatchSnapshotApplier.ResetOrder` (перед
  `HexSelectionController`; `InPlaceApplyScene.Feed`): картина уходит вместе со старым миром при любом применении на месте
  (канон, откат хоста, финальная карта); перезагрузка даёт новую сцену; `OnDisable` — тоже `ClearAll`. Подписка на
  `CanonApplied` убрана, событие удалено из `MatchSnapshotService` (других слушателей не было) вместе с тестом
  `ListenerErrorKeepsTheRestore`. Шаг 9 и строка контракта «`ClearAll` по `CanonApplied`» читать как «по сбросу сцены».
- Маркер-воспоминание армии зрителя (`HexSelectionController.RememberedArmyMarker`, только чтение) прячется за призраком вместе с
  живым: стоял рядом с призраком.
- Маркер боя — с поворотом префаба; стрелка пути — общее правило хвоста `MoveArrowMarker.RoutePoints`.
- Общие помощники вместо копий (refactor-коммит): `MapGround.TryHit` (луч/точка экрана на плоскость карты y = 0; копии были в
  `RtsCameraController`, `HexSelectionController.RaycastHex`, `CitadelSetupController`), `MoveArrowMarker.Create`
  (`HexSelectionController.ShowPathArrow`), `MoveArrowMarker.RoutePoints`, `HexShaderHighlight.CreateSelectionMarker`
  (`CitadelSetupController`).
- Известное ограничение: если призраком уходит армия, чей маркер представлял стопку своих армий на гексе
  (`RestackArmiesOn`), остальные армии стопки до канона не показываются.

## 4. Шаги
1. **Очередь событий:** `Enqueue` раскладывает события по времени `AtMs`; корутина проигрывает их по очереди.
   Отставание > 3 с → играть со скоростью ×3 (`stepSeconds / 3`).
2. **`ArmyAppeared(armyId, appearance, hex)`:** призрак:
   - если у зрителя есть живой визуал этой армии (`ArmyRegistry` → `army.Controller.Visual`) — `visual.CreateFrozenSnapshot(ghostRoot)`
     и спрятать живой визуал (`SetVisible(false)`), запомнив, что прятали;
   - иначе `appearance != null` → `MatchPresentationCodec.RestoreVisual(MatchSaveJson.Deserialize<MatchFrozenVisualData>(UTF8(appearance)))`,
     родитель `ghostRoot`;
   - позиция — `map.HexToWorld(hex)`; регистрация в `FeedGhostRegistry`.
3. **`ArmyPath(armyId, hexes[])`:** призрак (если нет — как п. 2 из живого визуала; если нет и живого — пропустить) идёт по
   гексам: для каждого — `Vector3.Lerp` за `stepSeconds`; разрыв (следующий гекс не сосед) — мгновенный перенос;
   стрелка `MoveArrowMarker` по пути, скрыть по завершении.
4. **`ArmyGone(armyId, reason, hex)`:** `LeftView` — дойти до `hex`, затем скрыть призрак; `Destroyed/Merged` — скрыть сразу
   (эффект уничтожения — только если существующий эффект `ArmyDestructionEffect` вызывается без мировых объектов; иначе без эффекта).
5. **`BattleAt(hex, attacker, defender, winner)`:** `winner == null` — показать `battleMarkerPrefab` на гексе; итог — убрать маркер.
6. **`Strike(from?, to?)`:** стрелка от `from` (или от края экрана в направлении `to`, если `from` скрыт) к `to` (или к краю);
   без эффектов попадания по мировым объектам.
7. **`BuildingChanged(hex)`:** короткая подсветка гекса существующим `HexShaderHighlight` (`ApplyStyle` + 1 с), без смены
   визуала постройки.
8. **`TurnActivity(player, phrase)`:** `popupPanel.ShowForOther(player, phrase)`.
9. **`ClearAll`** (по `MatchSnapshotService.CanonApplied`): уничтожить все призраки и маркеры, вернуть видимость спрятанных
   живых визуалов (если они ещё существуют), очистить очередь.
10. Камера сама не двигается.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `FeedGhostRegistryTests.AddRemove` | Add/Remove/Ids |
| `FeedQueueTests.CatchUpSpeed` (логика очереди вынесена в чистый класс `FeedQueue`) | отставание 4 с → множитель 3; < 3 с → 1 |
UI-тестов нет (правило владельца); визуальная проверка — ручная.

## 6. Ожидаемый результат
Наблюдатель видит движения и бои соперника в своём тумане в реальном времени; после канона — всё на своих местах.

## 7. Критерии приёмки
- [x] `TurnFeedPresenter` не вызывает методы, меняющие мир (поиск `ArmyRegistry.`, `VisionSystem.`, `HumanVisualMemory.` в файле — только чтение).
- [x] Тесты §5 зелёные.

## 8. Ручная проверка (владелец)
Dev, A и B: A ведёт армию через зону, видимую B → у B токен идёт в реальном времени, уходит в туман на конечной точке шага.
Бой A с нейтралом в зоне B → маркер. Ход AI — строка активности и движения в тумане B. Скрытая армия A не видна B. Удар из
тумана по видимой цели — стрелка «из тумана». После канона — без дублей.

## 9. Стоп-условия
`RestoreVisual` требует данных, которых нет в пакете → стоп.

## 10. Не делать
Менять мир зрителя; двигать камеру; новый формат внешнего вида.

## 11. Чек-лист прогресса
- [x] 1–10 - [x] тесты - [x] PROGRESS.md
