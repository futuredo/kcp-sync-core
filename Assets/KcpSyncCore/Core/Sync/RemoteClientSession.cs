using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 独立客户端进程的固定 Tick Runner。它拥有本端传输时钟和预测客户端角色，
    /// 但不包含任何服务端状态；权威状态、命中和 ACK 必须通过网络快照后才可见。
    /// </summary>
    public sealed class RemoteClientSession : IClientSyncSession
    {
        private const uint AllocationWarmupTicks = 90u;

        private readonly ISyncTransport _transport;
        private readonly IUdpConnectionInfo _connectionInfo;
        private readonly FixedRateNetworkClock _networkClock = new FixedRateNetworkClock();
        private PredictionClientSession _client;
        private ulong _activeSessionId;
        private uint _activeEpoch;
        private bool _hasActiveConnectionGeneration;
        private long _coreAllocatedBytesLastTick;

        public bool PredictionEnabled
        {
            get => _client.PredictionEnabled;
            set => _client.PredictionEnabled = value;
        }

        public uint LocalTick => _client.LocalTick;
        public uint ObservedServerWorldTick => _client.ObservedServerWorldTick;
        public uint ServerAckTick => _client.ServerAckTick;
        public EntityState PredictedState => _client.PredictedState;
        public EntityState RawInterpolatedState => _client.RawInterpolatedState;
        public EntityState AuthoritativeState => _client.AuthoritativeState;
        public FpVector2 TargetPosition => _client.TargetPosition;
        public int CorrectionCount => _client.CorrectionCount;
        public int HitCount => _client.ObservedHitCount;
        public uint LastHitTick => _client.ObservedLastHitTick;
        public Fp LastCorrectionError => _client.LastCorrectionError;
        public long CoreAllocatedBytesLastTick => _coreAllocatedBytesLastTick;
        public NetworkStats Stats => _transport.Stats;
        public Fp PlaybackSpeed => _client.PlaybackSpeed;
        public uint SnapshotPlaybackTick => _client.SnapshotPlaybackTick;
        public Fp SnapshotBufferDepth => _client.SnapshotBufferDepth;
        public int ClientHistoryOverflowCount => _client.ClientHistoryOverflowCount;

        // 服务端输入队列属于远端进程。在协议同步该诊断值之前，客户端不能冒充拥有服务端内部状态。
        public int ServerInputOverflowCount => 0;

        public long InputFramesResent => _client.InputFramesResent;

        public RemoteClientSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _connectionInfo = transport as IUdpConnectionInfo;
            _client = new PredictionClientSession(_transport);
        }

        public void ConfigureNetwork(int latencyMs, int jitterMs, int lossPercent)
        {
            _transport.Configure(latencyMs, jitterMs, lossPercent);
        }

        /// <summary>
        /// 推进一次本端网络时钟，然后执行预测/发包和快照接收/校正。
        /// 每个固定 Tick 对传输仅调用一次 Advance。
        /// </summary>
        public void Step(in PlayerInput sampledInput)
        {
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

            _transport.Advance(_networkClock.NextElapsedMilliseconds());
            if (!PrepareConnectedClient())
            {
                CompleteAllocationSample(allocatedBefore);
                return;
            }

            _client.PredictAndSend(in sampledInput);
            _client.ReceiveAndAdvancePresentation();

            CompleteAllocationSample(allocatedBefore);
        }

        private bool PrepareConnectedClient()
        {
            // 回环和测试传输没有真实连接生命周期，保持原有每 Tick 推进语义。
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
                // 输入 Tick、预测历史、快照序号和 ACK 都只在一个连接代际内有效。
                // 保留用户的显示模式开关，但绝不能把旧会话的同步状态带入新服务端。
                bool predictionEnabled = _client.PredictionEnabled;
                _client = new PredictionClientSession(_transport)
                {
                    PredictionEnabled = predictionEnabled
                };
                _activeSessionId = sessionId;
                _activeEpoch = epoch;
                _hasActiveConnectionGeneration = true;
            }

            return true;
        }

        private void CompleteAllocationSample(long allocatedBefore)
        {
            long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
            _coreAllocatedBytesLastTick = _client.LocalTick > AllocationWarmupTicks
                ? allocatedAfter - allocatedBefore
                : 0L;
        }
    }
}
