using System;
using System.Buffers.Binary;

namespace KcpSyncCore.Networking
{
    /// <summary>UDP 外层数据报类型；类型值是 wire contract 的一部分。</summary>
    public enum UdpWireKind : byte
    {
        Hello = 1,
        Welcome = 2,
        Heartbeat = 3,
        KcpSegment = 4,
        Snapshot = 5,
        Disconnect = 6
    }

    /// <summary>
    /// 已校验的 UDP 外层头。PayloadLength 仅描述紧随固定头部之后的有效载荷长度。
    /// </summary>
    public readonly struct UdpWireHeader
    {
        public readonly UdpWireKind Kind;
        public readonly ulong SessionId;
        public readonly uint Epoch;
        public readonly ushort PayloadLength;

        public UdpWireHeader(UdpWireKind kind, ulong sessionId, uint epoch, ushort payloadLength)
        {
            Kind = kind;
            SessionId = sessionId;
            Epoch = epoch;
            PayloadLength = payloadLength;
        }
    }

    /// <summary>
    /// 显式小端、固定 24 字节头的 UDP 外层协议。
    /// 编解码只操作调用方提供的 Span，不创建临时包对象或托管数组。
    /// </summary>
    public static class UdpWireCodec
    {
        public const int HeaderSize = 24;
        public const int MaxDatagramSize = 576;
        public const byte Version = 1;

        // Little-endian bytes: 'K', 'S', 'Y', 'N'.
        private const uint Magic = 0x4E59534Bu;

        public static int Write(
            Span<byte> destination,
            UdpWireKind kind,
            ulong sessionId,
            uint epoch,
            ReadOnlySpan<byte> payload)
        {
            int required = HeaderSize + payload.Length;
            if (!IsKnownKind(kind) ||
                payload.Length > MaxDatagramSize - HeaderSize ||
                destination.Length < required)
            {
                return 0;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), Magic);
            destination[4] = Version;
            destination[5] = (byte)kind;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), HeaderSize);
            BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(8, 8), sessionId);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(16, 4), epoch);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(20, 2), (ushort)payload.Length);
            // 保留字段必须写零；读取端严格拒绝非零值，避免双方对未来扩展产生不同解释。
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(22, 2), 0);
            payload.CopyTo(destination.Slice(HeaderSize, payload.Length));
            return required;
        }

        public static bool TryRead(
            ReadOnlySpan<byte> source,
            out UdpWireHeader header,
            out ReadOnlySpan<byte> payload)
        {
            header = default;
            payload = default;
            if (source.Length < HeaderSize || source.Length > MaxDatagramSize)
            {
                return false;
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(0, 4));
            byte version = source[4];
            UdpWireKind kind = (UdpWireKind)source[5];
            ushort encodedHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(6, 2));
            ulong sessionId = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(8, 8));
            uint epoch = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(16, 4));
            ushort payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(20, 2));
            ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(22, 2));

            // 要求长度精确相等，同时拒绝截断包和尾随数据；任何扩展都必须显式提升版本。
            if (magic != Magic ||
                version != Version ||
                !IsKnownKind(kind) ||
                encodedHeaderSize != HeaderSize ||
                reserved != 0 ||
                payloadLength > MaxDatagramSize - HeaderSize ||
                source.Length != HeaderSize + payloadLength)
            {
                return false;
            }

            header = new UdpWireHeader(kind, sessionId, epoch, payloadLength);
            payload = source.Slice(HeaderSize, payloadLength);
            return true;
        }

        private static bool IsKnownKind(UdpWireKind kind)
        {
            byte value = (byte)kind;
            return value >= (byte)UdpWireKind.Hello && value <= (byte)UdpWireKind.Disconnect;
        }
    }
}
