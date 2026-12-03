# S11a — Аренда хода: выдача, сдача, принятие

| Поле | Значение |
|---|---|
| Цель | хост выдаёт клиенту аренду хода (канон `AwaitingConfirmation`), клиент играет ход у себя и сдаёт `Settled`-снимок, хост принимает его одной идемпотентной операцией и продолжает матч тем же `AdvanceToNextPlayer` |
| Зависит от | S10b |
| Масштаб | изменение архитектуры хода |
| Объём | ~3 новых файла, ~8 изменённых, ~900 строк + тесты |
| Офлайн-поведение | не меняется (новый предикат даёт офлайн тот же результат, что `IsHuman`) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | `BeginPlayerTurn` (~760–805: `NotSupportedException` для Remote, `CurrentViewer = player`), `OnEndTurnClicked`, `AdvanceToNextPlayer` |
| результат S10a/S10b | `MatchSnapshotService`, `ITurnAuthority`, `PresentHumanTurnStart`, `ResumeGame(…, mayAct)` |
| `Protocol.md` §3.4 «Завершение аренды» п. 1–4 | порядок `Applying → Accepted → Completed`, идемпотентность |
| места развилок «решает человек» — таблица шага 1 | |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/TurnLeaseRules.cs` | чистые проверки сдачи хода |
| `Assets/Scripts/Multiplayer/LeaseJournal.cs` | журнал аренд и отправок |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Players/PlayerControl.cs` | `PlayerControlRules.IsDecidedHere` |
| файлы из таблицы шага 1 (только строки с категорией «Д») | `Owner.IsHuman` → `PlayerControlRules.IsDecidedHere(Owner)` |
| `Turns/ITurnAuthority.cs` | `BeginRemoteTurn`, `TrySubmitLocalTurn`, `OnTurnStarted` |
| `Turns/GameTurnController.cs` | ветка `RemoteHuman`, зритель онлайн, `OnEndTurnClicked`, `ConcludeRemoteTurn` |
| `Multiplayer/OnlineTurnCoordinator.cs` | аренда, сдача, принятие |
### Запрещено трогать
Итог выбывания и финальная сдача (S11b), чат/меню в матче (S11c), бой и испытания по сети (S15a–S17b), сейвы (S19).

## 3. Контракты (C#)
```csharp
namespace Game.Players
{
    public static class PlayerControlRules
    {
        // A person at THIS machine decides for the owner (single player, every hotseat human, the local online player).
        // RemoteHuman is decided elsewhere (until S13b/S15b/S17b — by the AI policy); AI by its policy.
        public static bool IsDecidedHere(PlayerSetupData owner) => owner != null && owner.Control == PlayerControl.LocalHuman;
    }
}
namespace Game.Turns
{
    public interface ITurnAuthority
    {
        void OnHumanTurnStarting(Game.Players.PlayerSetupData player);           // S10b
        void OnRestoreCompleted(SnapshotPhase phase);                            // S10b
        void OnTurnStarted(Game.Players.PlayerSetupData player);                 // любой ход (человек/AI/нейтралы=null)
        bool TrySubmitLocalTurn(Game.Players.PlayerSetupData player, out string reason); // клиент; хост → false без reason
    }
}
namespace Game.Multiplayer
{
    public enum SubmissionState { Applying, Accepted, Completed, Rejected }
    public sealed class LeaseRecord
    {
        public string LeaseId, PlayerId; public long BaseCanonSeq; public MatchSnapshotEnvelope StartCanon;
        public int Round, CurrentPlayerIndex; public string[] PlayerOrder; public byte[] LayoutHash;
        public string[] EliminatedBefore;          // выбывшие в каноне начала хода (S11b)
    }
    public sealed class LeaseJournal
    {
        public LeaseRecord Active { get; }
        public LeaseRecord Grant(LeaseRecord r);
        public bool TryGetSubmission(string leaseId, string submissionId, out SubmissionState state, out Game.Net.INetMessage answer);
        public void SetSubmission(string leaseId, string submissionId, SubmissionState state, Game.Net.INetMessage answer);
        // Снимает только Active (если это она). Записи отправок НЕ удаляются до конца матча: повтор TurnSubmitted после
        // закрытия аренды (обрыв, ветка B) получает прежний ответ, в том числе после финальной сдачи (S11b).
        public void Close(string leaseId);
    }
    // Что хост делает после ближайшего OnRestoreCompleted, запущенного им самим. Одно поле, null = ничего (восстановление
    // по входящему снимку или первая загрузка). Хранит только PlayerId — объекты игроков после восстановления новые.
    public enum HostRestoreKind { AcceptSubmission, Regrant, SkipTurn /* S18a */, ReplaceWithAi /* S18b */ }
    public sealed class HostRestoreContext
    {
        public HostRestoreKind Kind; public string PlayerId;
        public LeaseRecord Lease; public Game.Net.TurnSubmitted Msg; public MatchSnapshotEnvelope Envelope;   // AcceptSubmission
        public Game.Saves.MatchSaveValidation Validation;                                                      // AcceptSubmission
    }
    public static class TurnLeaseRules
    {
        // Проверки Protocol.md §3.4 п. 2 по уже декодированному снимку. reason == null → принять.
        public static Game.Net.LeaseRejectReason? Validate(LeaseRecord lease, Game.Net.TurnSubmitted msg, Game.Net.NetPeerId sender,
            Game.Net.NetPeerId leaseHolderPeer, Game.Setup.IMatchRestoreSource decoded, byte[] decodedLayoutHash);
    }
}
```
`GameTurnController` (добавить):
```csharp
// Итог хода, сданного удалённым игроком (S11b дополнит выбывание); false — матч окончен.
internal bool ConcludeRemoteTurn(PlayerSetupData player, IReadOnlyCollection<string> eliminatedBefore);
internal void AdvanceAfterRemoteTurn() => AdvanceToNextPlayer();
```

### Уточнения плана (ответы владельца 2026-12-03, до начала шагов)
- **Шаг 1:** повторный поиск нашёл две развилки вне таблицы — `Map/ArmyMovementOperation.Effects.cs:112` (`mandatoryExplore`:
  AI обязан исследовать событие) и `Map/HumanVisualMemory.cs:42` (`Tracks`: память последнего виденного у людей). Обе —
  правила «человек ли это», категория «О», не трогаются; добавлены в таблицу. Номера строк таблицы сверены с master db6f01af.
- **Шаг 3:** `OnTurnStarted` вызывается после выдачи аренды (в ветке человека — после `OnHumanTurnStarting`), иначе
  `TurnStarted.LeaseId` был бы всегда пустым.
- **Шаг 6, проверка сдачи — `MatchSnapshotService.TryAccept`, а не голый `Decode`:** `ApplyByReload` начинает с `TryAccept`
  (схема, sha256, `matchId` конверта), и его отказ для входящего снимка только пишет лог — `OnRestoreFailed` не наступает, сдача
  навсегда осталась бы в `Applying`. Поэтому сдача проверяется тем же `TryAccept` (с режимом `validation`) **до** записи
  `Applying`, а номер резервируется **перед** этой проверкой (после отсева устаревших/чужих отправок): фильтр дубликатов его
  пропускает; при отказе номер пропускается (пропуски — норма, Protocol §5). `LastPublished` по-прежнему меняется только
  в `OnRestoreCompleted`. Отказ `TryAccept` → `DecodeFailed`.

### Уточнения реализации (S11a, 2026-12-03) — дополняют контракт, не меняют его
- **`IsDecidedHere`** = `owner != null && owner.IsLocalHuman` (существующее свойство `PlayerSetupData`; правило с именем
  понятия, без второй проверки `Control`).
- **Снимки координатора — `internal interface IMatchSnapshots`** (`Capture`, `Check` = `TryAccept`, `Apply` = `ApplyByReload`,
  `RestoreHostCanon`) в `OnlineTurnCoordinator.cs`; реализация матча `SceneMatchSnapshots` — единственное место, где
  координатор доходит до `ApplyByReload`/`RestoreHostCanon`. Тесты подают `FakeMatchSnapshots` (`OnlineTurnTestKit.cs`:
  фильтр дубликатов S10a и `BeginApply` S10b по флагу `TracksApply`). Прежний параметр-делегат применения (S10b) заменён им;
  `ClientRestoreFailureTests` переведены на него. S12 переключает `SceneMatchSnapshots.Apply` на выбор «на месте / перезагрузкой».
- **Данные аренды берутся из самого канона начала хода:** `GrantLease(playerId, e)` декодирует только что опубликованный `e`
  (`Check`) и заполняет `Round`, `PlayerOrder`, `CurrentPlayerIndex`, `LayoutHash` (`OnlineSetupAuthority.LayoutHash`),
  `EliminatedBefore` и **`PlayerIds`** (добавленное поле `LeaseRecord`: набор `PlayerId` канона начала для `Validate`).
  `Validate` дополнительно сверяет `matchId` конверта (Protocol §3.4 п. 2). Повторная выдача — `LeaseRecord.Regranted(id, e2)`,
  копия канона — `MatchSnapshotEnvelope.FromDto(e.ToDto())`.
- **Отправка, пока аренда уже применяется** (другой `submissionId` той же аренды или идёт откат хоста) → `TurnRejected(WrongLease)`
  без записи и без перевыдачи. `CanonRequest` арендатора во время восстановления хоста не перевыдаёт аренду: ответ придёт по
  итогам этого восстановления.
- **Клиент:** `LeaseGranted` применяется с `mayAct: true` и становится `myLease` в момент применения (отложенная — тоже);
  применение обычного канона снимает `myLease` (право действовать — только с арендой). `TurnStarted` показывается
  `GameTurnController.ShowOtherTurn` (новый `internal`), свой — пропускается; пришедший во время применения показывается после
  `OnRestoreCompleted`, если следом не пришёл новый канон.
- **Хост, ход удалённого:** ошибка захвата или декодирования канона аренды логируется, ход ждёт (как ошибка публикации S10b;
  таймер — S18a). После сдачи клиент вызывает `TurnStateChanged` (панели закрываются на ожидание).
- **Сброс `ClientLease`/`PendingSubmission`/`HostRestore`/`Journal`** — только `Dispose` (из `NetMatchContext.End`); тестам
  доступны `internal`-свойства.
- **Перепроверка после этапа (2026-12-03):**
  - `OnRestoreCompleted` хоста идёт внутри восстановления сцены (`MatchRestoreCoordinator.RestorePending`): исключение там
    уходит в `OnRestoreFailed` → без контекста `Abort`. Конец принятого хода и начало следующего
    (`ConcludeRemoteTurn`/`AdvanceAfterRemoteTurn`) вынесены в `ConcludeAndAdvance`: ошибка следующего хода логируется, как
    офлайн, ход остаётся принятым, `Completed`/`Close` записываются всегда (как защита слушателей `CanonApplied` в S10b;
    тест `TurnSubmissionIdempotencyTests.ErrorAfterAcceptanceDoesNotAbort`);
  - адрес игрока — `NetMatchContext.PeerOf(string playerId)` (новая перегрузка; `PeerOf(player)` вызывает её); локальная
    копия координатора `PeerOf(FindPlayer(id))` удалена;
  - старый дубль S09: `OnlineSetupAuthority.IsLocal` и две проверки `IsLocalHuman` в ней — через `PlayerControlRules.IsDecidedHere`;
  - тестовые помощники: `TurnTestKit.TurnState`, `OnlineTurnTestKit.FailRestore`, `HostController` в
    `TurnSubmissionIdempotencyTests` (refactor 36c970de и перепроверка);
  - проверено без изменений: все оставшиеся `IsHuman` в бою/авиации — «О» по таблице шага 1; End Turn у хоста во время
    чужого хода выключен (`TurnConfirmed = false` в `BeginPlayerTurn`); повторный показ «чужого хода» после боя
    (`_otherTurnActivity`) касается только AI/нейтралов; порядок сообщений хоста — канон/аренда раньше `TurnStarted`,
    `TurnAccepted` раньше начала следующего хода; `Validate` повторяет часть проверок `TryAccept` и раннего отсева
    сознательно — это чистый контракт §4.7 со своими тестами;
  - известная цена: сданный ход декодируется дважды (`Check`, затем `ApplyByReload`), канон аренды — один раз после
    захвата; путь применения меняет S12.

## 4. Шаги
1. **`PlayerControlRules` и классификация развилок.** Заменить на `IsDecidedHere` **только** строки категории «Д»
   (решение/интерактивность/автоматизация стороны). Строки «О» не трогать.
   | Файл:строка (сверено 2026-12-03, master db6f01af) | Код | Кат. | Действие |
   |---|---|---|---|
   | `UI/BattleScreen/BattleAttackPopupUI.cs:378` | `IsHumanSide(unit) => … unit.Owner.IsHuman` | Д | `PlayerControlRules.IsDecidedHere(unit.Owner)` |
   | `BattleAttackPopupUI.Duel.cs:99` | `IsAiSide … !unit.Owner.IsHuman` | Д | `!IsDecidedHere(unit.Owner)` |
   | `BattleAttackPopupUI.Duel.cs:338–339` | `?.Owner?.IsHuman == true` (может ли сторона тратить судьбу) | Д | `IsDecidedHere(...)` |
   | `BattleAttackPopupUI.Tactics.cs:51–53, 57, 125, 211` | выбор, чья рука тактик и кто играет | Д | `IsDecidedHere(...)` |
   | `UI/BattleScreen/BattleScreenUI.cs:155, 161, 162` | `IsInteractiveSide`, `IsHumanAction`, `IsAutomatedSide` | Д | `IsDecidedHere(...)` |
   | `BattleScreenUI.cs:351, 360` | есть ли интерактивный участник / автоматичен ли текущий | Д | `IsDecidedHere(...)` |
   | `BattleScreenUI.cs:462–463` | привязка руки тактик к стороне | Д | `IsDecidedHere(...)` |
   | `BattleScreenUI.cs:548, 555` | выбор локальной армии для расстановки | Д | `IsDecidedHere(...)` |
   | `BattleScreenUI.cs:887` | H-H хотсит: смена локальной стороны | Д | `IsDecidedHere(...)` |
   | `BattleScreenUI.Combat.cs:370, 372` | охота: чья сторона локальная | Д | `IsDecidedHere(...)` |
   | `Combat/BattleChallengeSession.cs:146` | `ChooseAiTactic` возвращает null для человека | Д | `IsDecidedHere(...)` → для Remote AI выбирает тактику |
   | `Combat/BattleEncounterCoordinator.cs:191, 194` | `ResolveHumanObserver` | Д | первый — `LocalSeat.Is(...)` как есть; второй `IsHuman` → `IsDecidedHere` |
   | `Aviation/AviationCombatOperation.cs:162, 232` | эвристики AI для не-человека | Д | `!IsDecidedHere(...)` |
   | `Aviation/AviationCombatPresenter.cs:129` | попап ПВО для человека | — | уже ведётся роутером (S05); не трогать |
   | `BattleScreenUI.Combat.cs:174`, `BattleScreenUI.cs:1034` | фразы/мысли AI | О | не трогать |
   | `BattleScreenUI.Combat.cs:636`, `BattleScreenUI.cs:1157`, `Map/HexSelectionController.Movement.cs:309, 346`, `Factory.cs:175`, `Events.cs:136, 406, 441, 529` | попапы ходящего (свой ход) | О | не трогать |
   | `Map/HexSelectionController.Events.cs:101, 243`, `Combat/BattleEncounterCoordinator.cs:115`, `Aviation/AviationTurnLifecycle.cs:28` | правила «человек ли это» | О | не трогать |
   | `Map/HexSelectionController.cs:533, 647, 926, 1038, 1091`, `BuildingInspection.cs:28` | сиденье/экран | О | не трогать |
   | `Map/ArmyMovementOperation.Effects.cs:112` (`mandatoryExplore`), `Map/HumanVisualMemory.cs:42` (`Tracks`) | правила «человек ли это» (обязательное исследование события AI; память последнего виденного) | О | не трогать (ответ владельца 2026-12-03) |
   Перед правкой — повторный поиск `IsHuman` в этих папках; новая строка вне таблицы → стоп.
2. **Зритель в онлайне.** В `BeginPlayerTurn`:
   Было:
   ```csharp
   if (!handoff && (player.IsHuman || debugWatchAiTurns || _aiObserverMatch))
       VisionSystem.CurrentViewer = player;
   ```
   Стало:
   ```csharp
   if (!Game.Players.LocalSeat.IsOnline && !handoff && (player.IsHuman || debugWatchAiTurns || _aiObserverMatch))
       VisionSystem.CurrentViewer = player;   // онлайн зритель всегда локальный игрок
   ```
   Онлайн игнорировать `debugWatchAiTurns`/`_aiObserverMatch` (они в этой строке и в показе отладочной руки AI).
3. **Ветка удалённого человека.** Удалить `throw new NotSupportedException("A remote player's turn …")`. В ветке человека:
   ```csharp
   Phase = StrategicTurnPhase.AwaitingConfirmation;
   TurnAuthority?.OnHumanTurnStarting(player);        // для Remote мост внутри выдаёт аренду (снимок здесь допустим)
   if (player.Control == PlayerControl.RemoteHuman)
   { Phase = StrategicTurnPhase.ExternalTurn; popupPanel?.ShowForOther(player, "Waiting for the turn…"); }
   else PresentHumanTurnStart(player);
   ```
   `TurnAuthority?.OnTurnStarted(player)` — **после выдачи аренды** (ответ владельца 2026-12-03: `TurnStarted` несёт
   `leaseId`, а аренда выдаётся в `OnHumanTurnStarting`): в ветке человека сразу после `OnHumanTurnStarting`, в ветке AI — в её
   начале; для нейтрального хода (`index >= count`) — `TurnAuthority?.OnTurnStarted(null)`. Арендатор получает `LeaseGranted`
   раньше `TurnStarted` и свой `TurnStarted` пропускает.
4. **End Turn клиента.** В `OnEndTurnClicked` после всех guard (S00), перед `AdvanceToNextPlayer()`:
   ```csharp
   if (TurnAuthority != null && TurnAuthority.TrySubmitLocalTurn(CurrentPlayer, out string reason))
   {
       TurnConfirmed = false; Phase = StrategicTurnPhase.ExternalTurn; RefreshEndTurnInteractable();
       popupPanel?.ShowForOther(CurrentPlayer, "Ending turn…");
       return;
   }
   if (reason != null) { popupPanel?.ShowHint(reason); return; }
   AdvanceToNextPlayer();   // хост и офлайн — как раньше
   ```
5. **`ConcludeRemoteTurn`** (в этом этапе без выбывания — S11b добавит):
   ```csharp
   internal bool ConcludeRemoteTurn(PlayerSetupData player, IReadOnlyCollection<string> eliminatedBefore)
   {
       if (CurrentPlayer != player || Phase != StrategicTurnPhase.ExternalTurn) throw new InvalidOperationException("Not the remote turn.");
       return !_gameOver;      // S11b: итог новых выбывших
   }
   ```
6. **`OnlineTurnCoordinator`:**
   ```text
   OnHumanTurnStarting(p):
     если хост и p.Control == LocalHuman → (S10b) публикация канона
     если хост и p.Control == RemoteHuman:
        e = PublishCanon(Capture(AwaitingConfirmation, leaseHolder: p.PlayerId))
        lease = journal.Grant(new LeaseRecord{ LeaseId = Guid, PlayerId = p.PlayerId, BaseCanonSeq = e.CanonSeq, StartCanon = e,
                 Round, CurrentPlayerIndex, PlayerOrder, LayoutHash = sha256(layout), EliminatedBefore = ids с IsEliminated })
        SendTo(peer(p), LeaseGranted{ lease.LeaseId, e.CanonSeq, deadline = 0, e })
        Broadcast(CanonUpdate{e}, except: peer(p))
   OnTurnStarted(p): хост → Broadcast(TurnStarted{ p?.PlayerId, round, leaseId или null }); ChatBridge.PostSystem("Turn <r>: <name>")
   клиент TurnStarted → popupPanel.ShowForOther(player) (если не его аренда)

   клиент LeaseGranted(m) → если MatchSnapshotService.IsApplying → отложить, как CanonUpdate в S10b (deferred хранит
                            сообщение целиком; LeaseGranted важнее CanonUpdate с меньшим или равным seq);
                            иначе myLease = m; ApplyByReload(m.Envelope, mayAct: true)
   клиент TrySubmitLocalTurn(p, out reason):
     if myLease == null → reason = null; return false            // хост/офлайн-путь
     if !turns.CanSaveMatch(out reason) → return false
     e = Capture(Settled, leaseHolder: p.PlayerId)
     pending = TurnSubmitted{ myLease.LeaseId, SubmissionId = Guid, myLease.BaseCanonSeq, Final = false, e }
     Client.Send(pending); return true                            // pending хранится до TurnAccepted/TurnRejected
   клиент TurnAccepted(m) → если совпадает pending: pending = null; myLease = null
   клиент TurnRejected(m) → pending = null (новая аренда придёт следом)

   хост TurnSubmitted(m, from) → AcceptSubmission(m, from):
     if journal.TryGetSubmission(m.LeaseId, m.SubmissionId, out st, out answer):
         if st == Applying → запомнить, что ответить и этому повтору; return   // ответ уйдёт после применения
         SendTo(from, answer); return                                         // повтор — тот же ответ, без применения
     lease = journal.Active
     if lease == null || m.LeaseId != lease.LeaseId || from != peer(lease.PlayerId)
         → SendTo(from, TurnRejected{ WrongLease или WrongSender }); return   // устаревшая/чужая отправка: без записи в
                                                                               // журнал и БЕЗ новой аренды — иначе перевыдача
                                                                               // стёрла бы ход действующего арендатора
     validation = m.Final ? FinalTurnSubmission : Settled          // S11b; до S11b всегда Settled
     try source = Decode(m.Envelope.SaveBytes, config, validation) catch → Reject(DecodeFailed)
     r = TurnLeaseRules.Validate(lease, m, from, peer(lease.PlayerId), source, sha256(source.Map))
     if r != null → Reject(r.Value)
     journal.SetSubmission(..., Applying, null)
     e = m.Envelope с CanonSeq = ReserveCanonSeq()      // номер зарезервирован; LastPublished НЕ меняется
     hostRestore = { AcceptSubmission, PlayerId = lease.PlayerId, Lease = lease, Msg = m, Envelope = e, Validation = validation }
     ApplyByReload(e, mayAct: false, validation)         // чужой (сданный) снимок: обычный путь С фильтром дубликатов —
                                                         // e.CanonSeq только что зарезервирован и больше LastApplied; S12 — ApplyInPlace
   OnRestoreCompleted (хост): ctx = hostRestore; hostRestore = null; ctx == null → только шаги S10b; иначе по ctx.Kind:
     AcceptSubmission:
       CommitCanon(ctx.Envelope)                         // только теперь снимок — канон (переподключение и сейв видят его);
                                                         // S11b: для финальной сдачи (ctx.Msg.Final) НЕ вызывается
       journal.SetSubmission(..., Accepted, TurnAccepted{...}); SendTo(арендатор, TurnAccepted)
       player = GameSession.Players.Find(p => p.PlayerId == ctx.PlayerId)   // объект ИЗ ВОССТАНОВЛЕННОГО мира, не старый
       если turns.ConcludeRemoteTurn(player, ctx.Lease.EliminatedBefore) → turns.AdvanceAfterRemoteTurn()
       journal.SetSubmission(..., Completed, тот же TurnAccepted); journal.Close(ctx.Lease.LeaseId)
     Regrant:                                            // мир хоста уже на e2 — только теперь арендатор получает аренду
       если journal.Active != ctx.Lease → ничего (аренду за время отката сняли: S18a/S18b)
       SendTo(арендатор, LeaseGranted{ ctx.Lease.LeaseId, ctx.Lease.BaseCanonSeq, deadline = 0 /* S18a: считается здесь */,
                                       ctx.Lease.StartCanon })
   Reject(reason):                                       // сюда попадает только отправка арендатора по активной аренде
     journal.SetSubmission(..., Rejected, TurnRejected{...}); SendTo(арендатор, TurnRejected); RegrantLease(lease)
   RegrantLease(lease):                                  // единственный путь повторной выдачи (отказ, ошибка применения, S11c ветка C)
     e2 = PublishCanon(копия lease.StartCanon с новым seq)
     newLease = journal.Grant(копия lease с LeaseId = Guid, BaseCanonSeq = e2.CanonSeq, StartCanon = e2)
     hostRestore = { Regrant, PlayerId = lease.PlayerId, Lease = newLease }
     MatchSnapshotService.RestoreHostCanon(e2)           // откат СВОЕГО мира к СВОЕМУ канону — не ApplyByReload (см. ниже)
     // LeaseGranted здесь НЕ отправляется: его шлёт ветка Regrant после OnRestoreCompleted. Иначе быстрый клиент сдал бы
     // ход, пока хост ещё восстанавливает e2, и приём сдачи начался бы поверх незаконченного восстановления.
     // Пока идёт откат, journal.Active = newLease: повтор старой отправки получает TurnRejected(WrongLease) без перевыдачи.
   OnRestoreFailed(ex) (хост; единственный вход ошибки применения — S10b шаг 8: ошибка подготовки в ApplyByReload,
   исключение восстановления в сцене, S12 — после отката на перезагрузку):
     Debug.LogException(ex); MatchSnapshotService.EndApply(false); ctx = hostRestore; hostRestore = null
     ctx.Kind == AcceptSubmission → SubmissionApplyFailed(ctx); return true          // сцена не уходит в меню
     ctx == null или Regrant / SkipTurn / ReplaceWithAi → Abort(...) (S10b); return false   // не восстановился СВОЙ канон
   SubmissionApplyFailed(ctx):
     answer = TurnRejected{ ctx.Msg.LeaseId, ctx.Msg.SubmissionId, ApplyFailed }
     journal.SetSubmission(..., Rejected, answer)        // запись выходит из Applying — повтор получит этот же ответ
     SendTo(арендатор, answer) (и всем повторам, ждавшим Applying); RegrantLease(ctx.Lease)
     Зарезервированный номер пропускается; LastPublished остался каноном начала хода; RestoreHostCanon(e2) возвращает мир
     хоста к канону начала хода (одно восстановление, а не два).
   OnRestoreFailed (клиент): myLease = null (мир аренды не загрузился), затем общий путь S10b (CanonRequest / Abort)
   хост CanonRequest(from, …) от арендатора активной аренды → RegrantLease(journal.Active) (новая LeaseGranted придёт после
     отката хоста и сама несёт канон начала хода); от остальных — как в S10b
   ```
   Координатор и все его поля (журнал, `hostRestore`, `myLease`, `pending`) живут в сетевой сессии и переживают перезагрузку
   сцены (S10b шаг 5); в ветках выше `turns` — контроллер **новой** сцены, привязанный через `Attach`.
   **Откат хоста ≠ входящий снимок.** После `RegrantLease` хост уже применил `e2`: `LastAppliedCanonSeq == e2.CanonSeq`, а `e2`
   — `StartCanon` новой аренды. Следующий откат к `StartCanon` (ошибка применения, таймаут S18a, замена на AI S18b) через
   `ApplyByReload` вернул бы `IgnoredDuplicate`: восстановления нет, `OnRestoreCompleted` не наступает, AI не запускается,
   ход не переходит. Поэтому хост возвращает **свой** мир к **своему** канону только через `MatchSnapshotService.RestoreHostCanon`
   (S10b) — он не применяет фильтр дубликатов. `ApplyByReload`/`ApplyInPlace` без флага — только для чужих снимков:
   `CanonUpdate` и `LeaseGranted` у клиента, сданный ход (`TurnSubmitted`) у хоста.
   `hostRestore` присваивается **до** вызова применения (S12 может завершить восстановление синхронно, внутри вызова).
   Если `hostRestore != null` (идёт другое восстановление хоста), новый откат (S18a, S18b) не начинать: отложить и после
   `OnRestoreCompleted` проверить условие заново (аренда могла закрыться принятием хода).
7. **`TurnLeaseRules.Validate`:**
   ```text
   msg.LeaseId != lease.LeaseId                     → WrongLease
   sender != leaseHolderPeer                         → WrongSender
   msg.BaseCanonSeq != lease.BaseCanonSeq           → WrongBase
   msg.Envelope.Phase != Settled                     → WrongPhase
   msg.Envelope.PerspectivePlayerId != lease.PlayerId → WrongPerspective
   decoded.MatchId != NetMatchContext.MatchId
     || множество PlayerId в decoded.Players != множеству в каноне начала
     || decoded.Turn.Round != lease.Round || !decoded.Turn.PlayerOrder.SequenceEqual(lease.PlayerOrder)
     || decoded.Turn.CurrentPlayerIndex != lease.CurrentPlayerIndex
     || !decodedLayoutHash.SequenceEqual(lease.LayoutHash) → StateMismatch
   иначе null
   ```

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `PlayerControlRulesTests.*` | Local → true; Remote, Ai, null → false |
| `TurnLeaseRulesTests.*` (Core, без сцены) | для каждой причины §4.7 — конверт/снимок-заглушка (`IMatchRestoreSource` в тесте) → ожидаемая причина; всё верно → null |
| `LeaseJournalTests.DuplicateSubmissionSameAnswer` | Set(Accepted, ans) → TryGet → `Accepted` и тот же `ans` |
| `TurnSubmissionIdempotencyTests` (Loopback + фиктивный применитель снимка) | хост принял отправку; «ответ потерян»; та же отправка снова → тот же `TurnAccepted`, `ConcludeRemoteTurn` вызван **один** раз |
| `…ApplyingDuplicateWaits` | повтор приходит, пока `Applying` → ответа нет; после `OnRestoreCompleted` → два одинаковых `TurnAccepted` |
| `…AcceptedOnlyAfterRestore` | `TurnAccepted` не отправлен до вызова `OnRestoreCompleted` |
| `…LastPublishedUnchangedUntilRestore` | отправка в `Applying`, применение ещё идёт → `LastPublished` = канон начала хода; после `OnRestoreCompleted` → новый снимок; при ошибке применения `LastPublished` не меняется вовсе |
| `…RejectedGivesNewLease` | неверный `BaseCanonSeq` → `TurnRejected`; после `OnRestoreCompleted` — `LeaseGranted` с новым LeaseId и seq > прежнего; `journal.Active.StartCanon.CanonSeq` = seq новой аренды |
| `…ApplyFailedAfterRegrantRestoresHost` (фиктивный применитель: считает восстановления хоста, `LastAppliedCanonSeq` ведёт как S10b, фильтр дубликатов как S10a) | отказ → повторная выдача (`e2` применён, `LastApplied == e2.seq`) → верная отправка, применение завершается `OnRestoreFailed` → `TurnRejected(ApplyFailed)`; откат хоста **выполнен** (счётчик +1, `OnRestoreCompleted` вызван), новая `LeaseGranted`; результата `IgnoredDuplicate` не было |
| `…RegrantLeaseSentAfterHostRestore` (фиктивный применитель, `OnRestoreCompleted` вызывается тестом вручную) | отказ → `TurnRejected` отправлен, `LeaseGranted` **ещё не** отправлен; вызвать `OnRestoreCompleted` → ровно одна `LeaseGranted` с `LeaseId == journal.Active.LeaseId` и `Envelope.CanonSeq == journal.Active.BaseCanonSeq` |
| `…SceneRestoreFailureLeavesApplying` (фиктивный применитель: вместо `OnRestoreCompleted` тест вызывает `OnRestoreFailed(ex)`, как сцена) | отправка в `Applying` → `OnRestoreFailed` → возвращает `true`; запись журнала `Rejected(ApplyFailed)` (не `Applying`); `TurnRejected` арендатору; после `OnRestoreCompleted` отката — новая `LeaseGranted`; тот же `TurnSubmitted` снова → тот же `TurnRejected`, применения нет |
| `…RollbackFailureAborts` | `hostRestore = Regrant`, `OnRestoreFailed` → `false`, `MatchAborted(Error)` разослан |
| `…StateSurvivesControllerSwap` | отправка в `Applying`; `Detach(A)`, `Attach(B)` (новый контроллер) → `OnRestoreCompleted` → `ConcludeRemoteTurn`/`AdvanceAfterRemoteTurn` вызваны на B, журнал `Completed` |
| `…HolderCanonRequestRegrants` | арендатор шлёт `CanonRequest` → после отката хоста одна новая `LeaseGranted`, `CanonUpdate` ему не отправлен |
| `…StaleSubmissionDoesNotRegrant` | активна аренда L2; приходит `TurnSubmitted` по старой L1 (и отдельно — от чужого peer) → `TurnRejected(WrongLease / WrongSender)`; `LeaseGranted` не отправлен, `journal.Active` остаётся L2 |
| `…JournalKeepsAnswerAfterClose` | ход принят, аренда закрыта (`Active == null`) → та же отправка снова → тот же `TurnAccepted`, `ConcludeRemoteTurn` второй раз не вызван |
| `OnEndTurnOnlineTests` (образец `HotseatTurnFlowTests.Controller`, фиктивный `ITurnAuthority` с `TrySubmitLocalTurn = true`) | `OnEndTurnClicked` (через рефлексию, как в тестах проекта) → `AdvanceToNextPlayer` не вызван, `Phase == ExternalTurn` |
| существующие тесты боя, ПВО, испытаний, хотсита | зелёные (офлайн не изменился) |

## 6. Ожидаемый результат
Онлайн-матч хост + клиент + AI проходит раунды: ход клиента играется у клиента и принимается хостом; ход AI идёт на хосте.

## 7. Критерии приёмки
- [x] `grep -n "NotSupportedException" Assets/Scripts/Turns/GameTurnController.cs` — пусто.
- [x] Номер канона присваивает только `PublishCanon` (поиск присваиваний `CanonSeq`). Номер сданного хода резервируется
  тем же `ReserveCanonSeq` до проверки (ответ владельца, «Уточнения плана»); других присваиваний нет.
- [x] `TurnAccepted` отправляется только из обработчика `OnRestoreCompleted` (`CompleteHostRestore`).
- [x] Повторная выдача аренды — только `RegrantLease`; откат мира хоста — только `RestoreHostCanon` (поиск `ApplyByReload(` в
  `OnlineTurnCoordinator`: только приём `CanonUpdate`/`LeaseGranted` у клиента и сданного хода у хоста).
- [x] Тесты §5 зелёные; регрессий нет (Unity EditMode, см. PROGRESS).

## 8. Ручная проверка (владелец)
Dev, хост A + клиент B + AI: ход A → B видит начало хода (канон). Ход AI → B видит «Current turn: AI». Ход B: «Your turn»,
движение, карта, атака нейтрала, End Turn → у A мир с изменениями B. 3 раунда. Офлайн и хотсит — как раньше.
На реальной перезагрузке сцены: у A в логе `[MP] coordinator <hash> attached …` — один хеш координатора за все 3 раунда.
Ошибка применения у хоста: перед End Turn B у A выставить `mp.debug.failNextRestore = 1` (S10b §8) → A не уходит в меню,
у B «Your turn» заново (новая аренда), повторный End Turn принимается; в журнале нет записи, оставшейся в `Applying`.

## 9. Стоп-условия
Найдена развилка `IsHuman`, не перечисленная в таблице шага 1 → стоп. Снимок клиента не проходит `Validate` в штатном
сценарии → стоп с выводом причины.

## 10. Не делать
Давать клиенту нумеровать каноны; отвечать `TurnAccepted` до восстановления; второй путь конца хода, кроме `AdvanceToNextPlayer`;
откатывать мир хоста через `ApplyByReload` (только `RestoreHostCanon`); хранить объект игрока между восстановлениями.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
