using System;
using KcpSyncCore.Networking;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class WeakNetworkQueueTests
    {
        [Test]
        public void Packet_RemainsQueuedUntilConfiguredDeliveryTime()
        {
            DeterministicNetworkSimulator network = new DeterministicNetworkSimulator(123u);
            network.Configure(baseLatencyMs: 50, jitterMs: 0, lossPercent: 0);
            byte[] payload = { 0x13, 0x37, 0xC0, 0xDE };
            byte[] destination = new byte[16];

            Assert.That(network.Send(NetworkDirection.ClientToServer, payload), Is.True);
            Assert.That(network.Stats.QueuedPackets, Is.EqualTo(1));
            Assert.That(network.TryReceive(NetworkDirection.ClientToServer, destination, out _), Is.False);

            network.Advance(49);
            Assert.That(network.TryReceive(NetworkDirection.ClientToServer, destination, out _), Is.False);
            Assert.That(network.Stats.QueuedPackets, Is.EqualTo(1));

            network.Advance(1);
            Assert.That(network.TryReceive(NetworkDirection.ClientToServer, destination, out int length), Is.True);
            Assert.That(length, Is.EqualTo(payload.Length));
            CollectionAssert.AreEqual(payload, new ArraySegment<byte>(destination, 0, length));
            Assert.That(network.Stats.QueuedPackets, Is.Zero);
            Assert.That(network.Stats.PacketsDelivered, Is.EqualTo(1));
        }

        [Test]
        public void LossAndScheduling_AreDeterministicForSameSeed()
        {
            DeterministicNetworkSimulator left = new DeterministicNetworkSimulator(0xBADC0DEu);
            DeterministicNetworkSimulator right = new DeterministicNetworkSimulator(0xBADC0DEu);
            left.Configure(100, 40, 25);
            right.Configure(100, 40, 25);
            byte[] payload = { 1, 2, 3 };

            for (int i = 0; i < 128; i++)
            {
                Assert.That(left.Send(NetworkDirection.ServerToClient, payload),
                    Is.EqualTo(right.Send(NetworkDirection.ServerToClient, payload)));
            }

            left.Advance(200);
            right.Advance(200);
            byte[] leftBuffer = new byte[8];
            byte[] rightBuffer = new byte[8];
            int leftDelivered = 0;
            int rightDelivered = 0;
            while (left.TryReceive(NetworkDirection.ServerToClient, leftBuffer, out _)) leftDelivered++;
            while (right.TryReceive(NetworkDirection.ServerToClient, rightBuffer, out _)) rightDelivered++;

            Assert.That(leftDelivered, Is.EqualTo(rightDelivered));
            Assert.That(left.Stats.PacketsDropped, Is.EqualTo(right.Stats.PacketsDropped));
            Assert.That(left.Stats.PacketsDelivered, Is.EqualTo(right.Stats.PacketsDelivered));
        }

        [Test]
        public void Reset_RestoresSeededLossAndJitterSequence()
        {
            DeterministicNetworkSimulator network = new DeterministicNetworkSimulator(0xDEADBEEFu);
            network.Configure(90, 35, 40);
            byte[] payload = { 7, 8, 9 };
            bool[] firstRun = new bool[64];
            bool[] secondRun = new bool[64];

            for (int i = 0; i < firstRun.Length; i++)
            {
                firstRun[i] = network.Send(NetworkDirection.ClientToServer, payload);
            }

            network.Reset();
            for (int i = 0; i < secondRun.Length; i++)
            {
                secondRun[i] = network.Send(NetworkDirection.ClientToServer, payload);
            }

            CollectionAssert.AreEqual(firstRun, secondRun,
                "Reset must rewind the seeded fault schedule so a captured scenario is exactly reproducible.");
        }

        [Test]
        public void UndersizedReceiveBuffer_DropsPoisonPacketWithoutBlockingLaterDatagrams()
        {
            DeterministicNetworkSimulator network = new DeterministicNetworkSimulator(123u);
            network.Configure(baseLatencyMs: 0, jitterMs: 0, lossPercent: 0);
            byte[] oversized = new byte[10];
            byte[] valid = { 1, 2, 3 };

            Assert.That(network.Send(NetworkDirection.ServerToClient, oversized), Is.True);
            Assert.That(network.TryReceive(NetworkDirection.ServerToClient, new byte[4], out int rejectedLength), Is.False);
            Assert.That(rejectedLength, Is.Zero);
            Assert.That(network.Stats.QueuedPackets, Is.Zero);
            Assert.That(network.Stats.PacketsDropped, Is.EqualTo(1L));

            byte[] destination = new byte[4];
            Assert.That(network.Send(NetworkDirection.ServerToClient, valid), Is.True);
            Assert.That(network.TryReceive(NetworkDirection.ServerToClient, destination, out int deliveredLength), Is.True);
            Assert.That(deliveredLength, Is.EqualTo(valid.Length));
            CollectionAssert.AreEqual(valid, new ArraySegment<byte>(destination, 0, deliveredLength));
        }

        [Test]
        public void KcpInputChannel_RetransmitsSingleMessageThroughHeavyLoss()
        {
            KcpLoopbackTransport transport = new KcpLoopbackTransport(0x51A7E77u);
            transport.Configure(baseLatencyMs: 80, jitterMs: 30, lossPercent: 100);
            byte[] payload = { 0x4B, 0x43, 0x50, 0x2D, 0x4F, 0x4B };
            byte[] destination = new byte[64];

            Assert.That(transport.Send(NetworkDirection.ClientToServer, payload), Is.True);
            transport.Advance(17); // Force the first KCP segment onto a wire that drops it.
            Assert.That(transport.Stats.PacketsDropped, Is.GreaterThan(0L));
            transport.Configure(baseLatencyMs: 80, jitterMs: 30, lossPercent: 35);
            int receivedLength = 0;
            for (int i = 0; i < 600 && receivedLength == 0; i++)
            {
                transport.Advance(17);
                transport.TryReceive(NetworkDirection.ClientToServer, destination, out receivedLength);
            }

            Assert.That(receivedLength, Is.EqualTo(payload.Length),
                "The one-shot input must arrive through kcp2k retransmission despite raw datagram loss.");
            CollectionAssert.AreEqual(payload, new ArraySegment<byte>(destination, 0, receivedLength));
        }
    }
}
