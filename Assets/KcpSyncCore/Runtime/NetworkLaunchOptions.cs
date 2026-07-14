using System;

namespace KcpSyncCore.Runtime
{
    internal enum NetworkLaunchMode : byte
    {
        Loopback = 0,
        UdpClient = 1,
        DedicatedServer = 2
    }

    /// <summary>
    /// Unity Player 的进程角色只由显式命令行决定。默认继续运行可交互 Loopback Demo，
    /// 因而编辑器工作流和已有构建不会被 Dedicated Server 接入意外改变。
    /// </summary>
    internal readonly struct NetworkLaunchOptions
    {
        public const int DefaultPort = 7777;
        public const string DefaultAddress = "127.0.0.1";

        public readonly NetworkLaunchMode Mode;
        public readonly string Host;
        public readonly string BindAddress;
        public readonly int Port;

        private NetworkLaunchOptions(NetworkLaunchMode mode, string host, string bindAddress, int port)
        {
            Mode = mode;
            Host = host;
            BindAddress = bindAddress;
            Port = port;
        }

        public static NetworkLaunchOptions Parse(string[] arguments)
        {
            NetworkLaunchMode mode = NetworkLaunchMode.Loopback;
            bool serverRequested = false;
            bool clientRequested = false;
            string host = DefaultAddress;
            string bindAddress = DefaultAddress;
            int port = DefaultPort;
            if (arguments == null)
            {
                return new NetworkLaunchOptions(mode, host, bindAddress, port);
            }

            for (int i = 0; i < arguments.Length; i++)
            {
                string argument = arguments[i];
                if (string.IsNullOrEmpty(argument)) continue;
                if (string.Equals(argument, "--kcp-server", StringComparison.OrdinalIgnoreCase))
                {
                    serverRequested = true;
                    continue;
                }

                const string clientPrefix = "--kcp-client=";
                if (argument.StartsWith(clientPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    clientRequested = true;
                    ParseEndpoint(argument.Substring(clientPrefix.Length), ref host, ref port);
                    continue;
                }

                const string hostPrefix = "--kcp-host=";
                if (argument.StartsWith(hostPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = argument.Substring(hostPrefix.Length).Trim();
                    if (candidate.Length > 0) host = candidate;
                    continue;
                }

                const string bindPrefix = "--kcp-bind=";
                if (argument.StartsWith(bindPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = argument.Substring(bindPrefix.Length).Trim();
                    if (candidate.Length > 0) bindAddress = candidate;
                    continue;
                }

                const string portPrefix = "--kcp-port=";
                if (argument.StartsWith(portPrefix, StringComparison.OrdinalIgnoreCase) &&
                    TryParsePort(argument.Substring(portPrefix.Length), out int parsedPort))
                {
                    port = parsedPort;
                }
            }

            // 冲突参数下 Dedicated Server 优先，保证 Server 构建不会意外启动图形和输入层。
            // 生产启动脚本仍应只传入一种角色参数。
            mode = serverRequested
                ? NetworkLaunchMode.DedicatedServer
                : clientRequested ? NetworkLaunchMode.UdpClient : NetworkLaunchMode.Loopback;
            return new NetworkLaunchOptions(mode, host, bindAddress, port);
        }

        private static void ParseEndpoint(string endpoint, ref string host, ref int port)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return;
            string trimmed = endpoint.Trim();
            int separator = trimmed.LastIndexOf(':');
            if (separator > 0 && separator < trimmed.Length - 1)
            {
                string parsedHost = trimmed.Substring(0, separator).Trim();
                if (parsedHost.Length > 0) host = parsedHost;
                if (TryParsePort(trimmed.Substring(separator + 1), out int parsedPort))
                {
                    port = parsedPort;
                }
                return;
            }

            host = trimmed;
        }

        private static bool TryParsePort(string value, out int port)
        {
            return int.TryParse(value, out port) && port > 0 && port <= 65535;
        }
    }
}
