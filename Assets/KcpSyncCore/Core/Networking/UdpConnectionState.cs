using System.Net;

namespace KcpSyncCore.Networking
{
    /// <summary>真实 UDP 端点对外暴露的生命周期状态。</summary>
    public enum UdpConnectionState
    {
        Connecting = 0,
        Connected = 1,
        TimedOut = 2,
        Disposed = 3
    }

    /// <summary>
    /// 只读连接诊断面。会话 ID 与 Epoch 共同隔离重连前后的迟到数据报，
    /// 避免旧 KCP 段或旧快照污染新会话。
    /// </summary>
    public interface IUdpConnectionInfo
    {
        UdpConnectionState State { get; }
        ulong SessionId { get; }
        uint Epoch { get; }
        int LocalPort { get; }
        EndPoint RemoteEndPoint { get; }
    }
}
