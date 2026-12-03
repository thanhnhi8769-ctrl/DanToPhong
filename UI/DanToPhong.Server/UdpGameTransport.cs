using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DanToPhong.Protocol;

namespace DanToPhong.Server
{
    internal sealed class UdpGameTransport : IDisposable
    {
        private const int PacketsPerSecondLimit = 30;
        private readonly UdpClient _client;
        private readonly int _port;
        private readonly ConcurrentDictionary<uint, Binding> _bindings = new();
        private readonly object _sessionGate = new();
        private readonly Func<int, CancellationToken, Task> _awardWinner;

        public UdpGameTransport(IPAddress listenAddress, int port, Func<int, CancellationToken, Task> awardWinner)
        {
            _port = port;
            _awardWinner = awardWinner;
            _client = new UdpClient(new IPEndPoint(listenAddress, port));
        }

        public uint EnsureSession(ClientSession session)
        {
            lock (_sessionGate)
            {
                if (session.UdpSessionId is uint existing &&
                    _bindings.TryGetValue(existing, out Binding? existingBinding) &&
                    ReferenceEquals(existingBinding.Session, session))
                    return existing;

                RemoveSessionLocked(session);
                uint id;
                Span<byte> bytes = stackalloc byte[4];
                do
                {
                    RandomNumberGenerator.Fill(bytes);
                    id = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
                } while (id == 0 || _bindings.ContainsKey(id));

                if (!_bindings.TryAdd(id, new Binding(session)))
                    throw new InvalidOperationException("Could not allocate a unique UDP session ID.");
                session.UdpSessionId = id;
                return id;
            }
        }

        public ResponsePacket Bind(ClientSession session)
        {
            if (!session.AuthenticatedUserId.HasValue)
                return new ResponsePacket { Success = false, Code = ErrorCodes.Unauthorized, Message = "Session is not authenticated." };

            ResponsePacket state = TcpGameRoomRegistry.State(session.AuthenticatedUserId.Value);
            if (!state.Success || state.IsSpectator)
                return new ResponsePacket { Success = false, Code = ErrorCodes.InvalidInput, Message = "Join a racing room before binding a UDP channel." };

            uint id = EnsureSession(session);
            return new ResponsePacket
            {
                Success = true,
                Code = ErrorCodes.Ok,
                Command = Commands.GameUdpBind,
                Message = "UDP session allocated with room membership.",
                UdpPort = _port,
                UdpSessionId = id
            };
        }

        public async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult received = await _client.ReceiveAsync(token).ConfigureAwait(false);
                await ProcessDatagramAsync(received.Buffer, received.RemoteEndPoint, token).ConfigureAwait(false);
            }
        }

        private async Task ProcessDatagramAsync(byte[] datagram, IPEndPoint remote, CancellationToken token)
        {
            if (!UdpStatePacket.TryParse(datagram, out UdpStatePacket packet))
            {
                Console.WriteLine($"[UDP] unparsable datagram ({datagram.Length}B) from {remote}");
                return;
            }
            if (!_bindings.TryGetValue(packet.SessionId, out Binding? binding))
            {
                Console.WriteLine($"[UDP] unknown session {packet.SessionId} from {remote}");
                return;
            }
            if (!binding.Session.AuthenticatedUserId.HasValue || binding.Session.UdpSessionId != packet.SessionId)
            {
                Console.WriteLine($"[UDP] session {packet.SessionId} not authenticated");
                return;
            }
            if (!SameAddress(binding.Session.RemoteAddress, remote.Address))
            {
                Console.WriteLine($"[UDP] address mismatch: tcp={binding.Session.RemoteAddress} udp={remote.Address}");
                return;
            }
            if (!binding.AllowPacket(DateTime.UtcNow))
                return;

            if (packet.Type == UdpPacketType.Hello)
            {
                binding.Endpoint = remote;
                binding.HasSequence = false;   // client bắt tay lại = ván mới, reset sequence
                byte[] ack = UdpStatePacket.CreateHelloAck(packet.SessionId, packet.Sequence);
                await SendAsync(ack, remote, token).ConfigureAwait(false);
                return;
            }

            if (packet.Type != UdpPacketType.State || binding.Endpoint == null ||
                binding.HasSequence && !UdpStatePacket.IsSequenceNewer(packet.Sequence, binding.LastSequence))
                return;

            binding.Endpoint = remote;
            ResponsePacket state = TcpGameRoomRegistry.SubmitClientState(
                binding.Session.AuthenticatedUserId.Value,
                packet.Sequence,
                packet.X,
                packet.Y,
                packet.Z,
                packet.Yaw,
                packet.Speed,
                packet.Eliminated);
            if (!state.Success)
            {
                if (binding.LastFailure != state.Message)
                {
                    binding.LastFailure = state.Message;
                    Console.WriteLine($"[UDP] state rejected for user {binding.Session.AuthenticatedUserId}: {state.Message}");
                }
                return;
            }
            binding.LastFailure = null;

            binding.LastSequence = packet.Sequence;
            binding.HasSequence = true;
            if (state.GameFinished && state.WinnerUserId == binding.Session.AuthenticatedUserId)
                await _awardWinner(binding.Session.AuthenticatedUserId.Value, token).ConfigureAwait(false);

            await ForwardPeerStateAsync(binding, packet, state, token).ConfigureAwait(false);
        }

        private async Task ForwardPeerStateAsync(
            Binding sender,
            UdpStatePacket state,
            ResponsePacket roomState,
            CancellationToken token)
        {
            if (roomState.RoomPlayers == null || !sender.Session.AuthenticatedUserId.HasValue)
                return;

            uint serverTimeMs = unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            foreach (RoomPlayerDto player in roomState.RoomPlayers)
            {
                if (player.UserId == sender.Session.AuthenticatedUserId.Value)
                    continue;

                Binding? recipient = _bindings.Values.FirstOrDefault(candidate =>
                    candidate.Session.AuthenticatedUserId == player.UserId &&
                    candidate.Session.UdpSessionId.HasValue &&
                    candidate.Endpoint != null &&
                    !ReferenceEquals(candidate.Session, sender.Session));
                if (recipient?.Endpoint == null || recipient.Session.UdpSessionId is not uint recipientSessionId)
                    continue;

                byte[] peerPacket = UdpStatePacket.CreatePeerState(
                    recipientSessionId,
                    state.Sequence,
                    (byte)roomState.Slot,
                    state.X,
                    state.Y,
                    state.Z,
                    state.Yaw,
                    state.Speed,
                    state.Eliminated,
                    serverTimeMs);
                await SendAsync(peerPacket, recipient.Endpoint, token).ConfigureAwait(false);
            }
        }

        private async Task SendAsync(byte[] packet, IPEndPoint endpoint, CancellationToken token)
        {
            try
            {
                await _client.SendAsync(packet, packet.Length, endpoint).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            catch (SocketException ex)
            {
                Console.WriteLine("[UDP] Datagram send failed: " + ex.SocketErrorCode);
            }
        }

        public void RemoveSession(ClientSession session)
        {
            lock (_sessionGate)
                RemoveSessionLocked(session);
        }

        private void RemoveSessionLocked(ClientSession session)
        {
            if (session.UdpSessionId is uint id)
                _bindings.TryRemove(id, out _);
            session.UdpSessionId = null;
        }

        public void Dispose()
        {
            _client.Dispose();
            lock (_sessionGate)
            {
                foreach (Binding binding in _bindings.Values)
                    binding.Session.UdpSessionId = null;
                _bindings.Clear();
            }
        }

        private static bool SameAddress(IPAddress first, IPAddress second)
        {
            if (first.IsIPv4MappedToIPv6)
                first = first.MapToIPv4();
            if (second.IsIPv4MappedToIPv6)
                second = second.MapToIPv4();
            return first.Equals(second);
        }

        private sealed class Binding
        {
            private DateTime _rateWindowStart;
            private int _packetCount;

            public Binding(ClientSession session) => Session = session;
            public ClientSession Session { get; }
            public IPEndPoint? Endpoint { get; set; }
            public ushort LastSequence { get; set; }
            public bool HasSequence { get; set; }
            public string? LastFailure { get; set; }

            public bool AllowPacket(DateTime now)
            {
                if (_rateWindowStart == default || now - _rateWindowStart >= TimeSpan.FromSeconds(1))
                {
                    _rateWindowStart = now;
                    _packetCount = 0;
                }

                return ++_packetCount <= PacketsPerSecondLimit;
            }
        }
    }
}
