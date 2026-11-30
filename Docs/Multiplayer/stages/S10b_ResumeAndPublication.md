# S10b — Возобновление из снимка, право действовать, публикация канона

| Поле | Значение |
|---|---|
| Цель | снимок применяется (перезагрузкой сцены) и открывается в нужном режиме: свой ход / наблюдатель; хост публикует канон в начале своего хода; клиент получает первый канон |
| Зависит от | S10a |
| Масштаб | изменение архитектуры (возобновление хода) |
| Объём | ~2 новых файла, ~6 изменённых, ~500 строк + тесты |
| Офлайн-поведение | не меняется (все новые параметры по умолчанию = прежнее поведение) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Turns/GameTurnController.Persistence.cs` | `ResumeGame` (59–99): `VisionSystem.CurrentViewer = human;` (~84), `TurnStateChanged?.Invoke();` (~95), `ResumeSeatAfterLoad` |
| `Turns/GameTurnController.cs:760–805` | `BeginPlayerTurn` — ветка человека (`Phase = AwaitingConfirmation`, шторка или `popupPanel.ShowForHuman`) |
| `Turns/GameTurnController.Handoff.cs:46–55` | `SeatPlayer`: смена зрителя = `CurrentViewer = p` + `TurnStateChanged` (туман, маркеры, события, ресурсы перерисовываются по нему) |
| `Setup/MatchRestoreCoordinator.cs` | `RestorePending`: `ResumeGame` **до** `CompleteRestore`/`MarkRunning` |
| `Core/GameSession.Restore.cs` | `TryPrepareRestore`, `PendingRestore`, `CompleteRestore` |
| `Setup/CitadelSetupController.Restore.cs` | путь сцены при `PendingRestore` (без интро и расстановки) |
| `Editor/Tests/Core/HotseatTurnFlowTests.cs:78` | образец теста `ResumeGame` без сцены |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Turns/ITurnAuthority.cs` | точка расширения хода (наполняется в S11a/S11b) |
| `Assets/Scripts/Multiplayer/OnlineTurnCoordinator.cs` | реализация `ITurnAuthority` (в этом этапе — только публикация и приём канона) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.Persistence.cs` | `ResumeGame(state, phase, mayAct)` |
| `Turns/GameTurnController.cs` | вынести `PresentHumanTurnStart`; вызов `TurnAuthority?.OnHumanTurnStarting` в `BeginPlayerTurn`; свойство `TurnAuthority` |
| `Core/GameSession.Restore.cs` | `TryPrepareRestore(..., phase, mayAct)`, `PendingResumePhase/MayAct` |
| `Setup/MatchRestoreCoordinator.cs` | передать фазу/право в `ResumeGame`; вызвать `TurnAuthority?.OnRestoreCompleted` после `MarkRunning` |
| `Multiplayer/MatchSnapshotService.cs` | `ReserveCanonSeq`, `CommitCanon`, `PublishCanon`, `ApplyByReload`, `RestoreHostCanon`, `CanonApplied` |
### Запрещено трогать
Аренда хода и End Turn клиента (S11a), формат сейва, хотсит-ветки (`ResumeSeatAfterLoad` — только офлайн, без изменений).

## 3. Контракты (C#)
```csharp
namespace Game.Turns
{
    public interface ITurnAuthority
    {
        // Вызывается ТОЛЬКО из BeginPlayerTurn (свежее начало хода человека), после Phase = AwaitingConfirmation
        // и ДО PresentHumanTurnStart (попап создаёт MatchDecision и запретил бы снимок).
        void OnHumanTurnStarting(Game.Players.PlayerSetupData player);
        // Вызывается MatchRestoreCoordinator ПОСЛЕ GameSession.CompleteRestore и MarkRunning — единственная точка
        // для отложенных действий после полного восстановления (S11a, S12, S19).
        void OnRestoreCompleted(SnapshotPhase phase);
    }
}
```
`GameTurnController`:
```csharp
public ITurnAuthority TurnAuthority { get; set; }      // null офлайн; задаёт мост при старте онлайн-сцены
public void ResumeGame(GameTurnState state, SnapshotPhase phase = SnapshotPhase.Settled, bool mayAct = true);
private void PresentHumanTurnStart(PlayerSetupData player);   // вынесено из BeginPlayerTurn, поведение то же
```
`GameSession`:
```csharp
public static bool TryPrepareRestore(IMatchRestoreSource source, GameConfig config, out string error,
    SnapshotPhase phase = SnapshotPhase.Settled, bool mayAct = true);
internal static SnapshotPhase PendingResumePhase { get; }
internal static bool PendingResumeMayAct { get; }
```
`MatchSnapshotService` (добавить):
```csharp
// Нумерация и канон на хосте — две операции:
public static long ReserveCanonSeq();                                         // только хост: ++lastSeq; LastPublished НЕ меняется
public static void CommitCanon(MatchSnapshotEnvelope e);                       // только хост: LastPublished = e (e.CanonSeq уже зарезервирован)
// Снимок текущего мира самого хоста (он уже канон): Reserve + Commit сразу.
public static MatchSnapshotEnvelope PublishCanon(MatchSnapshotEnvelope e);   // e.CanonSeq = ReserveCanonSeq(); CommitCanon(e); return e
public static MatchSnapshotEnvelope LastPublished { get; }                    // только принятый и восстановленный канон: переподключение, сейв
public static void ApplyByReload(MatchSnapshotEnvelope e, bool mayAct,
    Game.Saves.MatchSaveValidation validation = Game.Saves.MatchSaveValidation.Settled,   // всегда заново декодирует e.SaveBytes с этим режимом
    bool hostRollback = false);                                                          // true передаёт только RestoreHostCanon
// Только хост: ЯВНЫЙ откат собственного мира к уже опубликованному канону (повторная выдача аренды, ошибка применения
// сдачи, таймаут хода S18a, замена арендатора на AI S18b). Не проходит фильтр дубликатов входящих снимков: хост мог уже
// применить этот же конверт (тот же CanonSeq), и откат всё равно обязан выполниться и закончиться OnRestoreCompleted.
// = ApplyByReload(e, mayAct: false, Settled, hostRollback: true); S12 переключает на ApplyInPlace с тем же флагом.
public static void RestoreHostCanon(MatchSnapshotEnvelope e);
public static event System.Action<long> CanonApplied;                         // после OnRestoreCompleted, аргумент — seq
```

## 4. Шаги
1. **`PresentHumanTurnStart`.** В `BeginPlayerTurn` вынести блок человека в метод (поведение то же):
   ```csharp
   if (player.IsHuman)
   {
       Phase = StrategicTurnPhase.AwaitingConfirmation;
       TurnAuthority?.OnHumanTurnStarting(player);     // НОВОЕ: до попапа (S10a тест PopupDecisionBlocks)
       PresentHumanTurnStart(player);
   }
   ...
   private void PresentHumanTurnStart(PlayerSetupData player)
   {
       Phase = StrategicTurnPhase.AwaitingConfirmation;
       cardHand?.HideAiHandDebug(); resourceBar?.HideRootDebug();
       long generation = matchGeneration;
       Action confirm = () => { if (GameSession.IsCurrent(generation) && CurrentPlayer == player) OnTurnConfirmed(); };
       bool handoff = IsHotseat;
       if (handoff) ShowHandoffCurtain(player, TurnHandoffText(player), confirm);
       else if (popupPanel != null) popupPanel.ShowForHuman(player, confirm);
   }
   ```
   (Ветка `RemoteHuman` — S11a; исключение для `RemoteHuman` выше по методу пока остаётся.)
2. **`ResumeGame(state, phase, mayAct)`.** Добавить параметры; в конце метода заменить блок от
   `VisionSystem.CurrentViewer = human;` до `ResumeSeatAfterLoad(human);` по правилу:
   ```csharp
   bool online = Game.Players.LocalSeat.IsOnline;          // см. ниже
   if (!online)
   {
       VisionSystem.CurrentViewer = human;  // как было
       ... (как было, включая ResumeSeatAfterLoad)
       return;
   }
   VisionSystem.CurrentViewer = Game.Players.LocalSeat.Current;   // локальный игрок; НИКОГДА null и не текущий
   if (mayAct && Game.Players.LocalSeat.Is(human) && phase == SnapshotPhase.Settled)
   { TurnConfirmed = true; Phase = StrategicTurnPhase.Ready; }
   else if (mayAct && Game.Players.LocalSeat.Is(human) && phase == SnapshotPhase.AwaitingConfirmation)
   { TurnConfirmed = false; PresentHumanTurnStart(human); }
   else
   {
       if (mayAct) Debug.LogError("Resume: may act but the current player is not local");
       TurnConfirmed = false; Phase = StrategicTurnPhase.ExternalTurn; popupPanel?.ShowForOther(human);
   }
   InitializeMatchPresentation(); cardHand?.HideAiHandDebug(); resourceBar?.HideRootDebug();
   RecomputeBlockedState(); TurnStateChanged?.Invoke();     // перерисовка для нового зрителя (как SeatPlayer)
   ```
   «Онлайн» определяется без ссылки на мост: `LocalSeat.IsOnline` = в `GameSession.Players` есть `RemoteHuman`
   (добавить в `LocalSeat` свойство `public static bool IsOnline => GameSession.Players?.Exists(p => p?.Control == PlayerControl.RemoteHuman) == true;`).
   Право `mayAct` выдаёт только мост; совпадение `PlayerId` права **не** даёт.
3. **`TryPrepareRestore(..., phase, mayAct)`** сохраняет `PendingResumePhase/MayAct` рядом с `PendingRestore` и
   сбрасывает их вместе с ним. `MatchRestoreCoordinator.RestorePending`:
   ```csharp
   turns.ResumeGame(source.Turn, GameSession.PendingResumePhase, GameSession.PendingResumeMayAct);
   GameSession.CompleteRestore(source);
   GameSession.MarkRunning();
   turns.TurnAuthority?.OnRestoreCompleted(phase);   // НОВОЕ: единственная точка после полного восстановления
   ```
   (фазу запомнить в локальной переменной до `CompleteRestore`, который сбрасывает pending-поля).
4. **`ApplyByReload(e, mayAct, validation, hostRollback)`:**
   ```text
   result = TryAccept(e, validation, out source, out err, hostRollback)
   IgnoredDuplicate → return                          // при hostRollback сюда не попасть: фильтр пропущен
   Rejected:
     hostRollback → Debug.LogError("[MP] host rollback rejected: " + err); throw InvalidOperationException(err)
                    // байты своего же канона уже проходили проверку — это ошибка кода; CanonRequest хост не шлёт
     иначе        → лог + CanonRequest(LastAppliedCanonSeq) + return
   NetMatchContext.EndsWithSession = false            // ClearMatch при смене сцены не завершает онлайн-контекст
   GameSession.TryPrepareRestore(source, config, out err, e.Phase, mayAct)
   pendingSeq = e.CanonSeq
   SceneLoadCurtain.LoadScene(SceneNames.Game, null)
   (после загрузки: OnRestoreCompleted → LastAppliedCanonSeq = Math.Max(LastAppliedCanonSeq, pendingSeq);
    EndsWithSession = true; CanonApplied(seq))        // Max: откат к старому канону номер не уменьшает
   ```
   **`RestoreHostCanon(e)`** — одна строка: `ApplyByReload(e, mayAct: false, MatchSaveValidation.Settled, hostRollback: true)`.
   Это **единственный** вызов с `hostRollback: true`; все откаты мира хоста к своему канону (S11a, S18a, S18b) идут только
   через него, входящие `CanonUpdate`/`LeaseGranted` — только через `ApplyByReload` без флага. `LastPublished` откат не меняет.
   Источник одноразовый (`MatchRestoreCoordinator` «consumes the source once») — повторная попытка всегда заново
   декодирует `e.SaveBytes` **с тем же режимом `validation`**.
   `PublishCanon` используется только для снимков текущего мира хоста (начало хода его человека и т.п.). Снимок, который хост
   ещё только применяет (сдача хода клиента, S11a), получает номер через `ReserveCanonSeq`, а каноном (`CommitCanon`)
   становится лишь после успешного `OnRestoreCompleted`.
5. **`OnlineTurnCoordinator : ITurnAuthority`** (в этом этапе):
   - `OnHumanTurnStarting(player)`: хост и `player.Control == LocalHuman` → `e = Capture(AwaitingConfirmation, null)` →
     `PublishCanon(e)` → `Host.Broadcast(CanonUpdate{e})`. (Удалённый человек — S11a.)
   - `OnRestoreCompleted(phase)`: завершить шаг 4 (seq, флаги, событие).
   - подписка клиента на `CanonUpdate` → `ApplyByReload(e, mayAct: false)`.
   - регистрируется при старте онлайн-сцены: `GameTurnController.TurnAuthority = new OnlineTurnCoordinator()`
     (место — `OnlineMatchLauncher` после загрузки сцены; найти через `FindFirstObjectByType<GameTurnController>()`).
6. **Первый канон клиента:** после расстановки клиент в «Waiting for the host…» (S09) принимает первый `CanonUpdate`
   тем же путём (шаг 4).
7. **Проверить** путь `PendingRestore` в `CitadelSetupController.Restore.cs`: без интро и расстановки (как загрузка сейва).

## 5. Тесты (`Assets/Editor/Tests/Core/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `ResumeOnlineTests.SpectatorWhenNoRight` (образец `HotseatTurnFlowTests.Controller`) | a Local, b Remote; state current = b; `ResumeGame(state, Settled, mayAct:false)` → `Phase == ExternalTurn`, `TurnConfirmed == false`, `CurrentViewer == a` |
| `…LocalWithoutRightIsSpectator` | current = a (локальный), `mayAct:false` → наблюдатель (совпадение id права не даёт) |
| `…LocalSettledWithRightPlays` | current = a, `Settled`, `mayAct:true` → `Phase == Ready`, `TurnConfirmed == true` |
| `…AwaitingWithRightShowsStart` | current = a, `AwaitingConfirmation`, `mayAct:true` → `Phase == AwaitingConfirmation`, `TurnConfirmed == false` |
| `…ViewerNeverNull` | все варианты → `CurrentViewer != null` |
| `…OfflineUnchanged` | офлайн (нет Remote) → как `HotseatTurnFlowTests.HotseatResumeSeats…` |
| `RestoreOrderTests.OnRestoreCompletedAfterMarkRunning` | фиктивный `ITurnAuthority` записывает `GameSession.Stage` в момент вызова → `Running`; `PendingRestore == null` |
| существующие `HotseatTurnFlowTests`, `MatchRestore*` | зелёные |

Образец:
```csharp
[Test] public void LocalWithoutRightIsSpectator()
{
    var a = Human("a"); var b = Human("b");
    a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman;
    GameSession.Players = new List<PlayerSetupData> { a, b };
    var turns = Controller();
    var state = new GameTurnState { Round = 2, PlayerOrder = new[] { "b", "a" }, CurrentPlayerIndex = 1,
        Completed = new[] { new PlayerTurnCount { PlayerId = "a", CompletedTurns = 1 }, new PlayerTurnCount { PlayerId = "b", CompletedTurns = 2 } },
        GreetingsShown = new[] { "a", "b" }, PendingMessages = System.Array.Empty<PlayerTurnMessages>() };
    turns.ResumeGame(state, SnapshotPhase.Settled, mayAct: false);
    Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn));
    Assert.That(turns.TurnConfirmed, Is.False);
    Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a));
}
```

## 6. Ожидаемый результат
Онлайн: хост ходит первым → у клиента сцена перезагружается, карта в **его** тумане, «Current turn: <хост>»,
управление заблокировано. Офлайн и хотсит — как раньше.

## 7. Критерии приёмки
- [ ] Захват снимка нигде не вызывается из `ResumeGame`/`PresentHumanTurnStart` (поиск `Capture(` в `Turns/`).
- [ ] `OnRestoreCompleted` вызывается только из `MatchRestoreCoordinator`.
- [ ] `hostRollback: true` передаётся только из `RestoreHostCanon` (поиск `hostRollback: true`).
- [ ] Тесты §5 зелёные; офлайн-тесты зелёные.

## 8. Ручная проверка (владелец)
Dev, хост + клиент: ход хоста → у клиента перезагрузка, свой туман, ввод заблокирован; проверка на трёх машинах
(A хост, B, C): один снимок — три разные картины тумана. Офлайн: сохранение/загрузка, хотсит — как раньше.

## 9. Стоп-условия
`TurnStateChanged` не перерисовывает визуалы для нового зрителя (остались визуалы прежнего) → стоп с описанием.

## 10. Не делать
Захват снимка внутри `ResumeGame`; `CurrentViewer = null`; давать право действовать по совпадению id.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] тесты - [ ] PROGRESS.md
