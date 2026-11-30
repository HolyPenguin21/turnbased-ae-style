# S12 — Применение снимка без перезагрузки сцены

**Цель.** Канон применяется в уже открытой сцене за доли секунды: без загрузочного экрана, с
сохранением камеры, чата и открытого HUD. Перезагрузка сцены остаётся запасным путём при любой ошибке.
**Зависит от:** S11. **Масштаб:** изменение архитектуры восстановления. Этап из двух частей; часть B
начинается только после завершения части A (тот же агент или следующий).
**Читать:** `Setup/MatchRestoreCoordinator.cs`, `Setup/MatchStateInventory.cs` (`ResetForNewMatch`,
комментарий о состоянии экземпляров), `Core/GameSession.Lifecycle.cs` (`InitializeWorld`, `Generation`,
`IsCurrent`), `Saves/MatchFileRestoreSource.cs`, `Setup/CitadelSetupController.Restore.cs`,
`Map/HexSelectionController.Persistence.cs`, `Map/MapObjectVisual*.cs`, `Map/MapResourceDisplay.cs`,
`Map/MapEventDisplay.cs`, `Map/FogOfWarController.cs`, `Map/SandstormMapLayer.cs`.

## Часть A — замер и инвентаризация (код игры не меняется, кроме логов замера)
1. Замер: время «получен канон → карта показана» при перезагрузке (лог с `Stopwatch` в
   `MatchSnapshotService`, только `Debug.isDebugBuild`). Записать в PROGRESS.md (средняя / макс, малая и
   огромная карта, 2 и 4 игрока).
2. Документ `Docs/Multiplayer/InPlaceApply_Inventory.md` — таблица всего, что сейчас сбрасывает
   перезагрузка сцены, и как это будет сбрасываться на месте:
   | Что | Где создаётся | Как сбросить на месте |
   Обязательные разделы: (а) статические держатели — `MatchStateInventory.All` (уже есть `Reset`);
   (б) объекты сцены, созданные в рантайме (визуалы армий, зданий, событий, ресурсов, стрелки,
   подсветки, туман, песчаная буря, эффекты, всплывающие панели); (в) корутины (поиск
   `StartCoroutine` в `Turns/`, `Map/`, `Aviation/`, `UI/BattleScreen/`, `UI/Cards/`); (г) подписки на
   статические события (`+=` на static event в компонентах сцены) — что переподписывается в
   `ResumeGame`/`InitializeMatchPresentation`; (д) состояние экземпляров, перечисленное в комментарии
   `MatchStateInventory` (`HexMap._hexData`, позиция хода, `PlayerRoot`, `PlayerSetupData`);
   (е) UI-кэши (рука, ресурсы, выбранный гекс, открытые модальные окна).
   Для каждого пункта — найден поиском, не по памяти.

## Часть B — реализация
3. **Рефактор (отдельный коммит):** тело `MatchRestoreCoordinator.RestorePending` вынести в
   `RestoreInto(IMatchRestoreSource source, GameConfig config, HexMap map, GameTurnController turns,
   HexSelectionController selection, SnapshotPhase phase)`; `RestorePending` = `RestoreInto(GameSession.PendingRestore, …)`.
   Загрузка сейва и сетевой канон идут одним методом.
4. Интерфейс `Setup/IMatchSceneReset.cs`: `void ResetForSnapshot();` — реализуют **только** компоненты
   из таблицы части A, которые держат рантайм-объекты или корутины (уничтожить свои созданные объекты,
   остановить свои корутины, очистить кэши выбора). Порядок вызова — явный список в
   `MatchSnapshotApplier`, не `FindObjectsOfType` в произвольном порядке.
5. `Multiplayer/MatchSnapshotApplier.cs`:
   ```
   ApplyInPlace(envelope, phase, mayAct):
     source = Decode(envelope.saveBytes); source.Validate(config)  // ВСЯ проверка — ДО очистки сцены;
                                                                    // отказ → сцена не тронута, CanonRequest
     if (!CanApplyInPlace(out why)) → ApplyByReload(envelope…)      // идёт бой/анимация/модальное окно решения
     SceneLoadCurtain (короткое затемнение 0.15 с, без картинки загрузки)
     GameSession: Generation++ (существующие корутины с проверкой IsCurrent гаснут сами)
     IMatchSceneReset по списку
     MatchStateInventory.ResetForNewMatch()                 // тот же сброс, что при новом матче
     GameSession.TryPrepareRestore(source, config, out err, phase, mayAct)
     MatchRestoreCoordinator.RestoreInto(...)   // внутри — CompleteRestore, MarkRunning,
                                                 // ITurnAuthority.OnRestoreCompleted (S10 шаг 6)
     снять затемнение
     любая ошибка после очистки → лог + ApplyByReload(envelope…): источник восстановления одноразовый,
       запасной путь ЗАНОВО декодирует байты конверта (новый source), а не переиспользует частично
       потреблённый
   ```
   Камера, чат, сессия, `NetMatchContext` не трогаются.
6. `MatchSnapshotService` по умолчанию вызывает `ApplyInPlace`; `PlayerPrefs "mp.debug.reloadApply"=1`
   принудительно включает перезагрузку (для сравнения при отладке).

## Тесты
- Unity EditMode/PlayMode-эквивалент недоступен для сцены целиком → автоматическая проверка
  эквивалентности в редакторе: debug-команда (меню `Tools/Multiplayer/Verify In-Place Apply`, только
  `UNITY_EDITOR`) в запущенном матче: `Capture()` → `ApplyInPlace` → `Capture()`; сравнивается
  **нормализованное** игровое состояние — полезная нагрузка сейва (`payload`), без полей конверта сейва
  (`savedUtc` создаётся заново при каждом захвате, `summary`, `payloadSha256` зависит от них не должен —
  проверить); 50 повторов → число объектов сцены (`FindObjectsByType<Transform>`)
  и подписчиков ключевых static event не растёт. Результат команды — в лог; приложить к отчёту.
- Логические части (`CanApplyInPlace` по условиям) — EditMode-тест.

## Критерии приёмки
- [ ] InPlaceApply_Inventory.md — каждая строка проверена кодом. - [ ] Проверка эквивалентности: снимки
  равны, утечек нет. - [ ] Время применения на месте записано в PROGRESS.md. - [ ] При исключении —
  автоматический откат на перезагрузку (проверено искусственной ошибкой в debug).

## Ручная проверка (владелец)
Онлайн 2 человека + AI, 5 раундов: смена хода без загрузочного экрана, камера на месте, чат не
очищается, туман свой, армии/здания/события на месте, нет «призраков» и дублей объектов.
