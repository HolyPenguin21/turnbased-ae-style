# S10a — Снимок канона: фазы, перспектива, конверт, приём

| Поле | Значение |
|---|---|
| Цель | снять снимок матча в фазах `Settled`/`AwaitingConfirmation` с перспективой текущего игрока, упаковать в конверт и проверить на приёме — на существующем коде сохранения |
| Зависит от | S09 |
| Масштаб | изменение архитектуры (сохранение) |
| Объём | ~4 новых файла, ~5 изменённых, ~500 строк + тесты |
| Офлайн-поведение | не меняется (новые параметры со значениями по умолчанию; формат сейва и `MatchSaveSchema.Hash` те же) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Saves/MatchSaveCodec.cs` | `Capture` (75–105: самопроверка `Decode`), `Decode` (107–126), `ValidateData` (163–221: `CurrentViewerId == current` 186–188, «living < 2» 201–203) |
| `Saves/MatchPresentationCodec.cs:16–40` | `Capture`: `CurrentViewerId = vision.CurrentViewerId` |
| `Saves/MatchFileRestoreSource.cs` | конструктор вызывает `ValidateData` |
| `Setup/MatchSaveEligibility.cs` | `MatchSaveConditions`, `UnavailableReason` |
| `Turns/GameTurnController.Persistence.cs` | `CanSaveMatch`, `ReadSaveConditions`, `CaptureTurnState` |
| `UI/Popups/PopupPanelUI.cs:74–81` | `ShowForHuman` создаёт `MatchDecision` → `HasPendingDecision` |
| `Editor/Tests/Core/MatchSaveIntegrationTests.cs` | фикстура полного матча |
| `Protocol.md` §5 | конверт и проверки |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Turns/SnapshotPhase.cs` | `enum SnapshotPhase { Settled = 0, AwaitingConfirmation = 1 }` |
| `Assets/Scripts/Saves/MatchSaveValidation.cs` | `enum MatchSaveValidation { Settled, FinalTurnSubmission }` — режим проверки снимка; правило для `FinalTurnSubmission` добавит S11b, здесь — только протаскивание параметра |
| `Assets/Scripts/Net/Core/Messages/CanonMessages.cs` | `SnapshotEnvelopeDto` + сообщения `Messages.md` §3.4 (регистрация) |
| `Assets/Scripts/Multiplayer/MatchSnapshotService.cs` | захват, упаковка, приём (без применения — S10b) |
| `Assets/Editor/Tests/Core/MatchSaveTestWorld.cs` | общие помощники, вынесенные из `MatchSaveIntegrationTests` (если нужны двум файлам) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Setup/MatchSaveEligibility.cs` | поле `AwaitingConfirmation`; параметр фазы в `UnavailableReason` |
| `Turns/GameTurnController.Persistence.cs` | `ReadSaveConditions` (новое поле), `CanSaveMatch(out, phase)`, `CaptureTurnState(phase)` |
| `Saves/MatchSaveCodec.cs` | `Capture(..., SnapshotPhase phase = Settled, PlayerSetupData perspective = null)` |
| `Saves/MatchPresentationCodec.cs` | `Capture(..., PlayerSetupData perspective = null)` |
### Запрещено трогать
Форму данных сейва (`MatchSaveData`, `GameTurnState`, `MatchPresentationData`), `ResumeGame` (S10b), сцены.

## 3. Контракты (C#)
```csharp
namespace Game.Setup
{
    public struct MatchSaveConditions
    {
        public bool HasMatch, HumanTurn, TurnConfirmed, AwaitingConfirmation;   // + AwaitingConfirmation
        public bool GameOver, Restoring, Combat, Moving, Production, BlockingDecision, CardOperation;
    }
    public static class MatchSaveEligibility
    {
        public static string UnavailableReason(MatchSaveConditions s, Game.Turns.SnapshotPhase phase = Game.Turns.SnapshotPhase.Settled);
    }
}
namespace Game.Multiplayer
{
    public sealed class MatchSnapshotEnvelope       // игровая сторона SnapshotEnvelopeDto
    {
        public string MatchId; public long CanonSeq; public Game.Turns.SnapshotPhase Phase;
        public string PerspectivePlayerId, LeaseHolderPlayerId, SchemaHash; public byte[] Sha256, SaveBytes;
        public Game.Net.SnapshotEnvelopeDto ToDto(); public static MatchSnapshotEnvelope FromDto(Game.Net.SnapshotEnvelopeDto d);
    }

    public static class MatchSnapshotService
    {
        public static long LastAppliedCanonSeq { get; }                // 0 = ещё ничего
        // Снимок в текущей сцене (canonSeq = 0; номер даёт только хост в PublishCanon, S10b)
        public static MatchSnapshotEnvelope Capture(Game.Turns.SnapshotPhase phase, string leaseHolderPlayerId);
        public enum AcceptResult { Accepted, IgnoredDuplicate, Rejected }
        // Проверки Protocol.md §5 по порядку; при Accepted — декодированный источник с уже применённым OnlineControlMapper.
        // hostRollback = true — явный откат мира хоста к его же канону (S10b RestoreHostCanon): фильтр дубликатов
        // (первая проверка шага 6) пропускается, все остальные проверки те же. Входящие снимки — всегда false.
        public static AcceptResult TryAccept(MatchSnapshotEnvelope e, Game.Saves.MatchSaveValidation validation,
            out Game.Setup.IMatchRestoreSource source, out string error, bool hostRollback = false);
    }
}
```

### Уточнения плана (ответ владельца 2026-12-02, до начала шагов)
- **Settled запрещает и `AwaitingConfirmation`:** существующий `MatchRestorePreparationTests.SavePolicyAllowsSettledTurnButRejectsEachPendingOperation`
  переворачивает каждое bool-поле `MatchSaveConditions` от готового состояния и ждёт запрета для `Settled`. Новое поле
  `AwaitingConfirmation` тоже должно его давать: `phase == Settled && (!TurnConfirmed || AwaitingConfirmation)` → та же причина
  «Confirm your turn…». В игре флаги взаимоисключающие (`Phase == Ready` против `Phase == AwaitingConfirmation`), офлайн не
  меняется; тест не трогается.
- Номера строк §1 (`MatchSaveCodec`) сверены с master 6f8dd708.

### Уточнения реализации (S10a, 2026-12-02) — дополняют контракт, не меняют его
- **Сцена и конфигурация:** публичный `Capture(phase, leaseHolder)` снимает через `MatchSaveApplication.CaptureScene` —
  тот же поиск владельцев сцены, что у `ForScene` (один на оба пути); `GameConfig` — `GameTurnController.SaveConfiguration`
  (глобального доступа к конфигурации нет), его же берёт `TryAccept`. Рядом — `internal` перегрузки с явными владельцами/конфигурацией (тесты: объекты фикстуры неактивны, поиск их не
  видит; S10b может передавать свою конфигурацию). Нет сцены — `Capture` бросает `InvalidOperationException`, `TryAccept`
  отвечает `Rejected` («No game configuration…»).
- **`TryAccept` сверх шага 6** (порядок шагов тот же): `null`-конверт, `!NetMatchContext.IsOnline`, пустые `SaveBytes`/`Sha256`,
  нет конфигурации → `Rejected` с текстом в `error`. Фильтр дубликатов — строго `CanonSeq <= LastAppliedCanonSeq`: сданный ход
  хост применяет уже с зарезервированным номером (S11a шаг «e = m.Envelope с CanonSeq = ReserveCanonSeq()»).
- **`LastAppliedCanonSeq`** — `{ get; private set; }`; в S10a его никто не меняет (S10b: `EndApply`, `ResetSession` из
  `NetMatchContext.End`). Запись `MatchStateInventory` → `Wiring` без `Reset` (как велит S05 для S10b). Тесты ставят номер
  отражением, не через игровой код.
- **`MatchSnapshotEnvelope`** живёт в `MatchSnapshotService.cs` (новых файлов сверх §2 нет). `CanonMessages.cs` содержит и
  перечисления `SnapshotPhaseByte`, `LeaseRejectReason`, `LeaseRevokeReason` (Messages.md §2, как `AbortReason` в S09).
  Лимиты чтения — общие помощники `SessionWire.ReadId` (id и `SchemaHash` ≤ 64 символов) и `ReadHash` (≤ 64 байт), которыми
  после перепроверки читают и сообщения S09 (`SetupWire` и `LobbyWire.MaxId/MaxHash` убраны); `SaveBytes` — общий
  `NetProtocol.MaxBytes`, перечисления — `SessionWire.ReadEnum`. Хеш конверта — `MatchSaveCodec.Sha256(byte[])` (им же
  считает хеш раскладки `OnlineSetupAuthority`).
- **`MatchSaveTestWorld`** — абстрактный базовый класс с фикстурой `MatchSaveIntegrationTests` (рефактор отдельным коммитом,
  члены `private` → `protected`; `store` — `private protected`, тип `MatchSaveStore` internal); после перепроверки его общее
  ядро с `MatchRestoreIntegrationTests` (сцена, конфигурация, каталоги, коллекция, помощники) — `NativeMatchTestWorld` с
  крючками `ActivateIsolatedScene`/`BuildWorld`/`ReleaseWorld`; + помощник
  `AddLocalViewerForRemoteTurn()`: локальный человек `host` — зритель, ход удалённого `human` (раунд 7, порядок ai, host, human).
- **Тесты сверх §5:** `MatchSaveEligibilityTests.SettledTurnIsNotATurnStart`, `CanonMessagesTests` (3: конверт, аренда,
  отказ на длинах/фазе). `MatchSaveSchemaHashUnchangedTest.HashIsThePinnedOne` — значение снято на 6f8dd708 до правок.

## 4. Шаги
1. **`MatchSaveConditions.AwaitingConfirmation`** — в `ReadSaveConditions`:
   `AwaitingConfirmation = Phase == StrategicTurnPhase.AwaitingConfirmation && !TurnConfirmed && !_turnConfirmationInProgress`.
2. **`UnavailableReason(s, phase)`:**
   Было:
   ```csharp
   if (!state.TurnConfirmed) return "Confirm your turn and wait for its opening actions.";
   ```
   Стало:
   ```csharp
   if (phase == SnapshotPhase.Settled && (!state.TurnConfirmed || state.AwaitingConfirmation)) return "Confirm your turn and wait for its opening actions.";
   if (phase == SnapshotPhase.AwaitingConfirmation && !state.AwaitingConfirmation) return "The turn has not reached its start.";
   ```
   (`|| state.AwaitingConfirmation` — ответ владельца 2026-12-02, см. «Уточнения плана».)
   Все остальные запреты (`GameOver`, `Restoring`, `Combat`, `Moving`, `Production`, `BlockingDecision`, `CardOperation`) — те же для обеих фаз.
3. **`CanSaveMatch(out string reason, SnapshotPhase phase = Settled)`** и **`CaptureTurnState(SnapshotPhase phase = Settled)`** —
   протащить параметр в `UnavailableReason`. `CaptureTurnState` строит тот же `GameTurnState` (форма та же).
4. **Перспектива снимка.** `MatchPresentationCodec.Capture(..., PlayerSetupData perspective = null)`:
   Было:
   ```csharp
   if (VisionSystem.CurrentViewer != null) includePlayer?.Invoke(VisionSystem.CurrentViewer);
   ...
   result.CurrentViewerId = vision.CurrentViewerId;
   ```
   Стало:
   ```csharp
   var viewerForSave = perspective ?? VisionSystem.CurrentViewer;
   if (viewerForSave != null) includePlayer?.Invoke(viewerForSave);
   ...
   result.CurrentViewerId = perspective != null ? perspective.PlayerId : vision.CurrentViewerId;
   ```
   `MatchSaveCodec.Capture(GameConfig, HexMap, GameTurnController, HexSelectionController, SnapshotPhase phase = Settled,
   PlayerSetupData perspective = null, MatchSaveValidation validation = MatchSaveValidation.Settled)`:
   `turns.CanSaveMatch(out reason, phase)` (оба вызова), `turns.CaptureTurnState(phase)`,
   `MatchPresentationCodec.Capture(..., perspective)`, самопроверка `Decode(bytes, config, validation)`.
   `VisionSystem.CurrentViewer` **не меняется**.
   **Режим проверки протаскивается через весь путь декодирования** (каждое декодирование снимка получает режим явно):
   `MatchSaveCodec.Decode(byte[] bytes, GameConfig config, MatchSaveValidation validation = Settled)` →
   `new MatchFileRestoreSource(data, config, validation)` → `MatchSaveCodec.ValidateData(data, config, validation)`
   (проверка идёт в конструкторе источника; `GameSession.ValidateRestore` её не повторяет). В этом этапе `ValidateData`
   параметр только принимает; правило для `FinalTurnSubmission` — S11b. Все существующие вызовы — режим по умолчанию.
5. **`MatchSnapshotService.Capture(phase, leaseHolder)`:** сцену находит так же, как `MatchSaveApplication.ForScene`
   (`GameConfig`, `HexMap`, `GameTurnController`, `HexSelectionController`):
   ```csharp
   var current = turns.CurrentPlayer;
   byte[] bytes = MatchSaveCodec.Capture(config, map, turns, selection, phase, perspective: current);
   return new MatchSnapshotEnvelope { MatchId = GameSession.MatchId, CanonSeq = 0, Phase = phase,
       PerspectivePlayerId = current.PlayerId, LeaseHolderPlayerId = leaseHolder, SchemaHash = MatchSaveSchema.Hash,
       Sha256 = Sha256(bytes), SaveBytes = bytes };
   ```
6. **`TryAccept`** (порядок — Protocol.md §5):
   ```text
   if !hostRollback && e.CanonSeq <= LastAppliedCanonSeq → IgnoredDuplicate (без CanonRequest)
   if e.MatchId != NetMatchContext.MatchId → Rejected
   if e.SchemaHash != MatchSaveSchema.Hash → Rejected   // строго текущий; LegacyV2Hash — только офлайн-файлы (Protocol.md §2)
   if Sha256(e.SaveBytes) != e.Sha256 → Rejected
   try source = MatchSaveCodec.Decode(e.SaveBytes, config, validation) catch → Rejected
   if source.MatchId != e.MatchId || source.Turn.CurrentPlayerId != e.PerspectivePlayerId → Rejected
   OnlineControlMapper.Apply(source.Players, NetMatchContext.LocalPlayerId)
   → Accepted   (LastAppliedCanonSeq обновляет S10b после успешного применения)
   ```
   Для `TurnSubmitted` (canonSeq = 0) на хосте проверка номера не выполняется — её заменяет аренда (S11a).
7. **Сообщения `Messages.md` §3.4** — объявить и зарегистрировать все (применение — S10b/S11a).

## 5. Тесты (`Assets/Editor/Tests/Core/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `MatchSaveEligibilityTests.AwaitingPhaseAllowedBeforeConfirm` | условия: `AwaitingConfirmation = true`, `TurnConfirmed = false` → Settled: причина; AwaitingConfirmation: null |
| `…AwaitingPhaseBlockedInCombat` | + `Combat = true` → причина в обеих фазах |
| `…PopupDecisionBlocks` | `BlockingDecision = true` (попап «Your turn» показан) → AwaitingConfirmation запрещён (поэтому снимок снимается до попапа, S10b) |
| `SnapshotPerspectiveTests.ForeignPerspectivePasses` | фикстура `MatchSaveIntegrationTests`: зритель машины A, текущий B → `Capture(perspective: B)` → `Decode` без ошибок |
| `…OwnPerspectiveFails` | то же без параметра (перспектива A) → `Decode` бросает «perspective … mismatched» |
| `SnapshotEnvelopeTests.DuplicateIgnored` | `LastApplied = 5`, конверт seq 5 → `IgnoredDuplicate` |
| `…HostRollbackSkipsDuplicateFilter` | `LastApplied = 5`, верный конверт seq 5, `hostRollback: true` → `Accepted`; тот же конверт с `hostRollback: false` → `IgnoredDuplicate` |
| `…HostRollbackStillChecksHash` | `hostRollback: true`, неверный sha256 → `Rejected` |
| `…WrongMatchOrHashRejected` | неверный matchId / schemaHash / sha256 → `Rejected` |
| `…PerspectiveMismatchRejected` | `PerspectivePlayerId` ≠ текущему в снимке → `Rejected` |
| `MatchSaveSchemaHashUnchangedTest` | значение `MatchSaveSchema.Hash` = зафиксированному в тесте до правок |

Образец:
```csharp
[Test] public void AwaitingPhaseAllowedBeforeConfirm()
{
    var s = new MatchSaveConditions { HasMatch = true, HumanTurn = true, TurnConfirmed = false, AwaitingConfirmation = true };
    Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.Settled), Is.Not.Null);
    Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.AwaitingConfirmation), Is.Null);
}
```

## 6. Ожидаемый результат
Снимок любой фазы снимается и проверяется; офлайн-сохранение работает как раньше.

## 7. Критерии приёмки
- [x] Хеш схемы не изменился (тест). - [x] Офлайн `MatchSave*`, `MatchRestore*`, `MatchWorldCodec*`, `MatchPresentationCodec*` зелёные.
- [x] `VisionSystem.CurrentViewer` не присваивается в новом коде.

## 8. Ручная проверка
Офлайн: сохранение/загрузка как раньше.

## 9. Стоп-условия
Тест хеша схемы красный → стоп (форма данных затронута).

## 10. Не делать
Менять `CurrentViewer` ради снимка; добавлять поля в `GameTurnState`; применять снимки (S10b).

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
