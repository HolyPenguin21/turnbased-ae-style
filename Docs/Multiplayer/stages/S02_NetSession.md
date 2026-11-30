# S02 — Game.Net.Core: транспорт, сессия, интерфейсы платформы

**Цель.** Звёздная сессия хост ↔ клиенты поверх любого `ITransport`: рукопожатие с проверкой
версии и пароля, ростер, ping, обнаружение обрыва, токен переподключения, ретрансляция хостом.
Плюс интерфейсы платформы (личность, лобби), которые реализуют S03/S04.
**Зависит от:** S01. **Масштаб:** новый модуль.
**Читать:** Protocol.md §2, §3.1, §4; README §4.1.

## Шаги
1. `ITransport.cs`:
   ```csharp
   public readonly struct NetConnectionId { public readonly uint Value; ... }
   public enum TransportEventKind { Connected, Data, Disconnected }
   public readonly struct TransportEvent { Kind; NetConnectionId Connection; NetPeerId RemotePeer; byte[] Data; string Reason; }
   // RemotePeer заполняется в Connected и далее: личность удалённой стороны знает ТРАНСПОРТ
   // (Steam — подтверждённый SteamID соединения; Dev — id из преамбулы соединения, S03), а не Hello.
   public interface ITransport : IDisposable {
       bool IsListening { get; }
       void Listen();                                   // хост
       NetConnectionId Connect(string address);         // клиент; address — SteamID64 или "host:port"
       void Send(NetConnectionId c, byte[] frame);      // надёжно, по порядку
       void Close(NetConnectionId c, string reason);
       void Poll(List<TransportEvent> into);            // только главный поток
   }
   ```
2. `LoopbackTransport.cs`: `LoopbackNetwork` (общая «сеть» в памяти) + транспорты, адрес —
   строка-имя. Доставка на следующем `Poll`. Методы для тестов: `DropConnection(c)` (обрыв без
   вежливого закрытия), `SetPaused(bool)` (задержка доставки).
3. `IPlatformIdentity.cs`: `NetPeerId LocalPeer; string DisplayName; bool IsAvailable; string UnavailableReason`.
   `INetPlatform.cs` — одна точка доступа к платформе: `string Name; IPlatformIdentity Identity; ILobbyService Lobbies;
   ITransport CreateTransport(); bool TryInitialize(out string error); void Tick(); void Shutdown();`.
   `NetPlatformRegistry` (static): `Register(string name, Func<INetPlatform> factory)`, `TryCreate(name, out INetPlatform)`.
   Причина: `versionDefines` (`STEAMWORKS_NET`) действует **только внутри** сборки `Game.Net.Steam`, поэтому
   Assembly-CSharp не может писать `#if STEAMWORKS_NET`; Steam-сборка регистрирует себя сама (S04), мост
   спрашивает реестр по имени (S05).
4. `ILobbyService.cs` + DTO (`LobbyInfo { string Id; string Name; string HostName; int Players; int Max;
   string Map; string Biome; int TimerSeconds; bool HasPassword; bool InGame; bool IsFriendLobby; string BuildHash; string MpSaveMatchId; NetPeerId Owner; string HostAddress }`,
   `LobbySearchFilter { bool ShowFull; bool ShowPassworded; }`, `enum LobbyVisibility { Public, FriendsOnly, InviteOnly }`,
   `LobbyCreateRequest`). Методы асинхронные через колбэки (без `Task`, чтобы не тащить
   синхронизацию потоков): `Create(req, Action<bool,string lobbyId,string error>)`,
   `Search(filter, Action<IReadOnlyList<LobbyInfo>,string error>)`, `Join(lobbyId, Action<bool,LobbyInfo,string>)`,
   `Leave()`, `SetData(key,value)`, `GetData(key)`, `event Action<string lobbyId> JoinRequestedExternally`
   (приглашение Steam), `void Tick()`.
5. Сообщения §3.1 (`Hello, Welcome, Reject, Disconnect, Ping, Pong, RosterUpdate, Kick`) — классы
   `INetMessage` в `Messages/SessionMessages.cs`, регистрация в `NetMessages.RegisterAll(codec)`
   (один статический метод, который будет пополняться в следующих этапах).
6. `SessionRoster` / `SessionMember { NetPeerId Peer; NetConnectionId Connection; string Name; int SlotIndex; int PingMs; MemberState State; string ReconnectToken; }`.
7. `NetSession` (абстрактный, общий цикл): `Tick(long nowMs)` — `transport.Poll`, сборка кусков
   (`NetChunkAssembler`), `codec.TryDecode`, вызов `On(message, from)`; отправка через
   `Send(conn, msg)` с автоматическим разбиением > 256 КБ. Событие
   `event Action<INetMessage, NetPeerId> MessageReceived` для верхних слоёв (лобби, чат, матч) —
   **один** диспетчер на сессию; слои подписываются по типу: `Subscribe<T>(Action<T, NetPeerId>)`.
8. `HostSession`: `Start(password, maxMembers, buildHash)`; peer участника = `TransportEvent.RemotePeer`
   соединения (в `Hello` peer не передаётся и ему не доверяют); на `Hello`: проверить buildHash → пароль
   (sha256, сравнение) → места → выдать `Welcome` (+ новый reconnectToken = Guid, **привязанный к peer**); при
   наличии reconnectToken от `Lost`-участника — вернуть ему прежний слот, только если peer соединения совпадает с
   peer токена (иначе `Reject`). Поле `Hello.resume` (Protocol.md §3.1) сессия передаёт вверх как есть — разбор
   веток возврата делает мост (S18). `Ping` раз в 2 с; нет данных
   10 с → `State = Lost`, событие `MemberLost`; `MemberReturned` при переподключении по токену.
   `Broadcast(msg, except)`, `SendTo(peer, msg)`, `Relay(msg, toPeer)`. `Kick(peer, reason)`.
9. `ClientSession`: `Connect(address, name, passwordHash, reconnectToken, resume)`; состояние
   `Connecting → Connected | Rejected(reason) | Lost`; отвечает `Pong`; хранит ростер из
   `RosterUpdate`. **Два разных события** (Protocol.md §3.9 «Обрыв со стороны клиента»): `HostLeft` — получен
   `MatchAborted(HostLeft)` или `Disconnect` с причиной «хост вышел»; `ConnectionLost` — транспортный
   `Disconnected` без такой причины или 10 с тишины. `Reconnect()` — повторное соединение с тем же токеном и
   актуальным `resume`; сама сессия ничего из верхних слоёв при `ConnectionLost` не очищает.
10. Время — параметр `nowMs` (тесты управляют им), не `DateTime.Now` внутри логики.

## Тесты (`Assets/Editor/Tests/Net/`)
- `HostClientHandshakeTests`: подключение двух клиентов через Loopback → ростер у всех; неверный
  пароль → `Reject(WrongPassword)`; другой buildHash → `Reject(VersionMismatch)`; полное лобби → `LobbyFull`.
- `SessionHeartbeatTests`: обрыв (`DropConnection`) → через 10 с `Lost` у хоста и `ConnectionLost` у клиента;
  переподключение с токеном → тот же слот, `MemberReturned`; токен, предъявленный с другим peer, → `Reject`.
- `SessionRelayTests`: клиент A → хост → клиент B; большой (1 МБ) кадр доходит целым.
- `ClientLossKindTests`: `DropConnection` → `ConnectionLost` (не `HostLeft`); `MatchAborted(HostLeft)` → `HostLeft`;
  после `ConnectionLost` `Reconnect()` с тем же токеном возвращает тот же слот.
- `KickTests`: кик → клиент получает `Kick`, соединение закрыто, повторный вход с тем же токеном отклонён.

## Критерии приёмки
- [ ] Все тесты зелёные без Unity (ai-verify). - [ ] Нет `UnityEngine` в модуле. - [ ] PROGRESS.md.

## Не делать
Не реализовывать лобби/чат/матч — только сессию и интерфейсы.
