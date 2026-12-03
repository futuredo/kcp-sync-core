using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using kcp2k;

namespace KcpSyncCore.Networking
{
    /// <summary>
    /// 单服务器真实 UDP/KCP 客户端端点。输入通过 KCP 可靠有序发送；服务器快照保持裸 UDP，
    /// 从而不会让已经过期的状态在可靠队列中阻塞更新鲜的世界状态。
    /// </summary>
    public sealed class UdpKcpClientTransport : ISyncTransport, IUdpConnectionInfo, IDisposable
    {
        private const int KcpMtu = 512;
        private const int SnapshotQueueCapacity = 64;
        private const int HelloIntervalMs = 250;
        private const int HeartbeatIntervalMs = 1000;
        private const int TimeoutMs = 5000;
        private const int MaxDatagramsPerAdvance = 256;
        private const int WelcomePayloadSize = 12;
        private const int MaxApplicationPayloadSize = DeterministicNetworkSimulator.MaxPacketSize;
        private const int MaxWirePayloadSize = UdpWireCodec.MaxDatagramSize - UdpWireCodec.HeaderSize;

        private readonly Socket _socket;
        private readonly IPEndPoint _serverEndPoint;
        private EndPoint _receiveEndPoint;
        private readonly byte[] _wireSend = new byte[UdpWireCodec.MaxDatagramSize];
        // 多留 1 字节以区分“合法最大包”与被 Socket 截断到缓冲边界的超长数据报。
        private readonly byte[] _wireReceive = new byte[UdpWireCodec.MaxDatagramSize + 1];
        private readonly byte[] _applicationSend = new byte[MaxApplicationPayloadSize];
        private readonly byte[] _helloPayload = new byte[sizeof(ulong)];
        private readonly byte[][] _snapshotQueue = new byte[SnapshotQueueCapacity][];
        private readonly ushort[] _snapshotLengths = new ushort[SnapshotQueueCapacity];

        private Kcp _kcp;
        private UdpConnectionState _state;
        private ulong _sessionId;
        private uint _epoch;
        private uint _conversationId;
        private ulong _activeNonce;
        private ulong _nonceState;
        private long _nowMs;
        private long _lastReceiveMs;
        private long _nextHelloMs;
        private long _nextHeartbeatMs;
        private bool _helloSent;
        private int _snapshotHead;
        private int _snapshotTail;
        private int _snapshotCount;
        private int _snapshotHighWatermark;
        private long _packetsSent;
        private long _packetsDelivered;
        private long _packetsDropped;
        private long _bytesSent;

        public UdpConnectionState State => _state;
        public ulong SessionId => _sessionId;
        public uint Epoch => _epoch;
        public int LocalPort { get; }
        public EndPoint RemoteEndPoint => _serverEndPoint;
        public uint ConversationId => _conversationId;
        public int PendingReliableSends => _kcp == null ? 0 : _kcp.WaitSnd;

        public NetworkStats Stats => new NetworkStats(
            _packetsSent,
            _packetsDelivered,
            _packetsDropped,
            _bytesSent,
            _snapshotCount,
            _snapshotHighWatermark);

        public UdpKcpClientTransport(string host, int port, int localPort = 0, ulong clientNonce = 0)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                throw new ArgumentException("Host must not be empty.", nameof(host));
            }

            if (port <= 0 || port > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(port));
            }

            if (localPort < 0 || localPort > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(localPort));
            }

            _serverEndPoint = ResolveIpv4(host, port);
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
            {
                Blocking = false
            };
            _socket.Bind(new IPEndPoint(IPAddress.Any, localPort));
            LocalPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
            _receiveEndPoint = new IPEndPoint(IPAddress.Any, 0);

            for (int i = 0; i < SnapshotQueueCapacity; i++)
            {
                _snapshotQueue[i] = new byte[MaxApplicationPayloadSize];
            }

            _activeNonce = clientNonce != 0 ? clientNonce : CreateNonceSeed(LocalPort);
            _nonceState = _activeNonce ^ 0x9E3779B97F4A7C15UL;
            if (_nonceState == 0)
            {
                _nonceState = 1;
            }

            _state = UdpConnectionState.Connecting;
            _nextHelloMs = 0;
        }

        /// <summary>真实 Socket 不注入模拟弱网；保留该方法仅为统一 ISyncTransport 调用面。</summary>
        public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
        {
        }

        public void Advance(int milliseconds)
        {
            if (_state == UdpConnectionState.Disposed || milliseconds < 0)
            {
                return;
            }

            // TimedOut 至少保持到下一次 Advance，便于上层明确观测掉线，再开始全新握手。
            if (_state == UdpConnectionState.TimedOut)
            {
                BeginFreshHandshake();
            }

            _nowMs += milliseconds;
            PumpSocket();

            if (_state == UdpConnectionState.TimedOut)
            {
                return;
            }

            if (_state == UdpConnectionState.Connected)
            {
                if (_nowMs - _lastReceiveMs >= TimeoutMs)
                {
                    EnterTimedOut();
                    return;
                }

                _kcp.Update(unchecked((uint)_nowMs));
                if (_nowMs >= _nextHeartbeatMs)
                {
                    SendWire(UdpWireKind.Heartbeat, _sessionId, _epoch, ReadOnlySpan<byte>.Empty);
                    _nextHeartbeatMs = _nowMs + HeartbeatIntervalMs;
                }

                return;
            }

            if (!_helloSent || _nowMs >= _nextHelloMs)
            {
                SendHello();
            }
        }

        public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
        {
            if (_state != UdpConnectionState.Connected || direction != NetworkDirection.ClientToServer ||
                payload.Length <= 0 || payload.Length > _applicationSend.Length)
            {
                return false;
            }

            payload.CopyTo(_applicationSend);
            return _kcp.Send(_applicationSend, 0, payload.Length) == 0;
        }

        public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
        {
            if (_state == UdpConnectionState.Disposed || direction != NetworkDirection.ServerToClient ||
                _snapshotCount == 0)
            {
                length = 0;
                return false;
            }

            int queuedLength = _snapshotLengths[_snapshotHead];
            if (destination.Length < queuedLength)
            {
                // 不能让一个永远无法消费的大包堵住整个实时快照环。
                DropOldestSnapshot();
                _packetsDropped++;
                length = 0;
                return false;
            }

            new ReadOnlySpan<byte>(_snapshotQueue[_snapshotHead], 0, queuedLength).CopyTo(destination);
            _snapshotLengths[_snapshotHead] = 0;
            _snapshotHead = (_snapshotHead + 1) % SnapshotQueueCapacity;
            _snapshotCount--;
            length = queuedLength;
            return true;
        }

        public void Dispose()
        {
            if (_state == UdpConnectionState.Disposed)
            {
                return;
            }

            _state = UdpConnectionState.Disposed;
            _kcp = null;
            _socket.Dispose();
        }

        private void BeginFreshHandshake()
        {
            _sessionId = 0;
            _epoch = 0;
            _conversationId = 0;
            _kcp = null;
            ClearSnapshots();
            _activeNonce = NextNonce();
            _helloSent = false;
            _nextHelloMs = _nowMs;
            _lastReceiveMs = _nowMs;
            _state = UdpConnectionState.Connecting;
        }

        private void EnterTimedOut()
        {
            _state = UdpConnectionState.TimedOut;
            _kcp = null;
            ClearSnapshots();
        }

        private void SendHello()
        {
            BinaryPrimitives.WriteUInt64LittleEndian(_helloPayload, _activeNonce);
            SendWire(UdpWireKind.Hello, 0, 0, _helloPayload);
            _helloSent = true;
            _nextHelloMs = _nowMs + HelloIntervalMs;
        }

        private void PumpSocket()
        {
            for (int i = 0; i < MaxDatagramsPerAdvance; i++)
            {
                int length;
                try
                {
                    length = _socket.ReceiveFrom(
                        _wireReceive,
                        0,
                        _wireReceive.Length,
                        SocketFlags.None,
                        ref _receiveEndPoint);
                }
                catch (SocketException exception) when (IsWouldBlock(exception.SocketErrorCode))
                {
                    break;
                }
                catch (SocketException exception) when (exception.SocketErrorCode == SocketError.MessageSize)
                {
                    // Windows 可能以 MessageSize 报告 UDP 截断；Unix 通常返回填满的 +1 缓冲。
                    _packetsDelivered++;
                    _packetsDropped++;
                    continue;
                }
                catch (SocketException)
                {
                    _packetsDropped++;
                    break;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                _packetsDelivered++;
                if (length <= 0 || length > UdpWireCodec.MaxDatagramSize ||
                    !EndPointsEqual(_receiveEndPoint, _serverEndPoint))
                {
                    _packetsDropped++;
                    continue;
                }

                HandleDatagram(new ReadOnlySpan<byte>(_wireReceive, 0, length));
            }
        }

        private void HandleDatagram(ReadOnlySpan<byte> datagram)
        {
            if (!UdpWireCodec.TryRead(datagram, out UdpWireHeader header, out ReadOnlySpan<byte> payload))
            {
                _packetsDropped++;
                return;
            }

            if (header.Kind == UdpWireKind.Welcome)
            {
                HandleWelcome(header, payload);
                return;
            }

            if (_state != UdpConnectionState.Connected || header.SessionId != _sessionId ||
                header.Epoch != _epoch)
            {
                _packetsDropped++;
                return;
            }

            switch (header.Kind)
            {
                case UdpWireKind.Heartbeat:
                    if (payload.Length == 0)
                    {
                        _lastReceiveMs = _nowMs;
                    }
                    else
                    {
                        _packetsDropped++;
                    }
                    break;
                case UdpWireKind.KcpSegment:
                    if (payload.Length < Kcp.OVERHEAD || _kcp == null)
                    {
                        _packetsDropped++;
                        break;
                    }

                    int inputResult = _kcp.Input(_wireReceive, UdpWireCodec.HeaderSize, payload.Length);
                    int discarded = _kcp.DiscardImpossibleHeadSegments();
                    if (discarded > 0)
                    {
                        _packetsDropped += discarded;
                    }

                    if (inputResult == 0)
                    {
                        _lastReceiveMs = _nowMs;
                    }
                    else
                    {
                        _packetsDropped++;
                    }
                    break;
                case UdpWireKind.Snapshot:
                    if (EnqueueSnapshot(payload))
                    {
                        _lastReceiveMs = _nowMs;
                    }
                    break;
                case UdpWireKind.Disconnect:
                    if (payload.Length == 0)
                    {
                        EnterTimedOut();
                    }
                    else
                    {
                        _packetsDropped++;
                    }
                    break;
                default:
                    _packetsDropped++;
                    break;
            }
        }

        private void HandleWelcome(UdpWireHeader header, ReadOnlySpan<byte> payload)
        {
            if (payload.Length != WelcomePayloadSize || header.SessionId == 0 || header.Epoch == 0)
            {
                _packetsDropped++;
                return;
            }

            uint conversationId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, sizeof(uint)));
            ulong echoedNonce = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(sizeof(uint), sizeof(ulong)));
            if (conversationId == 0 || echoedNonce != _activeNonce)
            {
                _packetsDropped++;
                return;
            }

            if (_state == UdpConnectionState.Connected)
            {
                // Welcome 可能因 Hello 重发而重复到达。完全相同的响应不重建 KCP，
                // 也不刷新活性，避免重放握手响应替代正式心跳。
                if (header.SessionId == _sessionId && header.Epoch == _epoch &&
                    conversationId == _conversationId)
                {
                    return;
                }

                _packetsDropped++;
                return;
            }

            if (_state != UdpConnectionState.Connecting)
            {
                _packetsDropped++;
                return;
            }

            _sessionId = header.SessionId;
            _epoch = header.Epoch;
            _conversationId = conversationId;
            _kcp = new Kcp(_conversationId, OnKcpOutput);
            ConfigureKcp(_kcp);
            _kcp.Update(unchecked((uint)_nowMs));
            _lastReceiveMs = _nowMs;
            _nextHeartbeatMs = _nowMs + HeartbeatIntervalMs;
            _state = UdpConnectionState.Connected;
        }

        private void OnKcpOutput(byte[] buffer, int length)
        {
            if (_state != UdpConnectionState.Connected || length < Kcp.OVERHEAD || length > MaxWirePayloadSize)
            {
                return;
            }

            SendWire(
                UdpWireKind.KcpSegment,
                _sessionId,
                _epoch,
                new ReadOnlySpan<byte>(buffer, 0, length));
        }

        private bool SendWire(UdpWireKind kind, ulong sessionId, uint epoch, ReadOnlySpan<byte> payload)
        {
            int length = UdpWireCodec.Write(_wireSend, kind, sessionId, epoch, payload);
            if (length <= 0)
            {
                return false;
            }

            try
            {
                int sent = _socket.SendTo(_wireSend, 0, length, SocketFlags.None, _serverEndPoint);
                if (sent != length)
                {
                    _packetsDropped++;
                    return false;
                }

                _packetsSent++;
                _bytesSent += sent;
                return true;
            }
            catch (SocketException)
            {
                _packetsDropped++;
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private bool EnqueueSnapshot(ReadOnlySpan<byte> payload)
        {
            if (payload.Length <= 0 || payload.Length > MaxApplicationPayloadSize)
            {
                _packetsDropped++;
                return false;
            }

            // 满载时丢最老留最新，这是实时状态流而不是可靠消息队列。
            if (_snapshotCount == SnapshotQueueCapacity)
            {
                DropOldestSnapshot();
                _packetsDropped++;
            }

            payload.CopyTo(_snapshotQueue[_snapshotTail]);
            _snapshotLengths[_snapshotTail] = (ushort)payload.Length;
            _snapshotTail = (_snapshotTail + 1) % SnapshotQueueCapacity;
            _snapshotCount++;
            if (_snapshotCount > _snapshotHighWatermark)
            {
                _snapshotHighWatermark = _snapshotCount;
            }

            return true;
        }

        private void DropOldestSnapshot()
        {
            _snapshotLengths[_snapshotHead] = 0;
            _snapshotHead = (_snapshotHead + 1) % SnapshotQueueCapacity;
            _snapshotCount--;
        }

        private void ClearSnapshots()
        {
            Array.Clear(_snapshotLengths, 0, _snapshotLengths.Length);
            _snapshotHead = 0;
            _snapshotTail = 0;
            _snapshotCount = 0;
        }

        private ulong NextNonce()
        {
            ulong value = _nonceState;
            value ^= value << 13;
            value ^= value >> 7;
            value ^= value << 17;
            _nonceState = value == 0 ? 1UL : value;
            return _nonceState;
        }

        private static void ConfigureKcp(Kcp kcp)
        {
            kcp.SetMtu(KcpMtu);
            kcp.SetWindowSize(128, 128);
            kcp.SetNoDelay(1, 10, 2, true);
        }

        private static IPEndPoint ResolveIpv4(string host, int port)
        {
            if (IPAddress.TryParse(host, out IPAddress parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            {
                return new IPEndPoint(parsed, port);
            }

            IPAddress[] addresses = Dns.GetHostAddresses(host);
            for (int i = 0; i < addresses.Length; i++)
            {
                if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
                {
                    return new IPEndPoint(addresses[i], port);
                }
            }

            throw new ArgumentException("Host does not resolve to an IPv4 address.", nameof(host));
        }

        private static bool EndPointsEqual(EndPoint left, EndPoint right)
        {
            return left is IPEndPoint leftIp && right is IPEndPoint rightIp &&
                   leftIp.Port == rightIp.Port && leftIp.Address.Equals(rightIp.Address);
        }

        private static bool IsWouldBlock(SocketError error)
        {
            return error == SocketError.WouldBlock || error == SocketError.IOPending ||
                   error == SocketError.NoBufferSpaceAvailable;
        }

        private static ulong CreateNonceSeed(int localPort)
        {
            ulong value = unchecked((ulong)DateTime.UtcNow.Ticks) ^
                          unchecked((ulong)(uint)Environment.TickCount << 32) ^
                          unchecked((uint)localPort) ^ 0xD1B54A32D192ED03UL;
            return value == 0 ? 1UL : value;
        }
    }
}
