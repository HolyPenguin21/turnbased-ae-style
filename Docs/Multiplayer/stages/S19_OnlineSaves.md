# S19 — MP-сохранения и продолжение онлайн-матча

| Поле | Значение |
|---|---|
| Цель | хост сохраняет онлайн-матч (авто и вручную), позже создаёт лобби из сохранения; игроки занимают свои слоты по SteamID; отсутствующих можно заменить AI |
| Зависит от | S18b |
| Масштаб | новая функция |
| Объём | ~3 новых файла, ~6 изменённых, ~700 строк + тесты |
| Офлайн-поведение | не меняется (формат одиночного сейва и `MatchSaveSchema.Hash` те же) |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Saves/MatchSaveStore.cs` | `MatchSaveStore(directory)`, `Save/Load/Slots/Delete`, карантин |
| `UI/Panels/MatchSaveSlotsUI.cs` | окно слотов (переиспользовать с другим каталогом) |
| `UI/Panels/GameMenuPanelUI.cs` | «Save» (S11c сделал неактивной в онлайне) |
| результаты S10b (`OnRestoreCompleted`, `LastPublished`), S11a/b (`LeaseRecord.EliminatedBefore`, `ConcludeRemoteTurn`, `AdvanceAfterRemoteTurn`), S18b (`AiTakeover`, `PresentAiTurnStart`) | |
| `Turns/GameTurnState.cs:38–46` | `ValidateHumanTurn`: текущий обязан быть живым человеком |
| `Protocol.md` §3.4 п. 3 (`Applying → Accepted → Completed`), §4 (`mpsave`) | |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/OnlineMatchSave.cs` | конверт MP-сейва |
| `Assets/Scripts/Multiplayer/OnlineMatchSaveStore.cs` | поверх `MatchSaveStore` |
| `Assets/Scripts/Multiplayer/OnlineMatchContinuation.cs` | порядок продолжения |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `UI/Panels/GameMenuPanelUI.cs` | «Save» хоста → слоты MP |
| `UI/Panels/MatchSaveSlotsUI.cs` | параметр каталога/кодека (без дублирования окна) |
| `UI/Multiplayer/LobbyCreateDialogUI.cs`, `LobbyRoomUI.cs` | «Load saved online match…», режим продолжения |
| `Net/Core/Lobby/LobbyRules.cs` | режим продолжения (фиксированные слоты) |
| `Multiplayer/DisconnectCoordinator.cs` | «Save and quit» |
| `Multiplayer/OnlineTurnCoordinator.cs` | автосохранение |
### Запрещено трогать
Формат одиночного сейва, `GameTurnState`.

## 3. Контракты (C#)
```csharp
namespace Game.Multiplayer
{
    public enum ResumeAction { None, CompleteTurn }
    [System.Serializable] public sealed class OnlineMatchSave
    {
        public int mpFormat = 1;
        public string matchId, savedUtc, currentPlayerId;
        public int round; public int phase;                     // SnapshotPhase
        public ResumeAction resumeAction;
        public string[] eliminatedBefore;                       // только при CompleteTurn
        public RosterEntry[] roster;                            // playerId, peer (ulong), nickname, wasAi
        public int mapSize, biome, timerSeconds;
        public string saveBase64;                               // байты MatchSaveCodec.Capture (перспектива — текущий игрок)
        [System.Serializable] public sealed class RosterEntry { public string playerId; public ulong peer; public string nickname; public bool wasAi; }
    }
    public sealed class OnlineMatchSaveStore
    {
        public OnlineMatchSaveStore();                          // каталог Path.Combine(ProfileStorage.Root, "MpMatches")
        public void SaveAuto(OnlineMatchSave s); public void Save(int slot, OnlineMatchSave s);
        public OnlineMatchSave Load(int slot, out string notice); public int[] Slots();
    }
    public static class OnlineMatchContinuation
    {
        public static void StartAsHost(OnlineMatchSave save, System.Collections.Generic.IReadOnlyCollection<string> replaceWithAi);
        // Вызывается из OnlineTurnCoordinator.OnRestoreCompleted, когда активно продолжение.
        public static void AfterRestore();
    }
}
```

## 4. Шаги
1. **Хранилище** — тот же `MatchSaveStore` с каталогом `MpMatches`; конверт `OnlineMatchSave` сериализуется `MatchSaveJson`
   в байты и пишется через `MatchSaveStore.Save` (второе хранилище файлов не писать).
2. **Точки сохранения** (принятый `Settled` клиента снят **до** завершающих эффектов хода — как есть его писать нельзя):
   - **автосохранение** (слот `auto`): при каждом `PublishCanon` фазы `AwaitingConfirmation` (начало хода любого человека) —
     `resumeAction = None`;
   - **принятый ход клиента** пишется только в состоянии журнала `Accepted` (снимок успешно восстановлен у хоста и закреплён
     `CommitCanon`, но `ConcludeRemoteTurn` ещё не выполнен), с `resumeAction = CompleteTurn` и
     `eliminatedBefore = lease.EliminatedBefore`. В состоянии `Applying` сохранение берёт `LastPublished` (канон начала хода,
     `resumeAction = None`) — снимок, который хост ещё не принял, в сейв не попадает никогда;
   - **финальная сдача** (S11b, `Final == true`) не пишется никогда; конец матча удаляет `auto` (S20);
   - **ручное сохранение** хоста: в свой ход — текущее состояние (`CanSaveMatch(Settled)`, `resumeAction = None`); в остальное
     время — последний опубликованный канон (`LastPublished`, его фаза);
   - **«Save and quit»** (оверлей S18b) — последний опубликованный канон + `MatchAborted(HostLeft)`.
3. **Окно слотов:** `MatchSaveSlotsUI.Show(config, …)` получает источник слотов (`IMatchSaveSlotsSource` с реализациями
   «одиночные» и «онлайн») — вынести из окна прямую работу с `MatchSaveApplication`; одно окно, два источника.
4. **Создание лобби из сейва:** `LobbyCreateDialogUI` → «Load saved online match…» (кнопка видима) → список MP-сейвов
   (раунд, игроки, дата) → `LobbyState.MpSaveMatchId = matchId`; данные лобби `mpsave = matchId`.
5. **Комната в режиме продолжения** (`LobbyRules`): слоты фиксированы из `roster`; фракция/цвет/колода не меняются (только
   Ready); вошедший с `peer` из ростера занимает свой слот; чужой peer → `Reject(MatchInProgress)` с текстом «This lobby
   continues a saved match you are not part of»; хост может отметить отсутствующий слот «AI».
6. **Порядок продолжения** (`OnlineMatchContinuation`) — замена на AI только **после** восстановления (иначе
   `ValidateHumanTurn` отклонит снимок, если заменяют текущего):
   ```text
   StartAsHost(save, replace):
     roster: все люди остаются людьми (отсутствующие — RemoteHuman); MatchStart{ IsContinuation = true, FirstCanonSeq = последний+1, … }
     все загружают сцену; хост: TryPrepareRestore(Decode(save.saveBase64), config, phase, mayAct: false) → сцена
   AfterRestore() (из OnRestoreCompleted):
     а) если save.resumeAction == CompleteTurn:
            continues = turns.ConcludeRemoteTurn(current, save.eliminatedBefore)   // итог выбывания — ровно один раз
            if (!continues) return                                                 // матч окончен (MatchFinished разослан)
     б) для каждого playerId из replace: AiTakeover.ReplaceWithAi(player, config, isStartingTurn: false)
     в) запуск хода:
            CompleteTurn → turns.AdvanceAfterRemoteTurn()    // следующий ход — свежий BeginPlayerTurn; заменённый игрок
                                                              // уже AI → обычный AI-ход (торговля открывается BeginPlayer для AI)
            None, фаза AwaitingConfirmation, текущий в replace → торговля: PlayerRootRegistry.FindFor(current).BeginTradeTurn();
                                                              turns.PresentAiTurnStart(current)
            None, иначе по фазе: текущий удалённый человек → выдать аренду (как OnHumanTurnStarting для Remote);
                                 свой человек хоста → свой ход (ResumeGame с mayAct уже показал наблюдателя → вызвать
                                 PresentHumanTurnStart через ITurnAuthority-метод моста); остальным → CanonUpdate
     г) нумерация канонов продолжается с FirstCanonSeq
   ```
   Для `None` + свой человек хоста: продолжение восстанавливает с `mayAct: false` (одно правило для всех), затем мост вызывает
   `GameTurnController.ResumeLocalTurn(phase)` — **добавить** `internal` метод, который выполняет ветку «`mayAct` и локальный»
   из `ResumeGame` (вынести её в этот метод и вызывать из `ResumeGame`, без дублирования).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `OnlineMatchSaveStoreTests.RoundTripAndQuarantine` | запись/чтение; испорченный файл → карантин как у `MatchSaveStore` |
| `ContinueLobbyRulesTests` | слоты из ростера; чужой peer → `MatchInProgress`; отсутствующий → AI |
| `OnlineResumePointTests.AutoSaveNeverWritesAcceptedSettled` | после принятия хода клиента автосохранение не вызвано до следующего `AwaitingConfirmation` |
| `ContinueCompleteTurnWithReplacementTests` (приёмка) | сейв `CompleteTurn`: в сданном ходу клиент уничтожил цитадель соперника (выбывание не объявлено), следующий игрок отмечен «AI» → `PlayerEliminated` ровно один, следующий ход сразу ведёт AI, аренда ему не выдаётся |
| `ContinueWithReplacedCurrentTests` | сейв `AwaitingConfirmation`, текущий отмечен «AI» → снимок проходит проверку, ход идёт как AI, стартовые эффекты не повторены, первый обмен ресурсов AI проходит |
| `…CompleteTurnNoReplacement` | `CompleteTurn` без замен → ход сдавшего не возобновляется; `ConcludeRemoteTurn` один раз |
| хеш схемы одиночного сейва | не изменился |

## 6. Ожидаемый результат
Онлайн-матч можно сохранить и продолжить с того же хода; отсутствующих заменяет AI.

## 7. Критерии приёмки
- [ ] Тесты §5 зелёные. - [ ] Одно окно слотов для двух источников.

## 8. Ручная проверка (владелец)
Онлайн 2 раунда → хост «Save» → все выходят → «Load saved online match» → клиент входит в свой слот → Start → матч с того же хода,
туман/руки/ресурсы на месте. То же, но клиента нет → «AI» → AI доигрывает его ходы.

## 9. Стоп-условия
`MatchSaveSlotsUI` нельзя развязать с `MatchSaveApplication` без смены поведения одиночных слотов → стоп.

## 10. Не делать
Писать принятый `Settled` клиента без `CompleteTurn`; заменять на AI до восстановления; второе окно слотов.

## 11. Чек-лист прогресса
- [ ] 1 - [ ] 2 - [ ] 3 - [ ] 4 - [ ] 5 - [ ] 6 - [ ] тесты - [ ] PROGRESS.md
