using System;
using kcp2k;

namespace KcpSyncCore.Networking
{
    /// <summary>
    /// 在确定性弱网数据报之上运行 kcp2k 低层状态机。
    /// 客户端输入走可靠 KCP；在链路恢复且会话持续推进的前提下，未确认输入会按序重传并交付。
    /// 服务端快照保留不可靠语义，
    /// 因为过期世界状态不应通过队头阻塞拖住更新鲜的快照。
    /// </summary>
    public sealed class KcpLoopbackTransport : ISyncTransport
    {
        private const uint ConversationId = 0x4B435031u; // "KCP1"
        // 同一条模拟 UDP 链路承载 KCP 段和裸快照，显式标签使解复用不依赖 C# 对象类型或内存布局。
        private const byte KcpDatagram = 0x4B;
        private const byte SnapshotDatagram = 0x53;
        private const int KcpMtu = 480;
        private const int SnapshotQueueCapacity = 64;

        private readonly DeterministicNetworkSimulator _wire;
        private readonly Kcp _clientKcp;
        private readonly Kcp _serverKcp;
        // kcp2k 回调中的 buffer 归协议栈所有；这里复制进稳定的预分配数组后才交给弱网层。
        private readonly byte[] _clientApplicationSend = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _serverApplicationReceive = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _rawReceive = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _clientKcpDatagram = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _serverKcpDatagram = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _snapshotDatagram = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        // 快照队列及每个 payload 槽都在构造期分配，运行时只复制字节并移动环形下标。
        private readonly byte[][] _snapshotQueue = new byte[SnapshotQueueCapacity][];
        private readonly ushort[] _snapshotLengths = new ushort[SnapshotQueueCapacity];
        private int _snapshotHead;
        private int _snapshotTail;
        private int _snapshotCount;
        private uint _timeMs;

        public NetworkStats Stats => _wire.Stats;

        public KcpLoopbackTransport(uint randomSeed = 0xC0FFEEu)
        {
            _wire = new DeterministicNetworkSimulator(randomSeed);
            for (int i = 0; i < SnapshotQueueCapacity; i++)
            {
                _snapshotQueue[i] = new byte[DeterministicNetworkSimulator.MaxPacketSize];
            }

            // 弱网会让未确认分段堆积。构造期预留池和队列容量，避免稍后重新分配。
            const int initialSegments = 64;
            const int initialQueueCapacity = 128;
            _clientKcp = new Kcp(ConversationId, OnClientKcpOutput, initialSegments, initialQueueCapacity);
            _serverKcp = new Kcp(ConversationId, OnServerKcpOutput, initialSegments, initialQueueCapacity);
            ConfigureKcp(_clientKcp);
            ConfigureKcp(_serverKcp);
            _clientKcp.Update(0);
            _serverKcp.Update(0);
        }

        public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
        {
            _wire.Configure(baseLatencyMs, jitterMs, lossPercent);
        }

        public void Advance(int milliseconds)
        {
            if (milliseconds < 0)
            {
                return;
            }

            // 先让数据报到期并输入双方状态机，再推进 KCP 时钟；ACK/重传同样经过模拟弱网。
            _timeMs += (uint)milliseconds;
            _wire.Advance(milliseconds);
            DrainWire();
            _clientKcp.Update(_timeMs);
            _serverKcp.Update(_timeMs);
        }

        public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
        {
            if (payload.Length <= 0 || payload.Length >= DeterministicNetworkSimulator.MaxPacketSize)
            {
                return false;
            }

            // 方向即可靠性策略：输入必须完整有序，快照只要求尽快到达最新一份。
            if (direction == NetworkDirection.ClientToServer)
            {
                payload.CopyTo(_clientApplicationSend);
                return _clientKcp.Send(_clientApplicationSend, 0, payload.Length) == 0;
            }

            _snapshotDatagram[0] = SnapshotDatagram;
            payload.CopyTo(new Span<byte>(_snapshotDatagram, 1, payload.Length));
            return _wire.Send(NetworkDirection.ServerToClient, new ReadOnlySpan<byte>(_snapshotDatagram, 0, payload.Length + 1));
        }

        public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
        {
            if (direction == NetworkDirection.ServerToClient)
            {
                return TryDequeueSnapshot(destination, out length);
            }

            int available = _serverKcp.PeekSize();
            if (available <= 0 || available > destination.Length || available > _serverApplicationReceive.Length)
            {
                length = 0;
                return false;
            }

            length = _serverKcp.Receive(_serverApplicationReceive, available);
            if (length <= 0)
            {
                length = 0;
                return false;
            }

            new ReadOnlySpan<byte>(_serverApplicationReceive, 0, length).CopyTo(destination);
            return true;
        }

        private static void ConfigureKcp(Kcp kcp)
        {
            // 小 MTU 限制单包上界；快速模式用更多 ACK/重传频率换取交互延迟，适合 3C 输入链路。
            kcp.SetMtu(KcpMtu);
            kcp.SetWindowSize(128, 128);
            kcp.SetNoDelay(1, 10, 2, true);
        }

        private void OnClientKcpOutput(byte[] buffer, int length)
        {
            if (length <= 0 || length + 1 > _clientKcpDatagram.Length)
            {
                return;
            }

            _clientKcpDatagram[0] = KcpDatagram;
            Buffer.BlockCopy(buffer, 0, _clientKcpDatagram, 1, length);
            _wire.Send(NetworkDirection.ClientToServer, new ReadOnlySpan<byte>(_clientKcpDatagram, 0, length + 1));
        }

        private void OnServerKcpOutput(byte[] buffer, int length)
        {
            if (length <= 0 || length + 1 > _serverKcpDatagram.Length)
            {
                return;
            }

            _serverKcpDatagram[0] = KcpDatagram;
            Buffer.BlockCopy(buffer, 0, _serverKcpDatagram, 1, length);
            _wire.Send(NetworkDirection.ServerToClient, new ReadOnlySpan<byte>(_serverKcpDatagram, 0, length + 1));
        }

        private void DrainWire()
        {
            // 服务端收到客户端 KCP 数据段；客户端方向还会承载 KCP ACK 与裸快照，两者由首字节隔离。
            while (_wire.TryReceive(NetworkDirection.ClientToServer, _rawReceive, out int length))
            {
                if (length > 1 && _rawReceive[0] == KcpDatagram)
                {
                    _serverKcp.Input(_rawReceive, 1, length - 1);
                }
            }

            while (_wire.TryReceive(NetworkDirection.ServerToClient, _rawReceive, out int length))
            {
                if (length <= 1)
                {
                    continue;
                }

                if (_rawReceive[0] == KcpDatagram)
                {
                    _clientKcp.Input(_rawReceive, 1, length - 1);
                }
                else if (_rawReceive[0] == SnapshotDatagram)
                {
                    EnqueueSnapshot(new ReadOnlySpan<byte>(_rawReceive, 1, length - 1));
                }
            }
        }

        private void EnqueueSnapshot(ReadOnlySpan<byte> payload)
        {
            // 队列满时丢最老、留最新：这不是可靠消息队列，而是面向实时表现的状态采样流。
            if (_snapshotCount == SnapshotQueueCapacity)
            {
                _snapshotHead = (_snapshotHead + 1) % SnapshotQueueCapacity;
                _snapshotCount--;
            }

            payload.CopyTo(_snapshotQueue[_snapshotTail]);
            _snapshotLengths[_snapshotTail] = (ushort)payload.Length;
            _snapshotTail = (_snapshotTail + 1) % SnapshotQueueCapacity;
            _snapshotCount++;
        }

        private bool TryDequeueSnapshot(Span<byte> destination, out int length)
        {
            if (_snapshotCount == 0)
            {
                length = 0;
                return false;
            }

            length = _snapshotLengths[_snapshotHead];
            if (destination.Length < length)
            {
                length = 0;
                return false;
            }

            new ReadOnlySpan<byte>(_snapshotQueue[_snapshotHead], 0, length).CopyTo(destination);
            _snapshotLengths[_snapshotHead] = 0;
            _snapshotHead = (_snapshotHead + 1) % SnapshotQueueCapacity;
            _snapshotCount--;
            return true;
        }
    }
}
