# S06 — Чат: ядро и панель (лобби + матч)

| Поле | Значение |
|---|---|
| Цель | один чат-сервис и **один** префаб панели для лобби и матча; системные сообщения; заглушение; история для вошедших |
| Зависит от | S05 |
| Масштаб | новая функция |
| Объём | ~6 новых файлов, ~600 строк + тесты; префаб собирает владелец |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Что |
|---|---|
| `Protocol.md` §3.8, `Messages.md` §3.8 | сообщения чата |
| `Assets/Scripts/UI/Utilities/UIFocusUtility.cs` | `IsTextFieldFocused`, `HasModal`, `WasSceneEscapePressed`, `ClosedThisFrame`, `SetModal` |
| `Assets/Scripts/Camera/RtsCameraController.cs:249` | WASD уже блокируется при фокусе в поле ввода |
| `Assets/Scripts/Styles/PlayerColorPalette.cs` | цвета игроков |
| `Docs/Multiplayer/UI_Assembly.md` §3 | иерархия панели |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Chat/` — сборка `Game.Net.Chat` (`Game.Net.Chat.asmdef`, без UnityEngine, ссылается на `Game.Net.Core`): `ChatMessage.cs`, `ChatTextRules.cs`, `ChatRateLimiter.cs`, `ChatMuteList.cs`, `ChatService.cs`, `ChatModuleInfo.cs` (`InternalsVisibleTo` тестов) | ядро — отдельный модуль (решение владельца 2026-12-01) |
| `Assets/Scripts/Net/Core/Messages/ChatMessages.cs` | `ChatSend`, `ChatBroadcast`, `ChatHistory` (+ регистрация в `NetMessages`) |
| `Assets/Scripts/Multiplayer/ChatBridge.cs` | создание сервиса, mute в PlayerPrefs |
| `Assets/Scripts/UI/Multiplayer/ChatPanelUI.cs`, `ChatMessageRowUI.cs` | UI |
| `Assets/Editor/Tests/Net/ChatTextRulesTests.cs`, `ChatRateLimiterTests.cs`, `ChatMuteListTests.cs`, `ChatServiceTests.cs` | тесты |
| `Assets/Scripts/UI/Utilities/UiSubmitKeys.cs`, `Assets/Editor/Tests/UI/UiSubmitKeysTests.cs` | Enter — только чат: UI Submit без клавиатуры (решение владельца 2026-12-01) |
### Изменить
| Файл | Что |
|---|---|
| `Assets/Scripts/UI/Utilities/UIFocusUtility.cs` | добавить `ConsumeEscapeThisFrame()` (см. шаг 7) |
| `Assets/Scripts/Multiplayer/MultiplayerServices.cs` | `Shutdown()` → `ChatBridge.Stop()` (до закрытия сессии) — шаг 5 |
| `Assets/Scripts/Setup/MatchStateInventory.cs` | запись `Game.Multiplayer.ChatBridge` → `MatchStateKind.Wiring`, без `Reset` (как `MultiplayerServices`, S05) — шаг 5 |
| `Assets/Scripts/Turns/GameTurnController.cs` | `OnEndTurnClicked`: убрать проверку Enter (Enter больше не Submit) — решение владельца 2026-12-01 |
### Запрещено трогать
Сцены и префабы (их собирает владелец по UI_Assembly.md), шрифты, `GameMenuFont`.

## 3. Контракты (C#)
```csharp
namespace Game.Net.Chat   // сборка Game.Net.Chat; ChatKind/ChatChannel и сообщения — в Game.Net (Core)
{
    public sealed class ChatMessage   // только чтение; создаёт сервис
    { public long Id { get; } public NetPeerId Sender { get; } public string SenderName { get; } public string Text { get; } public ChatKind Kind { get; } public ChatChannel Channel { get; } public long TimeUtcMs { get; } }

    internal static class ChatTextRules
    {
        // Trim; удалить char.IsControl (включая \n); экранировать '<' → '‹' (защита от тегов TMP); обрезать до MaxChat; пусто → null.
        internal static string Sanitize(string text);
    }

    internal sealed class ChatRateLimiter
    { internal ChatRateLimiter(int maxMessages = 5, long windowMs = 5000); internal bool TryAccept(NetPeerId sender, long nowMs); }

    public sealed class ChatMuteList
    {
        public bool IsMuted(NetPeerId peer); public void Mute(NetPeerId peer); public void Unmute(NetPeerId peer);
        public string Serialize();                 // id через запятую, hex
        public static ChatMuteList Parse(string s);// мусор игнорируется
    }

    public sealed class ChatService
    {
        public ChatService(NetSession session, bool isHost, System.Func<long> clockMs, ChatMuteList mutes,
                           System.Func<NetPeerId, string> nameOf);
        public ChatChannel Channel { get; private set; }
        public void SetChannel(ChatChannel channel);          // смена канала очищает Visible и историю хоста
        public void Send(string text);                         // клиент → ChatSend; хост → сразу Broadcast
        public void PostSystem(string text);                   // только хост
        public System.Collections.Generic.IReadOnlyList<ChatMessage> Visible { get; } // без заглушённых, ≤ 100
        public event System.Action<ChatMessage> Received;      // уже отфильтровано по mute (система не глушится)
    }
}
```
```csharp
namespace Game.UI
{
    public enum ChatPanelMode { Docked, Overlay }
    public sealed class ChatPanelUI : UnityEngine.MonoBehaviour
    {
        // SerializeField (UI_Assembly.md §3): messagesContent, messagesScroll, inputField, sendButton, unreadBadge,
        // unreadText, muteMenu, muteButton, unmuteButton, messageRowPrefab, chatFont (optional), mode, overlayFadeSeconds = 8
        public void Bind(Game.Net.ChatService service, System.Func<Game.Net.NetPeerId, int?> colorIndexOf);
        public void Unbind();
    }
}
```

### Уточнения реализации (S06, 2026-12-01) — дополняют контракт, не меняют его
- **Сообщения:** `ChatKind`/`ChatChannel` объявлены в `ChatMessages.cs` (как перечисления сессии в `SessionMessages.cs`).
  `Read` обрезает текст до `NetProtocol.MaxChat`, ник — `ClampNickname`; элементы `ChatHistory` проверяются по
  минимальному размеру строки на проводе (30 байт). `ChatMessage` ↔ `ChatBroadcast` — внутренние `From`/`ToBroadcast`.
- **`ChatService` сверх контракта:** `HistoryLimit = 100`, `TooFastText`, `IsHost`, `LocalPeer` (хост — свой peer из
  слота 0 ростера; клиент — `ClientSession.LocalPeer`), `event Action VisibleReset` (история от хоста или смена канала —
  перерисовать из `Visible`), `Detach()` (вызывает `ChatBridge.Stop`: подписки сессии не снимаются — обработчики
  становятся пустыми; события ростера отписываются, `Received`/`VisibleReset` обнуляются).
- **Хост:** вошедшему/вернувшемуся сначала `ChatHistory`, затем строка «joined»/«reconnected» уходит остальным (`except`
  = этот peer) и в историю хоста — поэтому у позднего участника `Visible` = история без своей строки входа. Имена
  кешируются (ушедший уже удалён из ростера к `MemberLeft`); неизвестное имя → `"Player"`. Предупреждение о спаме — только
  отправителю, в историю не входит. Отправка самого хоста лимитом не режется. `Kick` поднимает `MemberLeft` → строка
  «<name> left»; S08 при добавлении «<name> was kicked» должен учесть, чтобы не было двух строк.
- **Заглушение:** `Visible` строится при чтении, поэтому `Mute`/`Unmute` применяются сразу и к уже полученным строкам
  (снятие заглушения возвращает их). Клиент строки по каналу не фильтрует; `SetChannel` вызывают обе стороны (S08/S11c).
- **`ChatBridge`:** `Start(NetSession, bool isHost)` заменяет предыдущий чат (старый — `Detach`); часы —
  `MultiplayerServices.NowMs`; имена хоста — `HostSession.Roster`. `IsMuted`, `SetMuted` (`PlayerPrefs.Save`),
  `MutedPreference = "mp.chat.muted"`; список заглушённых — один на процесс (кеш PlayerPrefs). `StartHost`/`StartClient`
  чат не останавливают — S07/S08 вызывают `ChatBridge.Start` после запуска сессии. `ChatBridge.PostSystem(text)` — для системных строк этапов S08+ (их файлы
  вызывают именно его): только хост; на клиенте и без чата — ничего.
- **`ChatPanelUI`:** `[DefaultExecutionOrder(-100)]` — Esc из поля поглощается раньше скриптов окон. Enter/Esc
  обрабатываются, если поле в фокусе в этом **или прошлом** кадре (TMP сам завершает правку на этих клавишах и может
  сделать это раньше `Update` панели). Фокус — `Select()` + `ActivateInputField()`; Docked после отправки возвращает
  фокус. Esc при открытом меню заглушения закрывает меню. Overlay: гаснет за 0,5 с после `overlayFadeSeconds`, пока поле
  в фокусе или открыто меню — не гаснет; погасшая панель не ловит клики (`blocksRaycasts = false`). Непрочитанные —
  строки других участников, пришедшие в Overlay без фокуса в поле; сбрасываются при фокусе. Системные строки — без времени.
- **Замечания для сборки (владелец):** `UnreadBadge` лежит внутри `CanvasGroup` панели и гаснет вместе с ней — чтобы
  бейдж был виден на погасшей панели, ему нужен свой `CanvasGroup` с `Ignore Parent Groups`. Строки заглушённого скрыты,
  поэтому «Unmute» из чата доступен только до скрытия — снять заглушение удобнее из списка игроков лобби (S08).
- Тесты сверх §5: `ChatMuteListTests.ParseSkipsGarbage`, `ChatServiceTests.MembershipLinesUseTheLastKnownName`,
  `…HistoryKeepsTheLast100`, `…ChannelChangeClearsHistory`, `…DetachedServiceIgnoresTheSession`, `…ChatMessagesRoundTrip`
  (кириллица и эмодзи на проводе). Мутации (снятие лимита, истории, обрезки до 100, исключения вошедшего, очистки канала)
  ловятся тестами.

### Перепроверка S06 (2026-12-01, решения владельца)
- **Отдельный модуль:** ядро чата — сборка `Game.Net.Chat` (`Assets/Scripts/Net/Chat/`, без UnityEngine, ссылается только на
  `Game.Net.Core`), пространство имён `Game.Net.Chat`. Публичны `ChatService`, `ChatMessage` (только чтение, конструктор
  internal), `ChatMuteList`; `ChatTextRules` и `ChatRateLimiter` — internal (тесты — через `InternalsVisibleTo`
  `Assembly-CSharp-Editor`). Сетевые сообщения и `ChatKind`/`ChatChannel` остаются в `Game.Net.Core` (каталог протокола,
  `NetMessages.RegisterAll`). Потребители (`ChatBridge`, `ChatPanelUI`, S07/S08/S11c) подключают `using Game.Net.Chat`.
- **`Visible` — снимок** (новый список при каждом чтении): раньше чтение переписывало общий внутренний список, и чтение из
  обработчика `Received` во время обхода другого читателя ломало обход. Читать при перерисовке, не каждый кадр.
- **Enter — только чат, во всей игре:** `UI/Utilities/UiSubmitKeys` при загрузке каждой сцены снимает клавиатуру с
  действия Submit всех `InputSystemUIInputModule` (переопределением привязок: `*/{Submit}` → `<Gamepad>/{Submit}`,
  `<Keyboard>/…` → пусто; ассеты действий и сцены не меняются). Enter больше не нажимает выбранную кнопку/переключатель
  ни в офлайне, ни в хотсите, ни в кампании, ни в лобби; подтверждение с клавиатуры — пробел там, где окно его
  обрабатывает (`PopupPanelUI`, боевые попапы, `TurnOrderPopupUI`, `EventRewardPopupUI`, настройка матча, главное меню);
  геймпад — как раньше. Поля ввода TMP по-прежнему завершают правку на Enter (это их собственная обработка, не Submit).
  Проверка Enter в `GameTurnController.OnEndTurnClicked` удалена — клавиатура больше не даёт Submit.
- **Панель:** Enter открывает поле в обоих режимах, в том числе при выбранной кнопке; не открывает, если панель под
  другим окном (ветка не interactable), если выбрано чужое текстовое поле, а в Overlay — пока открыто любое окно. Своё поле,
  оставшееся выбранным после конца правки, Enter не блокирует.
- Тест `UiSubmitKeysTests.KeyboardIsRemovedFromSubmit` требует движка (`InputAction` вне Unity не инициализируется) —
  проходит только в Unity.
- Project-wide `Assets/Settings/InputSystem_Actions.inputactions` (шаблон Unity, Player/Attack на Enter) кодом не читается
  — не менялся.

## 4. Шаги
1. **`ChatTextRules.Sanitize`:**
   ```csharp
   public static string Sanitize(string text)
   {
       if (text == null) return null;
       var sb = new System.Text.StringBuilder(text.Length);
       foreach (char ch in text.Trim()) if (!char.IsControl(ch)) sb.Append(ch == '<' ? '‹' : ch);
       string s = sb.ToString().Trim();
       if (s.Length > NetProtocol.MaxChat) s = s.Substring(0, NetProtocol.MaxChat);
       return s.Length == 0 ? null : s;
   }
   ```
2. **`ChatRateLimiter`:** на отправителя — очередь отметок времени; удалять старше окна; `Count < max` → принять.
3. **`ChatService`, хост:**
   ```text
   on ChatSend(msg, from):
       text = Sanitize(msg.Text); if text == null → return
       if !limiter.TryAccept(from, now) → SendTo(from, ChatBroadcast{System, "You are sending messages too fast."}); return
       Broadcast(ChatBroadcast{ MsgId = ++seq, Sender = from, SenderName = nameOf(from), Text = text, Kind = Player, Channel, TimeUtcMs = now })
       и локально (хост тоже игрок) → AddToHistory + Received
   PostSystem(text): то же с Sender = None, Kind = System
   подписки сессии: MemberJoined → PostSystem("<name> joined"); MemberLeft → "<name> left";
                    MemberLost → "<name> lost connection"; MemberReturned → "<name> reconnected" + SendTo(peer, ChatHistory(последние 100))
                    MemberJoined → также SendTo(peer, ChatHistory)
   ```
   Остальные системные строки (Ready, Turn, eliminated, AI, paused) публикуют этапы, где возникают события,
   через `ChatService.PostSystem` — тексты: `"<name> is ready"`, `"<name> is not ready"`, `"<name> was kicked"`,
   `"Turn <n>: <name>"`, `"<name> was eliminated"`, `"<name> is now controlled by AI"`, `"Match paused: waiting for <name>"`.
4. **`ChatService`, клиент:** `Send` → `ChatSend{ ClientMsgId = ++n, Text = Sanitize(text) }` (пусто — не слать);
   `ChatBroadcast` → если `!mutes.IsMuted(Sender) || Kind == System` → в `Visible` (обрезать до 100) + `Received`;
   `ChatHistory` → заменить `Visible`.
5. **`ChatBridge`** (Assembly-CSharp): `static ChatService Service`; `Start(session, isHost)` создаёт сервис с
   `ChatMuteList.Parse(PlayerPrefs.GetString("mp.chat.muted"))`; `SetMuted(peer, bool)` сохраняет в PlayerPrefs;
   `Stop()` при `MultiplayerServices.Shutdown` (вызов добавить в `Shutdown`, первым действием). Статическое поле
   `Service` — запись `MatchStateInventory` вида `Wiring` без `Reset`, с комментарием «chat of the network session;
   closed by MultiplayerServices.Shutdown» (иначе `MatchStateInventoryTests` красный). Правка плана 2026-11-30 (после S05).
6. **`ChatPanelUI`:**
   - строки — пул из 100 `ChatMessageRowUI`, переиспользуются по кругу; формат строки:
     `[hh:mm] <color=#RRGGBB>Ник</color>: текст`; системные — `<i><color=#9A9A9A>текст</color></i>`.
     Цвет ника — `PlayerColorPalette.Colors[colorIndexOf(peer)]`, если известен, иначе белый.
   - `Docked`: панель видна всегда, поле ввода видно всегда.
   - `Overlay`: показывает последние 5 сообщений; через `overlayFadeSeconds` гасит `CanvasGroup.alpha` до 0;
     новое сообщение → alpha 1 и таймер заново; непрочитанные → `unreadBadge`.
   - Ввод:
     ```text
     Update():
       if inputField.isFocused:
           if Enter: Send(inputField.text); inputField.text = ""; if mode == Overlay → снять фокус
           if Esc:   снять фокус; UIFocusUtility.ConsumeEscapeThisFrame()
       else if Enter && поле активно и interactable (не под другим окном) && не выбрано чужое текстовое поле
               && (mode == Docked || !UIFocusUtility.HasModal) && service != null:
           inputField.Select(); inputField.ActivateInputField()   // и при выбранной кнопке: Enter — только чат
     ```
   - клик по нику (`NameButton`) → `muteMenu` с Mute/Unmute для этого peer (не для себя).
7. **`UIFocusUtility.ConsumeEscapeThisFrame()`** — помечает кадр так, чтобы `WasEscapePressed`/`WasSceneEscapePressed`
   в этом кадре вернули false (тот же механизм, что `ClosedThisFrame`: установить `closedFrame = Time.frameCount`).
   Отдельной логики Esc не писать.
8. Шрифт: поле `chatFont` — если назначено, применяется к тексту строк и полю ввода; код шрифты не создаёт (вопрос Q1).

## 5. Тесты (`Assets/Editor/Tests/Net/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `ChatTextRulesTests.Sanitizes` | "  a\nb<c>  " → "ab‹c>"; 201 символ → 200; "   " → null |
| `ChatRateLimiterTests.SixthInWindowRejected` | 5 принять, 6-е за 5 с → false; через 5 с → true |
| `ChatMuteListTests.RoundTrip` | Mute 2 peer → Serialize → Parse → оба muted |
| `ChatServiceTests.BroadcastToAll` | Loopback хост + 2 клиента; клиент A Send → у хоста и B сообщение с ником A |
| `…MutedHiddenOnlyForMuter` | B заглушил A → у B нет, у хоста есть |
| `…SystemNotMuted` | B заглушил A, хост PostSystem("A joined") → у B есть |
| `…LateJoinerGetsHistory` | 3 сообщения, затем вход C → у C `Visible.Count == 3` |
| `…SpamCut` | 7 подряд → дошло 5, отправитель получил системное предупреждение |

## 6. Ожидаемый результат
Сервис чата работает поверх сессии; панель готова к подключению в S08 (лобби) и S11c (матч).

## 7. Критерии приёмки
- [x] Тесты §5 зелёные. - [x] Нет UI-тестов. - [x] `ChatService` в `Net/Core` без `UnityEngine`.
- [x] `MatchStateInventoryTests` зелёные (запись `ChatBridge`). - [x] `MultiplayerServices.Shutdown` вызывает `ChatBridge.Stop`.

## 8. Ручная проверка (владелец, после сборки префаба)
Два экземпляра Dev: чат в обе стороны; кириллица и эмодзи (после ответа на Q1); mute скрывает сообщения;
при наборе WASD и Space не срабатывают; Esc в поле снимает фокус и не закрывает окно под ним.

## 9. Стоп-условия
`UIFocusUtility` не позволяет пометить кадр без побочных эффектов → стоп.

## 10. Не делать
Личные сообщения; фильтр Steam; чат Steam-лобби; создание UI кодом.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] 7 - [x] тесты - [x] PROGRESS.md
