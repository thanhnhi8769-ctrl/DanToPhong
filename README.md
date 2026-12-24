<h1 align="center">🛵 DÂN TỔ PHÓNG</h1>

<p align="center">
  <a href="https://unity.com/"><img src="https://img.shields.io/badge/Unity-scooter%20racing-000000?style=for-the-badge&logo=unity&logoColor=white" alt="Unity"></a>
  <a href="https://learn.microsoft.com/dotnet/desktop/winforms/"><img src="https://img.shields.io/badge/C%23-WinForms%20Launcher-239120?style=for-the-badge&logo=dotnet&logoColor=white" alt="C#"></a>
  <a href="https://www.rfc-editor.org/rfc/rfc9293"><img src="https://img.shields.io/badge/TCP%2FTLS-9000-0078D4?style=for-the-badge" alt="TCP"></a>
  <a href="https://www.microsoft.com/sql-server"><img src="https://img.shields.io/badge/SQL-Server-CC2927?style=for-the-badge" alt="SQL Server"></a>
  <a href="https://aws.amazon.com/"><img src="https://img.shields.io/badge/AWS-deployment%20notes-FF9900?style=for-the-badge" alt="AWS"></a>
</p>

Unity scooter-racing game with a WinForms C# Launcher, a C# TCP service on port 9000, and SQL Server. The client-to-server TCP transport and application protocol are written by this team. MailKit is used only by the Server for outbound email to SMTP and by the SMTP smoke-test sample; it is not used for client-to-server networking.

## 📑 Contents

1. 🏗️ [Architecture and current limits](#architecture-and-current-limits)
2. ⚙️ [Local prerequisites and configuration](#local-prerequisites-and-configuration)
3. 🧪 [Local test](#local-test)
4. 👥 [Two GUI clients on one machine](#run-two-gui-clients-on-one-machine)
5. 🔨 [Build and run](#build-and-run)
6. ☁️ [AWS deployment notes](#aws-deployment-notes)
7. 📧 [SMTP and OTP](#smtp-and-otp)
8. 🔐 [Security and verification](#security-and-verification)

---

<p align="center">
<a id="architecture-and-current-limits"></a>
</p>

## 🏗️ Architecture and current limits

```mermaid
flowchart LR
    L["🖥️ WinForms Launcher"] -- "TCP/TLS 9000" --> S["⚙️ .NET Server"]
    S --> DB[("🗄️ SQL Server / RDS")]
    S --> M["📧 SMTP for OTP"]
    L -- "launches" --> U["🎮 Unity"]

    classDef client fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef server fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef data fill:#fee2e2,stroke:#dc2626,color:#7f1d1d
    classDef mail fill:#fef9c3,stroke:#ca8a04,color:#713f12
    class L,U client
    class S server
    class DB data
    class M mail
```

- 🏍️ **Unity Solo:** local physics
- 🌐 **Unity multiplayer:** TCP/TLS 9000 for authentication, reliable events and game snapshots + UDP 9000 for real-time vehicle state synchronization.

The TCP framing is a 4-byte big-endian length followed by UTF-8 JSON.
The Launcher/server protocol supports account authentication,
OTP verification and application data.

The multiplayer gameplay path supports room membership,
UDP vehicle state updates targeting 20 Hz with session ID,
source IP and sequence number validation, server-side checkpoint
and finish-gate checks, and an authenticated TCP/TLS stream
for ordered events and game snapshots.

> [!WARNING]
> UDP is not encrypted and has no independent
> cryptographic integrity protection; state snapshots remain reliable and
> sequenced on TCP. The server has in-memory
> spectate/reconnect paths (120-second
> disconnect grace) and server-side winner rewards, but these paths have not
> been verified in a live match. The model is not full Unity vehicle/track
> physics. A client may request its own elimination, but that request no longer
> declares another player the winner or grants a winner reward; the server awards
> a winner only after its finish-gate check. Elimination itself is still not
> physics-authoritative, so gameplay is not release-ready. Room state is
> process-local and is lost on server restart. See
> [docs/protocol.md](docs/protocol.md) and
> [docs/requirements-checklist.md](docs/requirements-checklist.md).

The network stack is developed by our team. TCP communication uses a 4-byte big-endian length prefix followed by UTF-8 JSON on port 9000, with TLS and certificate pinning.

UDP datagrams on port 9000 are used for real-time vehicle state synchronization. The server validates the UDP Session ID against an authenticated TCP session, checks the source IP address, enforces packet rate limits, and verifies sequence numbers to discard outdated or duplicate packets.

UDP is not used for account authentication, OTP verification, room management, text chat, or reliable game events.

The current UDP implementation does not provide encryption or independent cryptographic message authentication.

See[docs/protocol.md](docs/protocol.md) or packet formatsand implementation limitations.

🗺️ Diagrams: [architecture](docs/diagrams/architecture.png),
[application flow](docs/diagrams/application-flow.png),
[GUI wireframe](docs/diagrams/gui-wireframe.png), and
[user stories](docs/diagrams/user-stories.png).

---

<a id="local-prerequisites-and-configuration"></a>

## ⚙️ Local prerequisites and configuration

- 🪟 Windows 10/11 and the .NET SDK/Desktop Runtime required by the projects.
- 🎮 Unity Editor version from `ProjectSettings/ProjectVersion.txt` to build the
  game.
- 🗄️ A SQL Server database for server runtime. Never expose database port 1433
  publicly.
- 📧 SMTP account/runtime configuration only if testing email OTP.

The server reads its database, SMTP, TLS and listener settings from environment
variables. Supply secret values through a local secret manager or environment;
never write real credentials to tracked files or command history. Example
variable names and placeholders are in `deploy/aws/server.env.example`.

The listener port defaults to `9000`; optional `DANTOPHONG_SECONDARY_PORT` is
disabled by default and uses the same TLS certificate. TLS is required by
default. For Internet connections, the chosen design is a self-signed server
certificate pinned by its SHA-256 leaf-certificate thumbprint in each client's
`launcher.json` (`certificateThumbprintSha256`). The certificate SAN must match
the configured `host`; clients retain hostname and validity checks and accept
an untrusted root only when the configured pin matches. Rotate the certificate
and pin together. The endpoint template is
[`deploy/client/launcher.json.example`](deploy/client/launcher.json.example).
TLS listens on all interfaces by default; `DANTOPHONG_LISTEN_ADDRESS` can bind
to a specific IP. Plaintext mode is always loopback-only and must be explicitly
enabled for isolated testing.

<a id="local-test"></a>

### 🧪 Local test

<p align="center">
<img width="1440" height="810" alt="03" src="https://github.com/user-attachments/assets/3900d96c-6cbf-4541-9052-d91022333a10" />
</p>

Use the test runner for the normal local setup. It requires the already-running
Docker containers `dtp-sql` and `dtp-smtp`; it checks them and their local
ports, but does not start, stop, or modify containers. Set
`DANTOPHONG_TEST_SA_PASSWORD` in the user or current PowerShell environment.
The runner constructs `DANTOPHONG_DB_CONNECTION` for the dedicated
`DanToPhongDB_Test` database without printing it, creates a temporary
self-signed certificate outside the repository, and starts the server with TLS
bound to `127.0.0.1:19000`. It also configures SMTP4dev at `127.0.0.1:2525`.
The test Server binds to port `19000`, not `9000`.

```powershell
.\scripts\run-local.ps1
```

📜 Script: [`scripts/run-local.ps1`](scripts/run-local.ps1).

Keep that PowerShell window open while testing and stop the server with
Ctrl+C. Registration mail and OTP messages can be viewed in SMTP4dev at
`http://localhost:5000`. Never copy the test password, generated certificate,
or connection string into the repository.

> [!CAUTION]
> TLS can be disabled **only for isolated GUI testing** with disposable accounts
> and data, never for an Internet test or Release deployment.

The normal runner
above intentionally keeps TLS enabled. For the plaintext-only GUI alternative,
first verify the same two local containers and use a dedicated PowerShell
window; the server must remain loopback-bound and use the test database:

```powershell
if ([string]::IsNullOrWhiteSpace($env:DANTOPHONG_TEST_SA_PASSWORD)) {
    throw 'Set DANTOPHONG_TEST_SA_PASSWORD before starting the test server.'
}
$db = New-Object System.Data.Common.DbConnectionStringBuilder
$db['Server'] = 'localhost,1433'
$db['Database'] = 'DanToPhongDB_Test'
$db['User Id'] = 'sa'
$db['Password'] = $env:DANTOPHONG_TEST_SA_PASSWORD
$db['Encrypt'] = 'True'
$db['TrustServerCertificate'] = 'True'
$env:DANTOPHONG_DB_CONNECTION = $db.ConnectionString
$env:DANTOPHONG_PORT = '19000'
$env:DANTOPHONG_LISTEN_ADDRESS = '127.0.0.1'
$env:DANTOPHONG_USE_TLS = 'false'
$env:DANTOPHONG_SMTP_MODE = 'smtp4dev'
$env:DANTOPHONG_SMTP_HOST = '127.0.0.1'
$env:DANTOPHONG_SMTP_PORT = '2525'
dotnet run --project .\UI\DanToPhong.Server\DanToPhong.Server.csproj
```

For this mode only, configure the untracked client `launcher.json` with
`host: "localhost"`, `port: 19000`, and `useTls: false`; do not reuse that
configuration outside the local GUI test. The test runner's TLS-pinned mode
remains preferred.

### 🖧 Start the server locally

In a PowerShell session with an externally configured database connection and
certificate:

```powershell
dotnet run --project .\UI\DanToPhong.Server\DanToPhong.Server.csproj
```

### 🚀 Start the Launcher

```powershell
dotnet run --project .\UI\UI\UI.csproj
```

<a id="run-two-gui-clients-on-one-machine"></a>

### 👥 Run two GUI clients on one machine

<p align="center">
<img width="1440" height="810" alt="04" src="https://github.com/user-attachments/assets/2a4a3cc7-9133-4105-8a14-b6949d48012c" />
</p>

This is a manual GUI test; the console evidence in
[docs/evidence/README.md](docs/evidence/README.md) does not verify Launcher or
Unity rendering and controls.

1. 🧪 Follow [Local test](#local-test) and run `.\scripts\run-local.ps1` in its
   own PowerShell window. The TLS-pinned test server uses loopback port `19000`
   and directs OTP mail only to smtp4dev on port `2525`. If you use the
   plaintext-only GUI alternative instead, follow its explicit environment
   setup and keep the server bound to `127.0.0.1`.
2. 📦 Publish the Launcher as described below and copy
   `deploy\client\launcher.json.example` to `LauncherRelease\launcher.json`.
   Set `host` to `localhost`, `port` to `19000`, and `udpPort` to `9000`.
   Set `gameDirectory` to the folder containing `DanToPhong.exe` (normally
   `Game`). With the normal TLS runner,
   set `useTls` to `true` and `certificateThumbprintSha256` to the printed pin.
   For the isolated plaintext GUI alternative only, set `useTls` to `false`
   and omit the pin. Do not copy the temporary server certificate into the
   repository.
3. 🔑 Place the Unity player at `LauncherRelease\Game\DanToPhong.exe`, then start
   the Launcher executable twice.
   Sign in with two different disposable test accounts. The Launcher hides
   while its Unity game is running and returns when that game exits.
4. 🏁 In the first client, open Rooms and choose Create Room. In the second,
   refresh/open the room list and choose the host's room to join. Observe both
   Unity windows and the server output; do not treat a successful launch as
   proof that game state is synchronized. Use the GUI checklist in
   [docs/morning-checklist.md](docs/morning-checklist.md) to record results.
5. 🛑 Close both Unity clients, then stop the server with Ctrl+C in the server
   window. Do not stop a listener you did not start.

---

<a id="build-and-run"></a>

## 🔨 Build and run

<p align="center">
<img width="1440" height="810" alt="05" src="https://github.com/user-attachments/assets/c017fe84-0016-4b0c-9e43-36ece44ce240" />
</p>

### 📤 Publish the Windows Launcher

```powershell
dotnet publish .\UI\UI\UI.csproj -c Release -r win-x64 --self-contained false -o .\LauncherRelease
Copy-Item .\deploy\client\launcher.json.example .\LauncherRelease\launcher.json
```

Set the endpoint, pin, and `gameDirectory` in the untracked
`LauncherRelease\launcher.json`. A framework-dependent build
requires the matching .NET Desktop Runtime on the client PC.

### 🎁 Package a friend-ready Windows build

The package builder self-contains the Launcher, includes the Unity Windows x64
player, and writes a pinned `launcher.json` with `gameDirectory: "Game"`. It
requires the already-built
`BuildGameRelease\DanToPhong.exe` and the real host/SHA-256 pin verified from
the running endpoint; it refuses placeholders and refuses overwriting an
existing ZIP unless `-OverwriteExisting` is explicitly supplied:

```powershell
.\scripts\package-friends.ps1 -ServerHost 'DNS_IN_CERTIFICATE_SAN' -CertificateThumbprintSha256 '64_HEX_SHA256_PIN' -OverwriteExisting
```

The generated archive includes `DanToPhong.Launcher.exe`, `Game\`, and the
verified endpoint config. Never publish the ZIP until the pin has been
confirmed with `aws-test-helper.ps1 -Action Pin`; a build without the endpoint
and pin is not a connect-ready package.

At runtime, fields present in the packaged `launcher.json` take precedence over
inherited `DANTOPHONG_SERVER_*` and `DANTOPHONG_USE_TLS` environment variables;
those variables are fallbacks only when the corresponding JSON field is absent.
Edit `launcher.json` to change a packaged endpoint. The game folder is resolved
relative to the Launcher directory unless it is an absolute path; no alternate
folders are searched.

The Launcher applies a 10-second deadline to each whole network command,
including connect/TLS, token reauthentication, and response read. When Unity
runs directly in the Editor, endpoint and TLS pin settings can be read from
`Assets/StreamingAssets/launcher.json`; explicit launch arguments take
precedence. That Editor fallback is for development only.

### 🎮 Build Unity

Build from the Unity Editor using the scenes in
`ProjectSettings/EditorBuildSettings.asset`. Build output belongs outside the
tracked source tree or in ignored build directories. Run two independent
instances only for a test environment with a configured server and separate
test accounts.

### 🔬 Protocol and SMTP smoke tests

<p align="center">
<img width="1440" height="810" alt="05a" src="https://github.com/user-attachments/assets/47915d38-3994-4542-b580-f4bc39909513" />
</p>

```powershell
dotnet run --project .\UI\DanToPhong.Protocol.Smoke\DanToPhong.Protocol.Smoke.csproj -c Release
```

The default run checks framing, the in-memory game mailbox, account boundaries,
and bounded email-queue retries using a simulated sender. It does not prove
SMTP delivery, TLS, database, Internet connectivity, multiplayer correctness,
or load capacity.

An optional sample sends a synthetic Vietnamese message with a text attachment
to the fixed loopback smtp4dev endpoint:

```powershell
dotnet run --project .\UI\DanToPhong.Protocol.Smoke\DanToPhong.Protocol.Smoke.csproj -c Release -- --smtp4dev-sample
```

This sends only to `smtp-sample@example.invalid` on `127.0.0.1:2525`, uses no
SMTP credentials, and uses MailKit's SMTP `ProtocolLogger` with its trace kept
in memory. This logger is for the server-to-SMTP sample only, not the
client-to-server protocol.
`RedactSecrets` covers authentication secrets only, not message content; the
logger must not be used with real OTP or personal data.

---

<a id="aws-deployment-notes"></a>

## ☁️ AWS deployment notes

<p align="center">
<img width="1440" height="810" alt="06" src="https://github.com/user-attachments/assets/3acae3d6-cd74-4372-a9b5-32c6e4c2b68b" />
</p>

> [!IMPORTANT]
> 💰 AWS resources may incur charges. Do not start/stop resources, change network
> rules, or allocate/move an Elastic IP without explicit owner approval.

Before
an approved test, verify current EC2, RDS, EIP and Security Group state using
read-only AWS CLI queries with the account's configured profile and region.
Preserve any Elastic IP associated with the RDS network interface. If the
owner approves a short test, start RDS and wait for `available`, then start
EC2; when finished, stop EC2 and wait for `stopped`, then stop RDS. Restrict
TCP 9000 and UDP 9000 only to verified tester `/32` sources; never use
`0.0.0.0/0` or `::/0`. Keep SQL port 1433 private.

The systemd unit template is `deploy/aws/dantophong.service`. Configure its
environment file outside Git with restricted permissions and install/enable
the service only on an approved EC2 deployment. The one-time EC2 setup script
is [deploy/aws/setup-ec2.sh](deploy/aws/setup-ec2.sh); it creates a self-signed
certificate for the requested SAN host when needed and enables/restarts the
unit. The local [scripts/aws-test-helper.ps1](scripts/aws-test-helper.ps1)
provides read-only status, explicitly confirmed RDS-then-EC2 start and
EC2-then-RDS stop flows, optional exact `/32` TCP 9000 + UDP 9000 ingress
add/remove (only when explicitly requested), and live TLS pin verification.

The [demo runbook](docs/demo-runbook.md) documents setup, test and shutdown
steps; it is not evidence that AWS was accessed or deployed. This repository's
local test evidence does not establish an Internet deployment.

---

<a id="smtp-and-otp"></a>

## 📧 SMTP and OTP

<p align="center">
<img width="1440" height="810" alt="07" src="https://github.com/user-attachments/assets/0401944f-3f88-43d5-bcab-125de5ecb535" />
</p>

The server supports implicit TLS on SMTP port 465 and STARTTLS on port 587.
Runtime variables include `DANTOPHONG_SMTP_HOST`, `DANTOPHONG_SMTP_PORT`,
`DANTOPHONG_SMTP_USER`, and `DANTOPHONG_SMTP_PASSWORD`. OTP expiration,
attempt limits and resend cooldown are enforced server-side. SMTP credentials
must remain outside this repository.

---

<a id="security-and-verification"></a>

## 🔐 Security and verification

<p align="center">
<img width="1440" height="810" alt="08" src="https://github.com/user-attachments/assets/f3db4b60-6edc-48f4-97aa-d68bbb6b2389" />
</p>

- 🚫 Never commit database credentials, SMTP App Passwords, tokens, private keys,
  certificates, runtime secret files or real user data.
- 📌 For Internet use, enable TLS and pin the self-signed server certificate's
  SHA-256 thumbprint in client `launcher.json`; make sure its SAN matches the
  configured hostname. Do not disable certificate validation.
- ✅ Test SMTP, database access, TLS fail-closed behavior, reconnects, and two
  clients across independent networks before any real-account use.
- 📸 Record only observed test results. Sanitize screenshots/logs before saving
  them under `docs/evidence/`; never fabricate evidence.
- ⚠️ The project is not yet demonstrated as release-ready multiplayer software;
  consult the requirements checklist for incomplete gameplay/server work.
