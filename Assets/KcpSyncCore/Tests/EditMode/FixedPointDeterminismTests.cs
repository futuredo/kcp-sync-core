using KcpSyncCore.Math;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class FixedPointDeterminismTests
    {
        [Test]
        public void ExactBinaryFractions_KeepExpectedRawRepresentation()
        {
            Fp one = Fp.FromInt(1);
            Fp half = Fp.FromRatio(1, 2);
            Fp six = Fp.FromRatio(3, 2) * Fp.FromInt(4);

            Assert.That(one.Raw, Is.EqualTo(1 << Fp.FractionalBits));
            Assert.That(half.Raw, Is.EqualTo(one.Raw / 2));
            Assert.That(six.Raw, Is.EqualTo(Fp.FromInt(6).Raw));
        }

        [Test]
        public void SameIntegerOperationSequence_ProducesIdenticalRawBits()
        {
            FpVector2 left = RunDeterministicSequence();
            FpVector2 right = RunDeterministicSequence();

            Assert.That(left.X.Raw, Is.EqualTo(right.X.Raw));
            Assert.That(left.Y.Raw, Is.EqualTo(right.Y.Raw));
        }

        private static FpVector2 RunDeterministicSequence()
        {
            FpVector2 value = new FpVector2(Fp.FromRatio(7, 3), Fp.FromRatio(-11, 5));
            FpVector2 target = new FpVector2(Fp.FromRatio(-9, 4), Fp.FromRatio(13, 7));
            Fp maxDelta = Fp.FromRatio(1, 60);
            for (int i = 0; i < 2048; i++)
            {
                value = FpVector2.MoveTowards(value, target, maxDelta);
                target = new FpVector2(target.Y, -target.X);
            }

            return value;
        }
    }
}
