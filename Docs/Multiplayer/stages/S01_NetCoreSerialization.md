# S01 — Game.Net.Core: сериализация, кадр, сжатие, куски

| Поле | Значение |
|---|---|
| Цель | чистая сборка `Game.Net.Core` с бинарным протоколом, на которой стоят все сетевые этапы |
| Зависит от | — |
| Масштаб | изменение архитектуры (новый модуль); игра не меняется |
| Объём | ~10 новых файлов, ~700 строк кода + ~300 строк тестов |
| Офлайн-поведение | не меняется |

## 1. Прочитать перед началом
| Файл | Зачем |
|---|---|
| `Docs/Multiplayer/Protocol.md` §1–§2 | формат кадра, лимиты |
| `Docs/Multiplayer/Messages.md` §1–§2 | правила сериализации, перечисления |
| `Assets/Scripts/DeckContracts/Game.DeckContracts.asmdef` | образец asmdef проекта |
| `Tools/ai-verify/README.md`, `Tools/ai-verify/Tests.csproj.template` | как ai-verify собирает тесты (net472) |

## 2. Границы
### Создать
| Файл | Содержимое |
|---|---|
| `Assets/Scripts/Net/Core/Game.Net.Core.asmdef` | см. §3 |
| `Assets/Scripts/Net/Core/NetPeerId.cs` | структура id участника |
| `Assets/Scripts/Net/Core/NetProtocol.cs` | версия и лимиты |
| `Assets/Scripts/Net/Core/NetProtocolException.cs` | исключение разбора |
| `Assets/Scripts/Net/Core/NetWriter.cs`, `NetReader.cs` | бинарная запись/чтение |
| `Assets/Scripts/Net/Core/NetMessageType.cs` | все номера из Protocol.md §3 |
| `Assets/Scripts/Net/Core/INetMessage.cs`, `NetMessageCodec.cs` | кадр и реестр |
| `Assets/Scripts/Net/Core/NetCompression.cs` | gzip |
| `Assets/Scripts/Net/Core/NetChunker.cs`, `NetChunkAssembler.cs` | куски > 256 КБ |
| `Assets/Editor/Tests/Net/NetWriterReaderTests.cs`, `NetMessageCodecTests.cs`, `NetChunkerTests.cs` | тесты |
### Изменить
| Файл | Что |
|---|---|
| `Tools/ai-verify/Tests.csproj.template`, `Check.csproj.template` | **только если** сборка не видит `System.IO.Compression` — добавить `<Reference Include="System.IO.Compression" />` |
### Запрещено трогать
Весь код игры (`Assets/Scripts/*` кроме `Net/Core`), сцены, пакеты.

## 3. Контракты (C#)
```json
// Assets/Scripts/Net/Core/Game.Net.Core.asmdef
{ "name": "Game.Net.Core", "rootNamespace": "Game.Net", "references": [],
  "noEngineReferences": true, "autoReferenced": true }
```
```csharp
namespace Game.Net
{
    public readonly struct NetPeerId : System.IEquatable<NetPeerId>
    {
        public readonly ulong Value;
        public NetPeerId(ulong value) { Value = value; }
        public static readonly NetPeerId None = default;
        public bool IsValid => Value != 0;
        public bool Equals(NetPeerId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is NetPeerId o && Equals(o);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString("X16");
        public static bool operator ==(NetPeerId a, NetPeerId b) => a.Value == b.Value;
        public static bool operator !=(NetPeerId a, NetPeerId b) => a.Value != b.Value;
    }

    public static class NetProtocol
    {
        public const ushort Version = 1;
        public const int MaxNickname = 32, MaxChat = 200, MaxLobbyName = 40;
        public const int MaxStringBytes = 4096, MaxBytes = 32 * 1024 * 1024;
        public const int CompressThreshold = 4 * 1024, ChunkSize = 256 * 1024;
        public const long ChunkTimeoutMs = 30_000;
        public static string ClampNickname(string s) => s == null ? null : (s.Length > MaxNickname ? s.Substring(0, MaxNickname) : s);
    }

    public sealed class NetProtocolException : System.Exception { public NetProtocolException(string m) : base(m) { } }

    public sealed class NetWriter
    {
        public void WriteByte(byte v); public void WriteBool(bool v);
        public void WriteUShort(ushort v); public void WriteInt(int v); public void WriteUInt(uint v);
        public void WriteLong(long v); public void WriteULong(ulong v); public void WriteFloat(float v);
        public void WriteString(string v);           // null → ushort 0xFFFF; иначе ushort длина UTF-8 + байты
        public void WriteBytes(byte[] v);            // null → int -1; иначе int длина + байты
        public void WritePeer(NetPeerId v);          // WriteULong(v.Value)
        public void WriteStringArray(string[] v);    // null → int -1; иначе int n + n строк
        public byte[] ToArray();
    }

    public sealed class NetReader
    {
        public NetReader(byte[] data, int offset = 0, int count = -1);
        public int Remaining { get; }
        public byte ReadByte(); public bool ReadBool();
        public ushort ReadUShort(); public int ReadInt(); public uint ReadUInt();
        public long ReadLong(); public ulong ReadULong(); public float ReadFloat();
        public string ReadString(); public byte[] ReadBytes(); public NetPeerId ReadPeer(); public string[] ReadStringArray();
        // Любое чтение за границей или сверх лимитов NetProtocol → NetProtocolException.
    }

    public enum NetMessageType : ushort
    {
        Hello = 1, Welcome = 2, Reject = 3, Disconnect = 4, Chunk = 5, Ping = 6, Pong = 7, RosterUpdate = 8, Kick = 9,
        LobbyStateMsg = 20, LobbyIntentMsg = 21, /*22 — локальный интент хоста, по сети не идёт*/ MatchStart = 23, MatchStartAck = 24,
        PlacementTurn = 40, PlacementChosen = 41, PlacementDone = 42,
        CanonUpdate = 50, LeaseGranted = 51, TurnSubmitted = 52, TurnRejected = 53, LeaseRevoked = 54,
        TurnTimer = 55, CanonRequest = 56, TurnStarted = 57, TurnAccepted = 58,
        DecisionRequest = 70, DecisionResponse = 71, DecisionCancelled = 72, DecisionClosed = 73,
        FeedBatch = 80,
        EncounterOpen = 100, EncounterInput = 101, EncounterStep = 102, EncounterResync = 103, EncounterClose = 104,
        EncounterResyncRequest = 105, EncounterFallback = 106, EncounterResynced = 107,
        ChatSend = 130, ChatBroadcast = 131, ChatHistory = 132,
        MatchPaused = 140, MatchResumed = 141, PlayerReplacedByAi = 142, MatchAborted = 143,
        PlayerEliminated = 150, MatchFinished = 151,
    }

    public interface INetMessage { NetMessageType Type { get; } void Write(NetWriter w); }

    public sealed class NetMessageCodec
    {
        public void Register<T>(NetMessageType type, System.Func<NetReader, T> read) where T : INetMessage;
        public bool IsRegistered(NetMessageType type);
        public byte[] Encode(INetMessage message);                       // кадр Protocol.md §1, gzip при payload > CompressThreshold
        public bool TryDecode(byte[] frame, out INetMessage message, out string error); // без исключений наружу
    }

    public static class NetCompression
    {
        public static byte[] Compress(byte[] data);
        public static byte[] Decompress(byte[] data, int maxBytes);      // > maxBytes → NetProtocolException
    }

    public static class NetChunker
    {
        public static bool NeedsChunking(byte[] frame) => frame.Length > NetProtocol.ChunkSize;
        public static System.Collections.Generic.IEnumerable<byte[]> Split(byte[] frame, uint transferId); // кадры типа Chunk
    }

    public sealed class NetChunkAssembler
    {
        public bool TryAdd(byte[] chunkPayload, long nowMs, out byte[] frame);  // true, когда кадр собран и sha256 совпал
        public void DropExpired(long nowMs);
    }
}
```

### Уточнения реализации (S01, 2026-11-30) — дополняют контракт, не меняют его
- `NetChunkAssembler.TryAdd(Chunk chunk, long nowMs, out byte[] frame)` — перегрузка для уже декодированного `Chunk`;
  `TryAdd(byte[] chunkPayload, …)` принимает **payload** кадра `Chunk` (сериализованное сообщение). `PendingTransfers` — число
  незавершённых передач. Таймаут `ChunkTimeoutMs` считается от **последнего** куска передачи. Буфер всех незавершённых
  передач одного сборщика ограничен `2 × (MaxBytes + 64)`.
- Аудит 2026-12-05: у сборщика один вход `TryAdd(Chunk chunk, long nowMs, out byte[] frame, out string error)` (сессия
  декодирует каждый кадр кодеком); `error` ≠ null — испорченная передача, сессия закрывает соединение `ProtocolError`.
  Перегрузки `TryAdd(byte[] …)` и без `error` удалены (их вызывали только тесты).
- Кадр `Chunk` пишется без gzip и с флагом `NetMessageCodec.FlagChunk` (bit1); `FlagGzip` = bit0; неизвестные биты флагов →
  отказ. Кадр `Chunk` чуть больше `ChunkSize` — сессия (S02) не режет его повторно.
- `NetWriter.WriteString` сверх `MaxStringBytes` → `NetProtocolException` (как и чтение). `ReadBool` принимает только 0/1.
- Статический кодировщик UTF-8 типизирован как `Encoding` (иначе `MatchStateInventoryTests` требует классифицировать поле).
- Класс `Chunk` — в `Assets/Scripts/Net/Core/Messages/SessionMessages.cs` (путь по `Messages.md`).

## 4. Шаги
1. Создать asmdef и папку. Пространство имён всех файлов — `Game.Net`.
2. `NetWriter`/`NetReader`: little-endian **сдвигами вручную** (не `BinaryPrimitives`: тесты ai-verify собираются
   как net472). Образец:
   ```csharp
   public void WriteInt(int v) { Ensure(4); buf[len++] = (byte)v; buf[len++] = (byte)(v >> 8); buf[len++] = (byte)(v >> 16); buf[len++] = (byte)(v >> 24); }
   public int ReadInt() { Need(4); int v = data[pos] | data[pos + 1] << 8 | data[pos + 2] << 16 | data[pos + 3] << 24; pos += 4; return v; }
   public void WriteFloat(float v) { var b = System.BitConverter.GetBytes(v); if (!System.BitConverter.IsLittleEndian) System.Array.Reverse(b); WriteRaw(b); }
   ```
   `Need(n)`: `if (n < 0 || pos + n > end) throw new NetProtocolException("Read past end");`.
   Строки — `new System.Text.UTF8Encoding(false, true)` (неверный UTF-8 → исключение → `NetProtocolException`).
3. Кадр `Encode`:
   ```csharp
   var body = new NetWriter(); message.Write(body); byte[] payload = body.ToArray(); byte flags = 0;
   if (payload.Length > NetProtocol.CompressThreshold) { payload = NetCompression.Compress(payload); flags |= 1; }
   var f = new NetWriter(); f.WriteUShort(NetProtocol.Version); f.WriteUShort((ushort)message.Type);
   f.WriteByte(flags); f.WriteBytes(payload); return f.ToArray();
   ```
   `TryDecode`: версия ≠ `NetProtocol.Version` → `false, "version"`; тип не зарегистрирован → `false`; флаг gzip →
   `Decompress(payload, NetProtocol.MaxBytes)`; `read(new NetReader(payload))`; лишние байты после чтения → `false`;
   любое `NetProtocolException`/`InvalidDataException` → `false` с текстом.
4. `NetChunker.Split`: кадр делится на куски по `ChunkSize`; каждый кусок — сообщение `Chunk`
   (`Messages.md` §3.1, класс `Chunk` объявить здесь же в `Messages/SessionMessages.cs` — остальные сообщения сессии в S02);
   `Sha256` всего кадра — только в куске `Index == 0`. **Один экземпляр `NetChunkAssembler` собирает передачи одного
   соединения** (сессия держит по сборщику на соединение — S02; `TransferId` уникален только в пределах отправителя).
   `NetChunkAssembler.TryAdd`: ключ `TransferId`; собирает по `Index`;
   когда все `Count` получены — склеивает, сверяет `TotalLength` и sha256 (`System.Security.Cryptography.SHA256`);
   `DropExpired` удаляет передачи старше `ChunkTimeoutMs`.
5. Не делать никаких сообщений, кроме `Chunk` (остальные — S02 и далее).

## 5. Тесты (`Assets/Editor/Tests/Net/`, namespace `Game.EditorTests`, без `UnityEngine`)
| Тест | Дано → Действие → Ожидание |
|---|---|
| `NetWriterReaderTests.RoundTripsAllPrimitives` | все типы с граничными значениями → запись → чтение → равны |
| `…NullAndUnicodeStrings` | null, "", кириллица, эмодзи → равны |
| `…ReadPastEndThrows` | 3 байта → `ReadInt` → `NetProtocolException` |
| `…StringOverLimitThrows` | строка 5000 байт → `ReadString` → `NetProtocolException` |
| `NetMessageCodecTests.RoundTrip` | тестовое сообщение (класс в тесте) → Encode/TryDecode → поля равны |
| `…WrongVersionRejected`, `…UnknownTypeRejected`, `…TruncatedRejected`, `…TrailingBytesRejected` | → `false` |
| `…LargePayloadIsCompressed` | 100 КБ повторяющихся байт → флаг bit0 и кадр меньше исходного |
| `NetChunkerTests.SplitAndAssembleAnyOrder` | 1 МБ случайных → Split → перемешать → TryAdd → исходник |
| `…CorruptedChunkRejected` | изменить байт → sha256 не совпал → `false` |
| `…ExpiredTransferDropped` | половина кусков, `DropExpired(now + 31 000)` → передача удалена |

Образец:
```csharp
#if UNITY_INCLUDE_TESTS
using Game.Net; using NUnit.Framework;
namespace Game.EditorTests
{
    public sealed class NetWriterReaderTests
    {
        [Test] public void RoundTripsAllPrimitives()
        {
            var w = new NetWriter();
            w.WriteInt(int.MinValue); w.WriteLong(long.MaxValue); w.WriteFloat(-1.5f); w.WriteString("Тест 🙂"); w.WritePeer(new NetPeerId(42));
            var r = new NetReader(w.ToArray());
            Assert.That(r.ReadInt(), Is.EqualTo(int.MinValue));
            Assert.That(r.ReadLong(), Is.EqualTo(long.MaxValue));
            Assert.That(r.ReadFloat(), Is.EqualTo(-1.5f));
            Assert.That(r.ReadString(), Is.EqualTo("Тест 🙂"));
            Assert.That(r.ReadPeer(), Is.EqualTo(new NetPeerId(42)));
            Assert.That(r.Remaining, Is.Zero);
        }
    }
}
#endif
```

## 6. Ожидаемый результат
Сборка `Game.Net.Core` компилируется в Unity и в ai-verify; тесты зелёные.

## 7. Критерии приёмки
- [x] `grep -rn "using UnityEngine" Assets/Scripts/Net/Core` — пусто.
- [x] Все тесты §5 зелёные (ai-verify `test_regress.sh`), регрессий нет.
- [x] `NetMessageType` содержит все значения из Protocol.md §3 (сверить построчно).

## 8. Ручная проверка
Unity открывает проект без ошибок, `Game.Net.Core` видна в Project.

## 9. Стоп-условия
ai-verify не может собрать `System.IO.Compression` даже после правки шаблона → стоп.

## 10. Не делать
Сторонние сериализаторы (MessagePack, protobuf); `UnityEngine` в модуле; асинхронность (`Task`).

## 11. Чек-лист прогресса
- [x] 1 - [x] 2 - [x] 3 - [x] 4 - [x] тесты - [x] критерии - [x] PROGRESS.md
