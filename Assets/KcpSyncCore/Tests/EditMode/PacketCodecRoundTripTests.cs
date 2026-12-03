using System;
using KcpSyncCore.Math;
using KcpSyncCore.Protocol;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class PacketCodecRoundTripTests
    {
        [Test]
        public void PlayerInputBatch_RoundTripsEveryField()
        {
            PlayerInput[] source =
            {
                new PlayerInput(41u, short.MinValue, short.MaxValue, (byte)InputButtons.Jump),
                new PlayerInput(42u, 1234, -2345, (byte)(InputButtons.Jump | InputButtons.Fire))
            };
            byte[] buffer = new byte[256];
            PlayerInput[] decoded = new PlayerInput[8];

            int length = PacketCodec.WriteInputBatch(buffer, source);
            bool success = PacketCodec.TryReadInputBatch(
                new System.ReadOnlySpan<byte>(buffer, 0, length), decoded, out int count);

            Assert.That(length, Is.GreaterThan(0));
            Assert.That(success, Is.True);
            Assert.That(count, Is.EqualTo(source.Length));
            for (int i = 0; i < count; i++)
            {
                AssertInputEqual(source[i], decoded[i]);
            }
        }

        [Test]
        public void WorldSnapshot_RoundTripsEntityStateAndAcknowledgment()
        {
            WorldSnapshot source = new WorldSnapshot
            {
                Sequence = 99u,
                ServerWorldTick = 81u,
                LastProcessedInputTick = 73u,
                Player = new EntityState
                {
                    Tick = 73u,
                    Position = new FpVector2(Fp.FromRatio(17, 4), Fp.FromRatio(-9, 8)),
                    Velocity = new FpVector2(Fp.FromRatio(11, 3), Fp.FromRatio(-7, 5)),
                    Height = Fp.FromRatio(5, 2),
                    VerticalVelocity = Fp.FromRatio(-13, 6),
                    Facing = Fp.FromRatio(3, 7)
                },
                TargetPosition = new FpVector2(Fp.FromInt(6), Fp.FromRatio(7, 4)),
                LastHitTick = 70u,
                HitCount = 12
            };
            byte[] buffer = new byte[256];

            int length = PacketCodec.WriteSnapshot(buffer, in source);
            bool success = PacketCodec.TryReadSnapshot(
                new System.ReadOnlySpan<byte>(buffer, 0, length), out WorldSnapshot decoded);

            Assert.That(length, Is.GreaterThan(0));
            Assert.That(success, Is.True);
            Assert.That(decoded.Sequence, Is.EqualTo(source.Sequence));
            Assert.That(decoded.ServerWorldTick, Is.EqualTo(source.ServerWorldTick));
            Assert.That(decoded.LastProcessedInputTick, Is.EqualTo(source.LastProcessedInputTick));
            AssertStateEqual(source.Player, decoded.Player);
            AssertVectorEqual(source.TargetPosition, decoded.TargetPosition);
            Assert.That(decoded.LastHitTick, Is.EqualTo(source.LastHitTick));
            Assert.That(decoded.HitCount, Is.EqualTo(source.HitCount));
        }

        [Test]
        public void PlayerInputBatch_UsesStableLittleEndianGoldenLayout()
        {
            PlayerInput[] source =
            {
                new PlayerInput(
                    0x01020304u,
                    0x1234,
                    -2,
                    (byte)(InputButtons.Jump | InputButtons.Fire))
            };
            byte[] buffer = new byte[32];

            int length = PacketCodec.WriteInputBatch(buffer, source);

            // This is a protocol contract, not a value reconstructed with the codec under test:
            // type, version, count, reserved, followed by explicitly little-endian input fields.
            byte[] expected =
            {
                0xA1, 0x02, 0x01, 0x00,
                0x04, 0x03, 0x02, 0x01,
                0x34, 0x12,
                0xFE, 0xFF,
                0x03
            };
            byte[] actual = new byte[length];
            Array.Copy(buffer, actual, length);

            Assert.That(length, Is.EqualTo(expected.Length));
            CollectionAssert.AreEqual(expected, actual,
                "Changing these bytes requires an intentional protocol-version migration.");
        }

        [Test]
        public void WorldSnapshot_V2HeaderKeepsWorldTickAndInputAckAsDistinctLittleEndianFields()
        {
            WorldSnapshot source = new WorldSnapshot
            {
                Sequence = 0x01020304u,
                ServerWorldTick = 0x11121314u,
                LastProcessedInputTick = 0x21222324u
            };
            byte[] buffer = new byte[128];

            int length = PacketCodec.WriteSnapshot(buffer, in source);

            byte[] expectedHeader =
            {
                0xB2, 0x02,
                0x04, 0x03, 0x02, 0x01,
                0x14, 0x13, 0x12, 0x11,
                0x24, 0x23, 0x22, 0x21
            };
            byte[] actualHeader = new byte[expectedHeader.Length];
            Array.Copy(buffer, actualHeader, actualHeader.Length);

            Assert.That(length, Is.GreaterThan(expectedHeader.Length));
            CollectionAssert.AreEqual(expectedHeader, actualHeader,
                "Snapshot v2 must not collapse server world time back into the per-player input ACK.");
        }

        [Test]
        public void PlayerInputBatch_RejectsWrongVersionTruncationTrailingBytesAndSmallBuffers()
        {
            PlayerInput[] source =
            {
                new PlayerInput(100u, 123, -456, (byte)InputButtons.Jump),
                new PlayerInput(101u, -789, 321, (byte)InputButtons.Fire)
            };
            byte[] encoded = new byte[64];
            int length = PacketCodec.WriteInputBatch(encoded, source);
            PlayerInput[] decoded = new PlayerInput[source.Length];

            byte originalVersion = encoded[1];
            encoded[1] = (byte)(originalVersion + 1);
            Assert.That(PacketCodec.TryReadInputBatch(
                new ReadOnlySpan<byte>(encoded, 0, length), decoded, out int wrongVersionCount), Is.False);
            Assert.That(wrongVersionCount, Is.Zero);
            encoded[1] = originalVersion;

            Assert.That(PacketCodec.TryReadInputBatch(
                new ReadOnlySpan<byte>(encoded, 0, length - 1), decoded, out int truncatedCount), Is.False);
            Assert.That(truncatedCount, Is.Zero);

            byte[] withTrailingByte = new byte[length + 1];
            Array.Copy(encoded, withTrailingByte, length);
            withTrailingByte[length] = 0xCC;
            Assert.That(PacketCodec.TryReadInputBatch(
                withTrailingByte, decoded, out int trailingCount), Is.False);
            Assert.That(trailingCount, Is.Zero);

            PlayerInput[] undersizedTarget = new PlayerInput[source.Length - 1];
            Assert.That(PacketCodec.TryReadInputBatch(
                new ReadOnlySpan<byte>(encoded, 0, length), undersizedTarget, out int undersizedTargetCount), Is.False);
            Assert.That(undersizedTargetCount, Is.Zero);

            Assert.That(PacketCodec.WriteInputBatch(new byte[length - 1], source), Is.Zero,
                "The writer must fail atomically instead of emitting a partial packet.");
        }

        [Test]
        public void WorldSnapshot_RejectsWrongVersionTruncationTrailingBytesAndSmallWriteBuffer()
        {
            WorldSnapshot source = new WorldSnapshot
            {
                Sequence = 0x01020304u,
                ServerWorldTick = 340u,
                LastProcessedInputTick = 333u,
                Player = new EntityState
                {
                    Position = new FpVector2(Fp.FromRaw(123456), Fp.FromRaw(-654321)),
                    Velocity = new FpVector2(Fp.FromRaw(7788), Fp.FromRaw(-9900)),
                    Height = Fp.FromRaw(1122),
                    VerticalVelocity = Fp.FromRaw(-3344),
                    Facing = Fp.FromRaw(5566),
                    Tick = 340u
                },
                TargetPosition = new FpVector2(Fp.FromRaw(778899), Fp.FromRaw(-101112)),
                LastHitTick = 320u,
                HitCount = 17
            };
            byte[] encoded = new byte[128];
            int length = PacketCodec.WriteSnapshot(encoded, in source);

            byte originalVersion = encoded[1];
            encoded[1] = (byte)(originalVersion + 1);
            Assert.That(PacketCodec.TryReadSnapshot(
                new ReadOnlySpan<byte>(encoded, 0, length), out _), Is.False);
            encoded[1] = originalVersion;

            Assert.That(PacketCodec.TryReadSnapshot(
                new ReadOnlySpan<byte>(encoded, 0, length - 1), out _), Is.False);

            byte[] withTrailingByte = new byte[length + 1];
            Array.Copy(encoded, withTrailingByte, length);
            withTrailingByte[length] = 0xCC;
            Assert.That(PacketCodec.TryReadSnapshot(withTrailingByte, out _), Is.False);

            Assert.That(PacketCodec.WriteSnapshot(new byte[length - 1], in source), Is.Zero,
                "The writer must fail atomically instead of emitting a partial snapshot.");
        }

        private static void AssertInputEqual(PlayerInput expected, PlayerInput actual)
        {
            Assert.That(actual.Tick, Is.EqualTo(expected.Tick));
            Assert.That(actual.MoveX, Is.EqualTo(expected.MoveX));
            Assert.That(actual.MoveY, Is.EqualTo(expected.MoveY));
            Assert.That(actual.Buttons, Is.EqualTo(expected.Buttons));
        }

        private static void AssertStateEqual(EntityState expected, EntityState actual)
        {
            Assert.That(actual.Tick, Is.EqualTo(expected.Tick));
            AssertVectorEqual(expected.Position, actual.Position);
            AssertVectorEqual(expected.Velocity, actual.Velocity);
            Assert.That(actual.Height.Raw, Is.EqualTo(expected.Height.Raw));
            Assert.That(actual.VerticalVelocity.Raw, Is.EqualTo(expected.VerticalVelocity.Raw));
            Assert.That(actual.Facing.Raw, Is.EqualTo(expected.Facing.Raw));
        }

        private static void AssertVectorEqual(FpVector2 expected, FpVector2 actual)
        {
            Assert.That(actual.X.Raw, Is.EqualTo(expected.X.Raw));
            Assert.That(actual.Y.Raw, Is.EqualTo(expected.Y.Raw));
        }
    }
}
