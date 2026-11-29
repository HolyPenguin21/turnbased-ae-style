# S00 — Убрать конец хода по Enter

**Цель.** Enter больше никогда не завершает ход в тактическом матче. Конец хода — только кнопкой
End Turn (мышь). Нужен чату (Enter = открыть/отправить сообщение) и снимает риск случайного
пропуска хода.
**Зависит от:** —. **Масштаб:** изменение поведения (локальное).
**Читать:** `Assets/Scripts/Turns/GameTurnController.cs` (поле `_turnConfirmedFrame`, `Update`,
`OnEndTurnClicked`, `CompleteTurnConfirmation`), `GameTurnController.Handoff.cs` (`ResumeSeatAfterLoad`),
`GameTurnController.Persistence.cs` (`ResumeGame`), `UI/Utilities/UIFocusUtility.cs`.

## Шаги
1. `GameTurnController.Update()`: оставить только `UIFocusUtility.KeepFocusWithinModal();`.
   Удалить весь опрос клавиатуры (`Keyboard.current.enterKey` / `numpadEnterKey`), вызов
   `OnEndTurnClicked()` из `Update` и комментарий над `Update` про Enter.
2. Поле `_turnConfirmedFrame` и его комментарий существуют только ради защиты «тот же Enter закрыл
   попап и завершил ход». Поиском `_turnConfirmedFrame` по `Assets/` убедиться, что других читателей
   нет, затем удалить поле и три присваивания: `CompleteTurnConfirmation`,
   `ResumeSeatAfterLoad` (Handoff.cs), `ResumeGame` (Persistence.cs).
3. Защита от Submit: кнопка, выбранная кликом мыши, остаётся `currentSelectedGameObject` у
   `EventSystem`, и Enter (UI Submit) нажал бы её снова. В `OnEndTurnClicked()` первой строкой после
   проверок-guard добавить снятие выделения, если выбрана именно кнопка End Turn:
   ```csharp
   var events = UnityEngine.EventSystems.EventSystem.current;
   if (events != null && endTurnButton != null && events.currentSelectedGameObject == endTurnButton.gameObject)
       events.SetSelectedGameObject(null);
   ```
   Проверить: `UIFocusUtility.KeepFocusWithinModal` не возвращает выделение на кнопку вне модала
   (он трогает выделение только при открытом модальном окне — подтвердить чтением кода).
4. Если `using UnityEngine.InputSystem;` в файле больше не нужен — удалить.
5. Кампания (`Campaign/CampaignUI.cs`) не опрашивает Enter — не трогать. Поиском `enterKey`
   по `Assets/Scripts` убедиться, что вхождений не осталось.
6. Справка/обучение: поиском по `GameHelpCatalog`, `TutorialHint*`, `Docs/GameHelp_English_Content.md`
   проверить, что нигде не написано «Enter ends the turn» (на 2026-11-29 не найдено). Если найдётся — убрать.

## Тесты
Логики для EditMode-теста нет (ввод клавиатуры + UI). Тест не добавлять (правило «без UI-тестов»).

## Критерии приёмки
- [ ] `grep -rn "enterKey\|numpadEnterKey" Assets/Scripts` — пусто.
- [ ] `grep -rn "_turnConfirmedFrame" Assets/` — пусто.
- [ ] compile_check без новых ошибок, test_regress без регрессий.

## Ручная проверка (владелец, Unity)
1. Начало хода: Enter закрывает попап «Your turn» (UI Submit) — ход НЕ завершается.
2. В ходе: Enter ничего не делает. Клик End Turn — ход завершается.
3. Клик End Turn → на следующем своём ходу Enter — ход не завершается.
4. Переименование армии (поле ввода) — Enter не завершает ход.
5. Хотсит: шторка подтверждается, Enter не завершает ход.

## Не делать
Не менять кампанию, не добавлять горячую клавишу взамен (решение владельца — без горячей клавиши).

## Чек-лист
- [ ] шаги 1–6  - [ ] проверки  - [ ] строка S00 в PROGRESS.md
