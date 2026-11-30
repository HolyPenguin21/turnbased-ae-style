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
        public void Close(string leaseId);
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

## 4. Шаги
1. **`PlayerControlRules` и классификация развилок.** Заменить на `IsDecidedHere` **только** строки категории «Д»
   (решение/интерактивность/автоматизация стороны). Строки «О» не трогать.
   | Файл:строка (2026-11-30) | Код | Кат. | Действие |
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
   | `Aviation/AviationCombatOperation.cs:161, 230` | эвристики AI для не-человека | Д | `!IsDecidedHere(...)` |
   | `Aviation/AviationCombatPresenter.cs:126` | попап ПВО для человека | — | уже ведётся роутером (S05); не трогать |
   | `BattleScreenUI.Combat.cs:174`, `BattleScreenUI.cs:1034` | фразы/мысли AI | О | не трогать |
   | `BattleScreenUI.Combat.cs:636`, `BattleScreenUI.cs:1157`, `Map/HexSelectionController.Movement.cs:307, 344`, `Factory.cs:167`, `Events.cs:136, 406, 441, 529` | попапы ходящего (свой ход) | О | не трогать |
   | `Map/HexSelectionController.Events.cs:101, 243`, `Combat/BattleEncounterCoordinator.cs:115`, `Aviation/AviationTurnLifecycle.cs:28` | правила «человек ли это» | О | не трогать |
   | `Map/HexSelectionController.cs:515, 629, 911, 1023, 1076`, `BuildingInspection.cs:28` | сиденье/экран | О | не трогать |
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
   В начало `BeginPlayerTurn` (после выбора игрока, до развилки) — `TurnAuthority?.OnTurnStarted(player)`; для нейтрального
   хода (`index >= count`) — `TurnAuthority?.OnTurnStarted(null)`.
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

   клиент LeaseGranted(m) → myLease = m; ApplyByReload(m.Envelope, mayAct: true)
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
     validation = m.Final ? FinalTurnSubmission : Settled          // S11b; до S11b всегда Settled
     try source = Decode(m.Envelope.SaveBytes, config, validation) catch → Reject(DecodeFailed)
     r = TurnLeaseRules.Validate(lease, m, from, peer(lease.PlayerId), source, sha256(source.Map))
     if r != null → Reject(r.Value)
     journal.SetSubmission(..., Applying, null)
     e = m.Envelope с CanonSeq = ReserveCanonSeq()      // номер зарезервирован; LastPublished НЕ меняется
     applyContext = (lease, m, e, validation)
     ApplyByReload(e, mayAct: false, validation)         // хост — наблюдатель для чужого хода (S12 — ApplyInPlace с тем же режимом)
   OnRestoreCompleted (на хосте, есть applyContext):
     CommitCanon(e)                                      // только теперь снимок — канон (переподключение и сейв видят его)
     journal.SetSubmission(..., Accepted, TurnAccepted{...}); SendTo(арендатор, TurnAccepted)
     если ConcludeRemoteTurn(player, lease.EliminatedBefore) → turns.AdvanceAfterRemoteTurn()
     journal.SetSubmission(..., Completed, тот же TurnAccepted); journal.Close(lease.LeaseId)
   Reject(reason): journal.SetSubmission(..., Rejected, TurnRejected{...}); SendTo; новая аренда:
     e2 = PublishCanon(lease.StartCanon копия с новым seq) → новая LeaseGranted (новый LeaseId) → ApplyByReload(e2, false) у хоста
   ошибка применения (исключение в ApplyByReload/RestorePending) → Rejected(ApplyFailed); зарезервированный номер
     пропускается (LastPublished остался каноном начала хода); хост заново применяет lease.StartCanon из байтов
     (ApplyByReload, mayAct: false) и в его OnRestoreCompleted — новая аренда, как в Reject
   ```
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
| `…RejectedGivesNewLease` | неверный `BaseCanonSeq` → `TurnRejected` + `LeaseGranted` с новым LeaseId и seq > прежнего |
| `OnEndTurnOnlineTests` (образец `HotseatTurnFlowTests.Controller`, фиктивный `ITurnAuthority` с `TrySubmitLocalTurn = true`) | `OnEndTurnClicked` (через рефлексию, как в тестах проекта) → `AdvanceToNextPlayer` не вызван, `Phase == ExternalTurn` |
| существующие тесты боя, ПВО, испытаний, хотсита | зелёные (офлайн не изменился) |

## 6. Ожидаемый результат
Онлайн-матч хост + клиент + AI проходит раунды: ход клиента играется у клиента и принимается хостом; ход AI идёт на хосте.

## 7. Критерии приёмки
- [ ] `grep -n "NotSupportedException" Assets/Scripts/Turns/GameTurnController.cs` — пусто.
- [ ] Номер канона присваивает только `PublishCanon` (поиск присваиваний `CanonSeq`).
- [ ] `TurnAccepted` отправляется только из обработчика `OnRestoreCompleted`.
- [ ] Тесты §5 зелёные; регрессий нет.

## 8. Ручная проверка (владелец)
Dev, хост A + клиент B + AI: ход A → B видит начало хода (канон). Ход AI → B видит «Current turn: AI». Ход B: «Your turn»,
движение, карта, атака нейтрала, End Turn → у A мир с изменениями B. 3 раунда. Офлайн и хотсит — как раньше.

## 9. Стоп-условия
Найдена развилка `IsHuman`, не перечисленная в таблице шага 1 → стоп. Снимок клиента не проходит `Validate` в штатном
сценарии → стоп с выводом причины.

## 10. Не делать
Давать клиенту нумеровать каноны; отвечать `TurnAccepted` до восстановления; второй путь конца хода, кроме `AdvanceToNextPlayer`.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] тесты - [ ] PROGRESS.md
