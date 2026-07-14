using System;
using KcpSyncCore.Networking;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class UdpWireCodecTests
    {
        [Test]
        public void Datagram_RoundTripsHeaderAndPayload()
        {
            byte[] sourcePayload = { 0x10, 0x20, 0x30, 0x40 };
            byte[] datagram = new byte[UdpWireCodec.MaxDatagramSize];

            int length = UdpWireCodec.Write(
                datagram,
                UdpWireKind.KcpSegment,
                0x0102030405060708ul,
                0x11121314u,
                sourcePayload);
            bool success = UdpWireCodec.TryRead(
                new ReadOnlySpan<byte>(datagram, 0, length),
                out UdpWireHeader header,
                out ReadOnlySpan<byte> decodedPayload);

            Assert.That(success, Is.True);
            Assert.That(header.Kind, Is.EqualTo(UdpWireKind.KcpSegment));
            Assert.That(header.SessionId, Is.EqualTo(0x0102030405060708ul));
            Assert.That(header.Epoch, Is.EqualTo(0x11121314u));
            Assert.That(header.PayloadLength, Is.EqualTo(sourcePayload.Length));
            Assert.That(decodedPayload.Length, Is.EqualTo(sourcePayload.Length));
            for (int i = 0; i < sourcePayload.Length; i++)
            {
                Assert.That(decodedPayload[i], Is.EqualTo(sourcePayload[i]));
            }
        }

        [Test]
        public void Datagram_UsesStableLittleEndianGoldenLayout()
        {
            byte[] payload = { 0xAA, 0xBB, 0xCC };
            byte[] datagram = new byte[64];

            int length = UdpWireCodec.Write(
                datagram,
                UdpWireKind.Snapshot,
                0x0102030405060708ul,
                0x11121314u,
                payload);

            // magic, version, kind, header size, session, epoch, payload size, reserved, payload.
            byte[] expected =
            {
                0x4B, 0x53, 0x59, 0x4E,
                0x01,
                0x05,
                0x18, 0x00,
                0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01,
                0x14, 0x13, 0x12, 0x11,
                0x03, 0x00,
                0x00, 0x00,
                0xAA, 0xBB, 0xCC
            };
            byte[] actual = new byte[length];
            Array.Copy(datagram, actual, length);

            Assert.That(length, Is.EqualTo(expected.Length));
            CollectionAssert.AreEqual(expected, actual,
                "Changing these bytes requires an intentional UDP wire-version migration.");
        }

        [Test]
        public void Writer_EnforcesKindCapacityAndMaximumDatagramSize()
        {
            byte[] maximumPayload = new byte[UdpWireCodec.MaxDatagramSize - UdpWireCodec.HeaderSize];
            byte[] maximumDatagram = new byte[UdpWireCodec.MaxDatagramSize];

            Assert.That(UdpWireCodec.Write(
                maximumDatagram, UdpWireKind.Heartbeat, 1ul, 2u, maximumPayload),
                Is.EqualTo(UdpWireCodec.MaxDatagramSize));
            Assert.That(UdpWireCodec.Write(
                new byte[UdpWireCodec.HeaderSize - 1], UdpWireKind.Hello, 1ul, 2u, ReadOnlySpan<byte>.Empty),
                Is.Zero);
            Assert.That(UdpWireCodec.Write(
                maximumDatagram, (UdpWireKind)0, 1ul, 2u, ReadOnlySpan<byte>.Empty),
                Is.Zero);
            Assert.That(UdpWireCodec.Write(
                maximumDatagram, (UdpWireKind)7, 1ul, 2u, ReadOnlySpan<byte>.Empty),
                Is.Zero);
            Assert.That(UdpWireCodec.Write(
                new byte[UdpWireCodec.MaxDatagramSize + 1],
                UdpWireKind.Snapshot,
                1ul,
                2u,
                new byte[UdpWireCodec.MaxDatagramSize - UdpWireCodec.HeaderSize + 1]),
                Is.Zero);
        }

        [Test]
        public void Reader_RejectsMalformedHeaderTruncationTrailingBytesAndOversizeDatagrams()
        {
            byte[] valid = CreateValidDatagram();

            AssertRejected(new ReadOnlySpan<byte>(valid, 0, UdpWireCodec.HeaderSize - 1));

            byte[] wrongMagic = Clone(valid);
            wrongMagic[0] ^= 0xFF;
            AssertRejected(wrongMagic);

            byte[] wrongVersion = Clone(valid);
            wrongVersion[4]++;
            AssertRejected(wrongVersion);

            byte[] unknownKindLow = Clone(valid);
            unknownKindLow[5] = 0;
            AssertRejected(unknownKindLow);

            byte[] unknownKindHigh = Clone(valid);
            unknownKindHigh[5] = 7;
            AssertRejected(unknownKindHigh);

            byte[] wrongHeaderSize = Clone(valid);
            wrongHeaderSize[6] = UdpWireCodec.HeaderSize - 1;
            AssertRejected(wrongHeaderSize);

            byte[] nonZeroReserved = Clone(valid);
            nonZeroReserved[22] = 1;
            AssertRejected(nonZeroReserved);

            AssertRejected(new ReadOnlySpan<byte>(valid, 0, valid.Length - 1));

            byte[] trailing = new byte[valid.Length + 1];
            Array.Copy(valid, trailing, valid.Length);
            trailing[trailing.Length - 1] = 0xCC;
            AssertRejected(trailing);

            byte[] impossiblePayloadLength = Clone(valid);
            impossiblePayloadLength[20] = 0xFF;
            impossiblePayloadLength[21] = 0xFF;
            AssertRejected(impossiblePayloadLength);

            AssertRejected(new byte[UdpWireCodec.MaxDatagramSize + 1]);
        }

        private static byte[] CreateValidDatagram()
        {
            byte[] buffer = new byte[64];
            byte[] payload = { 0x31, 0x32, 0x33 };
            int length = UdpWireCodec.Write(
                buffer,
                UdpWireKind.Hello,
                0x8877665544332211ul,
                0xAABBCCDDu,
                payload);
            byte[] datagram = new byte[length];
            Array.Copy(buffer, datagram, length);
            return datagram;
        }

        private static byte[] Clone(byte[] source)
        {
            byte[] clone = new byte[source.Length];
            Array.Copy(source, clone, source.Length);
            return clone;
        }

        private static void AssertRejected(ReadOnlySpan<byte> datagram)
        {
            bool success = UdpWireCodec.TryRead(datagram, out UdpWireHeader header, out ReadOnlySpan<byte> payload);

            Assert.That(success, Is.False);
            Assert.That(header.Kind, Is.EqualTo(default(UdpWireKind)));
            Assert.That(header.SessionId, Is.Zero);
            Assert.That(header.Epoch, Is.Zero);
            Assert.That(header.PayloadLength, Is.Zero);
            Assert.That(payload.Length, Is.Zero);
        }
    }
}
