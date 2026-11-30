# S05 — Мост в игру: сервисы, роль машины, маршрут Remote

**Цель.** Единственная точка, где игра знает о сети: выбор платформы, контекст онлайн-матча,
отображение `PlayerControl` по ростеру, маршрут `Remote` в `PlayerDecisionRouter`.
**Зависит от:** S03 (S04 желателен, но мост обязан работать и без пакета Steam). **Масштаб:** архитектура.
**Читать:** `Players/LocalSeat.cs`, `Players/PlayerControl.cs`, `Players/PlayerSetupData.cs`,
`Core/PlayerDecisionRouter.cs`, `Core/GameSession.cs`, `Setup/MatchStateInventory.cs` + его тест
(`MatchStateInventoryTests`), `Turns/GameTurnController.Handoff.cs`.

## Шаги
1. Папка `Assets/Scripts/Multiplayer/`, namespace `Game.Multiplayer` (Assembly-CSharp, без asmdef).
2. `MultiplayerServices` (static + скрытый `MonoBehaviour`-хост для `Update`, `DontDestroyOnLoad`):
   - `static bool TryInitialize(out string error)`; платформа: если `-mpdev` в аргументах ИЛИ
     (редактор/development-сборка И `PlayerPrefs "mp.platform" == "dev"`) → `"dev"` (мост сам регистрирует
     `DevNetPlatform`), иначе `"steam"` через `NetPlatformRegistry.TryCreate`. Нет регистрации (пакет не
     установлен) или `TryInitialize` неуспешен → ошибка «Steam is not running». **Никаких `#if STEAMWORKS_NET`
     в Assembly-CSharp** — define там не существует.
   - **2а. Отдельный профиль на экземпляр в Dev.** Сейчас профиль коллекции, кампания и сейвы лежат прямо в
     `Application.persistentDataPath` (`ProgressionContext` → `CollectionProfileStore`, `CampaignMatchBridge.Store`,
     `MatchSaveApplication`). Ввести одну точку `Core/ProfileStorage.cs`: `public static string Root` —
     по умолчанию `persistentDataPath`; при `-mpdev -mpid <n>` — `persistentDataPath/DevProfiles/<n>`
     (создать каталог). Заменить **все** прямые обращения (поиск `persistentDataPath` по `Assets/Scripts`;
     на 2026-11-29 — `ProgressionContext`, `CampaignMatchBridge`, `MatchSaveApplication` в двух местах)
     на `ProfileStorage.Root`. Офлайн-путь не меняется.
   - свойства `Identity`, `Lobbies`, `Transport` (создаётся при создании/входе в лобби), `Session`
     (`HostSession` или `ClientSession`), `Codec` (`NetMessageCodec` + `NetMessages.RegisterAll`).
   - `Update` → `Lobbies.Tick()`, `Session?.Tick(nowMs)`.
   - `Shutdown()` — закрыть сессию/транспорт/лобби (выход в меню, выход из игры).
   - чтение `+connect_lobby <id>` и `-mpname/-mpid` из `Environment.GetCommandLineArgs()` — здесь.
3. `NetMatchContext` (static): `IsOnline`, `IsHost`, `MatchId`, `LocalPlayerId`,
   `IReadOnlyDictionary<string, NetPeerId> PeersByPlayerId`, `PlayerSetupData LocalPlayer`
   (поиск по `GameSession.Players`), `NetPeerId PeerOf(PlayerSetupData)`, `PlayerSetupData PlayerOf(NetPeerId)`,
   `Begin(matchId, localPlayerId, peers, isHost)`, `End()`. Добавить запись в
   `MatchStateInventory` с подходящим `MatchStateKind` (контекст живёт весь онлайн-матч и
   сбрасывается при выходе из матча: `End` вызывается из `GameSession.ClearMatch` — проверить, что
   тест инвентаря проходит).
4. `OnlineControlMapper.Apply(IList<PlayerSetupData> players)`: для каждого человека
   (`IsHuman`) — `Control = playerId == LocalPlayerId ? LocalHuman : RemoteHuman`; AI не трогать.
   Вызывается: после построения ростера старта (S09) и после декодирования каждого снимка (S10).
5. `LocalSeat` в онлайне: `SoleLocalHuman()` уже возвращает единственного `LocalHuman` — с маппером
   (ровно один `LocalHuman` на машине) сиденье автоматически = локальный игрок. Изменений в
   `LocalSeat` не требуется; добавить тест, подтверждающий это (2 человека: Local + Remote → `Current` = Local).
6. `PlayerDecisionRouter` — **переписать** развилку `RemoteHuman`:
   - `DecisionRoute` + значение `Remote`;
   - `Route(owner, seat)`: `RemoteHuman` → `DecisionRoute.Remote` (вместо исключения);
   - `EncounterHandoffTarget`: `RemoteHuman` пропускается (экран ему не передают; участие удалённого
     человека в бою решает S15/S17) — вместо исключения;
   - новое свойство `public static IRemoteDecisionChannel Remote { get; set; }` (интерфейс в
     `Core/IRemoteDecisionChannel.cs`, пустой контракт на этом этапе: `bool IsAvailable { get; }`).
   - все вызывающие места (`AviationCombatPresenter.Present`, `TurnOrderPopupUI`, `BattleScreenUI`)
     найти поиском `PlayerDecisionRouter.` и для `Remote` временно выбрать **политику AI** (то же,
     что ветка `Ai`), отметив в `PROGRESS.md` → «Временное». `TakeScreenFor` при `Remote` — `yield break`.
7. `GameTurnController.BeginPlayerTurn` пока **не менять** (исключение для `RemoteHuman` остаётся до S11).

## Тесты
- `PlayerDecisionRouterTests` (существующие + новые): `RemoteHuman` → `Remote`; `EncounterHandoffTarget`
  с Remote-участником не бросает и возвращает локального человека/null по правилам.
- `OnlineControlMapperTests`: 3 человека + AI, локальный — второй → Local/Remote/Remote/Ai.
- `LocalSeatOnlineTests`: см. шаг 5.
- `MatchStateInventoryTests` — зелёный.

## Критерии приёмки
- [ ] В игровом коде вне `Assets/Scripts/Multiplayer/` и `Assets/Scripts/UI/Multiplayer/` нет `using Game.Net`. - [ ] Одиночная игра и хотсит — без изменений
  (существующие тесты роутера/сиденья зелёные). - [ ] PROGRESS.md (+ строка «Временное»).
