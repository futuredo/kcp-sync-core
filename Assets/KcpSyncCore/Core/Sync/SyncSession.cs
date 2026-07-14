using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 在同一进程内编排“预测客户端—权威服务端—弱网传输”三条时间线。
    /// 热路径只读写构造期分配的定长缓冲区；逻辑 Tick 不依赖 Unity Update、Transform 或 PhysX。
    /// </summary>
    public sealed class SyncSession
    {
        // 所有历史窗口都有明确上限。容量不足时宁可暴露诊断计数，也不在 Tick 中动态扩容并制造 GC 峰值。
        private const int HistoryCapacity = 512;
        private const int SnapshotCapacity = 64;
        private const int MaxInputBatch = 8;
        private const int TickMilliseconds = 17;
        private const int SnapshotIntervalTicks = 3;
        private const int TargetInterpolationDelayTicks = 6;
        private const int MaxServerCatchUpStepsPerTick = 8;

        private readonly ISyncTransport _transport;
        private readonly byte[] _sendBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _receiveBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];

        // 输入与预测状态共享 tick->slot 映射，服务端 ACK 到来时可 O(1) 找到历史状态并从该点重演。
        private readonly PlayerInput[] _clientInputs = new PlayerInput[HistoryCapacity];
        private readonly EntityState[] _predictionHistory = new EntityState[HistoryCapacity];
        private readonly uint[] _clientHistoryTicks = new uint[HistoryCapacity];

        // 服务端只推进连续 Tick；槽位中的 tick 标签可区分“本 Tick”与环形覆盖留下的旧数据。
        private readonly PlayerInput[] _serverInputs = new PlayerInput[HistoryCapacity];
        private readonly uint[] _serverInputTicks = new uint[HistoryCapacity];

        // 快照环形缓冲只服务远端表现插值，不能反向成为权威逻辑状态。
        private readonly WorldSnapshot[] _snapshots = new WorldSnapshot[SnapshotCapacity];
        private readonly uint[] _snapshotTicks = new uint[SnapshotCapacity];
        private int _snapshotWriteIndex;
        private int _snapshotCount;

        private EntityState _predictedState;
        private EntityState _serverState;
        private EntityState _latestAuthority;
        private EntityState _rawInterpolatedState;
        private FpVector2 _latestTarget;
        private FpVector2 _pendingAuthorityCorrection;
        private Fp _playbackTick;
        private bool _playbackInitialized;
        private bool _hasPendingAuthorityCorrection;
        private uint _localTick;
        private uint _serverAckTick;
        private uint _serverObservedClientAck;
        private uint _snapshotSequence;
        private uint _globalTick;
        private uint _lastHitTick;
        private int _hitCount;
        private int _correctionCount;
        private Fp _lastCorrectionError;
        private Fp _playbackSpeed = Fp.One;
        private Fp _snapshotBufferDepth;
        private long _coreAllocatedBytesLastTick;
        private int _clientHistoryOverflowCount;
        private int _serverInputOverflowCount;
        private long _inputFramesResent;

        public bool PredictionEnabled { get; set; } = true;
        public uint LocalTick => _localTick;
        /// <summary>
        /// 客户端通过快照实际观察到的最新服务端 ACK；它可能落后于进程内的 _serverAckTick，
        /// 因此输入剪枝必须使用该值，不能偷看尚未穿过弱网的服务端进度。
        /// </summary>
        public uint ServerAckTick => _serverObservedClientAck;
        public EntityState PredictedState => PredictionEnabled ? _predictedState : _rawInterpolatedState;
        public EntityState RawInterpolatedState => _rawInterpolatedState;
        public EntityState AuthoritativeState => _latestAuthority;
        public FpVector2 TargetPosition => _latestTarget;
        public int CorrectionCount => _correctionCount;
        public int HitCount => _hitCount;
        public uint LastHitTick => _lastHitTick;
        public Fp LastCorrectionError => _lastCorrectionError;
        public long CoreAllocatedBytesLastTick => _coreAllocatedBytesLastTick;
        public NetworkStats Stats => _transport.Stats;
        public Fp PlaybackSpeed => _playbackSpeed;
        public Fp SnapshotBufferDepth => _snapshotBufferDepth;
        public int ClientHistoryOverflowCount => _clientHistoryOverflowCount;
        public int ServerInputOverflowCount => _serverInputOverflowCount;
        public long InputFramesResent => _inputFramesResent;

        public SyncSession()
            : this(new KcpLoopbackTransport())
        {
        }

        public SyncSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public void ConfigureNetwork(int latencyMs, int jitterMs, int lossPercent)
        {
            _transport.Configure(latencyMs, jitterMs, lossPercent);
        }

        public void InjectAuthorityCorrection(FpVector2 correction)
        {
            _pendingAuthorityCorrection += correction;
            _hasPendingAuthorityCorrection = true;
        }

        public void Step(in PlayerInput sampledInput)
        {
            // 分配采样只覆盖同步核心本身；预热阶段忽略 JIT/库初始化的一次性噪声。
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

            _globalTick++;
            _transport.Advance(TickMilliseconds);

            PlayerInput input = sampledInput;
            input.Tick = ++_localTick;
            DeterministicMovement.Step(ref _predictedState, in input);
            StoreClientFrame(in input, in _predictedState);

            SendInputWindow(in input);
            ReceiveServerInputPackets();
            AdvanceAuthority();
            SendPeriodicSnapshot();
            ReceiveClientSnapshots();
            AdvanceSnapshotPlayback();

            long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
            _coreAllocatedBytesLastTick = _localTick > 90 ? allocatedAfter - allocatedBefore : 0;
        }

        private void SendInputWindow(in PlayerInput newest)
        {
            // 最新输入立即发送，同时从“客户端已知 ACK + 1”开始捎带最老的未确认输入。
            // KCP 已负责可靠交付；输入批仍从最老未确认 Tick 开始打包，以明确 ACK 剪枝边界，
            // 并降低极端丢包下等待重传的恢复延迟。
            Span<PlayerInput> batch = stackalloc PlayerInput[MaxInputBatch];
            int count = 0;
            batch[count++] = newest;

            uint oldestUnacknowledged = _serverObservedClientAck + 1u;
            for (uint tick = oldestUnacknowledged; tick <= _localTick && count < MaxInputBatch; tick++)
            {
                if (tick == newest.Tick)
                {
                    continue;
                }

                if (TryGetClientInput(tick, out PlayerInput pending))
                {
                    batch[count++] = pending;
                    _inputFramesResent++;
                }

                if (tick == uint.MaxValue)
                {
                    break;
                }
            }

            int length = PacketCodec.WriteInputBatch(_sendBuffer, batch.Slice(0, count));
            if (length > 0)
            {
                _transport.Send(NetworkDirection.ClientToServer, new ReadOnlySpan<byte>(_sendBuffer, 0, length));
            }
        }

        private void ReceiveServerInputPackets()
        {
            Span<PlayerInput> decoded = stackalloc PlayerInput[MaxInputBatch];
            while (_transport.TryReceive(NetworkDirection.ClientToServer, _receiveBuffer, out int length))
            {
                if (!PacketCodec.TryReadInputBatch(new ReadOnlySpan<byte>(_receiveBuffer, 0, length), decoded, out int count))
                {
                    continue;
                }

                for (int i = 0; i < count; i++)
                {
                    StoreServerInput(in decoded[i]);
                }
            }
        }

        private void AdvanceAuthority()
        {
            // 权威端绝不跨过输入空洞，否则同一输入序列会因到包顺序不同而得到不同状态。
            // 单帧最多追赶固定步数，避免网络恢复时把长时间欠账一次性摊进 Unity 主线程。
            int catchUpSteps = 0;
            while (catchUpSteps++ < MaxServerCatchUpStepsPerTick)
            {
                uint nextTick = _serverAckTick + 1u;
                int slot = (int)(nextTick % HistoryCapacity);
                if (_serverInputTicks[slot] != nextTick)
                {
                    break;
                }

                PlayerInput input = _serverInputs[slot];
                DeterministicMovement.Step(ref _serverState, in input);
                _serverAckTick = nextTick;
                _serverInputTicks[slot] = 0;
                if ((input.Buttons & (byte)InputButtons.Fire) != 0)
                {
                    _lastHitTick = input.Tick;
                    _hitCount++;
                }
            }

            if (_hasPendingAuthorityCorrection)
            {
                _serverState.Position += _pendingAuthorityCorrection;
                _pendingAuthorityCorrection = FpVector2.Zero;
                _hasPendingAuthorityCorrection = false;
            }
        }

        private void SendPeriodicSnapshot()
        {
            // 快照只承担“最新世界状态”语义：旧快照没有补发价值，传输层会让新快照优先于完整历史。
            if (_globalTick % SnapshotIntervalTicks != 0u)
            {
                return;
            }

            WorldSnapshot snapshot = new WorldSnapshot
            {
                Sequence = ++_snapshotSequence,
                LastProcessedInputTick = _serverAckTick,
                Player = _serverState,
                TargetPosition = DeterministicTarget.Sample(_serverAckTick),
                LastHitTick = _lastHitTick,
                HitCount = _hitCount
            };

            int length = PacketCodec.WriteSnapshot(_sendBuffer, in snapshot);
            if (length > 0)
            {
                _transport.Send(NetworkDirection.ServerToClient, new ReadOnlySpan<byte>(_sendBuffer, 0, length));
            }
        }

        private void ReceiveClientSnapshots()
        {
            while (_transport.TryReceive(NetworkDirection.ServerToClient, _receiveBuffer, out int length))
            {
                if (!PacketCodec.TryReadSnapshot(new ReadOnlySpan<byte>(_receiveBuffer, 0, length), out WorldSnapshot snapshot))
                {
                    continue;
                }

                // 不可靠通道可能乱序；序号门禁避免旧快照倒灌状态或让 ACK 回退。
                if (snapshot.Sequence <= GetLatestSnapshotSequence())
                {
                    continue;
                }

                _latestAuthority = snapshot.Player;
                _latestTarget = snapshot.TargetPosition;
                _serverObservedClientAck = snapshot.LastProcessedInputTick;
                _lastHitTick = snapshot.LastHitTick;
                _hitCount = snapshot.HitCount;
                Reconcile(in snapshot);
                PushSnapshot(in snapshot);
            }
        }

        private void Reconcile(in WorldSnapshot snapshot)
        {
            uint acknowledgedTick = snapshot.LastProcessedInputTick;
            if (acknowledgedTick == 0u || !TryGetPredictedState(acknowledgedTick, out EntityState predictionAtAck))
            {
                return;
            }

            Fp positionError = FpVector2.Distance(predictionAtAck.Position, snapshot.Player.Position);
            Fp heightError = Fp.Abs(predictionAtAck.Height - snapshot.Player.Height);
            Fp error = Fp.Max(positionError, heightError);
            _lastCorrectionError = error;
            if (error <= Fp.FromRatio(1, 20))
            {
                return;
            }

            // 误差超阈值时以权威状态回滚，只重演 ACK 之后尚未被服务端确认的输入。
            // 重演调用与权威端完全相同的纯定点运动函数，这是预测可收敛的核心不变量。
            EntityState replayed = snapshot.Player;
            for (uint tick = acknowledgedTick + 1u; tick <= _localTick; tick++)
            {
                if (!TryGetClientInput(tick, out PlayerInput input))
                {
                    break;
                }

                DeterministicMovement.Step(ref replayed, in input);
                int slot = (int)(tick % HistoryCapacity);
                _predictionHistory[slot] = replayed;
                if (tick == uint.MaxValue)
                {
                    break;
                }
            }

            _predictedState = replayed;
            _correctionCount++;
        }

        private void PushSnapshot(in WorldSnapshot snapshot)
        {
            // 固定容量写满后自然覆盖最老样本；对表现插值而言“新鲜度”比保留完整历史更重要。
            _snapshots[_snapshotWriteIndex] = snapshot;
            _snapshotTicks[_snapshotWriteIndex] = snapshot.LastProcessedInputTick;
            _snapshotWriteIndex = (_snapshotWriteIndex + 1) % SnapshotCapacity;
            if (_snapshotCount < SnapshotCapacity)
            {
                _snapshotCount++;
            }
        }

        private void AdvanceSnapshotPlayback()
        {
            if (_snapshotCount == 0)
            {
                return;
            }

            uint latestTick = 0;
            for (int i = 0; i < SnapshotCapacity; i++)
            {
                if (_snapshotTicks[i] > latestTick)
                {
                    latestTick = _snapshotTicks[i];
                }
            }

            // 播放时钟刻意落后于最新权威 Tick，为网络抖动预留可插值的未来样本。
            uint initialTick = latestTick > TargetInterpolationDelayTicks ? latestTick - TargetInterpolationDelayTicks : 0u;
            if (!_playbackInitialized)
            {
                if (latestTick < TargetInterpolationDelayTicks)
                {
                    _rawInterpolatedState = _latestAuthority;
                    _snapshotBufferDepth = Fp.FromRatio(_snapshotCount, SnapshotIntervalTicks);
                    _playbackSpeed = Fp.FromRatio(97, 100);
                    return;
                }

                _playbackTick = Fp.FromInt((int)initialTick);
                _playbackInitialized = true;
            }

            int playbackWholeTick = System.Math.Max(0, _playbackTick.Raw >> Fp.FractionalBits);
            int bufferedTicks = (int)latestTick - playbackWholeTick;
            _snapshotBufferDepth = Fp.FromInt(System.Math.Max(0, bufferedTicks)) / Fp.FromInt(SnapshotIntervalTicks);
            // 只做 ±3% 的时间膨胀：积压时轻微加速、见底时轻微减速，避免直接跳帧造成视觉抖动。
            if (bufferedTicks > TargetInterpolationDelayTicks + 2)
            {
                _playbackSpeed = Fp.FromRatio(103, 100);
            }
            else if (bufferedTicks < TargetInterpolationDelayTicks - 2)
            {
                _playbackSpeed = Fp.FromRatio(97, 100);
            }
            else
            {
                _playbackSpeed = Fp.One;
            }

            _playbackTick += _playbackSpeed;
            Fp latestAsFp = Fp.FromInt((int)latestTick);
            if (_playbackTick > latestAsFp)
            {
                _playbackTick = latestAsFp;
            }

            SampleSnapshots(_playbackTick, out _rawInterpolatedState);
        }

        private void SampleSnapshots(Fp playbackTick, out EntityState state)
        {
            // 环形数组不保证物理下标有序，因此按 tick 搜索包围播放时钟的两帧；缺一侧时退化为最近可用状态。
            int whole = System.Math.Max(0, playbackTick.Raw >> Fp.FractionalBits);
            uint targetTick = (uint)whole;
            bool hasBefore = false;
            bool hasAfter = false;
            WorldSnapshot before = default;
            WorldSnapshot after = default;
            uint beforeTick = 0;
            uint afterTick = uint.MaxValue;

            for (int i = 0; i < SnapshotCapacity; i++)
            {
                uint tick = _snapshotTicks[i];
                if (tick == 0u && _snapshots[i].Sequence == 0u)
                {
                    continue;
                }

                if (tick <= targetTick && (!hasBefore || tick >= beforeTick))
                {
                    hasBefore = true;
                    beforeTick = tick;
                    before = _snapshots[i];
                }

                if (tick >= targetTick && (!hasAfter || tick <= afterTick))
                {
                    hasAfter = true;
                    afterTick = tick;
                    after = _snapshots[i];
                }
            }

            if (!hasBefore)
            {
                state = hasAfter ? after.Player : _latestAuthority;
                return;
            }
            if (!hasAfter || afterTick == beforeTick)
            {
                state = before.Player;
                return;
            }

            Fp alpha = (playbackTick - Fp.FromInt((int)beforeTick)) / Fp.FromInt((int)(afterTick - beforeTick));
            alpha = Fp.Clamp(alpha, Fp.Zero, Fp.One);
            state = new EntityState
            {
                Position = FpVector2.Lerp(before.Player.Position, after.Player.Position, alpha),
                Velocity = FpVector2.Lerp(before.Player.Velocity, after.Player.Velocity, alpha),
                Height = Fp.Lerp(before.Player.Height, after.Player.Height, alpha),
                VerticalVelocity = Fp.Lerp(before.Player.VerticalVelocity, after.Player.VerticalVelocity, alpha),
                Facing = Fp.Lerp(before.Player.Facing, after.Player.Facing, alpha),
                Tick = targetTick
            };
        }

        private void StoreClientFrame(in PlayerInput input, in EntityState state)
        {
            int slot = (int)(input.Tick % HistoryCapacity);
            uint replacedTick = _clientHistoryTicks[slot];
            // 覆盖“尚未收到 ACK”的历史意味着已失去完整回滚链；不中断演示，但必须留下可观测诊断。
            if (replacedTick != 0u && replacedTick != input.Tick && replacedTick > _serverObservedClientAck)
            {
                _clientHistoryOverflowCount++;
            }
            _clientInputs[slot] = input;
            _predictionHistory[slot] = state;
            _clientHistoryTicks[slot] = input.Tick;
        }

        private bool TryGetClientInput(uint tick, out PlayerInput input)
        {
            int slot = (int)(tick % HistoryCapacity);
            if (_clientHistoryTicks[slot] == tick)
            {
                input = _clientInputs[slot];
                return true;
            }

            input = default;
            return false;
        }

        private bool TryGetPredictedState(uint tick, out EntityState state)
        {
            int slot = (int)(tick % HistoryCapacity);
            if (_clientHistoryTicks[slot] == tick)
            {
                state = _predictionHistory[slot];
                return true;
            }

            state = default;
            return false;
        }

        private void StoreServerInput(in PlayerInput input)
        {
            if (input.Tick <= _serverAckTick)
            {
                return;
            }

            // 超出固定接收窗口的远期输入无法安全落槽，否则会覆盖仍待处理的近端 Tick。
            if (input.Tick - _serverAckTick >= HistoryCapacity)
            {
                _serverInputOverflowCount++;
                return;
            }

            int slot = (int)(input.Tick % HistoryCapacity);
            _serverInputs[slot] = input;
            _serverInputTicks[slot] = input.Tick;
        }

        private uint GetLatestSnapshotSequence()
        {
            uint latest = 0;
            for (int i = 0; i < SnapshotCapacity; i++)
            {
                if (_snapshots[i].Sequence > latest)
                {
                    latest = _snapshots[i].Sequence;
                }
            }

            return latest;
        }
    }
}
