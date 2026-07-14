using System;

namespace KcpSyncCore.Networking
{
    public enum NetworkDirection : byte
    {
        ClientToServer = 0,
        ServerToClient = 1
    }

    /// <summary>Value snapshot of the transport counters. Reading it never allocates.</summary>
    public readonly struct NetworkStats
    {
        public readonly long PacketsSent;
        public readonly long PacketsDelivered;
        public readonly long PacketsDropped;
        public readonly long BytesSent;
        public readonly int QueuedPackets;
        public readonly int QueueHighWatermark;

        public NetworkStats(long packetsSent, long packetsDelivered, long packetsDropped, long bytesSent, int queuedPackets, int queueHighWatermark)
        {
            PacketsSent = packetsSent;
            PacketsDelivered = packetsDelivered;
            PacketsDropped = packetsDropped;
            BytesSent = bytesSent;
            QueuedPackets = queuedPackets;
            QueueHighWatermark = queueHighWatermark;
        }
    }

    /// <summary>
    /// Transport seam consumed by the synchronization core. A production kcp2k adapter can
    /// implement this contract while the deterministic simulator remains the test double.
    /// </summary>
    public interface ISyncTransport
    {
        NetworkStats Stats { get; }
        void Configure(int baseLatencyMs, int jitterMs, int lossPercent);
        void Advance(int milliseconds);
        bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload);
        bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length);
    }

    /// <summary>
    /// Preallocated, deterministic two-way datagram scheduler used by the synchronization lab.
    /// It models an unreliable UDP boundary. KcpLoopbackTransport supplies reliable input
    /// delivery through kcp2k, while snapshots remain sequenced and unreliable.
    /// </summary>
    public sealed class DeterministicNetworkSimulator : ISyncTransport
    {
        public const int MaxPacketSize = 512;
        public const int Capacity = 1024;

        private readonly byte[][] _payloads = new byte[Capacity][];
        private readonly ushort[] _lengths = new ushort[Capacity];
        private readonly long[] _deliveryTimesMs = new long[Capacity];
        private readonly NetworkDirection[] _directions = new NetworkDirection[Capacity];
        private readonly bool[] _occupied = new bool[Capacity];

        private long _nowMs;
        private readonly uint _initialRandomState;
        private uint _randomState;
        private int _queued;
        private int _highWatermark;
        private long _sent;
        private long _delivered;
        private long _dropped;
        private long _bytesSent;

        public int BaseLatencyMs { get; private set; }
        public int JitterMs { get; private set; }
        public int LossPercent { get; private set; }

        public NetworkStats Stats => new NetworkStats(_sent, _delivered, _dropped, _bytesSent, _queued, _highWatermark);

        public DeterministicNetworkSimulator(uint randomSeed = 0xC0FFEEu)
        {
            _initialRandomState = randomSeed == 0 ? 1u : randomSeed;
            _randomState = _initialRandomState;
            for (int i = 0; i < Capacity; i++)
            {
                _payloads[i] = new byte[MaxPacketSize];
            }

            Configure(105, 38, 5);
        }

        public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
        {
            BaseLatencyMs = Clamp(baseLatencyMs, 0, 2000);
            JitterMs = Clamp(jitterMs, 0, 1000);
            LossPercent = Clamp(lossPercent, 0, 100);
        }

        public void Advance(int milliseconds)
        {
            if (milliseconds > 0)
            {
                _nowMs += milliseconds;
            }
        }

        public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
        {
            if (payload.Length <= 0 || payload.Length > MaxPacketSize)
            {
                return false;
            }

            _sent++;
            _bytesSent += payload.Length;
            if ((int)(NextRandom() % 100u) < LossPercent)
            {
                _dropped++;
                return false;
            }

            int slot = FindFreeSlot();
            if (slot < 0)
            {
                _dropped++;
                return false;
            }

            int jitter = JitterMs == 0 ? 0 : (int)(NextRandom() % (uint)(JitterMs * 2 + 1)) - JitterMs;
            int delay = System.Math.Max(0, BaseLatencyMs + jitter);
            payload.CopyTo(_payloads[slot]);
            _lengths[slot] = (ushort)payload.Length;
            _deliveryTimesMs[slot] = _nowMs + delay;
            _directions[slot] = direction;
            _occupied[slot] = true;
            _queued++;
            if (_queued > _highWatermark)
            {
                _highWatermark = _queued;
            }

            return true;
        }

        public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
        {
            int selected = -1;
            long earliest = long.MaxValue;
            for (int i = 0; i < Capacity; i++)
            {
                if (!_occupied[i] || _directions[i] != direction || _deliveryTimesMs[i] > _nowMs)
                {
                    continue;
                }

                if (_deliveryTimesMs[i] < earliest)
                {
                    earliest = _deliveryTimesMs[i];
                    selected = i;
                }
            }

            if (selected < 0)
            {
                length = 0;
                return false;
            }

            length = _lengths[selected];
            if (destination.Length < length)
            {
                // 调用方缓冲不足意味着该数据报无法被本端消费。若保留在槽中，它会永久成为
                // “最早到期包”并阻塞同方向后续数据；因此显式丢弃并计入 dropped。
                _occupied[selected] = false;
                _lengths[selected] = 0;
                _queued--;
                _dropped++;
                length = 0;
                return false;
            }

            new ReadOnlySpan<byte>(_payloads[selected], 0, length).CopyTo(destination);
            _occupied[selected] = false;
            _lengths[selected] = 0;
            _queued--;
            _delivered++;
            return true;
        }

        public void Reset()
        {
            Array.Clear(_occupied, 0, _occupied.Length);
            Array.Clear(_lengths, 0, _lengths.Length);
            _nowMs = 0;
            _randomState = _initialRandomState;
            _queued = 0;
            _highWatermark = 0;
            _sent = 0;
            _delivered = 0;
            _dropped = 0;
            _bytesSent = 0;
        }

        private int FindFreeSlot()
        {
            for (int i = 0; i < Capacity; i++)
            {
                if (!_occupied[i])
                {
                    return i;
                }
            }

            return -1;
        }

        private uint NextRandom()
        {
            uint value = _randomState;
            value ^= value << 13;
            value ^= value >> 17;
            value ^= value << 5;
            _randomState = value;
            return value;
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return value < minimum ? minimum : value > maximum ? maximum : value;
        }
    }
}
