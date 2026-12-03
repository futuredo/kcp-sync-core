using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 同进程演示编排器。它只负责共享传输时钟和固定的角色执行顺序，客户端预测与权威服务端
    /// 的状态分别封装在独立会话中。这样既保留原有 Demo API，也避免任一角色直接访问对方内部状态。
    /// </summary>
    public sealed class SyncSession : IClientSyncSession
    {
        private const uint AllocationWarmupTicks = 90u;

        private readonly ISyncTransport _transport;
        private readonly PredictionClientSession _client;
        private readonly AuthorityServerSession _server;
        private readonly FixedRateNetworkClock _networkClock = new FixedRateNetworkClock();
        private long _coreAllocatedBytesLastTick;

        public bool PredictionEnabled
        {
            get => _client.PredictionEnabled;
            set => _client.PredictionEnabled = value;
        }

        public uint LocalTick => _client.LocalTick;
        public uint ServerWorldTick => _server.ServerWorldTick;
        public uint ObservedServerWorldTick => _client.ObservedServerWorldTick;
        public uint ServerAckTick => _client.ServerAckTick;
        public EntityState PredictedState => _client.PredictedState;
        public EntityState RawInterpolatedState => _client.RawInterpolatedState;
        public EntityState AuthoritativeState => _client.AuthoritativeState;
        public FpVector2 TargetPosition => _client.TargetPosition;
        public int CorrectionCount => _client.CorrectionCount;
        // Demo 也必须遵守真实进程边界：命中结果只能在服务端快照穿过网络后对客户端可见。
        public int HitCount => _client.ObservedHitCount;
        public uint LastHitTick => _client.ObservedLastHitTick;
        public Fp LastCorrectionError => _client.LastCorrectionError;
        public long CoreAllocatedBytesLastTick => _coreAllocatedBytesLastTick;
        public NetworkStats Stats => _transport.Stats;
        public Fp PlaybackSpeed => _client.PlaybackSpeed;
        public uint SnapshotPlaybackTick => _client.SnapshotPlaybackTick;
        public Fp SnapshotBufferDepth => _client.SnapshotBufferDepth;
        public int ClientHistoryOverflowCount => _client.ClientHistoryOverflowCount;
        public int ServerInputOverflowCount => _server.ServerInputOverflowCount;
        public long InputFramesResent => _client.InputFramesResent;

        public SyncSession()
            : this(new KcpLoopbackTransport())
        {
        }

        public SyncSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _client = new PredictionClientSession(_transport);
            _server = new AuthorityServerSession(_transport);
        }

        public void ConfigureNetwork(int latencyMs, int jitterMs, int lossPercent)
        {
            _transport.Configure(latencyMs, jitterMs, lossPercent);
        }

        public void InjectAuthorityCorrection(FpVector2 correction)
        {
            _server.InjectAuthorityCorrection(correction);
        }

        public void Step(in PlayerInput sampledInput)
        {
            // 分配采样只覆盖同步核心本身；预热阶段忽略 JIT/库初始化的一次性噪声。
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

            // 共享传输在每个逻辑 Tick 只推进一次，角色顺序与真实网络流水线一致：
            // 客户端预测并发包 -> 服务端收包/模拟/发快照 -> 客户端收快照并校正表现。
            AdvanceTransportClock();
            _client.PredictAndSend(in sampledInput);
            _server.Step();
            _client.ReceiveAndAdvancePresentation();

            long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
            _coreAllocatedBytesLastTick = _client.LocalTick > AllocationWarmupTicks
                ? allocatedAfter - allocatedBefore
                : 0L;
        }

        private void AdvanceTransportClock()
        {
            _transport.Advance(_networkClock.NextElapsedMilliseconds());
        }
    }
}
