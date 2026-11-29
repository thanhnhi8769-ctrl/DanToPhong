# Internet demo runbook

The canonical consolidated report is
[BAO_CAO_DO_AN_NHAP_MON_MANG.md](../BAO_CAO_DO_AN_NHAP_MON_MANG.md).

This runbook prepares the deployment workflow; it is not evidence that AWS
resources were deployed. A read-only AWS snapshot is included in the canonical
report. AWS resources can incur charges. First
confirm current Free Tier eligibility, pricing, profile, region, account, and
resource state. Do not start/stop resources or change ingress without explicit
owner approval.

### Last read-only network snapshot (2026-11-28)

The latest recorded inspection found the EC2 instance `i-05bff5cbf44d8f35d`
running at public address `100.61.187.246`, and RDS `dantophong-db` available
with public accessibility enabled. TCP 9000 accepted a connection and a TLS
1.3 handshake returned the recorded leaf-certificate pin
`FF5D881183232701D33A673CF4DE0688CB59B4308BD6468BF10C255BAB80E79F`.
These observations are point-in-time only and do not verify application login,
database health from EC2, room service, or gameplay. The EC2 security group
allowed TCP 9000 from one narrow tester `/32`; no UDP 9000 ingress was present.
The RDS security group allowed TCP 1433 from a tester `/32`, which is not the
desired private EC2-to-RDS path. SSH host identity could not be verified and
SSM did not report a managed instance, so the remote service process/listener
state was not independently confirmed. Do not change AWS or use the endpoint
for test logins as part of this source-only work.

Before any approved test, re-check current states, billing, certificate,
address, and rules. Restrict TCP and UDP game ingress to the exact approved
tester `/32` entries; UDP 9000 must be added explicitly for real movement tests.
Keep RDS 1433 private to the server's Security Group/private network path and
remove any client-address RDS ingress only under a separately approved AWS
change. Stop EC2 before RDS so the application stops before its database.

## Before the demo

- Confirm the owner approved the date, duration, budget, region, account, and
  source public IPv4 address. Re-check the `/32` immediately before changing
  ingress because home, school, VPN, and mobile IPs can differ.
- Run the read-only status helper after AWS credentials are valid. Verify EC2,
  RDS, EIP, and Security Group state; record which EIP is associated with the
  RDS network interface and do not release or move it. If AWS reports an
  invalid/expired token, stop and refresh the approved profile; do not guess a
  different account or region.
- Check the expected charge and Free Tier eligibility for EC2, RDS, public IPv4,
  storage, snapshots, and data transfer. Do not rely on an earlier estimate.
- Confirm SQL Server 1433 is not publicly reachable. Prepare the database and
  credentials through the approved secret mechanism; do not put credentials in
  this repository or screenshots.
- Keep `/etc/dantophong/server.env` mode `0600`, owned by root.
  The PFX at `DANTOPHONG_CERT_PATH` must be outside Git and readable only by
  root and the `ubuntu` service account; never make the private key world-readable.
- Use a stable DNS hostname where possible. EC2 public IPv4/DNS can change after
  stop/start; a certificate issued for the old address will not match a new one.
- Deployment listens on TLS TCP `9000` and authenticated movement UDP `9000`.
  Restrict both to approved tester IPv4 `/32` sources. Keep RDS TCP `1433`
  private to the Server Security Group; never authorize `0.0.0.0/0` or `::/0`.
- Prepare sanitized test accounts, smtp4dev/SMTP configuration if permitted,
  a rollback plan, a shutdown time, and a second client on a different network.

## One-time EC2 deployment

The supplied unit/setup script assumes an Ubuntu EC2 image with the `ubuntu`
account, systemd, `/usr/bin/dotnet`, and .NET 10 runtime already installed.
It checks these prerequisites and fails rather than installing software or
changing the host package configuration. Confirm the AMI before using it.

1. Publish the framework-dependent Linux Server on the development machine:

   ```powershell
   $publish = Join-Path $env:TEMP 'dtp-server-publish'
   dotnet publish .\UI\DanToPhong.Server\DanToPhong.Server.csproj -c Release -r linux-x64 --self-contained false -o $publish
   ```

2. Set the current EC2 SSH endpoint, approved key path, and the same stable
   certificate/client DNS name that both clients will use, then copy only the
   published binaries and deployment scripts:

   ```powershell
   $ec2Host = 'REPLACE_WITH_EC2_PUBLIC_DNS'
   $certificateHost = 'YOUR_STABLE_DNS_NAME'
   $sshKey = 'C:\path\outside\repo\to\ssh-key.pem'
   ssh -i $sshKey "ubuntu@$ec2Host" 'mkdir -p /tmp/dtp-deploy'
   scp -i $sshKey -r $publish "ubuntu@${ec2Host}:/tmp/"
   scp -i $sshKey .\deploy\aws\setup-ec2.sh .\deploy\aws\dantophong.service "ubuntu@${ec2Host}:/tmp/dtp-deploy/"
   ```

   Then copy the publish contents and run setup (after the env file is prepared):

   ```powershell
   $remoteSetup = 'sudo install -d -o ubuntu -g ubuntu /opt/dantophong && sudo cp -a /tmp/dtp-server-publish/. /opt/dantophong/ && sudo bash /tmp/dtp-deploy/setup-ec2.sh --certificate-host "' + $certificateHost + '"'
   ssh -i $sshKey "ubuntu@$ec2Host" $remoteSetup
   ```

   Do not copy any local secrets, PFX, or `server.env`.
3. Configure `/etc/dantophong/server.env` on EC2 using the approved secret
   mechanism. Start from `deploy/aws/server.env.example`; replace every
   placeholder, use the private RDS endpoint/database, set TLS true and port
   9000,    UDP 9000, and do not add a secondary listener. Keep it root-only.
4. Once the final DNS name or current EC2 IP is known, run on EC2:

   ```bash
sudo bash /tmp/dtp-deploy/setup-ec2.sh --certificate-host "YOUR_STABLE_DNS_NAME_OR_IP"
   ```

   The script checks the Linux .NET 10 runtime, database configuration,
   TCP/UDP ports, certificate SAN/validity, and published DLL; creates a self-signed PFX
   outside Git if needed; prints the SHA-256 thumbprint; installs/enables the
   systemd unit; restarts the service; and verifies `systemctl`, TCP 9000 and
   UDP 9000.
   It refuses to replace an existing mismatched/expired certificate unless
   `--rotate-certificate` is explicitly supplied. The unit uses
   `Restart=always`, `WantedBy=multi-user.target`, and
   `/etc/dantophong/server.env`.

## Start and verify

After confirming the current account/region/resource state and obtaining
approval for charges, the local helper provides a bounded start sequence. Set
the current tester's SSH key path locally; do not put it in the repository.

```powershell
.\scripts\aws-test-helper.ps1 -Action Status
```

For a one-command start, the helper can add only TCP 9000 and UDP 9000 `/32`
rules to a Security Group attached to the target EC2 (never one attached to
RDS). Provide each tester's current public IPv4; the exact-confirmation prompt
includes the SG, source addresses, and ports. Without
`-TemporaryGameIngress`, it does not change rules. RDS ingress must accept
1433 only from the Server's Security Group/private path. It refuses to add
rules if it detects broad public ingress on the checked ports.

Then start and verify:

```powershell
.\scripts\aws-test-helper.ps1 -Action Start -RdsInstanceId 'REPLACE_WITH_RDS_ID' -Ec2InstanceId 'REPLACE_WITH_EC2_ID' -ClientHostName 'YOUR_STABLE_DNS_NAME' -SshKeyPath 'C:\path\outside\repo\to\ssh-key.pem' -TemporaryGameIngress -SecurityGroupId 'EC2_SECURITY_GROUP_ID' -SourceIPv4 @('TESTER_A_PUBLIC_IPV4','TESTER_B_PUBLIC_IPV4')
```

The helper asks for an exact confirmation, waits for RDS `available` before
starting EC2, waits for EC2 `running` and passing health checks, checks over
SSH that `dantophong` is active/enabled with TCP 9000 and UDP 9000 listeners,
then optionally adds the supplied exact `/32` rules and checks TCP reachability
from the current client network. It never edits RDS rules, Elastic IPs, DNS, or
database configuration. UDP reachability still requires a real game-client
test. Waits are bounded to 30 minutes by default. Use `-Region`/`-Profile` only
when those are the approved current values.

1. Ensure both clients use the same stable DNS name in `launcher.json`. If using
   an IP, it must be the current EC2 address and present as an IP SAN. If the
   address changed, regenerate the certificate explicitly and repin.
2. Copy the thumbprint printed by `setup-ec2.sh` on EC2, then verify the live
   endpoint from the local machine and emit the client JSON:

   ```powershell
   .\scripts\aws-test-helper.ps1 -Action Pin -ClientHostName 'YOUR_STABLE_DNS_NAME' -ExpectedThumbprint 'COPY_64_HEX_THUMBPRINT_FROM_EC2'
   ```

   The helper refuses hostname mismatch, expired/non-self-signed certificates,
   unexpected chain errors, or a thumbprint mismatch. It does not disable
   validation in the application. Put the resulting values only in each
   untracked client `launcher.json`.
3. From both independent networks, record the local time and run TC02. Capture
   TLS connection, login/OTP, room create/join, and snapshot behavior; save
   sanitized evidence and label outcomes only from observed results.

## Shut down

1. Never change the RDS-associated EIP. If `Start` added temporary rules, pass
   the same SG and `/32` list to `Stop` so it removes only those exact rules.
2. After owner approval, run the helper below. It requires exact confirmation,
   stops EC2 and waits for `stopped`, removes those exact game `/32` rules, then
   stops RDS and waits for `stopped`:

   ```powershell
.\scripts\aws-test-helper.ps1 -Action Stop -RdsInstanceId 'REPLACE_WITH_RDS_ID' -Ec2InstanceId 'REPLACE_WITH_EC2_ID' -TemporaryGameIngress -SecurityGroupId 'EC2_SECURITY_GROUP_ID' -SourceIPv4 @('TESTER_A_PUBLIC_IPV4','TESTER_B_PUBLIC_IPV4')
   ```

3. Run `-Action Status` and record final states, elapsed runtime, any charges
   shown, evidence paths, and follow-up actions. Escalate unexpected state
   instead of guessing.

## Troubleshooting

| Symptom | Check | Safe response |
|---|---|---|
| TCP connection times out | Verify the public address, Server listener, instance health, and temporary source `/32` rule. | Reconfirm the tester's current public IP; never widen ingress to all IPv4. Remove the rule after the test. |
| TLS/pin error | Compare configured hostname/SAN, certificate validity, and the agreed leaf SHA-256 pin. | Stop the demo and coordinate a correct certificate/config update. Do not disable validation. |
| Login works but OTP does not arrive | Check server SMTP configuration, queue/worker logs, provider status, and the approved test inbox. | Keep credentials private; do not paste OTPs into logs or screenshots. Mark the case BLOCKED if delivery is not observed. |
| Server cannot reach SQL Server | Verify RDS state, endpoint, database, network routing, and least-privilege rules. | Do not expose port 1433 publicly; correct the approved private path or stop. |
| A room or snapshot does not appear | Check both client logs, room state, TCP stream, and whether the client joined/spectated. | Record the exact observed failure; do not claim gameplay success from a successful TLS connection. |
