# S18 — Таймер хода, отключения, пауза, переподключение, замена на AI

**Цель.** Матч переживает обрывы связи и бездействие: таймер хода из лобби, пауза только когда нужен
отсутствующий игрок, переподключение по снимку, замена на AI по решению хоста. Выход хоста — аккуратное
прерывание.
**Зависит от:** S11 (S13, S15, S17 — для таймаутов решений/боёв уже есть). **Масштаб:** новая функция.
**Читать:** `Net/Core` сессия (S02: `MemberLost`, `MemberReturned`, токены), `Multiplayer/OnlineTurnCoordinator.cs`,
`Turns/GameTurnController.cs` (`BeginPlayerTurn` — ветка AI, `RunAiTurnAfterTurnStartAntiAir`),
`Core/GameSession.cs` (`AssignAiDecks` — AI с колодой коллекции через `MatchLoadout`), `Ai/AiHandData.cs`
(`AiHandRegistry`, `MatchHands`), `Ai/AiTurnController.cs` (что нужно AI на старте хода), Protocol.md §3.4, §3.9.

## Шаги — таймер
1. `TurnTimerState` (ядро): дедлайн UTC, пауза/возобновление с остатком. Хост — источник; `TurnTimer`
   рассылается при старте хода человека, паузе, возобновлении. AI-ходы без таймера.
2. Пауза таймера: пока ждём удалённое решение/ввод боя другого человека (`RemoteDecisionChannel`,
   `BattleNetSession`) и во время `MatchPaused`.
3. Показ: в свой ход — `UI/Multiplayer/TurnTimerUI.cs` (метка рядом с End Turn, поле — UI_Assembly.md;
   последние 30 с — красным, звук `GameAudioManager` 10 с); в чужой — остаток в `popupPanel.ShowForOther(player, "1:23")`.
4. Истечение у клиента-арендатора: флаг `TimeUp`; как только `CanSaveMatch(out _)` истинно — тот же путь,
   что кнопка End Turn (`OnEndTurnClicked` → `TrySubmitLocalTurn`), без участия игрока; во время боя —
   дождаться его конца. У хоста для своего человека — то же через `OnEndTurnClicked`.
5. Жёсткий срок на хосте: дедлайн + 90 с без `TurnSubmitted` → `LeaseRevoked(Timeout)` → канон начала хода
   этого игрока применяется у хоста → ход считается пропущенным: `CompleteRemoteTurn` (ход заканчивается
   без действий игрока) + системное сообщение «<ник>'s turn timed out».

## Шаги — отключения
6. `Multiplayer/DisconnectCoordinator.cs` (хост):
   - `MemberLost(peer)`: игрок помечается `Lost` (чат: «lost connection»). **Пауза только если он нужен
     сейчас**: он арендатор, или ждём его решения/ввода боя, или наступает его ход. Тогда `MatchPaused(player,
     deadline = now + 180 с)`; таймер хода на паузе; AI-ходы и ходы других **не** идут, пока пауза.
   - `MemberReturned(peer)` (переподключение по токену): `ChatHistory`, последний `CanonUpdate`,
     текущий `TurnStarted`, `TurnTimer`; если он арендатор и его процесс сохранил ход (тот же `leaseId` в `Hello`
     → поле `activeLeaseId` добавить в `Hello`, Protocol.md §3.1) — продолжает ход; иначе — повторная
     `LeaseGranted` с каноном начала хода. `MatchResumed`.
   - Решение хоста (кнопки оверлея, доступны сразу, выделены по истечении срока): «Replace with AI»,
     «Wait 3 more minutes», «Save and quit» (активна после S19).
7. **Замена на AI** (`ReplaceWithAi(player)`) — сначала анализ в отчёте (таблица «что есть у человека / что
   нужно AI»): `Control = Ai`; рука человека (`owner.Hand`, `PlayerHandData`) → рука AI (`AiHandRegistry`):
   найти существующий способ (`MatchHands` в `AiHandData.cs`) или написать **один** метод преобразования
   рядом с ним; `AiBlueprints` из `MatchLoadout` — тем же кодом, что `AssignAiDecks` (ветка «AI с колодой
   коллекции»); `BlueprintQuota` → null (как у AI); память AI (`AiMapMemory`, `AiReconMemory`, …) —
   инициализация как для AI на старте матча (найти, где она создаётся, вызвать то же). Если он арендатор:
   его ход начинается заново как ход AI **без** повторных стартовых эффектов (`StrategicTurnEffects.BeginPlayer`
   уже применён в каноне начала хода): вынести AI-ветку `BeginPlayerTurn` в `PresentAiTurnStart(player)` и
   вызвать её. `PlayerReplacedByAi` всем; данные лобби/чат.
   Изменение баланса для замещённого игрока (AI производит по `AiBlueprints` без квоты человека) —
   указать владельцу в отчёте.
8. Вернувшийся после замены — наблюдатель (Q3 по умолчанию): `LocalPlayer` — тот же id, вид — его туман,
   аренды нет, ходит AI.
9. **Выход хоста:** клиент — `HostLost` или `MatchAborted(HostLeft)` → сообщение «The host left the match»
   → в меню; `NetMatchContext.End`, `MultiplayerServices.Shutdown`. Миграцию владельца лобби Steam
   игнорировать (клиенты выходят из лобби).
10. Переподключение после перезапуска игры: при входе в онлайн-матч клиент сохраняет в `PlayerPrefs`
    `mp.reconnect.<lobbyId>` = токен + matchId; браузер лобби показывает для лобби `In game` с таким токеном
    кнопку «Rejoin». Токен удаляется при нормальном конце матча/выходе.

## Тесты
- `TurnTimerStateTests` (пауза/остаток/дедлайн).
- `DisconnectPolicyTests` (чистая логика «нужен ли он сейчас»): Lost не-арендатор без решений → без паузы;
  арендатор → пауза; наступил его ход → пауза.
- `ReplaceWithAiTests` (EditMode, фикстуры AI): после замены `AiTurnController.RunTurn` для этого игрока
  проходит ход без исключений; рука перенесена (число карт и ключи).
- `ReconnectTests` (Loopback): обрыв арендатора → возврат с тем же leaseId → ход продолжается; без него →
  повторная аренда.

## Ручная проверка (владелец)
Таймер 2 мин: бездействие → ход завершается сам. Закрыть клиента посреди своего хода → у остальных пауза,
запуск клиента → Rejoin → ход заново. Замена на AI → AI доигрывает. Хост закрыл игру → клиенты в меню с сообщением.
