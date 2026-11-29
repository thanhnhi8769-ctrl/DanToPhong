using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace DanToPhong.Server
{
    public sealed class ClientSession
    {
        public string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
        public string RemoteEndPoint { get; init; } = "unknown";
        public IPAddress RemoteAddress { get; init; } = IPAddress.None;
        public TcpClient Client { get; init; } = null!;
        public int? AuthenticatedUserId { get; set; }
        public string? AuthenticatedUsername { get; set; }
        public string? AuthenticatedAvatarPath { get; set; }
        public string? AuthToken { get; set; }
        public uint? UdpSessionId { get; set; }
        public DateTime ConnectedAt { get; } = DateTime.Now;
        private long _lastActivityUtcTicks = DateTime.UtcNow.Ticks;
        public long LastActivityUtcTicks => Interlocked.Read(ref _lastActivityUtcTicks);
        public void MarkActivity() => Interlocked.Exchange(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
