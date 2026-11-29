# DanToPhong architecture

## Implemented system boundary

```mermaid
flowchart LR
    L[WinForms Launcher] <-->|TCP 9000 / TLS| S[DanToPhong .NET Server]
    G1[Unity Client A] -->|TLS TCP 9000 commands / GAME_STATE fallback| S
    G1 -->|UDP 9000 HELLO / STATE| S
    G1 -->|TLS TCP 9000 GAME_STREAM| S
    S -->|PEER_STATE UDP / GAME_EVENT / GAME_SNAPSHOT TCP| G1
    G2[Unity Client B] -->|TLS TCP 9000 commands / GAME_STATE fallback| S
    G2 -->|UDP 9000 HELLO / STATE| S
    G2 -->|TLS TCP 9000 GAME_STREAM| S
    S -->|PEER_STATE UDP / GAME_EVENT / GAME_SNAPSHOT TCP| G2
    S <-->|SQL Server / TDS 1433| DB[(SQL Server or RDS)]
    S -->|SMTP TLS 465 or STARTTLS 587| M[SMTP provider]
    G1 -. local physics .-> Solo[Solo mode]
```

**Primary network stack: custom TCP developed by the team. No third-party
networking library is used.** TCP 9000 carries account/OTP/data operations and
the current room/gameplay prototype. TLS is enabled by default; the server
fails closed when its certificate configuration is missing or invalid.
The Unity solo mode remains local.

The room/gameplay path uses the authenticated request/response connection for
room commands and TCP fallback, UDP for frequent client state and peer relay,
and a second authenticated TCP connection for ordered `GAME_EVENT` messages
and server-pushed snapshots at a nominal 20 Hz. Unity buffers/interpolates
remote states. Client positions are authoritative for pose, while server
validation and gate checks determine checkpoint/finish events; the server
resolves elimination/disconnect outcomes, grants the match reward once through
SQL, and pushes an authoritative `GAME_RESULT`. See
[protocol.md](protocol.md) for message-level behavior and limitations.

## Components and trust boundaries

- **WinForms Launcher:** registration, login, OTP and account-facing GUI. It
  calls the TCP service and starts Unity. The session token is passed to the
  child process through its environment, not a command-line argument. Endpoint,
  certificate pin, and game folder are configured in `launcher.json`; JSON
  values override environment fallbacks. Each command has a 10-second total
  deadline, including connect/TLS, token reauthentication, and response read.
- **Unity client:** Solo simulation is local. Multiplayer room/input/state
  operations use TCP/TLS for control and fallback, and a session-bound UDP
  channel for realtime state. Client positions drive multiplayer pose; server
  bounds checks and finish/checkpoint gates still guard rewards and events.
- **.NET server:** handles protocol sessions asynchronously; authentication,
  account data, OTP and selected game state are mediated by this service.
  Client coin changes are rejected; match rewards and `Scooter` purchase prices
  are server-owned. It caps sessions at 16 per normalized peer IP in addition
  to the global session limit.
- **SQL Server/RDS:** stores account and security-sensitive persistent state.
  The current room/game simulation registry remains process-local memory.
- **SMTP provider:** used by the server to send OTP messages; credentials and
  certificate material must be supplied outside the repository.

## Flow

1. Launcher authenticates over TCP/TLS and receives a session token.
2. Launcher starts Unity with user/mode/endpoint arguments and the token in
   the child process environment.
3. Unity validates the token with the server and loads account data.
4. Solo mode enters local vehicle gameplay. Multiplayer creates or joins a
   server-side in-memory room, receives a UDP session ID, and starts with at
   least two players. Unity handshakes over UDP, sends state after GO, and
   receives peer state; if HELLO times out, it sends state over TCP instead.
   Ordered events and snapshots arrive over a separately authenticated TCP
   stream.
5. On an in-race disconnect, the server marks the player eliminated, pushes
   `PLAYER_LEFT`, resolves the remaining racers, and retains the slot only for
   bounded reconnect/lobby cleanup. `GAME_RESULT` is emitted once the winner's
   SQL reward is confirmed. Durable match resume is not implemented.

When opening the Unity project directly in the Editor, endpoint/TLS settings
may be loaded from `Assets/StreamingAssets/launcher.json`; explicit launch
arguments override that development fallback. The packaged Launcher resolves
the required `gameDirectory` relative to its own directory and does not guess
alternate Unity build paths.

## State transport and future direction

The gameplay state path uses UDP with TCP fallback. A separate TCP gameplay
stream carries ordered events and timestamped snapshots. UDP session IDs are
allocated with room membership and removed on leave/disconnect. The UDP
endpoint is bound by HELLO, checked against the TCP peer IP, and rate-limited
per sender.

For diagrams and flow details, see `docs/diagrams/architecture.drawio`,
`application-flow.drawio`, `gui-wireframe.drawio`, and `user-stories.drawio`.
