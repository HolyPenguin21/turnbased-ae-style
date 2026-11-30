# S07 — Окно выбора лобби в главном меню

**Цель.** Кнопка «Multiplayer» в главном меню открывает браузер лобби: список, фильтры, обновление,
создание (с видимостью/паролем/настройками/загрузкой MP-сейва), вход (с паролем), приглашения Steam.
**Зависит от:** S05, S06. **Масштаб:** новая функция + правка меню.
**Читать:** `UI/Menus/MainMenuController.cs` (как открываются панели, `UIFocusUtility.SetModal`,
`CollectionScreensUI.ShowMessage`), `UI_Assembly.md` («LobbyBrowserWindow», «LobbyCreateDialog»,
«LobbyPasswordPrompt»), Protocol.md §4.

## Поведение окна
| Элемент | Поведение |
|---|---|
| Заголовок | «Multiplayer» + имя платформы и ник (`Steam: <ник>` / `Dev: <ник>`) |
| Список | строки: замок (пароль), значок «друг» (лобби друга — `LobbyInfo.IsFriendLobby`, приходят отдельным поиском, S04 шаг 10), название, хост, `игроки/макс`, карта, биом, таймер, «In game» серым (вход запрещён, кроме переподключения S18). Сортировка: лобби друзей, затем свободные, затем по названию |
| Фильтры | «Show full», «Show password-protected» (переключатели, сохраняются в `PlayerPrefs`) |
| Refresh | повторный поиск; во время поиска кнопка неактивна, в списке «Searching…» |
| Join | активна, если выбрана строка и лобби не полное/не в игре; пароль → `LobbyPasswordPromptUI` |
| Create | открывает `LobbyCreateDialogUI` |
| Back / Esc | закрыть, вернуть главное меню |
| Ошибки | `CollectionScreensUI.ShowMessage(transform, текст)`: «Steam is not running», «Lobby is full», «Wrong password», «Version mismatch», «Host is not responding» |

Диалог создания: название (по умолчанию `"<ник>'s game"`), видимость (Public / Friends only /
Invite only), пароль (необязателен, только для Public/Friends), кол-во слотов (2–4), карта
(`MapSize`), биом (`Biome`), таймер хода (Off / 2 / 5 / 10 мин), «Load saved online match…»
(список MP-сейвов, активируется в S19; до S19 скрыт). Create → лобби создано → сразу открывается
детальное окно (S08) хостом.

## Шаги
1. `Multiplayer/LobbyController.cs` (не MonoBehaviour; владеет логикой, UI только отображает):
   - `Search(filter, callback)`, `Create(LobbyCreateRequest, callback)`, `Join(LobbyInfo, password, callback)`,
     `Leave()`;
   - Create: `MultiplayerServices` создаёт транспорт, `HostSession.Start(passwordHash, max, buildHash)`,
     `Lobbies.Create(...)` + данные лобби (Protocol.md §4);
   - Join: `Lobbies.Join` → адрес хоста → `ClientSession.Connect(address, имя, sha256(пароль))` → ждать
     `Welcome`/`Reject` (таймаут 15 с → «Host is not responding», выйти из лобби Steam).
   - `buildHash` — один статический метод `NetBuildInfo.Hash` (Protocol.md §2) в мосте.
2. `UI/Multiplayer/LobbyBrowserUI.cs`, `LobbyBrowserRowUI.cs`, `LobbyCreateDialogUI.cs`,
   `LobbyPasswordPromptUI.cs` — поля по UI_Assembly.md. Выпадающие списки карты/биома заполняются
   из enum так же, как `GameSetupController.PopulateMapDropdowns` — **вынести** этот метод в общий
   статический помощник (`UI/Utilities/MapOptionsDropdowns.cs`) и вызвать из обоих мест (без копии).
3. `MainMenuController`: `[SerializeField] LobbyBrowserUI lobbyBrowser;` метод `OnMultiplayerClicked()`
   (подключается к кнопке в сцене владельцем): `MultiplayerServices.TryInitialize(out err)`; при ошибке —
   сообщение; иначе `mainMenuPanel.SetActive(false)` + `lobbyBrowser.Show(onClosed: вернуть меню)`.
   Кнопку «Multiplayer» добавляет в сцену владелец (UI_Assembly.md). Пустая ссылка — кнопка ничего не ломает.
4. Приглашение Steam: при `+connect_lobby <id>` на старте или `JoinRequestedExternally` в меню —
   `MainMenuController` открывает браузер и сразу `Join(id)`. В матче (одиночном) приглашение
   показывает сообщение «Finish or leave the current match to join».
5. `MainMenuController.Update` (Space = New Game) не должен срабатывать при открытом браузере —
   браузер регистрируется как модал (`UIFocusUtility.SetModal`) — проверить.

## Тесты
UI не тестируется. Логика: `LobbyControllerTests` на Loopback + фиктивном `ILobbyService`
(в тестах): create → search видит; join с неверным паролем → ошибка «Wrong password»; таймаут хоста.

## Ручная проверка (владелец)
Dev: экземпляр A создаёт лобби (с паролем и без), B видит в списке, фильтры работают, вход с паролем.
Steam (2 ПК): то же + Friends only виден только другу, Invite only — только по приглашению.
