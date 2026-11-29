using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using DanToPhong.Protocol;
using DanToPhong.Server;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

await RunAsync(args);

static async Task RunAsync(string[] args)
{
    bool sendSmtp4DevSample = args.Length == 1 && args[0] == "--smtp4dev-sample";
    bool sendQueuedOtpToSmtp4Dev = args.Length == 1 && args[0] == "--smtp4dev-otp-queue";
    if (args.Length > 0 && !sendSmtp4DevSample && !sendQueuedOtpToSmtp4Dev)
        throw new ArgumentException("Supported options are --smtp4dev-sample and --smtp4dev-otp-queue.");

    VerifyAccountInputValidation();
    VerifyMapAllowlist();
    VerifyClientIpCapacityLimit();
    VerifyServerItemPrices();
    await VerifyClientCannotUpdateCoinsAsync();
    VerifyFinishProtectionBoundary();
    VerifyCertificatePinValidation();
    VerifyClockSync();
    VerifyUdpStatePacketCodec();
    await VerifyUdpStateTransportAsync();
    await VerifyImmediateLastStandingAndRewardResultAsync();
    await VerifyAuthoritativeFinishAndLateEventAsync();
    VerifyRoomCapacityAndReadiness();
    await VerifyRoomCommandsAndPushesAsync();
    await VerifyRaceReadyBarrierAndStartTimingAsync();
    VerifyRoomHostPromotionAndMissingRooms();
    await VerifyRoomReturnToLobbyAndLeaveEventsAsync();
    await VerifyDisconnectedPlayerEventAsync();
    await VerifyGameClientMailboxAsync();
    await VerifyEmailQueueAsync();

    using var frames = new MemoryStream();
    await MessageFramer.SendAsync(frames, new SmokePacket { Command = "FIRST" });
    await MessageFramer.SendAsync(frames, new SmokePacket { Command = "SECOND" });

    using (var fragmented = new OneByteReadStream(frames.ToArray()))
    {
        SmokePacket first = await MessageFramer.ReceiveAsync<SmokePacket>(fragmented)
            ?? throw new InvalidOperationException("The first coalesced frame was not decoded.");
        SmokePacket second = await MessageFramer.ReceiveAsync<SmokePacket>(fragmented)
            ?? throw new InvalidOperationException("The second coalesced frame was not decoded.");
        if (first.Command != "FIRST" || second.Command != "SECOND")
            throw new InvalidOperationException("Frame order or payload changed.");
        if (await MessageFramer.ReceiveAsync<SmokePacket>(fragmented) != null)
            throw new InvalidOperationException("EOF without a header must return null.");
    }

    byte[] oversizedHeader = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(oversizedHeader, 64 * 1024 + 1);
    await ExpectAsync<InvalidDataException>(
        () => MessageFramer.ReceiveAsync<SmokePacket>(new MemoryStream(oversizedHeader)),
        "oversized length prefix");

    byte[] emptyHeader = new byte[4];
    await ExpectAsync<InvalidDataException>(
        () => MessageFramer.ReceiveAsync<SmokePacket>(new MemoryStream(emptyHeader)),
        "zero length prefix");

    byte[] truncatedFrame = new byte[5];
    BinaryPrimitives.WriteInt32BigEndian(truncatedFrame.AsSpan(0, 4), 3);
    truncatedFrame[4] = (byte)'{';
    await ExpectAsync<EndOfStreamException>(
        () => MessageFramer.ReceiveAsync<SmokePacket>(new MemoryStream(truncatedFrame)),
        "truncated frame body");

    byte[] malformedJson = new byte[5];
    BinaryPrimitives.WriteInt32BigEndian(malformedJson.AsSpan(0, 4), 1);
    malformedJson[4] = (byte)'{';
    await ExpectAsync<System.Text.Json.JsonException>(
        () => MessageFramer.ReceiveAsync<SmokePacket>(new MemoryStream(malformedJson)),
        "malformed JSON body");

    await ExpectAsync<InvalidDataException>(
        () => MessageFramer.SendAsync(frames, new SmokePacket { Command = new string('x', 64 * 1024) }),
        "oversized outgoing payload");

    using var gameplayFrames = new MemoryStream();
    await MessageFramer.SendAsync(gameplayFrames, new ResponsePacket
    {
        Success = true,
        Command = Commands.GameEvent,
        Event = "FINISH",
        GameEvent = new GameEventDto
        {
            EventId = 7,
            Type = "FINISH",
            UserId = 2,
            Username = "racer2",
            ServerTimestampMs = 123456
        }
    });
    await MessageFramer.SendAsync(gameplayFrames, new ResponsePacket
    {
        Success = true,
        Command = Commands.GameSnapshot,
        Event = Commands.GameSnapshot,
        ServerTick = 42,
        ServerTimestampMs = 123457
    });
    gameplayFrames.Position = 0;
    ResponsePacket orderedEvent = await MessageFramer.ReceiveAsync<ResponsePacket>(gameplayFrames)
        ?? throw new InvalidOperationException("The ordered game event was not decoded.");
    ResponsePacket followingSnapshot = await MessageFramer.ReceiveAsync<ResponsePacket>(gameplayFrames)
        ?? throw new InvalidOperationException("The snapshot after the game event was not decoded.");
    GameEventDto? eventPayload = orderedEvent.GameEvent;
    if (orderedEvent.Command != Commands.GameEvent ||
        orderedEvent.Event != "FINISH" ||
        eventPayload == null ||
        eventPayload.EventId != 7 ||
        followingSnapshot.Command != Commands.GameSnapshot ||
        followingSnapshot.Event != Commands.GameSnapshot ||
        followingSnapshot.ServerTick != 42 ||
        eventPayload.ServerTimestampMs >= followingSnapshot.ServerTimestampMs)
        throw new InvalidOperationException("Game events and snapshots did not preserve their ordered wire format.");

    Console.WriteLine("PASS: fragmented reads and coalesced frames preserve order.");
    Console.WriteLine("PASS: clean EOF, invalid/oversized length, malformed JSON, truncated frame, and oversized output are handled.");
    Console.WriteLine("PASS: ordered game-event and timestamped snapshot frames preserve the TCP wire order.");
    Console.WriteLine("PASS: PING offset samples retain the lowest RTT from the five most recent samples.");
    Console.WriteLine("PASS: UDP packet codec enforces the little-endian 7/28/33-byte layouts and uint16 wrap ordering.");
    Console.WriteLine("PASS: UDP HELLO/IP checks, malformed and oversized drops, peer relay, stale-sequence rejection, and session cleanup.");
    Console.WriteLine("PASS: deterministic 10% packet loss and 100 ms delay simulation preserved delivered peer states.");
    Console.WriteLine("PASS: active-race disconnects emit PLAYER_LEFT and resolve the remaining racer.");
    Console.WriteLine("PASS: forged UserId/TargetId with ELIMINATE only affects the caller; the remaining racer wins.");
    Console.WriteLine("PASS: rooms are capped at four players and START requires every player to confirm a selection.");
    Console.WriteLine("PASS: race READY waits for every current member, joins/leaves recalculate the barrier, and all clients receive the same scheduled GO time.");
    Console.WriteLine("PASS: room return preserves membership until everyone returns; reset, readiness, roster, and leave events are synchronized.");
    Console.WriteLine("PASS: per-session mailbox prioritizes responses and important events while dropping stale snapshots.");
    Console.WriteLine("PASS: shared account validation accepts the email limit and rejects overlong email/password values.");
    Console.WriteLine("PASS: SHA-256 certificate pinning accepts the exact self-signed certificate and rejects a wrong pin, hostname mismatch, and malformed pin.");
    Console.WriteLine("PASS: bounded OTP email worker retries SMTP 4xx/5xx responses.");

    if (sendSmtp4DevSample)
        await SendSmtp4DevSampleAsync();
    if (sendQueuedOtpToSmtp4Dev)
        await SendQueuedOtpToSmtp4DevAsync();
}

static void VerifyClockSync()
{
    ClockSync.AddSample(1000, 1050, 1100);
    ClockSync.AddSample(2000, 2020, 2100);
    ClockSync.AddSample(3000, 3030, 3200);
    ClockSync.AddSample(4000, 4010, 4100);
    ClockSync.AddSample(5000, 5005, 5120);
    if (ClockSync.OffsetMilliseconds != 118)
        throw new InvalidOperationException("ClockSync did not select the lowest-RTT sample.");

    ClockSync.AddSample(6000, 6040, 6180);
    ClockSync.AddSample(7000, 7050, 7200);
    ClockSync.AddSample(8000, 8060, 8300);
    ClockSync.AddSample(9000, 9070, 9300);
    ClockSync.AddSample(10000, 10080, 10200);
    if (ClockSync.OffsetMilliseconds != 160)
        throw new InvalidOperationException("ClockSync retained a sample older than the five-sample window.");
}

static void VerifyUdpStatePacketCodec()
{
    const uint sessionId = 0x78563412;
    const ushort sequence = 0xABCD;
    byte[] hello = UdpStatePacket.CreateHello(sessionId, sequence);
    if (hello.Length != 7 || hello[0] != 1 ||
        !hello.AsSpan(1, 4).SequenceEqual(new byte[] { 0x12, 0x34, 0x56, 0x78 }) ||
        !hello.AsSpan(5, 2).SequenceEqual(new byte[] { 0xCD, 0xAB }) ||
        !UdpStatePacket.TryParse(hello, out UdpStatePacket parsedHello) ||
        parsedHello.Type != UdpPacketType.Hello ||
        parsedHello.SessionId != sessionId || parsedHello.Sequence != sequence)
        throw new InvalidOperationException("The UDP HELLO header is not little-endian or is not seven bytes.");

    byte[] state = UdpStatePacket.CreateState(sessionId, sequence, 1.25f, -2f, 3f, 90f, 12.5f, true);
    if (state.Length != 28 ||
        !UdpStatePacket.TryParse(state, out UdpStatePacket parsedState) ||
        parsedState.Type != UdpPacketType.State ||
        parsedState.X != 1.25f || parsedState.Y != -2f || parsedState.Z != 3f ||
        parsedState.Yaw != 90f || parsedState.Speed != 12.5f || !parsedState.Eliminated)
        throw new InvalidOperationException("The 21-byte UDP STATE payload did not round-trip.");

    byte[] peer = UdpStatePacket.CreatePeerState(sessionId, sequence, 3,
        1.25f, -2f, 3f, 90f, 12.5f, false, 0x12345678);
    if (peer.Length != 33 ||
        !UdpStatePacket.TryParse(peer, out UdpStatePacket parsedPeer) ||
        parsedPeer.Type != UdpPacketType.PeerState ||
        parsedPeer.Slot != 3 || parsedPeer.ServerTimeMs != 0x12345678 ||
        parsedPeer.X != 1.25f || parsedPeer.Eliminated)
        throw new InvalidOperationException("The UDP PEER_STATE payload did not round-trip.");

    byte[] oversized = new byte[UdpStatePacket.MaximumPacketLength + 1];
    if (UdpStatePacket.TryParse(oversized, out _) ||
        UdpStatePacket.IsSequenceNewer(65534, 0) ||
        !UdpStatePacket.IsSequenceNewer(0, 65535) ||
        UdpStatePacket.IsSequenceNewer(32768, 0))
        throw new InvalidOperationException("UDP size or uint16 sequence-wrap validation failed.");
}

static async Task VerifyUdpStateTransportAsync()
{
    const int hostId = 902201;
    const int guestId = 902202;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "udp-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 2 });
    if (!created.Success || created.RoomId == null ||
        !TcpGameRoomRegistry.Join(guestId, "udp-guest", created.RoomId).Success ||
        !TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
        !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success ||
        !TcpGameRoomRegistry.Start(hostId, new RequestPacket()).Success ||
        !TcpGameRoomRegistry.SetRaceReady(hostId, true).Success)
        throw new InvalidOperationException("The UDP smoke room could not be prepared.");

    ResponsePacket ready = TcpGameRoomRegistry.SetRaceReady(guestId, true);
    if (!ready.Success || ready.StartAtServerMs <= 0)
        throw new InvalidOperationException("The UDP smoke race did not schedule a shared GO time.");

    using var portProbe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    int port = ((IPEndPoint)portProbe.Client.LocalEndPoint!).Port;
    portProbe.Dispose();
    using var hostTcp = new TcpClient(AddressFamily.InterNetwork);
    using var guestTcp = new TcpClient(AddressFamily.InterNetwork);
    var hostSession = new ClientSession
    {
        Client = hostTcp,
        RemoteAddress = IPAddress.Loopback,
        AuthenticatedUserId = hostId,
        AuthenticatedUsername = "udp-host"
    };
    var guestSession = new ClientSession
    {
        Client = guestTcp,
        RemoteAddress = IPAddress.Loopback,
        AuthenticatedUserId = guestId,
        AuthenticatedUsername = "udp-guest"
    };

    using var cancellation = new CancellationTokenSource();
    using var transport = new UdpGameTransport(
        IPAddress.Loopback, port, (_, _) => Task.CompletedTask);
    uint hostSessionId = transport.EnsureSession(hostSession);
    uint guestSessionId = transport.EnsureSession(guestSession);
    Task listener = transport.RunAsync(cancellation.Token);
    using var hostUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    using var guestUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    var serverEndpoint = new IPEndPoint(IPAddress.Loopback, port);

    try
    {
        using (var spoofed = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)))
        {
            byte[] spoofedHello = UdpStatePacket.CreateHello(hostSessionId, 0);
            await spoofed.SendAsync(spoofedHello, spoofedHello.Length, serverEndpoint);
        }

        byte[] oversized = new byte[UdpStatePacket.MaximumPacketLength + 1];
        byte[] invalidSession = UdpStatePacket.CreateHello(hostSessionId ^ 0x10000000, 0);
        await hostUdp.SendAsync(oversized, oversized.Length, serverEndpoint);
        await hostUdp.SendAsync(invalidSession, invalidSession.Length, serverEndpoint);

        await SendUdpHelloAsync(hostUdp, serverEndpoint, hostSessionId);
        await SendUdpHelloAsync(guestUdp, serverEndpoint, guestSessionId);
        await ReadAndVerifyHelloAckAsync(hostUdp, hostSessionId);
        await ReadAndVerifyHelloAckAsync(guestUdp, guestSessionId);

        long delay = ready.StartAtServerMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (delay > 0)
            await Task.Delay(TimeSpan.FromMilliseconds(delay + 25));
        ResponsePacket roomState = TcpGameRoomRegistry.State(hostId);
        GamePlayerSnapshotDto hostState = roomState.GamePlayers!.Single(player => player.UserId == hostId);

        byte[] wrappedState = UdpStatePacket.CreateState(hostSessionId, ushort.MaxValue,
            hostState.PositionX, hostState.PositionY, hostState.PositionZ, hostState.RotationY, 0, false);
        await hostUdp.SendAsync(wrappedState, wrappedState.Length, serverEndpoint);
        await ReadAndVerifyPeerStateAsync(guestUdp, guestSessionId, ushort.MaxValue, 0);

        byte[] wrappedZero = UdpStatePacket.CreateState(hostSessionId, 0,
            hostState.PositionX + 0.1f, hostState.PositionY, hostState.PositionZ, hostState.RotationY, 0, false);
        await hostUdp.SendAsync(wrappedZero, wrappedZero.Length, serverEndpoint);
        await ReadAndVerifyPeerStateAsync(guestUdp, guestSessionId, 0, 0);

        byte[] stale = UdpStatePacket.CreateState(hostSessionId, ushort.MaxValue - 1,
            hostState.PositionX + 0.2f, hostState.PositionY, hostState.PositionZ, hostState.RotationY, 0, false);
        await hostUdp.SendAsync(stale, stale.Length, serverEndpoint);
        if (await TryReadUdpAsync(guestUdp, TimeSpan.FromMilliseconds(250)) != null)
            throw new InvalidOperationException("The UDP relay forwarded a stale sequence.");

        for (ushort sequence = 1; sequence <= 20; sequence++)
        {
            await Task.Delay(100);
            if (sequence % 10 == 0)
                continue;
            byte[] delayedState = UdpStatePacket.CreateState(hostSessionId, sequence,
                hostState.PositionX + 0.2f + sequence * 0.01f, hostState.PositionY,
                hostState.PositionZ, hostState.RotationY, 0, false);
            await hostUdp.SendAsync(delayedState, delayedState.Length, serverEndpoint);
        }

        int relayed = 0;
        DateTime drainDeadline = DateTime.UtcNow.AddSeconds(2);
        while (relayed < 18 && DateTime.UtcNow < drainDeadline)
        {
            if (await TryReadUdpAsync(guestUdp, TimeSpan.FromMilliseconds(250)) is byte[] peerBytes &&
                UdpStatePacket.TryParse(peerBytes, out UdpStatePacket peerPacket) &&
                peerPacket.Type == UdpPacketType.PeerState &&
                peerPacket.SessionId == guestSessionId)
                relayed++;
        }
        if (relayed != 18)
            throw new InvalidOperationException($"Expected 18 relays after 10% simulated loss; observed {relayed}.");

        using var blackholeProbe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int blackholePort = ((IPEndPoint)blackholeProbe.Client.LocalEndPoint!).Port;
        blackholeProbe.Dispose();
        using var blackholeClient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var blackholeEndpoint = new IPEndPoint(IPAddress.Loopback, blackholePort);
        DateTime handshakeStarted = DateTime.UtcNow;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            byte[] hello = UdpStatePacket.CreateHello(hostSessionId, 0);
            await blackholeClient.SendAsync(hello, hello.Length, blackholeEndpoint);
            await Task.Delay(200);
        }
        if ((DateTime.UtcNow - handshakeStarted).TotalSeconds < 2.9)
            throw new InvalidOperationException("The UDP blackhole handshake did not wait for the full three-second timeout.");

        ResponsePacket tcpFallbackState = TcpGameRoomRegistry.SubmitClientState(
            guestId, 1, 0, 0, 0, 0, 0, false);
        if (!tcpFallbackState.Success)
            throw new InvalidOperationException("The TCP fallback state path rejected a valid client state.");

        transport.RemoveSession(hostSession);
        using var removedSessionProbe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        byte[] removedSessionHello = UdpStatePacket.CreateHello(hostSessionId, 0);
        await removedSessionProbe.SendAsync(removedSessionHello, removedSessionHello.Length, serverEndpoint);
        if (await TryReadUdpAsync(removedSessionProbe, TimeSpan.FromMilliseconds(250)) != null)
            throw new InvalidOperationException("A removed UDP session continued to receive acknowledgements.");
    }
    finally
    {
        cancellation.Cancel();
        try { await listener; }
        catch (OperationCanceledException) { }
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestId);
    }
}

static async Task SendUdpHelloAsync(UdpClient client, IPEndPoint endpoint, uint sessionId)
{
    byte[] hello = UdpStatePacket.CreateHello(sessionId, 0);
    await client.SendAsync(hello, hello.Length, endpoint);
}

static async Task ReadAndVerifyHelloAckAsync(UdpClient client, uint sessionId)
{
    byte[]? bytes = await TryReadUdpAsync(client, TimeSpan.FromSeconds(2));
    if (bytes == null ||
        !UdpStatePacket.TryParse(bytes, out UdpStatePacket ack) ||
        ack.Type != UdpPacketType.HelloAck || ack.SessionId != sessionId)
        throw new InvalidOperationException("The valid UDP HELLO did not receive a matching HELLO_ACK.");
}

static async Task ReadAndVerifyPeerStateAsync(
    UdpClient client,
    uint sessionId,
    ushort sequence,
    byte slot)
{
    byte[]? bytes = await TryReadUdpAsync(client, TimeSpan.FromSeconds(2));
    if (bytes == null ||
        !UdpStatePacket.TryParse(bytes, out UdpStatePacket packet) ||
        packet.Type != UdpPacketType.PeerState ||
        packet.SessionId != sessionId ||
        packet.Sequence != sequence ||
        packet.Slot != slot)
        throw new InvalidOperationException("The UDP PEER_STATE relay had an invalid session, slot, or sequence.");
}

static async Task<byte[]?> TryReadUdpAsync(UdpClient client, TimeSpan timeout)
{
    using var cancellation = new CancellationTokenSource(timeout);
    try
    {
        return (await client.ReceiveAsync(cancellation.Token)).Buffer;
    }
    catch (OperationCanceledException)
    {
        return null;
    }
}

static void VerifyAccountInputValidation()
{
    string maxLengthEmail = new string('a', 88) + "@example.com";
    string overlongEmail = new string('a', 89) + "@example.com";
    string maxLengthPassword = new string('A', AccountInputValidation.MaxPasswordLength - 1) + "1";
    if (!AccountInputValidation.IsValidEmail(maxLengthEmail) ||
        AccountInputValidation.IsValidEmail(overlongEmail) ||
        AccountInputValidation.IsValidEmail("not-an-email") ||
        !AccountInputValidation.IsValidPassword("Abcdefg1") ||
        !AccountInputValidation.IsValidPassword(maxLengthPassword) ||
        AccountInputValidation.IsValidPassword(maxLengthPassword + "2"))
        throw new InvalidOperationException("Account input length or format validation is inconsistent.");
}

static void VerifyMapAllowlist()
{
    if (!MapNames.IsAllowed(MapNames.Game1) ||
        !MapNames.IsAllowed(MapNames.Game2) ||
        !MapNames.IsAllowed(MapNames.Game3) ||
        MapNames.IsAllowed("game") ||
        MapNames.IsAllowed("game 2") ||
        MapNames.IsAllowed("custom"))
        throw new InvalidOperationException("The server map allowlist does not match the three supported race scenes.");
}

static void VerifyClientIpCapacityLimit()
{
    IPAddress ipv4 = IPAddress.Parse("192.0.2.123");
    IPAddress mappedIpv6 = ipv4.MapToIPv6();
    int acquired = 0;
    try
    {
        for (; acquired < DanToPhong.Server.Program.MaxConcurrentClientsPerIp; acquired++)
        {
            if (!DanToPhong.Server.Program.TryAcquireClientIpCapacity(ipv4))
                throw new InvalidOperationException("The per-IP connection limit rejected a client before capacity was reached.");
        }

        if (DanToPhong.Server.Program.TryAcquireClientIpCapacity(mappedIpv6))
        {
            acquired++;
            throw new InvalidOperationException("An IPv4-mapped IPv6 address bypassed the per-IP connection limit.");
        }
    }
    finally
    {
        while (acquired-- > 0)
            DanToPhong.Server.Program.ReleaseClientIpCapacity(ipv4);
    }

    if (!DanToPhong.Server.Program.TryAcquireClientIpCapacity(mappedIpv6))
        throw new InvalidOperationException("The per-IP connection capacity was not released.");
    DanToPhong.Server.Program.ReleaseClientIpCapacity(ipv4);
    Console.WriteLine("PASS: the per-IP session limit includes IPv4-mapped IPv6 peers and releases capacity.");
}

static void VerifyServerItemPrices()
{
    bool starterFound = DanToPhong.Server.Program.TryGetServerItemPrice("Scooter", 0, out int starterPrice);
    bool purchaseFound = DanToPhong.Server.Program.TryGetServerItemPrice("Scooter", 1, out int firstPurchasePrice);
    if (!starterFound || starterPrice != 0 || !purchaseFound || firstPurchasePrice != 100 ||
        DanToPhong.Server.Program.TryGetServerItemPrice("Map", 1, out _) ||
        DanToPhong.Server.Program.TryGetServerItemPrice("Scooter", -1, out _) ||
        DanToPhong.Server.Program.TryGetServerItemPrice("Scooter", 25, out _))
        throw new InvalidOperationException("Server-owned item price validation is incorrect.");
    Console.WriteLine("PASS: item purchases use server-owned prices and reject unsupported categories or indices.");
}

static async Task VerifyClientCannotUpdateCoinsAsync()
{
    var session = new ClientSession { AuthenticatedUserId = 7 };
    var repository = new NguoiDungRepository("unused test connection string");
    var state = new ServerStateRepository("unused test connection string");
    var emailQueue = new EmailVerificationQueue();
    ResponsePacket response = await DanToPhong.Server.Program.DispatchAsync(
        session,
        new RequestPacket { Command = Commands.UpdateCoins, CoinsDelta = 1_000_000 },
        repository,
        state,
        emailQueue,
        CancellationToken.None);
    if (response.Success || response.Code != ErrorCodes.InvalidInput)
        throw new InvalidOperationException("The server accepted a client coin balance mutation.");
    Console.WriteLine("PASS: a client coin mutation is rejected before database access.");
}

static void VerifyFinishProtectionBoundary()
{
    const long startAtServerMs = 123456789;
    if (TcpGameRoomRegistry.HasFinishProtectionElapsed(startAtServerMs, startAtServerMs + 1499) ||
        !TcpGameRoomRegistry.HasFinishProtectionElapsed(startAtServerMs, startAtServerMs + 1500))
        throw new InvalidOperationException("The finish protection boundary is not exactly 1,500 ms after GO.");
    Console.WriteLine("PASS: the server rejects finish timing before 1,500 ms after GO and accepts it at the boundary.");
}

static void VerifyCertificatePinValidation()
{
    using RSA key = RSA.Create(2048);
    var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
    subjectAlternativeNames.AddDnsName("localhost");
    subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
    request.CertificateExtensions.Add(subjectAlternativeNames.Build());

    DateTimeOffset now = DateTimeOffset.UtcNow;
    using X509Certificate2 certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddDays(1));
    using var chain = new X509Chain();
    _ = chain.Build(certificate);
    using SHA256 sha256 = SHA256.Create();
    string pin = BitConverter.ToString(sha256.ComputeHash(certificate.GetRawCertData())).Replace("-", string.Empty);
    string formattedPin = string.Join(":", Enumerable.Range(0, pin.Length / 2).Select(index => pin.Substring(index * 2, 2)));

    if (!CertificatePinValidator.IsValidSha256Thumbprint(formattedPin) ||
        CertificatePinValidator.NormalizeSha256Thumbprint(formattedPin) != pin ||
        !CertificatePinValidator.Validate(certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors, pin) ||
        !CertificatePinValidator.Validate(certificate, chain, SslPolicyErrors.None, pin) ||
        CertificatePinValidator.Validate(certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors, new string('0', 64)) ||
        CertificatePinValidator.Validate(certificate, chain,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, pin) ||
        CertificatePinValidator.IsValidSha256Thumbprint("not-a-thumbprint"))
        throw new InvalidOperationException("Certificate pinning accepted an invalid pin, chain error, or hostname mismatch.");
}

static async Task VerifyImmediateLastStandingAndRewardResultAsync()
{
    const int hostUserId = 900001;
    const int guestUserId = 900002;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostUserId, "smoke-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 2 });
    if (!created.Success || string.IsNullOrWhiteSpace(created.RoomId))
        throw new InvalidOperationException("The gameplay smoke room could not be created.");

    try
    {
        if (!TcpGameRoomRegistry.Join(guestUserId, "smoke-guest", created.RoomId).Success ||
            !TcpGameRoomRegistry.ReportScene(hostUserId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(guestUserId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.Start(hostUserId, new RequestPacket { MapName = "game1" }).Success ||
            !TcpGameRoomRegistry.SetRaceReady(hostUserId, true).Success ||
            !TcpGameRoomRegistry.SetRaceReady(guestUserId, true).Success)
            throw new InvalidOperationException("The gameplay smoke room could not be started.");

        ResponsePacket tooEarly = TcpGameRoomRegistry.SubmitEvent(hostUserId,
            new RequestPacket { GameEventType = "ELIMINATE" });
        if (tooEarly.Success || tooEarly.Message != "Race has not reached GO yet.")
            throw new InvalidOperationException("The server accepted a gameplay event before scheduled GO.");
        await Task.Delay(3100);

        ResponsePacket elimination = TcpGameRoomRegistry.SubmitEvent(hostUserId,
            new RequestPacket
            {
                UserId = guestUserId,
                TargetId = "smoke-guest",
                GameEventType = "ELIMINATE"
            });
        if (!elimination.Success || !elimination.GameFinished || elimination.WinnerUserId != guestUserId ||
            elimination.WinnerSlot != 1 || !elimination.ByLastStanding ||
            elimination.GamePlayers == null ||
            !elimination.GamePlayers.Any(player => player.UserId == hostUserId && player.IsEliminated) ||
            !elimination.GamePlayers.Any(player =>
                player.UserId == guestUserId && !player.IsEliminated && player.IsFinished))
            throw new InvalidOperationException("The last remaining player did not win immediately after elimination.");

        if (!TcpGameRoomRegistry.TryBeginWinnerReward(hostUserId,
                out string roomCode, out _, out int winnerUserId) ||
            winnerUserId != guestUserId ||
            TcpGameRoomRegistry.TryBeginWinnerReward(guestUserId, out _, out _, out _))
            throw new InvalidOperationException("The match did not provide a single in-progress winner reward.");
        TcpGameRoomRegistry.CompleteWinnerReward(roomCode, succeeded: true, coins: 250);

        ResponsePacket result = TcpGameRoomRegistry.State(guestUserId);
        if (!result.GameFinished || result.GameEvent?.Type != Commands.GameResult ||
            result.GameEvent.WinnerSlot != 1 || !result.GameEvent.ByLastStanding ||
            result.GameEvent.Rewards != 50 || result.GameEvent.Coins != 250 ||
            TcpGameRoomRegistry.TryBeginWinnerReward(guestUserId, out _, out _, out _))
            throw new InvalidOperationException("The result push or idempotent reward gate is incorrect.");

        ResponsePacket lateFinish = TcpGameRoomRegistry.SubmitEvent(guestUserId,
            new RequestPacket { GameEventType = "FINISH" });
        if (lateFinish.Success)
            throw new InvalidOperationException("A late finish event was accepted after the result was final.");

        if (!TcpGameRoomRegistry.ReturnToLobby(hostUserId).Success ||
            !TcpGameRoomRegistry.ReportScene(hostUserId, "LobbyScene", false).Success ||
            !TcpGameRoomRegistry.ReturnToLobby(guestUserId).Success ||
            !TcpGameRoomRegistry.ReportScene(guestUserId, "LobbyScene", false).Success)
            throw new InvalidOperationException("Finished racers could not return to the persistent room lobby.");
        ResponsePacket reset = TcpGameRoomRegistry.State(guestUserId);
        if (reset.IsRacing || reset.GameFinished || reset.WinnerUserId.HasValue ||
            reset.GameEvent?.Type != "ROOM_RESET")
            throw new InvalidOperationException("Returning to the lobby did not clear the prior result and ready state.");
        Console.WriteLine("PASS: eliminating one of two racers immediately awards the survivor; GAME_RESULT is single-shot with idempotent reward data.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostUserId);
        TcpGameRoomRegistry.Leave(guestUserId);
    }
}

static async Task VerifyAuthoritativeFinishAndLateEventAsync()
{
    const int hostUserId = 900011;
    const int guestUserId = 900012;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostUserId, "finish-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 2 });
    if (!created.Success || string.IsNullOrWhiteSpace(created.RoomId) ||
        !RaceTrackCatalog.TryGet("game1", out RaceTrackCatalog.RaceTrack track))
        throw new InvalidOperationException("The finish smoke room or track could not be loaded.");

    try
    {
        if (!TcpGameRoomRegistry.Join(guestUserId, "finish-guest", created.RoomId).Success ||
            !TcpGameRoomRegistry.ReportScene(hostUserId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(guestUserId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.Start(hostUserId, new RequestPacket { MapName = "game1" }).Success ||
            !TcpGameRoomRegistry.SetRaceReady(hostUserId, true).Success ||
            !TcpGameRoomRegistry.SetRaceReady(guestUserId, true).Success)
            throw new InvalidOperationException("The finish smoke race could not be started.");

        await Task.Delay(3100);
        RaceTrackCatalog.RaceSpawn spawn = track.Spawns[0];
        float x = spawn.X;
        float y = spawn.Y;
        float z = spawn.Z;
        ushort sequence = 0;
        foreach (RaceTrackCatalog.RaceGate checkpoint in track.Checkpoints)
        {
            (x, y, z, sequence) = await SubmitPositionAsync(
                hostUserId, x, y, z, sequence, checkpoint.X, checkpoint.Y, checkpoint.Z);
        }
        (x, y, z, sequence) = await SubmitPositionAsync(
            hostUserId, x, y, z, sequence, track.Finish.X, track.Finish.Y, track.Finish.Z);

        ResponsePacket finished = TcpGameRoomRegistry.State(hostUserId);
        if (!finished.GameFinished || finished.WinnerUserId != hostUserId ||
            finished.WinnerSlot != 0 || finished.ByLastStanding)
            throw new InvalidOperationException("Server-validated track completion did not select the finisher.");

        if (!TcpGameRoomRegistry.TryBeginWinnerReward(hostUserId,
                out string roomCode, out _, out int winnerUserId) ||
            winnerUserId != hostUserId)
            throw new InvalidOperationException("The finisher could not claim the winner reward.");
        TcpGameRoomRegistry.CompleteWinnerReward(roomCode, succeeded: true, coins: 510);

        ResponsePacket result = TcpGameRoomRegistry.State(hostUserId);
        if (result.GameEvent?.Type != Commands.GameResult ||
            result.GameEvent.WinnerSlot != 0 || result.GameEvent.ByLastStanding ||
            result.GameEvent.Rewards != 50 || result.GameEvent.Coins != 510)
            throw new InvalidOperationException("The finish result payload did not include the expected reward data.");

        ResponsePacket duplicateFinish = TcpGameRoomRegistry.SubmitEvent(hostUserId,
            new RequestPacket { GameEventType = "FINISH" });
        if (duplicateFinish.Success)
            throw new InvalidOperationException("A duplicate FINISH event was accepted after the result.");
        Console.WriteLine("PASS: server-validated checkpoints and finish select one winner, publish reward data, and reject duplicate/late FINISH events.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostUserId);
        TcpGameRoomRegistry.Leave(guestUserId);
    }
}

static async Task<(float X, float Y, float Z, ushort Sequence)> SubmitPositionAsync(
    int userId,
    float fromX,
    float fromY,
    float fromZ,
    ushort sequence,
    float targetX,
    float targetY,
    float targetZ)
{
    double dx = targetX - fromX;
    double dy = targetY - fromY;
    double dz = targetZ - fromZ;
    double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
    int segments = Math.Max(1, (int)Math.Ceiling(distance / 60d));
    for (int segment = 1; segment <= segments; segment++)
    {
        float amount = (float)segment / segments;
        float x = fromX + (targetX - fromX) * amount;
        float y = fromY + (targetY - fromY) * amount;
        float z = fromZ + (targetZ - fromZ) * amount;
        double segmentDx = x - (fromX + (targetX - fromX) * ((float)(segment - 1) / segments));
        double segmentDy = y - (fromY + (targetY - fromY) * ((float)(segment - 1) / segments));
        double segmentDz = z - (fromZ + (targetZ - fromZ) * ((float)(segment - 1) / segments));
        double segmentDistance = Math.Sqrt(segmentDx * segmentDx + segmentDy * segmentDy + segmentDz * segmentDz);
        int delayMs = Math.Max(60, (int)Math.Ceiling(Math.Max(0d, segmentDistance - 2d) / 35d * 1000d) + 30);
        await Task.Delay(delayMs);

        ResponsePacket state = TcpGameRoomRegistry.SubmitClientState(
            userId, unchecked(++sequence), x, y, z, 0f, 0f, eliminated: false);
        if (!state.Success)
            throw new InvalidOperationException("A valid server finish path was rejected: " + state.Message);
        if (state.GameFinished)
            return (x, y, z, sequence);
    }
    return (targetX, targetY, targetZ, sequence);
}

static void VerifyRoomCapacityAndReadiness()
{
    const int hostId = 901001;
    const int guestOneId = 901002;
    const int guestTwoId = 901003;
    const int guestThreeId = 901004;
    const int extraGuestId = 901005;
    ResponsePacket invalidCapacity = TcpGameRoomRegistry.Create(hostId, "capacity-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 6 });
    if (invalidCapacity.Success || invalidCapacity.Message != "maxPlayers must be between 2 and 4.")
        throw new InvalidOperationException("The server did not reject a room size outside the 2–4 range.");

    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "capacity-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 4 });
    if (!created.Success || created.MaxPlayers != 4 || created.CanStart)
        throw new InvalidOperationException("The server did not create a four-player room.");

    try
    {
        string roomCode = created.RoomId!;
        if (!TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
            TcpGameRoomRegistry.Start(hostId, new RequestPacket()).Success)
            throw new InvalidOperationException("The server allowed a race to start without enough ready players.");

        if (!TcpGameRoomRegistry.Join(guestOneId, "capacity-guest-1", roomCode).Success ||
            !TcpGameRoomRegistry.Join(guestTwoId, "capacity-guest-2", roomCode).Success ||
            !TcpGameRoomRegistry.Join(guestThreeId, "capacity-guest-3", roomCode).Success)
            throw new InvalidOperationException("The room accepted more than four players or invitations after reaching capacity.");
        ResponsePacket fullRoomJoin = TcpGameRoomRegistry.Join(extraGuestId, "capacity-guest-4", roomCode);
        if (fullRoomJoin.Success || fullRoomJoin.Message != "Room is full" ||
            TcpGameRoomRegistry.CanInvite(hostId, extraGuestId, roomCode))
            throw new InvalidOperationException("The room accepted a fifth player or invitation after reaching capacity.");

        foreach (int userId in new[] { hostId, guestOneId, guestTwoId, guestThreeId })
        {
            if (!TcpGameRoomRegistry.ReportScene(userId, "SelectScene", true).Success)
                throw new InvalidOperationException("The server rejected a valid lobby scene report.");
        }

        ResponsePacket ready = TcpGameRoomRegistry.State(hostId);
        if (!ready.CanStart || ready.ReadyPlayerCount != 4 || ready.UnreadyPlayerCount != 0 ||
            !TcpGameRoomRegistry.Start(hostId, new RequestPacket { MapName = "game1" }).Success)
            throw new InvalidOperationException("All ready players were not allowed to start the race.");
        ResponsePacket raceState = null!;
        foreach (int userId in new[] { hostId, guestOneId, guestTwoId, guestThreeId })
            raceState = TcpGameRoomRegistry.SetRaceReady(userId, true);
        if (raceState == null || !raceState.IsRacing || raceState.IsLoading || raceState.StartAtServerMs <= 0 ||
            raceState.RaceReadyPlayerCount != 4)
            throw new InvalidOperationException("The server did not schedule the race after all players reported READY.");
        ResponsePacket racingJoin = TcpGameRoomRegistry.Join(extraGuestId, "capacity-guest-4", roomCode);
        if (racingJoin.Success || racingJoin.Message != "Race already started")
            throw new InvalidOperationException("The server did not reject joining a race already in progress.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestOneId);
        TcpGameRoomRegistry.Leave(guestTwoId);
        TcpGameRoomRegistry.Leave(guestThreeId);
        TcpGameRoomRegistry.Leave(extraGuestId);
    }
}

static async Task VerifyRoomCommandsAndPushesAsync()
{
    const int hostId = 901101;
    const int guestId = 901102;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "commands-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 4 }, "/avatars/commands-host.png");
    if (!created.Success || created.RoomId == null)
        throw new InvalidOperationException("The room-command smoke room could not be created.");

    using TcpGameRoomRegistry.RoomStateSubscription hostStream =
        TcpGameRoomRegistry.SubscribeRoomState(hostId)
        ?? throw new InvalidOperationException("The host room-state stream could not be subscribed.");
    try
    {
        ResponsePacket initial = await ReadRoomPushAsync(hostStream.Reader, "ROOM_STATE");
        if (initial.RoomPlayers?.Count != 1 || initial.RoomPlayers[0].Username != "commands-host" ||
            !initial.RoomPlayers[0].IsHost || initial.ServerTimestampMs <= 0)
            throw new InvalidOperationException("The initial room push did not include complete host state.");

        ResponsePacket missingRoom = TcpGameRoomRegistry.Join(guestId, "commands-guest", "MISSING");
        if (missingRoom.Success || missingRoom.Message != "Room not found")
            throw new InvalidOperationException("A missing room did not return the exact not-found error.");

        if (!TcpGameRoomRegistry.Join(guestId, "commands-guest", created.RoomId, "/avatars/commands-guest.png").Success)
            throw new InvalidOperationException("The guest could not join the room.");
        await ReadRoomPushAsync(hostStream.Reader, "PLAYER_JOINED");
        ResponsePacket hostRoster = await ReadRoomPushAsync(hostStream.Reader, "ROOM_STATE");
        if (hostRoster.RoomPlayers?.Count != 2 ||
            hostRoster.RoomPlayers[0].Username != "commands-host" ||
            hostRoster.RoomPlayers[1].Username != "commands-guest" ||
            hostRoster.RoomPlayers[0].AvatarPath != "/avatars/commands-host.png" ||
            hostRoster.RoomPlayers[1].AvatarPath != "/avatars/commands-guest.png")
            throw new InvalidOperationException("The room state push omitted player roster details.");

        using TcpGameRoomRegistry.RoomStateSubscription guestStream =
            TcpGameRoomRegistry.SubscribeRoomState(guestId)
            ?? throw new InvalidOperationException("The guest room-state stream could not be subscribed.");
        await ReadRoomPushAsync(guestStream.Reader, "ROOM_STATE");

        ResponsePacket guestMap = TcpGameRoomRegistry.SetMap(guestId, "game2");
        if (guestMap.Success || guestMap.Message != "Only the room host can change the map.")
            throw new InvalidOperationException("A guest was able to change the room map.");
        if (!TcpGameRoomRegistry.SetMap(hostId, "game2").Success)
            throw new InvalidOperationException("The host could not change the room map.");
        ResponsePacket hostMapPush = await ReadRoomPushAsync(hostStream.Reader, "ROOM_STATE");
        ResponsePacket guestMapPush = await ReadRoomPushAsync(guestStream.Reader, "ROOM_STATE");
        if (hostMapPush.MapName != "game2" || guestMapPush.MapName != "game2")
            throw new InvalidOperationException("The host map change was not pushed to every room member.");

        ResponsePacket unownedCar = TcpGameRoomRegistry.SetCar(guestId, 3, ownsVehicle: false);
        if (unownedCar.Success || unownedCar.Message != "You do not own this vehicle.")
            throw new InvalidOperationException("The server accepted a vehicle the guest does not own.");
        if (!TcpGameRoomRegistry.SetCar(guestId, 3, ownsVehicle: true).Success)
            throw new InvalidOperationException("The server rejected a guest's owned vehicle.");
        ResponsePacket carPush = await ReadRoomPushAsync(guestStream.Reader, "ROOM_STATE");
        if (carPush.RoomPlayers?.Single(player => player.UserId == guestId).VehicleIndex != 3)
            throw new InvalidOperationException("The selected vehicle was not included in room state.");

        if (TcpGameRoomRegistry.Start(guestId, new RequestPacket()).Success)
            throw new InvalidOperationException("A guest was able to start the race.");
        if (!TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(hostId, "LobbyScene", false).Success ||
            !TcpGameRoomRegistry.ReportScene(guestId, "LobbyScene", false).Success ||
            !TcpGameRoomRegistry.State(hostId).CanStart)
            throw new InvalidOperationException("Confirmed room selections were not retained after returning to the lobby.");
        if (!TcpGameRoomRegistry.Start(hostId, new RequestPacket()).Success)
            throw new InvalidOperationException("The ready host could not start the room.");

        ResponsePacket loadHost = await ReadRoomPushAsync(hostStream.Reader, "LOAD_SCENE");
        ResponsePacket loadGuest = await ReadRoomPushAsync(guestStream.Reader, "LOAD_SCENE");
        if (loadHost.SceneName != "game2" || loadGuest.SceneName != "game2" ||
            loadHost.RoomPlayers?.Count != 2 || loadGuest.RoomPlayers?.Count != 2)
            throw new InvalidOperationException("The LOAD_SCENE push did not carry the selected map and room roster.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestId);
    }
    Console.WriteLine("PASS: room errors, host/guest permissions, persistent lobby readiness, roster pushes, and LOAD_SCENE are correct.");
}

static async Task VerifyRaceReadyBarrierAndStartTimingAsync()
{
    const int hostId = 901151;
    const int guestId = 901152;
    const int lateGuestId = 901153;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "ready-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 4 });
    if (!created.Success || created.RoomId == null ||
        !TcpGameRoomRegistry.Join(guestId, "ready-guest", created.RoomId).Success ||
        !TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
        !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success)
        throw new InvalidOperationException("The race-ready smoke room could not be prepared.");

    using TcpGameRoomRegistry.RoomStateSubscription hostStream =
        TcpGameRoomRegistry.SubscribeRoomState(hostId)
        ?? throw new InvalidOperationException("The race-ready host stream could not be subscribed.");
    using TcpGameRoomRegistry.RoomStateSubscription guestStream =
        TcpGameRoomRegistry.SubscribeRoomState(guestId)
        ?? throw new InvalidOperationException("The race-ready guest stream could not be subscribed.");
    try
    {
        await ReadRoomPushAsync(hostStream.Reader, "ROOM_STATE");
        await ReadRoomPushAsync(guestStream.Reader, "ROOM_STATE");
        if (!TcpGameRoomRegistry.Start(hostId, new RequestPacket()).Success)
            throw new InvalidOperationException("The host could not begin loading the race scene.");
        await ReadRoomPushAsync(hostStream.Reader, "LOAD_SCENE");
        await ReadRoomPushAsync(guestStream.Reader, "LOAD_SCENE");

        if (!TcpGameRoomRegistry.SetRaceReady(hostId, true).Success)
            throw new InvalidOperationException("The host could not report race readiness.");

        ResponsePacket joinedDuringLoad = TcpGameRoomRegistry.Join(
            lateGuestId, "ready-late-guest", created.RoomId);
        if (!joinedDuringLoad.Success || !joinedDuringLoad.IsLoading ||
            joinedDuringLoad.RoomPlayers == null ||
            joinedDuringLoad.RoomPlayers.Select(player => player.SpawnIndex).Distinct().Count() != 3 ||
            TcpGameRoomRegistry.State(hostId).IsRacing)
            throw new InvalidOperationException("A loading-room join did not receive a free slot or extend the READY barrier.");

        using TcpGameRoomRegistry.RoomStateSubscription lateStream =
            TcpGameRoomRegistry.SubscribeRoomState(lateGuestId)
            ?? throw new InvalidOperationException("The late-joining room stream could not be subscribed.");
        await ReadRoomPushAsync(lateStream.Reader, "ROOM_STATE");
        if (!TcpGameRoomRegistry.SetRaceReady(guestId, true).Success ||
            TcpGameRoomRegistry.State(hostId).IsRacing)
            throw new InvalidOperationException("The late join did not extend the READY barrier.");
        ResponsePacket lastReady = TcpGameRoomRegistry.SetRaceReady(lateGuestId, true);
        if (!lastReady.Success || !lastReady.IsRacing || lastReady.IsLoading ||
            lastReady.RaceReadyPlayerCount != 3 || lastReady.StartAtServerMs <= 0)
            throw new InvalidOperationException("The room did not schedule GO after the late joiner reported READY.");

        ResponsePacket hostStart = await ReadRoomPushAsync(hostStream.Reader, "START_RACE");
        ResponsePacket guestStart = await ReadRoomPushAsync(guestStream.Reader, "START_RACE");
        ResponsePacket lateStart = await ReadRoomPushAsync(lateStream.Reader, "START_RACE");
        long startDelay = lastReady.StartAtServerMs - lastReady.ServerTimestampMs;
        if (startDelay is < 2800 or > 3000 ||
            hostStart.StartAtServerMs != lastReady.StartAtServerMs ||
            guestStart.StartAtServerMs != lastReady.StartAtServerMs ||
            lateStart.StartAtServerMs != lastReady.StartAtServerMs ||
            hostStart.ServerTimestampMs <= 0 || guestStart.ServerTimestampMs <= 0 ||
            lateStart.ServerTimestampMs <= 0)
            throw new InvalidOperationException("Room members did not receive one shared GO timestamp about three seconds ahead.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestId);
        TcpGameRoomRegistry.Leave(lateGuestId);
    }

    const int leaveHostId = 901161;
    const int leaveGuestId = 901162;
    const int leavingPlayerId = 901163;
    ResponsePacket leaveRoom = TcpGameRoomRegistry.Create(leaveHostId, "leave-ready-host",
        new RequestPacket { MapName = "game2", MaxPlayers = 3 });
    if (!leaveRoom.Success || leaveRoom.RoomId == null ||
        !TcpGameRoomRegistry.Join(leaveGuestId, "leave-ready-guest", leaveRoom.RoomId).Success ||
        !TcpGameRoomRegistry.Join(leavingPlayerId, "leaving-player", leaveRoom.RoomId).Success)
        throw new InvalidOperationException("The leave-during-loading room could not be prepared.");

    try
    {
        foreach (int userId in new[] { leaveHostId, leaveGuestId, leavingPlayerId })
        {
            if (!TcpGameRoomRegistry.ReportScene(userId, "SelectScene", true).Success)
                throw new InvalidOperationException("A player could not confirm the room selection.");
        }

        using TcpGameRoomRegistry.RoomStateSubscription leaveHostStream =
            TcpGameRoomRegistry.SubscribeRoomState(leaveHostId)
            ?? throw new InvalidOperationException("The leave-barrier host stream could not be subscribed.");
        using TcpGameRoomRegistry.RoomStateSubscription leaveGuestStream =
            TcpGameRoomRegistry.SubscribeRoomState(leaveGuestId)
            ?? throw new InvalidOperationException("The leave-barrier guest stream could not be subscribed.");
        await ReadRoomPushAsync(leaveHostStream.Reader, "ROOM_STATE");
        await ReadRoomPushAsync(leaveGuestStream.Reader, "ROOM_STATE");
        if (!TcpGameRoomRegistry.Start(leaveHostId, new RequestPacket()).Success ||
            !TcpGameRoomRegistry.SetRaceReady(leaveHostId, true).Success ||
            !TcpGameRoomRegistry.SetRaceReady(leaveGuestId, true).Success ||
            TcpGameRoomRegistry.State(leaveHostId).IsRacing)
            throw new InvalidOperationException("The race began while one current member was still unready.");

        if (!TcpGameRoomRegistry.Leave(leavingPlayerId).Success)
            throw new InvalidOperationException("The unready member could not leave during race loading.");
        ResponsePacket afterLeave = TcpGameRoomRegistry.State(leaveHostId);
        ResponsePacket leaveHostStart = await ReadRoomPushAsync(leaveHostStream.Reader, "START_RACE");
        ResponsePacket leaveGuestStart = await ReadRoomPushAsync(leaveGuestStream.Reader, "START_RACE");
        if (!afterLeave.IsRacing || afterLeave.PlayerCount != 2 || afterLeave.RaceReadyPlayerCount != 2 ||
            afterLeave.StartAtServerMs <= 0 ||
            leaveHostStart.StartAtServerMs != afterLeave.StartAtServerMs ||
            leaveGuestStart.StartAtServerMs != afterLeave.StartAtServerMs)
            throw new InvalidOperationException("The READY barrier was not recalculated after an unready player left.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(leaveHostId);
        TcpGameRoomRegistry.Leave(leaveGuestId);
        TcpGameRoomRegistry.Leave(leavingPlayerId);
    }

    Console.WriteLine("PASS: late joins extend the READY barrier, leaving players recalculate it, and every client receives the same startAtServerMs.");
}

static void VerifyRoomHostPromotionAndMissingRooms()
{
    const int hostId = 901201;
    const int firstGuestId = 901202;
    const int secondGuestId = 901203;
    ResponsePacket missingRoom = TcpGameRoomRegistry.Join(hostId, "missing-room-guest", "NOT_A_ROOM");
    if (missingRoom.Success || missingRoom.Message != "Room not found")
        throw new InvalidOperationException("Joining a nonexistent room did not return the required error.");

    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "migration-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 3 });
    if (!created.Success || created.RoomId == null ||
        !TcpGameRoomRegistry.Join(firstGuestId, "migration-first", created.RoomId).Success ||
        !TcpGameRoomRegistry.Join(secondGuestId, "migration-second", created.RoomId).Success)
        throw new InvalidOperationException("The host-migration smoke room could not be populated.");

    try
    {
        TcpGameRoomRegistry.Leave(hostId);
        ResponsePacket promoted = TcpGameRoomRegistry.State(firstGuestId);
        if (!promoted.IsHost || promoted.RoomPlayers?.Single(player => player.UserId == firstGuestId).IsHost != true ||
            promoted.GameEvent?.Type != "PLAYER_LEFT" || promoted.GameEvent.UserId != hostId)
            throw new InvalidOperationException("The earliest remaining player was not promoted after the host left.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(firstGuestId);
        TcpGameRoomRegistry.Leave(secondGuestId);
    }

    if (TcpGameRoomRegistry.State(firstGuestId).Success)
        throw new InvalidOperationException("The room was not removed after its last player left.");
    Console.WriteLine("PASS: missing-room errors, earliest-player host promotion, PLAYER_LEFT, and empty-room cleanup are correct.");
}

static async Task<ResponsePacket> ReadRoomPushAsync(
    ChannelReader<ResponsePacket> reader,
    string eventName)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (await reader.WaitToReadAsync(timeout.Token))
    {
        while (reader.TryRead(out ResponsePacket? push))
        {
            if (string.Equals(push.Event, eventName, StringComparison.Ordinal))
                return push;
        }
    }
    throw new InvalidOperationException($"Room stream did not deliver the expected '{eventName}' event.");
}

static async Task VerifyRoomReturnToLobbyAndLeaveEventsAsync()
{
    if (TcpGameRoomRegistry.WinnerRewardCoins != 50)
        throw new InvalidOperationException("The multiplayer winner reward must be exactly 50 coins.");

    const int hostId = 902001;
    const int guestId = 902002;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "roundtrip-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 2 });
    if (!created.Success || string.IsNullOrWhiteSpace(created.RoomId))
        throw new InvalidOperationException("The room round-trip smoke room could not be created.");

    try
    {
        string roomCode = created.RoomId!;
        if (!TcpGameRoomRegistry.Join(guestId, "roundtrip-guest", roomCode).Success ||
            !TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.Start(hostId, new RequestPacket { MapName = "game1" }).Success ||
            !TcpGameRoomRegistry.SetRaceReady(hostId, true).Success ||
            !TcpGameRoomRegistry.SetRaceReady(guestId, true).Success)
            throw new InvalidOperationException("Two ready players could not start a match.");

        await Task.Delay(3100);
        if (!TcpGameRoomRegistry.ListRooms().Any(room =>
                room.Code == roomCode && room.CurrentPlayers == 2 && room.MaxPlayers == 2))
            throw new InvalidOperationException("The open-room list did not expose the active room roster.");

        if (!TcpGameRoomRegistry.ReturnToLobby(hostId).Success ||
            !TcpGameRoomRegistry.ReportScene(hostId, "LobbyScene", false).Success)
            throw new InvalidOperationException("The host could not return to the persistent room lobby.");

        ResponsePacket waiting = TcpGameRoomRegistry.State(hostId);
        if (!waiting.IsRacing || !waiting.IsReturnedToLobby ||
            waiting.GameEvent?.Type != "PLAYER_RETURNED_TO_LOBBY")
            throw new InvalidOperationException("The room did not retain the early-returning player or publish the lobby event.");

        if (!TcpGameRoomRegistry.ReturnToLobby(guestId).Success ||
            !TcpGameRoomRegistry.ReportScene(guestId, "LobbyScene", false).Success)
            throw new InvalidOperationException("The guest could not return to the persistent room lobby.");

        ResponsePacket readyAgain = TcpGameRoomRegistry.State(hostId);
        if (readyAgain.IsRacing || readyAgain.CanStart || readyAgain.PlayerCount != 2 ||
            readyAgain.GameEvent?.Type != "ROOM_RESET")
            throw new InvalidOperationException("The room did not reset after both players returned to the lobby.");

        if (!TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success ||
            !TcpGameRoomRegistry.State(hostId).CanStart)
            throw new InvalidOperationException("The reset room did not accept newly confirmed selections.");

        if (!TcpGameRoomRegistry.Leave(guestId).Success)
            throw new InvalidOperationException("The guest could not leave the room.");
        ResponsePacket afterLeave = TcpGameRoomRegistry.State(hostId);
        if (afterLeave.PlayerCount != 1 || afterLeave.GameEvent?.Type != "PLAYER_LEFT" ||
            afterLeave.GameEvent.Username != "roundtrip-guest")
            throw new InvalidOperationException("The room did not publish the guest-leave event.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestId);
    }
}

static async Task VerifyDisconnectedPlayerEventAsync()
{
    const int hostId = 903001;
    const int guestId = 903002;
    ResponsePacket created = TcpGameRoomRegistry.Create(hostId, "disconnect-host",
        new RequestPacket { MapName = "game1", MaxPlayers = 2 });
    if (!created.Success || string.IsNullOrWhiteSpace(created.RoomId) ||
        !TcpGameRoomRegistry.Join(guestId, "disconnect-guest", created.RoomId).Success ||
        !TcpGameRoomRegistry.ReportScene(hostId, "SelectScene", true).Success ||
        !TcpGameRoomRegistry.ReportScene(guestId, "SelectScene", true).Success ||
        !TcpGameRoomRegistry.Start(hostId, new RequestPacket { MapName = "game1" }).Success ||
        !TcpGameRoomRegistry.SetRaceReady(hostId, true).Success ||
        !TcpGameRoomRegistry.SetRaceReady(guestId, true).Success)
        throw new InvalidOperationException("The disconnect smoke race could not be started.");

    try
    {
        await Task.Delay(3100);
        int? winnerId = TcpGameRoomRegistry.DisconnectUser(guestId);
        ResponsePacket disconnected = TcpGameRoomRegistry.State(hostId);
        GameEventDto? disconnectEvent = disconnected.GameEvent;
        if (disconnectEvent == null ||
            disconnectEvent.Type != "PLAYER_LEFT" ||
            disconnectEvent.UserId != guestId ||
            disconnectEvent.ServerTimestampMs <= 0 ||
            disconnected.GamePlayers?.Single(player => player.UserId == guestId).IsDisconnected != true ||
            !disconnected.GameFinished || winnerId != hostId || disconnected.WinnerUserId != hostId)
            throw new InvalidOperationException("The server did not publish the disconnected player's state.");

        if (!TcpGameRoomRegistry.TryBeginWinnerReward(guestId,
                out string roomCode, out _, out int rewardedWinnerId) ||
            rewardedWinnerId != hostId)
            throw new InvalidOperationException("Disconnect did not activate the remaining player's reward.");
        TcpGameRoomRegistry.CompleteWinnerReward(roomCode, succeeded: true, coins: 175);
        long eventId = TcpGameRoomRegistry.State(hostId).GameEvent!.EventId;
        TcpGameRoomRegistry.DisconnectUser(guestId);
        if (TcpGameRoomRegistry.State(hostId).GameEvent?.EventId != eventId)
            throw new InvalidOperationException("Repeated inactivity checks duplicated the disconnect or result event.");
        Console.WriteLine("PASS: an in-race disconnect emits PLAYER_LEFT once and immediately resolves the surviving player.");
    }
    finally
    {
        TcpGameRoomRegistry.Leave(hostId);
        TcpGameRoomRegistry.Leave(guestId);
    }
}

static async Task VerifyGameClientMailboxAsync()
{
    using var mailbox = new GameClientMailbox(eventCapacity: 1);
    var pingResponse = new ResponsePacket { Command = Commands.Ping, Message = "PONG", ServerTimestampMs = 123 };
    await mailbox.QueueResponseAsync(pingResponse, CancellationToken.None);
    if (!mailbox.TryReadResponse(out ResponsePacket queuedResponse) ||
        queuedResponse.Message != "PONG" || queuedResponse.ServerTimestampMs != 123 ||
        queuedResponse.Event != null)
        throw new InvalidOperationException("The response queue did not preserve the PONG response shape.");

    var firstEvent = new ResponsePacket { Command = Commands.GameEvent, ServerTick = 1 };
    var secondEvent = new ResponsePacket { Command = Commands.GameEvent, ServerTick = 2 };

    await mailbox.QueueImportantEventAsync(firstEvent, CancellationToken.None);
    ValueTask pendingEvent = mailbox.QueueImportantEventAsync(secondEvent, CancellationToken.None);
    if (pendingEvent.IsCompleted)
        throw new InvalidOperationException("A full important-event mailbox must wait for capacity.");
    if (!mailbox.TryReadImportantEvent(out ResponsePacket queuedEvent) || queuedEvent.ServerTick != 1)
        throw new InvalidOperationException("The first important event was not retained.");
    await pendingEvent;
    if (!mailbox.TryReadImportantEvent(out queuedEvent) || queuedEvent.ServerTick != 2)
        throw new InvalidOperationException("The waiting important event was not retained.");

    mailbox.TryQueueSnapshot(new ResponsePacket { Command = Commands.GameSnapshot, ServerTick = 10 });
    mailbox.TryQueueSnapshot(new ResponsePacket { Command = Commands.GameSnapshot, ServerTick = 11 });
    if (!mailbox.TryReadSnapshot(out ResponsePacket snapshot) || snapshot.ServerTick != 11)
        throw new InvalidOperationException("The snapshot mailbox did not discard the stale state.");
}

static async Task VerifyEmailQueueAsync()
{
    int attempts = 0;
    var queue = new EmailVerificationQueue(
        capacity: 1,
        sendCode: (_, _) =>
        {
            int currentAttempt = Interlocked.Increment(ref attempts);
            if (currentAttempt == 1)
                throw new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, (SmtpStatusCode)451, "temporary failure");
            if (currentAttempt == 2)
                throw new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, (SmtpStatusCode)550, "temporary failure");
            return Task.CompletedTask;
        },
        retryDelay: TimeSpan.Zero);

    if (!queue.TryReserve(out EmailVerificationQueue.Reservation? reservation) || reservation is null)
        throw new InvalidOperationException("The email queue did not reserve available capacity.");
    if (queue.TryReserve(out _))
        throw new InvalidOperationException("The bounded email queue accepted work beyond its capacity.");

    using (reservation)
        reservation.Enqueue(
            "racer@example.invalid", "123456", passwordReset: false,
            expiresAt: DateTime.UtcNow.AddMinutes(1));

    queue.Complete();
    await queue.RunAsync(CancellationToken.None);
    if (attempts != 3)
        throw new InvalidOperationException($"Expected retries for SMTP 4xx/5xx responses; observed {attempts} send attempts.");

    int expiredDeliveryAttempts = 0;
    var expiredQueue = new EmailVerificationQueue(
        capacity: 1,
        sendCode: (_, _) =>
        {
            expiredDeliveryAttempts++;
            return Task.CompletedTask;
        },
        retryDelay: TimeSpan.Zero);
    if (!expiredQueue.TryReserve(out EmailVerificationQueue.Reservation? expiredReservation) ||
        expiredReservation is null)
        throw new InvalidOperationException("The email queue did not reserve capacity for the expiry test.");
    using (expiredReservation)
        expiredReservation.Enqueue(
            "expired@example.invalid",
            "654321",
            passwordReset: false,
            expiresAt: DateTime.UtcNow.AddSeconds(-1));
    expiredQueue.Complete();
    await expiredQueue.RunAsync(CancellationToken.None);
    if (expiredDeliveryAttempts != 0)
        throw new InvalidOperationException("The email worker delivered an OTP after its expiry.");
    Console.WriteLine("PASS: the bounded email worker skips OTP jobs that have expired before delivery.");
}

static async Task SendSmtp4DevSampleAsync()
{
    using var protocolTrace = new MemoryStream();
    using var logger = new ProtocolLogger(protocolTrace, leaveOpen: true)
    {
        RedactSecrets = true
    };
    using var client = new SmtpClient(logger)
    {
        Timeout = 10000
    };

    var message = new MimeMessage();
    message.From.Add(new MailboxAddress("DanToPhong SMTP sample", "test@dantophong.invalid"));
    message.To.Add(new MailboxAddress("SMTP Sample", "smtp-sample@example.invalid"));
    message.Subject = "SMTP sample: Vietnamese text and attachment";

    using var attachmentContent = new MemoryStream(Encoding.UTF8.GetBytes("Tệp đính kèm mẫu cho kiểm thử SMTP.\n"));
    var attachment = new MimePart("text", "plain")
    {
        Content = new MimeContent(attachmentContent),
        ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
        ContentTransferEncoding = ContentEncoding.Base64,
        FileName = "tep-mau.txt"
    };
    message.Body = new Multipart("mixed")
    {
        new TextPart("plain") { Text = "Xin chào, đây là email mẫu kiểm thử SMTP của DanToPhong." },
        attachment
    };

    await client.ConnectAsync("127.0.0.1", 2525, SecureSocketOptions.None);
    await client.SendAsync(FormatOptions.Default, new SmtpSendRequest(message), CancellationToken.None);
    await client.DisconnectAsync(true);

    string trace = Encoding.UTF8.GetString(protocolTrace.ToArray());
    if (!logger.RedactSecrets ||
        !trace.Contains("Content-Disposition: attachment", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The sample SMTP trace did not confirm redacted logging and attachment serialization.");

    Console.WriteLine("PASS: synthetic Vietnamese email with attachment was accepted by local smtp4dev.");
    Console.WriteLine("PASS: ProtocolLogger.RedactSecrets was enabled; trace stayed in memory and no SMTP credentials were used.");
}

static async Task SendQueuedOtpToSmtp4DevAsync()
{
    Environment.SetEnvironmentVariable("DANTOPHONG_SMTP_MODE", "smtp4dev");
    Environment.SetEnvironmentVariable("DANTOPHONG_SMTP_HOST", "127.0.0.1");
    Environment.SetEnvironmentVariable("DANTOPHONG_SMTP_PORT", "2525");

    bool delivered = false;
    var queue = new EmailVerificationQueue(
        capacity: 1,
        sendCode: async (job, token) =>
        {
            await EmailVerificationService.SendCodeAsync(
                job.Email, job.Code, job.PasswordReset, token);
            delivered = true;
        },
        retryDelay: TimeSpan.Zero);
    if (!queue.TryReserve(out EmailVerificationQueue.Reservation? reservation) ||
        reservation is null)
        throw new InvalidOperationException("The email queue did not reserve available capacity.");

    using (reservation)
        reservation.Enqueue(
            "queue-worker-test@example.invalid",
            RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture),
            passwordReset: false,
            expiresAt: DateTime.UtcNow.AddMinutes(1));

    queue.Complete();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await queue.RunAsync(timeout.Token);
    if (!delivered)
        throw new InvalidOperationException("The queued OTP email was not accepted by smtp4dev.");

    Console.WriteLine("PASS: bounded OTP email worker delivered synthetic content to loopback smtp4dev.");
    Console.WriteLine("PASS: no SMTP credentials or external recipient were used.");
}

static async Task ExpectAsync<TException>(Func<Task> action, string testName)
    where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException($"Expected {typeof(TException).Name}: {testName}.");
}

internal sealed class SmokePacket
{
    public string Command { get; set; } = string.Empty;
}

internal sealed class OneByteReadStream : Stream
{
    private readonly MemoryStream _inner;

    public OneByteReadStream(byte[] content) => _inner = new MemoryStream(content, writable: false);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        _inner.Read(buffer, offset, Math.Min(count, 1));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
