# S14 — Живая лента чужого хода

**Цель.** Пока ходит другой человек или AI, наблюдатель в реальном времени видит в **своём** тумане
войны: движение армий, появление/исчезновение, бои, удары, изменения зданий и строку активности.
Лента — только представление: мир наблюдателя не меняется, следующий канон всё выравнивает.
**Зависит от:** S11 (S12 желателен). **Масштаб:** новая функция.
**Читать:** `Map/ArmyRegistry.cs` (`ArmyRelocated`, `ArmyRemoved`, `Register`), `Map/BuildingRegistry.cs`
(события), `Map/InfrastructureActions.cs` (`BaseFounded`), `Map/ArmyActions.cs` (`UnitDeployed`),
`Aviation/AviationCombatOperation.cs` (`StrikeCompleted`), `Combat/BattleEncounterCoordinator.cs`,
`Map/VisionSystem.cs` (`IsVisible(player, hex)`, `VisibilityChanged`), `Map/StealthSystem.cs`
(`IsHiddenFrom`, `HasAnyTargetableMember`), `Map/ObservedArmy.cs`, `Map/ArmyController.cs` (как
рисуется токен), `Map/MoveArrowMarker.cs`, `Ai/AiActivityFeed.cs`, Protocol.md §3.6.

## Шаги
1. **Один предикат видимости армии зрителю.** Найти, как карта решает показать армию текущему
   зрителю (`ArmyController`/`MapObjectVisual`: `VisionSystem.IsVisibleToCurrentViewer` + скрытность).
   Если логика встроена в визуал — вынести в `Map/ArmyVisibility.cs`:
   `public static bool CanSee(PlayerSetupData viewer, ArmyData army)` и вызвать из визуала (поведение то
   же). Лента использует **этот же** метод. Отдельной «сетевой» видимости не писать.
2. `Multiplayer/TurnFeedProducer.cs` (работает на машине-арендаторе: клиент в свой ход, хост в ходы
   своего человека, AI, нейтралов):
   - подписки на события шага «Читать»; для каждого события и каждого **удалённого** зрителя-человека
     (не арендатор, не выбывший) — фильтр `ArmyVisibility.CanSee`/`VisionSystem.IsVisible(viewer, hex)`.
   - `ArmyRelocated(army, from, to)`: если зритель видит армию в `to` или видел в `from` → добавить шаг
     в путь этой армии (`ArmyPath`, накапливается в пределах кадра); если армия стала видимой —
     `ArmyAppeared`; если ушла из видимости — `ArmyGone(LeftView)` с конечной точкой шага. Правило «что
     видно при уходе в туман» **не писать заново**: оно уже есть в `MapObservationSystem.CaptureDeparture`
     (зрители `VisionSystem.ViewersOf(from)`, которые не видят `to`, получают `ObservedArmy … AtObservedEndpoint(to)`
     и не узнают содержимого гекса назначения). Вынести из него чистую функцию «кто из зрителей и что видит при
     этом шаге» и вызывать её и из `CaptureDeparture`, и из ленты (одна логика).
   - `ArmyRemoved` → `ArmyGone(Destroyed|Merged)` для видевших.
   - бои: начало/конец столкновения в `BattleEncounterCoordinator` (найти точку начала и итога;
     при отсутствии события — добавить `public static event` там, где столкновение уже регистрируется) →
     `BattleAt` для видящих гекс.
   - удары авиации/ракет/бомб (`StrikeCompleted` и аналоги взрывов) → `Strike`, если виден любой из гексов,
     но **каждый конец передаётся, только если виден этому зрителю** (невидимое начало = удар «из тумана»;
     невидимая цель = «в туман»). Точка запуска в тумане не раскрывается.
   - здания (`BaseFounded`, `BuildingDestroyed`, `BaseCaptured`, `VisualStateChanged`) → `BuildingChanged`.
   - `AiActivityFeed.Reported` → `TurnActivity` всем зрителям (без координат — фильтр не нужен).
   - внешний вид армии (`appearance`) — ровно то, что нужно токену карты (цвет/флаг владельца, воздушная
     ли, число видимых юнитов): построить из `ObservedArmy` для зрителя, не из скрытых данных.
   - отправка: пакет `FeedBatch` на зрителя не чаще раза в 100 мс; хост ретранслирует адресату.
3. `Multiplayer/TurnFeedPresenter.cs` (на зрителе; MonoBehaviour в сцене Game, поля — UI_Assembly.md
   «TurnFeedPresenter»):
   - `ArmyPath`: если у зрителя есть визуал этой армии — скрыть его на время ленты; показать
     «призрачный» токен (тот же префаб/спрайт, что у армии, через фабрику, которой пользуется
     `ArmyController`; не создавать второй вид токена) и провести его по гексам со скоростью
     обычной анимации движения; разрыв пути — мгновенный перенос; стрелка — `MoveArrowMarker`.
   - `ArmyAppeared/ArmyGone` — показать/скрыть призрак; `BattleAt` — маркер боя на гексе до итога;
     `Strike` — существующий эффект удара/стрелы, если он вызывается без мировых объектов, иначе стрелка;
     `BuildingChanged` — короткая подсветка гекса; `TurnActivity` → `popupPanel.ShowForOther(player, phrase)`.
   - камера **не** двигается сама (наблюдатель может смотреть куда хочет).
   - При применении нового канона (`MatchSnapshotService.CanonApplied`) — удалить все призраки,
     вернуть скрытые визуалы, очистить очередь.
4. Перегрузка: если очередь анимаций > 3 с отставания — проигрывать ускоренно (×3).
5. Лента не пишет в мир наблюдателя, не вызывает `ArmyRegistry`, `VisionSystem`, `HumanVisualMemory`.

## Тесты
- `TurnFeedFilterTests` (логика фильтра вынесена в чистый класс `TurnFeedFilter` с входами
  «видимость зрителя до/после», «скрытность»): армия в тумане → ничего; вход в видимость → Appeared +
  путь; уход → Gone(LeftView) с конечной точкой, как `CaptureDeparture`; скрытая (stealth) армия на видимом гексе →
  ничего; бой на видимом гексе → BattleAt; удар из тумана по видимому гексу → `Strike(from = пусто, to)`.
- Существующие тесты наблюдения при уходе (`CaptureDeparture`, `HumanVisualMemory*`) — зелёные после выноса функции.
- `FeedBatchCodecTests`: круговой проход всех видов событий.
- `ArmyVisibility` — существующие тесты видимости/скрытности зелёные.

## Ручная проверка (владелец)
Dev, A и B: A ведёт армию через зону, видимую B, → у B токен движется в реальном времени, за туманом
исчезает; бой A с нейтралом в зоне B → маркер боя; ход AI — строка активности и движения AI в тумане B;
скрытая армия A не видна B. После канона — всё на своих местах, без дублей.
