using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;

namespace KcpSyncCore.Sync
{
    /// <summary>
    /// Unity 表现层所需的最小客户端同步契约。调用方只读取客户端已经观察到的权威结果，
    /// 因而同一套表现代码可以在本地回环 Demo 与独立远端客户端之间切换。
    /// </summary>
    public interface IClientSyncSession
    {
        bool PredictionEnabled { get; set; }
        uint LocalTick { get; }
        uint ObservedServerWorldTick { get; }
        uint ServerAckTick { get; }
        EntityState PredictedState { get; }
        EntityState RawInterpolatedState { get; }
        EntityState AuthoritativeState { get; }
        FpVector2 TargetPosition { get; }
        int CorrectionCount { get; }
        int HitCount { get; }
        uint LastHitTick { get; }
        Fp LastCorrectionError { get; }

        /// <summary>
        /// 最近一次固定 Tick 在当前线程产生的字节数。构造/JIT/协议栈预热期返回 0；
        /// 稳态样本覆盖具体实现 Step 内的全部同步核心工作。远端客户端实现包含传输推进、
        /// 预测、序列化、收包、校正与插值；本地回环 facade 还包含权威端模拟。
        /// </summary>
        long CoreAllocatedBytesLastTick { get; }

        NetworkStats Stats { get; }
        Fp PlaybackSpeed { get; }
        Fp SnapshotBufferDepth { get; }
        int ClientHistoryOverflowCount { get; }

        /// <summary>
        /// 仅本地回环 facade 能直接提供真实服务端计数。独立远端客户端在协议尚未同步此诊断值时返回 0。
        /// </summary>
        int ServerInputOverflowCount { get; }

        long InputFramesResent { get; }

        void ConfigureNetwork(int latencyMs, int jitterMs, int lossPercent);
        void Step(in PlayerInput sampledInput);
    }
}
