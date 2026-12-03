using System;
using System.Buffers.Binary;
using KcpSyncCore.Math;

namespace KcpSyncCore.Protocol
{
    /// <summary>
    /// 显式、小端、定长字段协议。即使数据类型带 StructLayout，也不直接拍平托管结构体：
    /// 逐字段编码才能固定跨 Mono/IL2CPP/CPU 架构的字节序和布局；调用方持有 Span，热路径不创建包对象。
    /// </summary>
    public static class PacketCodec
    {
        // 修改字段顺序或尺寸必须同步提升协议版本；这些常量是线上格式的一部分，而非实现细节。
        private const byte ProtocolVersion = 2;
        private const byte InputPacketType = 0xA1;
        private const byte SnapshotPacketType = 0xB2;
        private const int PlayerInputSize = 9;
        private const int EntityStateSize = 32;
        private const int InputHeaderSize = 4;
        private const int SnapshotSize = 2 + 4 + 4 + 4 + EntityStateSize + 8 + 4 + 4;

        public static int WriteInputBatch(Span<byte> destination, ReadOnlySpan<PlayerInput> inputs)
        {
            if (inputs.Length <= 0 || inputs.Length > byte.MaxValue)
            {
                return 0;
            }

            int required = InputHeaderSize + inputs.Length * PlayerInputSize;
            if (destination.Length < required)
            {
                return 0;
            }

            destination[0] = InputPacketType;
            destination[1] = ProtocolVersion;
            destination[2] = (byte)inputs.Length;
            // 保留字节为后续标志位预留，同时保持当前头部固定为 4 字节。
            destination[3] = 0;
            int offset = InputHeaderSize;
            for (int i = 0; i < inputs.Length; i++)
            {
                WriteUInt32(destination, ref offset, inputs[i].Tick);
                WriteInt16(destination, ref offset, inputs[i].MoveX);
                WriteInt16(destination, ref offset, inputs[i].MoveY);
                destination[offset++] = inputs[i].Buttons;
            }

            return offset;
        }

        public static bool TryReadInputBatch(ReadOnlySpan<byte> source, Span<PlayerInput> destination, out int count)
        {
            count = 0;
            if (source.Length < InputHeaderSize || source[0] != InputPacketType || source[1] != ProtocolVersion)
            {
                return false;
            }

            int encodedCount = source[2];
            int required = InputHeaderSize + encodedCount * PlayerInputSize;
            // 要求长度精确相等，可同时拒绝截断包和尾随脏数据；目标容量不足也以 false 返回，不临时扩容。
            if (encodedCount <= 0 || encodedCount > destination.Length || source.Length != required)
            {
                return false;
            }

            int offset = InputHeaderSize;
            for (int i = 0; i < encodedCount; i++)
            {
                destination[i] = new PlayerInput(
                    ReadUInt32(source, ref offset),
                    ReadInt16(source, ref offset),
                    ReadInt16(source, ref offset),
                    source[offset++]);
            }

            count = encodedCount;
            return true;
        }

        public static int WriteSnapshot(Span<byte> destination, in WorldSnapshot snapshot)
        {
            if (destination.Length < SnapshotSize)
            {
                return 0;
            }

            int offset = 0;
            destination[offset++] = SnapshotPacketType;
            destination[offset++] = ProtocolVersion;
            WriteUInt32(destination, ref offset, snapshot.Sequence);
            WriteUInt32(destination, ref offset, snapshot.ServerWorldTick);
            WriteUInt32(destination, ref offset, snapshot.LastProcessedInputTick);
            WriteEntityState(destination, ref offset, in snapshot.Player);
            WriteFpVector2(destination, ref offset, snapshot.TargetPosition);
            WriteUInt32(destination, ref offset, snapshot.LastHitTick);
            WriteInt32(destination, ref offset, snapshot.HitCount);
            return offset;
        }

        public static bool TryReadSnapshot(ReadOnlySpan<byte> source, out WorldSnapshot snapshot)
        {
            snapshot = default;
            if (source.Length != SnapshotSize || source[0] != SnapshotPacketType || source[1] != ProtocolVersion)
            {
                return false;
            }

            int offset = 2;
            snapshot.Sequence = ReadUInt32(source, ref offset);
            snapshot.ServerWorldTick = ReadUInt32(source, ref offset);
            snapshot.LastProcessedInputTick = ReadUInt32(source, ref offset);
            snapshot.Player = ReadEntityState(source, ref offset);
            snapshot.TargetPosition = ReadFpVector2(source, ref offset);
            snapshot.LastHitTick = ReadUInt32(source, ref offset);
            snapshot.HitCount = ReadInt32(source, ref offset);
            return true;
        }

        private static void WriteEntityState(Span<byte> destination, ref int offset, in EntityState state)
        {
            // 定点数直接传输 Raw，避免在网络边界经历 float 往返而破坏逐位确定性。
            WriteFpVector2(destination, ref offset, state.Position);
            WriteFpVector2(destination, ref offset, state.Velocity);
            WriteInt32(destination, ref offset, state.Height.Raw);
            WriteInt32(destination, ref offset, state.VerticalVelocity.Raw);
            WriteInt32(destination, ref offset, state.Facing.Raw);
            WriteUInt32(destination, ref offset, state.Tick);
        }

        private static EntityState ReadEntityState(ReadOnlySpan<byte> source, ref int offset)
        {
            return new EntityState
            {
                Position = ReadFpVector2(source, ref offset),
                Velocity = ReadFpVector2(source, ref offset),
                Height = Fp.FromRaw(ReadInt32(source, ref offset)),
                VerticalVelocity = Fp.FromRaw(ReadInt32(source, ref offset)),
                Facing = Fp.FromRaw(ReadInt32(source, ref offset)),
                Tick = ReadUInt32(source, ref offset)
            };
        }

        private static void WriteFpVector2(Span<byte> destination, ref int offset, FpVector2 value)
        {
            WriteInt32(destination, ref offset, value.X.Raw);
            WriteInt32(destination, ref offset, value.Y.Raw);
        }

        private static FpVector2 ReadFpVector2(ReadOnlySpan<byte> source, ref int offset)
        {
            return new FpVector2(Fp.FromRaw(ReadInt32(source, ref offset)), Fp.FromRaw(ReadInt32(source, ref offset)));
        }

        private static void WriteInt16(Span<byte> destination, ref int offset, short value)
        {
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(offset, 2), value);
            offset += 2;
        }

        private static short ReadInt16(ReadOnlySpan<byte> source, ref int offset)
        {
            short value = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(offset, 2));
            offset += 2;
            return value;
        }

        private static void WriteInt32(Span<byte> destination, ref int offset, int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(offset, 4), value);
            offset += 4;
        }

        private static int ReadInt32(ReadOnlySpan<byte> source, ref int offset)
        {
            int value = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(offset, 4));
            offset += 4;
            return value;
        }

        private static void WriteUInt32(Span<byte> destination, ref int offset, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);
            offset += 4;
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> source, ref int offset)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(offset, 4));
            offset += 4;
            return value;
        }
    }
}
