using System;
using System.Collections.Generic;
using System.Net;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DanToPhong.Protocol;
using Microsoft.Data.SqlClient;

namespace DanToPhong.Server
{
    internal static class Program
    {
        private static readonly int Port = ReadPort();
        private static readonly int UdpPort = ReadUdpPort();
        private static readonly int? SecondaryPort = ReadSecondaryPort();
        private static readonly bool UseTls = ReadUseTls();
        private const int SoloWinRewardCoins = 10;
        private static readonly TimeSpan SoloMatchMinimumDuration = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan VerificationCodeLifetime = TimeSpan.FromSeconds(60);
        private static readonly string ConnectionString = Environment.GetEnvironmentVariable("DANTOPHONG_DB_CONNECTION") ?? string.Empty;

        private static readonly Regex UsernameRegex = new(@"^[a-zA-Z0-9_]{3,20}$", RegexOptions.Compiled);
        private static readonly Regex CategoryRegex = new(@"^[A-Za-z_]{1,30}$", RegexOptions.Compiled);
        private static readonly Regex RoomCodeRegex = new(@"^[A-Za-z0-9]{3,12}$", RegexOptions.Compiled);
        private static readonly Regex TargetRegex = new(@"^[A-Za-z0-9_]{1,20}$", RegexOptions.Compiled);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClientSession> ActiveSessions = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SoloMatchTicket> SoloMatchTickets = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Guid> ActiveSoloMatchByUser = new();
        private static readonly object SoloMatchGate = new();
        private static UdpGameTransport? GameUdpTransport;
        private const int MaxConcurrentClients = 128;
        internal const int MaxConcurrentClientsPerIp = 16;
        private static readonly SemaphoreSlim ClientCapacity = new(MaxConcurrentClients, MaxConcurrentClients);
        private static readonly object ClientIpCapacityGate = new();
        private static readonly Dictionary<IPAddress, int> ActiveClientsByIp = new();
        private static readonly TimeSpan DisconnectNoticeAfter = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan SessionCloseAfter = TimeSpan.FromMinutes(10);
        private const int MaxLoginAttemptsPerWindow = 5;
        private static readonly TimeSpan LoginAttemptWindow = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan LoginLockDuration = TimeSpan.FromMinutes(5);

        private sealed class SoloMatchTicket
        {
            public SoloMatchTicket(int userId, string mapName, DateTime startedAt)
            {
                UserId = userId;
                MapName = mapName;
                StartedAt = startedAt;
            }

            public int UserId { get; }
            public string MapName { get; }
            public DateTime StartedAt { get; }
            public int State;
            public bool Won;
        }

        private static X509Certificate2 LoadServerCertificate()
        {
            string path = Environment.GetEnvironmentVariable("DANTOPHONG_CERT_PATH") ?? string.Empty;
            string password = Environment.GetEnvironmentVariable("DANTOPHONG_CERT_PASSWORD") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new InvalidOperationException("TLS is enabled but DANTOPHONG_CERT_PATH is missing or unavailable.");
            X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(
                path, password, X509KeyStorageFlags.UserKeySet);
            if (!certificate.HasPrivateKey || DateTime.UtcNow < certificate.NotBefore.ToUniversalTime() || DateTime.UtcNow >= certificate.NotAfter.ToUniversalTime())
            {
                certificate.Dispose();
                throw new InvalidOperationException("TLS certificate is expired, not yet valid, or has no private key.");
            }
            return certificate;
        }

        private static int ReadPort()
        {
            string? raw = Environment.GetEnvironmentVariable("DANTOPHONG_PORT");
            if (string.IsNullOrWhiteSpace(raw))
                return 9000;
            if (!int.TryParse(raw, out int port) || port is < 1 or > 65535)
                throw new InvalidOperationException("DANTOPHONG_PORT must be an integer between 1 and 65535.");
            return port;
        }

        private static int? ReadSecondaryPort()
        {
            string? raw = Environment.GetEnvironmentVariable("DANTOPHONG_SECONDARY_PORT");
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (!int.TryParse(raw.Trim(), out int port) || port is < 1 or > 65535 || port == Port)
                throw new InvalidOperationException("DANTOPHONG_SECONDARY_PORT must be a valid port different from DANTOPHONG_PORT.");
            return port;
        }

        private static int ReadUdpPort()
        {
            string? raw = Environment.GetEnvironmentVariable("DANTOPHONG_UDP_PORT");
            if (string.IsNullOrWhiteSpace(raw))
                return 9000;
            if (!int.TryParse(raw.Trim(), out int port) || port is < 1 or > 65535)
                throw new InvalidOperationException("DANTOPHONG_UDP_PORT must be an integer between 1 and 65535.");
            return port;
        }

        private static bool ReadUseTls()
        {
            string? raw = Environment.GetEnvironmentVariable("DANTOPHONG_USE_TLS");
            if (string.IsNullOrWhiteSpace(raw))
                return true;
            if (bool.TryParse(raw.Trim(), out bool enabled))
                return enabled;
            throw new InvalidOperationException("DANTOPHONG_USE_TLS must be 'true' or 'false'.");
        }

        private static IPAddress ReadListenAddress()
        {
            string? raw = Environment.GetEnvironmentVariable("DANTOPHONG_LISTEN_ADDRESS");
            if (string.IsNullOrWhiteSpace(raw))
                return UseTls ? IPAddress.Any : IPAddress.Loopback;
            if (!IPAddress.TryParse(raw.Trim(), out IPAddress? address) ||
                (!UseTls && !IPAddress.IsLoopback(address)))
                throw new InvalidOperationException("DANTOPHONG_LISTEN_ADDRESS must be an IP address; plaintext mode is restricted to loopback.");
            return address;
        }

        // Giá phía server là nguồn duy nhất; không nhận loại vật phẩm/giá do client tự đặt.
        // Giá xe theo index trong VehicleCatalog. Thêm xe mới vào catalog thì thêm giá vào đây.
        private static readonly int[] ScooterPrices =
        {
    0, 100, 150, 180, 180, 180, 200, 200, 200, 220, 220, 250, 260,
    260, 280, 280, 280, 300, 300, 320, 320, 340, 360, 380, 420
};

private static void RemoveUserUdpSessions(int userId)
{
    foreach (ClientSession active in ActiveSessions.Values
                 .Where(candidate => candidate.AuthenticatedUserId == userId))
        GameUdpTransport?.RemoveSession(active);
}

        private static IPAddress NormalizeRemoteAddress(IPAddress address) =>
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        internal static bool TryAcquireClientIpCapacity(IPAddress address)
        {
            IPAddress normalizedAddress = NormalizeRemoteAddress(address);
            lock (ClientIpCapacityGate)
            {
                ActiveClientsByIp.TryGetValue(normalizedAddress, out int activeCount);
                if (activeCount >= MaxConcurrentClientsPerIp)
                    return false;

                ActiveClientsByIp[normalizedAddress] = activeCount + 1;
                return true;
            }
        }

        internal static void ReleaseClientIpCapacity(IPAddress address)
        {
            IPAddress normalizedAddress = NormalizeRemoteAddress(address);
            lock (ClientIpCapacityGate)
            {
                if (!ActiveClientsByIp.TryGetValue(normalizedAddress, out int activeCount))
                    throw new InvalidOperationException("The client IP connection limit was released without an active slot.");

                if (activeCount == 1)
                    ActiveClientsByIp.Remove(normalizedAddress);
                else
                    ActiveClientsByIp[normalizedAddress] = activeCount - 1;
            }
        }

        internal static bool TryGetServerItemPrice(string? category, int itemIndex, out int price)
        {
            price = 0;
            if (!string.Equals(category?.Trim(), "Scooter", StringComparison.Ordinal) ||
                itemIndex < 0 || itemIndex >= ScooterPrices.Length)
                return false;

            price = ScooterPrices[itemIndex];
            return true;
        }

        private static async Task Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine($"[BOOT] Build {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version} " +
                  $"exe={Environment.ProcessPath} pid={Environment.ProcessId} started={DateTime.Now:HH:mm:ss}");

            if (string.IsNullOrWhiteSpace(ConnectionString))
                throw new InvalidOperationException("Set DANTOPHONG_DB_CONNECTION before starting the server.");

            var repo = new NguoiDungRepository(ConnectionString);
            var state = new ServerStateRepository(ConnectionString);
            using X509Certificate2? serverCertificate = UseTls ? LoadServerCertificate() : null;
            using var cts = new CancellationTokenSource();

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            try
            {
                await DatabaseInitializer.EnsureAsync(ConnectionString, cts.Token);   // tự tạo DB + bảng nếu chưa có
                await repo.KiemTraKetNoiAsync(cts.Token);
                await state.PruneExpiredStateAsync(cts.Token);
                Console.WriteLine("[DB] Connected to DanToPhongDB successfully.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[DB] Startup failed; refusing to listen without persistent security state. ({ex.Message})");
                throw;
            }

            IPAddress listenAddress = ReadListenAddress();
            var listener = new TcpListener(listenAddress, Port);
            TcpListener? secondaryListener = null;
            UdpGameTransport? udpTransport = null;
            listener.Start();
            try
            {
                if (SecondaryPort.HasValue)
                {
                    secondaryListener = new TcpListener(listenAddress, SecondaryPort.Value);
                    secondaryListener.Start();
                }
                udpTransport = new UdpGameTransport(
                    listenAddress,
                    UdpPort,
                    (userId, cancellationToken) => AwardWinnerIfNeededAsync(userId, repo, cancellationToken));
                GameUdpTransport = udpTransport;
            }
            catch
            {
                listener.Stop();
                secondaryListener?.Stop();
                udpTransport?.Dispose();
                throw;
            }
            Console.WriteLine($"[TCP] Server listening on {listenAddress}:{Port}; TLS={(UseTls ? "enabled" : "disabled")}.");
            Console.WriteLine($"[UDP] Authenticated movement listener on {listenAddress}:{UdpPort}.");
            if (SecondaryPort.HasValue)
                Console.WriteLine($"[TCP] Secondary listener enabled on {listenAddress}:{SecondaryPort.Value}; TLS={(UseTls ? "enabled" : "disabled")}.");
            var emailQueue = new EmailVerificationQueue();
            using var emailWorkerCts = new CancellationTokenSource();
            Task emailWorker = emailQueue.RunAsync(emailWorkerCts.Token);

            try
            {
                Task primaryAccept = AcceptClientsAsync(listener, repo, state, serverCertificate, emailQueue, cts.Token);
                Task udpReceive = udpTransport!.RunAsync(cts.Token);
                Task[] listenerTasks = secondaryListener == null
                    ? new[] { primaryAccept, udpReceive }
                    : new[]
                    {
                        primaryAccept,
                        AcceptClientsAsync(secondaryListener, repo, state, serverCertificate, emailQueue, cts.Token),
                        udpReceive
                    };
                Task firstCompleted = await Task.WhenAny(listenerTasks).ConfigureAwait(false);
                await firstCompleted.ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                    throw new InvalidOperationException("A network listener loop stopped unexpectedly.");
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            finally
            {
                cts.Cancel();
                listener.Stop();
                secondaryListener?.Stop();
                udpTransport?.Dispose();
                ClientSession[] sessions = ActiveSessions.Values.ToArray();
                foreach (ClientSession active in sessions)
                {
                    try { active.Client.Dispose(); } catch { }
                }
                await Task.WhenAll(sessions.Select(session => session.Completion.Task)).ConfigureAwait(false);
                GameUdpTransport = null;
                emailQueue.Complete();
                using var drainTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try
                {
                    await emailWorker.WaitAsync(drainTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (drainTimeout.IsCancellationRequested)
                {
                    emailWorkerCts.Cancel();
                    try
                    {
                        await emailWorker.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (emailWorkerCts.IsCancellationRequested)
                    {
                    }
                    Console.Error.WriteLine("[SMTP] Shutdown drain deadline reached; queued emails may not have been delivered.");
                }
                Console.WriteLine("[TCP] Server stopped.");
            }
        }

        private static async Task AcceptClientsAsync(
            TcpListener listener,
            NguoiDungRepository repo,
            ServerStateRepository state,
            X509Certificate2? serverCertificate,
            EmailVerificationQueue emailQueue,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";

                if (!ClientCapacity.Wait(0))
                {
                    Console.WriteLine("[TCP] Connection rejected: client capacity reached.");
                    client.Dispose();
                    continue;
                }
                IPAddress remoteAddress = NormalizeRemoteAddress(
                    (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None);
                if (!TryAcquireClientIpCapacity(remoteAddress))
                {
                    Console.WriteLine("[TCP] Connection rejected: per-IP capacity reached.");
                    client.Dispose();
                    ClientCapacity.Release();
                    continue;
                }
                client.NoDelay = true;
                ConfigureTcpKeepAlive(client);

                var session = new ClientSession
                {
                    Client = client,
                    RemoteEndPoint = remote,
                    RemoteAddress = remoteAddress
                };
                ActiveSessions[session.SessionId] = session;

                Console.WriteLine($"[{session.SessionId}] Connected from {remote}");
                _ = MonitorSessionAsync(session, repo, token);
                _ = HandleClientAsync(session, repo, state, serverCertificate, emailQueue, token);
            }
        }

        private static async Task MonitorSessionAsync(
            ClientSession session,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && !session.Completion.Task.IsCompleted)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
                    TimeSpan idle = TimeSpan.FromTicks(Math.Max(0, DateTime.UtcNow.Ticks - session.LastActivityUtcTicks));
                    if (idle >= DisconnectNoticeAfter && session.AuthenticatedUserId is int userId &&
                        !ActiveSessions.Values.Any(other =>
                            other != session &&
                            other.AuthenticatedUserId == userId &&
                            TimeSpan.FromTicks(Math.Max(0, DateTime.UtcNow.Ticks - other.LastActivityUtcTicks)) < DisconnectNoticeAfter))
                    {
                        int? winnerId = TcpGameRoomRegistry.DisconnectUser(userId);
                        await AwardWinnerIfNeededAsync(winnerId ?? userId, repo, token).ConfigureAwait(false);
                    }

                    if (idle > SessionCloseAfter)
                    {
                        Console.WriteLine($"[{session.SessionId}] Closing inactive session after {idle.TotalSeconds:F1}s.");
                        session.Client.Close();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private static async Task HandleClientAsync(
            ClientSession session,
            NguoiDungRepository repo,
            ServerStateRepository state,
            X509Certificate2? serverCertificate,
            EmailVerificationQueue emailQueue,
            CancellationToken token)
        {
            Stream? stream = null;
            SslStream? tlsStream = null;

            try
            {
                stream = session.Client.GetStream();
                if (UseTls)
                {
                    tlsStream = new SslStream(stream, leaveInnerStreamOpen: false);
                    using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await tlsStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = serverCertificate ?? throw new InvalidOperationException("TLS certificate is unavailable."),
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        ClientCertificateRequired = false
                    }, handshakeTimeout.Token).ConfigureAwait(false);
                    stream = tlsStream;
                }

                while (!token.IsCancellationRequested && session.Client.Connected)
                {
                    using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    idleTimeout.CancelAfter(SessionCloseAfter);
                    RequestPacket? request = await MessageFramer.ReceiveAsync<RequestPacket>(stream, idleTimeout.Token).ConfigureAwait(false);
                    if (request == null)
                        break;
                    session.MarkActivity();

                    ResponsePacket response = await DispatchAsync(session, request, repo, state, emailQueue, token).ConfigureAwait(false);
                    response.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    await session.SendLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await MessageFramer.SendAsync(stream, response, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        session.SendLock.Release();
                    }

                    if (response.Success &&
                        string.Equals(request.Command?.Trim(), Commands.GameStream, StringComparison.OrdinalIgnoreCase))
                    {
                        await StreamGameStateAsync(session, stream, repo, token).ConfigureAwait(false);
                        break;
                    }
                    if (response.Success &&
                        string.Equals(request.Command?.Trim(), Commands.RoomStream, StringComparison.OrdinalIgnoreCase))
                    {
                        await StreamRoomStateAsync(session, stream, token).ConfigureAwait(false);
                        break;
                    }
                }
            }

            catch (OperationCanceledException)
            {
            }
            catch (IOException ex) when (!token.IsCancellationRequested)
            {
                Console.WriteLine($"[{session.SessionId}] Connection I/O error: {ex.Message}");
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{session.SessionId}] Session error: {ex.Message}");
            }
            finally
            {
                try
                {
                    Console.WriteLine($"[{session.SessionId}] Disconnected ({session.AuthenticatedUsername ?? "guest"})");
                    if (session.AuthenticatedUserId.HasValue &&
                        !ActiveSessions.Values.Any(s => s != session && s.AuthenticatedUserId == session.AuthenticatedUserId))
                    {
                        int userId = session.AuthenticatedUserId.Value;
                        int? winnerId = TcpGameRoomRegistry.DisconnectUser(userId);
                        await AwardWinnerIfNeededAsync(winnerId ?? userId, repo, token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try { tlsStream?.Dispose(); } catch { }
                    try { stream?.Dispose(); } catch { }
                    try { session.Client.Close(); } catch { }
                    try { session.Client.Dispose(); } catch { }
                    try { session.SendLock.Dispose(); } catch { }
                    GameUdpTransport?.RemoveSession(session);
                    session.Completion.TrySetResult(true);
                    if (ActiveSessions.TryRemove(session.SessionId, out _))
                        Console.WriteLine($"[{session.SessionId}] Session removed ({session.AuthenticatedUsername ?? "guest"}).");
                    ReleaseClientIpCapacity(session.RemoteAddress);
                    ClientCapacity.Release();
                }
            }
        }

        private static async Task StreamGameStateAsync(
            ClientSession session,
            Stream stream,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return;

            int userId = session.AuthenticatedUserId.Value;
            using var mailbox = new GameClientMailbox();
            using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task producer = ProduceGameStateAsync(mailbox, userId, repo, streamCts.Token);
            Task sender = SendGameStateAsync(session, stream, mailbox, streamCts.Token);
            Task reader = ReadGameStreamRequestsAsync(session, stream, mailbox, streamCts.Token);
            await Task.WhenAny(producer, sender, reader).ConfigureAwait(false);
            streamCts.Cancel();
            await Task.WhenAll(producer, sender, reader).ConfigureAwait(false);
        }

        private static async Task StreamRoomStateAsync(ClientSession session, Stream stream, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return;

            using TcpGameRoomRegistry.RoomStateSubscription? subscription =
                TcpGameRoomRegistry.SubscribeRoomState(session.AuthenticatedUserId.Value);
            if (subscription == null)
                return;

            using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task sender = SendRoomStateAsync(session, stream, subscription.Reader, streamCts.Token);
            Task reader = ReadRoomStreamRequestsAsync(session, stream, streamCts.Token);
            await Task.WhenAny(sender, reader).ConfigureAwait(false);
            streamCts.Cancel();
            await Task.WhenAll(sender, reader).ConfigureAwait(false);
        }

        private static async Task SendRoomStateAsync(
            ClientSession session,
            Stream stream,
            System.Threading.Channels.ChannelReader<ResponsePacket> messages,
            CancellationToken token)
        {
            while (await messages.WaitToReadAsync(token).ConfigureAwait(false))
            {
                while (messages.TryRead(out ResponsePacket? message))
                {
                    if (message == null)
                        continue;
                    AddRoomTransportInfo(session, message);
                    message.ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await SendSessionPacketAsync(session, stream, message, token).ConfigureAwait(false);
                }
            }
        }

        private static async Task ReadRoomStreamRequestsAsync(
            ClientSession session,
            Stream stream,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                RequestPacket? request = await MessageFramer.ReceiveAsync<RequestPacket>(stream, token).ConfigureAwait(false);
                if (request == null)
                    return;
                session.MarkActivity();

                if (!string.Equals(request.Command, Commands.Ping, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Only PING is supported on the room-state stream.");

                await SendSessionPacketAsync(session, stream, new ResponsePacket
                {
                    Success = true,
                    Code = ErrorCodes.Ok,
                    Command = Commands.Ping,
                    Message = "PONG",
                    ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }, token).ConfigureAwait(false);
            }
        }

        private static async Task SendSessionPacketAsync(
            ClientSession session,
            Stream stream,
            ResponsePacket packet,
            CancellationToken token)
        {
            await session.SendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await MessageFramer.SendAsync(stream, packet, token).ConfigureAwait(false);
            }
            finally
            {
                session.SendLock.Release();
            }
        }

        private static async Task ReadGameStreamRequestsAsync(
            ClientSession session,
            Stream stream,
            GameClientMailbox mailbox,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                RequestPacket? request = await MessageFramer.ReceiveAsync<RequestPacket>(stream, token).ConfigureAwait(false);
                if (request == null)
                    return;
                session.MarkActivity();

                if (!string.Equals(request.Command, Commands.Ping, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Only PING is supported on the gameplay stream.");

                var response = new ResponsePacket
                {
                    Success = true,
                    Code = ErrorCodes.Ok,
                    Command = Commands.Ping,
                    Message = "PONG",
                    ServerTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                await mailbox.QueueResponseAsync(response, token).ConfigureAwait(false);
            }
        }

        private static async Task ProduceGameStateAsync(
            GameClientMailbox mailbox,
            int userId,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            long lastEventId = 0;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await AwardWinnerIfNeededAsync(userId, repo, token).ConfigureAwait(false);
                    List<GameEventDto> events = TcpGameRoomRegistry.ReadEventsAfter(userId, ref lastEventId);
                    foreach (GameEventDto gameEvent in events)
                    {
                        await mailbox.QueueImportantEventAsync(new ResponsePacket
                        {
                            Success = true,
                            Code = ErrorCodes.Ok,
                            Command = Commands.GameEvent,
                            Event = gameEvent.Type,
                            ServerTimestampMs = gameEvent.ServerTimestampMs,
                            GameEvent = gameEvent,
                            WinnerUserId = gameEvent.Type == Commands.GameResult ? gameEvent.UserId : null,
                            WinnerUsername = gameEvent.Type == Commands.GameResult ? gameEvent.Username : null,
                            WinnerSlot = gameEvent.WinnerSlot,
                            ByLastStanding = gameEvent.ByLastStanding,
                            Rewards = gameEvent.Rewards,
                            Coins = gameEvent.Coins,
                            ResultMessage = gameEvent.ResultMessage
                        }, token).ConfigureAwait(false);
                    }

                    ResponsePacket snapshot = TcpGameRoomRegistry.State(userId);
                    if (!snapshot.Success || !snapshot.IsRacing)
                        return;

                    snapshot.Event = Commands.GameSnapshot;
                    if (!mailbox.TryQueueSnapshot(snapshot))
                        throw new InvalidOperationException("The game snapshot mailbox is closed.");

                    await Task.Delay(TimeSpan.FromMilliseconds(50), token).ConfigureAwait(false);
                }
            }
            finally
            {
                mailbox.Complete();
            }
        }

        private static async Task SendGameStateAsync(
            ClientSession session,
            Stream stream,
            GameClientMailbox mailbox,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (mailbox.TryReadResponse(out ResponsePacket message) ||
                    mailbox.TryReadImportantEvent(out message) ||
                    mailbox.TryReadSnapshot(out message))
                {
                    await session.SendLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await MessageFramer.SendAsync(stream, message, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        session.SendLock.Release();
                    }
                    continue;
                }

                if (mailbox.IsCompleted)
                    return;

                await mailbox.WaitForDataAsync(token).ConfigureAwait(false);
            }
        }

        internal static async Task<ResponsePacket> DispatchAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            ServerStateRepository state,
            EmailVerificationQueue emailQueue,
            CancellationToken token)
        {
            string command = (req.Command ?? string.Empty).Trim().ToUpperInvariant();
            if (command == Commands.UpdateCoins)
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Client coin changes are disabled; the server controls rewards and purchases."
                };

            bool mustDeduplicate = command == Commands.BuyItem;
            if (!mustDeduplicate) return await DispatchCoreAsync(session, req, repo, state, emailQueue, token).ConfigureAwait(false);

            if (!session.AuthenticatedUserId.HasValue || !Guid.TryParse(req.RequestId, out Guid requestGuid))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "A valid request id is required." };
            string fingerprint =
                $"item:{req.Category?.Trim()}:{req.ItemIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}";
            string fingerprintHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fingerprint)));
            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = await state.ExecuteIdempotentAsync(
                userId, command, requestGuid, fingerprintHash,
                async (conn, tx) =>
                {
                    string category = (req.Category ?? string.Empty).Trim();
                    int itemIndex = req.ItemIndex ?? -1;
                    if (!CategoryRegex.IsMatch(category) ||
                        !TryGetServerItemPrice(category, itemIndex, out int serverPrice))
                        return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid item." };

                    return await repo.MuaTrongGiaoDichAsync(conn, tx, userId, category, itemIndex, serverPrice, token).ConfigureAwait(false);
                }, token).ConfigureAwait(false);

            repo.XoaCacheKhoSauGiaoDich(userId);
            if (response.Inventory != null)
                response.Inventory = await repo.LayKhoAsync(userId, token).ConfigureAwait(false);
            return response;
        }

        private static async Task<ResponsePacket> DispatchCoreAsync(
              ClientSession session,
              RequestPacket req,
              NguoiDungRepository repo,
              ServerStateRepository state,
              EmailVerificationQueue emailQueue,
              CancellationToken token)
        {
            string cmd = (req.Command ?? string.Empty).Trim().ToUpperInvariant();

            try
            {
                return cmd switch
                {
                    Commands.Ping => session.AuthenticatedUserId.HasValue
                        ? new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "PONG" }
                        : Unauth(),
                    Commands.Register => await HandleRegisterAsync(req, repo, state, token).ConfigureAwait(false),
                    Commands.Login => await HandleLoginAsync(session, req, repo, state, token).ConfigureAwait(false),
                    Commands.GetInfo => await HandleGetInfoAsync(session, repo, token).ConfigureAwait(false),
                    Commands.Logout => await HandleLogoutAsync(session, state, token).ConfigureAwait(false),
                    Commands.ResetPassword => await HandleResetPasswordAsync(req, repo, state, token).ConfigureAwait(false),
                    Commands.UpdateAccountSettings => await HandleUpdateAccountSettingsAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.RequestResetCode => await HandleRequestResetCodeAsync(req, repo, state, emailQueue, token).ConfigureAwait(false),
                    Commands.RequestRegistrationCode => await HandleRequestRegistrationCodeAsync(req, repo, state, emailQueue, token).ConfigureAwait(false),
                    Commands.JoinRoom => await HandleJoinRoomAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.ChangeAvatar => await HandleChangeAvatarAsync(session, req, repo, token).ConfigureAwait(false),

                    Commands.AuthToken => await HandleAuthTokenAsync(session, req, repo, state, token).ConfigureAwait(false),
                    Commands.GetInventory => await HandleGetInventoryAsync(session, repo, token).ConfigureAwait(false),
                    Commands.Equip => await HandleEquipAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.SetMap => await HandleSetMapAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.UploadAvatar => await HandleUploadAvatarAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GetAvatar => await HandleGetAvatarAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.SubmitReview => await HandleSubmitReviewAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GetReviews => await HandleGetReviewsAsync(session, repo, token).ConfigureAwait(false),
                    Commands.Leaderboard => await HandleLeaderboardAsync(session, repo, token).ConfigureAwait(false),
                    Commands.ListRooms => HandleListRooms(session),
                    Commands.Invite => await HandleInviteAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GetInvites => HandleGetInvites(session),
                    Commands.GetState => await HandleGetStateAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.CreateGameRoom => HandleCreateGameRoom(session, req),
                    Commands.JoinGameRoom => HandleJoinGameRoom(session, req),
                    Commands.LeaveGameRoom => await HandleLeaveGameRoomAsync(session, repo, token).ConfigureAwait(false),
                    Commands.SetRoomMap => HandleSetRoomMap(session, req),
                    Commands.SetRoomCar => await HandleSetRoomCarAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.ReturnToLobby => HandleReturnToLobby(session),
                    Commands.GameRoomState => HandleGameRoomState(session),
                    Commands.StartGameRoom => HandleStartGameRoom(session, req),
                    Commands.LegacyStartGameRoom => HandleStartGameRoom(session, req),
                    Commands.RaceReady => HandleRaceReady(session, req),
                    Commands.ReportRoomScene => HandleReportRoomScene(session, req),
                    Commands.StartSoloMatch => HandleStartSoloMatch(session, req),
                    Commands.FinishSoloMatch => await HandleFinishSoloMatchAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GameInput => await HandleGameInputAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GameState => await HandleGameStateAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GameStream => HandleGameStream(session),
                    Commands.RoomStream => HandleRoomStream(session),
                    Commands.GameUdpBind => HandleGameUdpBind(session),
                    Commands.GameSpectate => await HandleGameSpectateAsync(session, req, repo, token).ConfigureAwait(false),
                    Commands.GameReconnect => HandleGameReconnect(session, req),
                    Commands.ChatSend => HandleChatSend(session, req),
                    Commands.ChatPoll => HandleChatPoll(session, req),
                    Commands.GameEvent => await HandleGameEventAsync(session, req, repo, token).ConfigureAwait(false),

                    _ => new ResponsePacket
                    {
                        Success = false,
                        Code = ErrorCodes.InvalidInput,
                        Message = "Unsupported command."
                    }
                };
            }
            catch (SqlException ex)
            {
                Console.WriteLine($"[SQL] Error ({cmd}): {ex.Message}");
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.ServerError,
                    Message = "Database error occurred. Please try again later."
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERR] Error ({cmd}): {ex.Message}");
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.ServerError,
                    Message = "Unexpected server error occurred."
                };
            }
        }

        private static async Task<ResponsePacket> HandleAddCoinsAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            int amount = req.Price ?? 0;
            if (amount <= 0)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Coin amount must be greater than zero."
                };
            }

            var result = await repo.CongTruXuAsync(session.AuthenticatedUserId.Value, amount, token).ConfigureAwait(false);
            if (!result.Success)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = result.Code,
                    Message = result.Message,
                    Coins = result.User?.Coins ?? 0
                };
            }

            InventoryDto inv = await repo.LayKhoAsync(session.AuthenticatedUserId.Value, token).ConfigureAwait(false);
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = result.Message,
                Coins = result.User?.Coins ?? inv.Coins,
                Inventory = inv
            };
        }
        private static ResponsePacket HandleRoomStream(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            ResponsePacket state = TcpGameRoomRegistry.State(session.AuthenticatedUserId.Value);
            if (!state.Success)
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Join a room before subscribing to room state."
                };

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Command = Commands.RoomStream,
                RoomId = state.RoomId,
                Message = "Room state stream started."
            };
        }

        private static ResponsePacket AddRoomTransportInfo(
            ClientSession session,
            ResponsePacket response,
            bool ensureSession = false)
        {
            if (!response.Success)
                return response;

            response.UdpPort = UdpPort;
            response.Slot = response.SpawnIndex;
            if (response.RoomId != null && !response.IsSpectator)
            {
                if (ensureSession && GameUdpTransport != null)
                    response.UdpSessionId = GameUdpTransport.EnsureSession(session);
                else
                    response.UdpSessionId = session.UdpSessionId;
            }
            return response;
        }

        private static ResponsePacket Unauth() => new()
        {
            Success = false,
            Code = ErrorCodes.Unauthorized,
            Message = "Session is not authenticated."
        };

        private static ResponsePacket HandleCreateGameRoom(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(session.AuthenticatedUsername))
                return Unauth();
            if (!string.IsNullOrWhiteSpace(request.MapName) && !MapNames.IsAllowed(request.MapName.Trim()))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid map name." };
            return AddRoomTransportInfo(session, TcpGameRoomRegistry.Create(
                session.AuthenticatedUserId.Value,
                session.AuthenticatedUsername,
                request,
                session.AuthenticatedAvatarPath), ensureSession: true);
        }

        private static ResponsePacket HandleJoinGameRoom(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(session.AuthenticatedUsername))
                return Unauth();
            if (!RoomCodeRegex.IsMatch((request.RoomId ?? string.Empty).Trim()))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid room code." };
            return AddRoomTransportInfo(session, TcpGameRoomRegistry.Join(
                session.AuthenticatedUserId.Value,
                session.AuthenticatedUsername,
                request.RoomId!,
                session.AuthenticatedAvatarPath), ensureSession: true);
        }

        private static async Task<ResponsePacket> HandleLeaveGameRoomAsync(
            ClientSession session,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = TcpGameRoomRegistry.Leave(userId);
            TcpGameRoomRegistry.CloseRoomStateSubscriptions(userId);
            if (response.Success)
            {
                RemoveUserUdpSessions(userId);
                await AwardWinnerIfNeededAsync(response.WinnerUserId ?? userId, repo, token).ConfigureAwait(false);
            }
            return response;
        }

        private static ResponsePacket HandleSetRoomMap(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.SetMap(session.AuthenticatedUserId.Value, request.MapName);
        }

        private static async Task<ResponsePacket> HandleSetRoomCarAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            int vehicleIndex = request.VehicleIndex ?? -1;
            if (vehicleIndex is < 0 or > 24)
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Vehicle index must be between 0 and 24."
                };

            InventoryDto inventory = await repo.LayKhoAsync(session.AuthenticatedUserId.Value, token).ConfigureAwait(false);
            bool ownsVehicle = inventory.Items.Any(item =>
                string.Equals(item.Category, "Scooter", StringComparison.Ordinal) &&
                item.ItemIndex == vehicleIndex);
            return TcpGameRoomRegistry.SetCar(session.AuthenticatedUserId.Value, vehicleIndex, ownsVehicle);
        }

        private static ResponsePacket HandleReturnToLobby(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.ReturnToLobby(session.AuthenticatedUserId.Value);
        }

        private static ResponsePacket HandleGameRoomState(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            ResponsePacket state = TcpGameRoomRegistry.State(session.AuthenticatedUserId.Value);
            return AddRoomTransportInfo(session, state, ensureSession: true);
        }

        private static ResponsePacket HandleStartGameRoom(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.Start(session.AuthenticatedUserId.Value, request);
        }

        private static ResponsePacket HandleRaceReady(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            if (!request.IsReady.HasValue)
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "READY requires isReady."
                };
            return TcpGameRoomRegistry.SetRaceReady(session.AuthenticatedUserId.Value, request.IsReady.Value);
        }

        private static ResponsePacket HandleReportRoomScene(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.ReportScene(
                session.AuthenticatedUserId.Value,
                request.SceneName,
                request.IsReady ?? false);
        }

        private static ResponsePacket HandleStartSoloMatch(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            string requestedMap = (request.MapName ?? string.Empty).Trim();
            if (!MapNames.IsAllowed(requestedMap))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Selected solo track is unavailable." };
            string mapName = MapNames.Normalize(requestedMap);
            if (!RaceTrackCatalog.TryGet(mapName, out _))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Selected solo track is unavailable." };

            int userId = session.AuthenticatedUserId.Value;
            DateTime now = DateTime.UtcNow;
            lock (SoloMatchGate)
            {
                if (ActiveSoloMatchByUser.TryGetValue(userId, out Guid liveId) &&
                    SoloMatchTickets.TryGetValue(liveId, out SoloMatchTicket? live) &&
                    live.State == 0 &&
                    string.Equals(live.MapName, mapName, StringComparison.OrdinalIgnoreCase) &&
                    now - live.StartedAt < TimeSpan.FromMinutes(30))
                {
                    return new ResponsePacket
                    {
                        Success = true,
                        Code = ErrorCodes.Ok,
                        Message = "Solo match already started.",
                        MatchId = liveId.ToString("N"),
                        MapName = mapName
                    };
                }

                if (ActiveSoloMatchByUser.TryRemove(userId, out Guid existingId))
                {
                    SoloMatchTickets.TryRemove(existingId, out _);
                }

                foreach (Guid expiredId in SoloMatchTickets
                    .Where(entry => now - entry.Value.StartedAt > TimeSpan.FromHours(24))
                    .Select(entry => entry.Key)
                    .ToArray())
                    SoloMatchTickets.TryRemove(expiredId, out _);

                Guid matchId = Guid.NewGuid();
                SoloMatchTickets[matchId] = new SoloMatchTicket(userId, mapName, now);
                ActiveSoloMatchByUser[userId] = matchId;
                return new ResponsePacket
                {
                    Success = true,
                    Code = ErrorCodes.Ok,
                    Message = "Solo match started.",
                    MatchId = matchId.ToString("N"),
                    MapName = mapName
                };
            }
        }

        private static async Task<ResponsePacket> HandleFinishSoloMatchAsync(
    ClientSession session,
    RequestPacket request,
    NguoiDungRepository repo,
    CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            if (!Guid.TryParseExact(request.MatchId, "N", out Guid matchId) ||
                !SoloMatchTickets.TryGetValue(matchId, out SoloMatchTicket? match))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Solo match ticket is invalid or expired." };
            if (match.UserId != session.AuthenticatedUserId.Value)
                return new ResponsePacket { Success = false, Code = ErrorCodes.Unauthorized, Message = "Solo match ticket belongs to another account." };
            if (!string.IsNullOrWhiteSpace(request.MapName) &&
                !string.Equals(match.MapName, request.MapName.Trim(), StringComparison.OrdinalIgnoreCase))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Solo match track does not match its ticket." };

            string outcome = (request.GameEventType ?? string.Empty).Trim().ToUpperInvariant();
            if (outcome == "LOSE")
            {
                int lostState = Interlocked.CompareExchange(ref match.State, 2, 0);
                if (lostState == 1)
                    return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Solo match result is being processed." };
                if (lostState == 0)
                    match.Won = false;
                ActiveSoloMatchByUser.TryRemove(match.UserId, out _);
                SoloMatchTickets.TryRemove(matchId, out _);
                return await InvResp(session, repo, token, true, ErrorCodes.Ok, "Solo match result recorded.").ConfigureAwait(false);
            }
            if (outcome != "WIN")
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid solo match result." };
            if (DateTime.UtcNow - match.StartedAt < SoloMatchMinimumDuration)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "The solo match has not run long enough to qualify for a reward." };

            int state = Interlocked.CompareExchange(ref match.State, 1, 0);
            if (state == 2)
            {
                SoloMatchTickets.TryRemove(matchId, out _);
                if (!match.Won)
                    return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "This solo match was already recorded as a loss." };
                return await InvResp(session, repo, token, true, ErrorCodes.Ok, "Solo match reward was already applied.").ConfigureAwait(false);
            }
            if (state == 1)
                return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Solo match reward is being processed." };

            try
            {
                await repo.AwardRaceWinnerAsync(matchId, match.UserId, SoloWinRewardCoins, token).ConfigureAwait(false);
                repo.XoaCacheKhoSauGiaoDich(match.UserId);
                match.Won = true;
                Volatile.Write(ref match.State, 2);
                ActiveSoloMatchByUser.TryRemove(match.UserId, out _);
                SoloMatchTickets.TryRemove(matchId, out _);
                return await InvResp(session, repo, token, true, ErrorCodes.Ok, $"Solo win reward: {SoloWinRewardCoins} coins.").ConfigureAwait(false);
            }
            catch
            {
                Volatile.Write(ref match.State, 0);
                throw;
            }
        }

        private static async Task<ResponsePacket> HandleGameInputAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = TcpGameRoomRegistry.SubmitInput(userId, request);
            await AwardWinnerIfNeededAsync(userId, repo, token).ConfigureAwait(false);
            if (response.GameFinished && response.WinnerUserId == userId)
                response.Inventory = await repo.LayKhoAsync(userId, token).ConfigureAwait(false);
            return response;
        }

        private static async Task<ResponsePacket> HandleGameSpectateAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            if (!RoomCodeRegex.IsMatch((request.RoomId ?? string.Empty).Trim()))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid room code." };
            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = TcpGameRoomRegistry.Spectate(userId, request.RoomId!);
            if (response.Success)
                await AwardWinnerIfNeededAsync(userId, repo, token).ConfigureAwait(false);
            return response;
        }

        private static ResponsePacket HandleGameReconnect(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.Reconnect(session.AuthenticatedUserId.Value, request.RoomId);
        }

        private static ResponsePacket HandleGameStream(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            ResponsePacket state = TcpGameRoomRegistry.State(session.AuthenticatedUserId.Value);
            if (!state.Success || !state.IsRacing)
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Join a running game before subscribing to snapshots."
                };

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Command = Commands.GameStream,
                RoomId = state.RoomId,
                Message = "Snapshot stream started."
            };
        }

        private static ResponsePacket HandleGameUdpBind(ClientSession session)
        {
            UdpGameTransport? transport = GameUdpTransport;
            if (transport == null)
                return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "UDP movement transport is unavailable." };
            return transport.Bind(session);
        }

        private static async Task<ResponsePacket> HandleGameStateAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            if (!session.UdpSessionId.HasValue ||
                request.UdpSessionId != session.UdpSessionId ||
                !request.UdpSequence.HasValue || request.UdpSequence.Value is < 0 or > ushort.MaxValue ||
                !request.PositionX.HasValue || !request.PositionY.HasValue || !request.PositionZ.HasValue ||
                !request.RotationY.HasValue || !request.Speed.HasValue ||
                !request.IsEliminated.HasValue)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid TCP fallback state." };

            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = AddRoomTransportInfo(session, TcpGameRoomRegistry.SubmitClientState(
                userId,
                (ushort)request.UdpSequence.Value,
                request.PositionX.Value,
                request.PositionY.Value,
                request.PositionZ.Value,
                request.RotationY.Value,
                request.Speed.Value,
                request.IsEliminated.Value));
            await AwardWinnerIfNeededAsync(userId, repo, token).ConfigureAwait(false);
            if (response.GameFinished && response.WinnerUserId == userId)
                response.Inventory = await repo.LayKhoAsync(userId, token).ConfigureAwait(false);
            return response;
        }

        private static ResponsePacket HandleChatSend(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.SendChat(session.AuthenticatedUserId.Value, request.ChatMessage);
        }

        private static ResponsePacket HandleChatPoll(ClientSession session, RequestPacket request)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();
            return TcpGameRoomRegistry.PollChat(session.AuthenticatedUserId.Value, request.AfterMessageId ?? 0);
        }

        private static async Task<ResponsePacket> HandleGameEventAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            int userId = session.AuthenticatedUserId.Value;
            ResponsePacket response = TcpGameRoomRegistry.SubmitEvent(userId, request);
            await AwardWinnerIfNeededAsync(userId, repo, token).ConfigureAwait(false);
            if (response.GameFinished && response.WinnerUserId == userId)
                response.Inventory = await repo.LayKhoAsync(userId, token).ConfigureAwait(false);
            return response;
        }

        private static async Task AwardWinnerIfNeededAsync(
            int requestingUserId,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (TcpGameRoomRegistry.TryBeginWinnerReward(
                    requestingUserId, out string roomCode, out Guid matchId, out int winnerUserId))
            {
                try
                {
                    int coins = await repo.AwardRaceWinnerAsync(
                        matchId, winnerUserId, TcpGameRoomRegistry.WinnerRewardCoins, token).ConfigureAwait(false);
                    TcpGameRoomRegistry.CompleteWinnerReward(roomCode, succeeded: true, coins: coins);
                    repo.XoaCacheKhoSauGiaoDich(winnerUserId);
                }
                catch
                {
                    TcpGameRoomRegistry.CompleteWinnerReward(roomCode, succeeded: false);
                    throw;
                }
            }
        }

        private static async Task<ResponsePacket> HandleLogoutAsync(ClientSession session, ServerStateRepository state, CancellationToken token)
        {
            int? userId = session.AuthenticatedUserId;
            if (userId.HasValue)
            {
                RemoveUserUdpSessions(userId.Value);
                await state.RevokeUserTokensAsync(userId.Value, token).ConfigureAwait(false);
                foreach (ClientSession active in ActiveSessions.Values.Where(s => s.AuthenticatedUserId == userId.Value && s != session))
                {
                    active.AuthenticatedUserId = null;
                    active.AuthenticatedUsername = null;
                    active.AuthenticatedAvatarPath = null;
                    active.AuthToken = null;
                    try { active.Client.Close(); } catch { }
                }
                TcpGameRoomRegistry.CloseRoomStateSubscriptions(userId.Value);
                TcpGameRoomRegistry.RemoveUser(userId.Value);
            }
            session.AuthenticatedUserId = null;
            session.AuthenticatedUsername = null;
            session.AuthenticatedAvatarPath = null;
            session.AuthToken = null;
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "Logged out."
            };
        }

        private static async Task<ResponsePacket> HandleRegisterAsync(
            RequestPacket req,
            NguoiDungRepository repo,
            ServerStateRepository state,
            CancellationToken token)
        {
            string? racerId = req.RacerId?.Trim();
            string username = (req.Username ?? string.Empty).Trim();
            string password = req.Password ?? string.Empty;
            string fullName = (req.FullName ?? string.Empty).Trim();
            string email = (req.Email ?? string.Empty).Trim();
            string? gender = req.Gender?.Trim();
            string? avatarPath = req.AvatarPath?.Trim();

            if (!UsernameRegex.IsMatch(username) ||
                !AccountInputValidation.IsValidPassword(password) ||
                fullName.Length < 2 || fullName.Length > 100 ||
                !AccountInputValidation.IsValidEmail(email) ||
                (racerId != null && racerId.Length > 30) ||
                (gender != null && gender.Length > 20) ||
                (avatarPath != null && avatarPath.Length > 260))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Invalid registration details."
                };
            }

            string verificationKey = $"register|{username}|{email.ToLowerInvariant()}";

            if (req.Birthday.HasValue)
            {
                DateTime bday = req.Birthday.Value.Date;
                if (bday < new DateTime(1920, 1, 1) || bday > DateTime.Today)
                {
                    return new ResponsePacket
                    {
                        Success = false,
                        Code = ErrorCodes.InvalidInput,
                        Message = "Invalid birthday."
                    };
                }
            }

            if (!await state.VerifyAndConsumeCodeAsync(verificationKey, req.VerificationCode, token).ConfigureAwait(false))
                return new ResponsePacket { Success = false, Code = ErrorCodes.AuthFailed, Message = "Verification code is invalid or expired." };
            var result = await repo.DangKyAsync(req, token).ConfigureAwait(false);
            return new ResponsePacket
            {
                Success = result.Success,
                Code = result.Code,
                Message = result.Message,
                User = result.Success
                    ? new UserInfoDto
                    {
                        Username = username,
                        FullName = fullName,
                        RacerId = result.RacerId,
                        Coins = NguoiDungRepository.StartingCoins
                    }
                    : null
            };
        }

        private static async Task<ResponsePacket> HandleLoginAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            ServerStateRepository state,
            CancellationToken token)
        {
            string username = (req.Username ?? string.Empty).Trim();
            string password = req.Password ?? string.Empty;

            if (!UsernameRegex.IsMatch(username) ||
                string.IsNullOrEmpty(password) ||
                password.Length > AccountInputValidation.MaxPasswordLength)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.AuthFailed,
                    Message = "Invalid username or password."
                };
            }

            string remoteAddress = session.Client.Client.RemoteEndPoint is IPEndPoint endpoint
                ? NormalizeRemoteAddress(endpoint.Address).ToString()
                : "unknown";
            string limiterKey = $"{username.ToUpperInvariant()}|{remoteAddress}";
            if (!await state.TryBeginLoginAttemptAsync(limiterKey, MaxLoginAttemptsPerWindow, LoginAttemptWindow, LoginLockDuration, token).ConfigureAwait(false))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.AuthFailed,
                    Message = "Invalid username or password."
                };
            }

            UserInfoDto? user;
            try
            {
                user = await repo.DangNhapAsync(username, password, token).ConfigureAwait(false);
            }
            catch
            {
                await state.ReleaseLoginAttemptAsync(limiterKey, token).ConfigureAwait(false);
                throw;
            }
            if (user == null)
            {
                await state.RecordFailedLoginAsync(limiterKey, MaxLoginAttemptsPerWindow, LoginLockDuration, token).ConfigureAwait(false);
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.AuthFailed,
                    Message = "Invalid username or password."
                };
            }

            await state.ClearLoginAttemptsAsync(limiterKey, token).ConfigureAwait(false);

            // Chỉ lưu hash của token; game nhận token gốc đúng một lần ở response.
            string authToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            await state.SaveTokenAsync(authToken, user.UserId, user.Username, DateTime.UtcNow.AddHours(6), token).ConfigureAwait(false);
            session.AuthenticatedUserId = user.UserId;
            session.AuthenticatedUsername = user.Username;
            session.AuthToken = authToken;

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "Login successful.",
                User = user,
                Token = authToken
            };
        }

        private static void ConfigureTcpKeepAlive(TcpClient client)
        {
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"[TCP] Keep-alive unavailable: {ex.SocketErrorCode}");
            }
            catch (PlatformNotSupportedException)
            {
                Console.WriteLine("[TCP] Keep-alive is not supported on this platform.");
            }
        }

        private static async Task<ResponsePacket> HandleAuthTokenAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            ServerStateRepository state,
            CancellationToken token)
        {
            if (!string.IsNullOrEmpty(req.Token))
            {
                var stored = await state.ValidateTokenAsync(req.Token, token).ConfigureAwait(false);
                if (stored.HasValue)
                {
                    UserInfoDto? user = await repo.LayThongTinTheoIdAsync(stored.Value.UserId, token).ConfigureAwait(false);
                    if (user == null)
                        return new ResponsePacket { Success = false, Code = ErrorCodes.AuthFailed, Message = "User not found." };

                    session.AuthenticatedUserId = stored.Value.UserId;
                    session.AuthenticatedUsername = stored.Value.Username;
                    session.AuthenticatedAvatarPath = user.AvatarPath;
                    session.AuthToken = req.Token;
                    return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "OK" };
                }
            }

            return new ResponsePacket
            {
                Success = false,
                Code = ErrorCodes.Unauthorized,
                Message = "Invalid token."
            };
        }

        private static async Task<ResponsePacket> HandleRequestResetCodeAsync(
            RequestPacket req, NguoiDungRepository repo, ServerStateRepository state,
            EmailVerificationQueue emailQueue, CancellationToken token)
        {
            string username = (req.Username ?? string.Empty).Trim();
            string email = (req.Email ?? string.Empty).Trim();
            if (!UsernameRegex.IsMatch(username) || !AccountInputValidation.IsValidEmail(email))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid username or email." };

            UserInfoDto? user = await repo.LayThongTinAsync(username, token).ConfigureAwait(false);
            if (user == null)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Username does not exist." };
            if (string.IsNullOrWhiteSpace(user.Email))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "No email address is registered for this username." };
            if (!string.Equals(user.Email.Trim(), email, StringComparison.OrdinalIgnoreCase))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Email does not match this username." };

            if (!emailQueue.TryReserve(out EmailVerificationQueue.Reservation? reservation) || reservation is null)
                return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Verification service is busy. Please try again shortly." };

            using (reservation)
            {
                string key = $"reset|{username}|{email.ToLowerInvariant()}";
                if (!await state.TryReserveVerificationAsync(key, DateTime.UtcNow.AddSeconds(60), token).ConfigureAwait(false))
                    return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "A verification code was requested recently. Please check your email or wait before requesting another." };

                string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
                try
                {
                    DateTime expiresAt = DateTime.UtcNow.Add(VerificationCodeLifetime);
                    await state.SaveVerificationCodeAsync(key, code, expiresAt, token).ConfigureAwait(false);
                    reservation.Enqueue(email, code, passwordReset: true, expiresAt: expiresAt);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[OTP] Reset code queue failed: " + ex.Message);
                    await CancelVerificationAsync(state, key).ConfigureAwait(false);
                    return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Could not prepare the verification email. Please try again later." };
                }
                return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "Verification code queued for the registered email address." };
            }
        }

        private static async Task<ResponsePacket> HandleRequestRegistrationCodeAsync(
            RequestPacket req, NguoiDungRepository repo, ServerStateRepository state,
            EmailVerificationQueue emailQueue, CancellationToken token)
        {
            string username = (req.Username ?? string.Empty).Trim();
            string email = (req.Email ?? string.Empty).Trim();
            if (!UsernameRegex.IsMatch(username) || !AccountInputValidation.IsValidEmail(email))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid username or email." };

            const string responseMessage = "If the username is available, a code will be sent shortly.";
            if (!emailQueue.TryReserve(out EmailVerificationQueue.Reservation? reservation) || reservation is null)
                return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Verification service is busy. Please try again shortly." };

            using (reservation)
            {
                string key = $"register|{username}|{email.ToLowerInvariant()}";
                if (!await state.TryReserveVerificationAsync(key, DateTime.UtcNow.AddSeconds(60), token).ConfigureAwait(false))
                    return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = responseMessage };

                if (!await repo.UsernameExistsAsync(username, token).ConfigureAwait(false))
                {
                    string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
                    try
                    {
                        DateTime expiresAt = DateTime.UtcNow.Add(VerificationCodeLifetime);
                        await state.SaveVerificationCodeAsync(key, code, expiresAt, token).ConfigureAwait(false);
                        reservation.Enqueue(email, code, passwordReset: false, expiresAt: expiresAt);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[OTP] Registration code queue failed: " + ex.Message);
                        await CancelVerificationAsync(state, key).ConfigureAwait(false);
                        return new ResponsePacket { Success = false, Code = ErrorCodes.ServerError, Message = "Could not prepare the verification email. Please try again later." };
                    }
                }
                return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = responseMessage };
            }
        }

        private static async Task CancelVerificationAsync(ServerStateRepository state, string key)
        {
            try
            {
                await state.CancelVerificationAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[OTP] Failed to release verification reservation: " + ex.Message);
            }
        }

        private static async Task<ResponsePacket> HandleGetInfoAsync(
            ClientSession session,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(session.AuthenticatedUsername))
                return Unauth();

            UserInfoDto? user = await repo.LayThongTinTheoIdAsync(session.AuthenticatedUserId.Value, token)
                .ConfigureAwait(false);
            if (user == null)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.AuthFailed,
                    Message = "User not found."
                };
            }

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "User info loaded.",
                User = user
            };
        }

        private static async Task<ResponsePacket> HandleGetInventoryAsync(
            ClientSession session,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();
            return await InvResp(session, repo, token, true, ErrorCodes.Ok, "OK").ConfigureAwait(false);
        }

        private static async Task<ResponsePacket> HandleEquipAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string cat = (req.Category ?? "").Trim();
            int idx = req.ItemIndex ?? -1;
            if (!CategoryRegex.IsMatch(cat) || idx < 0 || idx > 999)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid item." };

            bool ok = await repo.TrangBiAsync(session.AuthenticatedUserId.Value, cat, idx, token).ConfigureAwait(false);
            return await InvResp(session, repo, token, ok, ok ? ErrorCodes.Ok : ErrorCodes.InvalidInput,
                ok ? "Equipped." : "You do not own this item.").ConfigureAwait(false);
        }

        private static async Task<ResponsePacket> HandleSetMapAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string map = (req.MapName ?? "").Trim();
            if (!MapNames.IsAllowed(map))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid map." };

            await repo.DatMapAsync(session.AuthenticatedUserId.Value, MapNames.Normalize(map), token).ConfigureAwait(false);
            return await InvResp(session, repo, token, true, ErrorCodes.Ok, "Map saved.").ConfigureAwait(false);
        }

        private static async Task<ResponsePacket> HandleSubmitReviewAsync(
            ClientSession session, RequestPacket req, NguoiDungRepository repo, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            int stars = req.Stars ?? 0;
            string? comment = req.Comment?.Trim();
            if (stars < 1 || stars > 5 || (comment != null && comment.Length > 300))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid review." };
            if (string.IsNullOrEmpty(comment)) comment = null;

            int uid = session.AuthenticatedUserId.Value;
            bool ok = await repo.GuiDanhGiaAsync(uid, stars, comment, token).ConfigureAwait(false);

            return new ResponsePacket
            {
                Success = ok,
                Code = ok ? ErrorCodes.Ok : ErrorCodes.AlreadyReviewed,
                Message = ok ? "Review saved." : "You have already reviewed.",
                ReviewSummary = await repo.LayTomTatDanhGiaAsync(uid, token).ConfigureAwait(false)
            };
        }

        private static async Task<ResponsePacket> HandleGetReviewsAsync(
            ClientSession session, NguoiDungRepository repo, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "OK",
                ReviewSummary = await repo.LayTomTatDanhGiaAsync(session.AuthenticatedUserId.Value, token).ConfigureAwait(false)
            };
        }

        private static async Task<ResponsePacket> HandleLeaderboardAsync(
            ClientSession session, NguoiDungRepository repo, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "OK",
                Leaderboard = await repo.LayBangXepHangAsync(20, token).ConfigureAwait(false)
            };
        }

        private static ResponsePacket HandleListRooms(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();
            List<RoomDto> rooms = TcpGameRoomRegistry.ListRooms();
            return new ResponsePacket { Success = true, Code = ErrorCodes.Ok, Message = "OK", Rooms = rooms };
        }

        private static async Task<ResponsePacket> HandleInviteAsync(
            ClientSession session, RequestPacket req, NguoiDungRepository repo, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string key = (req.TargetId ?? "").Trim().TrimStart('#');
            string code = (req.RoomId ?? "").Trim();
            if (!TargetRegex.IsMatch(key) || !RoomCodeRegex.IsMatch(code))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid player ID or room." };

            UserInfoDto? target = await repo.TimNguoiChoiAsync(key, token).ConfigureAwait(false);
            if (target == null)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Player not found" };
            if (target.UserId == session.AuthenticatedUserId.Value)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "You cannot invite yourself." };
            if (!TcpGameRoomRegistry.CanInvite(session.AuthenticatedUserId.Value, target.UserId, code))
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Room is not accepting invitations or is already full." };

            UserInfoDto? me = await repo.LayThongTinTheoIdAsync(session.AuthenticatedUserId.Value, token).ConfigureAwait(false);
            string from = me == null ? "Someone" : string.IsNullOrEmpty(me.RacerId) ? me.Username : $"{me.Username} #{me.RacerId}";

            bool ok = RoomRegistry.AddInvite(target.UserId, code, from);
            return new ResponsePacket
            {
                Success = ok,
                Code = ok ? ErrorCodes.Ok : ErrorCodes.InvalidInput,
                Message = ok ? $"Invite sent to {target.Username}" : "That player has too many pending invites."
            };
        }

        private static ResponsePacket HandleGetInvites(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "OK",
                Invites = RoomRegistry.TakeNewInvites(session.AuthenticatedUserId.Value)
            };
        }

        // LAYTRANGTHAI: kho + lời mời trong 1 response.
        // Mode == "room" (đang ở trong phòng) -> KHÔNG lấy lời mời, để chúng nằm lại cho tới khi người chơi ra khỏi phòng.
        private static async Task<ResponsePacket> HandleGetStateAsync(
            ClientSession session, RequestPacket req, NguoiDungRepository repo, CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            bool inRoom = string.Equals(req.Mode?.Trim(), "room", StringComparison.OrdinalIgnoreCase);

            // Đọc kho trước: nếu DB lỗi thì lời mời chưa bị lấy đi
            ResponsePacket resp = await InvResp(session, repo, token, true, ErrorCodes.Ok, "OK").ConfigureAwait(false);
            if (!inRoom)
                resp.Invites = RoomRegistry.TakeNewInvites(session.AuthenticatedUserId.Value);
            return resp;
        }

        private const int MaxAvatarBytes = 40 * 1024;

        private static async Task<ResponsePacket> HandleUploadAvatarAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string currentPassword = req.CurrentPassword ?? string.Empty;
            if (string.IsNullOrEmpty(currentPassword) ||
                !await repo.KiemTraMatKhauHienTaiAsync(session.AuthenticatedUserId.Value, currentPassword, token).ConfigureAwait(false))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = string.IsNullOrEmpty(currentPassword) ? ErrorCodes.InvalidInput : ErrorCodes.AuthFailed,
                    Message = string.IsNullOrEmpty(currentPassword) ? "Enter your current password before changing the avatar." : "Current password is incorrect."
                };
            }

            byte[] data;
            try { data = Convert.FromBase64String(req.AvatarBase64 ?? ""); }
            catch (FormatException)
            {
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Invalid avatar data." };
            }

            bool isJpeg = data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8;
            bool isPng = data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47;
            if (data.Length == 0 || data.Length > MaxAvatarBytes || (!isJpeg && !isPng))
            {
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Avatar must be a PNG/JPEG up to 40KB." };
            }

            bool ok = await repo.CapNhatAvatarDuLieuAsync(session.AuthenticatedUserId.Value, data, token).ConfigureAwait(false);
            return new ResponsePacket
            {
                Success = ok,
                Code = ok ? ErrorCodes.Ok : ErrorCodes.AuthFailed,
                Message = ok ? "Avatar updated." : "User not found."
            };
        }

        private static async Task<ResponsePacket> HandleGetAvatarAsync(
            ClientSession session,
            RequestPacket request,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            int requesterId = session.AuthenticatedUserId.Value;
            int targetId = request.UserId ?? requesterId;
            if (targetId != requesterId && !TcpGameRoomRegistry.AreRoommates(requesterId, targetId))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.Unauthorized,
                    Message = "Player avatars are available only to members of the same room."
                };
            }

            byte[]? data = await repo.LayAvatarDuLieuAsync(targetId, token).ConfigureAwait(false);
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = data == null ? "No avatar." : "OK",
                AvatarBase64 = data == null ? "" : Convert.ToBase64String(data)
            };
        }

        private static async Task<ResponsePacket> InvResp(
            ClientSession session, NguoiDungRepository repo, CancellationToken token,
            bool ok, string code, string msg)
        {
            InventoryDto inv = await repo.LayKhoAsync(session.AuthenticatedUserId!.Value, token).ConfigureAwait(false);
            return new ResponsePacket { Success = ok, Code = code, Message = msg, Inventory = inv };
        }

        private static async Task<ResponsePacket> HandleJoinRoomAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string mode = string.IsNullOrWhiteSpace(req.Mode) ? "single" : req.Mode.Trim();
            string roomId = (req.RoomId ?? string.Empty).Trim();

            UserInfoDto? user = await repo.LayThongTinTheoIdAsync(session.AuthenticatedUserId.Value, token)
                .ConfigureAwait(false);
            if (user == null)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.AuthFailed,
                    Message = "User not found."
                };
            }

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = "Room ready.",
                Mode = mode,
                RoomId = roomId,
                User = user
            };
        }

        private static async Task<ResponsePacket> HandleChangeAvatarAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue) return Unauth();

            string? avatarPath = req.AvatarPath?.Trim();
            if (avatarPath != null && avatarPath.Length > 260)
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Avatar path is too long."
                };
            }

            var result = await repo.CapNhatAvatarAsync(session.AuthenticatedUserId.Value, avatarPath, token)
                .ConfigureAwait(false);

            return new ResponsePacket
            {
                Success = result.Success,
                Code = result.Code,
                Message = result.Message,
                User = result.User
            };
        }

        private static async Task<ResponsePacket> HandleResetPasswordAsync(
            RequestPacket req,
            NguoiDungRepository repo,
            ServerStateRepository state,
            CancellationToken token)
        {
            string username = (req.Username ?? string.Empty).Trim();
            string email = (req.Email ?? string.Empty).Trim();
            string newPassword = req.Password ?? string.Empty;

            if (!UsernameRegex.IsMatch(username) ||
                !AccountInputValidation.IsValidEmail(email) ||
                !AccountInputValidation.IsValidPassword(newPassword))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Invalid recovery information or password format."
                };
            }

            string key = $"reset|{username}|{email.ToLowerInvariant()}";
            if (!await state.VerifyAndConsumeCodeAsync(key, req.VerificationCode, token).ConfigureAwait(false))
                return new ResponsePacket { Success = false, Code = ErrorCodes.AuthFailed, Message = "Verification code is invalid or expired." };

            var result = await repo.DoiMatKhauAsync(username, email, newPassword, token).ConfigureAwait(false);
            if (result.Success)
            {
                UserInfoDto? user = await repo.LayThongTinAsync(username, token).ConfigureAwait(false);
                if (user != null)
                {
                    TcpGameRoomRegistry.CloseRoomStateSubscriptions(user.UserId);
                    foreach (ClientSession active in ActiveSessions.Values.Where(s => s.AuthenticatedUserId == user.UserId))
                    {
                        active.AuthenticatedUserId = null;
                        active.AuthenticatedUsername = null;
                        active.AuthenticatedAvatarPath = null;
                        active.AuthToken = null;
                        try { active.Client.Close(); } catch { }
                    }
                }
            }
            return new ResponsePacket { Success = result.Success, Code = result.Code, Message = result.Message };
        }

        private static async Task<ResponsePacket> HandleUpdateAccountSettingsAsync(
            ClientSession session,
            RequestPacket req,
            NguoiDungRepository repo,
            CancellationToken token)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return Unauth();

            string currentPassword = req.CurrentPassword ?? string.Empty;
            string newPassword = req.NewPassword ?? string.Empty;
            string? email = req.Email?.Trim();
            bool updatePassword = !string.IsNullOrEmpty(newPassword);
            bool updateEmail = email != null;

            if (string.IsNullOrEmpty(currentPassword) ||
                currentPassword.Length > AccountInputValidation.MaxPasswordLength ||
                (updatePassword && !AccountInputValidation.IsValidPassword(newPassword)) ||
                (updateEmail && !AccountInputValidation.IsValidEmail(email!)) ||
                (!updatePassword && !updateEmail))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "Enter your current password and at least one valid account change."
                };
            }

            if (updatePassword && string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
            {
                return new ResponsePacket
                {
                    Success = false,
                    Code = ErrorCodes.InvalidInput,
                    Message = "New password must be different from the current password."
                };
            }

            string? replacementToken = updatePassword
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
                : null;
            DateTime? replacementTokenExpiresAt = replacementToken == null
                ? null
                : DateTime.UtcNow.AddHours(6);

            var result = await repo.CapNhatCaiDatAsync(
                session.AuthenticatedUserId.Value,
                currentPassword,
                updatePassword ? newPassword : null,
                email,
                replacementToken,
                replacementTokenExpiresAt,
                token).ConfigureAwait(false);
            if (!result.Success)
                return new ResponsePacket { Success = false, Code = result.Code, Message = result.Message };

            if (replacementToken != null)
            {
                session.AuthToken = replacementToken;
                foreach (ClientSession active in ActiveSessions.Values
                    .Where(active => active != session && active.AuthenticatedUserId == session.AuthenticatedUserId))
                {
                    active.AuthenticatedUserId = null;
                    active.AuthenticatedUsername = null;
                    active.AuthToken = null;
                    try { active.Client.Close(); }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { }
                }
            }

            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Message = result.Message,
                User = result.User,
                Token = replacementToken
            };
        }

    }
}
