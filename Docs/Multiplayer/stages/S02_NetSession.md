# S02 — Game.Net.Core: транспорт, сессия, интерфейсы платформы

| Поле | Значение |
|---|---|
| Цель | звёздная сессия хост ↔ клиенты поверх любого `ITransport`: рукопожатие, ростер, ping, обрыв, токен возврата, ретрансляция |
| Зависит от | S01 |
| Масштаб | изменение архитектуры (новый модуль) |
| Объём | ~12 новых файлов, ~900 строк + ~400 строк тестов |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
`Protocol.md` §2, §3.1, §3.9 («Обрыв со стороны клиента», «Возврат игрока»); `Messages.md` §3.1; результат S01.

## 2. Границы
### Создать (`Assets/Scripts/Net/Core/`)
| Файл | Содержимое |
|---|---|
| `ITransport.cs` | `NetConnectionId`, `TransportEventKind`, `TransportEvent`, `ITransport` |
| `LoopbackTransport.cs` | `LoopbackNetwork` + `LoopbackTransport` (для тестов) |
| `INetPlatform.cs` | `IPlatformIdentity`, `ILobbyService`, `INetPlatform`, `NetPlatformRegistry`, DTO лобби |
| `Messages/SessionMessages.cs` | все сообщения `Messages.md` §3.1 (`Chunk` уже есть из S01) |
| `NetMessages.cs` | `RegisterAll(NetMessageCodec)` |
| `Session/SessionRoster.cs`, `Session/NetSession.cs`, `Session/HostSession.cs`, `Session/ClientSession.cs` | сессия |
| `Assets/Editor/Tests/Net/HostClientHandshakeTests.cs`, `SessionHeartbeatTests.cs`, `SessionRelayTests.cs`, `KickTests.cs` | тесты §5 |
### Изменить
| Файл | Что именно |
|---|---|
| `Assets/Scripts/Setup/MatchStateInventory.cs` | одна запись `new MatchStateEntry("Game.Net.NetPlatformRegistry", MatchStateKind.Wiring)` (строкой, без ссылки на сборку `Game.Net`): статический реестр фабрик — проводка, настраиваемая владельцем (решение владельца 2026-11-30) |
### Запрещено трогать
Код игры (кроме записи выше), сцены, пакеты; сообщения лобби, чата и матча (S06+).

## 3. Контракты (C#)
```csharp
namespace Game.Net
{
    public readonly struct NetConnectionId : System.IEquatable<NetConnectionId>
    { public readonly uint Value; public NetConnectionId(uint v) { Value = v; } /* Equals/GetHashCode/== как у NetPeerId */ }

    public enum TransportEventKind { Connected, Data, Disconnected }

    public readonly struct TransportEvent
    {
        public readonly TransportEventKind Kind;
        public readonly NetConnectionId Connection;
        public readonly NetPeerId RemotePeer;   // личность удалённой стороны знает ТРАНСПОРТ (Steam: SteamID соединения)
        public readonly byte[] Data;            // только Kind == Data
        public readonly string Reason;          // только Kind == Disconnected
        public TransportEvent(TransportEventKind k, NetConnectionId c, NetPeerId p, byte[] d, string r)
        { Kind = k; Connection = c; RemotePeer = p; Data = d; Reason = r; }
    }

    public interface ITransport : System.IDisposable
    {
        bool IsListening { get; }
        void Listen();
        NetConnectionId Connect(string address);            // SteamID64 (decimal) или "host:port"
        void Send(NetConnectionId connection, byte[] frame); // надёжно и по порядку
        void Close(NetConnectionId connection, string reason);
        void Poll(System.Collections.Generic.List<TransportEvent> into); // только главный поток
    }

    public interface IPlatformIdentity { NetPeerId LocalPeer { get; } string DisplayName { get; } }

    public enum LobbyVisibility : byte { Public, FriendsOnly, InviteOnly }

    public sealed class LobbyInfo
    {
        public string Id, Name, HostName, Map, Biome, BuildHash, MpSaveMatchId, HostAddress;
        public int Players, Max, TimerSeconds;
        public bool HasPassword, InGame, IsFriendLobby;
        public NetPeerId Owner;
    }
    public sealed class LobbySearchFilter { public bool ShowFull, ShowPassworded; public string BuildHash; }
    public sealed class LobbyCreateRequest
    {
        public string Name; public LobbyVisibility Visibility; public int MaxMembers;
        public System.Collections.Generic.Dictionary<string, string> Data;
    }

    public interface ILobbyService
    {
        void Create(LobbyCreateRequest request, System.Action<bool, string, string> done);   // ok, lobbyId, error
        void Search(LobbySearchFilter filter, System.Action<System.Collections.Generic.IReadOnlyList<LobbyInfo>, string> done);
        void Join(string lobbyId, System.Action<bool, LobbyInfo, string> done);
        void Leave();
        void SetData(string key, string value);
        string GetData(string key);
        event System.Action<string> JoinRequestedExternally;   // приглашение Steam / +connect_lobby
        void Tick();
    }

    public interface INetPlatform
    {
        string Name { get; }                      // "steam" | "dev"
        bool TryInitialize(out string error);
        IPlatformIdentity Identity { get; }
        ILobbyService Lobbies { get; }
        ITransport CreateTransport();
        void Tick();
        void Shutdown();
    }

    public static class NetPlatformRegistry
    {
        public static void Register(string name, System.Func<INetPlatform> factory);
        public static bool TryCreate(string name, out INetPlatform platform);
    }

    public enum ClientState { Idle, Connecting, Connected, Rejected, Lost }

    public sealed class SessionMember
    {
        public NetPeerId Peer; public NetConnectionId Connection; public string Name; public int SlotIndex;
        public int PingMs; public MemberState State; public string ReconnectToken; public long LastHeardMs;
    }
    public sealed class SessionRoster
    {
        public System.Collections.Generic.IReadOnlyList<SessionMember> Members { get; }
        public SessionMember Find(NetPeerId peer);
        public SessionMember FindByToken(string token);
    }

    public abstract class NetSession
    {
        protected NetSession(ITransport transport, NetMessageCodec codec);
        public void Tick(long nowMs);                                    // Poll → chunks → decode → dispatch; ping/таймауты
        public void Subscribe<T>(System.Action<T, NetPeerId> handler) where T : INetMessage;
        protected void SendRaw(NetConnectionId c, INetMessage m);       // сам режет > ChunkSize через NetChunker
    }

    public sealed class HostSession : NetSession
    {
        public HostSession(ITransport t, NetMessageCodec codec, NetPeerId hostPeer, string hostName);
        public void Start(string passwordHash, int maxMembers, string buildHash);
        public SessionRoster Roster { get; }
        public void SendTo(NetPeerId peer, INetMessage m);
        public void Broadcast(INetMessage m, NetPeerId except = default);
        public void Kick(NetPeerId peer, string reason);
        public event System.Action<NetPeerId> MemberJoined;
        public event System.Action<NetPeerId> MemberLost;
        public event System.Action<NetPeerId, ResumeInfo> MemberReturned;   // разбор веток возврата — мост (S18b)
        public event System.Action<NetPeerId> MemberLeft;
    }

    public sealed class ClientSession : NetSession
    {
        public ClientSession(ITransport t, NetMessageCodec codec, string buildHash);   // buildHash → Hello.BuildHash
        public ClientState State { get; }
        public RejectReason? RejectedReason { get; }
        public NetPeerId LocalPeer { get; }                              // из Welcome
        public string ReconnectToken { get; }
        public void Connect(string address, string name, string passwordHash, string reconnectToken, ResumeInfo resume);
        public void Reconnect(ResumeInfo resume);                        // тот же адрес и токен
        public void Send(INetMessage m);
        public event System.Action Connected;
        public event System.Action HostLeft;                             // явный выход хоста
        public event System.Action ConnectionLost;                       // транспортный обрыв или 10 с тишины
    }
}
```
Время — всегда параметр `nowMs`; `DateTime.Now` в логике запрещён.

### Уточнения реализации (S02, 2026-11-30) — дополняют контракт, не меняют его
- **`ITransport` (обязательно для S03/S04):** `Close(conn)` у закрывающей стороны события **не** порождает; удалённая сторона
  получает `Disconnected(reason)` **после** всех кадров, отправленных до закрытия (`Reject` → `Close` доходит в этом порядке).
  Неудачный `Connect` возвращает id и кладёт `Disconnected` с этим id (без `Connected`). `Send` в закрытое соединение
  молча теряет кадр.
- `NetSession`: константы `PingIntervalMs = 2000`, `SilenceTimeoutMs = 10000` (порог `>=`), `HelloTimeoutMs = 10000`; поле
  `Action<string> Log` — неизвестные сообщения, ошибки протокола, исключения подписчиков (исключение подписчика ловится и
  пишется в `Log`, остальные события пакета обрабатываются). Подписчики получают **все** сообщения, включая сессионные
  (`Welcome`, `Reject`, `Kick`, `RosterUpdate`, …), после внутренней обработки. Ошибка разбора → `Disconnect(ProtocolError)` + закрытие.
- `HostSession`: до `Hello` с соединения принимается только `Hello` (иное → `ProtocolError`); `Hello` без токена от peer, уже
  стоящего в ростере (включая хоста), → `Reject(TokenPeerMismatch)` («переподключись с токеном»); возврат по токену при ещё
  открытом старом соединении заменяет его без `MemberLost`. `Disconnect` от клиента → участник удаляется (токен отозван),
  `MemberLeft`. `Kick` → `Kick`, закрытие, удаление, `MemberLeft`. `maxMembers` считает хоста. `RosterUpdate` — при входе,
  возврате, потере, выходе и (если изменился пинг) перед очередной рассылкой `Ping`. Тишина → `Disconnect(Timeout)` + закрытие.
- `ClientSession`: `ClientState` объявлен в `ClientSession.cs`. `Kick` и `Reject` → `State = Rejected` (`RejectedReason = Kicked` для
  `Kick`), `ConnectionLost` не поднимается. `Disconnect(HostLeft)` → `State = Idle`, `HostLeft`. `Disconnect` с другой причиной
  отдельно не обрабатывается — следом идёт транспортное закрытие → `ConnectionLost`. `Send` вне `Connected` — кадр
  отбрасывается с записью в `Log`. Отсчёт тишины после `Connect`/`Reconnect` начинается со следующего `Tick` (они вызываются
  вне `Tick`). `Reconnect` допустим и после `Rejected` (вход отозванным токеном → `Reject(Kicked)`).
- `LoopbackTransport.OpenConnections` — тестовый помощник (чтобы слать «сырые» куски в обход сессии).
- Тесты сверх §5: `SessionHeartbeatTests.SilenceMakesLost` (10 с без данных при `SetPaused`), `…PingKeepsConnectionAlive`
  (30 с регулярных тиков без ложного обрыва). Общий помощник тестов `SessionTestKit` — в `HostClientHandshakeTests.cs`.

## 4. Шаги
1. **`ITransport` и `LoopbackTransport`.** `LoopbackNetwork` — общий объект; `Create(address, peer)` создаёт транспорт.
   `Connect(address)` → у обеих сторон `Connected` на следующем `Poll`, с `RemotePeer` другой стороны. `Send` кладёт кадр в
   очередь получателя. Только для тестов: `DropConnection(peer)` — `Disconnected("dropped")` у обеих сторон без сообщения
   `Disconnect`; `SetPaused(bool)` — задерживать доставку.
2. **Сообщения §3.1** по образцу `Messages.md` §1; `NetMessages.RegisterAll` (вызывать в конструкторе тестового кодека).
3. **`NetSession.Tick(nowMs)`:**
   ```text
   transport.Poll(events)
   для каждого события:
     Connected    → OnConnected(conn, ev.RemotePeer)
     Disconnected → OnDisconnected(conn, ev.Reason)
     Data         → если тип кадра Chunk: assemblers[conn].TryAdd(...); если собран — обработать собранный кадр
                    codec.TryDecode(frame) ? Dispatch(message, PeerOf(conn)) : Close(conn, "protocol")
   для каждого сборщика: DropExpired(nowMs); OnTick(nowMs)
   ```
   Сборщик фрагментов — **на соединение**: `Dictionary<NetConnectionId, NetChunkAssembler> assemblers` (создаётся на
   `Connected`, удаляется на `Disconnected`). `TransferId` уникален только у отправителя: два клиента могут одновременно
   прислать кадры с одинаковым id, и общий сборщик смешал бы их фрагменты.
   ```text
   ```
   Диспетчер — `Dictionary<Type, List<Delegate>>`; неизвестный тип — лог через `Action<string> Log` (поле, по умолчанию null).
4. **`HostSession`:**
   - `Connected(conn, peer)`: запомнить `conn → peer`; ждать `Hello` 10 с, иначе закрыть.
   - `Hello`:
     ```text
     if hello.BuildHash != buildHash → Reject(VersionMismatch); Close
     if passwordHash != null && hello.PasswordHash != passwordHash → Reject(WrongPassword); Close
     if hello.ReconnectToken != null:
         m = roster.FindByToken(token)
         if m == null → Reject(Kicked); Close             // токен неизвестен или отозван
         if m.Peer != peer → Reject(TokenPeerMismatch); Close
         m.Connection = conn; m.State = Connected; send Welcome(m.Peer, token, roster); MemberReturned(peer, hello.Resume)
     else:
         if roster.Count >= maxMembers → Reject(LobbyFull); Close
         m = new SessionMember(peer, conn, name, token = Guid.NewGuid().ToString("N")); send Welcome; MemberJoined(peer)
     Broadcast(RosterUpdate)
     ```
   - каждые 2 с `Ping` всем; `Pong` → `PingMs`; любой кадр обновляет `LastHeardMs`; тишина 10 с или `Disconnected` →
     `State = Lost`, `MemberLost(peer)`, `RosterUpdate`.
   - `Kick(peer)`: `Kick` → `Close`; токен отзывается.
   - хост — член ростера со слотом 0 и своим `NetPeerId`, без соединения.
5. **`ClientSession`:**
   - `Connect` → `transport.Connect(address)`; на `Connected` — `Hello` (`BuildHash` из конструктора, токен и `resume`).
   - `Welcome` → `State = Connected`, `LocalPeer`, `ReconnectToken`, `Connected`; `Reject` → `State = Rejected`.
   - `Ping` → `Pong`. `Disconnect` с `Reason == HostLeft` → `HostLeft` (в S11c сюда же подписывается `MatchAborted(HostLeft)`).
   - транспортный `Disconnected` без `HostLeft` или тишина 10 с → `State = Lost`, `ConnectionLost`. Сессия **ничего не
     очищает** в верхних слоях.
   - `Reconnect(resume)` → новое соединение на тот же адрес, `Hello` с тем же токеном и новым `resume`.
6. **`NetPlatformRegistry`** — статический словарь фабрик; повторная регистрация имени заменяет фабрику. Запись в
   `MatchStateInventory` — вид `Wiring`, без `Reset` (см. «Изменить»), иначе `MatchStateInventoryTests` красный.

## 5. Тесты (`Assets/Editor/Tests/Net/`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `HostClientHandshakeTests.TwoClientsJoin` | хост + 2 клиента Loopback → Tick до установления → ростер у всех из 3, `MemberJoined` ×2 |
| `…WrongPasswordRejected` | хост с паролем, клиент с другим → `State == Rejected`, `RejectedReason == WrongPassword` |
| `…VersionMismatchRejected` | другой buildHash → `VersionMismatch` |
| `…LobbyFullRejected` | max 2, третий → `LobbyFull` |
| `SessionHeartbeatTests.DropMakesLost` | `DropConnection`, nowMs += 10 001 → у хоста `Lost`, у клиента `ConnectionLost`, не `HostLeft` |
| `…ReconnectSameSlot` | после обрыва `Reconnect(resume)` → тот же `SlotIndex`, `MemberReturned` с тем же `resume` |
| `…TokenWithOtherPeerRejected` | токен A, транспорт с peer B → `Reject(TokenPeerMismatch)` |
| `…HostLeftIsDistinct` | хост шлёт `Disconnect(HostLeft)` → у клиента `HostLeft`, `ConnectionLost` не вызван |
| `SessionRelayTests.ParallelSameTransferIdSeparate` | клиенты A и B одновременно шлют хосту по кадру 600 КБ с одинаковым `TransferId`, фрагменты перемешаны → хост собрал оба кадра целыми, содержимое не смешано |
| `SessionRelayTests.LargeFrameArrives` | клиент A → хост → B кадр 1 МБ → B получил целым |
| `KickTests.KickRevokesToken` | Kick → клиент получил `Kick`; вход с тем же токеном → `Reject(Kicked)` |

Образец:
```csharp
[Test] public void DropMakesLost()
{
    var net = new LoopbackNetwork(); long now = 0;
    var host = new HostSession(net.Create("host", new NetPeerId(1)), Codec(), new NetPeerId(1), "H");
    host.Start(null, 4, "b");
    var client = new ClientSession(net.Create("c", new NetPeerId(2)), Codec(), "b");
    bool lost = false, left = false; client.ConnectionLost += () => lost = true; client.HostLeft += () => left = true;
    client.Connect("host", "C", null, null, default);
    for (int i = 0; i < 5; i++) { host.Tick(now); client.Tick(now); }
    net.DropConnection(new NetPeerId(2));
    now += 10_001; host.Tick(now); client.Tick(now);
    Assert.That(host.Roster.Find(new NetPeerId(2)).State, Is.EqualTo(MemberState.Lost));
    Assert.That(lost, Is.True); Assert.That(left, Is.False);
}
private static NetMessageCodec Codec() { var c = new NetMessageCodec(); NetMessages.RegisterAll(c); return c; }
```

## 6. Ожидаемый результат
Сессия работает поверх Loopback без Unity; все ветки рукопожатия и обрыва покрыты тестами.

## 7. Критерии приёмки
- [x] Тесты §5 зелёные в ai-verify.
- [x] Нет `UnityEngine` в `Net/Core`.
- [x] `Hello` не содержит peer; peer участника берётся из `TransportEvent.RemotePeer`.

## 8. Ручная проверка
Нет: это сеть без игры.

## 9. Стоп-условия
Понадобились потоки или асинхронность в `Net/Core` → стоп (потоки допустимы только в транспортах S03/S04).

## 10. Не делать
Сообщения лобби, чата и матча; доверять peer из сообщений; очищать состояние клиента при `ConnectionLost`.

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] 5 - [x] 6 - [x] тесты - [x] PROGRESS.md
