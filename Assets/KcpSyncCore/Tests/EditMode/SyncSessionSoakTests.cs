using KcpSyncCore.Protocol;
using KcpSyncCore.Sync;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class SyncSessionSoakTests
    {
        [Test]
        public void WeakNetworkSoak_AfterWarmup_KeepsCoreTickAllocationFree()
        {
            SyncSession session = new SyncSession();
            session.ConfigureNetwork(latencyMs: 200, jitterMs: 80, lossPercent: 12);

            long maximumAllocatedBytes = 0;
            const int totalTicks = 10000;
            for (uint tick = 1; tick <= totalTicks; tick++)
            {
                short horizontal = (short)(((tick / 240u) & 1u) == 0u ? 28000 : -28000);
                short vertical = (short)(((tick / 150u) & 1u) == 0u ? 7000 : -7000);
                byte buttons = 0;
                if (tick % 240u == 1u) buttons |= (byte)InputButtons.Jump;
                if (tick % 90u == 1u) buttons |= (byte)InputButtons.Fire;
                PlayerInput input = new PlayerInput(tick, horizontal, vertical, buttons);

                session.Step(in input);
                if (tick > 180u && session.CoreAllocatedBytesLastTick > maximumAllocatedBytes)
                {
                    maximumAllocatedBytes = session.CoreAllocatedBytesLastTick;
                }
            }

            Assert.That(maximumAllocatedBytes, Is.Zero,
                "Core Tick allocated after warmup; inspect serialization, transport and replay hot paths.");
            Assert.That(session.LocalTick, Is.EqualTo((uint)totalTicks));
            Assert.That(session.ServerAckTick, Is.GreaterThan(0u));
            Assert.That(session.Stats.PacketsDelivered, Is.GreaterThan(0L));
            Assert.That(session.LocalTick - session.ServerAckTick, Is.LessThan(120u),
                "Bounded server catch-up must prevent weak-network stalls from accumulating forever.");
            Assert.That(session.SnapshotBufferDepth.ToFloat(), Is.GreaterThan(0.25f),
                "The interpolation playhead should retain a real jitter buffer after warmup.");
            Assert.That(session.ClientHistoryOverflowCount, Is.Zero);
            Assert.That(session.ServerInputOverflowCount, Is.Zero);
        }
    }
}
