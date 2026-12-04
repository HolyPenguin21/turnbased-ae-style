# S12 — Применение снимка без перезагрузки сцены

| Поле | Значение |
|---|---|
| Цель | канон применяется в открытой сцене за доли секунды: без загрузочного экрана, с сохранением камеры, чата, HUD; перезагрузка — запасной путь |
| Зависит от | S11a (S11b, S11c желательны) |
| Масштаб | изменение архитектуры восстановления |
| Объём | ~2 новых файла, ~10 изменённых, ~600 строк |
| Офлайн-поведение | не меняется (загрузка сейва идёт тем же `RestoreInto`) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Setup/MatchRestoreCoordinator.cs` | `RestorePending` (после S10b вызывает `OnRestoreCompleted`) |
| `Setup/MatchStateInventory.cs` | `ResetForNewMatch`, `CancelWorldOperations` |
| `Turns/GameTurnController.cs:328–341` | `PrepareForExit` — образец остановки сцены (`StopAllCoroutines`, `CancelWorldOperations`, `CancelForExit` компонентов, скрытие попапов) |
| `Map/HexSelectionController.cs:200` (`CancelForExit`), `UI/BattleScreen/BattleScreenUI.cs:1178`, `UI/Cards/CardHandUI.cs:473`, `Aviation/AviationCombatPresenter.cs:42` (`CancelPendingOperations`) | отмена операций |
| `Map/HexSelectionController.Visuals.cs:42–57` | словари призраков: `_rememberedBuildingVisuals`, `_rememberedBuildingSources`, `_rememberedArmyVisuals`, `_rememberedArmyVisualsByHex` |
| `Map/MapEventDisplay.cs:25` (`_markersByHex`), `Map/MapResourceDisplay.cs:30` (`_iconsByHex`, `ClearHex`:125; `DestroyIcon` убран рефактором S12 — `UnityObjectLifetime.Destroy`) | маркеры |
| `Map/ArmyData.cs` (`Controller`), `Map/BuildingData.cs:39` (`Visual`) | визуалы живых объектов |
| `Map/SandstormMapLayer.cs`, `Map/MoveArrowMarker.cs`, `Map/FogOfWarController.cs` | слои карты |
| `Core/GameSession.Lifecycle.cs` (`Generation`, `IsCurrent`) | гашение корутин по поколению |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Setup/IMatchSceneReset.cs` | интерфейс сброса компонента |
| `Assets/Scripts/Multiplayer/MatchSnapshotApplier.cs` | применение на месте |
| `Assets/Editor/Tools/VerifyInPlaceApply.cs` | меню `Tools/Multiplayer/Verify In-Place Apply` (только `UNITY_EDITOR`) |
### Изменить
| Файл | Что (реализовать `IMatchSceneReset.ResetForSnapshot`) |
|---|---|
| `Turns/GameTurnController.cs` | `StopAllCoroutines`, сброс полей хода как в `PrepareForExit`, **без** `exiting = true` и `GameSession.BeginExit` |
| `Map/HexSelectionController.cs` (+ `.Visuals.cs`) | `CancelForExit`; уничтожить `ArmyData.Controller.gameObject` всех армий реестра; уничтожить и очистить 4 словаря призраков; снять выделение |
| `Map/MapEventDisplay.cs` | уничтожить и очистить `_markersByHex` |
| `Map/MapResourceDisplay.cs` | `ClearHex` для всех ключей `_iconsByHex` |
| `Map/SandstormMapLayer.cs` | убрать созданные спрайты слоя (восстановление пересоздаст) |
| `Map/MoveArrowMarker.cs` (владелец стрелок) | скрыть/уничтожить стрелки |
| `UI/Cards/CardHandUI.cs` | `CancelForExit` + очистить отображаемые карты |
| `UI/BattleScreen/BattleScreenUI.cs` | `CancelForExit` |
| `Aviation/AviationCombatPresenter.cs` | `CancelForExit` |
| `Setup/MatchRestoreCoordinator.cs` | вынести `RestoreInto` |
| `Multiplayer/MatchSnapshotService.cs` | по умолчанию `ApplyInPlace` |
| `Map/PlayerRootRegistry.cs` | (ответ владельца 2026-12-03, стоп-условие §9) `internal` выдача зарегистрированных корней: `RestoreWorld` создаёт объект `PlayerRoot` на каждого игрока и нейтрала, при перезагрузке их уничтожает выгрузка сцены; на месте `MatchSnapshotApplier` забирает корни до сброса и уничтожает их после `ResetForNewMatch` (`AiMatchStats.EndMatch` ещё читает их). `Clear` не меняется |
Визуалы построек (`BuildingData.Visual`) уничтожает `HexSelectionController` при сбросе — до `MatchStateInventory.ResetForNewMatch`
(пока реестр построек ещё заполнен).
Сверка с кодом (2026-12-03): у `AviationCombatPresenter` нет `CancelForExit` — отмена называется `CancelPendingOperations` (строка 39 до S12, теперь 42);
стрелка хода одна, её владелец — `HexSelectionController` (`_pathArrow`, `HidePathPreview`): `MoveArrowMarker.cs` не меняется, стрелку
скрывает сброс `HexSelectionController`. `GameSession.Generation++` делает только `InitializeWorld`, и он сбрасывает мир на той же сцене
лишь в стадии `Prepared` — поэтому на месте `ResetForNewMatch` идёт через `GameSession.InitializeWorld` **после**
`TryPrepareRestore` (тот же порядок, что при перезагрузке: подготовка → `Awake` сцены → `InitializeWorld` → `ConfigureWorld` → восстановление).
Сверка с кодом при выполнении (2026-12-03):
- порядок в `ApplyInPlace`: сначала `CanApplyInPlace` (занятая сцена сразу уходит в `ApplyByReload`, который сам проверяет конверт —
  без двойного декодирования), затем `TryAccept` с режимом и флагом вызывающего; другая карта (`LayoutHash`) — тоже перезагрузка;
- кроме файлов таблицы: `OnlineTurnCoordinator.cs` (выбор пути — шаг 5; `TryEnd` ждёт применения на месте, как загрузки сцены),
  `Saves/MatchSaveApplication.cs` (`SceneMap`/`SceneSelection` стали `internal` — поиск сцены без дубля, MP-D10);
- `mp.debug.failNextRestore` на месте бросает внутри `RestoreInto` → откат на перезагрузку, которая восстанавливает (это проверка
  §7 п.2); с `mp.debug.reloadApply` = `1` ключ ведёт себя как в S10b (`OnRestoreFailed`);
- номера строк §1 обновлены под код после S12 (сдвиги: `PrepareForExit` 317–336 → 328–341, `HexSelectionController.CancelForExit` 189 → 200, `AviationCombatPresenter` 40 → 42);
- проверочная команда шага 6 запускается в свой ход: снимок снимается с перспективой действующего игрока.
### Запрещено трогать
`FogOfWarController` (туман создаётся один раз и перечитывает видимость по `TurnStateChanged`), камеру, чат, сессию,
`NetMatchContext`, формат сейва.

## 3. Контракты (C#)
```csharp
namespace Game.Setup
{
    public interface IMatchSceneReset
    {
        // Убрать всё, что компонент создал в рантайме для текущего мира, и остановить свои корутины.
        // Не трогать сериализованные ссылки и объекты, созданные в редакторе.
        void ResetForSnapshot();
    }
    public static class MatchRestoreCoordinator
    {
        public static void RestorePending(GameConfig config, HexMap map, GameTurnController turns, HexSelectionController selection); // = RestoreInto(PendingRestore…)
        internal static void RestoreInto(IMatchRestoreSource source, GameConfig config, HexMap map,
            GameTurnController turns, HexSelectionController selection, Game.Turns.SnapshotPhase phase, bool mayAct);
    }
}
namespace Game.Multiplayer
{
    public static class MatchSnapshotApplier
    {
        public static bool CanApplyInPlace(out string why);   // false: идёт бой/анимация движения/модальное окно решения
        public static void ApplyInPlace(MatchSnapshotEnvelope e, bool mayAct,
            Game.Saves.MatchSaveValidation validation = Game.Saves.MatchSaveValidation.Settled,
            bool hostRollback = false);                         // true — только из RestoreHostCanon (S10b)
    }
}
```

## 4. Шаги
1. **Замер (до кода):** в `MatchSnapshotService.ApplyByReload` — `Stopwatch` от приёма до `OnRestoreCompleted`, лог
   `[MP] apply-by-reload <ms>` (только `Debug.isDebugBuild`). Записать в PROGRESS.md (малая/огромная карта, 2 и 4 игрока).
2. **Рефактор (отдельный коммит):** тело `RestorePending` → `RestoreInto(source, …, phase, mayAct)`; `RestorePending` вызывает
   его с `GameSession.PendingRestore` и pending-фазой/правом. Поведение то же.
3. **`IMatchSceneReset`** в компонентах из таблицы §2. Порядок вызова — фиксированный список в `MatchSnapshotApplier`:
   ```text
   GameTurnController → AviationCombatPresenter → BattleScreenUI → CardHandUI → HexSelectionController
   → MapEventDisplay → MapResourceDisplay → SandstormMapLayer → MoveArrowMarker(владелец)
   ```
   (S14b: перед `HexSelectionController` добавлен `TurnFeedPresenter`.)
   Образец для `HexSelectionController`:
   ```csharp
   public void ResetForSnapshot()
   {
       CancelForExit();
       foreach (var army in ArmyRegistry.AllArmies().ToArray())
           if (army.Controller != null) Destroy(army.Controller.gameObject);
       foreach (var building in BuildingRegistry.AllBuildings().ToArray())
           if (building.Visual != null) Destroy(building.Visual.gameObject);
       foreach (var perViewer in _rememberedArmyVisuals.Values)
           foreach (var r in perViewer.Values) if (r?.Visual != null) Destroy(r.Visual.gameObject);
       foreach (var perViewer in _rememberedBuildingVisuals.Values)
           foreach (var v in perViewer.Values) if (v != null) Destroy(v.gameObject);
       _rememberedArmyVisuals.Clear(); _rememberedArmyVisualsByHex.Clear();
       _rememberedBuildingVisuals.Clear(); _rememberedBuildingSources.Clear();
       ClearSelection();   // существующий метод снятия выделения гекса (найти; если нет — сбросить поля выделения)
   }
   ```
4. **`ApplyInPlace(e, mayAct, validation, hostRollback)`:**
   ```text
   result = TryAccept(e, validation, out source, out err, hostRollback)   // вся проверка ДО очистки сцены, с режимом вызывающего
   IgnoredDuplicate → return                                    // при hostRollback не возникает
   Rejected → OnRejected(e, err, hostRollback); return      // общая ветка S10b: hostRollback → LogError + OnRestoreFailed
              (не throw); иначе RequestCanon один раз на номер
   if (!CanApplyInPlace(out why)) → ApplyByReload(e, mayAct, validation, hostRollback); return
   SceneLoadCurtain: затемнение 0.15 с без картинки (существующий API кривой затемнения; без нового UI)
   try:
       foreach reset in список шага 3: reset.ResetForSnapshot()
       MatchStateInventory.CancelWorldOperations()
       MatchStateInventory.ResetForNewMatch()                   // тот же сброс, что при новом матче
       GameSession.TryPrepareRestore(source, config, out err, e.Phase, mayAct) — ошибка → throw
       MatchRestoreCoordinator.RestoreInto(GameSession.PendingRestore, …)   // внутри CompleteRestore, MarkRunning, OnRestoreCompleted
   catch ex:
       лог; ApplyByReload(e, mayAct, validation, hostRollback)   // ЗАНОВО декодирует e.SaveBytes с тем же режимом и флагом (источник одноразовый)
   finally: снять затемнение
   ```
   Поколение матча: `ResetForNewMatch` идёт через путь, который увеличивает `GameSession.Generation` (проверить; если нет —
   вызвать тот же метод, что `InitializeWorld` использует для `Generation++`), чтобы старые корутины с проверкой `IsCurrent` погасли.
5. **`MatchSnapshotService`** по умолчанию вызывает `ApplyInPlace` (координатор применяет снимки через `SceneMatchSnapshots.Apply`/`RestoreHostCanon` в `OnlineTurnCoordinator.cs`, S11a — переключать там же, через этот выбор); `PlayerPrefs "mp.debug.reloadApply" == 1` → всегда перезагрузка.
   `RestoreHostCanon(e)` (S10b) переключить на тот же выбор: `ApplyInPlace(e, mayAct: false, Settled, hostRollback: true)`
   (при `reloadApply` — `ApplyByReload(…, hostRollback: true)`). Флаг `hostRollback` проходит весь путь, включая откат на
   перезагрузку; входящие снимки вызывают оба метода без флага.
6. **Проверочная команда** `Tools/Multiplayer/Verify In-Place Apply` (в запущенном матче):
   `Capture()` → `ApplyInPlace` → `Capture()`; сравнить **payload** сейва (поле `payload` конверта сейва, без `savedUtc`,
   `summary`); 50 повторов → число `FindObjectsByType<Transform>(FindObjectsSortMode.None)` и подписчиков событий
   `VisionSystem.VisibilityChanged`, `ArmyRegistry.ArmyRelocated`, `BuildingRegistry.BuildingDestroyed` (через рефлексию
   `GetInvocationList().Length`) не растут. Вывод — в лог; приложить к отчёту.

**Финальная карта (S11b).** На месте применять уже проверенный пакет `MatchFinished` с режимом `FinalReview`.
При отказе от применения на месте использовать ту же ветку перезагрузки, сохраняя режим и идентификатор пакета.
В обоих путях уведомлять об успешном применении после сборки мира и входа в `Finished`. `ResumeGame`, канон,
аренда и выдача хода в этой ветке не вызываются. Дубликат финального пакета не перезапускает сцену.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `FinalSubmissionApplyPathsTests` (приёмка S11b для обоих путей) | победный снимок (`TurnSubmitted.Final`) применяется на хосте (а) на месте, (б) через откат на перезагрузку (искусственное исключение после очистки) → оба раза восстановление проходит (режим `FinalTurnSubmission` дошёл до каждого `Decode`), `MatchFinished` разослан ровно один раз |
| `InPlaceApplyRulesTests.CannotApplyDuringBattle` | условия с идущим боем → `CanApplyInPlace == false` |
| `…FallbackRedecodes` (фиктивный применитель, исключение после очистки) | `ApplyByReload` получил конверт и декодировал заново (счётчик вызовов `Decode` = 2) |
| `…HostRollbackInPlaceAndFallback` | `LastApplied == e.seq`; `RestoreHostCanon(e)` (а) на месте, (б) с исключением после очистки → оба раза восстановление выполнено, `OnRestoreCompleted` вызван; тот же `e` через `ApplyInPlace` без флага → `IgnoredDuplicate` |
| существующие `MatchRestore*`, `MatchSave*` | зелёные (рефактор шага 2) |
Сценарная проверка — команда шага 6 (в Unity).

## 6. Ожидаемый результат
Смена хода онлайн без загрузочного экрана; лог `[MP] apply-in-place <ms>` заметно меньше, чем `apply-by-reload`.

## 7. Критерии приёмки
- [ ] Команда шага 6: payload до/после равны; объекты и подписчики не растут за 50 повторов.
- [x] Искусственное исключение (debug) → автоматический переход на перезагрузку, матч продолжается. (EditMode: `InPlaceApplyTests.FallbackRedecodes`, `HostRollbackInPlaceAndFallback`, `FinalSubmissionApplyPathsTests.FinalHandInFallsBackToTheReload`; в игре — `mp.debug.failNextRestore`, владелец)
- [ ] Замеры шага 1 и времени на месте — в PROGRESS.md.

## 8. Ручная проверка (владелец)
Онлайн 2 человека + AI, 5 раундов: смена хода без загрузочного экрана; камера на месте; чат не очищается; туман свой; армии,
постройки, события, ресурсы на месте; нет дублей и «призраков».

## 9. Стоп-условия
Найден компонент сцены, создающий объекты мира в рантайме и не перечисленный в §2 (видно по росту объектов в шаге 6) → стоп,
дописать в список только после подтверждения владельца.

## 10. Не делать
`FindObjectsOfType` в произвольном порядке вместо фиксированного списка; повторное использование потреблённого источника;
очистку тумана.

## 11. Чек-лист прогресса
- [x] 1 (код; замеры — владелец) - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 (команда; запуск — владелец) - [x] тесты - [x] PROGRESS.md
