using NUnit.Framework;

namespace KcpSyncCore.Runtime.Tests
{
    public sealed class NetworkLaunchOptionsTests
    {
        [Test]
        public void Parse_DefaultsToLoopbackWithoutChangingExistingEditorWorkflow()
        {
            NetworkLaunchOptions options = NetworkLaunchOptions.Parse(System.Array.Empty<string>());

            Assert.That(options.Mode, Is.EqualTo(NetworkLaunchMode.Loopback));
            Assert.That(options.Host, Is.EqualTo(NetworkLaunchOptions.DefaultAddress));
            Assert.That(options.BindAddress, Is.EqualTo(NetworkLaunchOptions.DefaultAddress));
            Assert.That(options.Port, Is.EqualTo(NetworkLaunchOptions.DefaultPort));
        }

        [Test]
        public void Parse_RecognizesClientAndDedicatedServerArguments()
        {
            NetworkLaunchOptions client = NetworkLaunchOptions.Parse(new[]
            {
                "--kcp-client=localhost:9011"
            });
            Assert.That(client.Mode, Is.EqualTo(NetworkLaunchMode.UdpClient));
            Assert.That(client.Host, Is.EqualTo("localhost"));
            Assert.That(client.Port, Is.EqualTo(9011));

            NetworkLaunchOptions server = NetworkLaunchOptions.Parse(new[]
            {
                "--kcp-server",
                "--kcp-bind=0.0.0.0",
                "--kcp-port=9022"
            });
            Assert.That(server.Mode, Is.EqualTo(NetworkLaunchMode.DedicatedServer));
            Assert.That(server.BindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(server.Port, Is.EqualTo(9022));
        }

        [Test]
        public void Parse_InvalidPortKeepsSafeDefault()
        {
            NetworkLaunchOptions options = NetworkLaunchOptions.Parse(new[]
            {
                "--kcp-client=127.0.0.1:99999",
                "--kcp-port=0"
            });

            Assert.That(options.Mode, Is.EqualTo(NetworkLaunchMode.UdpClient));
            Assert.That(options.Host, Is.EqualTo("127.0.0.1"));
            Assert.That(options.Port, Is.EqualTo(NetworkLaunchOptions.DefaultPort));
        }

        [Test]
        public void Parse_ConflictingRoleFlagsAlwaysPreferDedicatedServer()
        {
            NetworkLaunchOptions first = NetworkLaunchOptions.Parse(new[]
            {
                "--kcp-server",
                "--kcp-client=10.1.2.3:9000"
            });
            NetworkLaunchOptions second = NetworkLaunchOptions.Parse(new[]
            {
                "--kcp-client=10.1.2.3:9000",
                "--kcp-server"
            });

            Assert.That(first.Mode, Is.EqualTo(NetworkLaunchMode.DedicatedServer));
            Assert.That(second.Mode, Is.EqualTo(NetworkLaunchMode.DedicatedServer));
            Assert.That(first.Port, Is.EqualTo(9000));
            Assert.That(second.Port, Is.EqualTo(9000));
        }
    }
}
