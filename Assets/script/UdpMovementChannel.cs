using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DanToPhong.Protocol;

public sealed class UdpMovementChannel : IDisposable
{
    private const int MaxInboundPackets = 128;

    private readonly ConcurrentQueue<byte[]> inbound = new ConcurrentQueue<byte[]>();
    private UdpClient client;
    private IPEndPoint serverEndpoint;
    private CancellationTokenSource receiveCancellation;
    private TaskCompletionSource<bool> helloAcknowledged;
    private uint sessionId;
    private volatile bool closing;

    public bool IsReady { get; private set; }

    public async Task<bool> BindAsync(uint assignedSessionId, int port, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (assignedSessionId == 0 || port is < 1 or > 65535)
            throw new InvalidDataException("Server returned invalid UDP session configuration.");
        if (string.IsNullOrWhiteSpace(LauncherArgs.Host))
            throw new InvalidOperationException("Launcher host is missing.");

        IPAddress[] addresses = await Dns.GetHostAddressesAsync(LauncherArgs.Host);
        token.ThrowIfCancellationRequested();

        IPAddress address = null;
        if (addresses != null)
        {
            foreach (IPAddress candidate in addresses)
            {
                if (candidate.AddressFamily == AddressFamily.InterNetwork)
                {
                    address = candidate;
                    break;
                }
            }
            if (address == null && addresses.Length > 0)
                address = addresses[0];
        }
        if (address == null)
            throw new SocketException((int)SocketError.HostNotFound);

        CloseSocket();
        closing = false;
        sessionId = assignedSessionId;

        UdpClient newClient = null;
        CancellationTokenSource cts = null;
        try
        {
            newClient = new UdpClient(address.AddressFamily);
            client = newClient;
            serverEndpoint = new IPEndPoint(address, port);
            cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            receiveCancellation = cts;
            helloAcknowledged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            uint activeSessionId = sessionId;
            _ = Task.Run(() => ReceiveLoopAsync(newClient, activeSessionId, cts.Token));

            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            ushort helloSequence = 0;

            while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
            {
                byte[] hello = UdpStatePacket.CreateHello(activeSessionId, helloSequence++);
                await newClient.SendAsync(hello, hello.Length, serverEndpoint);

                Task delay = Task.Delay(TimeSpan.FromMilliseconds(200), token);
                Task completed = await Task.WhenAny(helloAcknowledged.Task, delay);
                if (completed == helloAcknowledged.Task &&
                    helloAcknowledged.Task.IsCompleted &&
                    !helloAcknowledged.Task.IsCanceled &&
                    !helloAcknowledged.Task.IsFaulted &&
                    helloAcknowledged.Task.Result)
                {
                    IsReady = true;
                    return true;
                }
            }

            token.ThrowIfCancellationRequested();
            CloseSocket();
            return false;
        }
        catch
        {
            CloseSocket();
            throw;
        }
    }

    public async Task SendStateAsync(
        ushort sequence,
        float x,
        float y,
        float z,
        float yaw,
        float speed,
        bool eliminated,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        UdpClient activeClient = client;
        IPEndPoint activeEndpoint = serverEndpoint;
        uint activeSessionId = sessionId;

        if (closing || !IsReady || activeClient == null || activeEndpoint == null || activeSessionId == 0)
            throw new InvalidOperationException("UDP state channel is not ready.");

        byte[] datagram = UdpStatePacket.CreateState(
            activeSessionId, sequence, x, y, z, yaw, speed, eliminated);
        await activeClient.SendAsync(datagram, datagram.Length, activeEndpoint);
        token.ThrowIfCancellationRequested();
    }

    public bool TryDequeuePacket(out byte[] packet) => inbound.TryDequeue(out packet);

    private async Task ReceiveLoopAsync(UdpClient activeClient, uint expectedSessionId, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && !closing)
            {
                UdpReceiveResult received = await activeClient.ReceiveAsync();
                if (token.IsCancellationRequested || closing)
                    return;

                if (!UdpStatePacket.TryParse(received.Buffer, out UdpStatePacket packet) ||
                    packet.SessionId != expectedSessionId)
                    continue;

                if (packet.Type == UdpPacketType.HelloAck)
                {
                    helloAcknowledged?.TrySetResult(true);
                }
                else if (packet.Type == UdpPacketType.PeerState)
                {
                    while (inbound.Count >= MaxInboundPackets)
                        inbound.TryDequeue(out _);
                    inbound.Enqueue(received.Buffer);
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose() => CloseSocket();

    private void CloseSocket()
    {
        closing = true;
        IsReady = false;

        CancellationTokenSource cts = receiveCancellation;
        receiveCancellation = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }

        UdpClient oldClient = client;
        client = null;
        serverEndpoint = null;
        if (oldClient != null)
        {
            try { oldClient.Close(); } catch { }
            try { oldClient.Dispose(); } catch { }
        }

        if (cts != null)
        {
            try { cts.Dispose(); } catch { }
        }

        helloAcknowledged?.TrySetCanceled();
        helloAcknowledged = null;
        sessionId = 0;

        while (inbound.TryDequeue(out _)) { }
    }
}