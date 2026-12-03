using System;
using System.Collections.Generic;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;
using KcpSyncCore.Sync;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    public sealed class SyncSessionRobustnessTests
    {
        [Test]
        public void FortyThousandTickWeakNetworkRun_PlaybackCrossesQ16WholePartLimit()
        {
            const uint totalTicks = 40000u;
            SyncSession session = new SyncSession(new KcpLoopbackTransport(0x51A7C0DEu));
            session.ConfigureNetwork(latencyMs: 80, jitterMs: 25, lossPercent: 3);

            for (uint tick = 1u; tick <= totalTicks; tick++)
            {
                PlayerInput input = BuildLongRunInput(tick);
                session.Step(in input);
            }

            uint formerQ16WholePartLimit = (uint)(Fp.MaxValue.Raw >> Fp.FractionalBits);
            uint playbackTick = session.SnapshotPlaybackTick;

            Assert.That(session.LocalTick, Is.EqualTo(totalTicks));
            Assert.That(session.ServerWorldTick, Is.EqualTo(totalTicks),
                "The authority clock must advance exactly once for every fixed simulation step.");
            Assert.That(playbackTick, Is.GreaterThan(formerQ16WholePartLimit),
                "The interpolation playhead regressed to storing an absolute tick in signed Q16.16.");
            Assert.That(playbackTick, Is.GreaterThan(totalTicks - 240u),
                "Playback stopped following recent snapshots after the old 32,767-tick boundary.");
            Assert.That(playbackTick, Is.LessThanOrEqualTo(session.ServerWorldTick));
            Assert.That(session.ServerAckTick, Is.GreaterThan(0u));
            Assert.That(session.SnapshotBufferDepth.Raw, Is.GreaterThan(0));
            Assert.That(session.ClientHistoryOverflowCount, Is.Zero);
            Assert.That(session.ServerInputOverflowCount, Is.Zero);
        }

        [Test]
        public void MatchingDeterministicInputs_UnderSteadyLatencyDoNotCreateArtificialCorrections()
        {
            // 服务端可以落后于本地输入，但只要它严格逐条执行相同命令，ACK 对应的权威状态就必须
            // 与客户端该输入 Tick 的历史预测逐位一致。该不变量可阻止“合并多帧输入却全部 ACK”。
            SyncSession session = new SyncSession(new KcpLoopbackTransport(0xA11CE55u));
            session.ConfigureNetwork(latencyMs: 120, jitterMs: 20, lossPercent: 5);

            for (uint tick = 1u; tick <= 2400u; tick++)
            {
                PlayerInput input = BuildLongRunInput(tick);
                session.Step(in input);
            }

            Assert.That(session.ServerWorldTick, Is.EqualTo(2400u));
            Assert.That(session.ServerAckTick, Is.GreaterThan(0u));
            Assert.That(session.LocalTick - session.ServerAckTick, Is.LessThan(120u));
            Assert.That(session.CorrectionCount, Is.Zero,
                "Identical deterministic input sequences must not diverge solely because ACK and world ticks differ.");
            Assert.That(session.LastCorrectionError.Raw, Is.Zero);
        }

        [Test]
        public void InjectedAuthorityCorrection_RollsBackAtAcknowledgedInputTickAndReplaysPendingInputs()
        {
            // Inputs reach the authority immediately, while snapshots are delayed by eight ticks.
            // A correction therefore arrives with a known, non-empty replay window.
            SyncSession session = new SyncSession(new SnapshotDelayTransport(snapshotDelaySteps: 8u));
            session.ConfigureNetwork(latencyMs: 0, jitterMs: 0, lossPercent: 0);

            for (uint tick = 1u; tick <= 30u; tick++)
            {
                PlayerInput input = BuildRecoveryInput(tick);
                session.Step(in input);
            }

            uint tickBeforeInjection = session.LocalTick;
            int correctionsBeforeInjection = session.CorrectionCount;
            session.InjectAuthorityCorrection(new FpVector2(Fp.FromRatio(3, 2), Fp.FromRatio(-3, 4)));

            bool correctionObserved = false;
            for (uint tick = tickBeforeInjection + 1u; tick <= tickBeforeInjection + 40u; tick++)
            {
                PlayerInput input = BuildRecoveryInput(tick);
                session.Step(in input);
                if (session.CorrectionCount > correctionsBeforeInjection)
                {
                    correctionObserved = true;
                    break;
                }
            }

            Assert.That(correctionObserved, Is.True,
                "A delayed authoritative snapshot should expose and reconcile the injected divergence.");
            Assert.That(session.CorrectionCount, Is.EqualTo(correctionsBeforeInjection + 1));
            Assert.That(session.LastCorrectionError.Raw, Is.GreaterThan(Fp.FromInt(1).Raw));

            EntityState authorityAtSnapshot = session.AuthoritativeState;
            Assert.That(authorityAtSnapshot.Tick, Is.GreaterThan(tickBeforeInjection));
            Assert.That(session.LocalTick, Is.GreaterThan(authorityAtSnapshot.Tick),
                "The test must retain pending inputs after the rollback point; otherwise no replay was exercised.");
            Assert.That(session.ServerAckTick, Is.EqualTo(authorityAtSnapshot.Tick),
                "The authoritative player state must be tagged with the exact input sequence it acknowledges.");

            EntityState expectedAfterReplay = authorityAtSnapshot;
            for (uint tick = authorityAtSnapshot.Tick + 1u; tick <= session.LocalTick; tick++)
            {
                PlayerInput pending = BuildRecoveryInput(tick);
                DeterministicMovement.Step(ref expectedAfterReplay, in pending);
            }

            AssertStateBitIdentical(expectedAfterReplay, session.PredictedState);
        }

        [Test]
        public void ServerHitResult_IsInvisibleUntilItsSnapshotCrossesTheTransportBoundary()
        {
            SyncSession session = new SyncSession(new SnapshotDelayTransport(snapshotDelaySteps: 20u));

            for (uint tick = 1u; tick <= 10u; tick++)
            {
                byte buttons = tick == 1u ? (byte)InputButtons.Fire : (byte)InputButtons.None;
                PlayerInput input = new PlayerInput(tick, 0, 0, buttons);
                session.Step(in input);
            }

            Assert.That(session.HitCount, Is.Zero,
                "The loopback facade must not expose authority-owned hit state before a snapshot arrives.");
            Assert.That(session.LastHitTick, Is.Zero);

            for (uint tick = 11u; tick <= 30u; tick++)
            {
                PlayerInput input = new PlayerInput(tick, 0, 0, (byte)InputButtons.None);
                session.Step(in input);
            }

            Assert.That(session.HitCount, Is.EqualTo(1));
            Assert.That(session.LastHitTick, Is.EqualTo(1u));
        }

        [Test]
        public void CompleteInputBlackout_WorldSnapshotsContinueWhileAckStaysAtZero()
        {
            const uint blackoutTicks = 240u;
            SyncSession session = new SyncSession(new DropClientInputsTransport());

            for (uint tick = 1u; tick <= blackoutTicks; tick++)
            {
                PlayerInput input = BuildRecoveryInput(tick);
                session.Step(in input);
            }

            Assert.That(session.LocalTick, Is.EqualTo(blackoutTicks));
            Assert.That(session.ServerWorldTick, Is.EqualTo(blackoutTicks),
                "Authority simulation time must not be controlled by client packet arrival.");
            Assert.That(session.ServerAckTick, Is.Zero,
                "No client input crossed the black-holed transport, so no input can be acknowledged.");
            Assert.That(session.ServerWorldTick, Is.GreaterThan(session.ServerAckTick));
            Assert.That(session.ObservedServerWorldTick, Is.EqualTo(blackoutTicks),
                "Server snapshots must keep exposing world time even while this player's command stream is stalled.");
            Assert.That(session.SnapshotPlaybackTick, Is.GreaterThan(0u));
            Assert.That(session.TargetPosition.Y.Raw, Is.Not.Zero,
                "World-owned target simulation must not freeze behind a missing player input.");
        }

        private static PlayerInput BuildLongRunInput(uint tick)
        {
            short horizontal = (short)(((tick / 300u) & 1u) == 0u ? 26000 : -26000);
            short vertical = (short)(((tick / 180u) & 1u) == 0u ? 6000 : -9000);
            byte buttons = 0;
            if (tick % 240u == 1u) buttons |= (byte)InputButtons.Jump;
            if (tick % 97u == 1u) buttons |= (byte)InputButtons.Fire;
            return new PlayerInput(tick, horizontal, vertical, buttons);
        }

        private static PlayerInput BuildRecoveryInput(uint tick)
        {
            short horizontal = (short)(((tick / 18u) & 1u) == 0u ? 18000 : -12000);
            short vertical = (short)(((tick / 13u) & 1u) == 0u ? 7000 : -5000);
            byte buttons = tick % 31u == 1u ? (byte)InputButtons.Jump : (byte)InputButtons.None;
            return new PlayerInput(tick, horizontal, vertical, buttons);
        }

        private static void AssertStateBitIdentical(EntityState expected, EntityState actual)
        {
            Assert.That(actual.Tick, Is.EqualTo(expected.Tick));
            Assert.That(actual.Position.X.Raw, Is.EqualTo(expected.Position.X.Raw));
            Assert.That(actual.Position.Y.Raw, Is.EqualTo(expected.Position.Y.Raw));
            Assert.That(actual.Velocity.X.Raw, Is.EqualTo(expected.Velocity.X.Raw));
            Assert.That(actual.Velocity.Y.Raw, Is.EqualTo(expected.Velocity.Y.Raw));
            Assert.That(actual.Height.Raw, Is.EqualTo(expected.Height.Raw));
            Assert.That(actual.VerticalVelocity.Raw, Is.EqualTo(expected.VerticalVelocity.Raw));
            Assert.That(actual.Facing.Raw, Is.EqualTo(expected.Facing.Raw));
        }

        /// <summary>
        /// Test seam with immediate client input delivery and a fixed server snapshot delay.
        /// It isolates reconciliation from KCP retransmission randomness while retaining a real packet boundary.
        /// </summary>
        private sealed class SnapshotDelayTransport : ISyncTransport
        {
            private readonly Queue<byte[]> _clientToServer = new Queue<byte[]>();
            private readonly Queue<ScheduledPacket> _serverToClient = new Queue<ScheduledPacket>();
            private readonly uint _snapshotDelaySteps;
            private uint _step;
            private long _sent;
            private long _delivered;
            private long _bytesSent;
            private int _highWatermark;

            public SnapshotDelayTransport(uint snapshotDelaySteps)
            {
                _snapshotDelaySteps = snapshotDelaySteps;
            }

            public NetworkStats Stats => new NetworkStats(
                _sent,
                _delivered,
                0L,
                _bytesSent,
                _clientToServer.Count + _serverToClient.Count,
                _highWatermark);

            public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
            {
            }

            public void Advance(int milliseconds)
            {
                if (milliseconds > 0)
                {
                    _step++;
                }
            }

            public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
            {
                byte[] copy = new byte[payload.Length];
                payload.CopyTo(copy);
                if (direction == NetworkDirection.ClientToServer)
                {
                    _clientToServer.Enqueue(copy);
                }
                else
                {
                    _serverToClient.Enqueue(new ScheduledPacket(_step + _snapshotDelaySteps, copy));
                }

                _sent++;
                _bytesSent += payload.Length;
                int queued = _clientToServer.Count + _serverToClient.Count;
                if (queued > _highWatermark)
                {
                    _highWatermark = queued;
                }
                return true;
            }

            public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
            {
                byte[] payload;
                if (direction == NetworkDirection.ClientToServer)
                {
                    if (_clientToServer.Count == 0)
                    {
                        length = 0;
                        return false;
                    }
                    payload = _clientToServer.Peek();
                }
                else
                {
                    if (_serverToClient.Count == 0 || _serverToClient.Peek().DeliveryStep > _step)
                    {
                        length = 0;
                        return false;
                    }
                    payload = _serverToClient.Peek().Payload;
                }

                if (payload.Length > destination.Length)
                {
                    length = 0;
                    return false;
                }

                if (direction == NetworkDirection.ClientToServer)
                {
                    _clientToServer.Dequeue();
                }
                else
                {
                    _serverToClient.Dequeue();
                }

                new ReadOnlySpan<byte>(payload).CopyTo(destination);
                length = payload.Length;
                _delivered++;
                return true;
            }

            private readonly struct ScheduledPacket
            {
                public readonly uint DeliveryStep;
                public readonly byte[] Payload;

                public ScheduledPacket(uint deliveryStep, byte[] payload)
                {
                    DeliveryStep = deliveryStep;
                    Payload = payload;
                }
            }
        }

        private sealed class DropClientInputsTransport : ISyncTransport
        {
            private readonly Queue<byte[]> _snapshots = new Queue<byte[]>();
            private long _sent;
            private long _delivered;
            private long _dropped;
            private long _bytesSent;

            public NetworkStats Stats => new NetworkStats(_sent, _delivered, _dropped, _bytesSent, _snapshots.Count, _snapshots.Count);

            public void Configure(int baseLatencyMs, int jitterMs, int lossPercent)
            {
            }

            public void Advance(int milliseconds)
            {
            }

            public bool Send(NetworkDirection direction, ReadOnlySpan<byte> payload)
            {
                _sent++;
                _bytesSent += payload.Length;
                if (direction == NetworkDirection.ClientToServer)
                {
                    _dropped++;
                    return false;
                }

                byte[] copy = new byte[payload.Length];
                payload.CopyTo(copy);
                _snapshots.Enqueue(copy);
                return true;
            }

            public bool TryReceive(NetworkDirection direction, Span<byte> destination, out int length)
            {
                if (direction != NetworkDirection.ServerToClient || _snapshots.Count == 0)
                {
                    length = 0;
                    return false;
                }

                byte[] payload = _snapshots.Peek();
                if (payload.Length > destination.Length)
                {
                    length = 0;
                    return false;
                }

                _snapshots.Dequeue();
                new ReadOnlySpan<byte>(payload).CopyTo(destination);
                length = payload.Length;
                _delivered++;
                return true;
            }
        }
    }
}
