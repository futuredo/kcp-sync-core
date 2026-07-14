using KcpSyncCore.Math;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class SimulationConsistencyTests
    {
        [Test]
        public void TwoIndependentSimulations_WithSameInputs_StayBitIdentical()
        {
            EntityState client = default;
            EntityState server = default;

            for (uint tick = 1; tick <= 1200; tick++)
            {
                short x = (short)(((tick / 90u) & 1u) == 0u ? 24576 : -24576);
                short y = (short)(((tick / 55u) & 1u) == 0u ? 8192 : -16384);
                byte buttons = tick % 180u == 1u ? (byte)InputButtons.Jump : (byte)0;
                PlayerInput input = new PlayerInput(tick, x, y, buttons);

                DeterministicMovement.Step(ref client, in input);
                DeterministicMovement.Step(ref server, in input);
                AssertStateEqual(client, server, tick);
            }
        }

        private static void AssertStateEqual(EntityState expected, EntityState actual, uint tick)
        {
            Assert.That(actual.Tick, Is.EqualTo(expected.Tick), $"Tick differs after input {tick}");
            Assert.That(actual.Position.X.Raw, Is.EqualTo(expected.Position.X.Raw), $"X differs at {tick}");
            Assert.That(actual.Position.Y.Raw, Is.EqualTo(expected.Position.Y.Raw), $"Y differs at {tick}");
            Assert.That(actual.Velocity.X.Raw, Is.EqualTo(expected.Velocity.X.Raw), $"VX differs at {tick}");
            Assert.That(actual.Velocity.Y.Raw, Is.EqualTo(expected.Velocity.Y.Raw), $"VY differs at {tick}");
            Assert.That(actual.Height.Raw, Is.EqualTo(expected.Height.Raw), $"Height differs at {tick}");
            Assert.That(actual.VerticalVelocity.Raw, Is.EqualTo(expected.VerticalVelocity.Raw), $"VY-height differs at {tick}");
            Assert.That(actual.Facing.Raw, Is.EqualTo(expected.Facing.Raw), $"Facing differs at {tick}");
        }
    }
}
