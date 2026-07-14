using System;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;
using KcpSyncCore.Sync;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class ReplayDiagnosticsTests
    {
        [Test]
        public void Same1200TickReplay_ProducesSameNonZeroRollingHash()
        {
            EntityState leftState = default;
            EntityState rightState = default;
            ulong leftHash = DeterministicStateHasher.OffsetBasis;
            ulong rightHash = DeterministicStateHasher.OffsetBasis;

            for (uint tick = 1; tick <= 1200u; tick++)
            {
                PlayerInput input = BuildReplayInput(tick);

                DeterministicMovement.Step(ref leftState, in input);
                leftHash = DeterministicStateHasher.AppendInput(leftHash, in input);
                leftHash = DeterministicStateHasher.AppendState(leftHash, in leftState);

                DeterministicMovement.Step(ref rightState, in input);
                rightHash = DeterministicStateHasher.AppendInput(rightHash, in input);
                rightHash = DeterministicStateHasher.AppendState(rightHash, in rightState);
            }

            Assert.That(leftHash, Is.EqualTo(rightHash));
            Assert.That(leftHash, Is.Not.Zero);
            Assert.That(leftHash, Is.Not.EqualTo(DeterministicStateHasher.OffsetBasis));
        }

        [Test]
        public void DefaultAndCustomTransport_ConstructAndKeepHealthyHistoryWithinCapacity()
        {
            SyncSession defaultSession = new SyncSession();
            Assert.That(defaultSession.Stats.QueuedPackets, Is.Zero);
            Assert.That(defaultSession.ClientHistoryOverflowCount, Is.Zero);
            Assert.That(defaultSession.ServerInputOverflowCount, Is.Zero);
            Assert.Throws<ArgumentNullException>(() => new SyncSession(null));

            SpyTransport transport = new SpyTransport();
            SyncSession customSession = new SyncSession(transport);
            customSession.ConfigureNetwork(latencyMs: 0, jitterMs: 0, lossPercent: 0);

            for (uint tick = 1; tick <= 700u; tick++)
            {
                PlayerInput input = BuildReplayInput(tick);
                customSession.Step(in input);
            }

            Assert.That(transport.ConfigureCalls, Is.EqualTo(1));
            Assert.That(transport.AdvanceCalls, Is.EqualTo(700));
            Assert.That(transport.SendCalls, Is.GreaterThan(0));
            Assert.That(customSession.ServerAckTick, Is.GreaterThan(0u));
            Assert.That(customSession.ClientHistoryOverflowCount, Is.Zero,
                "A healthy acknowledged stream must not report client history replacement as overflow.");
            Assert.That(customSession.ServerInputOverflowCount, Is.Zero,
                "In-order inputs inside the fixed history window must not report server overflow.");
        }

        private static PlayerInput BuildReplayInput(uint tick)
        {
            short x = (short)(((tick / 90u) & 1u) == 0u ? 24576 : -24576);
            short y = (short)(((tick / 55u) & 1u) == 0u ? 8192 : -16384);
            byte buttons = 0;
            if (tick % 180u == 1u) buttons |= (byte)InputButtons.Jump;
            if (tick % 75u == 1u) buttons |= (byte)InputButtons.Fire;
            return new PlayerInput(tick, x, y, buttons);
        }

        private sealed class SpyTransport : ISyncTransport
        {
            private readonly DeterministicNetworkSimulator _inner = new DeterministicNetworkSimulator(0x12345678u);

            public int ConfigureCalls { get; private set; }
            public int AdvanceCalls { get; private set; }
            public int SendCalls { get; private set; }
            public NetworkStats Stats => _inner.Stats;

            public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
            {
                ConfigureCalls++;
                _inner.Configure(baseLatencyMs, jitterMs, lossPercent);
            }

            public void Advance(int milliseconds)
            {
                AdvanceCalls++;
                _inner.Advance(milliseconds);
            }

            public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
            {
                SendCalls++;
                return _inner.Send(direction, payload);
            }

            public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
            {
                return _inner.TryReceive(direction, destination, out length);
            }
        }
    }
}
