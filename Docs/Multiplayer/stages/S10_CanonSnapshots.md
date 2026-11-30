# S10 — Снимки канона (применение через перезагрузку сцены)

**Цель.** Конвейер «снять → упаковать → отправить → проверить → применить» на существующем коде
сохранения. Две фазы снимка: `Settled` и `AwaitingConfirmation`. Применение — пока перезагрузкой
сцены через уже проверенный путь загрузки сейва (на месте — S12). На этом этапе хост рассылает
канон в начале **своего** хода; клиенты смотрят его как наблюдатели.
**Зависит от:** S09. **Масштаб:** изменение архитектуры (сохранение/возобновление).
**Читать:** `Saves/MatchSaveCodec.cs` (`Capture`, `Decode`, `ValidateData`), `Saves/MatchSaveApplication.cs` (`Load`),
`Core/GameSession.Restore.cs` (`TryPrepareRestore`), `Setup/MatchRestoreCoordinator.cs`,
`Setup/CitadelSetupController.Restore.cs`, `Setup/MatchSaveEligibility.cs`,
`Turns/GameTurnController.Persistence.cs` (`ReadSaveConditions`, `CaptureTurnState`, `ResumeGame`),
`Turns/GameTurnController.cs` (`BeginPlayerTurn` — ветка человека), `Turns/GameTurnState.cs`,
Protocol.md §3.4, §5.

## Шаги
1. `Turns/SnapshotPhase.cs`: `public enum SnapshotPhase { Settled = 0, AwaitingConfirmation = 1 }`
   (значения = байт `phase` конверта).
2. **Переписать проверку пригодности** (одна политика на обе фазы):
   - `MatchSaveConditions` + поле `bool AwaitingConfirmation` (= `Phase == AwaitingConfirmation &&
     !TurnConfirmed && !_turnConfirmationInProgress`), заполняется в `ReadSaveConditions`.
   - `MatchSaveEligibility.UnavailableReason(MatchSaveConditions s, SnapshotPhase phase = SnapshotPhase.Settled)`:
     для `AwaitingConfirmation` вместо требования `TurnConfirmed` требуется `AwaitingConfirmation`;
     все остальные запреты (бой, движение, производство, решения, операции с картами) — те же.
   - `CanSaveMatch(out reason, SnapshotPhase phase = Settled)`, `CaptureTurnState(SnapshotPhase phase = Settled)`,
     `MatchSaveCodec.Capture(config, map, turns, selection, SnapshotPhase phase = Settled)` — параметр
     протаскивается, форма данных **не меняется**. Сохранение в слот (одиночная игра) — без изменений.
   - **Перспектива снимка.** `MatchSaveCodec.ValidateData` требует `presentation.CurrentViewerId == текущий
     игрок` (`MatchSaveCodec.cs`, проверка «saved human perspective»), а `MatchPresentationCodec.Capture` берёт
     его из `VisionSystem.CurrentViewer`. В онлайне зритель машины — локальный игрок, поэтому хост при снимке
     начала чужого хода получил бы невалидный сейв уже на самопроверке. Решение: параметр перспективы,
     **не** смена зрителя: `MatchPresentationCodec.Capture(..., PlayerSetupData perspective = null)` —
     `CurrentViewerId = perspective?.PlayerId ?? vision.CurrentViewerId`, и `includePlayer` для перспективы;
     `MatchSaveCodec.Capture(..., PlayerSetupData perspective = null)` передаёт его. Онлайн всегда передаёт
     **текущего игрока**. Видимость всех людей в снимок и так входит (`vision.Players`). Офлайн — null (как сейчас).
     Тест самопроверки: хост-зритель A, текущий B → `Capture(perspective: B)` → `Decode` + `Validate` без ошибок.
   - Тест: хеш `MatchSaveSchema.Hash` до/после этапа одинаков (записать оба значения в отчёт).
3. **Переписать `ResumeGame`**: `ResumeGame(GameTurnState state, SnapshotPhase phase = SnapshotPhase.Settled,
   bool mayAct = true)`. `mayAct` — **право действовать**, его даёт только мост: `true` офлайн; онлайн —
   `true` лишь когда снимок пришёл как `LeaseGranted` этой машине (клиент) или это собственный ход хоста.
   Совпадение `PlayerId` текущего игрока с локальным права **не** даёт (например, `CanonUpdate` после
   переподключения, где текущий — сам игрок, без аренды → наблюдатель до `LeaseGranted`).
   - Вынести из `BeginPlayerTurn` блок «человек: `Phase = AwaitingConfirmation`, скрыть отладку, лямбда
     `confirm`, шторка хотсита или `popupPanel.ShowForHuman`» в метод `PresentHumanTurnStart(PlayerSetupData)`
     и вызывать его из `BeginPlayerTurn` (поведение то же).
   - Новые правила в конце `ResumeGame`:
     | Режим | Текущий игрок | Действие |
     |---|---|---|
     | офлайн | — | как сейчас (включая `ResumeSeatAfterLoad`) |
     | онлайн, Settled, `mayAct` | локальный | как сейчас (`TurnConfirmed = true`, `Phase = Ready`) |
     | онлайн, AwaitingConfirmation, `mayAct` | локальный | `TurnConfirmed = false`, `PresentHumanTurnStart(current)` → обычный `OnTurnConfirmed` |
     | онлайн, любая фаза, `!mayAct` | любой (включая локального) | наблюдатель: `TurnConfirmed = false`, `Phase = ExternalTurn`, `popupPanel.ShowForOther(current)` |
     | онлайн, `mayAct`, текущий не локальный | — | ошибка моста (не должно случаться) → лог + наблюдатель |
   - Онлайн: `VisionSystem.CurrentViewer = NetMatchContext.LocalPlayer` (никогда не текущий игрок и
     никогда `null`); `LocalSeat` — неявно локальный (S05). Восстановление ставит зрителя из
     `CurrentViewerId` снимка (`VisionSystem.Restore`) — `ResumeGame` переопределяет его локальным игроком.
     **Проверить и при необходимости параметризовать**: для какого зрителя `RestorePresentation`
     (`MatchFileRestoreSource.RestorePresentation` → `HexSelectionController.Persistence`, `MapObjectVisual*`)
     перепривязывает «последнее увиденное» — если для `CurrentViewerId` снимка, то после смены зрителя на
     локального визуалы обязаны перестроиться для него (тот же метод, что при смене зрителя в хотсите).
     Проверка на три машины (A хост, B арендатор, C): один и тот же снимок даёт три разных картины — каждый
     в своём тумане, управление только у B.
   - Проверить: в `ValidateHumanTurn` текущий может быть `RemoteHuman` (он `IsHuman`) — да.
4. `GameSession.TryPrepareRestore(source, config, out error, SnapshotPhase phase = Settled, bool mayAct = true)`
   сохраняет `PendingResumePhase` и `PendingResumeMayAct`; `MatchRestoreCoordinator.RestorePending` передаёт их в
   `turns.ResumeGame`. Сброс — вместе с `PendingRestore`.
5. `Multiplayer/MatchSnapshotService.cs`:
   - `MatchSnapshotEnvelope Capture(SnapshotPhase phase)` — находит сцену (`GameTurnController`,
     `HexSelectionController`, `HexMap`, `GameConfig` — так же, как `MatchSaveApplication.ForScene`),
     `MatchSaveCodec.Capture(..., phase, perspective: текущий игрок)`, sha256, schemaHash,
     `perspectivePlayerId`; **`canonSeq = 0`**. Номер присваивает только хост методом
     `PublishCanon(envelope)` (`canonSeq = ++lastPublished`) при рассылке `CanonUpdate`/`LeaseGranted`.
     Клиент никогда не нумерует снимки.
   - `bool TryAccept(envelope, out IMatchRestoreSource source, out string error)` — проверки Protocol.md §5
     по порядку; `MatchSaveCodec.Decode`; `OnlineControlMapper.Apply(source.Players)`.
   - `ApplyByReload(source, phase, mayAct)`: `GameSession.TryPrepareRestore(source, config, out err, phase)`
     (+ `mayAct` в `PendingResume…`) → `SceneLoadCurtain.LoadScene(SceneNames.Game, …)`. Ошибка → `CanonRequest`
     хосту, лог, сообщение. Источник восстановления одноразовый (`MatchRestoreCoordinator` «consumes the source
     once») — повтор всегда заново декодирует сохранённые байты конверта, а не переиспользует `source`.
   - Хранит последний применённый `canonSeq` и сам последний канон (хост: для переподключения S18).
6. Сообщения `CanonUpdate`, `CanonRequest` (Protocol.md §3.4). **Публикация канона отделена от показа хода.**
   `PresentHumanTurnStart` вызывается и из `BeginPlayerTurn`, и из `ResumeGame`; во время `ResumeGame` ещё
   активен `PendingRestore` (`MatchRestoreCoordinator.RestorePending` вызывает `ResumeGame` **до**
   `GameSession.CompleteRestore`/`MarkRunning`), поэтому условие `Restoring` в `ReadSaveConditions` запрещает захват.
   Поэтому публикация живёт в двух других точках, обе через интерфейс `ITurnAuthority`
   (`Turns/ITurnAuthority.cs`, реализация в мосте; офлайн — null; никаких прямых ссылок `Turns` → `Multiplayer`):
   - `void OnHumanTurnStarting(PlayerSetupData player)` — вызывается только из `BeginPlayerTurn` (свежее начало
     хода), после `Phase = AwaitingConfirmation` и **до** `PresentHumanTurnStart` (попап создаёт `MatchDecision`,
     и `BlockingDecision` запретил бы снимок). Хост: для своего человека — `Capture(AwaitingConfirmation)` →
     `CanonUpdate` всем (для удалённого — выдача аренды, S11). Тест условия — в `MatchSaveEligibilityTests`.
   - `void OnRestoreCompleted(SnapshotPhase phase)` — вызывается `MatchRestoreCoordinator` **после**
     `GameSession.CompleteRestore` и `MarkRunning` (единственная точка после полного восстановления; S12 использует
     её же). Здесь мост выполняет отложенные действия: публикация восстановленного канона (продолжение MP-сейва —
     переотправить его байты с новым номером, а не снимать заново), продолжение принятого хода (S11), выполнение
     `resumeAction` и замены на AI (S19).
   Клиент: принять → применить перезагрузкой.
7. Клиент, ожидающий первый канон после расстановки (S09 шаг 7), применяет его тем же путём.
8. Перезагрузка не должна запускать интро и «новый матч»: проверить, что путь `PendingRestore` в
   `CitadelSetupController` (`.Restore.cs`) обходит расстановку и интро (как загрузка сейва), и что
   `NetMatchContext` и сессия переживают смену сцены (`DontDestroyOnLoad` у `MultiplayerServices`;
   `GameSession.ClearMatch` при **перезагрузке ради канона** не должен вызывать `NetMatchContext.End` —
   развести: `End` только при выходе из онлайн-матча).

## Тесты
- `MatchSaveEligibilityTests`: фаза AwaitingConfirmation — разрешена в состоянии «шторка/попап до
  подтверждения», запрещена в бою/движении; Settled — как раньше.
- `SnapshotEnvelopeTests`: круговой проход; неверный matchId/schemaHash/sha256/старый seq → отказ;
  `perspectivePlayerId` ≠ текущему в декодированном снимке → отказ.
- (S11 добавит режим проверки `MatchSaveValidation.FinalTurnSubmission` в `Capture`/`Decode`/`ValidateData` —
  этот этап его не вводит; все вызовы S10 — режим по умолчанию.)
- `SnapshotPerspectiveTests`: зритель машины A, текущий B → `Capture(perspective: B)` проходит `Decode` + `Validate`;
  без параметра (перспектива A) — `Validate` бросает (подтверждение причины параметра).
- `MatchSnapshotRoundTripTests` (EditMode, если нужен движок — `Extended`): сцена-фикстура как в
  существующих `MatchSave*` тестах → Capture(AwaitingConfirmation) → Decode → Validate без ошибок;
  два человека, текущий — второй (Remote).
- `ResumeGameOnlineTests` (если существующие фикстуры `ResumeGame` позволяют): таблица шага 3, в т.ч.
  «текущий = локальный, `mayAct = false`» → наблюдатель, ввод заблокирован.
- Хеш схемы не изменился.

## Ручная проверка (владелец)
Dev: хост + клиент, хост ходит первым → у клиента сцена перезагружается, видна карта в **его** тумане,
баннер «Current turn: <хост>», управление заблокировано. Одиночная игра: сохранение/загрузка как раньше.
