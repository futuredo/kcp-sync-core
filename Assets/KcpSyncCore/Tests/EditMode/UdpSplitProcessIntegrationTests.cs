using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Sync;
using NUnit.Framework;

namespace KcpSyncCore.Tests
{
    /// <summary>
    /// 真实 localhost Socket 端到端竖切测试：两个 Runner 不共享任何角色状态，
    /// 输入必须经 UDP/KCP 到达权威端，快照再经不可靠 UDP 返回客户端。
    /// </summary>
    public sealed class UdpSplitProcessIntegrationTests
    {
        [Test]
        public void LocalhostEndpoints_RunPredictionAuthorityAndObservedHitPipeline()
        {
            using (var serverTransport = new UdpKcpServerTransport(0, "127.0.0.1", sessionSeed: 0x51A7EUL))
            using (var clientTransport = new UdpKcpClientTransport(
                       "127.0.0.1",
                       serverTransport.LocalPort,
                       localPort: 0,
                       clientNonce: 0xC11E17UL))
            {
                var client = new RemoteClientSession(clientTransport);
                var server = new DedicatedServerSession(serverTransport);

                for (int frame = 0; frame < 900 && client.ServerAckTick < 180u; frame++)
                {
                    byte buttons = frame % 45 == 20 ? (byte)InputButtons.Fire : (byte)InputButtons.None;
                    var input = new PlayerInput(0u, 26000, -9000, buttons);
                    client.Step(in input);
                    server.Step();
                }

                Assert.That(clientTransport.State, Is.EqualTo(UdpConnectionState.Connected));
                Assert.That(serverTransport.State, Is.EqualTo(UdpConnectionState.Connected));
                Assert.That(clientTransport.SessionId, Is.Not.Zero.And.EqualTo(serverTransport.SessionId));
                Assert.That(clientTransport.Epoch, Is.Not.Zero.And.EqualTo(serverTransport.Epoch));
                Assert.That(clientTransport.ConversationId, Is.Not.Zero.And.EqualTo(serverTransport.ConversationId));

                Assert.That(client.LocalTick, Is.GreaterThan(180u));
                Assert.That(server.ServerWorldTick, Is.GreaterThan(180u));
                Assert.That(server.LastProcessedInputTick, Is.GreaterThanOrEqualTo(180u));
                Assert.That(client.ServerAckTick, Is.GreaterThanOrEqualTo(180u));
                Assert.That(client.ObservedServerWorldTick, Is.GreaterThan(0u));
                Assert.That(server.LastProcessedInputTick, Is.GreaterThanOrEqualTo(client.ServerAckTick));
                Assert.That(client.AuthoritativeState.Tick, Is.EqualTo(client.ServerAckTick));

                Assert.That(server.HitCount, Is.GreaterThan(0));
                Assert.That(client.HitCount, Is.GreaterThan(0),
                    "The client may only observe hit confirmation after a server snapshot crosses the UDP boundary.");
                Assert.That(client.Stats.PacketsDelivered, Is.GreaterThan(0));
                Assert.That(server.Stats.PacketsDelivered, Is.GreaterThan(0));
            }
        }
    }
}
