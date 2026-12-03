# S11b — Выбывание, финальная сдача хода, итог и просмотр карты

| Поле | Значение |
|---|---|
| Цель | все люди, включая выбывших, получают итог и одну финальную карту, в том числе когда матч закончил клиент или AI |
| Зависит от | S11a |
| Масштаб | изменение поведения + захват, проверка и применение терминального снимка |
| Объём | финальная сдача, захват и передача финальной карты, восстановление сцены и проверки |
| Офлайн-поведение | не меняется (офлайн-валидатор по-прежнему отклоняет законченный матч) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | `OnBuildingDestroyed`, `EliminatePlayer`, `PresentFinishedMatch` и общий режим просмотра на фазе `Finished` |
| `Turns/StrategicTurnEffects.cs:41–49` | `Eliminate`: флаг, `DestroyFacilitiesOf`, `ReleasePrisoners` |
| `Combat/ExplosionAttack.cs:290–320` | `Complete` → `BuildingRegistry.Unregister` при разрушении (комментарий: «can finish the match») |
| `Saves/MatchSaveCodec.cs:77–109, 172–230` | самопроверка `Decode` в `Capture`; `living.Length < 2` → исключение (210–212) |
| `Saves/MatchFileRestoreSource.cs:24–29` | валидация в конструкторе |
| `Protocol.md` §3.4 п. 5–6, §3.10 | правила |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/Messages/ResultMessages.cs` | `PlayerEliminated`, `MatchFinished`, `FinalSnapshotDto` (+ регистрация сообщений) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | разделить `EliminatePlayer`; `ConcludeRemoteTurn` с выбыванием |
| `Turns/ITurnAuthority.cs` | `OnPlayerEliminated`, `OnMatchFinished`, `IsLeaseHolderClient`, `RequestAutoSubmit` |
| `Saves/MatchSaveValidation.cs` | значение `FinalReview` (файл и `Settled`/`FinalTurnSubmission` созданы в S10a) |
| `Saves/MatchSaveCodec.cs`, `Saves/MatchFileRestoreSource.cs` | проверка `FinalTurnSubmission` и `FinalReview` во всех путях захвата и применения |
| `Setup/MatchRestoreCoordinator.cs`, `Turns/GameTurnController.Persistence.cs` | восстановление финальной карты без запуска хода |
| `Multiplayer/MatchSnapshotService.cs`, `TurnLeaseRules.cs`, `OnlineTurnCoordinator.cs` | финальная сдача, рассылка итога |
| `Core/GameSession.Restore.cs` | режим проверки в `TryPrepareRestore`/`ValidateRestore`, режим подготовленного восстановления для `RestorePending` (ответ владельца 2026-12-03) |
| `Turns/GameTurnState.cs` | проверка хода с режимом: выбывший действующий (`FinalTurnSubmission`), финал без действующего (`FinalReview`) (ответ владельца) |
| `Setup/MatchSaveEligibility.cs` | условия захвата финальной сдачи и финальной карты (ответ владельца) |
| `Saves/MatchSaveApplication.cs` | `CaptureScene` с режимом проверки (ответ владельца) |
| `Net/Core/NetMessages.cs` | регистрация `PlayerEliminated`, `MatchFinished` |
### Запрещено трогать
`StrategicTurnEffects.Eliminate` (правила выбывания), `ExplosionAttack`, награды (S20).

## 3. Контракты (C#)
```csharp
namespace Game.Saves { public enum MatchSaveValidation { Settled, FinalTurnSubmission, FinalReview } }

namespace Game.Turns
{
    public interface ITurnAuthority
    {
        // … S10b, S11a
        bool IsLeaseHolderClient { get; }                       // эта машина — клиент с активной арендой
        void RequestAutoSubmit(bool final);                     // сдать ход, как только CanSaveMatch истинно
        void OnPlayerEliminated(Game.Players.PlayerSetupData player);    // только хост
        void OnMatchFinished(Game.Players.PlayerSetupData winner);       // только хост; null = ничья
    }
}
```
`GameTurnController`:
```csharp
private bool ApplyElimination(PlayerSetupData player);      // = StrategicTurnEffects.Eliminate(...)
private void ConcludeElimination(PlayerSetupData player);    // объявление выбывания, награда (офлайн), сетевой хук
private void TryFinishAfterEliminations();                  // проверка выживших и общий переход к финалу
```
`MatchSaveCodec`:
```csharp
internal static byte[] Capture(GameConfig, HexMap, GameTurnController, HexSelectionController,
    SnapshotPhase phase = SnapshotPhase.Settled, PlayerSetupData perspective = null,
    MatchSaveValidation validation = MatchSaveValidation.Settled);
internal static IMatchRestoreSource Decode(byte[] bytes, GameConfig config, MatchSaveValidation validation = MatchSaveValidation.Settled);
internal static MatchWorldGraph ValidateData(MatchSaveData data, GameConfig config, MatchSaveValidation validation = MatchSaveValidation.Settled);
```
`MatchFileRestoreSource(MatchSaveData data, GameConfig config, MatchSaveValidation validation = MatchSaveValidation.Settled)`.

### Уточнения плана (ответы владельца 2026-12-03, до начала шагов)
- **Границы.** Режим проверки по плану доходил только до `MatchFileRestoreSource`. В коде путь восстановления и захвата
  проверяет ход ещё в трёх местах вне §2: `GameSession.ValidateRestore` (живой текущий человек через
  `GameTurnState.ValidateHumanTurn`, «не все люди выбыли»), `GameTurnState.ValidateHumanTurn` (в `ValidateData` и
  `ResumeGame`), `MatchSaveEligibility` (захват отвергает `GameOver` и выбывшего текущего). Без них финал с выбывшим
  арендатором и финальная карта при победе AI, ничьей или без текущего хода падают до загрузки, а `TryPrepareRestore` не
  передаёт режим в `MatchRestoreCoordinator`. В §2 добавлены `Core/GameSession.Restore.cs`, `Turns/GameTurnState.cs`,
  `Setup/MatchSaveEligibility.cs`, `Saves/MatchSaveApplication.cs` (`CaptureScene` с режимом) и регистрация сообщений
  `Net/Core/NetMessages.cs`. Формат сейва и `MatchSaveSchema.Hash` не меняются; режим по умолчанию (`Settled`) — прежние правила.
- **Арендатор выбыл, а живых соперников ≥ 2** (матч 3–4 игрока; реакция на его машине уничтожила его цитадель). Обычная
  сдача невозможна (живой текущий игрок — условие `Settled`), ход завис бы. Решение: как финал — команды закрываются,
  `RequestAutoSubmit(final: true)`, захват и приём в режиме `FinalTurnSubmission` (допускает выбывшего действующего).
  `TurnSubmitted.Final` означает «сдача в режиме `FinalTurnSubmission`»: последний ход матча **или** ход, в котором выбыл сам
  арендатор. Критерий §7 «`FinalTurnSubmission` только в `RequestAutoSubmit(final:true)` и приёме этой отправки» сохраняется;
  `TurnLeaseRules.Validate` для `Final` допускает либо 0/1 живых при ≥ 2 в каноне начала хода, либо новое выбывание самого
  арендатора. Такая сдача каноном тоже не становится (`AcceptedCanonSeq = 0`): снимок с выбывшим текущим отклонила бы
  проверка `Settled` у вернувшегося; матч продолжается обычным `AdvanceAfterRemoteTurn`.

### Уточнения реализации (S11b, 2026-12-03) — дополняют контракт, не меняют его
- **Итог — с устойчивой границы, не из восстановления.** `OnMatchFinished` вызывает `PresentFinishedMatch` (следующий
  `LateUpdate` после `EnterFinished`), а не `ConcludeAndAdvance` внутри `OnRestoreCompleted`: финальную карту можно снять
  только с остановленного мира (взрыв и бой завершены, `CurrentPlayer == null`). Внутри восстановления остаются только
  `ConcludeRemoteTurn` и рассылка `PlayerEliminated` (в `try/catch` `ConcludeAndAdvance`). Ошибка захвата финальной карты
  логируется, `MatchFinished` не отправляется (`LastPublished` вместо неё — никогда).
- **Общая точка завершения.** `EliminatePlayer` = `ApplyElimination` → (клиент-арендатор: `CloseCommands` +
  `RequestAutoSubmit(final: true)`, если матч кончился у него или выбыл он сам) | `ConcludeElimination` →
  `TryFinishAfterEliminations` → `EnterFinished`. `EnterFinished` — единственный вход в `Finished` (офлайн, хост, финальная
  карта клиента через `ResumeFinished`). Офлайн-награды онлайн не публикуются (`PublishOutcome` при `LocalSeat.IsOnline`),
  онлайн-награды — S20.
- `IsLeaseHolderClient` = координатор клиента (`client != null`) с активной арендой — то же, что `!IsHost && myLease != null`.
- `TurnLeaseRules` для `Final`: в каноне начала ≥ 2 живых, никто из `EliminatedBefore` не ожил, и либо ≤ 1 живой, либо выбыл
  сам арендатор; иначе `StateMismatch`. Отправитель и действующий участник проверяются как для обычной сдачи.
- После `Final`-восстановления у хоста `LastAppliedCanonSeq` = пропущенный зарезервированный номер (`EndApply`), `LastPublished`
  — канон начала хода; приёмов после конца матча нет (`MatchOver`), так что это ни на что не влияет.
- `TryAcceptFinal` дополнительно сверяет участников финальной карты с `GameSession.Players`.
- Клиент принимает первый корректный `MatchFinished` (id = `matchId` + SHA-256 карты): аренда, сдача, отложенный канон и
  автосдача сбрасываются, команды закрываются; применение после текущего (`Waiting`). Повтор того же id — ничего, кроме
  повтора после ошибки применения; другой id — `LogError` и игнор. Ошибка применения: команды закрыты, `CanonRequest`
  (в пределах `MaxClientFailures`, затем подсказка `FinalFailedText`).
- Выход хоста после финала: обработчика обрыва в матче до S11c нет — клиент сохраняет карту (`FinalReviewExitTests`).
- Тесты §5: `FinalRejectsWrongActor` — на настоящем снимке (`FinalSubmissionValidationTests`) и в `TurnLeaseRulesTests`;
  `SchemaHashUnchanged` вызывает закреплённый `MatchSaveSchemaHashUnchangedTest`; повтор после ошибки применения —
  `FinalTurnReconnectTests.FailedFinalMapIsRetried`; в `FinalTurnEndToEndTests` снимки — заглушки, поэтому вместо
  `TryAccept(LastPublished, Settled)` проверяется, что `LastPublished` — тот же канон начала хода (снятый в `Settled`).
  Общие `PrepareScene`/`RestoreThroughSceneOwner` перенесены в `NativeMatchTestWorld` (refactor-коммит, две копии убраны).
- **Перепроверка (2026-12-03).** Ошибок поведения не найдено; дубли сведены без смены поведения:
  `GameTurnState.ValidateTurn` (развилка режима для кодека и `GameSession.ValidateRestore`), `Survivors()` в контроллере,
  `PresentRestoredWorld`/`OnlineViewer` (офлайн, онлайн и финальное восстановление — старая копия офлайн/онлайн тоже),
  `MatchSnapshotService.TryDecode`/`PrepareAndReload`/`RequireSceneTurns` (канон и финальная карта),
  `OnlineTurnCoordinator.HandInValidation`; в тестах — `TurnFlowGlobals`, `TurnTestKit.SetMatchId/Eliminate/LateUpdate`,
  `OnlineTurnTestKit.Record/Of` (старые копии в хотсит-, движенческих и S11a-тестах тоже). Документы: Protocol §3.4 п. 6 и
  §3.9 (выбывший арендатор, `FinalReview`, отправка итога с устойчивой границы), S20 шаг 1 (отключение наград — в
  `PublishOutcome`). Известное ограничение: если захват автосдачи бросает (ошибка кода — `CanSaveMatch` уже прошёл),
  запрос снимается с `LogError`, ход ждёт; таймер хода (S18a) и замена на AI (S18b) закроют такой случай.

## 4. Шаги
1. **Разделить применение и объявление выбывания.** Офлайн вызовы идут подряд; хост после приёма клиентского
   снимка вызывает только `ConcludeElimination`. Арендатор применяет `StrategicTurnEffects.Eliminate`. Если матч на
   его машине заканчивается, блокирует новые команды до подтверждения хоста, даёт уже запущенному взрыву завершиться
   и вызывает `RequestAutoSubmit(final: true)`. Обычная подсказка о выбывании в этом случае не блокирует финальную
   сдачу. Пока итог хоста не принят, арендатор сохраняет обычную видимость и ещё не входит в `Finished`.
   `ConcludeElimination` объявляет `PlayerEliminated` на хосте. При наличии соперников продолжается обычный матч.
   При одном или нуле выживших `TryFinishAfterEliminations` использует общую точку завершения
   `EliminatePlayer` / `PresentFinishedMatch`:
   сначала блокируются действия, после выхода из стека последней операции фиксируется устойчивая карта.
   Офлайн-правила наград остаются в этой точке; онлайн-награды добавляет S20.
2. **`ConcludeRemoteTurn` с выбыванием** (S11a оставил заглушку):
   ```csharp
   internal bool ConcludeRemoteTurn(PlayerSetupData player, IReadOnlyCollection<string> eliminatedBefore)
   {
       if (CurrentPlayer != player || Phase != StrategicTurnPhase.ExternalTurn) throw new InvalidOperationException("Not the remote turn.");
       foreach (var p in GameSession.Players)
           if (p.IsEliminated && !eliminatedBefore.Contains(p.PlayerId)) ConcludeElimination(p);
       TryFinishAfterEliminations();
       return !_gameOver;
   }
   ```
   (`ApplyElimination` для них не вызывается — выбывание уже в мире из снимка.)
3. **Режим проверки сейва.** В `ValidateData` условие живых:
   Было:
   ```csharp
   var living = graph.Players.Where(p => !p.IsEliminated).ToArray();
   if (living.Length < 2 || living.Any(p => !data.turn.PlayerOrder.Contains(p.PlayerId)))
       throw new ArgumentException("The saved turn omits a living participant or the match has finished.");
   ```
   Стало:
   ```csharp
   var living = graph.Players.Where(p => !p.IsEliminated).ToArray();
   bool finalTurn = validation == MatchSaveValidation.FinalTurnSubmission && living.Length <= 1;
   if ((!finalTurn && living.Length < 2) || living.Any(p => !data.turn.PlayerOrder.Contains(p.PlayerId)))
       throw new ArgumentException("The saved turn omits a living participant or the match has finished.");
   ```
   В `FinalTurnSubmission` текущий участник должен быть человеком из порядка этого хода, но может быть выбывшим.
   Приём отдельно сверяет его ID с арендой. `FinalReview` — отдельная проверка (шаг 6).

   Параметр `validation` уже протянут через `Capture` → `Decode` → `MatchFileRestoreSource` → `ValidateData` и через
   `TryAccept` → `ApplyByReload` (S10a, S10b) и `ApplyInPlace` (S12) — здесь меняется только условие выше. Проверить поиском,
   что **каждый** вызов `Decode` на пути принятия финальной сдачи получает режим из `TurnSubmitted.Final` (`AcceptSubmission`,
   `ApplyByReload`, `ApplyInPlace` и их откат на перезагрузку).
4. **Финальная сдача у клиента.** `OnlineTurnCoordinator.RequestAutoSubmit(final)`: каждый кадр (в `Tick` координатора, S10b шаг 5), пока не сдано,
   `if (turns.CanSaveMatch(out _))` → как `TrySubmitLocalTurn`, но `Capture(..., validation: final ? FinalTurnSubmission : Settled)`
   и `TurnSubmitted.Final = final`. Ход блокируется (`Phase = ExternalTurn`) так же, как при End Turn.
   `IsLeaseHolderClient => !NetMatchContext.IsHost && myLease != null`.
5. **Приём финальной сдачи на хосте.** В `AcceptSubmission`: проверка `snapshots.Check` (= `TryAccept`, S11a) с режимом `m.Final ? FinalTurnSubmission : Settled` (переменная `validation`);
   `TurnLeaseRules.Validate` дополнительно: `m.Final` допустим, только если в каноне начала хода живых было ≥ 2
   (`lease.EliminatedBefore.Length <= players - 2`), в снимке осталось 0/1 живых, никто из выбывших не вернулся,
   а действующий участник совпадает с арендатором; иначе `StateMismatch`. Победителя хост выводит из мира.
   Арендатор может проиграть из-за реакции противника на своей машине.
   Применение и порядок — как обычно (S11a); `ConcludeRemoteTurn` даёт `MatchFinished`; `AdvanceAfterRemoteTurn` не вызывается;
   канон после этого не публикуется. Применение финального снимка на хосте идёт с режимом `FinalTurnSubmission` по всему
   пути (S11a `hostRestore.Validation`).
   **Финальный снимок каноном не становится.** `LastPublished` — то, что получают переподключившиеся (`CanonUpdate`, проверка
   `Settled` у клиента) и что берёт сейв; снимок с одним живым любой из них отклонит. Поэтому в ветке `AcceptSubmission`
   обработчика `OnRestoreCompleted` (S11a) для `ctx.Msg.Final`:
   ```text
   if (!ctx.Msg.Final) CommitCanon(ctx.Envelope)
   // Final: CommitCanon НЕ вызывается; LastPublished остаётся каноном начала этого хода (ctx.Lease.StartCanon) — последним
   // снимком, пригодным для обычной синхронизации; зарезервированный номер пропускается (как при ApplyFailed в S11a)
   accepted = TurnAccepted{ LeaseId, SubmissionId, AcceptedCanonSeq = ctx.Msg.Final ? 0 : ctx.Envelope.CanonSeq }
   journal.SetSubmission(..., Accepted, accepted); SendTo(арендатор, accepted)
   ConcludeRemoteTurn(...)  → OnMatchFinished → finished = MatchFinished{…}; Broadcast(finished)   (шаг 6)
   journal.SetSubmission(..., Completed, accepted); journal.Close(...)   // подтверждение остаётся в журнале до конца матча
   ```
   `ConcludeRemoteTurn`/`AdvanceAfterRemoteTurn` хост вызывает через `OnlineTurnCoordinator.ConcludeAndAdvance` (S11a,
   перепроверка): ошибка следующего хода только логируется и не считается сбоем восстановления; записи `Completed`/`Close`
   идут после неё в любом случае. Финальную ветку (`MatchFinished`) добавлять туда же.
   Подтверждение финальной сдачи живёт в журнале отправок (S11a: `Close` записи не удаляет): повтор того же `TurnSubmitted`
   после обрыва получает тот же `TurnAccepted` без повторного применения. Итог матча повторяется отдельно (шаг 6).
6. **Рассылка итога и карты** (`OnlineTurnCoordinator`, хост). `OnPlayerEliminated` рассылает
   `PlayerEliminated` и пишет строку в чат. `OnMatchFinished` запускается на устойчивой границе завершения и
   захватывает финальный снимок из мира хоста. Быстрый путь для принятой финальной сдачи тоже идёт через этот
   мир после применения. Хост сохраняет один `MatchFinished{MatchId, WinnerPlayerId, Round, Snapshot}` и
   рассылает игрокам, включая выбывших. При ошибке захвата не подставлять `LastPublished`.
   - В `MatchSnapshotService` переиспользовать сериализацию мира, проверку ссылок и сборку сцены. Захват и
     применение финальной карты используют отдельный режим `FinalReview` (§3.10 протокола). Проверка допускает
     0/1 выживших, победу AI и отсутствие текущего хода. Обычный `CaptureTurnState` / `ResumeGame` требуют
     действующий ход. Для финала использовать отдельную ветку восстановления с существующим кодом сборки мира.
   - Перезагрузка сцены (путь S10b) передаёт принятый пакет через координатор, который переживает смену сцены.
     До перехода в `Finished` проверить хост-отправитель, матч, раунд, хеши, перспективу и итог, затем дождаться
     успешного применения мира. В новой сцене связать просмотр с общей финальной презентацией и локальным
     игроком. Клиенту не выдаётся ход, в том числе при победе самого клиента. Путь S12 сохраняет этот контракт
     и использует тот же переход после применения на месте.
   - На первом корректном заголовке остановить повтор сдачи, аренду, таймеры, решения и ленту. Поздний
     `TurnAccepted` без соответствующей ожидаемой сдачи и опоздавшие каноны/аренды игнорируются. Зафиксировать
     `matchId` + SHA-256 успешно применённого финала; повтор того же пакета не дублирует применение и объявление.
     После ошибки применения клиент остаётся с закрытыми командами и может запросить повтор через `CanonRequest`.
   - `TrySendFinished(peer)` отправляет сохранённый пакет и возвращает `true`. Это первая проверка возврата
     участника (S11c, затем S18b) и ответа на `CanonRequest`. `CanonUpdate`, `LeaseGranted` и `MatchResumed`
     после финала не отправляются. Знакомый `TurnSubmitted` по-прежнему получает ответ из журнала. Неизвестная
     сдача после закрытия матча игнорируется.
   - Итоговый попап закрывается на карту. У всех людей доступна шестерёнка и выход через неё. Закрытие хостом
     сессии после финала сохраняет просмотр у клиентов, которые уже приняли финальный пакет (§3.10 протокола).
7. **Коллекция в ходу.** Библиотека онлайн не размещается (S09). Поиск `ProgressionContext` в `Map/`, `Turns/`, `Combat/`,
   `Aviation/` — другой записи в постоянную коллекцию во время хода нет; найдена → стоп.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `FinalSubmissionValidationTests.SettledRejectsOneSurvivor` (фикстура `MatchSaveTestWorld`, S10a) | соперник выбыл, живой один (текущий) → `Decode(…, Settled)` бросает |
| `…FinalAcceptsCurrentSurvivor` | то же → `Decode(…, FinalTurnSubmission)` проходит |
| `…FinalAcceptsDefeatOfLeaseHolder` | реакция уничтожила цитадель арендатора → `Settled` отклоняет, `FinalTurnSubmission` проходит с арендатором в роли действующего; победитель — выживший |
| `…FinalRejectsWrongActor` | отправитель или действующий участник расходится с арендой → хост отклоняет |
| `…SchemaHashUnchanged` | хеш = зафиксированному |
| `RemoteEliminationTests.HostConcludesNewlyEliminated` (контроллер без сцены, фиктивный `ITurnAuthority`) | `eliminatedBefore = {}`, у игрока c `IsEliminated = true` → `ConcludeRemoteTurn` → `OnPlayerEliminated(c)` один раз |
| `…ClientDoesNotSetGameOver` | `IsLeaseHolderClient = true`, `EliminatePlayer(last enemy)` → `_gameOver == false`, `RequestAutoSubmit(final:true)` вызван |
| `FinalTurnEndToEndTests` (Loopback + две фиктивные машины-применителя) | клиент: выбывание последнего соперника → `RequestAutoSubmit(final)` → `Capture` (самопроверка проходит) → `TurnSubmitted(Final)` → хост `AcceptSubmission` → `TurnAccepted` (`AcceptedCanonSeq == 0`) → ровно один `MatchFinished`; `AdvanceAfterRemoteTurn` не вызван; `PublishCanon` и `CommitCanon` после этого не вызваны; `LastPublished` — тот же конверт, что `lease.StartCanon` (тот же `CanonSeq`), и `TryAccept(LastPublished, Settled)` на клиенте даёт не `Rejected` |
| `FinalTurnReconnectTests.ReturnAfterFinishGetsFinalSnapshot` (Loopback) | матч окончен (`finished != null`); `TrySendFinished(peer)` для не-арендатора с `LastAppliedCanonSeq` меньше `LastPublished` → `true`; отправлен ровно один `MatchFinished` с теми же байтами финальной карты, `CanonUpdate` и `LeaseGranted` не отправлены |
| `…HolderRetryAfterFinish` | арендатор сдал финальный ход, ответ потерян, матч окончен → тот же `TurnSubmitted` снова → тот же `TurnAccepted` из журнала; `TrySendFinished` → `MatchFinished`; применение и `ConcludeRemoteTurn` — по одному разу |
| `…UnknownSubmissionAfterFinishIgnored` | матч окончен, `TurnSubmitted` с новым `SubmissionId` → ответа нет, исключения нет, применения нет |
| `…ClientShowsResultOnce` | клиент получает `MatchFinished` дважды → мир применён один раз, попап один; `pending == null`, `myLease == null` |
| `FinalReviewValidationTests` | хост/AI победил, ничья, нет текущего хода → `FinalReview` проходит; неверный матч, хеш, раунд, победитель или лишний выживший → отказ до очистки мира; обычный сейв законченного матча отвергается |
| `FinalReviewApplyTests` | старая карта наблюдателя ещё содержит уничтоженную цитадель → после финала видна свежая карта без неё; ход и AI не запущены; при ошибке остаётся запрет команд; повтор после ошибки применим |
| `FinalReviewExitTests` | хост завершает сессию после применения снимка → клиент сохраняет просмотр; выход клиента — через меню |
| существующие `HotseatTurnFlowTests` (выбывание/награды хотсита) | зелёные |

## 6. Ожидаемый результат
Все люди получают итог хоста и одну финальную карту с полностью открытой видимостью и просмотром армий/построек. Выход — через меню.

## 7. Критерии приёмки
- [x] Офлайн-сейв законченного матча по-прежнему невозможен (тест `SettledRejectsOneSurvivor`).
- [x] `FinalTurnSubmission` используется только в `RequestAutoSubmit(final:true)` и приёме этой отправки (поиск).
- [x] `CommitCanon` в обработчике принятия хода стоит под условием `!ctx.Msg.Final` (поиск `CommitCanon(`).
- [x] Финальный снимок применяется до раскрытия карты. Применение, итог и награда защищены от повторов.
- [x] Тесты §5 зелёные; хотсит-тесты зелёные.

## 8. Ручная проверка (владелец)
Dev, хост A + клиент B (+ AI, если нужен третий): B уничтожает последнюю вражескую стартовую цитадель ракетой/бомбой в свой ход →
ход сдаётся сам, у всех «B wins». После подтверждения сверить на хосте, клиенте-победителе и проигравшем гекс
уничтоженной цитадели, скрытую армию, скрытый юнит в смешанной армии и отсутствие игровых команд. Повторить с победой
хоста или AI, с переподключением проигравшего и с выходом хоста после доставки. Выбывание одного из трёх сохраняет
обычный туман и даёт продолжить матч.

## 9. Стоп-условия
Найдена запись в постоянную коллекцию во время хода (шаг 7) → стоп.

## 10. Не делать
Отключать проверку «≥ 2 живых» в режиме по умолчанию; объявлять итог на клиенте; выдавать онлайн-награды (S20);
делать финальный снимок каноном (`CommitCanon`/`LastPublished`) или рассылать его `CanonUpdate`.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
