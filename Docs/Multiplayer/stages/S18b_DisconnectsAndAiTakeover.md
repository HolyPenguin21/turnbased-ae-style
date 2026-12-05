# S18b — Отключения, пауза, переподключение, замена на AI

| Поле | Значение |
|---|---|
| Цель | матч переживает обрывы: пауза только когда нужен отсутствующий, переподключение по трём веткам, замена на AI по решению хоста, корректный выход хоста |
| Зависит от | S18a, S11c, S13b, S15b, S17b |
| Масштаб | новая функция + изменение поведения |
| Объём | ~4 новых файла, ~6 изменённых, ~900 строк + тесты; оверлей в сцене — владелец |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Protocol.md` §3.9 (единая политика, три ветки возврата, обрыв со стороны клиента), §3.7 «Возврат в бой» | правила |
| результат S11c (временное ожидание и ветки возврата) | расширяется здесь |
| `Ai/AiHandData.cs` | `AiHandData(null, Faction.None, 0)`, `AiHandRegistry.RegisterRestored`, `MatchHands` |
| `Cards/PlayerHandData.cs:96` | `CaptureState()` → `HandState`; `RestoreCanonical(state, cardById, definitionByKey)` |
| `Saves/MatchWorldCodec.cs:95–110, 424` | образец: рука восстанавливается как AI/человек; `h.ai == p.IsHuman` → ошибка (тип руки должен совпадать с управлением) |
| `Core/GameSession.cs` (`AssignAiDecks`) | AI с колодой коллекции: `AiBlueprints` из `MatchLoadout.BlueprintEntries()` |
| `Turns/StrategicTurnEffects.cs:187–189` | `BeginPlayer` открывает торговлю **только для AI**; человеку — `CompleteTurnConfirmation` (`GameTurnController.cs:905`) |
| `Turns/GameTurnController.cs:790–805` | AI-ветка `BeginPlayerTurn` (`RunAiTurnAfterTurnStartAntiAir`) |
| `Ai/AiMapMemory*.cs` | память AI ведётся для всех игроков (развилок по `IsHuman` нет) |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/DisconnectPolicy.cs` | чистое правило «нужен ли сейчас» |
| `Assets/Scripts/Multiplayer/DisconnectCoordinator.cs` | пауза, ожидание, решения хоста |
| `Assets/Scripts/Multiplayer/AiTakeover.cs` | замена человека на AI |
| `Assets/Scripts/UI/Multiplayer/DisconnectOverlayUI.cs` | оверлей паузы |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | вынести AI-ветку в `PresentAiTurnStart(player)` |
| `Ai/AiHandData.cs` | `MatchHands.ConvertHumanToAi(owner, content)` |
| `Multiplayer/OnlineTurnCoordinator.cs` | ветки возврата A/B/C (расширение S11c), пауза хода |
| `Multiplayer/RemoteDecisionChannel.cs` | владелец `Lost` → ждать (снять временное S13b: `OnMemberLost` и неподключённый владелец в `Forward` сейчас закрывают `TimedOut`); при возврате — повторно показать владельцу его открытые решения и повторить запросы, отправленные клиентом до обрыва; `CloseAllFor(player, OwnerReplacedByAi)` при замене (арбитр: `NetMatchContext.TurnCoordinator.Decisions.Arbiter`) |
| `Multiplayer/BattleNetSession.cs`, `ChallengeMirror.cs` | возврат участника: повторный `EncounterOpen` + журнал / только журнал |
| `UI/Multiplayer/LobbyBrowserUI.cs` | кнопка Rejoin для лобби «In game» с сохранённым токеном |
### Запрещено трогать
Правила AI, баланс (замена меняет только управление).

## 3. Контракты (C#)
```csharp
namespace Game.Multiplayer
{
    public static class DisconnectPolicy
    {
        // Нужен ли отсутствующий игрок сейчас (тогда пауза).
        public static bool IsNeededNow(string playerId, string currentPlayerId, string leaseHolderId,
            bool hasOpenDecision, bool inActiveEncounter, bool turnIsStarting);
    }
    public sealed class DisconnectCoordinator
    {
        public const long WaitMs = 180_000;
        public void OnMemberLost(Game.Net.NetPeerId peer, long nowMs);
        public void OnMemberReturned(Game.Net.NetPeerId peer, Game.Net.ResumeInfo resume, long nowMs);
        public void HostChoiceReplaceWithAi(string playerId);
        public void HostChoiceWaitMore(long nowMs);
        public void HostChoiceSaveAndQuit();                 // активна после S19
    }
    public static class AiTakeover
    {
        public static void ReplaceWithAi(Game.Players.PlayerSetupData player, Game.Core.GameConfig config, bool isStartingTurn);
    }
}
namespace Game.Ai
{
    public static partial class MatchHands     // если класс не partial — метод в тот же файл
    {
        public static AiHandData ConvertHumanToAi(Game.Players.PlayerSetupData owner, System.Func<string, Game.Cards.CardDefinition> definitionByKey);
    }
}
```

## 4. Шаги
1. **`DisconnectPolicy.IsNeededNow`:** `playerId == leaseHolderId || playerId == currentPlayerId || hasOpenDecision ||
   inActiveEncounter || turnIsStarting`.
2. **`OnMemberLost`:** пометить; чат «lost connection»; если `IsNeededNow` → `MatchPaused{ player, deadline = now + WaitMs }` всем;
   таймер хода на паузе; хост не начинает новые ходы и не продвигает AI; решения владельца остаются `Open`; бой с ним на паузе
   (вводы его стороны не запрашиваются по таймауту). Иначе — без паузы; `IsNeededNow` проверяется заново при каждом
   начале хода/решения/боя.
3. **`OnMemberReturned(peer, resume)`** — строго по трём веткам Protocol.md §3.9 (до разбора канон **не** слать):
   ```text
   0: TrySendFinished(peer) (S11b) → матч окончен: MatchFinished с финальным снимком, ветки не разбираются, MatchResumed не нужен; return
   B: resume.PendingSubmissionId != null → ничего не слать; клиент повторит TurnSubmitted (журнал S11a ответит; Applying — подождёт)
   A: resume.ActiveLeaseId == активная аренда этого игрока → ничего не слать; аренда та же
   C: иначе → CanonUpdate(LastPublished); если игрок — арендатор → новая аренда (как отказ в S11a)
   не-арендатор с живым процессом: канон, только если resume.LastAppliedCanonSeq < LastPublished.CanonSeq
   решения: переотправить владельцу открытые DecisionRequest
   бои/испытания: для каждого активного encounterId: есть в resume.ActiveEncounterIds → EncounterResync(журнал);
                  нет → ResendOpenAndJournal(peer) (повторный EncounterOpen + полный журнал)
   затем MatchResumed, таймер — Resume
   ```
   Приоритет: B выше A, если присутствуют оба.
4. **Клиент при `ConnectionLost`** (расширение S11c): «Connection lost — reconnecting…»; `Reconnect(resume)` каждые 5 с до
   `WaitMs + 30 000`; локальное состояние не сбрасывается; можно продолжать свой ход; End Turn в это время → `pending`
   (уйдёт после возврата, ветка B). Срок истёк → «Could not reconnect» с кнопками «Keep trying» / «Leave».
   `HostLeft` до получения финального пакета → «The host left the match» → меню. Если финальный пакет принят, оставить карту и выход через меню (§3.10 протокола). Миграцию владельца Steam-лобби игнорировать.
5. **Оверлей** `DisconnectOverlayUI` (UI_Assembly.md §4): у всех «Waiting for <ник> to reconnect (2:59)»; у хоста кнопки
   «Replace with AI», «Wait 3 more minutes», «Save and quit» (`hostOnlyRoot`); кнопки доступны сразу, по истечении срока —
   выделены (смена цвета/анимация существующим способом).
6. **`MatchHands.ConvertHumanToAi`** — тем же механизмом, что восстановление сейва (`MatchWorldCodec.cs:95–110`):
   ```csharp
   public static AiHandData ConvertHumanToAi(PlayerSetupData owner, Func<string, CardDefinition> definitionByKey)
   {
       var human = owner.Hand ?? throw new InvalidOperationException("The human hand is missing.");
       var byId = human.Hand.ToDictionary(c => c.RuntimeId);           // те же экземпляры CardData (RuntimeId сохраняются)
       var state = human.CaptureState();
       var ai = new AiHandData(null, Faction.None, 0);
       ai.RestoreCanonical(state, id => byId[id], definitionByKey);
       owner.Hand = ai;                                                  // тип руки совпадает с управлением (проверка сейва)
       AiHandRegistry.RegisterRestored(owner, ai);
       return ai;
   }
   ```
   (Точные типы ключа `RuntimeId` и сигнатуру `RestoreCanonical` сверить с `PlayerHandData`; логику не менять.)
7. **`AiTakeover.ReplaceWithAi(player, config, isStartingTurn)`.** Порядок зависит от того, арендатор ли он.
   **Арендатор (живая замена во время его хода)** — сначала восстановление, потом замена: `GameSession.CommitPreparedRestore`
   заменяет `GameSession.Players` объектами из снимка, где игрок ещё человек, поэтому конвертация до восстановления была бы
   потеряна, а после неё проверка снимка (`ValidateHumanTurn`) не прошла бы:
   ```text
   ReplaceLeaseHolderWithAi(playerId):
     если hostRestore != null → отложить (S11a: проверить заново после OnRestoreCompleted; если ход уже принят —
                                 игрок больше не арендатор → ветка «не арендатор» ниже)
     lease = journal.Active
     LeaseRevoked(HostDecision) арендатору (если подключён); journal.Close(lease.LeaseId)
     hostRestore = { ReplaceWithAi, PlayerId = playerId }                 // до вызова применения (S11a)
     MatchSnapshotService.RestoreHostCanon(lease.StartCanon)  // откат СВОЕГО мира к канону начала его хода — НЕ ApplyByReload:
                                                              // после повторной выдачи аренды (S11a RegrantLease) хост уже
                                                              // применил этот конверт, и ApplyByReload вернул бы IgnoredDuplicate
                                                              // → OnRestoreCompleted не наступил бы, AI не запустился бы.
                                                              // S12 — на месте; LastPublished не меняется
   OnRestoreCompleted, ctx.Kind == ReplaceWithAi (ветка в диспетчере S11a; hostRestore уже сброшен диспетчером):
     player = GameSession.Players.Find(p => p.PlayerId == ctx.PlayerId)       // объект ИЗ ВОССТАНОВЛЕННОГО мира
     ConvertToAi(player)                                                        // блок ниже
     PlayerRootRegistry.FindFor(player)?.BeginTradeTurn()   // торговля: BeginPlayer открывает её только AI, а в каноне он
                                                            // был человеком; BeginPlayer повторно НЕЛЬЗЯ (движение, ПВО, стелс)
     turns.PresentAiTurnStart(player)                       // AI-ветка без повторных стартовых эффектов
   ```
   **Не арендатор** (его ход сейчас не идёт) — конвертация сразу, без восстановления: `ConvertToAi(GameSession.Players.Find(...))`.
   Блок `ConvertToAi(player)` (общий для обоих случаев и для S19):
   ```text
   player.Control = PlayerControl.Ai
   MatchHands.ConvertHumanToAi(player, content.Card)
   player.AiBlueprints = из player.MatchLoadout.BlueprintEntries() — тем же кодом, что GameSession.AssignAiDecks (вынести в
                         метод `GameSession.AiBlueprintsFromLoadout(loadout)` и вызвать из обоих мест)
   player.BlueprintQuota = null
   (память AI ведётся для всех игроков — инициализация не нужна; проверяет тест шага §5)
   PlayerReplacedByAi всем; чат «<name> is now controlled by AI»; DecisionArbiter.CloseAllFor(player, OwnerReplacedByAi);
   бои/испытания: его сторона → AI (NetworkBattleInputSource/ChallengeMirror переключаются на AI)
   ```
   Ссылку на объект игрока между восстановлениями не хранить — только `PlayerId`.
   Изменение баланса для замещённого (AI производит по `AiBlueprints` без квоты человека) — указать владельцу в отчёте.
8. **`PresentAiTurnStart(player)`** — вынести из `BeginPlayerTurn` AI-ветку после `StrategicTurnEffects.BeginPlayer`
   (`Phase = ExternalTurn`, `TakeDetectionNotices`, попап «Current turn», отладка, `StartCoroutine(RunAiTurnAfterTurnStartAntiAir(…))`);
   `BeginPlayerTurn` вызывает его (поведение то же).
9. **Вернувшийся после замены** — наблюдатель (Q3 по умолчанию): аренды нет, ходит AI, его туман.
10. **Rejoin после перезапуска игры:** при входе в онлайн-матч клиент пишет `PlayerPrefs "mp.reconnect.<lobbyId>" = token|matchId`;
    браузер показывает у лобби `InGame` с таким ключом кнопку «Rejoin» → `Join` + `Connect(..., reconnectToken)` с пустым
    `resume` (ветка C). Ключ удаляется при нормальном конце/выходе.
11. PROGRESS.md: снять «Временное» S11c и S13b.
12. **Что уже сделано аудитом 2026-12-05 (не дублировать, а заменить временное):**
    - возврат: ветки A/B только по `resume.ActiveLeaseId` = активной аренде; иначе арендатор получает новую аренду через
      `RegrantWhenIdle` (резерв → откат → `CommitCanon` → `LeaseGranted`), `CanonUpdate` действующему арендатору не шлётся;
    - решения: арбитр отвечает повтору известного запроса тем же `DecisionClosed` (`DecisionArbiter.ClosedAgain`), клиент
      повторяет открытые запросы при `Connected`. S18b меняет временное «`Lost`-владелец → `TimedOut` сразу» на паузу и
      `OwnerReplacedByAi`; повтор `DecisionRequest` владельцу при его возврате — отдельно (запрашивающему уже работает);
    - испытания: открытие с неподключённым человеком сразу отдаёт сторону AI (`EncounterChannel.StartAuthority`) — S18b заменяет
      это повтором `EncounterOpen` + журнала на возврате (`ChallengeMirror.ResendOpenAndJournal`); `MemberLeft` участника →
      AI (`ChallengeMirror.RemoteLeft`), ушёл авторитет → `EncounterClose` без итога;
    - решения ушедшего (`MemberLeft`) закрываются `TimedOut`; ход ушедшего арендатора по-прежнему ждут — его замена на AI
      остаётся задачей этого этапа (шаг 7 для `MemberLeft` без ожидания решения хоста);
    - закрытие игры прощается как выход через меню (`MultiplayerServices.QuitWithGoodbye`).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `DisconnectPolicyTests.*` | не нужен → false; арендатор / открытое решение / в бою / начало его хода → true |
| `ReconnectBranchTests.BranchA_NoCanon` | обрыв посреди хода, `ActiveLeaseId` совпадает → хост не шлёт `CanonUpdate`/`LeaseGranted`; действия хода сохранены |
| `…BranchB_PriorityOverA` | есть и `ActiveLeaseId`, и `PendingSubmissionId` → ветка B; ход принят один раз |
| `…DropAfterSubmitBeforeAccepted` | обрыв после `TurnSubmitted` до `TurnAccepted` → после возврата тот же `SubmissionId`, ход принят один раз |
| `…BranchC_CanonAndLease` | пустой `resume` у арендатора → `CanonUpdate` + новая `LeaseGranted` (после `OnRestoreCompleted` отката хоста, S11a `RegrantLease`) |
| `…DuplicateCanonIgnored` | клиент получил канон с тем же seq → `IgnoredDuplicate`, `CanonRequest` не отправлен |
| `…HostLeftVsConnectionLost` | `MatchAborted(HostLeft)` → выход; транспортный обрыв → состояние сохранено |
| `ReplaceWithAiTests.AiPlaysTurn` (EditMode, фикстуры AI) | замена → `AiTurnController.RunTurn` для игрока проходит без исключений; рука перенесена (число карт, ключи, RuntimeId) |
| `…LeaseHolderReplacedAfterRestore` | арендатор заменён во время своего хода → после восстановления `StartCanon` игрок в `GameSession.Players` (новый объект) имеет `Control == Ai`, рука — `AiHandData`, торговля открыта, ход идёт как AI; старый объект игрока не использовался |
| `…ReplaceAfterRegrant` (фиктивный применитель с фильтром дубликатов S10a и `LastAppliedCanonSeq` S10b) | отказ → `RegrantLease` (хост применил `e2`, `LastApplied == e2.seq`) → хост выбирает «Replace with AI» → откат хоста **выполнен** (`OnRestoreCompleted` вызван), игрок — AI, `PresentAiTurnStart` вызван один раз; `IgnoredDuplicate` не возникал |
| `…ReplaceDuringApplyingDeferred` | отправка арендатора в `Applying` → «Replace with AI» → откат не начат; после `OnRestoreCompleted` ход принят, игрок конвертирован как не-арендатор (без отката) |
| `ReconnectBranchTests.ReturnAfterFinishGetsFinalSnapshot` | матч окончен; возврат с любым `resume` → тот же `MatchFinished` с финальным снимком; нет `CanonUpdate`, `LeaseGranted`, `MatchResumed` |
| `…TradeOpenedOnStartingTurn` | замена на старте хода → `TradeTurnOpen == true`; первый обмен ресурсов AI проходит; движение/ПВО не сброшены повторно |
| `…SaveAcceptsReplacedPlayer` | после замены снимок → `Decode` (тип руки = AI при `IsHuman == false`) без ошибок |

## 6. Ожидаемый результат
Обрывы не роняют матч; хост решает судьбу отсутствующего; переподключение сохраняет ход.

## 7. Критерии приёмки
- [ ] Тесты §5 зелёные. - [ ] Временные строки S11c/S13b сняты в PROGRESS.md.
- [ ] Канон при возврате отправляется только в ветке C (поиск отправок `CanonUpdate` в обработчике возврата).
- [ ] Первая строка обработчика возврата — `TrySendFinished(peer)`.
- [ ] Замена арендатора откатывает мир только через `RestoreHostCanon` (в `DisconnectCoordinator`/`AiTakeover`/`OnlineTurnCoordinator`
  нет `ApplyByReload(lease.StartCanon` и `ApplyInPlace(lease.StartCanon`).

## 8. Ручная проверка (владелец)
Закрыть клиента посреди своего хода → пауза у всех; запуск → Rejoin → ход заново. Выдернуть сеть на 20 с посреди хода → ход
продолжается с теми же действиями. Выдернуть сеть сразу после End Turn → после возврата ход принят один раз. «Replace with AI» →
AI доигрывает, торговля у него работает. Хост закрыл игру → клиенты в меню с сообщением.
Повторная выдача аренды, затем откат (два отдельных прогона, лобби с таймером 2 мин): закрыть клиента посреди своего хода →
Rejoin → новая аренда (повторная выдача) → (а) снова закрыть клиента → «Replace with AI» → AI ходит, матч идёт дальше;
(б) после Rejoin бездействовать до дедлайна + 90 с (автосдачу отключить отладкой) → ход пропущен у всех, следующий ход начался.

## 9. Стоп-условия
`RestoreCanonical` не принимает существующие экземпляры карт → стоп. Ход AI после замены падает → стоп с логом.

## 10. Не делать
Миграцию хоста; повторный `StrategicTurnEffects.BeginPlayer`; возврат управления вернувшемуся (Q3).

## 11. Чек-лист прогресса
- [ ] 1–11 - [ ] тесты - [ ] PROGRESS.md
