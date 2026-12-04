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
| `Turns/GameTurnController.Persistence.cs` | `ResumeGame` (58–100): `VisionSystem.CurrentViewer = human;` (~87), `TurnStateChanged?.Invoke();` (~96), `ResumeSeatAfterLoad` |
| `Turns/GameTurnController.cs:755–823` | `BeginPlayerTurn` — ветка человека (`Phase = AwaitingConfirmation`, шторка или `popupPanel.ShowForHuman`) |
| `Turns/GameTurnController.Handoff.cs:46–55` | `SeatPlayer`: смена зрителя = `CurrentViewer = p` + `TurnStateChanged` (туман, маркеры, события, ресурсы перерисовываются по нему) |
| `Setup/MatchRestoreCoordinator.cs` | `RestorePending`: `ResumeGame` **до** `CompleteRestore`/`MarkRunning` |
| `Core/GameSession.Restore.cs` | `TryPrepareRestore`, `PendingRestore`, `CompleteRestore` |
| `Setup/CitadelSetupController.Restore.cs` | путь сцены при `PendingRestore` (без интро и расстановки); `TryRestorePreparedMatch` **сам ловит** исключение восстановления → `FailMatchRestore` → `MatchSceneAssembly.FailReconstruction` |
| `Setup/CitadelSetupController.cs:157–182` | ветка `PendingRestore` в `Start`: при неудаче — `SceneManager.LoadScene(SceneNames.MainMenu)` (и во внешнем `catch` тоже) |
| `Setup/MatchSceneAssembly.cs:23–32` | `FailReconstruction` → `MatchStateInventory.EndMatch` (очистка матча) + `GameSession.SetupError` |
| `Setup/MatchStateInventory.cs:274–279` | `ResetForNewMatch` вызывает `Reset` **каждой** записи таблицы — и при каждой загрузке сцены (`GameSession.InitializeWorld`) |
| `Turns/GameTurnController.cs:386` | `OnEnable` (и парный `OnDisable`, 419) — подписки контроллера сцены |
| `Editor/Tests/Core/HotseatTurnFlowTests.cs:154` | образец теста `ResumeGame` без сцены (`Controller()` — строка 47) |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Turns/ITurnAuthority.cs` | точка расширения хода (наполняется в S11a/S11b) + `TurnAuthoritySlot` |
| `Assets/Scripts/Multiplayer/OnlineTurnCoordinator.cs` | реализация `ITurnAuthority` (в этом этапе — публикация и приём канона, жизненный цикл, ошибка восстановления) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.Persistence.cs` | `ResumeGame(state, phase, mayAct)` |
| `Turns/GameTurnController.cs` | вынести `PresentHumanTurnStart`; вызов `TurnAuthority?.OnHumanTurnStarting` в `BeginPlayerTurn`; свойство `TurnAuthority`; привязка в `OnEnable`/`OnDisable` |
| `Core/GameSession.Restore.cs` | `TryPrepareRestore(..., phase, mayAct)`, `PendingResumePhase/MayAct` |
| `Setup/MatchRestoreCoordinator.cs` | передать фазу/право в `ResumeGame`; вызвать `TurnAuthority?.OnRestoreCompleted` после `MarkRunning` |
| `Setup/MatchSceneAssembly.cs`, `Setup/CitadelSetupController.Restore.cs`, `Setup/CitadelSetupController.cs` | ошибка восстановления онлайн передаётся координатору (шаг 8) |
| `Setup/MatchStateInventory.cs` | записи `MatchSnapshotService`, `TurnAuthoritySlot` (шаг 5) |
| `Multiplayer/MatchSnapshotService.cs` | `ReserveCanonSeq`, `CommitCanon`, `PublishCanon`, `ApplyByReload`, `RestoreHostCanon`, `CanonApplied`, `IsApplying` |
| `Multiplayer/NetMatchContext` (S05), `MultiplayerServices` (S05), `OnlineMatchLauncher` (S09) | владение координатором, `Tick` (шаг 5) |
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
        // Восстановление не удалось (исключение в сцене или ошибка подготовки до загрузки). true — авторитет взял
        // восстановление на себя (сцена НЕ чистит матч и НЕ уходит в меню); false — обычная обработка сцены.
        bool OnRestoreFailed(System.Exception error);
        // Привязка к контроллеру текущей сцены: GameTurnController.OnEnable / OnDisable. Состояние авторитета не трогает.
        void Attach(GameTurnController turns);
        void Detach(GameTurnController turns);
    }
    // Авторитет матча, переживающий перезагрузки сцены. Задаёт и очищает только владелец (NetMatchContext, шаг 5).
    public static class TurnAuthoritySlot
    {
        public static ITurnAuthority Current { get; private set; }
        public static void Set(ITurnAuthority authority);    // Current = authority
        public static void Clear();                           // Current = null
    }
}
```
`GameTurnController`:
```csharp
public ITurnAuthority TurnAuthority { get; set; }      // null офлайн; онлайн берётся из TurnAuthoritySlot в OnEnable; тесты задают напрямую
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
public static event System.Action<long> CanonApplied;                         // после OnRestoreCompleted, аргумент — seq (удалено при перепроверке S14b: слушателей нет)
// Применение запущено (pendingSeq != 0), а OnRestoreCompleted / OnRestoreFailed ещё не было.
public static bool IsApplying { get; }
// Завершение применения: pendingSeq = 0 и EndsWithSession = true в обоих случаях (перезагрузки больше нет; ответ владельца
// 2026-12-02); success → ещё LastAppliedCanonSeq = Max(.., pendingSeq), CanonApplied; !success → LastAppliedCanonSeq не
// меняется, матч продолжается (ClearMatch никто не вызывает, следующий ApplyByReload снова ставит false).
internal static void EndApply(bool success);
// Очистка онлайн-состояния сервиса (номера, LastPublished, LastAppliedCanonSeq, pendingSeq) — только из NetMatchContext.End.
internal static void ResetSession();
```
`NetMatchContext` (S05, добавить):
```csharp
public static OnlineTurnCoordinator TurnCoordinator { get; set; }   // один на онлайн-матч; см. шаг 5
```

### Уточнения плана (ответы владельца 2026-12-02, по ходу этапа)
- **`EndApply(false)` тоже возвращает `NetMatchContext.EndsWithSession = true`.** По исходному тексту флаг оставался `false`
  после неудачного применения; тогда выход через меню игры после переданной координатору ошибки подготовки (старая сцена
  жива) не завершал бы онлайн-контекст в `ClearMatch` — координатор и слот остались бы, и следующий офлайн-матч привязал
  бы устаревший координатор. Перезагрузки после ошибки уже нет, поэтому флаг возвращается; матч продолжается, пока его
  не очистит следующий `ApplyByReload` или выход.
- **Повторный `CanonRequest` после отказа проверки входящего канона — один раз на номер** (сверх шага 4): хост отвечает
  своим `LastPublished`, и навсегда отклоняемый канон (например, другая схема) давал бы бесконечный обмен. Повторный отказ
  того же `CanonSeq` — без запроса; следующий новый канон применяется как обычно.
- **Ошибка до загрузки сцены, которую авторитет не взял** (`OnRestoreFailed → false`: `Abort` хоста или третья ошибка
  клиента), обрабатывается так же, как в сцене: `MatchSceneAssembly.FailReconstruction` (`ClearMatch → NetMatchContext.End`)
  и загрузка `MainMenu`. Общая точка — `FailReconstructionOrHandOff(exception, turns, authority)` (перегрузка с явным
  авторитетом `TurnAuthoritySlot.Current`; контрактная двухаргументная берёт `turns.TurnAuthority`).

### Уточнения реализации (S10b, 2026-12-02) — дополняют контракт, не меняют его
- **`ResumeGame`:** онлайн-ветка — приватный `ResumeOnline(current, phase, mayAct)`; попап (`PresentHumanTurnStart` или
  `ShowForOther`) показывается **после** `InitializeMatchPresentation`/`TurnStateChanged` — тот же порядок, что у офлайн
  `ResumeSeatAfterLoad`. Нет локального игрока онлайн → `InvalidOperationException` (уходит в ошибку восстановления).
- **`PendingResumePhase/MayAct`** привязаны к объекту `PendingRestore` (`ReferenceEquals`): любой путь, меняющий или
  очищающий `PendingRestore` (`CompleteRestore`, `ClearMatch`, новый запуск, офлайн-загрузка слота), возвращает значения
  по умолчанию `Settled`/`true` без правок вне `GameSession.Restore.cs`.
- **`MatchSnapshotService`:** `internal BeginApply(seq)` (= `pendingSeq = seq`, `EndsWithSession = false`) — общий для
  `ApplyByReload` и тестов; `CommitCanon` требует номер, зарезервированный после текущего канона (иначе
  `InvalidOperationException`); `ReserveCanonSeq`/`CommitCanon` вне хоста бросают.
- **`OnlineTurnCoordinator`:** `internal` конструктор с явными сессиями и применителем (тесты: Loopback и записывающий
  применитель вместо перезагрузки), `internal Turns`, `IsDisposed`; подписки сессии снять нельзя — после `Dispose`
  обработчики молчат (как `OnlineSetupAuthority`). Ошибка захвата в `OnHumanTurnStarting` логируется, ход хоста идёт
  дальше. `Abort` клиента сначала шлёт `Disconnect{Normal}` (как отказ запуска S09). Лог привязки — хеши объектов
  (`RuntimeHelpers.GetHashCode`; `GetInstanceID` в Unity 6000.5 устарел).
- **Отладочный ключ** — константа `MatchRestoreCoordinator.DebugFailNextRestoreKey`.
- **Перепроверка после этапа (2026-12-02):**
  - проводка координатора — одна точка `NetMatchContext.UseTurnCoordinator(c)` (ставит `TurnCoordinator` и
    `TurnAuthoritySlot`, сеттер `TurnCoordinator` закрыт); её зовут лаунчер и тесты;
  - `CanonRequest` шлёт только `MatchSnapshotService.RequestCanon(client, why)` (отклонённый канон и ошибка
    восстановления у координатора); ветка отклонённого канона — `MatchSnapshotService.OnRejected`, её же берёт
    `ApplyInPlace` (S12 шаг 4);
  - прощания сессии — `MultiplayerServices.SendLeaving(client)` / `BroadcastMatchError(host, text)` и
    `EndSessionAndLeaveLobby()` (лобби, лаунчер, расстановка, координатор);
  - `CanonApplied` вызывается по слушателям, ошибка слушателя логируется: восстановление уже завершено и не должно
    читаться как ошибка восстановления (тест `ClientRestoreFailureTests.ListenerErrorKeepsTheRestore`).
- **Тест порядка** `RestoreOrderTests.OnRestoreCompletedAfterMarkRunning` — метод `OnRestoreCompletedAfterMarkRunning` в
  `MatchRestoreIntegrationTests` (её нативная фикстура `Capture/PrepareScene` закрыта; копировать запрещено шаблоном).
  Фиктивный авторитет — `Core/OnlineTurnTestKit.cs` (`RecordingTurnAuthority`). EditMode не вызывает `OnEnable/OnDisable`
  простого `MonoBehaviour` — тесты привязки вызывают их отражением.
- **Рефактор при перепроверке:** поиск игрока по id — один (`NetMatchContext.FindPlayer`, копия в `OnlineSetupAuthority`
  убрана), сравнение хешей раскладки — `SequenceEqual`.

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
     hostRollback → Debug.LogError("[MP] host rollback rejected: " + err);
                    TurnAuthoritySlot.Current.OnRestoreFailed(new InvalidOperationException(err)); return
                    // байты своего же канона уже проходили проверку — это ошибка кода; CanonRequest хост не шлёт
     иначе        → лог + CanonRequest(LastAppliedCanonSeq) + return
   NetMatchContext.EndsWithSession = false            // ClearMatch при смене сцены не завершает онлайн-контекст
   pendingSeq = e.CanonSeq                            // IsApplying = true
   if !GameSession.TryPrepareRestore(source, config, out err, e.Phase, mayAct)
       → TurnAuthoritySlot.Current.OnRestoreFailed(new InvalidOperationException(err)); return   // сцена не загружается
   SceneLoadCurtain.LoadScene(SceneNames.Game, null)
   (после загрузки: OnRestoreCompleted → EndApply(true): LastAppliedCanonSeq = Math.Max(LastAppliedCanonSeq, pendingSeq);
    pendingSeq = 0; EndsWithSession = true; CanonApplied(seq))   // Max: откат к старому канону номер не уменьшает
   (ошибка восстановления в сцене: OnRestoreFailed → EndApply(false): pendingSeq = 0, EndsWithSession = true — шаг 8)
   ```
   `ApplyByReload` **не бросает** исключений наружу: любая ошибка после проверки конверта (подготовка, восстановление в
   сцене) приходит координатору одним входом — `ITurnAuthority.OnRestoreFailed`.
   **`RestoreHostCanon(e)`** — одна строка: `ApplyByReload(e, mayAct: false, MatchSaveValidation.Settled, hostRollback: true)`.
   Это **единственный** вызов с `hostRollback: true`; все откаты мира хоста к своему канону (S11a, S18a, S18b) идут только
   через него, входящие `CanonUpdate`/`LeaseGranted` — только через `ApplyByReload` без флага. `LastPublished` откат не меняет.
   Источник одноразовый (`MatchRestoreCoordinator` «consumes the source once») — повторная попытка всегда заново
   декодирует `e.SaveBytes` **с тем же режимом `validation`**.
   `PublishCanon` используется только для снимков текущего мира хоста (начало хода его человека и т.п.). Снимок, который хост
   ещё только применяет (сдача хода клиента, S11a), получает номер через `ReserveCanonSeq`, а каноном (`CommitCanon`)
   становится лишь после успешного `OnRestoreCompleted`.
5. **`OnlineTurnCoordinator : ITurnAuthority` — один экземпляр на онлайн-матч, живёт в сетевой сессии.** Каждое применение
   канона перезагружает сцену: старый `GameTurnController` уничтожается, появляется новый. Журнал аренд, `hostRestore`
   (S11a), неподтверждённая отправка и т.п. обязаны пережить это — поэтому координатор **не** создаётся заново при загрузке
   сцены и не хранится в объекте сцены.
   - **Создание** — `OnlineMatchLauncher.OnMatchStart` (S09) сразу после `NetMatchContext.Begin`, **до** загрузки сцены:
     ```csharp
     var coordinator = new OnlineTurnCoordinator();
     NetMatchContext.TurnCoordinator = coordinator;
     TurnAuthoritySlot.Set(coordinator);
     ```
   - **Уничтожение** — только в `NetMatchContext.End()`: `TurnCoordinator?.Dispose()` (отписка от сообщений),
     `TurnCoordinator = null`, `TurnAuthoritySlot.Clear()`, `MatchSnapshotService.ResetSession()`. `End` вызывается из
     `GameSession.ClearMatch` лишь при `EndsWithSession` (S05), поэтому перезагрузка ради канона координатор не трогает.
   - **Подписки на сообщения сети** — один раз в конструкторе (`Host`/`Client` из `MultiplayerServices`), не в `Attach`.
   - **Тик** — компонент `MultiplayerServices` (S05, `DontDestroyOnLoad`) в `Update` после `Host/Client.Tick` вызывает
     `NetMatchContext.TurnCoordinator?.Tick(nowMs)`. Всё «каждый кадр» координатора (S11b автосдача, S18a таймер) — только
     отсюда; своих `MonoBehaviour` у координатора нет.
   - **Привязка к сцене** (`GameTurnController`):
     ```csharp
     private void OnEnable()
     {
         // … существующие подписки …
         if (TurnAuthority == null) TurnAuthority = TurnAuthoritySlot.Current;   // офлайн Current == null → как раньше
         TurnAuthority?.Attach(this);
     }
     private void OnDisable()
     {
         // … существующие отписки …
         TurnAuthority?.Detach(this);
     }
     ```
     В координаторе: `Attach(t) { turns = t; }`, `Detach(t) { if (turns == t) turns = null; }`. `FindFirstObjectByType`
     не использовать. `OnEnable` объектов сцены выполняется до `Start` `CitadelSetupController`, где запускается
     восстановление, — к вызову `OnRestoreCompleted` контроллер уже привязан.
   - **Состояние** — только поля координатора; между загрузками хранится `turns` (обновляет `Attach`) и `PlayerId`,
     ссылки на объекты игроков/сцены не хранятся.
   - **`MatchStateInventory`.** `ResetForNewMatch` вызывает `Reset` каждой записи и выполняется при каждой загрузке сцены
     (`GameSession.InitializeWorld`). Записи `MatchSnapshotService` и `TurnAuthoritySlot` добавить **без** `Reset`
     (`reset: null`), с `resetNote: "Online session state: cleared by NetMatchContext.End (GameSession.ClearMatch when
     EndsWithSession); survives canon reloads."`; вид — тот же, что у записи `NetMatchContext` (S05). Иначе каждая
     перезагрузка стирала бы `LastPublished`, `LastAppliedCanonSeq`, счётчик номеров и привязку координатора.
   - `OnHumanTurnStarting(player)`: хост и `player.Control == LocalHuman` → `e = Capture(AwaitingConfirmation, null)` →
     `PublishCanon(e)` → `Host.Broadcast(CanonUpdate{e})`. (Удалённый человек — S11a.)
   - `OnRestoreCompleted(phase)`: `MatchSnapshotService.EndApply(true)`; `clientFailures = 0`; если есть `deferred` — применить
     его (ниже).
   - клиент `CanonUpdate(e)`: если `MatchSnapshotService.IsApplying` → `deferred = e` (держать один, с большим `CanonSeq`),
     применить после `OnRestoreCompleted`/`OnRestoreFailed`; иначе `ApplyByReload(e, mayAct: false)`.
   - хост `CanonRequest(from, lastKnown)`: если `LastPublished != null && lastKnown < LastPublished.CanonSeq` →
     `SendTo(from, CanonUpdate{LastPublished})`. (S11a: запрос от арендатора — новая аренда вместо этого.)
6. **Первый канон клиента:** после расстановки клиент в «Waiting for the host…» (S09) принимает первый `CanonUpdate`
   тем же путём (шаг 4).
7. **Проверить** путь `PendingRestore` в `CitadelSetupController.Restore.cs`: без интро и расстановки (как загрузка сейва).
8. **Ошибка восстановления онлайн — явный сигнал координатору.** Сейчас сцена сама ловит исключение восстановления
   (`TryRestorePreparedMatch` → `FailMatchRestore` → `FailReconstruction` → `MatchStateInventory.EndMatch`) и уходит в
   `MainMenu`; координатор об этом не узнаёт, и, например, сданный ход навсегда остался бы в `Applying` (S11a). Изменить:
   `MatchSceneAssembly` (добавить):
   ```csharp
   // true — онлайн-авторитет взял ошибку на себя: матч не очищается, в меню не уходить.
   internal static bool FailReconstructionOrHandOff(Exception exception, Game.Turns.GameTurnController turns)
   {
       var authority = turns != null ? turns.TurnAuthority : null;
       if (authority != null && authority.OnRestoreFailed(exception)) return true;
       FailReconstruction(exception, turns);
       return false;
   }
   ```
   `CitadelSetupController.Restore.cs`:
   ```csharp
   private bool _restoreHandedOff;
   private void FailMatchRestore(Exception exception)
   {
       Debug.LogException(exception);
       _restoreHandedOff = MatchSceneAssembly.FailReconstructionOrHandOff(exception, turnController);
   }
   ```
   `CitadelSetupController.cs`, ветка `PendingRestore` в `Start`: оба вызова `SceneManager.LoadScene(SceneNames.MainMenu)`
   (после неудачного `TryRestorePreparedMatch` и во внешнем `catch`) — под условием `if (!_restoreHandedOff)`. Офлайн
   `TurnAuthority == null` → поведение прежнее. Шторка загрузки при передаче ошибки не снимается — её снимет следующая
   успешная загрузка.
   Координатор (в этом этапе):
   ```text
   OnRestoreFailed(ex):
     Debug.LogException(ex); MatchSnapshotService.EndApply(false)
     хост   → Abort("The host could not restore the match state")      // S11a уточняет по hostRestore
     клиент → clientFailures++
              clientFailures >= 3 (подряд, без успешного применения) → Abort("Could not load the match state")
              deferred != null → применить deferred (ApplyByReload); return true
              иначе Client.Send(CanonRequest{ MatchSnapshotService.LastAppliedCanonSeq }); return true
   Abort(text):
     хост → Host.Broadcast(MatchAborted{ Error, text })
     NetMatchContext.EndsWithSession = true; MultiplayerServices.Shutdown()
     return false     // сцена выполнит обычную обработку: FailReconstruction (ClearMatch → NetMatchContext.End) и MainMenu
   ```
   Отладочный вход для ручной проверки §8: в начале `MatchRestoreCoordinator.RestorePending` —
   `if (Debug.isDebugBuild && PlayerPrefs.GetInt("mp.debug.failNextRestore") == 1) { PlayerPrefs.DeleteKey("mp.debug.failNextRestore"); throw new InvalidOperationException("Debug: forced restore failure."); }`
   (тот же приём, что `mp.debug.reloadApply` в S12; в релизной сборке не срабатывает).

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
| `CoordinatorLifetimeTests.SurvivesControllerSwap` (образец `HotseatTurnFlowTests.Controller`) | `TurnAuthoritySlot.Set(fake)`; контроллер A создан → `Attach(A)`, `A.TurnAuthority == fake`; `DestroyImmediate(A)` → `Detach(A)`; контроллер B создан → `Attach(B)`, тот же экземпляр `fake`, его записанное состояние не потеряно |
| `…EndClearsSlotAndService` | `NetMatchContext.End()` → `TurnAuthoritySlot.Current == null`, `TurnCoordinator == null`, `Dispose` вызван, `LastPublished == null` |
| `…InventoryResetKeepsSession` | хост опубликовал канон, слот задан → `MatchStateInventory.ResetForNewMatch()` → `LastPublished`, `LastAppliedCanonSeq`, `TurnAuthoritySlot.Current` не изменились; `MatchStateInventoryTests` зелёные |
| `RestoreFailureTests.OnlineFailureHandedOff` | у контроллера фиктивный авторитет, `OnRestoreFailed → true` → `FailReconstructionOrHandOff` → `true`; `GameSession.SetupError == null`, `EndMatch` не выполнялся (`GameSession.Stage` не `Exiting`) |
| `…AuthorityDeclinesOrOffline` | авторитет возвращает `false` / `TurnAuthority == null` → `false`, `SetupError` задан (как раньше) |
| `ClientRestoreFailureTests.RequestsCanonThenAborts` (Loopback) | клиент: `OnRestoreFailed` → `true`, хост получил `CanonRequest`, `IsApplying == false`; третья ошибка подряд → `false`, `EndsWithSession == true` |
| `…CanonDeferredWhileApplying` | `IsApplying`; приходят `CanonUpdate` seq 5 и 6 → применений нет; `OnRestoreCompleted` → применён ровно seq 6 |
| `HostCanonRequestTests.SendsLastPublishedWhenBehind` | `LastPublished.seq = 7`; `CanonRequest(5)` → `CanonUpdate(7)`; `CanonRequest(7)` → ничего |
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
- [x] Захват снимка нигде не вызывается из `ResumeGame`/`PresentHumanTurnStart` (поиск `Capture(` в `Turns/`).
- [x] `OnRestoreCompleted` вызывается только из `MatchRestoreCoordinator`.
- [x] `hostRollback: true` передаётся только из `RestoreHostCanon` (поиск `hostRollback: true`).
- [x] `new OnlineTurnCoordinator(` — ровно одно место (`OnlineMatchLauncher.OnMatchStart`); `FindFirstObjectByType<GameTurnController>` в
  `Multiplayer/` не используется.
- [x] Оба перехода в `MainMenu` ветки `PendingRestore` в `CitadelSetupController.Start` стоят под `!_restoreHandedOff`.
- [x] Тесты §5 зелёные; офлайн-тесты зелёные.

## 8. Ручная проверка (владелец)
Dev, хост + клиент: ход хоста → у клиента перезагрузка, свой туман, ввод заблокирован; проверка на трёх машинах
(A хост, B, C): один снимок — три разные картины тумана. Офлайн: сохранение/загрузка, хотсит — как раньше.
Реальная перезагрузка: в логе (`Debug.isDebugBuild`) координатор пишет `[MP] coordinator <hash> attached to <controller hash>`
при каждом `Attach` — после трёх смен хода у клиента хеш координатора один и тот же, хеш контроллера каждый раз новый.
Ошибка восстановления (отладка, только `Debug.isDebugBuild`): `PlayerPrefs "mp.debug.failNextRestore" = 1` — одноразово
бросить исключение в начале `MatchRestoreCoordinator.RestorePending` и сбросить ключ → у клиента матч не уходит в меню,
в логе `CanonRequest`, следующий канон применяется.

## 9. Стоп-условия
`TurnStateChanged` не перерисовывает визуалы для нового зрителя (остались визуалы прежнего) → стоп с описанием.

## 10. Не делать
Захват снимка внутри `ResumeGame`; `CurrentViewer = null`; давать право действовать по совпадению id; создавать координатор
при загрузке сцены или хранить его в объекте сцены; давать записям `MatchSnapshotService`/`TurnAuthoritySlot` `Reset`.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] 8 - [x] тесты - [x] PROGRESS.md
