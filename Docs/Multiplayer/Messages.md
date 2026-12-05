# Сетевые сообщения — определения C#

Источник истины для **кода** сообщений. Смысл, порядок и правила — `Protocol.md`. Номера типов — из
`Protocol.md §3` (`NetMessageType`). Все классы — `public sealed class … : INetMessage` в `Game.Net`
(сборка `Game.Net.Core`), файл по разделу: `Assets/Scripts/Net/Core/Messages/<Раздел>Messages.cs`.

## 1. Правила сериализации (одни для всех)
- Поля пишутся в `Write` **в порядке объявления** и читаются в `Read` в том же порядке.
- Типы: `bool`, `byte`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `string`, `byte[]`, `NetPeerId`, enum
  (пишется как `byte`, если ≤ 255 значений, иначе `ushort`), массив `T[]` (длина `int`, затем элементы),
  вложенная структура (её поля по тем же правилам). `null`-строка допустима; `null`-массив пишется как длина `-1`.
- Ограничения длины проверяет `NetReader` (S01); дополнительно в `Read` — лимиты из `NetProtocol` (ник, чат, лобби).
- Каждое сообщение регистрируется в `NetMessages.RegisterAll(NetMessageCodec codec)` строкой
  `codec.Register(NetMessageType.X, X.Read);`.

### Образец (написать так все остальные)
```csharp
namespace Game.Net
{
    public sealed class Hello : INetMessage
    {
        public NetMessageType Type => NetMessageType.Hello;
        public string BuildHash;
        public string DisplayName;
        public string PasswordHash;     // null = no password
        public string ReconnectToken;   // null = first join
        public ResumeInfo Resume;       // never null; empty on first join

        public void Write(NetWriter w)
        {
            w.WriteString(BuildHash);
            w.WriteString(DisplayName);
            w.WriteString(PasswordHash);
            w.WriteString(ReconnectToken);
            Resume.Write(w);
        }

        public static Hello Read(NetReader r) => new Hello
        {
            BuildHash = r.ReadString(),
            DisplayName = NetProtocol.ClampNickname(r.ReadString()),
            PasswordHash = r.ReadString(),
            ReconnectToken = r.ReadString(),
            Resume = ResumeInfo.Read(r),
        };
    }

    public struct ResumeInfo
    {
        public long LastAppliedCanonSeq;     // 0 = none
        public string ActiveLeaseId;         // null = none
        public string PendingSubmissionId;   // null = none
        public string[] ActiveEncounterIds;  // empty = none

        public void Write(NetWriter w)
        {
            w.WriteLong(LastAppliedCanonSeq); w.WriteString(ActiveLeaseId); w.WriteString(PendingSubmissionId);
            w.WriteStringArray(ActiveEncounterIds ?? System.Array.Empty<string>());
        }
        public static ResumeInfo Read(NetReader r) => new ResumeInfo
        {
            LastAppliedCanonSeq = r.ReadLong(), ActiveLeaseId = r.ReadString(),
            PendingSubmissionId = r.ReadString(), ActiveEncounterIds = r.ReadStringArray(),
        };
    }
}
```
`NetWriter.WriteStringArray` / `NetReader.ReadStringArray` добавляются в S01 вместе с остальными примитивами.

## 2. Перечисления
```csharp
public enum RejectReason : byte { VersionMismatch, WrongPassword, LobbyFull, Kicked, MatchInProgress, Banned, TokenPeerMismatch }
public enum DisconnectReason : byte { Normal, HostLeft, ProtocolError, Kicked, Timeout }
public enum MemberState : byte { Connected, Lost }
public enum LobbyIntentKind : byte { SetFaction, SetColor, SetDeck, SetReady, AddAi, RemoveSlot, SetAiFaction, SetAiDeck, OpenSlot, CloseSlot, ChangeSettings, Kick }
public enum SnapshotPhaseByte : byte { Settled = 0, AwaitingConfirmation = 1 }   // = Game.Turns.SnapshotPhase
public enum LeaseRejectReason : byte { WrongLease, WrongSender, WrongBase, WrongPhase, WrongPerspective, StateMismatch, DecodeFailed, ApplyFailed }
public enum LeaseRevokeReason : byte { Timeout, Disconnected, HostDecision }
public enum DecisionKind : byte { AntiAirFire, InitiativePurchase, Acknowledge }
public enum DecisionOutcome : byte { Answered, TimedOut, Cancelled, OwnerReplacedByAi }
public enum FeedEventKind : byte { TurnActivity, ArmyPath, ArmyAppeared, ArmyGone, BattleAt, Strike, BuildingChanged, Notice }
public enum ArmyGoneReason : byte { Destroyed, LeftView, Merged }
public enum StrikeKind : byte { Air, Missile, Bomb }
public enum EncounterKind : byte { Challenge, GroundBattle }
public enum ChatKind : byte { Player, System }
public enum ChatChannel : byte { Lobby, Match }
public enum PauseReason : byte { PlayerLost }
public enum AbortReason : byte { HostLeft, Error }
```

## 3. Сообщения по разделам (поля в порядке сериализации)

### 3.1 Сессия — `SessionMessages.cs`
```csharp
Hello            { string BuildHash; string DisplayName; string PasswordHash; string ReconnectToken; ResumeInfo Resume; }
Welcome          { NetPeerId YourPeer; string SessionId; string ReconnectToken; RosterEntry[] Roster; }
Reject           { RejectReason Reason; string Text; }
Disconnect       { DisconnectReason Reason; string Text; }
Chunk            { uint TransferId; ushort Index; ushort Count; int TotalLength; byte[] Sha256 /*только Index==0, иначе null*/; byte[] Data; }
Ping             { long SentAtMs; }
Pong             { long SentAtMs; }
RosterUpdate     { RosterEntry[] Members; }
Kick             { string Reason; }
struct RosterEntry { NetPeerId Peer; string Name; int SlotIndex; int PingMs; MemberState State; }
```

### 3.2 Лобби — `LobbyMessages.cs`
```csharp
LobbyStateMsg    { LobbyStateDto State; }
LobbyIntentMsg   { LobbyIntentKind Kind; int SlotIndex; int IntValue; string StringValue; byte[] Payload /*SetDeck: loadout bytes*/; LobbySettingsDto Settings /*ChangeSettings*/; }
MatchStart       { string MatchId; RosterPlayerDto[] Roster; int MapSize; int Biome; int WeatherProfile; long WeatherSeed; int MapSeed; int TurnTimerSeconds; long FirstCanonSeq; bool IsContinuation; }
MatchStartAck    { string MatchId; byte[] LayoutHash; }
struct LobbySettingsDto { int MapSize; int Biome; int TimerSeconds; byte Visibility; bool HasPassword; int MaxSlots; string Name; }
struct LobbySlotDto     { int Index; byte Kind /*0 Open,1 Closed,2 Human,3 Ai*/; NetPeerId Peer; string Name; int Faction; int ColorIndex; string DeckName; bool DeckValid; string AiDeckName; bool Ready; }
struct LobbyStateDto    { LobbySettingsDto Settings; LobbySlotDto[] Slots; string MpSaveMatchId; }
struct RosterPlayerDto  { string PlayerId; NetPeerId Peer /*0 = AI*/; string Nickname; int ColorIndex; int Faction; string AiDeckName; string SelectedDeckId; byte[] LoadoutBytes /*null у AI без колоды коллекции*/; }
```

### 3.3 Расстановка — `SetupMessages.cs`
```csharp
PlacementTurn    { string PlayerId; HexDto[] ValidHexes; }
PlacementChosen  { string PlayerId; HexDto Hex; }
PlacementDone    { string PlayerId; HexDto Hex; }
struct HexDto    { int Q; int R; }
```

### 3.4 Канон и аренда — `CanonMessages.cs`
```csharp
CanonUpdate      { SnapshotEnvelopeDto Envelope; }
LeaseGranted     { string LeaseId; long BaseCanonSeq; long DeadlineUtcMs; SnapshotEnvelopeDto Envelope; }
TurnSubmitted    { string LeaseId; string SubmissionId; long BaseCanonSeq; bool Final; SnapshotEnvelopeDto Envelope; }
TurnRejected     { string LeaseId; string SubmissionId; LeaseRejectReason Reason; string Text; }
TurnAccepted     { string LeaseId; string SubmissionId; long AcceptedCanonSeq; }   // 0 — финальная сдача (каноном не стала, S11b)
LeaseRevoked     { string LeaseId; LeaseRevokeReason Reason; }
TurnTimer        { string PlayerId; long DeadlineUtcMs; bool Paused; }
CanonRequest     { long LastKnownSeq; }
TurnStarted      { string PlayerId; int Round; string LeaseId; }
struct SnapshotEnvelopeDto { string MatchId; long CanonSeq; SnapshotPhaseByte Phase; string PerspectivePlayerId; string LeaseHolderPlayerId; string SchemaHash; byte[] Sha256; byte[] SaveBytes; }
```
`TurnSubmitted.Final = true` — финальная сдача (режим проверки `FinalTurnSubmission`, S11b).

### 3.5 Решения — `DecisionMessages.cs`
```csharp
DecisionRequest  { string DecisionId; DecisionContextDto Context; DecisionKind Kind; string OwnerPlayerId; long DeadlineUtcMs; byte[] Payload; }
DecisionResponse { string DecisionId; byte[] ChoicePayload; }
DecisionCancelled{ string DecisionId; }
DecisionClosed   { string DecisionId; DecisionOutcome Outcome; byte[] ChoicePayload /*только Answered*/; }
struct DecisionContextDto { int Round; byte Phase /*Game.Turns.StrategicTurnPhase*/; string LeaseId /*null вне аренды*/; }
```

### 3.6 Лента — `FeedMessages.cs`
```csharp
FeedBatch        { string ViewerPlayerId; long CanonSeq; FeedEventDto[] Events; }
struct FeedEventDto
{
    FeedEventKind Kind; long AtMs;
    string PlayerId;          // TurnActivity, BuildingChanged, ArmyPath/Appeared (owner)
    int ArmyId;               // ArmyPath, ArmyAppeared, ArmyGone
    byte[] Appearance;        // ArmyPath/ArmyAppeared: frozen appearance (S14a) или null, если зритель знает армию
    HexDto[] Hexes;           // ArmyPath: видимые шаги; Strike: [from?, to?] — см. HasFrom/HasTo
    bool HasFrom; bool HasTo; // Strike
    byte Subkind;             // ArmyGoneReason / StrikeKind / AiActivity
    string Text;              // Notice, TurnActivity phrase; BuildingChanged: вид постройки (authoredKey)
    string OtherPlayerId;     // BattleAt: defender; winner — в Text не кладём: WinnerPlayerId ниже
    string WinnerPlayerId;    // BattleAt: null = бой начат, "" = итог без победителя
}
```

### 3.7 Испытание и бой — `EncounterMessages.cs`
```csharp
EncounterOpen          { string EncounterId; EncounterKind Kind; int Seed; byte[] Setup; string[] ParticipantPlayerIds; }
EncounterInput         { string EncounterId; int InputSeq; byte[] Input; }   // InputSeq: шаг журнала, за которым идёт ввод (S15b)
EncounterStep          { string EncounterId; int StepSeq; byte[] Input; ulong Digest; }
EncounterResync        { string EncounterId; int UpToStepSeq; JournalEntryDto[] Journal; }
EncounterClose         { string EncounterId; byte[] Result; }
EncounterResyncRequest { string EncounterId; int MismatchStepSeq; ulong LocalDigest; }
EncounterFallback      { string EncounterId; string Reason; }
EncounterResynced      { string EncounterId; int RestoredStepSeq; ulong Digest; }
struct JournalEntryDto { int StepSeq; byte[] Input; ulong Digest; }
```

### 3.8 Чат — `ChatMessages.cs`
```csharp
ChatSend         { long ClientMsgId; string Text; }
ChatBroadcast    { long MsgId; NetPeerId Sender /*0 = система*/; string SenderName; string Text; ChatKind Kind; ChatChannel Channel; long TimeUtcMs; }
ChatHistory      { ChatBroadcast[] Messages; }   // элементы пишутся их собственным Write без заголовка кадра
```

### 3.9 Пауза — `PauseMessages.cs`
```csharp
MatchPaused        { PauseReason Reason; string PlayerId; long ResumeDeadlineUtcMs; }
MatchResumed       { }
PlayerReplacedByAi { string PlayerId; }
MatchAborted       { AbortReason Reason; string Text; }
```

### 3.10 Итог — `ResultMessages.cs`
```csharp
PlayerEliminated { string PlayerId; int Round; }
MatchFinished    { string MatchId; string WinnerPlayerId /*null = ничья*/; int Round; FinalSnapshotDto Snapshot; }
struct FinalSnapshotDto { string PerspectivePlayerId; string SchemaHash; byte[] Sha256; byte[] SaveBytes; }
```

`MatchFinished` — сообщение хоста с итогом и неизменяемым финальным снимком в одном кадре. Поле `Sha256` —
32 байта хеша несжатого `SaveBytes`. Лимиты, сжатие и чанки те же, что для канона. У финального снимка нет
`CanonSeq`, аренды и права действовать.

## 4. Тест на весь каталог
`Assets/Editor/Tests/Net/NetMessageCatalogTests.cs`: для **каждого** зарегистрированного типа — экземпляр с
непустыми значениями всех полей → `Encode` → `TryDecode` → все поля равны (сравнение через отражение по полям).
Плюс: каждый номер `NetMessageType` зарегистрирован ровно один раз (кроме зарезервированных — список в тесте).
