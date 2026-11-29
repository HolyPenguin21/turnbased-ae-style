# S01 — Game.Net.Core: сериализация, кадр, сжатие, куски

**Цель.** Чистая (без UnityEngine) сборка с бинарным протоколом, на которой стоят все следующие этапы.
**Зависит от:** —. **Масштаб:** новая архитектура (новый модуль), игра не меняется.
**Читать:** README §3.1, §4.1; Protocol.md §1–§2; пример asmdef `Assets/Scripts/DeckContracts/Game.DeckContracts.asmdef`.

## Шаги
1. Папки: `Assets/Scripts/Net/`, `Assets/Scripts/Net/Core/`. asmdef
   `Assets/Scripts/Net/Core/Game.Net.Core.asmdef`:
   ```json
   { "name": "Game.Net.Core", "rootNamespace": "Game.Net", "references": [],
     "noEngineReferences": true, "autoReferenced": true }
   ```
   Пространство имён всех файлов — `Game.Net`.
2. `NetPeerId.cs`: `public readonly struct NetPeerId : IEquatable<NetPeerId>` с `ulong Value`,
   `None = default`, `IsValid => Value != 0`, `ToString()` в hex.
3. `NetWriter.cs`: поверх `MemoryStream`/растущего `byte[]`. Методы: `WriteByte, WriteBool,
   WriteUShort, WriteInt, WriteUInt, WriteLong, WriteULong, WriteFloat (IEEE, little-endian),
   WriteString (UTF-8, длина ushort, null → 0xFFFF), WriteBytes (длина int), WritePeer(NetPeerId)`,
   `byte[] ToArray()`. Порядок байт — little-endian явно, **сдвигами вручную** (не `BinaryPrimitives`:
   тесты ai-verify собираются как net472, где `System.Buffers.Binary` нет). float — через
   `BitConverter.SingleToInt32Bits`-аналог: `BitConverter.ToInt32(BitConverter.GetBytes(f), 0)`
   с проверкой `BitConverter.IsLittleEndian`.
4. `NetReader.cs`: зеркальные `Read*`, каждый проверяет остаток и бросает `NetProtocolException`
   (свой класс исключения). Ограничители: строка ≤ 4096 байт, `ReadBytes` ≤ 32 МБ.
5. `NetProtocol.cs`: `public const ushort Version = 1;` + константы лимитов из Protocol.md
   (ник 32, чат 200, лобби 40, chunk 256 КБ, gzip-порог 4 КБ).
6. `NetMessageType.cs`: `enum NetMessageType : ushort` — **все** значения из Protocol.md §3
   (даже тех сообщений, что реализуются позже), с комментарием-ссылкой на раздел.
7. `INetMessage.cs`: `NetMessageType Type { get; } void Write(NetWriter w);`.
   `NetMessageCodec.cs`: реестр `Register<T>(NetMessageType type, Func<NetReader, T> read)`;
   `byte[] Encode(INetMessage m)` (кадр Protocol.md §1, gzip при длине > порога);
   `bool TryDecode(byte[] frame, out INetMessage m, out string error)` (проверка версии, известный
   тип, распаковка, разбор; ошибка → false + текст, без исключения наружу).
8. `NetCompression.cs`: `Compress/Decompress` через `System.IO.Compression.GZipStream`;
   при распаковке ограничение размера (32 МБ) против «zip-бомбы».
9. `NetChunker.cs`: `IEnumerable<byte[]> Split(byte[] frame, uint transferId)` — кадры типа
   `Chunk`; `NetChunkAssembler`: `bool TryAdd(byte[] chunkPayload, long nowMs, out byte[] frame)`,
   проверка sha256 (`System.Security.Cryptography.SHA256`), удаление незавершённых через 30 с.
10. Сообщения сессии этого этапа не реализуются (S02). Для теста достаточно тестового сообщения в тестах.

## Тесты — `Assets/Editor/Tests/Net/` (namespace `Game.Net.Tests`)
- `NetWriterReaderTests`: круговой проход всех типов; null-строка; пустой массив; кириллица/эмодзи в строке;
  чтение за границей → `NetProtocolException`; превышение лимита строки.
- `NetMessageCodecTests`: кодирование/декодирование тестового сообщения; неверная версия → false;
  неизвестный тип → false; усечённый кадр → false; большое сообщение сжимается (флаг bit0).
- `NetChunkerTests`: 1 МБ случайных байт → куски ≤ 256 КБ → сборка в любом порядке = исходник;
  подмена байта → sha256 не сходится → false; незавершённая передача удаляется по таймауту.
Убедиться, что `Tools/ai-verify` подхватывает новые тесты (он компилирует все `Assets/Editor`).
Если сборка тестов ai-verify (`Tools/ai-verify/Tests.csproj.template`, `Check.csproj.template`) не
видит `System.IO.Compression` — добавить ссылку в шаблон (это часть этапа; в отчёте указать).

## Критерии приёмки
- [ ] В `Game.Net.Core` нет `using UnityEngine`. - [ ] Все тесты зелёные. - [ ] compile/test_regress без регрессий.

## Ручная проверка
Unity открывает проект без ошибок, сборка `Game.Net.Core` видна в Project (asmdef).

## Не делать
Не подключать сторонние сериализаторы (MessagePack, protobuf) — без согласования владельца.

## Чек-лист
- [ ] шаги 1–9 - [ ] тесты - [ ] PROGRESS.md
