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
   - Тест: хеш `MatchSaveSchema.Hash` до/после этапа одинаков (записать оба значения в отчёт).
3. **Переписать `ResumeGame`**: `ResumeGame(GameTurnState state, SnapshotPhase phase = SnapshotPhase.Settled)`.
   - Вынести из `BeginPlayerTurn` блок «человек: `Phase = AwaitingConfirmation`, скрыть отладку, лямбда
     `confirm`, шторка хотсита или `popupPanel.ShowForHuman`» в метод `PresentHumanTurnStart(PlayerSetupData)`
     и вызывать его из `BeginPlayerTurn` (поведение то же).
   - Новые правила в конце `ResumeGame`:
     | Режим | Текущий игрок | Действие |
     |---|---|---|
     | офлайн | — | как сейчас (включая `ResumeSeatAfterLoad`) |
     | онлайн, Settled | локальный | как сейчас (`TurnConfirmed = true`, `Phase = Ready`) |
     | онлайн, Settled | удалённый | `TurnConfirmed = false`, `Phase = ExternalTurn`, `popupPanel.ShowForOther(current)` |
     | онлайн, AwaitingConfirmation | локальный | `TurnConfirmed = false`, `PresentHumanTurnStart(current)` → обычный `OnTurnConfirmed` |
     | онлайн, AwaitingConfirmation | удалённый | как «Settled, удалённый» |
   - Онлайн: `VisionSystem.CurrentViewer = NetMatchContext.LocalPlayer` (никогда не текущий игрок и
     никогда `null`); `LocalSeat` — неявно локальный (S05).
   - Проверить: в `ValidateHumanTurn` текущий может быть `RemoteHuman` (он `IsHuman`) — да.
4. `GameSession.TryPrepareRestore(source, config, out error, SnapshotPhase phase = Settled)` сохраняет
   `PendingResumePhase`; `MatchRestoreCoordinator.RestorePending` передаёт его в `turns.ResumeGame`.
   Сброс — вместе с `PendingRestore`.
5. `Multiplayer/MatchSnapshotService.cs`:
   - `MatchSnapshotEnvelope Capture(SnapshotPhase phase)` — находит сцену (`GameTurnController`,
     `HexSelectionController`, `HexMap`, `GameConfig` — так же, как `MatchSaveApplication.ForScene`),
     `MatchSaveCodec.Capture(..., phase)`, `canonSeq = ++last`, sha256, schemaHash.
   - `bool TryAccept(envelope, out IMatchRestoreSource source, out string error)` — проверки Protocol.md §5
     по порядку; `MatchSaveCodec.Decode`; `OnlineControlMapper.Apply(source.Players)`.
   - `ApplyByReload(source, phase)`: `GameSession.TryPrepareRestore(source, config, out err, phase)` →
     `SceneLoadCurtain.LoadScene(SceneNames.Game, …)`. Ошибка → `CanonRequest` хосту, лог, сообщение.
   - Хранит последний применённый `canonSeq` и сам последний канон (хост: для переподключения S18).
6. Сообщения `CanonUpdate`, `CanonRequest` (Protocol.md §3.4). Хост: в `PresentHumanTurnStart`
   для **своего** локального человека (онлайн) — `Capture(AwaitingConfirmation)` → `CanonUpdate` всем.
   **Порядок важен:** снимок снимается после `Phase = AwaitingConfirmation`, но **до**
   `popupPanel.ShowForHuman` — попап создаёт `MatchDecision`, и `BlockingDecision`
   (`popupPanel.HasPendingDecision`) запретил бы снимок. Тест на это условие — в `MatchSaveEligibilityTests`.
   Хук — через интерфейс `ITurnAuthority` (`Turns/ITurnAuthority.cs`, реализация в мосте; офлайн — null):
   `void OnHumanTurnPresented(PlayerSetupData player)`. Никаких прямых ссылок `Turns` → `Multiplayer`.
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
- `SnapshotEnvelopeTests`: круговой проход; неверный matchId/schemaHash/sha256/старый seq → отказ.
- `MatchSnapshotRoundTripTests` (EditMode, если нужен движок — `Extended`): сцена-фикстура как в
  существующих `MatchSave*` тестах → Capture(AwaitingConfirmation) → Decode → Validate без ошибок;
  два человека, текущий — второй (Remote).
- `ResumeGameOnlineTests` (если существующие фикстуры `ResumeGame` позволяют): таблица шага 3.
- Хеш схемы не изменился.

## Ручная проверка (владелец)
Dev: хост + клиент, хост ходит первым → у клиента сцена перезагружается, видна карта в **его** тумане,
баннер «Current turn: <хост>», управление заблокировано. Одиночная игра: сохранение/загрузка как раньше.
