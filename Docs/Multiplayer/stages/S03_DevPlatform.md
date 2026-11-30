# S03 — Dev-платформа: TCP-транспорт и файловое лобби

**Цель.** Запускать 2–4 экземпляра игры на одном ПК (редактор + сборки) без Steam: вся
дальнейшая разработка и ручные проверки идут через неё. Steam не запускается дважды под одним аккаунтом.
**Зависит от:** S02. **Масштаб:** новый модуль.

## Шаги
1. `Assets/Scripts/Net/Dev/Game.Net.Dev.asmdef`: `references: ["Game.Net.Core"]`, `noEngineReferences: true`.
2. `TcpDevTransport : ITransport`:
   - хост: `TcpListener` на `127.0.0.1:<port>` (порт по умолчанию 27777; конструктор принимает порт);
   - клиент: адрес `"host:port"`;
   - кадрирование: `int длина` + кадр; приём в фоновом потоке на соединение, события складываются в
     `ConcurrentQueue<TransportEvent>`; `Poll` (главный поток) только вычерпывает очередь;
   - отправка — синхронная запись в `NetworkStream` под `lock` на соединение;
   - преамбула соединения: клиент сразу после connect пишет свой `NetPeerId` (8 байт, из `-mpid`); хост
     поднимает событие `Connected` с `RemotePeer` только после её чтения (так Dev даёт ту же форму личности,
     что Steam; подлинность не проверяется — только отладка);
   - `Dispose` закрывает всё и дожидается потоков (таймаут 1 с).
3. `DevLobbyService : ILobbyService`: каталог `Path.Combine(Path.GetTempPath(), "rustmarch-dev-lobbies")`;
   `Create` пишет `<lobbyId>.json` (поля `LobbyInfo` + `HostAddress = 127.0.0.1:port` + `HeartbeatUtc`),
   обновляет `HeartbeatUtc` раз в 2 с в `Tick`; `Search` читает файлы, отбрасывает устаревшие (> 10 с);
   `Join` возвращает `LobbyInfo` с адресом; `Leave` хоста удаляет файл. JSON — вручную
   (`System.Text` построчно) или через простой собственный сериализатор: `JsonUtility` недоступен без UnityEngine.
   Допустимо хранить файл в формате `key=value` построчно — проще и надёжнее; выбрать один и описать в комментарии класса.
4. `DevPlatformIdentity : IPlatformIdentity`: из аргументов командной строки
   `-mpname <ник>` и `-mpid <число>` (передаются конструктору списком аргументов — чтение
   `Environment.GetCommandLineArgs()` делает мост S05); по умолчанию — `Environment.UserName + случайное число`, id случайный.
5. `DevNetPlatform : INetPlatform` (транспорт + лобби + личность) и регистрация
   `NetPlatformRegistry.Register("dev", …)` — вызывает мост (S05), т.к. сборка без UnityEngine не имеет
   `RuntimeInitializeOnLoadMethod`.
6. Документ `Docs/Multiplayer/DevTesting.md`: как запустить хост в редакторе и клиент из сборки
   (`Rustmarch.exe -mpdev -mpname Bob`), как два клиента из сборок, как смотреть логи
   (`%USERPROFILE%/AppData/LocalLow/<company>/<product>/Player.log`). Обязательно указать: каждый
   экземпляр запускается со своим `-mpid` — иначе они делят один профиль коллекции (S05 шаг 2а).

## Тесты
- `TcpDevTransportTests` (реальный localhost, порт 0 = свободный): соединение, 1000 сообщений по
  порядку, кадр 2 МБ, закрытие с обеих сторон → `Disconnected`. Если среда тестов запрещает сокеты —
  пометить тест `[Category("Extended")]` и написать об этом в отчёте.
- `DevLobbyServiceTests`: create → search видит; устаревший файл не виден; leave удаляет (временный каталог теста).

## Критерии приёмки
- [ ] Тесты зелёные. - [ ] DevTesting.md написан. - [ ] PROGRESS.md.
