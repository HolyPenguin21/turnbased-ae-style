# S15b — Испытание по сети: живое участие удалённой стороны

| Поле | Значение |
|---|---|
| Цель | испытание (авиаудар, перехват) с человеком другой машины: обе стороны решают вживую; зеркало повторяет ввод по seed, сверяет digest, восстанавливается по журналу |
| Зависит от | S15a, S13b |
| Масштаб | изменение поведения |
| Объём | ~5 новых файлов, ~3 изменённых, ~800 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
`Protocol.md` §3.7 (включая «Возврат в бой» и `EncounterResynced`), §3.9; `Messages.md` §3.7; результат S15a;
`Aviation/AviationCombatPresenter.cs:145–175` (ветка `ChallengeRequest`: `attackPopup.Begin(...)` с сессией);
`Saves/MatchWorldCapture.cs`/`MatchWorldCodec.cs` (DTO юнитов, карт, руки тактик), `Cards/PlayerHandData.cs` и
`TacticHand` (`RestoreCanonical`).

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/Messages/EncounterMessages.cs` | сообщения §3.7 + регистрация |
| `Assets/Scripts/Multiplayer/EncounterSetupCodec.cs` | снимок участников испытания (общий с S17a) |
| `Assets/Scripts/Multiplayer/EncounterJournal.cs` | журнал вводов (общий с S17b) |
| `Assets/Scripts/Combat/IChallengeInputSource.cs` | источник ввода стороны |
| `Assets/Scripts/Multiplayer/ChallengeMirror.cs` | авторитет и зеркало |
| `Assets/Scripts/Multiplayer/EncounterChannel.cs` | сетевой канал испытаний (ответ владельца 2026-12-04): подписки, тик, ретрансляция хоста, открытие зеркала |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `UI/BattleScreen/BattleAttackPopupUI*.cs` | ход стороны: локально / AI / сетевой источник |
| `Aviation/AviationCombatPresenter.cs` | ветка `ChallengeRequest` с удалённым участником → `ChallengeMirror` |
| `Saves/MatchWorldCapture.cs`, `MatchWorldCodec.cs` | вынести (не копировать) запись/чтение DTO юнита и руки тактик в `internal static` методы |
| `Multiplayer/OnlineTurnCoordinator.cs` | создаёт, тикает и удаляет `EncounterChannel` (как `RemoteDecisionChannel`; ответ владельца 2026-12-04) |
| `Net/Core/NetMessages.cs` | регистрация сообщений §3.7 |
### Запрещено трогать
Наземный бой (S16/S17a/S17b); правила испытания.

## 3. Контракты (C#)
```csharp
namespace Game.Combat
{
    public interface IChallengeInputSource
    {
        bool Owns(bool defenderSide);
        // Получить следующий ввод стороны; got вызывается один раз. Отмена — по cancelled().
        System.Collections.IEnumerator NextInput(bool defenderSide, System.Action<ChallengeInput> got, System.Func<bool> cancelled);
    }
}
namespace Game.Multiplayer
{
    public sealed class ChallengeSetup
    {
        public int Mode; public byte[] AttackerUnit, DefenderUnit;          // DTO юнита сейва
        public string AttackerOwnerId, DefenderOwnerId;
        public int AttackerPool, DefenderPool, AttackerLuck, DefenderLuck;
        public bool DefenderRetreating, TacticsCritical;
        public byte[] AttackerTactics, DefenderTactics;                     // DTO руки тактик
        public int Seed;
        public byte[] AttackerHero, DefenderHero;                           // DTO юнита сейва; null = без героя (ответ владельца 2026-12-04)
        public string Title;
    }
    public static class EncounterSetupCodec
    {
        public static byte[] EncodeChallenge(ChallengeSetup s); public static ChallengeSetup DecodeChallenge(byte[] b);
        // Отсоединённые копии: UnitData/CardData через те же фабрики восстановления, что сейв; без регистрации в мире.
        public static Game.Combat.BattleChallengeSession BuildSession(ChallengeSetup s, Game.Core.GameConfig config,
            System.Func<string, Game.Players.PlayerSetupData> playerById);
    }
    public sealed class EncounterJournal
    {
        public int Count { get; }
        public void Append(int stepSeq, byte[] input, ulong digest);
        public Game.Net.JournalEntryDto[] Snapshot(int upTo);
        public ulong DigestAt(int stepSeq);
    }
    public sealed class ChallengeMirror : Game.Combat.IChallengeInputSource
    {
        public static ChallengeMirror StartAuthority(Game.Combat.BattleChallengeSession session, ChallengeSetup setup, string remotePlayerId);
        public static ChallengeMirror StartMirror(Game.Net.EncounterOpen open);   // у владельца удалённой стороны
    }
}
```

### Уточнения до начала (ответы владельца 2026-12-04)
- Канал: `Multiplayer/EncounterChannel.cs` по образцу `RemoteDecisionChannel` — его создаёт, тикает и удаляет
  `OnlineTurnCoordinator`; хост ретранслирует сообщения по `encounterId` (A→H→участник и обратно); участник по
  `EncounterOpen` строит `ChallengeMirror` и открывает попап сцены. S17b переиспользует канал.
- `ChallengeSetup` += `AttackerHero`, `DefenderHero` (DTO юнита, `null` — без героя) и `Title`: в авиации герой — отдельный
  юнит, от него зависят строка удачи и Spend в попапе.
- Сессию авиаиспытания создаёт `AviationCombatOperation` с источником `BattleSimulationKernel.RollTokens(HeadlessRng)` (не
  `ChallengeResolver`): `AviationCombatPresenter` передаёт операции свой источник жетонов (параметр `rollTokens`) —
  офлайн тот же `HeadlessRng`; для испытания с удалённым участником перед попапом источник переключается на
  `SeededTokenRoller(seed)`. `AviationCombatOperation` не меняется.
- «Подключён» до S18b: авторитет-хост — по ростеру (`Lost` → ждать, таймер стоит); авторитет-клиент — таймер стоит, пока
  потеряна своя связь с хостом; другой клиент считается подключённым (60 с → AI).

### Уточнения по ходу выполнения
- Открыть испытание может только машина хода: хост передаёт `EncounterOpen` лишь от держателя активной аренды, без аренды —
  только свой (`OnlineTurnCoordinator.MayAuthorEncounter`, общий `IsActiveHolder` с лентой).
- `EncounterInput.InputSeq` — номер шага журнала, за которым идёт ввод: последний шаг, который видел человек, плюс его ещё не
  вернувшиеся вводы (тактика и Accept уходят вместе: N и N+1). Авторитет принимает ввод, только если
  `InputSeq == journal.Count + вводы в очереди`; ввод по чужому состоянию (шаг, которого человек не видел; старое зеркало
  перезапущенного процесса) и ввод во время паузы ресинхронизации отбрасываются. После пересборки зеркало нумерует заново.
- `ChallengeMirror.ResendOpenAndJournal()` — без `peer`: повторный `EncounterOpen` хост перешлёт участникам по маршруту
  `encounterId` (маршрут создаётся заново), затем `EncounterResync` с полным журналом; авторитет ждёт `EncounterResynced`.
- Показ зеркала: попап сцены занят другим испытанием → зеркало ждёт следующего тика канала; попапа нет → `EncounterFallback`
  (сторону ведёт AI авторитета). Попап закрыт до итога (`Hide`/`OnDisable`) → тоже `EncounterFallback`.
- Отмена испытания на авторитете (сессия отменена, презентация прервана) → `EncounterClose` без итога: зеркало закрывает попап.
- Debug-хук для §8: аргумент запуска `-mpdesync` — у каждого зеркала после первого шага сессия возвращается к состоянию до
  броска (`ChallengeMirror.DebugCorrupt`), следующий шаг не сходится и идёт путь ресинхронизации.
- `ChallengeInputReplayTests.Fixture.CreateParts` (сессия с юнитами, владельцы `a`/`b`, другой пул защитника) и
  `TestRoutines.Frames` (корутина по кадрам; `Drain` — через него) — общие помощники тестов; `ChallengeNetKit` — две машины на
  `SessionTestKit` с реальными `EncounterChannel`.

## 4. Шаги
1. **Сериализация ввода:** `ChallengeInput` ↔ `byte[]` (`Kind:byte, DefenderSide:bool, CardRuntimeId:long`; флага расхода нет — `EndDecisionTurn` берёт его из сессии).
2. **`EncounterSetupCodec`:** вынести из `MatchWorldCapture`/`MatchWorldCodec` запись и чтение одного юнита и руки тактик в
   `internal static` методы (сейв вызывает их же); `BuildSession` строит отсоединённые `UnitData`, владельцев берёт из своего
   мира по `PlayerId` (только для правил тактик), тактики — из DTO, сессию — `new BattleChallengeSession(mode, att, def, pools,
   luck, magnitudes из своего GameConfig, retreating, new SeededTokenRoller(seed).Roll, tacticsCritical)`.
3. **Авторитет** (машина, где идёт ход; ветка `ChallengeRequest`, участник `RemoteHuman`):
   ```text
   seed = new System.Random().Next()
   сессия — с SeededTokenRoller(seed) (а не ChallengeResolver)
   EncounterOpen{ id, Challenge, seed, Setup = EncodeChallenge(...), participants } → хосту → владельцу
   попап BattleAttackPopupUI — как обычно; сторона удалённого → источник ChallengeMirror (IChallengeInputSource):
       ждёт EncounterInput от владельца; проверяет Execute(input).Accepted; таймаут 60 с (подключён) → ResolveAiDecisions
       для этой стороны до конца испытания
   каждый ввод из InputExecuted (любой стороны, включая Roll и отклонённый BeginDecisionTurn, закрывающий очередь, — S15a)
       → journal.Append(seq, input, session.Digest()) → EncounterStep
   итог → EncounterClose{ result = ToRollResult } ; итог в мир применяет ТОЛЬКО авторитет (обычный путь испытания)
   ```
4. **Зеркало** (владелец удалённой стороны):
   ```text
   EncounterOpen → BuildSession(setup) → открыть BattleAttackPopupUI с этой сессией в режиме зеркала:
       своя сторона интерактивна, но её ввод НЕ исполняется локально — уходит EncounterInput
       чужая сторона — ждёт шагов
   EncounterStep(seq, input, digest) → Execute(input); если session.Digest() != digest → EncounterResyncRequest(seq, local)
   EncounterResync(journal) → пересоздать сессию из того же setup и seed → проиграть журнал через Execute, сверяя digest
       совпало → EncounterResynced(restoredStep, digest) → продолжить (своя сторона снова интерактивна)
       не совпало → EncounterFallback → дальше только показ шагов и итога
   EncounterClose → показать итог тем же экраном, что офлайн → закрыть попап. Мир зеркала не меняется.
   ```
5. **Пересинхронизация на авторитете:** `EncounterResyncRequest` → поставить испытание на паузу (ход удалённой стороны не
   запрашивается, таймер ввода остановлен) → `EncounterResync(journal.Snapshot(текущий шаг))` → ждать `EncounterResynced`
   (сверить шаг и digest с `journal.DigestAt`; совпало → снять паузу) или `EncounterFallback` (→ удалённую сторону ведёт AI);
   подключённое зеркало молчит 30 с → как `EncounterFallback`. Обрыв зеркала — по единой политике §3.9 (до S18b — ждать).
6. **Возврат после перезапуска процесса** (S18b вызовет): `ChallengeMirror.ResendOpenAndJournal(peer)` — повторный
   `EncounterOpen` (тот же id, setup, seed) + `EncounterResync(полный журнал)`.
7. PROGRESS.md: снять «Временное» «сторону удалённого в испытании ведёт AI (S11a)».

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `EncounterSetupCodecTests.ChallengeRoundTrip` | юниты/руки → bytes → сессия; пулы, удача (Luck), тактики по RuntimeId равны |
| `ChallengeMirrorTests.MirrorMatchesAuthority` (две сессии в одном процессе, фиктивный транспорт) | поток вводов авторитета → зеркало: digest на каждом шаге равны, итог равен |
| `…RemoteInputGoesThroughAuthority` | ввод зеркала не исполняется локально до `EncounterStep` |
| `ChallengeResyncTests.CorruptedMirrorRecovers` | debug-хук меняет жетон у зеркала после шага → `ResyncRequest` → пересборка → `Resynced`; авторитет снимает паузу только после него; следующий ввод зеркала принят |
| `…BrokenSetupFallsBack` | setup зеркала с другим пулом → пересборка не сходится → `Fallback`; итог у обоих одинаков (из `Close`) |
| `…RestartedMirrorRecovers` | новое зеркало из повторного `EncounterOpen` + журнала → `Resynced` |

## 6. Ожидаемый результат
A наносит авиаудар по армии B → у B попап испытания, B играет тактику/тратит удачу (Luck), A видит это; итог одинаков.

## 7. Критерии приёмки
- [x] Итог испытания в мир применяется только на авторитете (тест: мир зеркала неизменен).
- [x] Тесты §5 зелёные; офлайн-тесты испытаний зелёные.

## 8. Ручная проверка (владелец)
Dev: авиаудар A по армии B с тактикой в руке у B; B не отвечает 60 с → решает AI; искусственный рассинхрон (debug) → восстановление.
Рассинхрон: запустить экземпляр B с `-mpdesync` (DevTesting.md) — после броска попап B коротко покажет пересборку, затем B
решает дальше сам; в логе A — `mirror differs at step …, resync`, без `the AI plays`.

## 9. Стоп-условия
Отсоединённые копии юнитов нельзя построить кодом сейва без регистрации в мире → стоп.

## 10. Не делать
Применять итог на зеркале; исполнять свой ввод зеркала до подтверждения; наземный бой.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
