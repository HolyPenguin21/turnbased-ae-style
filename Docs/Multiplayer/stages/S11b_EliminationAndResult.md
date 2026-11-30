# S11b — Выбывание, финальная сдача хода, итог матча

| Поле | Значение |
|---|---|
| Цель | выбывание и победа корректно доходят до всех, включая победу клиента уничтожением последней вражеской цитадели взрывом в свой ход |
| Зависит от | S11a |
| Масштаб | изменение поведения + архитектура проверки сейва |
| Объём | ~2 новых файла, ~6 изменённых, ~500 строк + тесты |
| Офлайн-поведение | не меняется (офлайн-валидатор по-прежнему отклоняет законченный матч) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs:437–475` | `OnBuildingDestroyed`, `EliminatePlayer` (`StrategicTurnEffects.Eliminate`, `PublishOutcome`, `ShowSpawnHint`, проверка выживших, `_gameOver`) |
| `Turns/StrategicTurnEffects.cs:41–49` | `Eliminate`: флаг, `DestroyFacilitiesOf`, `ReleasePrisoners` |
| `Combat/ExplosionAttack.cs:290–320` | `Complete` → `BuildingRegistry.Unregister` при разрушении (комментарий: «can finish the match») |
| `Saves/MatchSaveCodec.cs:68–96, 152–191` | самопроверка `Decode` в `Capture`; `living.Length < 2` → исключение |
| `Saves/MatchFileRestoreSource.cs:24–29` | валидация в конструкторе |
| `Protocol.md` §3.4 п. 5–6, §3.10 | правила |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/Messages/ResultMessages.cs` | `PlayerEliminated`, `MatchFinished` (+ регистрация) |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | разделить `EliminatePlayer`; `ConcludeRemoteTurn` с выбыванием |
| `Turns/ITurnAuthority.cs` | `OnPlayerEliminated`, `OnMatchFinished`, `IsLeaseHolderClient`, `RequestAutoSubmit` |
| `Saves/MatchSaveCodec.cs` | правило для `FinalTurnSubmission` в `ValidateData` (параметр протянут в S10a) |
| `Multiplayer/MatchSnapshotService.cs`, `TurnLeaseRules.cs`, `OnlineTurnCoordinator.cs` | финальная сдача, рассылка итога |
### Запрещено трогать
`StrategicTurnEffects.Eliminate` (правила выбывания), `ExplosionAttack`, награды (S20).

## 3. Контракты (C#)
```csharp
namespace Game.Saves { public enum MatchSaveValidation { Settled, FinalTurnSubmission } }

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
private void ConcludeElimination(PlayerSetupData player);    // объявление, награда (офлайн), хуки, выжившие, _gameOver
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

## 4. Шаги
1. **Разделить `EliminatePlayer`** (офлайн — оба шага подряд, как сейчас):
   ```csharp
   private void EliminatePlayer(PlayerSetupData player)
   {
       if (!ApplyElimination(player)) return;
       if (TurnAuthority != null && TurnAuthority.IsLeaseHolderClient)
       {
           ShowSpawnHint($"{player.Nickname}'s citadel has fallen - {player.Nickname} is defeated.");
           if (GameSession.Players.FindAll(p => !p.IsEliminated).Count <= 1) TurnAuthority.RequestAutoSubmit(final: true);
           return;                                            // итог объявит хост после принятия хода
       }
       ConcludeElimination(player);
   }
   private bool ApplyElimination(PlayerSetupData p) => StrategicTurnEffects.Eliminate(p, hexSelectionController);
   private void ConcludeElimination(PlayerSetupData player)
   {
       long generation = GameSession.Generation;
       bool online = Game.Players.LocalSeat.IsOnline;
       if (!online && GameSession.CampaignContext == null)          // онлайн-награды — S20
           PublishOutcome(_accountOutcome.OnEliminated(GameSession.MatchId, player, GameSession.Players));
       if (!GameSession.IsCurrent(generation)) return;
       ShowSpawnHint($"{player.Nickname}'s citadel has fallen - {player.Nickname} is defeated.");
       TurnAuthority?.OnPlayerEliminated(player);
       var survivors = GameSession.Players.FindAll(p => !p.IsEliminated);
       if (survivors.Count > 1) return;
       // … существующий блок конца матча (_gameOver, CloseTradeTurn, AiMatchStats.RecordGameOver, итог) …
       TurnAuthority?.OnMatchFinished(survivors.Count == 1 ? survivors[0] : null);
   }
   ```
   Остальной код блока конца матча переносится без изменений; в онлайне вызов наград внутри него тоже пропускается
   (поиск `PublishOutcome` в блоке — тем же условием `!online`).
2. **`ConcludeRemoteTurn` с выбыванием** (S11a оставил заглушку):
   ```csharp
   internal bool ConcludeRemoteTurn(PlayerSetupData player, IReadOnlyCollection<string> eliminatedBefore)
   {
       if (CurrentPlayer != player || Phase != StrategicTurnPhase.ExternalTurn) throw new InvalidOperationException("Not the remote turn.");
       foreach (var p in GameSession.Players)
           if (p.IsEliminated && !eliminatedBefore.Contains(p.PlayerId)) { ConcludeElimination(p); if (_gameOver) return false; }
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
   bool finalTurn = validation == MatchSaveValidation.FinalTurnSubmission
       && living.Length == 1 && living[0].PlayerId == data.turn.CurrentPlayerId && living[0].IsHuman;
   if ((!finalTurn && living.Length < 2) || living.Any(p => !data.turn.PlayerOrder.Contains(p.PlayerId)))
       throw new ArgumentException("The saved turn omits a living participant or the match has finished.");
   ```
   Параметр `validation` уже протянут через `Capture` → `Decode` → `MatchFileRestoreSource` → `ValidateData` и через
   `TryAccept` → `ApplyByReload` (S10a, S10b) и `ApplyInPlace` (S12) — здесь меняется только условие выше. Проверить поиском,
   что **каждый** вызов `Decode` на пути принятия финальной сдачи получает режим из `TurnSubmitted.Final` (`AcceptSubmission`,
   `ApplyByReload`, `ApplyInPlace` и их откат на перезагрузку).
4. **Финальная сдача у клиента.** `OnlineTurnCoordinator.RequestAutoSubmit(final)`: каждый кадр, пока не сдано,
   `if (turns.CanSaveMatch(out _))` → как `TrySubmitLocalTurn`, но `Capture(..., validation: final ? FinalTurnSubmission : Settled)`
   и `TurnSubmitted.Final = final`. Ход блокируется (`Phase = ExternalTurn`) так же, как при End Turn.
   `IsLeaseHolderClient => !NetMatchContext.IsHost && myLease != null`.
5. **Приём финальной сдачи на хосте.** В `AcceptSubmission`: `Decode(..., m.Final ? FinalTurnSubmission : Settled)`;
   `TurnLeaseRules.Validate` дополнительно: `m.Final` допустим, только если в каноне начала хода живых было ≥ 2
   (`lease.EliminatedBefore.Length <= players - 2`) и в снимке остался один живой — арендатор; иначе `StateMismatch`.
   Применение и порядок — как обычно (S11a); `ConcludeRemoteTurn` даёт `MatchFinished`; `AdvanceAfterRemoteTurn` не вызывается;
   канон после этого не публикуется. Применение финального снимка на хосте идёт с режимом `FinalTurnSubmission` по всему
   пути (S11a `applyContext.validation`).
6. **Рассылка итога** (`OnlineTurnCoordinator`, хост): `OnPlayerEliminated(p)` → `Broadcast(PlayerEliminated{p.PlayerId, round})`
   + `ChatBridge.PostSystem("<name> was eliminated")`; `OnMatchFinished(w)` → `Broadcast(MatchFinished{w?.PlayerId, round})`.
   Клиент: `PlayerEliminated` → `ShowSpawnHint`-текст и строка чата; `MatchFinished` → попап «<ник> wins» / «You win» /
   «Draw» с кнопкой «Main menu» (`MultiplayerServices.Shutdown` → сцена меню). Экран наград не открывается (S20).
7. **Коллекция в ходу.** Библиотека онлайн не размещается (S09). Поиск `ProgressionContext` в `Map/`, `Turns/`, `Combat/`,
   `Aviation/` — другой записи в постоянную коллекцию во время хода нет; найдена → стоп.

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `FinalSubmissionValidationTests.SettledRejectsOneSurvivor` (фикстура `MatchSaveIntegrationTests`) | соперник выбыл, живой один (текущий) → `Decode(…, Settled)` бросает |
| `…FinalAcceptsCurrentSurvivor` | то же → `Decode(…, FinalTurnSubmission)` проходит |
| `…FinalRejectsNonCurrentSurvivor` | живой один, но не текущий → бросают оба режима |
| `…SchemaHashUnchanged` | хеш = зафиксированному |
| `RemoteEliminationTests.HostConcludesNewlyEliminated` (контроллер без сцены, фиктивный `ITurnAuthority`) | `eliminatedBefore = {}`, у игрока c `IsEliminated = true` → `ConcludeRemoteTurn` → `OnPlayerEliminated(c)` один раз |
| `…ClientDoesNotSetGameOver` | `IsLeaseHolderClient = true`, `EliminatePlayer(last enemy)` → `_gameOver == false`, `RequestAutoSubmit(final:true)` вызван |
| `FinalTurnEndToEndTests` (Loopback + две фиктивные машины-применителя) | клиент: выбывание последнего соперника → `RequestAutoSubmit(final)` → `Capture` (самопроверка проходит) → `TurnSubmitted(Final)` → хост `AcceptSubmission` → `TurnAccepted` → ровно один `MatchFinished`; `AdvanceAfterRemoteTurn` не вызван; `PublishCanon` после этого не вызван |
| существующие `HotseatTurnFlowTests` (выбывание/награды хотсита) | зелёные |

## 6. Ожидаемый результат
Онлайн: выбывание видят все; победа объявляется хостом одним `MatchFinished`, в том числе когда победный удар нанёс клиент.

## 7. Критерии приёмки
- [ ] Офлайн-сейв законченного матча по-прежнему невозможен (тест `SettledRejectsOneSurvivor`).
- [ ] `FinalTurnSubmission` используется только в `RequestAutoSubmit(final:true)` и приёме этой отправки (поиск).
- [ ] Тесты §5 зелёные; хотсит-тесты зелёные.

## 8. Ручная проверка (владелец)
Dev, хост A + клиент B (+ AI, если нужен третий): B уничтожает последнюю вражескую стартовую цитадель ракетой/бомбой в свой ход →
ход сдаётся сам, у всех «B wins», без зависания. Выбывание одного из трёх → матч продолжается, сообщение у всех.

## 9. Стоп-условия
Найдена запись в постоянную коллекцию во время хода (шаг 7) → стоп.

## 10. Не делать
Отключать проверку «≥ 2 живых» в режиме по умолчанию; объявлять итог на клиенте; выдавать онлайн-награды (S20).

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] тесты - [ ] PROGRESS.md
