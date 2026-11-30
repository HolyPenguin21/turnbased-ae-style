# S03 — Dev-платформа: TCP-транспорт и файловое лобби

| Поле | Значение |
|---|---|
| Цель | 2–4 экземпляра игры на одном ПК соединяются без Steam (вся разработка и ручные проверки идут через это) |
| Зависит от | S02 |
| Масштаб | изменение архитектуры (новый модуль) |
| Объём | 5 новых файлов, ~500 строк + ~150 строк тестов, 1 документ |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
Результат S02 (`ITransport`, `ILobbyService`, `INetPlatform`); `Protocol.md` §3.1 (идентичность из транспорта).

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Dev/Game.Net.Dev.asmdef` | `{ "name": "Game.Net.Dev", "references": ["Game.Net.Core"], "noEngineReferences": true, "autoReferenced": true }` |
| `Assets/Scripts/Net/Dev/TcpDevTransport.cs` | TCP-транспорт |
| `Assets/Scripts/Net/Dev/DevLobbyService.cs` | файловый реестр лобби |
| `Assets/Scripts/Net/Dev/DevPlatformIdentity.cs` | личность из аргументов |
| `Assets/Scripts/Net/Dev/DevNetPlatform.cs` | `INetPlatform` |
| `Assets/Editor/Tests/Net/TcpDevTransportTests.cs`, `DevLobbyServiceTests.cs` | тесты |
| `Docs/Multiplayer/DevTesting.md` | инструкция запуска |
### Запрещено трогать
Код игры, `Net/Core` (кроме исправления найденной ошибки — тогда отдельный коммит и запись в отчёт).

## 3. Контракты (C#)
```csharp
namespace Game.Net.Dev
{
    public sealed class TcpDevTransport : ITransport
    {
        public TcpDevTransport(NetPeerId localPeer, int listenPort = 27777);
        public int BoundPort { get; }      // фактический порт (тесты передают 0)
        // ITransport …
    }
    public sealed class DevLobbyService : ILobbyService
    {
        public DevLobbyService(string directory, IPlatformIdentity identity, System.Func<long> clockMs);
        // ILobbyService …
    }
    public sealed class DevPlatformIdentity : IPlatformIdentity
    {
        public DevPlatformIdentity(string[] commandLineArgs);   // -mpname <ник> -mpid <ulong>
    }
    public sealed class DevNetPlatform : INetPlatform
    {
        public DevNetPlatform(string[] commandLineArgs, string lobbyDirectory, System.Func<long> clockMs);
        // Name == "dev"
    }
}
```

### Уточнения реализации (S03, 2026-11-30) — дополняют контракт, не меняют его
- **`TcpDevTransport`:** `public const int DefaultPort = 27777`; `BoundPort` = 0 до `Listen`. Адрес `Connect` — `"host:port"`,
  хост — IPv4-литерал или `localhost`, иначе сразу `Disconnected("unreachable")`. TCP-connect идёт в потоке соединения (отказ
  на Windows ~2 с); кадры, отправленные до его завершения, копятся и уходят после преамбулы. `Close`: у закрывающей стороны
  событий нет; ждёт текущую запись, затем FIN (`Shutdown(Send)`); если connect ещё идёт — поток соединения отправит
  накопленные кадры и FIN (как Loopback: `Connect` + `Send` + `Close` доставляет кадры). После локального `Close` чтение
  продолжается вхолостую до EOF другой стороны (закрытие без RST). Причина `Disconnected` у другой стороны — `"closed"`
  (TCP не переносит `reason` закрывающей стороны) или текст исключения. Кадр длиннее `NetProtocol.MaxBytes`: на отправке —
  `ArgumentException`, на приёме — разрыв `"frame size"`. На соединение две блокировки (запись; состояние + очередь событий),
  чтобы встречные большие `Send` не взаимоблокировались. `Dispose` ждёт потоки не более 1 с суммарно, затем рвёт сокеты.
- **Порт хоста:** `DevNetPlatform.CreateTransport()` → `new TcpDevTransport(LocalPeer, 0)` — порт выбирает ОС (несколько
  хостов на одном ПК без конфликта). Фактический порт попадает в `HostAddress` через `internal Func<int>
  DevLobbyService.ListenPort` (платформа отдаёт `BoundPort` последнего созданного транспорта, если он слушает; иначе
  `Create` → ошибка `"Listen before creating a lobby."`). `DevLobbyService` без платформы (`ListenPort` не задан) пишет
  `DefaultPort`.
- **`DevLobbyService`:** ключи файла — данные лобби `Protocol.md` §4 как есть + служебные `HostAddress`, `HeartbeatMs`,
  `Owner`, `Visibility` (через `SetData` не меняются). `LobbyInfo` собирается из ключей так же, как у Steam (`ver` →
  `BuildHash`, `pwd=1` → `HasPassword`, `state=ingame` → `InGame`, `mpsave` → `MpSaveMatchId`); `name`/`host`/`max` по
  умолчанию — из запроса и личности. Экранирование `\\`, `\=`, `\n`, `\r`; запись через временный файл + замену. `Search`:
  `BuildHash` сравнивается точно (как фильтр `ver` у Steam), `ShowFull = false` скрывает `players >= max`,
  `ShowPassworded = false` — `pwd=1`; видимость не фильтруется. Колбэки вызываются синхронно. `SetData` — только владелец;
  `GetData` участника перечитывает файл. `Join` принимает только id из букв и цифр. Каталог `null` → `DefaultDirectory()`.
- **Часы `clockMs` общие для всех процессов** (реальное время, мс): `HeartbeatMs` пишет хост, а сравнивает другой процесс.
  В S05 (`new DevNetPlatform(args, devLobbyDir, () => nowMs)`) `nowMs` для платформы должен быть реальным временем, а не
  временем с запуска процесса.
- **`DevPlatformIdentity`:** неверный `-mpid` (не число или 0) → `DevNetPlatform.TryInitialize` возвращает `false` с
  текстом; ник обрезается `NetProtocol.ClampNickname`. `DevNetPlatform.Shutdown` → `Lobbies.Leave()` (транспорты
  принадлежат сессиям). Статических полей в `Game.Net.Dev` нет (только константы).
- Сокетные тесты в ai-verify проходят — `[Category("Extended")]` не понадобился. Тесты сверх §5:
  `TcpDevTransportTests.CloseWhileConnectingDeliversQueuedFrames`, `…CloseWhileReceivingIsOrderly`,
  `…HostCloseAfterSendDeliversFramesFirst`, `…FailedConnectReturnsIdAndReportsUnreachable`,
  `…DisposeDisconnectsRemoteWithoutHanging`, `…TwoClientsGetSeparateConnections`, `…SessionsHandshakeOverTcp`;
  `DevLobbyServiceTests.SearchFilters`, `…TickKeepsHeartbeatAlive`, `…JoinReadsHostAddressAndData`,
  `…PlatformWritesTheListeningPort`, `…IdentityFromArguments`.

## 4. Шаги
1. **`TcpDevTransport`:**
   - хост: `TcpListener(IPAddress.Loopback, port)`; приём в фоновом потоке; клиент: `Connect("127.0.0.1:27777")`.
   - **Преамбула соединения:** клиент сразу после connect пишет 8 байт своего `NetPeerId` (little-endian); принимающая
     сторона читает их и только потом кладёт в очередь `Connected` с `RemotePeer` из преамбулы. Ответную преамбулу хост
     пишет так же (клиент узнаёт peer хоста). Подлинность не проверяется — только отладка.
   - кадрирование: `int` длина (little-endian) + кадр; лимит 32 МБ.
   - на каждое соединение — поток чтения; события → `ConcurrentQueue<TransportEvent>`; `Poll` (главный поток) только
     вычерпывает очередь; `Send` — запись в `NetworkStream` под `lock(connection)`.
   - `Dispose`: закрыть слушатель и сокеты, дождаться потоков (`Join(1000)`).
   ```csharp
   private void ReadLoop(Conn c)
   {
       try
       {
           c.RemotePeer = new NetPeerId(ReadULong(c.Stream));             // преамбула
           events.Enqueue(new TransportEvent(TransportEventKind.Connected, c.Id, c.RemotePeer, null, null));
           while (true)
           {
               int len = ReadInt(c.Stream);
               if (len < 0 || len > NetProtocol.MaxBytes) throw new IOException("frame size");
               events.Enqueue(new TransportEvent(TransportEventKind.Data, c.Id, c.RemotePeer, ReadExactly(c.Stream, len), null));
           }
       }
       catch (Exception ex) { events.Enqueue(new TransportEvent(TransportEventKind.Disconnected, c.Id, c.RemotePeer, null, ex.Message)); }
   }
   ```
2. **`DevLobbyService`:** каталог `Path.Combine(Path.GetTempPath(), "rustmarch-dev-lobbies")` (тест передаёт свой).
   Файл лобби `<lobbyId>.lobby` в формате `key=value` построчно (значения без переводов строк, `=` экранировать как `\=`).
   - `Create`: `lobbyId = Guid`; поля `LobbyInfo` + `HostAddress=127.0.0.1:<port>` + `HeartbeatMs`.
   - `Tick`: хост обновляет `HeartbeatMs` раз в 2 с.
   - `Search`: читает все файлы, отбрасывает `now - HeartbeatMs > 10 000`, применяет фильтр (`BuildHash`, `ShowFull`, `ShowPassworded`).
   - `Join(id)`: читает файл → `LobbyInfo` с `HostAddress`. `Leave` хоста удаляет файл.
3. **`DevPlatformIdentity`:** `-mpname` (иначе `Environment.UserName`), `-mpid` (иначе случайный `ulong ≠ 0`).
4. **`DevNetPlatform`:** собирает три объекта; `CreateTransport()` → `new TcpDevTransport(Identity.LocalPeer, port)`.
   Регистрацию `NetPlatformRegistry.Register("dev", …)` делает мост (S05): у сборки нет `UnityEngine`.
5. **`DevTesting.md`:** как запустить хост в редакторе и клиент из сборки (`Rustmarch.exe -mpdev -mpname Bob -mpid 2`),
   два клиента из сборок, где искать `Player.log`. Обязательно: **у каждого экземпляра свой `-mpid`** (S05 даёт ему
   отдельный каталог профиля).

## 5. Тесты
| Тест | Дано → Действие → Ожидание |
|---|---|
| `TcpDevTransportTests.ConnectsWithPreamblePeers` | хост (порт 0) и клиент → `Connected` у обоих с peer другой стороны |
| `…OrderedThousandMessages` | 1000 кадров → получены по порядку |
| `…LargeFrame` | кадр 2 МБ → целым |
| `…CloseRaisesDisconnected` | клиент `Close` → у хоста `Disconnected` |
| `DevLobbyServiceTests.CreateThenSearch` | Create → Search видит с теми же полями |
| `…StaleHidden` | `HeartbeatMs` старше 10 с → не виден |
| `…LeaveDeletes` | хост `Leave` → файла нет |

Сокетные тесты пометить `[Category("Extended")]`, если среда ai-verify запрещает сокеты (указать в отчёте).

## 6. Ожидаемый результат
Два экземпляра игры на одном ПК находят друг друга (это станет видно в S07).

## 7. Критерии приёмки
- [x] Тесты §5 зелёные. - [x] `DevTesting.md` написан. - [x] Нет `UnityEngine` в `Net/Dev`.

## 8. Ручная проверка
Нет (появится в S07).

## 9. Стоп-условия
Брандмауэр Windows блокирует loopback в тестах → тесты в `Extended`, отметить в PROGRESS.md.

## 10. Не делать
UDP-обнаружение, LAN за пределами localhost, шифрование.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] тесты - [x] PROGRESS.md
