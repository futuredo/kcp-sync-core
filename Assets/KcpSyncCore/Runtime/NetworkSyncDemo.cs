using System;
using KcpSyncCore.Math;
using KcpSyncCore.Networking;
using KcpSyncCore.Protocol;
using KcpSyncCore.Simulation;
using KcpSyncCore.Sync;
using UnityEngine;
using UnityEngine.Rendering;

namespace KcpSyncCore.Runtime
{
    /// <summary>
    /// Unity 侧只负责输入采样与表现。IClientSyncSession 独占逻辑时间、确定性状态和网络推进；
    /// 本组件以固定 Tick 注入量化输入，再把只读状态快照投影到 Transform。
    /// Unity is deliberately only a presenter; deterministic simulation stays inside SyncSession.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NetworkSyncDemo : MonoBehaviour
    {
        private const float LogicStep = 1f / 60f;
        private const float PredictedLaneZ = 3.65f;
        private const float SnapshotLaneZ = -3.65f;
        private const byte JumpButton = 1 << 0;
        private const byte FireButton = 1 << 1;

        [Header("Weak network defaults")]
        [SerializeField, Range(0, 300)] private int latencyMs = 105;
        [SerializeField, Range(0, 120)] private int jitterMs = 38;
        [SerializeField, Range(0, 35)] private int lossPercent = 5;

        private IClientSyncSession _session;
        private SyncSession _loopbackSession;
        private UdpKcpClientTransport _udpClientTransport;
        private NetworkLaunchOptions _launchOptions;
        private DemoVisualFactory.Palette _palette;
        private DemoVisualFactory.ArenaView _arenaView;
        private Transform _visualRoot;
        private Transform _predictedAvatar;
        private Transform _snapshotAvatar;
        private Transform _authorityGhost;
        private Transform _predictedTarget;
        private Transform _snapshotTarget;
        private Transform _impactPulse;
        private LineRenderer _correctionLine;
        private DemoProjectilePool _projectilePool;
        private DemoHud _hud;
        private Vector3 _predictedVisualPosition;
        private Vector3 _predictedSmoothVelocity;
        private float _tickAccumulator;
        private float _impactStrength;
        private float _correctionPulse;
        private float _fps = 60f;
        private int _lastCorrectionCount;
        private int _lastObservedHitCount;
        private bool _jumpQueued;
        private bool _fireQueued;
        private UdpConnectionState _lastUdpConnectionState;
        private bool _hasReportedUdpConnectionState;
        private float _nextUdpTelemetryLogTime;

        /// <summary>表现层只依赖客户端可见合同，不会因运行模式切换而获得服务端内部状态。</summary>
        public IClientSyncSession Session => _session;

        /// <summary>仅本地回环模式非空，用于 Editor 诊断和显式的权威误差注入。</summary>
        public SyncSession LoopbackSession => _loopbackSession;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureDemoExists()
        {
            NetworkLaunchOptions options = NetworkLaunchOptions.Parse(Environment.GetCommandLineArgs());
            if (options.Mode == NetworkLaunchMode.DedicatedServer) return;
            if (FindFirstObjectByType<NetworkSyncDemo>() != null) return;
            GameObject bootstrap = new GameObject("KCP Sync Core Demo");
            bootstrap.AddComponent<NetworkSyncDemo>();
        }

        private void Awake()
        {
            _launchOptions = NetworkLaunchOptions.Parse(Environment.GetCommandLineArgs());
            // Dedicated Server 的场景里仍保留同一个 bootstrap 组件，但绝不创建 Camera、HUD 或预测客户端。
            if (_launchOptions.Mode == NetworkLaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }

            Application.runInBackground = true;
            Application.targetFrameRate = 120;
            QualitySettings.vSyncCount = 0;

            DemoLocalization.Initialize();
            if (_launchOptions.Mode == NetworkLaunchMode.UdpClient)
            {
                _udpClientTransport = new UdpKcpClientTransport(_launchOptions.Host, _launchOptions.Port);
                _session = new RemoteClientSession(_udpClientTransport);
                latencyMs = 0;
                jitterMs = 0;
                lossPercent = 0;
                Debug.Log($"[KCP Sync Client] connecting remote={_launchOptions.Host}:{_launchOptions.Port} localPort={_udpClientTransport.LocalPort}");
            }
            else
            {
                _loopbackSession = new SyncSession();
                _session = _loopbackSession;
                _session.ConfigureNetwork(latencyMs, jitterMs, lossPercent);
            }

            _hud = new DemoHud();
            BuildPresentation();
        }

        private void Update()
        {
            // Update 只采样输入和刷新表现；逻辑推进仍由下面的固定 60 Hz 累加器驱动。
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            _fps = Mathf.Lerp(_fps, dt > 0.0001f ? 1f / dt : _fps, 0.05f);
            ReadHotkeys();
            AdvanceLogic(dt);
            ReportUdpConnection();
            PresentState(dt);

            if (_projectilePool.Tick(dt)) _impactStrength = 1f;
            _impactStrength = Mathf.MoveTowards(_impactStrength, 0f, dt * 2.7f);
            _correctionPulse = Mathf.MoveTowards(_correctionPulse, 0f, dt * 1.8f);
            AnimateTargets();
        }

        private void OnGUI()
        {
            if (_session == null || _hud == null) return;
            DemoHudData data = BuildHudData();
            bool networkChanged = _hud.Draw(data, ref latencyMs, ref jitterMs, ref lossPercent, out bool languageToggleRequested);
            if (networkChanged && _loopbackSession != null)
            {
                _loopbackSession.ConfigureNetwork(latencyMs, jitterMs, lossPercent);
            }
            if (languageToggleRequested)
            {
                ToggleLanguage();
            }
        }

        private void ReadHotkeys()
        {
            if (Input.GetKeyDown(KeyCode.J)) _jumpQueued = true;
            if (Input.GetKeyDown(KeyCode.Space))
            {
                _fireQueued = true;
                SpawnPredictedProjectileFeedback();
            }

            if (Input.GetKeyDown(KeyCode.P))
            {
                _session.PredictionEnabled = !_session.PredictionEnabled;
            }
            if (Input.GetKeyDown(KeyCode.L)) ToggleLanguage();

            if (Input.GetKeyDown(KeyCode.R))
            {
                // 真实 UDP 客户端不能跨进程直接修改服务端状态；R 只是回环沙盒的可控测试钩子。
                if (_loopbackSession != null)
                {
                    FpVector2 correction = new FpVector2(Fp.FromFloat(1.35f), Fp.FromFloat(-0.55f));
                    _loopbackSession.InjectAuthorityCorrection(correction);
                    _correctionPulse = 1f;
                }
            }

            if (Input.GetKeyDown(KeyCode.F1)) ApplyNetworkPreset(18, 2, 0);
            if (Input.GetKeyDown(KeyCode.F2)) ApplyNetworkPreset(105, 38, 5);
            if (Input.GetKeyDown(KeyCode.F3)) ApplyNetworkPreset(200, 80, 12);
        }

        private void AdvanceLogic(float deltaTime)
        {
            _tickAccumulator += deltaTime;
            int safety = 0;
            while (_tickAccumulator >= LogicStep && safety++ < 8)
            {
                _tickAccumulator -= LogicStep;
                // 连续按键每个逻辑 Tick 重新采样；Jump/Fire 则用队列把 Update 边沿可靠地跨到下一个 Tick。
                float horizontal = 0f;
                float vertical = 0f;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) horizontal -= 1f;
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) horizontal += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) vertical -= 1f;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) vertical += 1f;
                float sqrMagnitude = horizontal * horizontal + vertical * vertical;
                if (sqrMagnitude > 1f)
                {
                    float inverseLength = 1f / Mathf.Sqrt(sqrMagnitude);
                    horizontal *= inverseLength;
                    vertical *= inverseLength;
                }

                byte buttons = 0;
                if (_jumpQueued) buttons |= JumpButton;
                if (_fireQueued) buttons |= FireButton;
                PlayerInput input = new PlayerInput(
                    _session.LocalTick + 1u,
                    QuantizeAxis(horizontal),
                    QuantizeAxis(vertical),
                    buttons);
                _session.Step(in input);
                _jumpQueued = false;
                _fireQueued = false;
            }

            int corrections = _session.CorrectionCount;
            if (corrections != _lastCorrectionCount)
            {
                _lastCorrectionCount = corrections;
                _correctionPulse = 1f;
                _hud.PushError(_session.LastCorrectionError.ToFloat());
            }

            int observedHits = _session.HitCount;
            if (observedHits < _lastObservedHitCount)
            {
                // Fresh-session 重连会重置服务端命中计数，表现层同步换代基线。
                _lastObservedHitCount = observedHits;
            }
            if (observedHits > _lastObservedHitCount)
            {
                // 对照轨弹道必须由已穿过网络的权威命中触发，不用本地延迟参数伪造到达时间。
                int confirmations = Mathf.Min(4, observedHits - _lastObservedHitCount);
                for (int i = 0; i < confirmations; i++) SpawnConfirmedProjectileFeedback();
                _lastObservedHitCount = observedHits;
            }
        }

        private void PresentState(float deltaTime)
        {
            EntityState predictedState = _session.PredictionEnabled ? _session.PredictedState : _session.RawInterpolatedState;
            EntityState rawState = _session.RawInterpolatedState;
            EntityState authorityState = _session.AuthoritativeState;

            Vector3 predictedLogicPosition = ToWorld(predictedState.Position, predictedState.Height, PredictedLaneZ);
            Vector3 rawPosition = ToWorld(rawState.Position, rawState.Height, SnapshotLaneZ);
            Vector3 authorityPosition = ToWorld(authorityState.Position, authorityState.Height, PredictedLaneZ);

            // SmoothDamp 只追赶表现坐标，绝不把平滑结果回写到预测/权威状态，避免污染回滚重演。
            float smoothTime = _correctionPulse > 0f ? 0.1f : 0.045f;
            _predictedVisualPosition = Vector3.SmoothDamp(
                _predictedVisualPosition,
                predictedLogicPosition,
                ref _predictedSmoothVelocity,
                smoothTime,
                60f,
                deltaTime);
            _predictedAvatar.position = _predictedVisualPosition;
            _snapshotAvatar.position = rawPosition;
            _authorityGhost.position = authorityPosition;
            SetFacing(_predictedAvatar, predictedState.Facing);
            SetFacing(_snapshotAvatar, rawState.Facing);
            SetFacing(_authorityGhost, authorityState.Facing);

            Vector3 upperTarget = ToWorld(_session.TargetPosition, Fp.Zero, PredictedLaneZ);
            Vector3 lowerTarget = ToWorld(_session.TargetPosition, Fp.Zero, SnapshotLaneZ);
            _predictedTarget.position = upperTarget;
            _snapshotTarget.position = lowerTarget;

            _correctionLine.enabled = _correctionPulse > 0.001f;
            if (_correctionLine.enabled)
            {
                _correctionLine.SetPosition(0, predictedLogicPosition + Vector3.up * 0.2f);
                _correctionLine.SetPosition(1, authorityPosition + Vector3.up * 0.2f);
                float width = 0.025f + _correctionPulse * 0.08f;
                _correctionLine.startWidth = width;
                _correctionLine.endWidth = width;
            }
        }

        private void AnimateTargets()
        {
            float spin = 42f * Time.unscaledDeltaTime;
            _predictedTarget.Rotate(0f, spin, 0f, Space.Self);
            _snapshotTarget.Rotate(0f, spin, 0f, Space.Self);
            float pulse = 1f + Mathf.Sin(Time.unscaledTime * 4f) * 0.035f + _impactStrength * 0.18f;
            _predictedTarget.localScale = Vector3.one * pulse;
            _snapshotTarget.localScale = Vector3.one * pulse;
            if (_impactPulse != null)
            {
                _impactPulse.position = _predictedTarget.position + Vector3.up * 0.82f;
                _impactPulse.localScale = Vector3.one * (0.2f + (1f - _impactStrength) * 1.7f);
                _impactPulse.gameObject.SetActive(_impactStrength > 0.01f);
            }
        }

        private void SpawnPredictedProjectileFeedback()
        {
            if (_projectilePool == null) return;
            _projectilePool.Spawn(_predictedAvatar.position + Vector3.up * 0.9f, _predictedTarget.position + Vector3.up * 0.82f);
        }

        private void SpawnConfirmedProjectileFeedback()
        {
            if (_projectilePool == null) return;
            _projectilePool.Spawn(
                _snapshotAvatar.position + Vector3.up * 0.9f,
                _snapshotTarget.position + Vector3.up * 0.82f);
        }

        private void ApplyNetworkPreset(int latency, int jitter, int loss)
        {
            if (_loopbackSession == null) return;
            latencyMs = latency;
            jitterMs = jitter;
            lossPercent = loss;
            _loopbackSession.ConfigureNetwork(latencyMs, jitterMs, lossPercent);
        }

        private DemoHudData BuildHudData()
        {
            // HUD 字符串和 IMGUI 自身允许产生表现层分配；CoreAllocatedBytes 只在 SyncSession.Step 内取样，
            // 因而该面板不会篡改“核心热路径 0B GC”的测量语义。
            uint inputLead = _session.LocalTick >= _session.ServerAckTick
                ? _session.LocalTick - _session.ServerAckTick
                : 0u;
            var stats = _session.Stats;
            EntityState hashedState = _session.PredictedState;
            return new DemoHudData
            {
                PredictionEnabled = _session.PredictionEnabled,
                RealUdp = _udpClientTransport != null,
                ConnectionState = _udpClientTransport != null ? _udpClientTransport.State : UdpConnectionState.Connected,
                LocalTick = _session.LocalTick,
                ObservedServerWorldTick = _session.ObservedServerWorldTick,
                ServerAckTick = _session.ServerAckTick,
                InputLead = inputLead,
                CorrectionCount = _session.CorrectionCount,
                HitCount = _session.HitCount,
                LastCorrectionError = _session.LastCorrectionError.ToFloat(),
                CoreAllocatedBytes = _session.CoreAllocatedBytesLastTick,
                PacketsSent = stats.PacketsSent,
                PacketsDelivered = stats.PacketsDelivered,
                PacketsDropped = stats.PacketsDropped,
                QueuedPackets = stats.QueuedPackets,
                QueueHighWatermark = stats.QueueHighWatermark,
                InputFramesResent = _session.InputFramesResent,
                OverflowCount = _session.ClientHistoryOverflowCount + _session.ServerInputOverflowCount,
                StateHash = DeterministicStateHasher.Compute(in hashedState),
                SnapshotBufferDepth = _session.SnapshotBufferDepth.ToFloat(),
                PlaybackSpeed = _session.PlaybackSpeed.ToFloat(),
                Fps = _fps
            };
        }

        private void ReportUdpConnection()
        {
            if (_udpClientTransport == null) return;

            UdpConnectionState state = _udpClientTransport.State;
            if (!_hasReportedUdpConnectionState || state != _lastUdpConnectionState)
            {
                _hasReportedUdpConnectionState = true;
                _lastUdpConnectionState = state;
                Debug.Log(
                    $"[KCP Sync Client] state={state} session={_udpClientTransport.SessionId} " +
                    $"epoch={_udpClientTransport.Epoch} remote={_udpClientTransport.RemoteEndPoint}");
            }

            if (state == UdpConnectionState.Connected && Time.realtimeSinceStartup >= _nextUdpTelemetryLogTime)
            {
                _nextUdpTelemetryLogTime = Time.realtimeSinceStartup + 5f;
                Debug.Log(
                    $"[KCP Sync Client] tick={_session.LocalTick} world={_session.ObservedServerWorldTick} " +
                    $"ack={_session.ServerAckTick} corrections={_session.CorrectionCount}");
            }
        }

        private void OnDestroy()
        {
            _udpClientTransport?.Dispose();
            _udpClientTransport = null;
        }

        private void BuildPresentation()
        {
            // 竞技场、材质和对象池均在启动阶段一次性创建；运行中不依赖场景资产拼装。
            Camera existingCamera = Camera.main;
            if (existingCamera != null) existingCamera.gameObject.SetActive(false);

            _visualRoot = new GameObject("KCP Sync Runtime Presentation").transform;
            _palette = DemoVisualFactory.CreatePalette();
            _arenaView = DemoVisualFactory.CreateArena(_visualRoot, _palette);
            DemoVisualFactory.CreateCamera(_visualRoot);
            DemoVisualFactory.CreateLighting(_visualRoot);

            _predictedAvatar = DemoVisualFactory.CreateAvatar("Predicted player", _visualRoot, _palette.Predicted, false);
            _snapshotAvatar = DemoVisualFactory.CreateAvatar("Raw snapshot player", _visualRoot, _palette.Snapshot, false);
            _authorityGhost = DemoVisualFactory.CreateAvatar("Server authority ghost", _visualRoot, _palette.Authority, true);
            _predictedTarget = DemoVisualFactory.CreateTarget("Predicted lane target", _visualRoot, _palette.Target, _palette.Dark);
            _snapshotTarget = DemoVisualFactory.CreateTarget("Snapshot lane target", _visualRoot, _palette.Target, _palette.Dark);
            _predictedVisualPosition = ToWorld(_session.PredictedState.Position, _session.PredictedState.Height, PredictedLaneZ);
            _predictedAvatar.position = _predictedVisualPosition;

            GameObject correctionObject = new GameObject("Reconciliation error vector");
            correctionObject.transform.SetParent(_visualRoot, false);
            _correctionLine = correctionObject.AddComponent<LineRenderer>();
            _correctionLine.useWorldSpace = true;
            _correctionLine.positionCount = 2;
            _correctionLine.sharedMaterial = _palette.Warning;
            _correctionLine.shadowCastingMode = ShadowCastingMode.Off;
            _correctionLine.receiveShadows = false;
            _correctionLine.enabled = false;

            GameObject impact = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            impact.name = "Pooled impact pulse";
            impact.transform.SetParent(_visualRoot, false);
            impact.GetComponent<Renderer>().sharedMaterial = _palette.Warning;
            impact.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            Collider impactCollider = impact.GetComponent<Collider>();
            if (impactCollider != null) Destroy(impactCollider);
            impact.SetActive(false);
            _impactPulse = impact.transform;

            Transform projectileRoot = new GameObject("Fixed projectile pool [24]").transform;
            projectileRoot.SetParent(_visualRoot, false);
            _projectilePool = new DemoProjectilePool(projectileRoot, _palette.Projectile);
        }

        private void ToggleLanguage()
        {
            DemoLocalization.Toggle();
            _arenaView?.ApplyLanguage();
        }

        private static short QuantizeAxis(float value)
        {
            return (short)Mathf.RoundToInt(Mathf.Clamp(value, -1f, 1f) * short.MaxValue);
        }

        private static Vector3 ToWorld(FpVector2 position, Fp height, float laneZ)
        {
            return new Vector3(position.X.ToFloat(), height.ToFloat(), position.Y.ToFloat() + laneZ);
        }

        private static void SetFacing(Transform target, Fp facing)
        {
            target.rotation = Quaternion.Euler(0f, facing.ToFloat(), 0f);
        }
    }
}
