using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 权威服务端角色：接收并按序执行玩家输入、独立推进世界 Tick、应用服务端校正，
    /// 并周期发送包含输入 ACK 的世界快照。它不读取任何客户端预测状态，避免同进程演示
    /// 意外形成跨角色状态泄漏。
    /// </summary>
    public sealed class AuthorityServerSession
    {
        private const int HistoryCapacity = 512;
        private const int MaxInputBatch = 8;
        private const int SnapshotIntervalTicks = 3;
        private const int MaxServerCatchUpStepsPerTick = 8;

        private readonly ISyncTransport _transport;
        private readonly byte[] _sendBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly byte[] _receiveBuffer = new byte[DeterministicNetworkSimulator.MaxPacketSize];
        private readonly PlayerInput[] _serverInputs = new PlayerInput[HistoryCapacity];
        private readonly uint[] _serverInputTicks = new uint[HistoryCapacity];

        private EntityState _serverState;
        private FpVector2 _pendingAuthorityCorrection;
        private bool _hasPendingAuthorityCorrection;
        private uint _serverWorldTick;
        private uint _serverAckTick;
        private uint _snapshotSequence;
        private uint _lastHitTick;
        private int _hitCount;
        private int _serverInputOverflowCount;

        public uint ServerWorldTick => _serverWorldTick;
        public uint LastProcessedInputTick => _serverAckTick;
        public EntityState AuthoritativeState => _serverState;
        public int HitCount => _hitCount;
        public uint LastHitTick => _lastHitTick;
        public int ServerInputOverflowCount => _serverInputOverflowCount;

        public AuthorityServerSession(ISyncTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public void InjectAuthorityCorrection(FpVector2 correction)
        {
            _pendingAuthorityCorrection += correction;
            _hasPendingAuthorityCorrection = true;
        }

        /// <summary>
        /// 消费当前已到达的输入，推进一次独立权威世界 Tick，并按频率发送最新快照。
        /// 传输时钟由外部编排器推进；本方法不会重复调用 ISyncTransport.Advance。
        /// </summary>
        public void Step()
        {
            ReceiveInputPackets();
            AdvanceAuthority();
            SendPeriodicSnapshot();
        }

        private void ReceiveInputPackets()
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
            // 世界时钟不能被某个玩家的网络质量控制。缺失输入只暂停该玩家命令流，世界仍每帧推进。
            _serverWorldTick++;
            int catchUpSteps = 0;
            while (catchUpSteps++ < MaxServerCatchUpStepsPerTick)
            {
                uint nextInputTick = _serverAckTick + 1u;
                int slot = (int)(nextInputTick % HistoryCapacity);
                if (_serverInputTicks[slot] != nextInputTick)
                {
                    break;
                }

                PlayerInput receivedInput = _serverInputs[slot];
                DeterministicMovement.Step(ref _serverState, in receivedInput);
                _serverAckTick = nextInputTick;
                _serverInputTicks[slot] = 0u;
                if ((receivedInput.Buttons & (byte)InputButtons.Fire) != 0)
                {
                    // 命中确认引用原客户端输入序号，表现层可据此关联原始操作。
                    _lastHitTick = receivedInput.Tick;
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
            // 快照只承担最新状态语义；旧快照没有补发价值。
            if (_serverWorldTick % SnapshotIntervalTicks != 0u)
            {
                return;
            }

            WorldSnapshot snapshot = new WorldSnapshot
            {
                Sequence = ++_snapshotSequence,
                ServerWorldTick = _serverWorldTick,
                LastProcessedInputTick = _serverAckTick,
                Player = _serverState,
                TargetPosition = DeterministicTarget.Sample(_serverWorldTick),
                LastHitTick = _lastHitTick,
                HitCount = _hitCount
            };

            int length = PacketCodec.WriteSnapshot(_sendBuffer, in snapshot);
            if (length > 0)
            {
                _transport.Send(NetworkDirection.ServerToClient, new ReadOnlySpan<byte>(_sendBuffer, 0, length));
            }
        }

        private void StoreServerInput(in PlayerInput input)
        {
            if (input.Tick <= _serverAckTick)
            {
                return;
            }

            // 远期输入若超出固定接收窗口就拒绝落槽，避免覆盖仍待处理的近端命令。
            if (input.Tick - _serverAckTick >= HistoryCapacity)
            {
                _serverInputOverflowCount++;
                return;
            }

            int slot = (int)(input.Tick % HistoryCapacity);
            _serverInputs[slot] = input;
            _serverInputTicks[slot] = input.Tick;
        }
    }
}
