using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 独立 Dedicated Server 进程的固定 Tick Runner。它只拥有权威模拟和本端传输时钟，
    /// 不创建预测客户端，也不读取客户端表现状态。
    /// </summary>
    public sealed class DedicatedServerSession
    {
        private const uint AllocationWarmupTicks = 90u;

        private readonly ISyncTransport _transport;
        private readonly IUdpConnectionInfo _connectionInfo;
        private readonly FixedRateNetworkClock _networkClock = new FixedRateNetworkClock();
        private AuthorityServerSession _server;
        private ulong _activeSessionId;
        private uint _activeEpoch;
        private bool _hasActiveConnectionGeneration;
        private long _coreAllocatedBytesLastTick;

        public uint ServerWorldTick => _server.ServerWorldTick;
        public uint LastProcessedInputTick => _server.LastProcessedInputTick;
        public EntityState AuthoritativeState => _server.AuthoritativeState;
        public int HitCount => _server.HitCount;
        public uint LastHitTick => _server.LastHitTick;
        public int ServerInputOverflowCount => _server.ServerInputOverflowCount;

        /// <summary>
        /// 最近一次固定 Tick 在当前调用线程产生的字节数；前 90 Tick 作为构造/JIT/协议栈预热期返回 0。
        /// 样本包含本端传输推进、反序列化、权威模拟和快照发送，不统计传输后台线程。
        /// </summary>
        public long CoreAllocatedBytesLastTick => _coreAllocatedBytesLastTick;
        public NetworkStats Stats => _transport.Stats;

        public DedicatedServerSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _connectionInfo = transport as IUdpConnectionInfo;
            _server = new AuthorityServerSession(_transport);
        }

        public void ConfigureNetwork(int latencyMs, int jitterMs, int lossPercent)
        {
            _transport.Configure(latencyMs, jitterMs, lossPercent);
        }

        public void InjectCorrection(FpVector2 correction)
        {
            _server.InjectAuthorityCorrection(correction);
        }

        /// <summary>兼容同进程 facade 的术语；行为与 <see cref="InjectCorrection"/> 相同。</summary>
        public void InjectAuthorityCorrection(FpVector2 correction)
        {
            InjectCorrection(correction);
        }

        /// <summary>
        /// 推进一次服务端网络时钟，再接收输入、推进权威世界并按频率发送快照。
        /// 每个固定 Tick 对传输仅调用一次 Advance。
        /// </summary>
        public void Step()
        {
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

            _transport.Advance(_networkClock.NextElapsedMilliseconds());
            if (!PrepareConnectedServer())
            {
                CompleteAllocationSample(allocatedBefore);
                return;
            }

            _server.Step();

            CompleteAllocationSample(allocatedBefore);
        }

        private bool PrepareConnectedServer()
        {
            // 不暴露连接信息的回环/Spy 传输继续采用原有固定 Tick 行为。
            if (_connectionInfo == null)
            {
                return true;
            }

            if (_connectionInfo.State != UdpConnectionState.Connected)
            {
                return false;
            }

            ulong sessionId = _connectionInfo.SessionId;
            uint epoch = _connectionInfo.Epoch;
            if (!_hasActiveConnectionGeneration || sessionId != _activeSessionId || epoch != _activeEpoch)
            {
                // 服务端 ACK 与输入环形缓冲属于连接代际。重建后新客户端可从 Tick 1 开始，
                // 不会被旧会话的 LastProcessedInputTick 当作重复输入拒绝。
                _server = new AuthorityServerSession(_transport);
                _activeSessionId = sessionId;
                _activeEpoch = epoch;
                _hasActiveConnectionGeneration = true;
            }

            return true;
        }

        private void CompleteAllocationSample(long allocatedBefore)
        {
            long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
            _coreAllocatedBytesLastTick = _server.ServerWorldTick > AllocationWarmupTicks
                ? allocatedAfter - allocatedBefore
                : 0L;
        }
    }
}
