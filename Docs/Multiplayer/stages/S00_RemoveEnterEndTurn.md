# S00 — Убрать конец хода по Enter

| Поле | Значение |
|---|---|
| Цель | Enter никогда не завершает ход в тактическом матче; конец хода — только кликом по End Turn |
| Зависит от | — |
| Масштаб | изменение поведения (локальное) |
| Объём | 3 файла, ~−40 / +10 строк |
| Офлайн-поведение | меняется только это: Enter больше не завершает ход |

## 1. Прочитать перед началом
| Файл | Что найти |
|---|---|
| `Assets/Scripts/Turns/GameTurnController.cs` | поле `_turnConfirmedFrame` (~стр. 534), `Update()` (~541–563), `OnEndTurnClicked()` (~936), `CompleteTurnConfirmation()` (~903) |
| `Assets/Scripts/Turns/GameTurnController.Handoff.cs` | `ResumeSeatAfterLoad` (~62–76) |
| `Assets/Scripts/Turns/GameTurnController.Persistence.cs` | `ResumeGame` (~82: `_turnConfirmedFrame = Time.frameCount;`) |

## 2. Границы
### Изменить
| Файл | Что |
|---|---|
| `Turns/GameTurnController.cs` | `Update()`, `OnEndTurnClicked()`, удалить поле `_turnConfirmedFrame` и присваивание в `CompleteTurnConfirmation` |
| `Turns/GameTurnController.Handoff.cs` | удалить строку `_turnConfirmedFrame = Time.frameCount;` в `ResumeSeatAfterLoad` |
| `Turns/GameTurnController.Persistence.cs` | удалить строку `_turnConfirmedFrame = Time.frameCount;` в `ResumeGame` |
### Запрещено трогать
`Campaign/CampaignUI.cs` (свой End Turn, Enter не опрашивает), `UI/Popups/PopupPanelUI.cs`, сцены и префабы
(навигацию кнопки в сцене не менять), всё остальное.

## 3. Контракты
Новых типов нет.

## 4. Шаги
**4.1. `Update()`.**
Было:
```csharp
private void Update()
{
    UIFocusUtility.KeepFocusWithinModal();
    if (UIFocusUtility.IsGameplayShortcutBlocked) return;
    if (endTurnButton == null || !endTurnButton.gameObject.activeInHierarchy || !endTurnButton.interactable)
        return;
    if (Keyboard.current == null)
        return;
    if (!Keyboard.current.enterKey.wasPressedThisFrame && !Keyboard.current.numpadEnterKey.wasPressedThisFrame)
        return;
    if (UIFocusUtility.IsTextFieldFocused())
        return;
    if (_turnConfirmedFrame == Time.frameCount)
        return;
    Game.Audio.GameAudioManager.Instance?.PlayClick();
    OnEndTurnClicked();
}
```
Стало:
```csharp
private void Update() => UIFocusUtility.KeepFocusWithinModal();
```
Удалить оба комментария над полем `_turnConfirmedFrame` и над `Update` (про Enter), само поле и три присваивания
(`CompleteTurnConfirmation`, `ResumeSeatAfterLoad`, `ResumeGame`).

**4.2. `OnEndTurnClicked()`** — защита от Submit (Enter на кнопке, выбранной кликом или навигацией).
Было:
```csharp
private void OnEndTurnClicked()
{
    if (!TurnConfirmed || InputBlocked || _attachModeActive || UIFocusUtility.ClosedThisFrame
        || UIFocusUtility.Blocks(ModalBlock.EndTurn)) return;
    Game.UI.TutorialHintController.Complete(Game.UI.TutorialHintId.EndTurn);
    AdvanceToNextPlayer();
}
```
Стало:
```csharp
private void OnEndTurnClicked()
{
    // End Turn is a mouse action only: a keyboard Submit (Enter) on a selected button never ends the turn.
    var kb = Keyboard.current;
    if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) return;
    if (!TurnConfirmed || InputBlocked || _attachModeActive || UIFocusUtility.ClosedThisFrame
        || UIFocusUtility.Blocks(ModalBlock.EndTurn)) return;
    var events = UnityEngine.EventSystems.EventSystem.current;
    if (events != null && endTurnButton != null && events.currentSelectedGameObject == endTurnButton.gameObject)
        events.SetSelectedGameObject(null);
    Game.UI.TutorialHintController.Complete(Game.UI.TutorialHintId.EndTurn);
    AdvanceToNextPlayer();
}
```
`using UnityEngine.InputSystem;` остаётся.

## 5. Тесты
Автотестов нет (ввод клавиатуры + UI; правило владельца «без UI-тестов»).

## 6. Ожидаемый результат
Enter в матче не завершает ход ни в каком состоянии; клик по End Turn работает как раньше.

## 7. Критерии приёмки
- [ ] `grep -n "enterKey\|numpadEnterKey" Assets/Scripts/Turns/*.cs` — только две проверки в `OnEndTurnClicked`.
- [ ] `grep -rn "_turnConfirmedFrame" Assets/` — пусто.
- [ ] `compile_check.sh` — без новых ошибок; `test_regress.sh` — без регрессий.

## 8. Ручная проверка (владелец)
1. Начало хода: Enter закрывает попап «Your turn» — ход не завершается.
2. В ходе: Enter ничего не делает; клик End Turn — ход завершается.
3. Кликнуть кнопку HUD рядом с End Turn, стрелками/Tab выделить End Turn, Enter — ход не завершается.
4. Переименование армии: Enter в поле ввода не завершает ход.
5. Хотсит: шторка подтверждается, Enter не завершает ход.

## 9. Стоп-условия
`_turnConfirmedFrame` читается где-то ещё, кроме удаляемого `if` в `Update` → стоп.

## 10. Не делать
Не добавлять горячую клавишу взамен; не менять навигацию кнопки в сцене; не трогать кампанию.

## 11. Чек-лист прогресса
- [ ] 4.1 - [ ] 4.2 - [ ] критерии - [ ] PROGRESS.md
