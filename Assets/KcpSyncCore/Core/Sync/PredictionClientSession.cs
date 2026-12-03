using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 预测客户端角色：采样并预测本地输入、维护回滚历史、发送输入窗口、接收权威快照，
    /// 最终产出校正后的逻辑状态与延迟插值状态。该类不拥有传输时钟，因而可与服务端角色
    /// 共享同一个测试传输，也可在后续独立客户端进程中由外部网络循环驱动。
    /// </summary>
    public sealed class PredictionClientSession
    {
        // 固定容量历史让热路径在构造完成后不再扩容。发生覆盖时通过诊断计数显式暴露容量不足。
        private const int HistoryCapacity = 512;
        private const int SnapshotCapacity = 64;
        private const int MaxInputBatch = 8;
        private const int SnapshotIntervalTicks = 3;
        private const int TargetInterpolationDelayTicks = 6;

        private readonly ISyncTransport _transport;
        private readonly byte[] _sendBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _receiveBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];

        // 输入与预测状态共享 inputTick->slot 映射；ACK 到来时可 O(1) 找到历史状态并从该点重演。
        private readonly PlayerInput[] _clientInputs = new PlayerInput[HistoryCapacity];
        private readonly EntityState[] _predictionHistory = new EntityState[HistoryCapacity];
        private readonly uint[] _clientHistoryTicks = new uint[HistoryCapacity];

        // 快照环形缓冲只服务远端表现插值，绝不能反向成为本地或服务端权威逻辑状态。
        private readonly WorldSnapshot[] _snapshots = new WorldSnapshot[SnapshotCapacity];
        private readonly uint[] _snapshotTicks = new uint[SnapshotCapacity];
        private int _snapshotWriteIndex;
        private int _snapshotCount;

        private EntityState _predictedState;
        private EntityState _latestAuthority;
        private EntityState _rawInterpolatedState;
        private FpVector2 _latestTarget;
        // 绝对播放 Tick 使用 uint，Q16.16 只保存单 Tick 内相位，避免约九分钟后的定点数饱和。
        private uint _playbackWholeTick;
        private int _playbackFractionRaw;
        private bool _playbackInitialized;
        private uint _localTick;
        private uint _observedServerWorldTick;
        private uint _observedServerAckTick;
        private uint _observedLastHitTick;
        private int _observedHitCount;
        private int _correctionCount;
        private Fp _lastCorrectionError;
        private Fp _playbackSpeed = Fp.One;
        private Fp _snapshotBufferDepth;
        private int _clientHistoryOverflowCount;
        private long _inputFramesResent;

        public bool PredictionEnabled { get; set; } = true;
        public uint LocalTick => _localTick;
        public uint ObservedServerWorldTick => _observedServerWorldTick;
        public uint ServerAckTick => _observedServerAckTick;
        public EntityState PredictedState => PredictionEnabled ? _predictedState : _rawInterpolatedState;
        public EntityState RawInterpolatedState => _rawInterpolatedState;
        public EntityState AuthoritativeState => _latestAuthority;
        public FpVector2 TargetPosition => _latestTarget;
        public int CorrectionCount => _correctionCount;
        public Fp LastCorrectionError => _lastCorrectionError;
        public Fp PlaybackSpeed => _playbackSpeed;
        public uint SnapshotPlaybackTick => _playbackWholeTick;
        public Fp SnapshotBufferDepth => _snapshotBufferDepth;
        public int ClientHistoryOverflowCount => _clientHistoryOverflowCount;
        public long InputFramesResent => _inputFramesResent;
        public int ObservedHitCount => _observedHitCount;
        public uint ObservedLastHitTick => _observedLastHitTick;

        public PredictionClientSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        /// <summary>
        /// 为输入分配客户端 Tick，立即执行本地预测并发送未确认输入窗口。
        /// 传输时钟必须由外部编排器在调用本方法前推进一次。
        /// </summary>
        public void PredictAndSend(in PlayerInput sampledInput)
        {
            PlayerInput input = sampledInput;
            input.Tick = ++_localTick;
            DeterministicMovement.Step(ref _predictedState, in input);
            StoreClientFrame(in input, in _predictedState);
            SendInputWindow(in input);
        }

        /// <summary>接收全部已到达快照、执行校正，再推进一次延迟插值播放头。</summary>
        public void ReceiveAndAdvancePresentation()
        {
            ReceiveSnapshots();
            AdvanceSnapshotPlayback();
        }

        private void SendInputWindow(in PlayerInput newest)
        {
            // KCP 已负责可靠交付；批次仍从最老未确认 Tick 开始捎带，以缩短极端丢包下的恢复等待。
            Span<PlayerInput> batch = stackalloc PlayerInput[MaxInputBatch];
            int count = 0;
            batch[count++] = newest;

            uint oldestUnacknowledged = _observedServerAckTick + 1u;
            for (uint tick = oldestUnacknowledged; tick <= _localTick && count < MaxInputBatch; tick++)
            {
                if (tick != newest.Tick && TryGetClientInput(tick, out PlayerInput pending))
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

        private void ReceiveSnapshots()
        {
            while (_transport.TryReceive(NetworkDirection.ServerToClient, _receiveBuffer, out int length))
            {
                if (!PacketCodec.TryReadSnapshot(new ReadOnlySpan<byte>(_receiveBuffer, 0, length), out WorldSnapshot snapshot))
                {
                    continue;
                }

                // 不可靠通道可能乱序；序号门禁避免旧快照倒灌状态或让客户端已观察到的 ACK 回退。
                if (snapshot.Sequence <= GetLatestSnapshotSequence())
                {
                    continue;
                }

                _latestAuthority = snapshot.Player;
                _latestTarget = snapshot.TargetPosition;
                _observedServerWorldTick = snapshot.ServerWorldTick;
                _observedServerAckTick = snapshot.LastProcessedInputTick;
                _observedLastHitTick = snapshot.LastHitTick;
                _observedHitCount = snapshot.HitCount;
                Reconcile(in snapshot);
                PushSnapshot(in snapshot);
            }
        }

        private void Reconcile(in WorldSnapshot snapshot)
        {
            // 玩家状态按输入序号推进；世界 Tick 只负责快照播放，不能用于索引预测历史。
            uint acknowledgedInputTick = snapshot.LastProcessedInputTick;
            if (acknowledgedInputTick == 0u || !TryGetPredictedState(acknowledgedInputTick, out EntityState predictionAtAck))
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

            // 回滚到权威确认状态，再用与服务端完全相同的纯定点运动函数重演未确认输入。
            EntityState replayed = snapshot.Player;
            for (uint tick = acknowledgedInputTick + 1u; tick <= _localTick; tick++)
            {
                if (!TryGetClientInput(tick, out PlayerInput input))
                {
                    break;
                }

                DeterministicMovement.Step(ref replayed, in input);
                _predictionHistory[(int)(tick % HistoryCapacity)] = replayed;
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
            _snapshots[_snapshotWriteIndex] = snapshot;
            _snapshotTicks[_snapshotWriteIndex] = snapshot.ServerWorldTick;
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

                _playbackWholeTick = initialTick;
                _playbackFractionRaw = 0;
                _playbackInitialized = true;
            }

            int bufferedTicks = latestTick >= _playbackWholeTick
                ? (int)System.Math.Min(int.MaxValue, (long)latestTick - _playbackWholeTick)
                : 0;
            _snapshotBufferDepth = Fp.FromInt(System.Math.Max(0, bufferedTicks)) / Fp.FromInt(SnapshotIntervalTicks);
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

            // Q16.16 只描述本次推进量，不承载绝对 Tick。
            _playbackFractionRaw += _playbackSpeed.Raw;
            uint wholeAdvance = (uint)(_playbackFractionRaw >> Fp.FractionalBits);
            _playbackFractionRaw &= Fp.One.Raw - 1;
            _playbackWholeTick = uint.MaxValue - _playbackWholeTick < wholeAdvance
                ? uint.MaxValue
                : _playbackWholeTick + wholeAdvance;
            if (_playbackWholeTick > latestTick || (_playbackWholeTick == latestTick && _playbackFractionRaw > 0))
            {
                _playbackWholeTick = latestTick;
                _playbackFractionRaw = 0;
            }

            SampleSnapshots(_playbackWholeTick, _playbackFractionRaw, out _rawInterpolatedState);
        }

        private void SampleSnapshots(uint targetTick, int fractionalTickRaw, out EntityState state)
        {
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

            // 只转换包围区间内的相对距离，避免把绝对 Tick 塞回 Q16.16。
            ulong relativeRaw = ((ulong)(targetTick - beforeTick) << Fp.FractionalBits) + (uint)fractionalTickRaw;
            ulong alphaRaw = relativeRaw / (afterTick - beforeTick);
            Fp alpha = Fp.FromRaw((int)System.Math.Min((ulong)Fp.One.Raw, alphaRaw));
            state = new EntityState
            {
                Position = FpVector2.Lerp(before.Player.Position, after.Player.Position, alpha),
                Velocity = FpVector2.Lerp(before.Player.Velocity, after.Player.Velocity, alpha),
                Height = Fp.Lerp(before.Player.Height, after.Player.Height, alpha),
                VerticalVelocity = Fp.Lerp(before.Player.VerticalVelocity, after.Player.VerticalVelocity, alpha),
                Facing = Fp.LerpAngleDegrees(before.Player.Facing, after.Player.Facing, alpha),
                // EntityState.Tick 保留最后执行的输入序号；世界播放时间由 SnapshotPlaybackTick 暴露。
                Tick = before.Player.Tick
            };
        }

        private void StoreClientFrame(in PlayerInput input, in EntityState state)
        {
            int slot = (int)(input.Tick % HistoryCapacity);
            uint replacedTick = _clientHistoryTicks[slot];
            if (replacedTick != 0u && replacedTick != input.Tick && replacedTick > _observedServerAckTick)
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
