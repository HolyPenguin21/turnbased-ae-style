# Сборка UI мультиплеера в редакторе

Правило проекта: UI собирается и настраивается руками в сценах/префабах; код не создаёт UI и не
задаёт геометрию в рантайме. Агент пишет скрипт с полями `[SerializeField]` **ровно с этими именами**
и null-safe поведением; владелец (или агент — только по решению Q4, с проверкой
`Tools/unity-yaml-verify`) собирает иерархию. Стиль — как у существующих окон (`GameSetupPanel`,
`CollectionWindow`, `PopupPanel`): те же шрифты, кнопки, рамки из `Assets/Prefabs/UI/`.

Новые префабы: `Assets/Prefabs/UI/Multiplayer/`. Новые объекты сцен — указаны у каждого окна.

## 1. Главное меню (`Assets/Scenes/MainMenu.unity`)
- Кнопка `MultiplayerButton` в `mainMenuPanel` (рядом с New Game / Campaign) → OnClick
  `MainMenuController.OnMultiplayerClicked`. Назначьте кнопку в `MainMenuController.multiplayerButton` для возврата фокуса.
- `MainMenuController.lobbyBrowser` → объект `LobbyBrowserWindow` (ниже, неактивен по умолчанию).

### LobbyBrowserWindow (`LobbyBrowserUI`)
```
LobbyBrowserWindow (RectTransform, Image-фон, CanvasGroup)   [LobbyBrowserUI]
├─ Header: TitleText (TMP) "Multiplayer"; PlatformText (TMP)          → titleText, platformText
├─ Filters: ShowFullToggle (Toggle); ShowPasswordToggle (Toggle)      → showFullToggle, showPasswordToggle
├─ List: ScrollView → Viewport → Content (VerticalLayoutGroup)        → listContent
│        EmptyText (TMP) "No lobbies found" / "Searching…"            → emptyText
├─ Buttons: RefreshButton, JoinButton, CreateButton, BackButton       → refreshButton, joinButton, createButton, backButton
├─ LobbyCreateDialog (неактивен)                                       → createDialog
└─ LobbyPasswordPrompt (неактивен)                                     → passwordPrompt
поле rowPrefab → префаб LobbyBrowserRow
```
### Префаб LobbyBrowserRow (`LobbyBrowserRowUI`, Button для выбора строки)
`LockIcon (Image)`, `NameText`, `HostText`, `PlayersText`, `MapText`, `TimerText`, `InGameText` (TMP),
`SelectedHighlight (Image)` → `lockIcon, nameText, hostText, playersText, mapText, timerText, inGameText, selectedHighlight, button`.
`FriendIcon (Image)` → `friendIcon` (необязательно; значок лобби друга, S07). `InGameText` — серым («In game»), скрыт
по умолчанию. Кнопка «Rejoin» внутри строки (`RejoinButton` → `rejoinButton`, S18b; необязательно, скрыта до S18b).

### LobbyCreateDialog (`LobbyCreateDialogUI`)
`NameField (TMP_InputField)`, `VisibilityDropdown`, `PasswordField (TMP_InputField, Content Type = Password)`,
`SlotsDropdown (2/3/4)`, `MapSizeDropdown`, `BiomeDropdown`, `TimerDropdown (Off/2/5/10 min)`,
`LoadSaveButton` (S19; скрыт до S19), `CreateButton`, `CancelButton`
→ `nameField, visibilityDropdown, passwordField, slotsDropdown, mapSizeDropdown, biomeDropdown, timerDropdown, loadSaveButton, createButton, cancelButton`.

### LobbyPasswordPrompt (`LobbyPasswordPromptUI`)
`PasswordField (Password)`, `OkButton`, `CancelButton`, `ErrorText` → `passwordField, okButton, cancelButton, errorText`.

## 2. Детальное окно лобби — `LobbyRoomWindow` (`LobbyRoomUI`), в MainMenu, неактивен
```
LobbyRoomWindow [LobbyRoomUI]
├─ Header: LobbyNameText; InviteButton; LeaveButton                  → lobbyNameText, inviteButton, leaveButton
│   (InviteButton скрыт, если платформа не умеет приглашать — Dev)
├─ Slots → Viewport → Content (VerticalLayoutGroup, 4 экземпляра)    → slotsContent, slotRowPrefab
├─ Settings [LobbySettingsPanelUI]                                    → settingsPanel
│   MapSizeDropdown, BiomeDropdown, TimerDropdown, VisibilityDropdown, PasswordField, SlotsDropdown
│   (у не-хоста — interactable = false; поля: mapSizeDropdown, biomeDropdown, timerDropdown,
│    visibilityDropdown, passwordField, slotsDropdown)
├─ Chat: экземпляр префаба ChatPanel (режим Docked)                   → chatPanel
├─ ReadyButton (+ ReadyText)                                          → readyButton, readyText
├─ StartButton (только хост)                                          → startButton
├─ StatusText (почему Start недоступен)                               → statusText
└─ LeaveConfirm (неактивен): Text "Close the lobby for everyone?"; YesButton; NoButton
                                                                     → leaveConfirm, leaveConfirmYesButton, leaveConfirmNoButton
```
Четыре экземпляра `LobbySlotRow` размещены в Content по порядку слотов. Настройки конкретного слота
можно переопределить в сцене. `slotRowPrefab` используется, если в другом окне комнаты недостаёт строк.

### Префаб LobbySlotRow (`LobbySlotRowUI`)
```
LobbySlotRow [LobbySlotRowUI]
├─ Avatar (RawImage)            → avatarImage
├─ HostStar (Image)             → hostStar
├─ PlayerRow — вложенный СУЩЕСТВУЮЩИЙ префаб строки игрока (PlayerRowUI) → playerRow
│   (в префаб строки игрока можно добавить TMP DeckLabel → необязательное поле PlayerRowUI.deckLabel: имя чужой
│    колоды; без него имя показывает неактивный DeckDropdown)
├─ ReadyIcon (Image)            → readyIcon
├─ PingText (TMP)               → pingText
├─ KickButton                   → kickButton
├─ RemoveAiButton               → removeAiButton
├─ AddAiButton (для пустого слота) → addAiButton
├─ OpenSlotButton (для закрытого слота, хост) → openSlotButton
├─ CloseSlotButton (для пустого слота, хост)  → closeSlotButton
├─ ChatOptionsButton (для других игроков)    → chatOptionsButton
└─ OpenSlotText "Open slot"/"Closed" → openSlotText
```

## 3. ChatPanel — префаб `Assets/Prefabs/UI/Multiplayer/ChatPanel.prefab` (`ChatPanelUI`)
```
ChatPanel [ChatPanelUI, CanvasGroup]
├─ Messages: ScrollView → Viewport → Content (VerticalLayoutGroup, ContentSizeFitter) → messagesContent, messagesScroll
├─ InputRow: InputField (TMP_InputField, Line Type = Single Line, Character Limit = 200) → inputField
│            SendButton                                              → sendButton
├─ UnreadBadge (Image + TMP)                                         → unreadBadge, unreadText
└─ MuteMenu (неактивен): MuteButton, UnmuteButton                    → muteMenu, muteButton, unmuteButton
поля: messageRowPrefab (ChatMessageRow), chatFont (Q1), mode (Docked/Overlay), overlayFadeSeconds = 8
```
Префаб `ChatMessageRow` (`ChatMessageRowUI`): `Text (TMP, Rich Text вкл.)` → `text`; `NameButton` (прозрачная кнопка, область клика совпадает с ником TMP) → `nameButton`.
- В лобби — экземпляр в `LobbyRoomWindow`, mode = Docked. Меню Mute/Unmute открывается по нику в чате
  и через Chat options в строке удалённого игрока. Это позволяет снять заглушение, когда сообщения игрока скрыты.
- В матче (`Assets/Scenes/Game.unity`): экземпляр в HUD-канвасе, левый нижний угол над рукой карт,
  mode = Overlay; объект активен всегда, скрипт сам прячется в офлайн-матче.

## 4. Матч (`Assets/Scenes/Game.unity`)
| Объект | Скрипт | Поля | Этап |
|---|---|---|---|
| `ChatPanel (match)` | `ChatPanelUI` | см. §3 | S11c |
| `TurnTimerLabel` рядом с End Turn | `TurnTimerUI` | `timerText`, `warningColor` | S18a |
| `RemoteDecisionWait` (небольшая панель по центру сверху; только если `PopupPanelUI` не подходит — см. S13b) | `RemoteDecisionWaitUI` | `messageText`, `timerText` | S13b |
| `DisconnectOverlay` (полупрозрачный фон на весь экран + панель) | `DisconnectOverlayUI` | `messageText`, `timerText`, `replaceWithAiButton`, `waitMoreButton`, `saveAndQuitButton`, `hostOnlyRoot` | S18b |
| `TurnFeedPresenter` (пустой объект под картой) | `TurnFeedPresenter` | `ghostRoot` (Transform), `battleMarkerPrefab`, `stepSeconds` | S14b |
| `MultiplayerServices` | создаётся кодом как DontDestroyOnLoad-объект без UI — в сцену не добавлять | — | S05 |

## 5. Проверка после сборки (владелец)
- Все поля скриптов назначены (в инспекторе нет `None` у обязательных полей; необязательные отмечены в скрипте `// optional`).
- Окна масштабируются как остальные (тот же Canvas Scaler).
- После правки YAML вручную — оба инструмента из `Tools/unity-yaml-verify/README.md`.
