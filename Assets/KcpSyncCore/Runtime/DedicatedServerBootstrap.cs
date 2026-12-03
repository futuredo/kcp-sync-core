using System;
using KcpSyncCore.Networking;
using KcpSyncCore.Sync;
using UnityEngine;

namespace KcpSyncCore.Runtime
{
    /// <summary>
    /// Dedicated Server 进程入口。它不创建相机、HUD 或预测角色，只在 60Hz 固定节拍推进
    /// 真实 UDP/KCP 端点与权威模拟。启动参数与客户端构建共享同一个 Player，避免两套协议代码漂移。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DedicatedServerBootstrap : MonoBehaviour
    {
        private const float LogicStep = 1f / 60f;

        private UdpKcpServerTransport _transport;
        private DedicatedServerSession _session;
        private float _tickAccumulator;
        private float _nextTelemetryLogTime;
        private UdpConnectionState _lastConnectionState;
        private bool _hasReportedConnectionState;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InstallForServerMode()
        {
            NetworkLaunchOptions options = NetworkLaunchOptions.Parse(Environment.GetCommandLineArgs());
            if (options.Mode != NetworkLaunchMode.DedicatedServer) return;
            if (FindFirstObjectByType<DedicatedServerBootstrap>() != null) return;

            GameObject bootstrap = new GameObject("KCP Sync Dedicated Server");
            DontDestroyOnLoad(bootstrap);
            bootstrap.AddComponent<DedicatedServerBootstrap>();
        }

        private void Awake()
        {
            NetworkLaunchOptions options = NetworkLaunchOptions.Parse(Environment.GetCommandLineArgs());
            if (options.Mode != NetworkLaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }

            Application.runInBackground = true;
            Application.targetFrameRate = 120;
            QualitySettings.vSyncCount = 0;

            _transport = new UdpKcpServerTransport(options.Port, options.BindAddress);
            _session = new DedicatedServerSession(_transport);
            Debug.Log(
                $"[KCP Sync Server] listening bind={options.BindAddress}:{_transport.LocalPort} " +
                $"mode=single-peer tickRate=60 snapshotRate=20");
        }

        private void Update()
        {
            if (_session == null) return;

            _tickAccumulator += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            int safety = 0;
            while (_tickAccumulator >= LogicStep && safety++ < 8)
            {
                _tickAccumulator -= LogicStep;
                _session.Step();
            }

            ReportConnectionAndTelemetry();
        }

        private void ReportConnectionAndTelemetry()
        {
            UdpConnectionState state = _transport.State;
            if (!_hasReportedConnectionState || state != _lastConnectionState)
            {
                _hasReportedConnectionState = true;
                _lastConnectionState = state;
                Debug.Log(
                    $"[KCP Sync Server] state={state} session={_transport.SessionId} " +
                    $"epoch={_transport.Epoch} remote={_transport.RemoteEndPoint}");
            }

            if (state == UdpConnectionState.Connected && Time.realtimeSinceStartup >= _nextTelemetryLogTime)
            {
                _nextTelemetryLogTime = Time.realtimeSinceStartup + 5f;
                NetworkStats stats = _session.Stats;
                Debug.Log(
                    $"[KCP Sync Server] world={_session.ServerWorldTick} ack={_session.LastProcessedInputTick} " +
                    $"hits={_session.HitCount} tx={stats.PacketsSent} delivered={stats.PacketsDelivered}");
            }
        }

        private void OnDestroy()
        {
            _transport?.Dispose();
            _transport = null;
            _session = null;
        }
    }
}
