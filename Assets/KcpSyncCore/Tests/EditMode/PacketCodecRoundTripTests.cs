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
            Assert.That(decoded.LastProcessedInputTick, Is.EqualTo(source.LastProcessedInputTick));
            AssertStateEqual(source.Player, decoded.Player);
            AssertVectorEqual(source.TargetPosition, decoded.TargetPosition);
            Assert.That(decoded.LastHitTick, Is.EqualTo(source.LastHitTick));
            Assert.That(decoded.HitCount, Is.EqualTo(source.HitCount));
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
