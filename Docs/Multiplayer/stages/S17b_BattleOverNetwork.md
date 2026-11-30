# S17b — Наземный бой человек-против-человека по сети (живой)

| Поле | Значение |
|---|---|
| Цель | бой с участием человека другой машины идёт вживую на обеих машинах; каждый управляет своей стороной; рассинхрон восстанавливается по журналу |
| Зависит от | S17a, S15b |
| Масштаб | изменение поведения |
| Объём | ~3 новых файла, ~4 изменённых, ~800 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
`Protocol.md` §3.7, §3.9; результаты S15b (`EncounterJournal`, `EncounterSetupCodec`), S16 (`BattleInput`, `BattleFlowDriver`,
`IBattleInputSource`), S17a (`DetachedBattleWorld`, `BattleSetupCodec`); `UI/BattleScreen/BattleScreenUI.cs` (вход в бой,
`_localArmy`, `_secondLocalArmy`, рука тактик, таймер простоя, `_fastResolve`); `Turns/GameTurnController.Battles.cs`
(`RunCommittedBattle`).

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/BattleNetSession.cs` | авторитет/зеркало боя |
| `Assets/Scripts/Multiplayer/NetworkBattleInputSource.cs` | источник ввода удалённой стороны на авторитете |
| `Assets/Scripts/Multiplayer/MirrorBattleDriver.cs` | ведение зеркала потоком шагов |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `UI/BattleScreen/BattleScreenUI.cs` | вход в бой с удалённым участником; режим зеркала; рука тактик своей стороны; быстрый бой недоступен |
| `Combat/BattleEncounterCoordinator.cs` | точка начала боя с удалённым участником → `BattleNetSession` |
### Запрещено трогать
Правила боя, финализацию (S17a уже разделил).

## 3. Контракты (C#)
```csharp
namespace Game.Multiplayer
{
    public sealed class BattleNetSession
    {
        public static BattleNetSession StartAuthority(Game.Combat.BattleEngine engine, byte[] setup, int seed, string remotePlayerId);
        public static BattleNetSession StartMirror(Game.Net.EncounterOpen open);
        public Game.Combat.IBattleInputSource SourceFor(Game.Map.ArmyData side);
        public void ResendOpenAndJournal(Game.Net.NetPeerId peer);   // возврат после перезапуска (S18b)
    }
    public sealed class NetworkBattleInputSource : Game.Combat.IBattleInputSource
    {
        // Ход удалённой стороны: ждёт EncounterInput; таймаут 90 с (подключён) → ввод BattleAi для этого действия;
        // 3 таймаута подряд → вся сторона под AI до конца боя (сообщение в чат).
    }
    public sealed class MirrorBattleDriver
    {
        // Зеркало НЕ ведёт бой само: исполняет только EncounterStep по порядку; свои вводы отправляет EncounterInput.
        public System.Collections.IEnumerator Run(System.Func<bool> cancelled);
    }
}
```

## 4. Шаги
1. **Авторитет** (машина, где идёт ход; участник боя — `RemoteHuman`):
   ```text
   setup = BattleSetupCodec.Encode(state, armies, building, weather, tactics, seed, kind, initiator)
   EncounterOpen{ id, GroundBattle, seed, setup, participants } → хост → владелец
   BattleFlowDriver.Run с источниками: своя сторона — локальный UI; удалённая — NetworkBattleInputSource
   engine.InputExecuted(input) → journal.Append(seq, input.Serialize(), engine.Digest()) → EncounterStep (всем участникам)
   конец боя → обычная финализация (LiveBattleWorld.AppliesResults) → EncounterClose{ result }
   ```
2. **Зеркало** (`MirrorBattleDriver`):
   ```text
   EncounterOpen → (state, world) = BattleSetupCodec.BuildDetached(setup); engine = new BattleEngine(state, …, new System.Random(seed), world)
   открыть BattleScreenUI в режиме зеркала (модально, поверх карты; закрыть окна просмотра, не окна решений)
   своя сторона: клики UI → EncounterInput (локально НЕ исполнять)
   EncounterStep(seq, input, digest) → engine.Execute(input); digest != engine.Digest() → EncounterResyncRequest
   EncounterResync(journal) → пересобрать (state, world, engine) из setup и seed → проиграть журнал, сверяя digest
       совпало → EncounterResynced; не совпало → EncounterFallback → далее только показ шагов
   EncounterClose → экран итога → закрыть бой; мир зеркала не меняется (DetachedBattleWorld.AppliesResults == false)
   ```
3. **Расстановка онлайн** — одновременная: каждая сторона расставляет у себя; `ConfirmArrangement` с `Arrangement` →
   авторитету; бой начинается, когда подтверждены обе (в журнал — сначала атакующий, затем защитник). Хотсит-расстановка по
   очереди (`_secondLocalArmy`) — без изменений.
4. **Рука тактик** — своей стороны на каждой машине (`tacticHand.Bind(ownSide.Owner.Tactics)`), не «первого человека».
5. **Быстрый бой** в онлайн-бою с удалённым человеком недоступен (кнопка неактивна, подсказка «Not available in an online battle»).
6. **Пересинхронизация на авторитете:** как S15b шаг 5 (пауза, журнал, `Resynced` → снять паузу; `Fallback` или 30 с тишины →
   сторону ведёт AI). Обрыв — единая политика §3.9.
7. **Отложенные бои** (`RunCommittedBattle`) и бои в ход AI на хосте — тот же путь; авторитет — машина, где идёт ход.
8. PROGRESS.md: снять «Временное» «сторону удалённого в наземном бою ведёт AI (S11a)»; добавить счётчики «пересинхронизировано /
   fallback» (метрика для владельца, из лога `[MP] battle resync/fallback`).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `BattleNetReplayTests.MirrorMatches` | авторитет (живой мир фикстуры) и зеркало (отсоединённое из setup) в одном процессе; поток вводов записанного AI-боя → digest равны на каждом шаге, итог равен |
| `BattleInputTimeoutTests` | нет ввода 90 с → AI-ввод; 3 подряд → сторона под AI |
| `BattleResyncTests.CorruptedMirrorRecovers` | у зеркала изменён HP юнита → `ResyncRequest` → пересборка → `Resynced` → следующий ввод зеркала принят |
| `…BrokenSetupFallsBack` | неверная проходимость в setup → `Fallback`; итог у обоих равен (из `Close`) |
| `…RestartedMirrorRecovers` | новое зеркало из повторного `EncounterOpen` + журнала → `Resynced` |
| `BattleMirrorFinalizationTests` | конец боя: у зеркала реестры и владельцы построек не изменились; у авторитета изменения применены один раз |

## 6. Ожидаемый результат
A атакует армию B → у B открывается бой, оба расставляют и ходят своими юнитами, дуэль — каждый решает свою судьбу; итог одинаков.

## 7. Критерии приёмки
- [ ] Тесты §5 зелёные. - [ ] Офлайн и хотсит бои — как раньше (существующие тесты).

## 8. Ручная проверка (владелец)
Dev: бой A↔B вживую; AI атакует B в ход AI — B защищается; таймаут хода юнита; искусственный рассинхрон (debug) → восстановление,
B продолжает управлять; неустранимый — бой доигрывается у A, B видит итог.

## 9. Стоп-условия
Digest авторитета и зеркала расходятся в штатном (не испорченном) сценарии → стоп с номером шага и вводом.

## 10. Не делать
Применять итог на зеркале; исполнять ввод зеркала до шага авторитета; быстрый бой онлайн.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] 7 - [ ] 8 - [ ] тесты - [ ] PROGRESS.md
