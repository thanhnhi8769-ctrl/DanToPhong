using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public sealed class NetClient : MonoBehaviour
{
    private static NetClient instance;

    private readonly ConcurrentQueue<string> inbound = new ConcurrentQueue<string>();
    private readonly ConcurrentQueue<string> roomInbound = new ConcurrentQueue<string>();
    private readonly ConcurrentQueue<string> errors = new ConcurrentQueue<string>();
    private readonly ConcurrentQueue<Resp> snapshots = new ConcurrentQueue<Resp>();
    private readonly ConcurrentQueue<Resp> events = new ConcurrentQueue<Resp>();
    private readonly ConcurrentQueue<Resp> roomEvents = new ConcurrentQueue<Resp>();
    private TcpStateChannel channel;
    private TcpStateChannel roomChannel;
    private long lastGameplayEventId;
    private long lastRoomEventId;
    private string eventRoomId;

    public static NetClient GetOrCreate()
    {
        if (instance != null)
            return instance;

        GameObject clientObject = new GameObject("NetClient");
        DontDestroyOnLoad(clientObject);
        return clientObject.AddComponent<NetClient>();
    }

    public bool IsGameplayStreamConnected => channel != null && channel.IsConnected;
    public bool IsRoomStreamConnected => roomChannel != null && roomChannel.IsConnected;

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        channel = new TcpStateChannel(inbound, errors, "GAME_STREAM");
    }

    private void Update()
    {
        ProcessInbound(inbound, channel, false);
        ProcessInbound(roomInbound, roomChannel, true);

        while (errors.TryDequeue(out string error))
            Debug.LogWarning("[NetClient] " + error);

        channel?.CheckHeartbeatTimeout();
        roomChannel?.CheckHeartbeatTimeout();
    }

    private void ProcessInbound(ConcurrentQueue<string> queue, TcpStateChannel source, bool isRoomStream)
    {
        while (queue.TryDequeue(out string packetJson))
        {
            Resp packet;
            try
            {
                packet = JsonUtility.FromJson<Resp>(packetJson);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NetClient] Invalid server packet: " + ex.GetType().Name);
                continue;
            }

            if (packet == null)
            {
                Debug.LogWarning("[NetClient] Server returned an empty packet.");
                continue;
            }

            if (packet.command == "PING" && packet.message == "PONG")
            {
                source?.MarkPongReceived();
            }
            else if (!isRoomStream && (packet.command == "GAME_SNAPSHOT" || packet.@event == "GAME_SNAPSHOT"))
            {
                EnqueueBounded(snapshots, packet, 8);
            }
            else if (!string.IsNullOrEmpty(packet.@event) || packet.command == "GAME_EVENT")
            {
                if (packet.gameEvent == null)
                {
                    (isRoomStream ? roomEvents : events).Enqueue(packet);
                }
                else if (isRoomStream)
                {
                    if (packet.gameEvent.eventId > lastRoomEventId)
                    {
                        lastRoomEventId = packet.gameEvent.eventId;
                        roomEvents.Enqueue(packet);
                    }
                }
                else
                {
                    if (packet.gameEvent.eventId > lastGameplayEventId)
                    {
                        lastGameplayEventId = packet.gameEvent.eventId;
                        events.Enqueue(packet);
                    }
                }
            }
            else
            {
                Debug.LogWarning("[NetClient] Unexpected gameplay packet: " + packet.command);
            }
        }
    }

    public Task StartReceivingAsync()
    {
        if (channel == null)
            channel = new TcpStateChannel(inbound, errors, "GAME_STREAM");
        ResetRoomEventCursorIfNeeded();
        return channel.StartReceivingAsync();
    }

    public Task StartRoomStreamAsync()
    {
        if (roomChannel == null)
            roomChannel = new TcpStateChannel(roomInbound, errors, "ROOM_STREAM");
        ResetRoomEventCursorIfNeeded();
        return roomChannel.StartReceivingAsync();
    }

    private void ResetRoomEventCursorIfNeeded()
    {
        if (!string.Equals(eventRoomId, LauncherArgs.Room, StringComparison.OrdinalIgnoreCase))
        {
            eventRoomId = LauncherArgs.Room;
            lastGameplayEventId = 0;
            lastRoomEventId = 0;
        }
    }


    public Task<Resp> SendEventAsync(Req gameEvent) => ServerClient.CallAsync(gameEvent);

    public bool TryDequeueSnapshot(out Resp snapshot) => snapshots.TryDequeue(out snapshot);

    public bool TryDequeueEvent(out Resp gameEvent) => events.TryDequeue(out gameEvent);

    public bool TryDequeueRoomEvent(out Resp roomEvent) => roomEvents.TryDequeue(out roomEvent);

    public bool TryDequeueError(out string error) => errors.TryDequeue(out error);
    public void ResetEventCursors() { lastGameplayEventId = 0; lastRoomEventId = 0; }

    public void CloseGameplayStream()
    {
        channel?.Close();
        channel = new TcpStateChannel(inbound, errors, "GAME_STREAM");
        while (inbound.TryDequeue(out _)) { }
        while (snapshots.TryDequeue(out _)) { }
        while (events.TryDequeue(out _)) { }
    }

    public void CloseRoomStream()
    {
        roomChannel?.Close();
        roomChannel = null;
        while (roomInbound.TryDequeue(out _)) { }
        while (roomEvents.TryDequeue(out _)) { }
    }

    private void OnDestroy()
    {
        if (instance != this)
            return;

        channel?.Close();
        roomChannel?.Close();
        instance = null;
    }

    private static void EnqueueBounded(ConcurrentQueue<Resp> queue, Resp packet, int capacity)
    {
        while (queue.Count >= capacity)
            queue.TryDequeue(out _);
        queue.Enqueue(packet);
    }

    private sealed class TcpStateChannel
    {
        private const int MaxPacketBytes = 64 * 1024;
        private const int TimeoutMilliseconds = 8000;
        private const long HeartbeatTimeoutMs = 10000;
        private readonly ConcurrentQueue<string> inbound;
        private readonly ConcurrentQueue<string> errors;
        private readonly string streamCommand;
        private readonly SemaphoreSlim connectGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private TcpClient client;
        private Stream stream;
        private int started;
        private int generation;
        private long lastPongAtMs;

        public TcpStateChannel(ConcurrentQueue<string> inbound, ConcurrentQueue<string> errors, string streamCommand)
        {
            this.inbound = inbound;
            this.errors = errors;
            this.streamCommand = streamCommand;
        }

        public bool IsConnected => Volatile.Read(ref stream) != null && Volatile.Read(ref client)?.Connected == true;

        public async Task StartReceivingAsync()
        {
            await connectGate.WaitAsync();
            try
            {
                if (IsConnected)
                    return;
                if (Interlocked.Exchange(ref started, 1) == 1)
                    throw new InvalidOperationException("Gameplay stream is already starting.");

                CloseConnection();
                await ConnectAndSubscribeAsync(stop.Token);
                lastPongAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                int currentGeneration = Interlocked.Increment(ref generation);
                _ = Task.Run(() => ReceiveLoopAsync(stop.Token, currentGeneration));
                _ = Task.Run(() => HeartbeatLoopAsync(stop.Token, currentGeneration));
            }
            catch
            {
                Interlocked.Exchange(ref started, 0);
                CloseConnection();
                throw;
            }
            finally
            {
                connectGate.Release();
            }
        }

        private async Task ConnectAndSubscribeAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(LauncherArgs.Host) ||
                LauncherArgs.Port < 1 || LauncherArgs.Port > 65535 ||
                string.IsNullOrWhiteSpace(LauncherArgs.Token))
                throw new InvalidOperationException("Launcher connection arguments are missing or invalid.");

            var newClient = new TcpClient { NoDelay = true };
            client = newClient;
            Stream newStream = null;
            try
            {
                Task connect = newClient.ConnectAsync(LauncherArgs.Host, LauncherArgs.Port);
                await AwaitWithTimeoutAsync(connect, token, "Gameplay stream connection timeout.");
                token.ThrowIfCancellationRequested();
                newStream = newClient.GetStream();

                if (LauncherArgs.UseTls)
                {
                    var ssl = new System.Net.Security.SslStream(
                        newStream, leaveInnerStreamOpen: false, ServerClient.ValidateServerCertificate);
                    try
                    {
                        await AwaitWithTimeoutAsync(
                            ssl.AuthenticateAsClientAsync(LauncherArgs.Host), token,
                            "Gameplay stream TLS handshake timeout.");
                        token.ThrowIfCancellationRequested();
                        newStream = ssl;
                    }
                    catch
                    {
                        ssl.Dispose();
                        throw;
                    }
                }

                stream = newStream;
                await SendRequestAsync(new Req { command = "XACTHUCTOKEN", token = LauncherArgs.Token }, token);
                Resp authenticated = await ReceiveResponseAsync(token);
                if (authenticated == null || !authenticated.success)
                    throw new InvalidOperationException("Gameplay stream token validation failed.");

                if (streamCommand == "GAME_STREAM" && !string.IsNullOrWhiteSpace(LauncherArgs.Room))
                {
                    try
                    {
                        Resp resumed = await ServerClient.CallAsync(new Req
                        {
                            command = "GAME_RECONNECT",
                            roomId = LauncherArgs.Room
                        });
                        if (resumed == null || !resumed.success)
                            Debug.LogWarning("[NetClient] GAME_RECONNECT not accepted; continuing stream subscription.");
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[NetClient] GAME_RECONNECT error: " + ex.Message);
                    }
                }

                await SendRequestAsync(new Req { command = streamCommand, roomId = LauncherArgs.Room }, token);
                Resp subscribed = await ReceiveResponseAsync(token);
                if (subscribed == null || !subscribed.success || subscribed.command != streamCommand)
                    throw new InvalidOperationException("Server rejected the " + streamCommand + " subscription.");
            }
            catch
            {
                try { newStream?.Dispose(); } catch { }
                try { newClient.Close(); } catch { }
                try { newClient.Dispose(); } catch { }
                if (ReferenceEquals(client, newClient)) client = null;
                if (ReferenceEquals(stream, newStream)) stream = null;
                throw;
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken token, int currentGeneration)
        {
            try
            {
                while (!token.IsCancellationRequested &&
                       currentGeneration == Volatile.Read(ref generation))
                {
                    string packet = await ReceiveRawAsync(token).ConfigureAwait(false);
                    if (packet == null)
                        throw new EndOfStreamException("Gameplay stream closed by the server.");
                    inbound.Enqueue(packet);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested &&
                    Interlocked.CompareExchange(ref generation, currentGeneration + 1, currentGeneration) == currentGeneration)
                {
                    errors.Enqueue(streamCommand + " interrupted: " + ex.GetType().Name);
                    Interlocked.Exchange(ref started, 0);
                    CloseConnection();
                }
            }
        }

        private async Task HeartbeatLoopAsync(CancellationToken token, int currentGeneration)
        {
            try
            {
                while (!token.IsCancellationRequested &&
                       currentGeneration == Volatile.Read(ref generation) &&
                       IsConnected)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                    if (!IsConnected)
                        return;
                    long sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string json = "{\"command\":\"PING\",\"clientTimestampMs\":" + sentAt + "}";
                    await SendJsonAsync(json, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested &&
                    Interlocked.CompareExchange(ref generation, currentGeneration + 1, currentGeneration) == currentGeneration)
                {
                    errors.Enqueue(streamCommand + " heartbeat failed: " + ex.GetType().Name);
                    Interlocked.Exchange(ref started, 0);
                    CloseConnection();
                }
            }
        }

        public void MarkPongReceived() =>
            Interlocked.Exchange(ref lastPongAtMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        public void CheckHeartbeatTimeout()
        {
            long lastPong = Interlocked.Read(ref lastPongAtMs);
            if (IsConnected && lastPong > 0 &&
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - lastPong >= HeartbeatTimeoutMs)
            {
                int currentGeneration = Volatile.Read(ref generation);
                if (Interlocked.CompareExchange(ref generation, currentGeneration + 1, currentGeneration) == currentGeneration)
                {
                    errors.Enqueue(streamCommand + " missed PONG responses.");
                    Interlocked.Exchange(ref started, 0);
                    CloseConnection();
                }
            }
        }

        private async Task SendRequestAsync(Req request, CancellationToken token)
        {
            string json = JsonUtility.ToJson(request);
            await SendJsonAsync(json, token);
        }

        private async Task SendJsonAsync(string json, CancellationToken token)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            if (body.Length <= 0 || body.Length > MaxPacketBytes)
                throw new InvalidDataException("Gameplay request exceeds the 64 KiB protocol limit.");

            byte[] frame = new byte[4 + body.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), body.Length);
            Buffer.BlockCopy(body, 0, frame, 4, body.Length);

            await sendGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Stream activeStream = Volatile.Read(ref stream);
                if (activeStream == null)
                    throw new IOException(streamCommand + " is not connected.");
                await activeStream.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
                await activeStream.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                sendGate.Release();
            }
        }

        private async Task<Resp> ReceiveResponseAsync(CancellationToken token)
        {
            string packet = await ReceiveRawAsync(token);
            return packet == null ? null : JsonUtility.FromJson<Resp>(packet);
        }

        private async Task<string> ReceiveRawAsync(CancellationToken token)
        {
            Stream activeStream = Volatile.Read(ref stream);
            if (activeStream == null)
                throw new IOException(streamCommand + " is not connected.");

            byte[] header = await ReadExactlyAsync(activeStream, 4, token);
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
            if (length <= 0 || length > MaxPacketBytes)
                throw new InvalidDataException("Gameplay response length is outside the 64 KiB protocol limit.");
            byte[] body = await ReadExactlyAsync(activeStream, length, token);
            return Encoding.UTF8.GetString(body);
        }

        private async Task<byte[]> ReadExactlyAsync(Stream stream, int length, CancellationToken token)
        {
            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = await stream.ReadAsync(buffer, offset, length - offset, token).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException(streamCommand + " ended during a frame.");
                offset += read;
            }
            return buffer;
        }

        private static async Task AwaitWithTimeoutAsync(Task task, CancellationToken token, string message)
        {
            token.ThrowIfCancellationRequested();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task delay = Task.Delay(TimeoutMilliseconds, timeout.Token);
                if (await Task.WhenAny(task, delay) != task)
                {
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException(message);
                }
                timeout.Cancel();
                await task;
            }
        }

        public void Close()
        {
            try { stop.Cancel(); } catch { }
            Interlocked.Increment(ref generation);
            CloseConnection();
        }

        private void CloseConnection()
        {
            Stream oldStream = Interlocked.Exchange(ref stream, null);
            TcpClient oldClient = Interlocked.Exchange(ref client, null);
            try { oldStream?.Dispose(); } catch { }
            try { oldClient?.Close(); } catch { }
            try { oldClient?.Dispose(); } catch { }
        }
    }
}