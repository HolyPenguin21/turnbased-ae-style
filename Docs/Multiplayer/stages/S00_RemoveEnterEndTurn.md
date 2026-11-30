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
3. Защита от UI Submit. Кнопка может стать `currentSelectedGameObject` двумя путями: кликом мышью
   и **UI-навигацией** (стрелки/Tab после клика по соседней кнопке). Enter тогда вызывает её `onClick`
   через Submit — снятие выделения внутри `OnEndTurnClicked` сработало бы уже после активации. Поэтому
   защита — в самом обработчике, до любых действий:
   ```csharp
   // End Turn is a mouse action only: a keyboard Submit (Enter) on a selected button never ends the turn.
   var kb = Keyboard.current;
   if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) return;
   ```
   (первой строкой `OnEndTurnClicked`, до существующих guard). Затем, после guard, снять выделение,
   если выбрана кнопка End Turn (`EventSystem.current.SetSelectedGameObject(null)`), чтобы она не оставалась
   целью навигации. Навигацию кнопки (`Navigation.Mode`) в рантайме не менять — это настройка сцены; если
   владелец захочет, ставит `None` у `EndTurnButton` в сцене руками (указать в отчёте как опцию).
   `using UnityEngine.InputSystem;` в файле остаётся (нужен этой проверке).
4. (пусто — `using UnityEngine.InputSystem;` остаётся, см. шаг 3).
5. Кампания (`Campaign/CampaignUI.cs`) не опрашивает Enter — не трогать. Поиском `enterKey` по
   `Assets/Scripts/Turns/` убедиться, что вхождения остались только в guard шага 3 (S06 позже добавит
   Enter для чата в `UI/Multiplayer/` — это не нарушение).
6. Справка/обучение: поиском по `GameHelpCatalog`, `TutorialHint*`, `Docs/GameHelp_English_Content.md`
   проверить, что нигде не написано «Enter ends the turn» (на 2026-11-29 не найдено). Если найдётся — убрать.

## Тесты
Логики для EditMode-теста нет (ввод клавиатуры + UI). Тест не добавлять (правило «без UI-тестов»).

## Критерии приёмки
- [ ] В `GameTurnController.Update` нет опроса клавиатуры; в `Assets/Scripts/Turns/` `enterKey`/`numpadEnterKey`
  встречаются только в guard `OnEndTurnClicked`.
- [ ] `grep -rn "_turnConfirmedFrame" Assets/` — пусто.
- [ ] compile_check без новых ошибок, test_regress без регрессий.

## Ручная проверка (владелец, Unity)
1. Начало хода: Enter закрывает попап «Your turn» (UI Submit) — ход НЕ завершается.
2. В ходе: Enter ничего не делает. Клик End Turn — ход завершается.
3. Клик End Turn → на следующем своём ходу Enter — ход не завершается.
3а. Кликнуть любую кнопку HUD рядом с End Turn, стрелками/Tab перевести выделение на End Turn, Enter —
    ход не завершается.
4. Переименование армии (поле ввода) — Enter не завершает ход.
5. Хотсит: шторка подтверждается, Enter не завершает ход.

## Не делать
Не менять кампанию, не добавлять горячую клавишу взамен (решение владельца — без горячей клавиши).

## Чек-лист
- [ ] шаги 1–6  - [ ] проверки  - [ ] строка S00 в PROGRESS.md
