# S20 — Конец матча, награды, полировка, подготовка к релизу в Steam

| Поле | Значение |
|---|---|
| Цель | награды по MP-D4, выбывший — наблюдатель или выход, уведомление «твой ход», rich presence, отладка сети, чек-лист своего AppID |
| Зависит от | S12, S14b, S19 (через них — все этапы) |
| Масштаб | изменение поведения + полировка |
| Объём | ~4 новых файла, ~5 изменённых, ~600 строк + тесты |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Progression/MatchAccountOutcome.cs` | `OnEliminated`, `OnMatchFinished`, `HasPublished`, `Reset` |
| `Turns/GameTurnController.cs` | `PublishOutcome`, `ConcludeElimination` (S11b), `_accountOutcome` |
| `UI/Collection/CollectionRewardUI.cs:140–155` | `returnToMenu` |
| `Progression/RewardService.cs` | дедупликация по `matchId` |
| `Ai/AiDebugLog.cs`, `Combat/BattleDebugLog.cs` | образец отладочного лога |
| результаты S11b (сообщения итога), S04 (`SteamNetPlatform`) | |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Multiplayer/OnlineMatchOutcome.cs` | награда локального игрока |
| `Assets/Scripts/Multiplayer/WindowAttention.cs` | мигание окна (Windows) |
| `Assets/Scripts/Multiplayer/MpDebugLog.cs` | `Logs/MpDebug.log` |
| `Assets/Scripts/Net/Dev/NetConditionsSimulator.cs` | задержка/обрывы для dev |
| тесты §5 | |
### Изменить
| Файл | Что |
|---|---|
| `Progression/MatchAccountOutcome.cs` | онлайн-правило (метод, не второй класс) |
| `Turns/GameTurnController.cs` | онлайн-награды через `OnlineMatchOutcome` вместо выключения из S11b |
| `UI/Collection/CollectionRewardUI.cs` | онлайн: «Watch»/«Leave» вместо завершения матча |
| `Net/Steam/SteamNetPlatform.cs` | rich presence |
| `Multiplayer/OnlineTurnCoordinator.cs` | удалить `auto` MP-сейв по `MatchFinished` |
### Запрещено трогать
Правила наград офлайн и в кампании; Библиотеку (онлайн не размещается).

## 3. Контракты (C#)
```csharp
namespace Game.Progression
{
    public sealed partial class MatchAccountOutcome
    {
        // Онлайн: результат только для локального игрока. Выбыл он → поражение (его фракция) сразу;
        // победил он → победа; победил другой → поражение, если ещё не выдано. Одна награда на матч.
        public ParticipantResult? OnOnlineEliminated(string matchId, PlayerSetupData eliminated, PlayerSetupData local);
        public ParticipantResult? OnOnlineFinished(string matchId, PlayerSetupData winnerOrNull, PlayerSetupData local);
    }
}
namespace Game.Multiplayer
{
    public static class WindowAttention { public static void Flash(); }        // #if UNITY_STANDALONE_WIN && !UNITY_EDITOR — FlashWindowEx; иначе пусто
    public static class MpDebugLog { public static void Write(string line); } // только Debug.isDebugBuild
}
```

## 4. Шаги
1. **Награды онлайн:** клиент и хост по `PlayerEliminated`/`MatchFinished` вызывают `OnOnlineEliminated/OnOnlineFinished`
   для **своего** игрока → `PublishOutcome(result)`; дедупликация — `RewardService` по `matchId`. Отключение S11b —
   первая строка `GameTurnController.PublishOutcome` (`if (LocalSeat.IsOnline) return;`): онлайн-ветка заменяет его на этот путь (одна точка для хоста и клиента — обработчик сообщения;
   хост вызывает обработчик для себя же).
2. **Экран награды у выбывшего** (`CollectionRewardUI`): онлайн `returnToMenu` не завершает матч для других; кнопки «Watch»
   (остаться наблюдателем: туман — свой последний; Q2 по умолчанию) и «Leave» (`MultiplayerServices.Shutdown` → меню).
   У победителя/в конце — как сейчас, затем «Match finished» → меню; хост закрывает лобби.
3. **Конец матча:** после принятия `MatchFinished` удалить `auto` MP-сейв (S19). Показать награду после применения
   финального снимка (S11b). Подтверждение награды возвращает к осмотру карты. Выход — через меню. Если награда за
   выбывание получена до общего финала, кнопка продолжения оставляет игрока наблюдателем с собственной перспективой.
4. **Уведомление «Your turn»** при неактивном окне (`!Application.isFocused`): звук `GameAudioManager` + `WindowAttention.Flash()`
   (`[DllImport("user32.dll")] FlashWindowEx`, окно — `GetActiveWindow`/`FindWindow` по имени продукта).
5. **Rich presence** (`SteamFriends.SetRichPresence`): `status` = «In lobby (2/4)», «Round 12 — Brynn's turn»; ключ `steam_display`
   — токены (локализация rich presence настраивается в партнёрском кабинете — пункт чек-листа).
6. **Пинг** в комнате лобби и в списке игроков матча (из `RosterUpdate.PingMs`).
7. **`NetConditionsSimulator`** (обёртка `ITransport`): аргумент `-mpsim latency=200,drop=0.02` в dev-сборке — задержка
   доставки и разрыв соединения с вероятностью (для TCP — только задержка и обрывы). Прогнать главный сценарий S11a с 300 мс.
8. **`MpDebugLog`**: соединения, аренды (выдача/сдача/принятие/отказ), каноны (seq, размер, время применения), решения
   (открыто/закрыто/исход), бои (resync/fallback), паузы. Только `Debug.isDebugBuild`.
9. **Тексты ошибок:** таблица «ситуация → сообщение» в отчёт (все места, где пользователь может застрять).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `MatchAccountOutcomeOnlineTests.LocalEliminatedDefeatNow` | выбыл локальный → поражение его фракции |
| `…LocalWinner` | победил локальный → победа |
| `…OtherWinnerDefeatOnce` | победил другой; поражение уже выдано при выбывании → `null` |
| `…OfflineAndHotseatUnchanged` | существующие тесты `HotseatTurnFlowTests` и наград зелёные |

## 6. Ожидаемый результат
Полный онлайн-матч до победы: награды у каждого свои; выбывший наблюдает или выходит.

## 7. Критерии приёмки
- [ ] Тесты §5 зелёные. - [ ] Нет второго класса правил наград.

## 8. Ручная проверка (владелец)
Полный онлайн-матч 3 игрока до победы на разных ПК через Steam: награды у каждого свои, выбывший наблюдает, лобби закрывается;
свёрнутое окно мигает в начале своего хода.

## 9. Стоп-условия
Правило наград онлайн требует изменить офлайн-правило → стоп.

## 10. Не делать
Менять правила наград кампании; размещать Библиотеку.

## Чек-лист релиза в Steam (владелец; агент проверяет готовность кода)
- [ ] Оплачен Steam Direct, получен свой AppID; `SteamConfig.AppId` = свой; `steam_appid.txt` в релизную сборку не кладётся;
      `SteamAPI.RestartAppIfNecessary(AppId)` включён для релиза.
- [ ] Партнёрский кабинет: Steam Networking (ретрансляторы) — включён по умолчанию; rich presence localization; депо Windows x64.
- [ ] Ключ данных лобби `game` оставить.
- [ ] `NetProtocol.Version` и buildHash меняются при несовместимых обновлениях; `Application.version` поднимается в каждой сборке
      с изменёнными правилами в коде (отпечаток контента их не видит).
- [ ] Steam Cloud для `MpMatches`/`Matches` — по желанию.
- [ ] Тест на 2–4 реальных ПК в разных сетях: полный матч, обрыв и переподключение.

## 11. Чек-лист прогресса
- [ ] 1–9 - [ ] тесты - [ ] PROGRESS.md
