using System;
using System.Buffers.Binary;

namespace DanToPhong.Protocol
{
    public enum UdpPacketType : byte
    {
        Hello = 1,
        HelloAck = 2,
        State = 3,
        PeerState = 4
    }

    public readonly struct UdpStatePacket
    {
        public const int HeaderLength = 7;
        public const int StatePayloadLength = 21;
        public const int StatePacketLength = HeaderLength + StatePayloadLength;
        public const int PeerStatePacketLength = HeaderLength + 1 + StatePayloadLength + 4;
        public const int MaximumPacketLength = 64;

        private UdpStatePacket(
            UdpPacketType type,
            uint sessionId,
            ushort sequence,
            byte slot,
            float x,
            float y,
            float z,
            float yaw,
            float speed,
            bool eliminated,
            uint serverTimeMs)
        {
            Type = type;
            SessionId = sessionId;
            Sequence = sequence;
            Slot = slot;
            X = x;
            Y = y;
            Z = z;
            Yaw = yaw;
            Speed = speed;
            Eliminated = eliminated;
            ServerTimeMs = serverTimeMs;
        }

        public UdpPacketType Type { get; }
        public uint SessionId { get; }
        public ushort Sequence { get; }
        public byte Slot { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Yaw { get; }
        public float Speed { get; }
        public bool Eliminated { get; }
        public uint ServerTimeMs { get; }

        public static byte[] CreateHello(uint sessionId, ushort sequence) =>
            CreateHeader(UdpPacketType.Hello, sessionId, sequence);

        public static byte[] CreateHelloAck(uint sessionId, ushort sequence) =>
            CreateHeader(UdpPacketType.HelloAck, sessionId, sequence);

        public static byte[] CreateState(
            uint sessionId,
            ushort sequence,
            float x,
            float y,
            float z,
            float yaw,
            float speed,
            bool eliminated)
        {
            if (sessionId == 0)
                throw new ArgumentOutOfRangeException(nameof(sessionId));

            byte[] packet = new byte[StatePacketLength];
            WriteHeader(packet, UdpPacketType.State, sessionId, sequence);
            WriteState(packet.AsSpan(HeaderLength), x, y, z, yaw, speed, eliminated);
            return packet;
        }

        public static byte[] CreatePeerState(
            uint recipientSessionId,
            ushort sequence,
            byte slot,
            float x,
            float y,
            float z,
            float yaw,
            float speed,
            bool eliminated,
            uint serverTimeMs)
        {
            if (recipientSessionId == 0)
                throw new ArgumentOutOfRangeException(nameof(recipientSessionId));

            byte[] packet = new byte[PeerStatePacketLength];
            WriteHeader(packet, UdpPacketType.PeerState, recipientSessionId, sequence);
            packet[HeaderLength] = slot;
            WriteState(packet.AsSpan(HeaderLength + 1), x, y, z, yaw, speed, eliminated);
            BinaryPrimitives.WriteUInt32LittleEndian(
                packet.AsSpan(HeaderLength + 1 + StatePayloadLength, 4), serverTimeMs);
            return packet;
        }

        public static bool IsSequenceNewer(ushort candidate, ushort previous)
        {
            ushort delta = unchecked((ushort)(candidate - previous));
            return delta is > 0 and < 32768;
        }

        public static bool TryParse(ReadOnlySpan<byte> packet, out UdpStatePacket parsed)
        {
            parsed = default;
            if (packet.Length < HeaderLength || packet.Length > MaximumPacketLength)
                return false;

            UdpPacketType type = (UdpPacketType)packet[0];
            uint sessionId = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(1, 4));
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(5, 2));
            if (sessionId == 0)
                return false;

            if (type is UdpPacketType.Hello or UdpPacketType.HelloAck)
            {
                if (packet.Length != HeaderLength)
                    return false;
                parsed = new UdpStatePacket(type, sessionId, sequence, 0, 0, 0, 0, 0, 0, false, 0);
                return true;
            }

            if (type == UdpPacketType.State && packet.Length == StatePacketLength &&
                TryReadState(packet.Slice(HeaderLength), out float x, out float y, out float z,
                    out float yaw, out float speed, out bool eliminated))
            {
                parsed = new UdpStatePacket(type, sessionId, sequence, 0,
                    x, y, z, yaw, speed, eliminated, 0);
                return true;
            }

            if (type == UdpPacketType.PeerState && packet.Length == PeerStatePacketLength &&
                TryReadState(packet.Slice(HeaderLength + 1, StatePayloadLength),
                    out x, out y, out z, out yaw, out speed, out eliminated))
            {
                uint serverTimeMs = BinaryPrimitives.ReadUInt32LittleEndian(
                    packet.Slice(HeaderLength + 1 + StatePayloadLength, 4));
                parsed = new UdpStatePacket(type, sessionId, sequence, packet[HeaderLength],
                    x, y, z, yaw, speed, eliminated, serverTimeMs);
                return true;
            }

            return false;
        }

        private static byte[] CreateHeader(UdpPacketType type, uint sessionId, ushort sequence)
        {
            if (sessionId == 0)
                throw new ArgumentOutOfRangeException(nameof(sessionId));
            byte[] packet = new byte[HeaderLength];
            WriteHeader(packet, type, sessionId, sequence);
            return packet;
        }

        private static void WriteHeader(Span<byte> packet, UdpPacketType type, uint sessionId, ushort sequence)
        {
            packet[0] = (byte)type;
            BinaryPrimitives.WriteUInt32LittleEndian(packet.Slice(1, 4), sessionId);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(5, 2), sequence);
        }

        private static void WriteState(
            Span<byte> target,
            float x,
            float y,
            float z,
            float yaw,
            float speed,
            bool eliminated)
        {
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(0, 4), BitConverter.SingleToInt32Bits(x));
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(4, 4), BitConverter.SingleToInt32Bits(y));
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(8, 4), BitConverter.SingleToInt32Bits(z));
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(12, 4), BitConverter.SingleToInt32Bits(yaw));
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(16, 4), BitConverter.SingleToInt32Bits(speed));
            target[20] = eliminated ? (byte)1 : (byte)0;
        }

        private static bool TryReadState(
            ReadOnlySpan<byte> source,
            out float x,
            out float y,
            out float z,
            out float yaw,
            out float speed,
            out bool eliminated)
        {
            x = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(0, 4)));
            y = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(4, 4)));
            z = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(8, 4)));
            yaw = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(12, 4)));
            speed = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.Slice(16, 4)));
            eliminated = source[20] == 1;

            return source[20] <= 1 &&
                   float.IsFinite(x) &&
                   float.IsFinite(y) &&
                   float.IsFinite(z) &&
                   float.IsFinite(yaw) &&
                   float.IsFinite(speed);
        }
    }
}