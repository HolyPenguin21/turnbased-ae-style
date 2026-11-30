# S15 — Испытание (challenge) по сети: живое участие удалённой стороны

**Цель.** Испытание с жетонами судьбы и тактиками (`BattleChallengeSession` + `BattleAttackPopupUI`),
где одна сторона — человек на другой машине (авиаудар по армии B, перехват и т.п.): обе стороны
принимают свои решения вживую. Механизм — общий для S17: **один метод исполнения ввода** +
детерминированный повтор по seed на зеркале + контрольная сумма.
**Зависит от:** S13. **Масштаб:** изменение архитектуры ввода испытания.
**Читать:** `Combat/BattleChallengeSession.cs` (весь), `Combat/ChallengeResolver.cs`,
`UI/BattleScreen/BattleAttackPopupUI*.cs` (как попап вызывает `Roll`, `TryPlayTactic`, `TrySpend`,
`TryNextFateTurn`, `ReportFateTurn`, `TryAccept`, `ResolveAiDecisions`), `Aviation/AviationCombatPresenter.cs`
(ветка `ChallengeRequest`), `Aviation/AviationCombatOperation.cs` (`ChallengeRequest`),
`Saves/MatchWorldCodec.cs` + `MatchWorldCapture.cs` (как пишутся юниты и руки тактик), Protocol.md §3.7.

## Шаги
1. **Единый ввод (рефактор, отдельный коммит, офлайн тот же):**
   `Combat/ChallengeInput.cs`:
   ```csharp
   public enum ChallengeInputKind { Roll, PlayTactic, SpendFate, EndFateTurn, Accept }
   public readonly struct ChallengeInput { Kind; bool DefenderSide; long CardRuntimeId; bool Spent; }
   ```
   `BattleChallengeSession.Execute(ChallengeInput input, out ChallengeInputResult result)` — вызывает
   существующие `Roll / TryPlayTactic / TrySpend / ReportFateTurn / TryAccept`. `BattleAttackPopupUI`
   (все места, где игрок/AI меняет сессию) переписать на `Execute`. `ResolveAiDecisions` тоже
   формирует `ChallengeInput` и исполняет через `Execute` (один путь для AI, человека, сети).
   Событие `event Action<ChallengeInput> InputExecuted` в сессии.
   `ulong Digest()` — хеш состояния (жетоны обеих сторон, судьба, модификаторы, флаги тактик, фаза).
2. **Случайность испытания по seed:** конструктор уже принимает `Func<int,bool[]> rollTokens`. В онлайне
   передавать `SeededTokenRoller(seed).Roll` (`System.Random(seed)`, 50/50 на жетон — та же семантика,
   что `ChallengeResolver.RollTokens`). Офлайн — по-прежнему `ChallengeResolver.RollTokens` (не менять).
   Проверить, что внутри сессии нет других источников случайности.
3. `Multiplayer/EncounterSetupCodec.cs` — снимок участников **без ссылок на мир зеркала**: юниты сторон
   (тем же DTO, что пишет сейв — вынести метод из `MatchWorldCapture`, не копировать), владельцы по
   `PlayerId`, руки тактик обеих сторон (DTO сейва), параметры конструктора сессии (режим, пулы, судьба,
   отступление, `tacticsCritical`), `seed`. Обратное построение — отсоединённые `UnitData`/`CardData`
   тем же кодом восстановления, что при загрузке (фабрики `UnitData.Restore` и т.п.), без регистрации в мире.
   `AbilityMagnitudes` берётся из локального `GameConfig` (сборки одинаковы — buildHash).
4. **Источник ввода стороны.** В `BattleAttackPopupUI` развилка «сторона решает здесь / AI» (после S11 —
   `PlayerControlRules.IsDecidedHere`) расширяется третьим случаем через интерфейс
   `Combat/IChallengeInputSource.cs`: `bool Owns(bool defenderSide); IEnumerator NextInput(bool defenderSide, Action<ChallengeInput> got)`.
   Реализация `Multiplayer/ChallengeMirror.cs`:
   - **Авторитет** (машина-арендатор): при начале испытания, где сторона — `RemoteHuman`: `seed`, сессия с
     `SeededTokenRoller`, `EncounterOpen(kind=Challenge, seed, setup)` удалённому участнику;
     ход удалённой стороны → ждать `EncounterInput` (таймаут 60 с → `ResolveAiDecisions` для этой стороны
     до конца); каждый исполненный ввод (любой стороны, включая `Roll`) → `EncounterStep(input, Digest())`;
     итог → `EncounterClose(result)`.
   - **Зеркало** (машина владельца удалённой стороны): по `EncounterOpen` построить сессию из setup с тем
     же seed, открыть `BattleAttackPopupUI` (тот же попап) — своя сторона интерактивна, вторая ждёт шагов;
     свой ввод → `EncounterInput` (не исполнять локально до прихода `EncounterStep` — авторитет мог отклонить);
     `EncounterStep` → `Execute` + сверка `Digest`. Попап закрывается по `EncounterClose`, результат
     показывается тем же экраном итога, что офлайн.
   - **Пересинхронизация** (Protocol.md §3.7) — общий для S15 и S17 класс `Multiplayer/EncounterJournal.cs`:
     авторитет хранит все принятые вводы с их digest; зеркало при несовпадении → `EncounterResyncRequest`;
     авторитет приостанавливает испытание (ход удалённой стороны не начинается) и шлёт `EncounterResync(journal)`;
     зеркало **пересоздаёт** сессию из того же setup и seed, проигрывает журнал через `Execute`, сверяя каждый
     digest; совпало → `EncounterResynced(encounterId, restoredStepSeq, digest)`; авторитет сверяет номер шага и
     digest со своими и только тогда снимает паузу — своя сторона зеркала снова интерактивна; не совпало (или
     авторитет не подтвердил digest) → `EncounterFallback`,
     авторитет решает за эту сторону политикой AI (`ResolveAiDecisions`), зеркало показывает ход и итог.
   - Итог испытания в мир применяет **только** авторитет (зеркало — отсоединённые копии, в свой мир не пишет).
5. Места запуска с удалённым участником: `AviationCombatPresenter.Present` (`ChallengeRequest`) — вместо
   временного AI (S11) включить зеркало. Испытания внутри наземного боя — в S17. Испытание
   исследований/производства — только свой ход, без удалённой стороны (проверить и указать в отчёте).
6. Наблюдатели (третьи игроки) — только `BattleAt`/`Strike` из ленты (S14).

## Тесты
- `ChallengeInputReplayTests`: записать вводы офлайн-сессии с `SeededTokenRoller(42)` → повторить на
  новой сессии с тем же seed и той же фикстурой → одинаковые `Digest` после каждого шага и одинаковый итог.
- `ChallengeExecuteParityTests`: `Execute` даёт те же результаты, что прямые вызовы (до рефактора) —
  существующие `TacticChallenge*`, `FateDuel*`, `BattleFastResolve*` зелёные.
- `EncounterSetupCodecTests`: юниты/руки → bytes → отсоединённые копии с теми же ключами, id, пулами.
- `ChallengeResyncTests` (приёмка пересинхронизации): зеркалу искусственно испорчено состояние (debug-хук меняет
  жетон после шага) → `EncounterResyncRequest` → пересборка из журнала → `EncounterResynced` → авторитет снимает
  паузу только после него, своя сторона снова принимает ввод; новое зеркало (как после перезапуска) из повторного
  `EncounterOpen` + журнала восстанавливается тем же путём; испорчен setup (иной пул) → пересборка не помогает → `EncounterFallback`, итог одинаков.

## Ручная проверка (владелец)
Dev: A наносит авиаудар по армии B (с тактикой в руке у B) → у B открывается попап испытания, B
играет тактику/тратит судьбу, A видит это; итог одинаков у обоих. B не отвечает 60 с → решает AI.
