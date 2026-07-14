using System;
using System.Collections.Generic;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Sync;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class SplitProcessRunnerTests
    {
        [Test]
        public void SplitRunners_AdvanceOnlyTheirOwnEndpointTransportOncePerTick()
        {
            SpyTransport clientEndpoint = new SpyTransport();
            SpyTransport serverEndpoint = new SpyTransport();
            RemoteClientSession client = new RemoteClientSession(clientEndpoint);
            DedicatedServerSession server = new DedicatedServerSession(serverEndpoint);

            client.ConfigureNetwork(90, 20, 4);
            server.ConfigureNetwork(0, 0, 0);
            server.InjectCorrection(new FpVector2(Fp.FromInt(1), Fp.Zero));
            for (int i = 0; i < 3; i++)
            {
                PlayerInput input = new PlayerInput(0u, 12000, -3000, (byte)InputButtons.None);
                client.Step(in input);
                server.Step();
            }

            CollectionAssert.AreEqual(new[] { 16, 17, 17 }, clientEndpoint.AdvanceDeltas);
            CollectionAssert.AreEqual(new[] { 16, 17, 17 }, serverEndpoint.AdvanceDeltas);
            Assert.That(clientEndpoint.AdvanceCallCount, Is.EqualTo(3));
            Assert.That(serverEndpoint.AdvanceCallCount, Is.EqualTo(3));
            Assert.That(clientEndpoint.ConfigureCallCount, Is.EqualTo(1));
            Assert.That(serverEndpoint.ConfigureCallCount, Is.EqualTo(1));

            Assert.That(client.LocalTick, Is.EqualTo(3u));
            Assert.That(client.ObservedServerWorldTick, Is.Zero,
                "An isolated client endpoint must not fabricate authority state without received snapshots.");
            Assert.That(client.ServerInputOverflowCount, Is.Zero,
                "Remote server diagnostics are intentionally unavailable until carried by the protocol.");
            Assert.That(clientEndpoint.ClientToServerSendCount, Is.EqualTo(3));
            Assert.That(clientEndpoint.ServerToClientSendCount, Is.Zero);

            Assert.That(server.ServerWorldTick, Is.EqualTo(3u));
            Assert.That(server.LastProcessedInputTick, Is.Zero);
            Assert.That(server.AuthoritativeState.Position.X.Raw, Is.EqualTo(Fp.One.Raw));
            Assert.That(serverEndpoint.ClientToServerSendCount, Is.Zero);
            Assert.That(serverEndpoint.ServerToClientSendCount, Is.EqualTo(1),
                "The authority emits one snapshot on its third 60Hz world tick.");
        }

        [Test]
        public void LegacyFacade_ImplementsClientContractWithoutDoubleAdvancingSharedTransport()
        {
            SpyTransport sharedTransport = new SpyTransport();
            SyncSession facade = new SyncSession(sharedTransport);
            IClientSyncSession clientContract = facade;
            clientContract.ConfigureNetwork(0, 0, 0);

            for (int i = 0; i < 3; i++)
            {
                PlayerInput input = new PlayerInput(0u, 8000, 4000, (byte)InputButtons.None);
                clientContract.Step(in input);
            }

            CollectionAssert.AreEqual(new[] { 16, 17, 17 }, sharedTransport.AdvanceDeltas);
            Assert.That(sharedTransport.AdvanceCallCount, Is.EqualTo(3),
                "The loopback facade owns one shared clock and must not advance once per role.");
            Assert.That(facade.LocalTick, Is.EqualTo(3u));
            Assert.That(facade.ServerWorldTick, Is.EqualTo(3u));
            Assert.That(facade.ServerAckTick, Is.EqualTo(3u));
            Assert.That(facade.ObservedServerWorldTick, Is.EqualTo(3u));
            Assert.That(sharedTransport.ClientToServerSendCount, Is.EqualTo(3));
            Assert.That(sharedTransport.ServerToClientSendCount, Is.EqualTo(1));

            // These members intentionally remain outside the client-only interface for the local Demo facade.
            facade.InjectAuthorityCorrection(new FpVector2(Fp.FromInt(1), Fp.Zero));
            Assert.That(facade.SnapshotPlaybackTick, Is.Zero);
        }

        [Test]
        public void SplitRunnerConstructors_RejectNullEndpointTransports()
        {
            Assert.Throws<ArgumentNullException>(() => new RemoteClientSession(null));
            Assert.Throws<ArgumentNullException>(() => new DedicatedServerSession(null));
        }

        [Test]
        public void RemoteRunner_WaitsForConnectionAndResetsPredictionForNewEpoch()
        {
            MutableConnectionSpyTransport endpoint = new MutableConnectionSpyTransport();
            RemoteClientSession client = new RemoteClientSession(endpoint);
            PlayerInput movingInput = new PlayerInput(0u, 24000, 0, (byte)InputButtons.None);

            // A long handshake must not consume the finite 512-frame prediction history.
            for (int i = 0; i < 520; i++)
            {
                client.Step(in movingInput);
            }

            Assert.That(endpoint.AdvanceCallCount, Is.EqualTo(520));
            Assert.That(client.LocalTick, Is.Zero);
            Assert.That(endpoint.ClientToServerSendCount, Is.Zero);

            endpoint.SetConnection(UdpConnectionState.Connected, sessionId: 0xA11CEuL, epoch: 7u);
            client.Step(in movingInput);
            client.Step(in movingInput);
            Assert.That(client.LocalTick, Is.EqualTo(2u));
            Assert.That(client.PredictedState.Tick, Is.EqualTo(2u));
            Assert.That(client.PredictedState.Position.X.Raw, Is.GreaterThan(0));
            Assert.That(client.InputFramesResent, Is.GreaterThan(0L));

            int sendsBeforeDisconnect = endpoint.ClientToServerSendCount;
            endpoint.SetConnection(UdpConnectionState.Connecting, sessionId: 0xA11CEuL, epoch: 7u);
            client.Step(in movingInput);
            Assert.That(client.LocalTick, Is.EqualTo(2u));
            Assert.That(endpoint.ClientToServerSendCount, Is.EqualTo(sendsBeforeDisconnect));

            // The same server session with a new epoch represents a fresh connection generation.
            client.PredictionEnabled = false;
            endpoint.SetConnection(UdpConnectionState.Connected, sessionId: 0xA11CEuL, epoch: 8u);
            PlayerInput neutralInput = new PlayerInput(0u, 0, 0, (byte)InputButtons.None);
            client.Step(in neutralInput);

            Assert.That(endpoint.AdvanceCallCount, Is.EqualTo(524),
                "Every caller Tick advances the endpoint exactly once, including handshake and reconnect ticks.");
            Assert.That(client.LocalTick, Is.EqualTo(1u));
            Assert.That(client.ServerAckTick, Is.Zero);
            Assert.That(client.ObservedServerWorldTick, Is.Zero);
            Assert.That(client.CorrectionCount, Is.Zero);
            Assert.That(client.InputFramesResent, Is.Zero);
            Assert.That(client.PredictionEnabled, Is.False,
                "A connection reset clears synchronization history without changing the user's presentation mode.");
            client.PredictionEnabled = true;
            Assert.That(client.PredictedState.Tick, Is.EqualTo(1u));
            Assert.That(client.PredictedState.Position.X.Raw, Is.Zero,
                "The new epoch must not inherit velocity or position from the previous prediction history.");
        }

        [Test]
        public void DedicatedRunner_WaitsForConnectionAndResetsAuthorityForNewSession()
        {
            MutableConnectionSpyTransport endpoint = new MutableConnectionSpyTransport();
            DedicatedServerSession server = new DedicatedServerSession(endpoint);

            for (int i = 0; i < 520; i++)
            {
                server.Step();
            }

            Assert.That(endpoint.AdvanceCallCount, Is.EqualTo(520));
            Assert.That(server.ServerWorldTick, Is.Zero);
            Assert.That(server.LastProcessedInputTick, Is.Zero);

            endpoint.SetConnection(UdpConnectionState.Connected, sessionId: 0x51DEuL, epoch: 3u);
            EnqueueInput(endpoint, new PlayerInput(1u, 24000, 0, (byte)InputButtons.Fire));
            server.Step();
            EnqueueInput(endpoint, new PlayerInput(2u, 24000, 0, (byte)InputButtons.None));
            server.Step();

            Assert.That(server.ServerWorldTick, Is.EqualTo(2u));
            Assert.That(server.LastProcessedInputTick, Is.EqualTo(2u));
            Assert.That(server.HitCount, Is.EqualTo(1));
            Assert.That(server.AuthoritativeState.Position.X.Raw, Is.GreaterThan(0));

            endpoint.SetConnection(UdpConnectionState.TimedOut, sessionId: 0x51DEuL, epoch: 3u);
            server.Step();
            Assert.That(server.ServerWorldTick, Is.EqualTo(2u));

            // A new client session starts its input sequence at Tick 1; the old ACK must not reject it.
            endpoint.SetConnection(UdpConnectionState.Connected, sessionId: 0xBEEFuL, epoch: 3u);
            EnqueueInput(endpoint, new PlayerInput(1u, 0, 0, (byte)InputButtons.None));
            server.Step();

            Assert.That(endpoint.AdvanceCallCount, Is.EqualTo(524));
            Assert.That(server.ServerWorldTick, Is.EqualTo(1u));
            Assert.That(server.LastProcessedInputTick, Is.EqualTo(1u));
            Assert.That(server.AuthoritativeState.Tick, Is.EqualTo(1u));
            Assert.That(server.AuthoritativeState.Position.X.Raw, Is.Zero);
            Assert.That(server.HitCount, Is.Zero);
            Assert.That(server.LastHitTick, Is.Zero);
            Assert.That(server.ServerInputOverflowCount, Is.Zero);
        }

        private static void EnqueueInput(SpyTransport transport, in PlayerInput input)
        {
            byte[] packet = new byte[64];
            Span<PlayerInput> batch = stackalloc PlayerInput[1];
            batch[0] = input;
            int length = PacketCodec.WriteInputBatch(packet, batch);
            Assert.That(length, Is.GreaterThan(0));
            Assert.That(transport.Send(
                NetworkDirection.ClientToServer,
                new ReadOnlySpan<byte>(packet, 0, length)), Is.True);
        }

        /// <summary>
        /// Endpoint spy with immediate in-memory delivery. It records clock ownership while retaining
        /// a real serialized packet boundary for the legacy facade compatibility assertion.
        /// </summary>
        private class SpyTransport : ISyncTransport
        {
            private readonly Queue<byte[]> _clientToServer = new Queue<byte[]>();
            private readonly Queue<byte[]> _serverToClient = new Queue<byte[]>();
            private readonly List<int> _advanceDeltas = new List<int>();
            private long _packetsSent;
            private long _packetsDelivered;
            private long _bytesSent;
            private int _queueHighWatermark;

            public IReadOnlyList<int> AdvanceDeltas => _advanceDeltas;
            public int AdvanceCallCount { get; private set; }
            public int ConfigureCallCount { get; private set; }
            public int ClientToServerSendCount { get; private set; }
            public int ServerToClientSendCount { get; private set; }

            public NetworkStats Stats => new NetworkStats(
                _packetsSent,
                _packetsDelivered,
                0L,
                _bytesSent,
                _clientToServer.Count + _serverToClient.Count,
                _queueHighWatermark);

            public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
            {
                ConfigureCallCount++;
            }

            public void Advance(int milliseconds)
            {
                AdvanceCallCount++;
                _advanceDeltas.Add(milliseconds);
            }

            public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
            {
                byte[] copy = new byte[payload.Length];
                payload.CopyTo(copy);
                if (direction == NetworkDirection.ClientToServer)
                {
                    _clientToServer.Enqueue(copy);
                    ClientToServerSendCount++;
                }
                else
                {
                    _serverToClient.Enqueue(copy);
                    ServerToClientSendCount++;
                }

                _packetsSent++;
                _bytesSent += payload.Length;
                int queued = _clientToServer.Count + _serverToClient.Count;
                if (queued > _queueHighWatermark)
                {
                    _queueHighWatermark = queued;
                }

                return true;
            }

            public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
            {
                Queue<byte[]> queue = direction == NetworkDirection.ClientToServer
                    ? _clientToServer
                    : _serverToClient;
                if (queue.Count == 0)
                {
                    length = 0;
                    return false;
                }

                byte[] payload = queue.Peek();
                if (payload.Length > destination.Length)
                {
                    length = 0;
                    return false;
                }

                queue.Dequeue();
                payload.AsSpan().CopyTo(destination);
                length = payload.Length;
                _packetsDelivered++;
                return true;
            }
        }

        private sealed class MutableConnectionSpyTransport : SpyTransport, IUdpConnectionInfo
        {
            public UdpConnectionState State { get; private set; } = UdpConnectionState.Connecting;
            public ulong SessionId { get; private set; }
            public uint Epoch { get; private set; }
            public int LocalPort => 0;
            public System.Net.EndPoint RemoteEndPoint => null;

            public void SetConnection(UdpConnectionState state, ulong sessionId, uint epoch)
            {
                State = state;
                SessionId = sessionId;
                Epoch = epoch;
            }
        }
    }
}
