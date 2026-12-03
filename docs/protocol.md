# DanToPhong hybrid TCP/TLS + UDP protocol

This specification describes the implemented TCP request/response protocol in
`UI/DanToPhong.Protocol/MessageFramer.cs`, `Packets.cs`, `Commands.cs`,
`UI/DanToPhong.Server/Program.cs`, `UI/DanToPhong.Server/TcpGameRoomRegistry.cs`,
`UI/UI/NetworkClientService.cs`, and `Assets/script/ServerClient.cs`.
Runtime/load-test claims are only made when backed by evidence in
`docs/evidence/`.

## 1. Transport and session

- Reliable transport: TCP stream, default server port `9000`; clients can
  override host and ports through runtime configuration.
- Realtime movement state: UDP datagrams, default port `9000`. `ROOM_CREATE`
  and `ROOM_JOIN` allocate a random uint32 session ID for the authenticated TCP
  session. The client binds a UDP endpoint with `HELLO`; validated `STATE`
  packets are relayed as `PEER_STATE`. If HELLO receives no acknowledgement
  within three seconds, the client sends the same state over TCP using
  `GAME_STATE`.
- TLS wraps the TCP stream before application framing and is enabled by
  default. The server fails closed if a valid certificate is unavailable;
  Launcher and Unity require the exact SHA-256 certificate thumbprint from
  `launcher.json` (Unity Editor can read `Assets/StreamingAssets/launcher.json`),
  while SslStream hostname and certificate-time validation stay
  enabled. Only an otherwise-valid self-signed chain with `UntrustedRoot` is
  accepted when the pin matches. Plaintext is an explicit isolated-test option.
- `DANTOPHONG_SECONDARY_PORT` optionally enables a second listener with the
  same protocol and TLS certificate; it is disabled by default.
- Application requests are processed sequentially per connection and receive
  one response. Gameplay opens a second authenticated TCP connection with
  `GAME_STREAM`; the server then sends separate ordered event frames and
  timestamped snapshots at a nominal 20 Hz.
- Server sessions use asynchronous I/O, a configured concurrent-session limit,
  a 16-session-per-IP cap (IPv4 and IPv4-mapped IPv6 share capacity), a
  10-second session read timeout, and socket cleanup on EOF or error. Launcher
  commands have a whole-request 10-second deadline covering lock wait,
  connect/TLS, token reauthentication, write, and response read. Unity uses an
  8-second command timeout. Launcher heartbeat runs every two seconds while
  signed in.
- The packaged Launcher reads `launcher.json` beside its executable; file
  values take precedence over environment fallbacks. Required fields are
  `host`, `port`, `udpPort`, `useTls`, `certificateThumbprintSha256`, and
  `gameDirectory`. Relative game folders resolve beside the Launcher and must
  contain `DanToPhong.exe`; no guessed folder search is performed. When Unity
  runs directly in the Editor, endpoint/TLS values fall back to
  `Assets/StreamingAssets/launcher.json`; explicit command-line values win.
- Unity sends movement state at a target 20 datagrams per second after GO and
  while not eliminated. Missing datagrams are not retransmitted. Ordered
  events, room commands, chat, auth, OTP, and full snapshots stay on TCP/TLS.

## 2. Frame format

| Offset | Size | Description |
|---|---:|---|
| 0 | 4 bytes | Signed 32-bit body length, big-endian |
| 4 | N bytes | UTF-8 JSON object; no delimiter |

`1 <= N <= 65,536` bytes. TCP reads may split or combine frames, so receivers
read the full header and then the full body. Empty, negative, oversized,
truncated, or invalid JSON frames are rejected; malformed input closes the
session rather than returning a success-shaped response.

## 3. Packet envelope and limits

The request envelope is `RequestPacket`; `command` selects the operation and
the other fields are optional and command-specific. The response envelope is
`ResponsePacket`, including `success`, `code`, `command`, and `message`, with
optional DTOs and game-state fields. The authoritative field definitions are
the C# DTOs in `Packets.cs`.

There is currently no explicit protocol-version field or version negotiation.
All deployed clients must therefore use a compatible protocol build.

Important fields include:

- Account/session: `username`, `password`, `verificationCode`, `token`,
  `requestId`.
- Room: `roomId`, `mapName`, `maxPlayers`, `playerCount`, `isRacing`.
- Compatibility input: `vehicleIndex`, `throttle`, `steer`, `brake`,
  `clientTick`, `clientTimestampMs`. The normal Unity movement path uses the
  state fields below.
- State: `udpSessionId`, `udpSequence`, `positionX/Y/Z`, `rotationY`, `speed`,
  and `isEliminated`; `GAME_STATE` carries these over TCP fallback. The UDP
  port and session ID are returned inside the authenticated TCP/TLS session
  and are never persisted.
- Snapshot: `gamePlayers[]`; each player has `userId`, `username`,
  `vehicleIndex`, `sequence`, position/rotation/velocity, and
  `serverTimestampMs`.
- Events/chat: `gameEventType`, checkpoint fields, `chatMessage`,
  `afterMessageId`; response DTOs include ordered chat IDs and timestamps.

Per-field validation is command-specific. The generic frame limit does not
replace input validation. Compatibility game input requires finite
throttle/steer values and timestamps and rejects controls outside `[-1, 1]`.
Client state requires finite values, bounded coordinates/yaw/speed, and
bounded displacement; wrap-safe uint16 sequencing rejects stale state.
Checkpoint order and chat length/control characters are validated
server-side. Shared account validation limits email addresses to 100 characters
and passwords to 8–128 characters; registration, reset, profile update and
login enforce the corresponding server limits, and the launcher applies the
same length limits to its controls.

Coin balances are server-owned. `CAPNHATXU` is rejected for every client
request; match rewards are awarded only by the server's validated finish or
last-standing flow. `MUAHANG` ignores the supplied client price and uses the
server's `Scooter` index-to-price table. Adding or repricing catalog items
requires an explicit matching server-side table update; unsupported categories
or indices are rejected.

## 4. Commands

### Account and application data

`DANGKY`, `DANGNHAP`, `YEUCAUMADANGKY`, `YEUCAUMADATLAI`, `DOIMATKHAU`,
`XACTHUCTOKEN`, `DANGXUAT`, `LAYTHONGTIN`, `LAYKHO`, `CAPNHATXU`,
`MUAHANG`, `TRANGBI`, `CHONMAP`, avatar/review/leaderboard commands,
`VAOPHONG`, room metadata/invite commands, and `PING` are defined in
`Commands.cs`.

### TCP room and game prototype

| Command | Direction | Implemented behavior |
|---|---|---|
| `ROOM_CREATE` | Client → server | Creates an in-memory room; response includes code and membership summary. |
| `ROOM_JOIN` | Client → server | Joins a waiting room if it exists and has capacity. |
| `ROOM_LEAVE` | Client → server | Removes the user's in-memory membership. |
| `ROOM_STATE` | Client → server | Returns current room summary and player state. |
| `ROOM_START` | Host → server | Starts a room when the host has at least one other player. |
| `GAME_INPUT` | Client → server | Compatibility/test command for bounded controls. |
| `GAME_STATE` | Client → server over TCP/TLS | TCP fallback carrying the same uint16-sequenced position/yaw/speed/elimination state as UDP. |
| UDP HELLO/HELLO_ACK | Client ↔ server over UDP 9000 | Binds the endpoint to the session ID. HELLO is retried every 200 ms for up to three seconds. |
| UDP STATE | Client → server over UDP 9000 | 28-byte little-endian state datagram; same-IP/session validation, wrap-safe sequence checks, finite/range/displacement checks, and 30-packet/s per-session cap. |
| UDP PEER_STATE | Server → room peers over UDP 9000 | 33-byte little-endian state relay with sender slot and server timestamp. It is emitted only for validated, rate-limited STATE packets. |
| `GAME_STREAM` | Client → server | Authenticates a dedicated connection and subscribes it to ordered room events and snapshots. |
| `GAME_SNAPSHOT` | Server → subscribed clients | Pushed at a nominal 20 Hz over each client's dedicated TCP stream; includes initialized players and server sequence/timestamp. |
| `GAME_EVENT` | Client → server; server → subscribed clients | A client may request its own elimination; the server marks that player eliminated and immediately awards the sole remaining active racer by last standing. The server validates finish-gate crossings and accepts a finish only at least 1.5 seconds after GO. Checkpoint and finish requests from clients are rejected. |
| `GAME_RESULT` | Server → subscribed clients | Ordered result push after a winner's idempotent SQL reward succeeds, or immediately for the defensive no-survivor case. Carries `winnerSlot` (`-1` for no winner), `byLastStanding`, `rewards`, `coins`, and `resultMessage`. Duplicate/late finish events cannot change a finalized result. |
| `CHAT_SEND`, `CHAT_POLL` | Client ↔ server | Stores bounded in-memory room chat and returns messages after an ID; delivery is polling, not push. |

Server state is serialized under an in-process lock and room membership is
in-memory. There is no cross-process persistence or durable resume token for a
match. An in-race disconnect immediately eliminates the racer and emits
`PLAYER_LEFT`; its in-memory slot is retained for up to 120 seconds for
reconnection/lobby cleanup, but a reconnected eliminated racer cannot resume
the current race. Expiry or a server restart loses the room state.

## 5. Gameplay synchronization currently implemented

After `ROOM_CREATE` or `ROOM_JOIN`, the authenticated TCP response contains a
random non-zero uint32 `udpSessionId` and UDP port. The client sends a 7-byte
HELLO every 200 ms for up to three seconds. A valid HELLO from the same IP as
the TCP session binds its UDP endpoint and receives a 7-byte HELLO_ACK. A
subsequent port change from the same IP is accepted; a source-IP mismatch is
dropped silently. IDs/endpoints are removed on room leave, TCP disconnect, or
server shutdown.

All multibyte UDP fields are little-endian. Datagrams are at most 64 bytes.
The common header is:

| Offset | Size | Description |
|---|---:|---|
| 0 | 1 byte | Packet type: 1 HELLO, 2 HELLO_ACK, 3 STATE, 4 PEER_STATE |
| 1 | 4 bytes | uint32 UDP session ID |
| 5 | 2 bytes | uint16 sequence |

HELLO and HELLO_ACK are exactly 7 bytes. STATE is exactly 28 bytes: the header
followed by x, y, z, yaw, and speed as five IEEE-754 float32 values, then a
one-byte eliminated flag. Unity sends STATE at 20 Hz after GO and stops after
the eliminated state has been sent.

PEER_STATE is exactly 33 bytes: the header, one-byte sender slot, the same
21-byte STATE payload, and a uint32 server timestamp in milliseconds modulo
2^32. Its 33-byte size is larger than a 28-byte STATE; this bounded relay is
permitted only after source IP/session, payload, sequence, and rate validation.
HELLO_ACK is no larger than HELLO. Each sender is capped at 30 valid datagrams
per second. Invalid, stale, oversized, malformed, or wrong-IP packets are
dropped silently.

The uint16 sequence is newer when its modulo delta is 1–32767. The server uses
validated client position as the multiplayer state source, applies coordinate,
yaw, speed, and movement bounds, and checks server-side checkpoint/finish gates
from accepted samples. The same payload travels over TCP as `GAME_STATE` when
HELLO does not receive an ACK within three seconds; Unity displays `UDP: OK`
or `TCP FALLBACK`.

The server also pushes timestamped `GAME_SNAPSHOT` frames and important events
over the separate authenticated TCP/TLS `GAME_STREAM`. Snapshots remain useful
for recovery/events and are deduplicated against UDP peer states by their
per-player sequence. `RemoteCarController` buffers up to eight samples,
interpolates approximately 100 ms behind server time, extrapolates for at most
300 ms, and hides a remote car after three seconds without an accepted update.
The protocol smoke harness verifies packet layout, validation, loopback relay,
sequence wrap, and simulated impairment; it is not a Unity GUI or Internet
test.

Important limits:

- Snapshot delivery is server-pushed over a dedicated per-client TCP stream;
  server room and match state are still process-local.
- The server uses a bounded mailbox per game-stream client: important events
  wait for queue capacity, while the one-slot snapshot queue drops stale state.
  The client also drops the oldest buffered snapshot when its eight-sample
  queue is full. A slow stream can delay its own event producer, but does not
  hold the room lock or share a queue with other clients. TCP backpressure can
  still delay delivery; latency/load bounds have not been measured.
- The client supplies position samples, so this is not server-authoritative
  vehicle physics. The server validates bounds and determines checkpoint/finish
  gates from accepted samples, but a modified client can still attempt
  plausible cheating. Spawn positions come from the server track catalog.
- A client can request its own `ELIMINATE` (forfeit); winner rewards still
  resolve to the last active racer immediately. Finish rewards require a
  server-recorded finish-gate crossing after the 1.5-second GO protection.
- A multiplayer `GAME_RESULT` is finalized once per match. The server awards
  +50 coins through the SQL `GameMatchRewards` match/user key before publishing
  a winner result; the event includes the winner slot, whether the win was by
  last standing, reward amount, and post-award coin balance. If the server
  observes zero eligible racers before finalization, it emits
  `NOBODY FINISHED IN TIME!` with `winnerSlot = -1`. Solo +10 remains on the
  separate `SOLO_FINISH` flow.
- Finish/checkpoint state and the bounded recent event history are held in
  memory. The stream retries while the primary authenticated session remains
  alive; losing all sessions or restarting the server does not restore room
  membership.
- Result, last-standing, duplicate-finish, disconnect, lobby-reset, and
  reward-gate behavior have protocol smoke coverage. SQL award execution and
  Unity result UI have not been exercised in a live multiplayer match. There
  is no durable scoreboard or server restart recovery. Solo remains local
  Unity gameplay with its separate server-issued +10 completion flow.
- UDP loss/jitter behavior and Internet reachability have only been exercised
  by local smoke simulation, not by a live Unity match.

These are known development gaps. A successful build or a protocol smoke test
does not establish that multiplayer gameplay is complete or stable.

Some older integration logs refer to an earlier HMAC-protected UDP packet
format. They do not describe the current 28-byte STATE packet and must not be
used as evidence for cryptographic integrity of the current transport.

## 6. Error codes and connection closure

Application responses use codes such as `OK`, `ERR_INVALID_INPUT`,
`ERR_USER_EXISTS`, `ERR_AUTH_FAILED`, `ERR_UNAUTHORIZED`,
`ERR_INSUFFICIENT_COINS`, `ERR_SERVER_ERROR`, and
`ERR_ALREADY_REVIEWED`. Framing/JSON errors close the connection without a
normal application response. EOF/FIN and socket errors leave the session loop
and dispose the stream/socket. During a race the server marks the player
disconnected and retains room membership for the 120-second reconnect grace;
otherwise membership is removed.

## 7. Sequence diagrams

### Login and token handoff

```mermaid
sequenceDiagram
    participant L as WinForms Launcher
    participant S as TCP Server :9000
    participant D as SQL Server
    participant G as Unity client
    L->>S: DANGNHAP over TCP/TLS
    S->>D: Verify credentials and store token hash
    S-->>L: ResponsePacket + short-lived session token
    L->>G: Start child process; pass token in child environment
    G->>S: XACTHUCTOKEN
    S->>D: Validate token hash and expiry
    S-->>G: Authenticated response
```

### Create/join, start and exchange gameplay state

```mermaid
sequenceDiagram
    participant A as Unity client A
    participant S as DanToPhong Server
    participant B as Unity client B
    A->>S: ROOM_CREATE
    S-->>A: Room code / room summary / UDP session ID
    B->>S: ROOM_JOIN(room code)
    S-->>B: Room summary / UDP session ID
    A->>S: ROOM_START_GAME
    S-->>A: Started response
    A->>S: UDP HELLO every 200 ms
    S-->>A: UDP HELLO_ACK
    B->>S: UDP HELLO every 200 ms
    S-->>B: UDP HELLO_ACK
    loop Target 20 state datagrams/s per client
        A->>S: UDP STATE(sequence, pose, speed, eliminated)
        S->>S: Validate and update accepted room state
        S-->>B: UDP PEER_STATE(slot, pose, serverTime)
        B->>S: UDP STATE(sequence, pose, speed, eliminated)
        S->>S: Validate and update accepted room state
        S-->>A: UDP PEER_STATE(slot, pose, serverTime)
        S-->>A: GAME_EVENT / GAME_SNAPSHOT over subscribed stream
        S-->>B: GAME_EVENT / GAME_SNAPSHOT over subscribed stream
        A->>A: Buffer/interpolate received player samples
        B->>B: Buffer/interpolate received player samples
    end
```

State datagrams and peer relays use UDP 9000; event/snapshot streams remain
ordered TCP/TLS on port 9000. The loopback smoke test exercises the binary
relay and simulated loss/delay; it does not imply track-aware Unity physics or
a live GUI/Internet test pass.

### Disconnect and cleanup

```mermaid
sequenceDiagram
    participant C as Client
    participant S as TCP Server
    C->>S: FIN / EOF or socket failure
    S->>S: Exit session receive loop and dispose socket
    S->>S: Remove the session UDP ID and endpoint immediately
    alt Race is active
        S->>S: Mark disconnected; retain membership for 120 seconds
        opt Reconnect within grace period
            C->>S: GAME_RECONNECT
            S-->>C: Current in-memory match snapshot
        end
        S->>S: Remove player after grace expires
    else No active race
        S->>S: Remove user from room membership
    end
```

## 8. Transport analysis and future direction

TCP/TLS is retained for authentication, OTP, account updates, room management,
chat, fallback state, snapshots and important ordered events. UDP carries
frequent state where old updates are less useful than newer sequenced state.
UDP is not encrypted; a random session ID and same-source-IP check bind packets
to the authenticated TCP session, but do not provide confidentiality.
Validated PEER_STATE relays are 33 bytes while incoming STATE is 28 bytes; the
relay is constrained to valid same-room sessions and a per-sender 30/s limit.
The deployment security group currently does not permit public UDP 9000, so a
live Internet UDP test requires an explicitly approved narrow ingress rule.

## 9. Verification and capture guidance

The protocol smoke test can be run locally:

```powershell
dotnet run --project UI\DanToPhong.Protocol.Smoke\DanToPhong.Protocol.Smoke.csproj -c Release
```

It exercises framing, account/mailbox validation, UDP packet encoding, local
UDP HELLO/session/IP checks, peer relay, sequence wrap, malformed/oversized
datagrams, a simulated 10% drop/100 ms delay path, a three-second UDP blackhole,
and TCP fallback state validation. It is not a live AWS/Unity match, TLS/DB,
Internet reachability, or real OS packet-shaping test. Keep credentials and
personal endpoints out of captures.

The optional scripts in `tools/` are restricted to loopback and use dummy/local
test configuration only. They are not remote load tools. For an owner-approved
Internet test, use separate GUI clients and a basic TCP reachability check;
do not direct malformed/slow-client traffic at a public endpoint.

For Wireshark on a locally controlled test server, use `tcp.port == 9000`.
Capture SYN/SYN-ACK/ACK and FIN for TCP lifecycle. With TLS enabled, record the
handshake and negotiated protocol/cipher and confirm application data is not
readable as JSON. Plaintext comparison is only for dummy data on an isolated
test environment. Do not commit raw captures unless sensitive payload and
addresses have been removed and the resulting file has been reviewed.

## 10. Persistent SQL schema

The Server initializes these SQL Server tables from
`UI/DanToPhong.Server/DatabaseInitializer.cs`. Room, lobby, UDP endpoint, and
live match state remain in memory; they are not persisted in SQL.

| Table | Key and important columns | Purpose / security notes |
|---|---|---|
| `dbo.NguoiDung` | `UserId` PK; unique `Username`; `PasswordHash`, `PasswordSalt`; profile fields; `Coins`, `SelectedMap` | Account and inventory balance. Passwords are stored as derived hashes, not plaintext. |
| `dbo.VatPham` | PK (`UserId`, `Category`, `ItemIndex`); `IsEquipped`; FK to `NguoiDung` | Owned items and equipped selection. Purchase prices are not client- or table-supplied; the server's item catalog is authoritative. |
| `dbo.DanhGia` | `UserId` PK/FK; `Stars`, `Comment`, `CreatedAt` | One account review; stars are constrained to 1–5. |
| `dbo.GameMatchRewards` | PK (`MatchId`, `UserId`); `CoinsAwarded`, `AwardedAt`; FK to `NguoiDung` | Idempotency record for server-awarded match coins. |
| `dbo.AuthTokens` | `TokenHash` PK; `UserId`, `Username`, `ExpiresAt`, `RevokedAt`; FK to `NguoiDung` | Hashed bearer-token lookup and revocation/expiry. Raw tokens are not stored. |
| `dbo.VerificationCodes` | `KeyHash` PK; `CodeHash`, `CodeSalt`, `ExpiresAt`, `Attempts`, `CooldownUntil` | Hashed username/email key and salted OTP verifier; OTP is single-use and expires after 60 seconds. |
| `dbo.RequestIdempotency` | PK (`UserId`, `Command`, `RequestId`); `Fingerprint`, `ResponseJson`, `CreatedAt`; FK to `NguoiDung` | Deduplicates retried state-changing account requests and detects request-ID reuse with different input. |
| `dbo.LoginRateLimits` | `KeyHash` PK; `WindowStartedAt`, `Attempts`, `LockedUntil`, `UpdatedAt` | Persistent login throttling keyed by username and remote IP; raw key is not stored. |

`GameMatchRewards` and `RequestIdempotency` protect different operations:
match rewards are keyed by match and winner, while request replay entries are
scoped to an authenticated user, command, and request ID. The server requires
`DANTOPHONG_DB_CONNECTION` from its environment; do not put a connection
string or database credential in this document or a client config.
