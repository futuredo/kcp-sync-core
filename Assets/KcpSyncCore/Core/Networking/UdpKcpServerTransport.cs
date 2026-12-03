using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using kcp2k;

namespace KcpSyncCore.Networking
{
    /// <summary>
    /// 单 Peer 权威服务器 UDP/KCP 端点。Hello/Welcome 建立带 Epoch 的动态会话，
    /// 旧会话的迟到数据报会在进入 KCP 或快照层之前被丢弃。
    /// </summary>
    public sealed class UdpKcpServerTransport : ISyncTransport, IUdpConnectionInfo, IDisposable
    {
        private const int KcpMtu = 512;
        private const int HeartbeatIntervalMs = 1000;
        private const int TimeoutMs = 8000;
        private const int MaxDatagramsPerAdvance = 256;
        private const int HelloPayloadSize = 8;
        private const int WelcomePayloadSize = 12;
        private const int MaxApplicationPayloadSize = DeterministicNetworkSimulator.MaxPacketSize;
        private const int MaxWirePayloadSize = UdpWireCodec.MaxDatagramSize - UdpWireCodec.HeaderSize;
        // Kcp.Input 信任 wire segment 的 len，不保证它小于本地 MSS。接收窗口至少为 128，
        // 可重组消息的上界按“外层最大 KCP payload × 窗口”预分配。超过窗口的分片不会进入这里，
        // 它们由 Kcp.DiscardImpossibleHeadSegments 在 PeekSize 之前丢掉。
        private const int MaxKcpMessageSize = (MaxWirePayloadSize - Kcp.OVERHEAD) * 128;

        private readonly Socket _socket;
        private EndPoint _receiveEndPoint;
        private IPEndPoint _peerEndPoint;
        private readonly byte[] _wireSend = new byte[UdpWireCodec.MaxDatagramSize];
        // 多留 1 字节以检测 Unix Socket 将超长 UDP 数据报截断到接收缓冲边界的情况。
        private readonly byte[] _wireReceive = new byte[UdpWireCodec.MaxDatagramSize + 1];
        private readonly byte[] _applicationReceive = new byte[MaxApplicationPayloadSize];
        private readonly byte[] _discardReceive = new byte[MaxKcpMessageSize];
        private readonly byte[] _welcomePayload = new byte[WelcomePayloadSize];

        private Kcp _kcp;
        private UdpConnectionState _state;
        private ulong _sessionId;
        private uint _epoch;
        private uint _epochCounter;
        private uint _conversationId;
        private ulong _clientNonce;
        private ulong _randomState;
        private long _nowMs;
        private long _lastReceiveMs;
        private long _nextHeartbeatMs;
        private long _packetsSent;
        private long _packetsDelivered;
        private long _packetsDropped;
        private long _bytesSent;

        public UdpConnectionState State => _state;
        public ulong SessionId => _sessionId;
        public uint Epoch => _epoch;
        public int LocalPort { get; }
        public EndPoint RemoteEndPoint => _peerEndPoint;
        public uint ConversationId => _conversationId;

        public NetworkStats Stats => new NetworkStats(
            _packetsSent,
            _packetsDelivered,
            _packetsDropped,
            _bytesSent,
            0,
            0);

        public UdpKcpServerTransport(int port, string bindAddress = "127.0.0.1", ulong sessionSeed = 0)
        {
            if (port < 0 || port > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(port));
            }

            if (string.IsNullOrWhiteSpace(bindAddress))
            {
                throw new ArgumentException("Bind address must not be empty.", nameof(bindAddress));
            }

            IPAddress address = ResolveIpv4(bindAddress);
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
            {
                Blocking = false
            };
            _socket.Bind(new IPEndPoint(address, port));
            LocalPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
            _receiveEndPoint = new IPEndPoint(IPAddress.Any, 0);
            _randomState = sessionSeed != 0 ? sessionSeed : CreateSessionSeed(LocalPort);
            if (_randomState == 0)
            {
                _randomState = 1;
            }

            _state = UdpConnectionState.Connecting;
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

            // TimedOut 状态保留到下一次推进，随后清掉旧会话并重新监听 Hello。
            if (_state == UdpConnectionState.TimedOut)
            {
                BeginListening();
            }

            _nowMs += milliseconds;
            PumpSocket();
            if (_state != UdpConnectionState.Connected)
            {
                return;
            }

            if (_nowMs - _lastReceiveMs >= TimeoutMs)
            {
                EnterTimedOut();
                return;
            }

            _kcp.Update(unchecked((uint)_nowMs));
            if (_nowMs >= _nextHeartbeatMs)
            {
                SendWire(UdpWireKind.Heartbeat, ReadOnlySpan<byte>.Empty);
                _nextHeartbeatMs = _nowMs + HeartbeatIntervalMs;
            }
        }

        public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
        {
            if (_state != UdpConnectionState.Connected || direction != NetworkDirection.ServerToClient ||
                payload.Length <= 0 || payload.Length > MaxApplicationPayloadSize)
            {
                return false;
            }

            return SendWire(UdpWireKind.Snapshot, payload);
        }

        public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
        {
            if (_state != UdpConnectionState.Connected || direction != NetworkDirection.ClientToServer)
            {
                length = 0;
                return false;
            }

            // 装不进接收窗口的恶意分片不会出现在 PeekSize 里，必须先从队首拿掉，
            // 否则后面的合法输入永远不可见。
            NoteDiscardedKcpSegments(_kcp.DiscardImpossibleHeadSegments());
            int available = _kcp.PeekSize();
            if (available <= 0)
            {
                length = 0;
                return false;
            }

            if (available > destination.Length || available > MaxApplicationPayloadSize)
            {
                // KCP 队首消息只有 Receive 才会移除。缓冲不足或 Peer 发来超出应用层上限的
                // 消息时，读入预分配 scratch 后丢弃，避免永久阻塞后续有效输入。
                byte[] scratch = available <= _applicationReceive.Length ? _applicationReceive : _discardReceive;
                if (available <= scratch.Length && _kcp.Receive(scratch, available) > 0)
                {
                    _packetsDropped++;
                    length = 0;
                    return false;
                }

                // scratch 仍放不下时，Receive 不会出队。结束本会话，避免队首永久卡住。
                SendWire(UdpWireKind.Disconnect, ReadOnlySpan<byte>.Empty);
                EnterTimedOut();
                _packetsDropped++;
                length = 0;
                return false;
            }

            int received = _kcp.Receive(_applicationReceive, available);
            if (received <= 0)
            {
                length = 0;
                return false;
            }

            new ReadOnlySpan<byte>(_applicationReceive, 0, received).CopyTo(destination);
            length = received;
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
            _peerEndPoint = null;
            _socket.Dispose();
        }

        private void BeginListening()
        {
            _sessionId = 0;
            _epoch = 0;
            _conversationId = 0;
            _clientNonce = 0;
            _kcp = null;
            _peerEndPoint = null;
            _lastReceiveMs = _nowMs;
            _state = UdpConnectionState.Connecting;
        }

        private void EnterTimedOut()
        {
            _state = UdpConnectionState.TimedOut;
            _kcp = null;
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
                if (length <= 0 || length > UdpWireCodec.MaxDatagramSize)
                {
                    _packetsDropped++;
                    continue;
                }

                HandleDatagram(_receiveEndPoint, new ReadOnlySpan<byte>(_wireReceive, 0, length));
            }
        }

        private void HandleDatagram(EndPoint remote, ReadOnlySpan<byte> datagram)
        {
            if (!(remote is IPEndPoint remoteIp) ||
                !UdpWireCodec.TryRead(datagram, out UdpWireHeader header, out ReadOnlySpan<byte> payload))
            {
                _packetsDropped++;
                return;
            }

            if (header.Kind == UdpWireKind.Hello)
            {
                HandleHello(remoteIp, header, payload);
                return;
            }

            if (_state != UdpConnectionState.Connected || !EndPointsEqual(remoteIp, _peerEndPoint) ||
                header.SessionId != _sessionId || header.Epoch != _epoch)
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
                    NoteDiscardedKcpSegments(_kcp.DiscardImpossibleHeadSegments());
                    if (inputResult == 0)
                    {
                        _lastReceiveMs = _nowMs;
                    }
                    else
                    {
                        _packetsDropped++;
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
                    // Snapshot、Welcome 以及其他服务器到客户端语义在该方向均无效。
                    _packetsDropped++;
                    break;
            }
        }

        private void HandleHello(IPEndPoint remote, UdpWireHeader header, ReadOnlySpan<byte> payload)
        {
            if (header.SessionId != 0 || header.Epoch != 0 || payload.Length != HelloPayloadSize)
            {
                _packetsDropped++;
                return;
            }

            ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(payload);
            if (nonce == 0)
            {
                _packetsDropped++;
                return;
            }

            if (_state == UdpConnectionState.Connected)
            {
                if (!EndPointsEqual(remote, _peerEndPoint) || nonce != _clientNonce)
                {
                    _packetsDropped++;
                    return;
                }

                // Welcome 丢失时客户端会重发同一个 Hello；重复请求必须返回完全相同的会话。
                // 但它不能刷新活性，否则录制的旧 Hello 可无限占住单 Peer 槽位。
                SendWelcome();
                return;
            }

            if (_state != UdpConnectionState.Connecting)
            {
                // 同一轮 Socket pump 中，合法 Disconnect 之后可能仍有排队的 Hello。
                // TimedOut 必须保持可观察到下一次 Advance，不能被尾随数据报直接覆盖。
                _packetsDropped++;
                return;
            }

            // 新 nonce 只允许在无活动 Peer 的 Connecting 阶段进入。已连接时直接切换会话会让
            // 迟到的旧 Hello 反复推翻新会话，形成握手重放/会话毒化。
            CreatePeerSession(remote, nonce);
            SendWelcome();
        }

        private void CreatePeerSession(IPEndPoint remote, ulong nonce)
        {
            _peerEndPoint = new IPEndPoint(remote.Address, remote.Port);
            _clientNonce = nonce;
            _sessionId = NextRandom();
            if (_sessionId == 0)
            {
                _sessionId = NextRandom() | 1UL;
            }

            _epochCounter++;
            if (_epochCounter == 0)
            {
                _epochCounter = 1;
            }

            _epoch = _epochCounter;
            _conversationId = unchecked((uint)NextRandom());
            if (_conversationId == 0)
            {
                _conversationId = 1;
            }

            _kcp = new Kcp(_conversationId, OnKcpOutput);
            ConfigureKcp(_kcp);
            _kcp.Update(unchecked((uint)_nowMs));
            _lastReceiveMs = _nowMs;
            _nextHeartbeatMs = _nowMs + HeartbeatIntervalMs;
            _state = UdpConnectionState.Connected;
        }

        private void SendWelcome()
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_welcomePayload.AsSpan(0, sizeof(uint)), _conversationId);
            BinaryPrimitives.WriteUInt64LittleEndian(_welcomePayload.AsSpan(sizeof(uint), sizeof(ulong)), _clientNonce);
            SendWire(UdpWireKind.Welcome, _welcomePayload);
        }

        private void OnKcpOutput(byte[] buffer, int length)
        {
            if (_state != UdpConnectionState.Connected || length < Kcp.OVERHEAD || length > MaxWirePayloadSize)
            {
                return;
            }

            SendWire(UdpWireKind.KcpSegment, new ReadOnlySpan<byte>(buffer, 0, length));
        }

        private bool SendWire(UdpWireKind kind, ReadOnlySpan<byte> payload)
        {
            if (_peerEndPoint == null)
            {
                return false;
            }

            int length = UdpWireCodec.Write(_wireSend, kind, _sessionId, _epoch, payload);
            if (length <= 0)
            {
                return false;
            }

            try
            {
                int sent = _socket.SendTo(_wireSend, 0, length, SocketFlags.None, _peerEndPoint);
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

        private void NoteDiscardedKcpSegments(int discardedSegments)
        {
            if (discardedSegments > 0)
            {
                _packetsDropped += discardedSegments;
            }
        }

        private ulong NextRandom()
        {
            ulong value = _randomState;
            value ^= value << 13;
            value ^= value >> 7;
            value ^= value << 17;
            _randomState = value == 0 ? 1UL : value;
            return _randomState;
        }

        private static void ConfigureKcp(Kcp kcp)
        {
            kcp.SetMtu(KcpMtu);
            kcp.SetWindowSize(128, 128);
            kcp.SetNoDelay(1, 10, 2, true);
        }

        private static IPAddress ResolveIpv4(string value)
        {
            if (IPAddress.TryParse(value, out IPAddress parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            {
                return parsed;
            }

            IPAddress[] addresses = Dns.GetHostAddresses(value);
            for (int i = 0; i < addresses.Length; i++)
            {
                if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
                {
                    return addresses[i];
                }
            }

            throw new ArgumentException("Bind address does not resolve to an IPv4 address.", nameof(value));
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

        private static ulong CreateSessionSeed(int localPort)
        {
            ulong value = unchecked((ulong)DateTime.UtcNow.Ticks) ^
                          unchecked((ulong)(uint)Environment.TickCount << 32) ^
                          unchecked((uint)localPort) ^ 0x94D049BB133111EBUL;
            return value == 0 ? 1UL : value;
        }
    }
}
