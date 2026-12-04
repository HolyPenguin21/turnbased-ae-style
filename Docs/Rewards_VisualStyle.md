# Награды — оформление по Panel_PreBattle

Окно результата матча показывает доступные и полученные награды, уведомляет о пустом предложении и позволяет повторить запись при ошибке. Окно награды события показывает портрет получателя, итоговую фразу и первую наградную карточку. Ширина текста зависит от наличия изображений.

## Реализация

- `CollectionRewardUI` выводит до пяти карточек в одном ряду. Превью показывает название, характеристики и стоимость через `ArmyUnitCardUI.SetupPreview`. Кнопка `SELECT` отмечает карту бронзовой обводкой и надписью `SELECTED`. Для полученной карты, которая исчезла из каталога, ячейка показывает её ключ и количество копий.
- `MatchResultOperation` управляет подтверждением, записью наград и продолжением кампании. При ошибке сохранения кнопка `RETRY` повторяет операцию.
- `CollectionMessageDialog` показывает `COLLECTION NOTICE` и `REWARD UNAVAILABLE` при восстановлении из главного меню. Диалог поддерживает прокрутку длинного текста и возврат фокуса после закрытия.
- `EventRewardPopupUI` использует отдельную панель сцены `Game`. Событие подтверждается кнопкой или клавишей Space.

## Ассеты

`Assets/Textures/UI/Panels/Rewards/RewardConsole_1440x900.png` оформляет результат матча и ошибки сохранения. Логический размер панели составляет 1440×900, размер изображения — 1586×992. Фон импортируется как Sprite с полным прямоугольником, альфа-каналом и без компрессии. Кнопки и рамки используют общие изображения проекта.

## Проверки

- Проверить выбор двух наград из пяти, поражение, уменьшенное или пустое предложение и показ получения карты, исчезнувшей из каталога.
- Проверить `RETRY`, восстановление наград из меню и кампании, возврат фокуса после закрытия уведомления и продолжение кампании.
- Проверить отображение деталей в коллекции и подтверждение награды события на карте. Запустить полный набор EditMode.

## Исходные макеты

Макеты показывают оформление до обновления разметки ячеек наград и используют демонстрационные данные.

![Выбор наград](Rewards_Victory.jpg)
![Полученные награды](Rewards_Acquired.jpg)
![Награда после поражения](Rewards_Defeat.jpg)
![Пустое предложение](Rewards_Empty.jpg)
![Событие с карточкой](Rewards_EventCard.jpg)
![Событие с ресурсами](Rewards_EventResources.jpg)
![Событие без иллюстраций](Rewards_EventNoArt.jpg)
![Ошибка сохранения](Rewards_SaveError.jpg)

## Промпт для RewardConsole_1440x900

Первое изображение задавало геометрию, второе (`Panel_PreBattle.png`) — оформление. Генерация использовала прозрачный фон.

```text
Use case: style-transfer. Asset type: a production Unity UI background sprite. Input image 1 is an exact geometry/layout guide, NOT a style reference. Input image 2 is the sole material/style reference (Panel_PreBattle).
Replace the flat guide's surfaces with the visual style of image 2: hand-painted worn graphite iron and muted antique bronze, hard beveled mechanical corner plates, bolts, short thick conduits hugging the outside rails, restrained scuffs and a few scraps of worn cloth tucked along the frame. Warm pale aged parchment inside the one header plaque. Matte, readable, post-apocalyptic strategy UI; reproduce the reference's substantial dark metal and weathered bronze, not polished gold.
CRITICAL geometry: retain image 1's exact 1440 by 900 canvas and entire panel silhouette, no cropping. Maintain the guide's exact aspect ratio 1.600000. The header plaque remains at x=200,y=20,width=1040,height=85. Border embellishments stay within a 52px outer edge band, top header stays only in its allotted band. Large central and lower body must be uninterrupted dark, calm fine-grained metal, with no divisions or internal slots. No circular watermark, emblems, weapons, cards, words, letters, symbols or numbers. No light paper in the body. No additional buttons. Keep all four corners visible. Transparent outside the panel's lightly clipped/rounded corners; fully opaque metal and paper inside. Straight-on flat UI sprite, no perspective, no shadow cast beyond the sprite. Make a clean complete game-ready backing, matching input image 2's materials; preserve exact layout of image 1.
```
