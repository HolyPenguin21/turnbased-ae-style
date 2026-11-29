# S06 — Чат: ядро и панель (лобби + матч)

**Цель.** Один чат-сервис и **один** префаб панели, используемые и в детальном окне лобби, и в матче.
Системные сообщения, заглушение игрока, история для вошедших/переподключившихся.
**Зависит от:** S05. **Масштаб:** новая функция.
**Читать:** Protocol.md §3.8; `UI/Utilities/UIFocusUtility.cs` (`IsTextFieldFocused`, `HasModal`,
`IsGameplayShortcutBlocked`); `Camera/RtsCameraController.cs` (уже блокирует WASD при фокусе в поле ввода).

## Шаги — ядро (`Game.Net.Core/Chat/`)
1. `ChatMessage { long Id; NetPeerId Sender; string SenderName; string Text; ChatKind Kind (Player, System);
   ChatChannel Channel (Lobby, Match); long TimeUtcMs; }`.
2. `ChatTextRules.Sanitize(string) → string|null`: обрезать пробелы; удалить управляющие символы
   (`char.IsControl`, включая перевод строки), теги TMP **экранировать** (`<` → `<noparse>`-обёртка или замена на
   `‹`), длина ≤ 200; пустое → null. Применяется на хосте (авторитетно) и на клиенте (предпросмотр).
3. `ChatRateLimiter`: 5 сообщений за скользящие 5 с на отправителя (время — параметр).
4. `ChatMuteList`: множество `NetPeerId`; `Serialize() → string`, `Parse(string)`. Только локально.
5. `ChatService` (работает поверх `NetSession.Subscribe`):
   - хост: на `ChatSend` → `Sanitize` → лимит → `ChatBroadcast` всем (и себе); `PostSystem(text)`;
     история последних 100 по каналу; новому/вернувшемуся участнику → `ChatHistory`.
   - клиент: `Send(text)`; приём `ChatBroadcast`/`ChatHistory`.
   - общее: `event Action<ChatMessage> Received` — **уже отфильтрованное** по `ChatMuteList`
     (системные сообщения не глушатся); `IReadOnlyList<ChatMessage> Visible`; `SetChannel(Lobby|Match)`.
   - системные сообщения хоста (текст — английский, как весь UI игры): `"<name> joined"`,
     `"<name> left"`, `"<name> lost connection"`, `"<name> reconnected"`, `"<name> was kicked"`,
     `"<name> is ready"/"is not ready"`, позже (S11+): `"Turn <n>: <name>"`, `"<name> was eliminated"`,
     `"<name> is now controlled by AI"`, `"Match paused: waiting for <name>"`.
     Генерация по событиям сессии (`MemberJoined/Lost/Returned/Kicked`) — внутри `ChatService` хоста,
     чтобы не размазывать по UI.

## Шаги — мост и UI
6. `Multiplayer/ChatBridge.cs`: создаёт `ChatService` при появлении сессии, хранит mute-список в
   `PlayerPrefs` (`"mp.chat.muted"`), даёт UI `Service`. Ник отправителя — из ростера сессии.
7. `UI/Multiplayer/ChatPanelUI.cs` (MonoBehaviour, поля — см. UI_Assembly.md «ChatPanel»):
   - режим `Docked` (лобби: всегда открыт) и `Overlay` (матч: свёрнут, показывает последние 5
     сообщений на 8 с с затуханием `CanvasGroup.alpha`, счётчик непрочитанных);
   - `TMP_InputField` + кнопка Send; Enter в поле → отправить, очистить; в `Overlay` после отправки —
     снять фокус; Esc в поле → снять фокус (через `UIFocusUtility`, не закрывая модальные окна под ним);
   - `Overlay`: Enter вне поля открывает ввод, **только если** `!UIFocusUtility.HasModal`,
     `EventSystem.current.currentSelectedGameObject == null` и чат существует (онлайн). Это единственный
     новый смысл Enter в матче (S00 убрал конец хода);
   - строка сообщения `ChatMessageRowUI`: `[hh:mm] Ник: текст`, ник цветом игрока (если известен
     `ColorIndex` — через `PlayerColorPalette`), системные — курсивом серым; клик по нику → меню
     «Mute / Unmute» (кроме себя);
   - список — пул строк (не создавать по объекту на каждое сообщение без ограничения: максимум 100).
8. Пока поле ввода чата в фокусе, игровые сочетания не срабатывают: проверить, что
   `UIFocusUtility.WasSpacePressed` и `RtsCameraController` учитывают `IsTextFieldFocused()` (да — на
   2026-11-29); `Esc`-обработчики сцены (`WasSceneEscapePressed`) — при фокусе в чате Esc только
   снимает фокус (обработать в `ChatPanelUI` раньше и пометить кадр, как делает `UIFocusUtility.ClosedThisFrame`,
   либо расширить `UIFocusUtility` методом `ConsumeEscape()` — выбрать одно, без дубля логики).
9. Шрифт (вопрос Q1): в `ChatPanelUI` поле `[SerializeField] TMP_FontAsset chatFont` — назначается
   владельцем. Код не создаёт шрифты.

## Тесты (ядро)
- `ChatTextRulesTests`: обрезка, 201 символ → 200, управляющие символы, теги TMP экранированы, пустое → null.
- `ChatRateLimiterTests`, `ChatMuteListTests` (сериализация круговая).
- `ChatServiceTests` (Loopback, 3 участника): сообщение доходит всем; заглушённый не виден получателю,
  но виден остальным; системное «joined» при входе; вошедший позже получает историю; спам режется.

## Ручная проверка (владелец)
Два экземпляра (DevTesting.md): чат в лобби в обе стороны, кириллица и эмодзи отображаются (после Q1),
mute скрывает сообщения, WASD/Space не срабатывают при наборе.

## Не делать
Личные сообщения, фильтр Steam (MP-D8). Не писать UI-тесты.
