# S18a — Таймер хода

| Поле | Значение |
|---|---|
| Цель | таймер хода из настроек лобби: отсчёт у всех, автосдача хода по истечении, жёсткий срок на хосте |
| Зависит от | S11b |
| Масштаб | новая функция |
| Объём | ~3 новых файла, ~3 изменённых, ~350 строк + тесты; метка таймера в сцене — владелец |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
`Protocol.md` §3.4 (`TurnTimer`, `LeaseRevoked`); `Messages.md` §3.4; S11b (`RequestAutoSubmit(final)`), S11a
(`OnlineTurnCoordinator`, `LeaseJournal`); `UI_Assembly.md` §4 (`TurnTimerLabel`); `Audio/GameAudioManager.cs` (звук).

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/TurnTimerState.cs` | чистое состояние таймера |
| `Assets/Scripts/UI/Multiplayer/TurnTimerUI.cs` | метка рядом с End Turn |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Multiplayer/OnlineTurnCoordinator.cs` | дедлайн в `LeaseGranted`, `TurnTimer`, автосдача, жёсткий срок |
| `Multiplayer/RemoteDecisionChannel.cs`, `BattleNetSession.cs`, `ChallengeMirror.cs` | пауза таймера на время ожидания чужого ввода |
### Запрещено трогать
Отключения и пауза матча (S18b).

## 3. Контракты (C#)
```csharp
namespace Game.Net
{
    public sealed class TurnTimerState
    {
        public TurnTimerState(long durationMs);
        public bool Enabled { get; }                    // durationMs > 0
        public void Start(long nowMs);
        public void Pause(long nowMs); public void Resume(long nowMs);
        public bool Paused { get; }
        public long RemainingMs(long nowMs);
        public long DeadlineUtcMs(long nowMs);          // для сообщения TurnTimer
        public bool Expired(long nowMs) => Enabled && !Paused && RemainingMs(nowMs) <= 0;
    }
}
namespace Game.UI
{
    public sealed class TurnTimerUI : UnityEngine.MonoBehaviour
    {
        // SerializeField: timerText (TMP_Text), warningColor (Color, по умолчанию красный)
        public void Show(long deadlineUtcMs, bool paused);
        public void Hide();
    }
}
```

## 4. Шаги
1. **`TurnTimerState`** — без времени Unity; `nowMs` — параметр.
2. **Хост:** при начале хода человека (свой или аренда) — `timer.Start(now)`; `TurnTimer{ player, deadline, paused:false }` всем;
   `LeaseGranted.DeadlineUtcMs = deadline`. Ход AI — без таймера.
3. **Пауза таймера:** пока арендатор ждёт чужого решения/ввода боя (`RemoteDecisionChannel.Request`, `NetworkBattleInputSource`,
   `ChallengeMirror` в ожидании удалённой стороны) — `Pause`; по завершении — `Resume`; каждая смена → `TurnTimer` всем.
   Источник событий паузы — арендатор (клиент шлёт хосту служебное `TurnTimer` с `Paused`; хост пересчитывает и рассылает).
4. **Показ:** свой ход — `TurnTimerUI.Show(deadline, paused)`: формат `m:ss`; последние 30 с — `warningColor`; звук
   `GameAudioManager` на 10 с один раз. Чужой ход — остаток в `popupPanel.ShowForOther(player, "1:23")` (обновление раз в секунду).
5. **Истечение у арендатора** (клиент или хост для своего человека): `TurnAuthority.RequestAutoSubmit(final: false)` (S11b) —
   сдаст ход, как только `CanSaveMatch` истинно; во время боя — дождаться его конца. Хост для своего человека: тот же метод
   вызывает `OnEndTurnClicked`-путь (`AdvanceToNextPlayer`). Второй реализации автосдачи нет.
6. **Жёсткий срок на хосте:** дедлайн + 90 с без `TurnSubmitted` → ход пропускается. Откат мира хоста — **только**
   `MatchSnapshotService.RestoreHostCanon` (S10b): аренда могла быть выдана повторно (S11a `RegrantLease`), тогда хост уже
   применил `lease.StartCanon`, и `ApplyByReload` вернул бы `IgnoredDuplicate` — `OnRestoreCompleted` не наступил бы, ход не
   перешёл бы.
   Аренды, которую хост не смог выдать (канон начала хода удалённого человека не снят), таймер не ждёт: с аудита
   2026-12-05 это `MatchAborted(Error)` всем (`OnlineTurnCoordinator.FailMatch`).
   ```text
   OnHardDeadline(lease):                                       // проверка в Update хоста
     если hostRestore != null → отложить (S11a: проверить заново после OnRestoreCompleted)
     если journal.Active != lease или по этой аренде есть запись отправки → ничего (ход уже сдан)
     SendTo(арендатор, LeaseRevoked{ lease.LeaseId, Timeout }) (если подключён); journal.Close(lease.LeaseId)
     hostRestore = { SkipTurn, PlayerId = lease.PlayerId, Lease = lease }
     MatchSnapshotService.RestoreHostCanon(lease.StartCanon)    // повторно декодирует байты; фильтр дубликатов не применяется
   OnRestoreCompleted, ctx.Kind == SkipTurn (ветка в диспетчере S11a):
     player = GameSession.Players.Find(p => p.PlayerId == ctx.PlayerId)       // объект восстановленного мира
     ChatBridge.PostSystem("<ник>'s turn timed out")
     если turns.ConcludeRemoteTurn(player, ctx.Lease.EliminatedBefore) → turns.AdvanceAfterRemoteTurn()
   ```
   Клиент по `LeaseRevoked` сбрасывает аренду и неподтверждённую отправку. `TurnSubmitted` по закрытой аренде, пришедший
   позже, отклоняется обычной проверкой (`WrongLease`), новая аренда не выдаётся (аренды уже нет).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `TurnTimerStateTests.PauseKeepsRemaining` | 120 с, через 30 с пауза на 60 с, затем Resume → остаток 90 с |
| `…ExpiredOnlyWhenRunning` | остаток 0 на паузе → `Expired == false` |
| `TurnTimeoutTests.HostRevokesAfterGrace` (Loopback, фиктивный применитель) | клиент не сдаёт; now = дедлайн + 90 001 → `LeaseRevoked(Timeout)`, ход продвинут один раз |
| `…TimeoutAfterRegrant` (фиктивный применитель с фильтром дубликатов S10a и `LastAppliedCanonSeq` S10b) | отказ → `RegrantLease` (хост применил `e2`, `LastApplied == e2.seq`) → клиент молчит → дедлайн + 90 001 → откат хоста **выполнен** (`OnRestoreCompleted` вызван), `ConcludeRemoteTurn` и `AdvanceAfterRemoteTurn` — по одному разу; `IgnoredDuplicate` не возникал |
| `…LateSubmitAfterTimeoutRejected` | после таймаута приходит `TurnSubmitted` по старой аренде → `TurnRejected(WrongLease)`, новой `LeaseGranted` нет, применения нет |
| `…AutoSubmitOnExpiry` | истёк таймер у клиента, `CanSaveMatch` истинно → `TurnSubmitted` отправлен |

## 6. Ожидаемый результат
С таймером 2 мин бездействие завершает ход сам; ожидание чужого решения не съедает время.

## 7. Критерии приёмки
- [ ] Тесты §5 зелёные. - [ ] Автосдача использует только `RequestAutoSubmit` (поиск).

## 8. Ручная проверка (владелец)
Лобби с таймером 2 мин: бездействие → ход сдан сам; ПВО-решение соперника → таймер на паузе; клиент «завис» (отключить ввод
отладкой) → через 90 с после дедлайна ход пропущен у всех.

## 9. Стоп-условия
`RequestAutoSubmit` не может дождаться устойчивой точки (бесконечный бой) → стоп с описанием.

## 10. Не делать
Паузу матча и замену AI (S18b); таймер в офлайне.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] тесты - [ ] PROGRESS.md
