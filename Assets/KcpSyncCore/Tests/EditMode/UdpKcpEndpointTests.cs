using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using KcpSyncCore.Networking;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class UdpKcpEndpointTests
    {
        [Test]
        public void Localhost_HandshakeNegotiatesDynamicSessionAndConversation()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x51A7C0DEUL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0xC11E17UL))
            {
                Connect(server, client);

                Assert.That(server.LocalPort, Is.GreaterThan(0));
                Assert.That(client.LocalPort, Is.GreaterThan(0));
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected));
                Assert.That(client.State, Is.EqualTo(UdpConnectionState.Connected));
                Assert.That(client.SessionId, Is.Not.Zero);
                Assert.That(client.SessionId, Is.EqualTo(server.SessionId));
                Assert.That(client.Epoch, Is.EqualTo(server.Epoch));
                Assert.That(client.ConversationId, Is.Not.Zero);
                Assert.That(client.ConversationId, Is.EqualTo(server.ConversationId));
                Assert.That(server.RemoteEndPoint, Is.Not.Null);
                Assert.That(client.Stats.PacketsSent, Is.GreaterThan(0L));
                Assert.That(server.Stats.PacketsSent, Is.GreaterThan(0L));
            }
        }

        [Test]
        public void ReliableInput_TraversesKcpAndAckClearsClientSendWindow()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0xA11CE55UL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0x123456789ABCDEF0UL))
            {
                Connect(server, client);
                byte[] payload = { 0x4B, 0x43, 0x50, 0x2D, 0x49, 0x4E, 0x50, 0x55, 0x54 };
                byte[] destination = new byte[64];

                Assert.That(client.Send(NetworkDirection.ClientToServer, payload), Is.True);
                Assert.That(client.PendingReliableSends, Is.EqualTo(1));

                int receivedLength = 0;
                for (int i = 0; i < 2000 && (receivedLength == 0 || client.PendingReliableSends != 0); i++)
                {
                    client.Advance(1);
                    server.Advance(1);
                    if (receivedLength == 0)
                    {
                        server.TryReceive(NetworkDirection.ClientToServer, destination, out receivedLength);
                    }

                    client.Advance(0);
                }

                Assert.That(receivedLength, Is.EqualTo(payload.Length));
                CollectionAssert.AreEqual(payload, new ArraySegment<byte>(destination, 0, receivedLength));
                Assert.That(client.PendingReliableSends, Is.Zero,
                    "The server-to-client KCP ACK must clear the client's reliable send window.");
                Assert.That(client.Stats.PacketsDelivered, Is.GreaterThan(1L),
                    "Client must receive both Welcome and at least one real UDP KCP/ACK datagram.");
                Assert.That(server.Stats.PacketsDelivered, Is.GreaterThan(1L),
                    "Server must receive both Hello and at least one real UDP KCP data datagram.");
            }
        }

        [Test]
        public void SnapshotUsesRawServerToClientUdpAndWrongDirectionsAreRejected()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x5A4F5A07UL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0xCAFEBABEUL))
            {
                Connect(server, client);
                byte[] snapshot = { 1, 3, 3, 7, 0x53, 0x4E, 0x41, 0x50 };
                byte[] destination = new byte[32];

                Assert.That(server.Send(NetworkDirection.ServerToClient, snapshot), Is.True);
                int receivedLength = 0;
                for (int i = 0; i < 200 && receivedLength == 0; i++)
                {
                    client.Advance(1);
                    client.TryReceive(NetworkDirection.ServerToClient, destination, out receivedLength);
                }

                Assert.That(receivedLength, Is.EqualTo(snapshot.Length));
                CollectionAssert.AreEqual(snapshot, new ArraySegment<byte>(destination, 0, receivedLength));

                Assert.That(client.Send(NetworkDirection.ServerToClient, snapshot), Is.False);
                Assert.That(server.Send(NetworkDirection.ClientToServer, snapshot), Is.False);
                Assert.That(client.TryReceive(NetworkDirection.ClientToServer, destination, out int clientLength), Is.False);
                Assert.That(clientLength, Is.Zero);
                Assert.That(server.TryReceive(NetworkDirection.ServerToClient, destination, out int serverLength), Is.False);
                Assert.That(serverLength, Is.Zero);
            }
        }

        [Test]
        public void TimeoutIsObservableThenFreshHandshakeCreatesNewSession()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x70A0BEEFUL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0xA55A55A55AUL))
            {
                Connect(server, client);
                ulong firstSession = client.SessionId;
                uint firstEpoch = client.Epoch;
                uint firstConversation = client.ConversationId;

                // 只推进客户端逻辑时钟，不依赖 wall-clock sleep。
                client.Advance(5000);
                Assert.That(client.State, Is.EqualTo(UdpConnectionState.TimedOut));
                Assert.That(client.SessionId, Is.EqualTo(firstSession),
                    "TimedOut keeps the last identity visible for diagnostics until the next Advance.");

                client.Advance(0);
                Assert.That(client.State, Is.EqualTo(UdpConnectionState.Connecting));
                server.Advance(0);
                Assert.That(server.SessionId, Is.EqualTo(firstSession),
                    "An active server must reject a different nonce until its old peer times out.");
                Connect(server, client);

                Assert.That(client.SessionId, Is.EqualTo(server.SessionId));
                Assert.That(client.SessionId, Is.Not.EqualTo(firstSession));
                Assert.That(client.Epoch, Is.GreaterThan(firstEpoch));
                Assert.That(client.ConversationId, Is.Not.EqualTo(firstConversation));
            }
        }

        [Test]
        public void ReplayedHelloCannotReplaceOrKeepAliveAnActivePeer()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x0DDC0FFEUL))
            using (Socket peer = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                peer.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                EndPoint serverEndPoint = new IPEndPoint(IPAddress.Loopback, server.LocalPort);
                byte[] datagram = new byte[UdpWireCodec.MaxDatagramSize];
                byte[] noncePayload = new byte[sizeof(ulong)];
                const ulong acceptedNonce = 0x1111222233334444UL;

                long delivered = server.Stats.PacketsDelivered;
                SendHello(peer, serverEndPoint, datagram, noncePayload, acceptedNonce);
                PumpServerUntilDelivered(server, delivered);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected));
                ulong acceptedSession = server.SessionId;
                uint acceptedEpoch = server.Epoch;
                uint acceptedConversation = server.ConversationId;

                delivered = server.Stats.PacketsDelivered;
                SendHello(peer, serverEndPoint, datagram, noncePayload, 0xAAAABBBBCCCCDDDDUL);
                PumpServerUntilDelivered(server, delivered);
                Assert.That(server.SessionId, Is.EqualTo(acceptedSession));
                Assert.That(server.Epoch, Is.EqualTo(acceptedEpoch));
                Assert.That(server.ConversationId, Is.EqualTo(acceptedConversation));

                server.Advance(4000);
                delivered = server.Stats.PacketsDelivered;
                SendHello(peer, serverEndPoint, datagram, noncePayload, acceptedNonce);
                PumpServerUntilDelivered(server, delivered);
                Assert.That(server.SessionId, Is.EqualTo(acceptedSession),
                    "Same-nonce Hello is idempotent and must only resend the original Welcome.");

                byte[] invalidPayload = { 0x01 };
                delivered = server.Stats.PacketsDelivered;
                SendWire(peer, serverEndPoint, datagram, UdpWireKind.Heartbeat,
                    acceptedSession, acceptedEpoch, invalidPayload);
                PumpServerUntilDelivered(server, delivered);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected),
                    "A malformed heartbeat must be rejected without changing connection state.");

                byte[] oversizedDatagram = new byte[UdpWireCodec.MaxDatagramSize + 1];
                delivered = server.Stats.PacketsDelivered;
                Assert.That(peer.SendTo(oversizedDatagram, 0, oversizedDatagram.Length,
                    SocketFlags.None, serverEndPoint), Is.EqualTo(oversizedDatagram.Length));
                PumpServerUntilDelivered(server, delivered);
                Assert.That(server.SessionId, Is.EqualTo(acceptedSession),
                    "A datagram beyond the wire limit must be detected even when Unix truncates it at the buffer boundary.");

                server.Advance(4000);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.TimedOut),
                    "Replayed or malformed packets must not refresh peer liveness.");
            }
        }

        [Test]
        public void ApplicationPayloadLimitAndUndersizedReceiveCannotPoisonKcpHead()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x515C4A7CUL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0x515C4A7CUL))
            {
                Connect(server, client);
                byte[] overLimit = new byte[DeterministicNetworkSimulator.MaxPacketSize + 1];
                Assert.That(client.Send(NetworkDirection.ClientToServer, overLimit), Is.False);
                Assert.That(server.Send(NetworkDirection.ServerToClient, overLimit), Is.False);

                byte[] first = new byte[64];
                byte[] undersized = new byte[8];
                Assert.That(client.Send(NetworkDirection.ClientToServer, first), Is.True);
                long droppedBefore = server.Stats.PacketsDropped;
                for (int i = 0; i < 2000 && server.Stats.PacketsDropped == droppedBefore; i++)
                {
                    client.Advance(1);
                    server.Advance(1);
                    server.TryReceive(NetworkDirection.ClientToServer, undersized, out _);
                    client.Advance(0);
                    Thread.Yield();
                }

                Assert.That(server.Stats.PacketsDropped, Is.GreaterThan(droppedBefore),
                    "The undersized caller buffer must dequeue the KCP message into scratch and count the drop.");

                byte[] second = { 7, 8, 9, 10 };
                Assert.That(client.Send(NetworkDirection.ClientToServer, second), Is.True);
                int receivedLength = 0;
                for (int i = 0; i < 2000 && receivedLength == 0; i++)
                {
                    client.Advance(1);
                    server.Advance(1);
                    server.TryReceive(NetworkDirection.ClientToServer, undersized, out receivedLength);
                    client.Advance(0);
                    Thread.Yield();
                }

                Assert.That(receivedLength, Is.EqualTo(second.Length),
                    "A dropped oversized head message must not block the next valid KCP input.");
                CollectionAssert.AreEqual(second, new ArraySegment<byte>(undersized, 0, receivedLength));
            }
        }

        [Test]
        public void ImpossibleKcpFragment_DoesNotBlockTheFollowingReliableInput()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0xF2A60001UL))
            using (Socket peer = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                peer.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                EndPoint serverEndPoint = new IPEndPoint(IPAddress.Loopback, server.LocalPort);
                byte[] datagram = new byte[UdpWireCodec.MaxDatagramSize];
                byte[] noncePayload = new byte[sizeof(ulong)];
                byte[] segment = new byte[KcpSegmentOverhead + 8];

                SendHello(peer, serverEndPoint, datagram, noncePayload, 0xF2A6UL);
                PumpServerUntilDelivered(server, 0);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected));

                byte[] first = { 0x11, 0x22, 0x33, 0x44 };
                byte[] poison = { 0xEE };
                byte[] second = { 0x01, 0x02, 0x03, 0x04 };
                long deliveredBefore = server.Stats.PacketsDelivered;
                SendKcpPush(peer, serverEndPoint, datagram, segment, server, sn: 0, fragment: 0, first);
                SendKcpPush(peer, serverEndPoint, datagram, segment, server, sn: 1, fragment: 255, poison);
                SendKcpPush(peer, serverEndPoint, datagram, segment, server, sn: 2, fragment: 0, second);
                PumpServerUntilDelivered(server, deliveredBefore + 2);

                long droppedBefore = server.Stats.PacketsDropped;

                byte[] received = new byte[8];
                Assert.That(server.TryReceive(NetworkDirection.ClientToServer, received, out int firstLength), Is.True);
                CollectionAssert.AreEqual(first, new ArraySegment<byte>(received, 0, firstLength));
                Assert.That(server.TryReceive(NetworkDirection.ClientToServer, received, out int secondLength), Is.True,
                    "A PUSH whose fragment count cannot fit the receive window must not stall the next input.");
                CollectionAssert.AreEqual(second, new ArraySegment<byte>(received, 0, secondLength));
                Assert.That(server.TryReceive(NetworkDirection.ClientToServer, received, out int extraLength), Is.False);
                Assert.That(extraLength, Is.Zero);
                Assert.That(server.Stats.PacketsDropped, Is.GreaterThan(droppedBefore));
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected),
                    "One impossible fragment is discarded; it does not by itself reset the fresh-session slot.");
            }
        }

        [Test]
        public void FragmentedReliableInput_WithinReceiveWindowIsReassembled()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0xF2A60002UL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0xF2A60002UL))
            {
                Connect(server, client);
                // MSS is MTU 512 minus the 24-byte KCP header. 500 bytes must cross as two fragments.
                byte[] payload = new byte[500];
                for (int i = 0; i < payload.Length; i++)
                {
                    payload[i] = (byte)(i * 17 + 3);
                }

                byte[] destination = new byte[payload.Length];
                Assert.That(client.Send(NetworkDirection.ClientToServer, payload), Is.True);

                int receivedLength = 0;
                for (int i = 0; i < 2000 && receivedLength == 0; i++)
                {
                    client.Advance(1);
                    server.Advance(1);
                    server.TryReceive(NetworkDirection.ClientToServer, destination, out receivedLength);
                    client.Advance(0);
                }

                Assert.That(receivedLength, Is.EqualTo(payload.Length),
                    "A fragmented input that still fits the receive window must be reassembled, not discarded.");
                CollectionAssert.AreEqual(payload, new ArraySegment<byte>(destination, 0, receivedLength));
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected));
            }
        }

        [Test]
        public void DisconnectThenHelloInSamePumpPreservesObservableTimedOutState()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0xD15C0DEUL))
            using (Socket peer = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                peer.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                EndPoint serverEndPoint = new IPEndPoint(IPAddress.Loopback, server.LocalPort);
                byte[] datagram = new byte[UdpWireCodec.MaxDatagramSize];
                byte[] noncePayload = new byte[sizeof(ulong)];
                SendHello(peer, serverEndPoint, datagram, noncePayload, 0x1111UL);
                PumpServerUntilDelivered(server, 0);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected));
                ulong firstSession = server.SessionId;

                long delivered = server.Stats.PacketsDelivered;
                SendWire(peer, serverEndPoint, datagram, UdpWireKind.Disconnect,
                    server.SessionId, server.Epoch, ReadOnlySpan<byte>.Empty);
                SendHello(peer, serverEndPoint, datagram, noncePayload, 0x2222UL);
                // 两个 SendTo 均已返回后先把执行权交给 loopback 网络栈，再严格只推进一次。
                // 若调用第二次 Advance，TimedOut 按设计会进入 BeginListening，就不再是“同一 Pump”场景。
                for (int i = 0; i < 4096; i++)
                {
                    Thread.Yield();
                }

                server.Advance(0);

                Assert.That(server.Stats.PacketsDelivered, Is.GreaterThanOrEqualTo(delivered + 2),
                    "Both loopback datagrams must be present in the single socket pump under test.");
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.TimedOut));
                Assert.That(server.SessionId, Is.EqualTo(firstSession),
                    "A trailing Hello in the same socket pump must not hide the observable timeout state.");

                server.Advance(0);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connecting));
            }
        }

        [Test]
        public void ServerTimeoutIsObservableBeforeReturningToListeningState()
        {
            using (UdpKcpServerTransport server = new UdpKcpServerTransport(0, sessionSeed: 0x80085EEDUL))
            using (UdpKcpClientTransport client = new UdpKcpClientTransport(
                       "127.0.0.1",
                       server.LocalPort,
                       clientNonce: 0x10101010UL))
            {
                Connect(server, client);
                ulong firstSession = server.SessionId;

                server.Advance(8000);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.TimedOut));
                Assert.That(server.SessionId, Is.EqualTo(firstSession));

                server.Advance(0);
                Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connecting));
                Assert.That(server.SessionId, Is.Zero);
                Assert.That(server.RemoteEndPoint, Is.Null);
            }
        }

        private static void Connect(UdpKcpServerTransport server, UdpKcpClientTransport client)
        {
            for (int i = 0; i < 12000 &&
                            (server.State != UdpConnectionState.Connected ||
                             client.State != UdpConnectionState.Connected); i++)
            {
                client.Advance(1);
                server.Advance(1);
                client.Advance(0);
                Thread.Yield();
            }

            Assert.That(server.State, Is.EqualTo(UdpConnectionState.Connected),
                "Server did not accept the localhost Hello within the deterministic pump budget.");
            Assert.That(client.State, Is.EqualTo(UdpConnectionState.Connected),
                "Client did not receive the localhost Welcome within the deterministic pump budget.");
        }

        private static void SendHello(
            Socket socket,
            EndPoint destination,
            byte[] datagram,
            byte[] noncePayload,
            ulong nonce)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(noncePayload, nonce);
            int length = UdpWireCodec.Write(datagram, UdpWireKind.Hello, 0, 0, noncePayload);
            Assert.That(length, Is.GreaterThan(0));
            Assert.That(socket.SendTo(datagram, 0, length, SocketFlags.None, destination), Is.EqualTo(length));
        }

        private static void SendWire(
            Socket socket,
            EndPoint destination,
            byte[] datagram,
            UdpWireKind kind,
            ulong sessionId,
            uint epoch,
            ReadOnlySpan<byte> payload)
        {
            int length = UdpWireCodec.Write(datagram, kind, sessionId, epoch, payload);
            Assert.That(length, Is.GreaterThan(0));
            Assert.That(socket.SendTo(datagram, 0, length, SocketFlags.None, destination), Is.EqualTo(length));
        }

        private const byte KcpPushCommand = 81;
        private const int KcpSegmentOverhead = 24;

        private static void SendKcpPush(
            Socket socket,
            EndPoint destination,
            byte[] datagram,
            byte[] segment,
            UdpKcpServerTransport server,
            uint sn,
            byte fragment,
            ReadOnlySpan<byte> payload)
        {
            int offset = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(offset, 4), server.ConversationId);
            offset += 4;
            segment[offset++] = KcpPushCommand;
            segment[offset++] = fragment;
            BinaryPrimitives.WriteUInt16LittleEndian(segment.AsSpan(offset, 2), 128);
            offset += 2;
            BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(offset, 4), 0);
            offset += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(offset, 4), sn);
            offset += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(offset, 4), 0);
            offset += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(offset, 4), (uint)payload.Length);
            offset += 4;
            payload.CopyTo(segment.AsSpan(offset, payload.Length));
            SendWire(
                socket,
                destination,
                datagram,
                UdpWireKind.KcpSegment,
                server.SessionId,
                server.Epoch,
                new ReadOnlySpan<byte>(segment, 0, offset + payload.Length));
        }

        private static void PumpServerUntilDelivered(
            UdpKcpServerTransport server,
            long deliveredBefore)
        {
            for (int i = 0; i < 100000; i++)
            {
                server.Advance(0);
                if (server.Stats.PacketsDelivered > deliveredBefore)
                {
                    return;
                }

                Thread.Yield();
            }

            Assert.Fail("The localhost UDP datagram was not observable within the bounded non-sleep pump.");
        }
    }
}
