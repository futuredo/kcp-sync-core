using UnityEngine;

namespace KcpSyncCore.Runtime
{
    public enum DemoLanguage : byte
    {
        English = 0,
        ChineseSimplified = 1
    }

    /// <summary>
    /// 只读文本包按功能分组。运行时选择语言只切换两个静态实例的引用，
    /// 不使用 Dictionary、LINQ 或反射，也不会给每帧 UI 增加动态查表成本。
    /// </summary>
    internal readonly struct DemoTextPack
    {
        public readonly HeaderText Header;
        public readonly NetworkText Network;
        public readonly TelemetryText Telemetry;
        public readonly HelpText Help;
        public readonly SceneText Scene;

        public DemoTextPack(HeaderText header, NetworkText network, TelemetryText telemetry, HelpText help, SceneText scene)
        {
            Header = header;
            Network = network;
            Telemetry = telemetry;
            Help = help;
            Scene = scene;
        }
    }

    internal readonly struct HeaderText
    {
        public readonly string Title;
        public readonly string Subtitle;
        public readonly string PredictionOnline;
        public readonly string PredictionBypassed;
        public readonly string SwitchLanguage;
        public readonly string TransportLoopback;
        public readonly string TransportConnecting;
        public readonly string TransportConnected;
        public readonly string TransportTimedOut;

        public HeaderText(
            string title, string subtitle, string predictionOnline, string predictionBypassed, string switchLanguage,
            string transportLoopback, string transportConnecting, string transportConnected, string transportTimedOut)
        {
            Title = title;
            Subtitle = subtitle;
            PredictionOnline = predictionOnline;
            PredictionBypassed = predictionBypassed;
            SwitchLanguage = switchLanguage;
            TransportLoopback = transportLoopback;
            TransportConnecting = transportConnecting;
            TransportConnected = transportConnected;
            TransportTimedOut = transportTimedOut;
        }
    }

    internal readonly struct NetworkText
    {
        public readonly string Title;
        public readonly string BaseLatency;
        public readonly string JitterWindow;
        public readonly string PacketLoss;
        public readonly string Presets;
        public readonly string LanPreset;
        public readonly string MobilePreset;
        public readonly string ChaosPreset;
        public readonly string PacketsTx;
        public readonly string Delivered;
        public readonly string Dropped;
        public readonly string InFlight;
        public readonly string Resent;
        public readonly string QueueHigh;
        public readonly string Overflow;
        public readonly string RealUdpTitle;
        public readonly string RealUdpNote;

        public NetworkText(
            string title, string baseLatency, string jitterWindow, string packetLoss, string presets,
            string lanPreset, string mobilePreset, string chaosPreset, string packetsTx, string delivered,
            string dropped, string inFlight, string resent, string queueHigh, string overflow,
            string realUdpTitle, string realUdpNote)
        {
            Title = title;
            BaseLatency = baseLatency;
            JitterWindow = jitterWindow;
            PacketLoss = packetLoss;
            Presets = presets;
            LanPreset = lanPreset;
            MobilePreset = mobilePreset;
            ChaosPreset = chaosPreset;
            PacketsTx = packetsTx;
            Delivered = delivered;
            Dropped = dropped;
            InFlight = inFlight;
            Resent = resent;
            QueueHigh = queueHigh;
            Overflow = overflow;
            RealUdpTitle = realUdpTitle;
            RealUdpNote = realUdpNote;
        }
    }

    internal readonly struct TelemetryText
    {
        public readonly string Title;
        public readonly string LocalTick;
        public readonly string ServerAck;
        public readonly string InputLead;
        public readonly string TicksUnit;
        public readonly string Corrections;
        public readonly string HitConfirms;
        public readonly string LastCorrectionError;
        public readonly string CoreAllocationPerTick;
        public readonly string JitterBuffer;
        public readonly string FramesUnit;
        public readonly string TimeDilation;
        public readonly string PresentationFps;
        public readonly string FpsUnit;
        public readonly string StateHash;

        public TelemetryText(
            string title, string localTick, string serverAck, string inputLead, string ticksUnit,
            string corrections, string hitConfirms, string lastCorrectionError, string coreAllocationPerTick,
            string jitterBuffer, string framesUnit, string timeDilation, string presentationFps,
            string fpsUnit, string stateHash)
        {
            Title = title;
            LocalTick = localTick;
            ServerAck = serverAck;
            InputLead = inputLead;
            TicksUnit = ticksUnit;
            Corrections = corrections;
            HitConfirms = hitConfirms;
            LastCorrectionError = lastCorrectionError;
            CoreAllocationPerTick = coreAllocationPerTick;
            JitterBuffer = jitterBuffer;
            FramesUnit = framesUnit;
            TimeDilation = timeDilation;
            PresentationFps = presentationFps;
            FpsUnit = fpsUnit;
            StateHash = stateHash;
        }
    }

    internal readonly struct HelpText
    {
        public readonly string Controls;
        public readonly string ArchitectureNote;
        public readonly string PredictedPathActive;
        public readonly string PredictedPathDisabled;
        public readonly string RawPath;

        public HelpText(string controls, string architectureNote, string predictedPathActive, string predictedPathDisabled, string rawPath)
        {
            Controls = controls;
            ArchitectureNote = architectureNote;
            PredictedPathActive = predictedPathActive;
            PredictedPathDisabled = predictedPathDisabled;
            RawPath = rawPath;
        }
    }

    internal readonly struct SceneText
    {
        public readonly string PredictedLane;
        public readonly string SnapshotLane;

        public SceneText(string predictedLane, string snapshotLane)
        {
            PredictedLane = predictedLane;
            SnapshotLane = snapshotLane;
        }
    }

    internal static class DemoLocalization
    {
        private const string PreferenceKey = "KcpSyncCore.DemoLanguage";
        private static readonly DemoTextPack English = new DemoTextPack(
            new HeaderText(
                "KCP // STATE SYNC CORE",
                "DETERMINISTIC TICK · CLIENT PREDICTION · RECONCILIATION · ALLOCATION TELEMETRY",
                "● PREDICTION ONLINE",
                "● PREDICTION BYPASSED",
                "中文",
                "UDP: LOOPBACK",
                "UDP: CONNECTING",
                "UDP: CONNECTED",
                "UDP: TIMED OUT"),
            new NetworkText(
                "WEAK NETWORK INJECTOR", "BASE LATENCY", "JITTER WINDOW", "PACKET LOSS", "PRESETS",
                "F1  LAN", "F2  4G", "F3  CHAOS", "PACKETS TX", "DELIVERED", "DROPPED", "QUEUE DEPTH",
                "RESENT", "QUEUE HIGH", "OVERFLOW",
                "REAL UDP ENDPOINT", "Path conditions are controlled outside this process."),
            new TelemetryText(
                "ROLLBACK TELEMETRY", "LOCAL TICK", "WORLD / INPUT ACK", "INPUT LEAD", "ticks", "CORRECTIONS",
                "HIT CONFIRMS", "LAST CORRECTION ERROR", "CORE ALLOC / TICK", "JITTER BUFFER", "frames",
                "TIME DILATION", "PRESENTATION FPS", "fps", "STATE HASH"),
            new HelpText(
                "WASD / ARROWS  MOVE     J  JUMP     SPACE  FIRE PREDICTED PROJECTILE     R  INJECT CORRECTION (LOOPBACK)     P  TOGGLE PREDICTION     L  中文 / EN",
                "Visual transforms consume injected logic state; deterministic simulation never reads Transform or Update time.",
                "▲ PREDICTED PATH — LOCAL INPUT APPLIED NOW",
                "▲ PREDICTED PATH — DISABLED",
                "▼ RAW PATH — NETWORK ARRIVAL ONLY"),
            new SceneText("CLIENT PREDICTION / ROLLBACK", "DELAYED STATE STREAM / CONTROL"));

        private static readonly DemoTextPack Chinese = new DemoTextPack(
            new HeaderText(
                "KCP // 状态同步核心",
                "确定性 TICK · 客户端预测 · 回滚校正 · 分配监测",
                "● 预测已启用",
                "● 预测已旁路",
                "EN",
                "UDP：本地回环",
                "UDP：正在连接",
                "UDP：已连接",
                "UDP：连接超时"),
            new NetworkText(
                "弱网注入器", "基础延迟", "延迟抖动", "丢包率", "弱网预设",
                "F1  局域网", "F2  4G", "F3  极端弱网", "发包数", "已送达", "已丢弃", "队列深度",
                "重传输入", "队列峰值", "缓冲溢出",
                "真实 UDP 端点", "链路延迟、抖动与丢包由进程外的网络环境控制。"),
            new TelemetryText(
                "回滚遥测", "本地帧", "世界帧 / 输入确认", "输入领先", "帧", "校正次数",
                "命中确认", "最近校正误差", "核心分配 / TICK", "抖动缓冲", "帧",
                "时间膨胀", "表现帧率", "FPS", "状态哈希"),
            new HelpText(
                "WASD / 方向键  移动     J  跳跃     空格  发射预测弹丸     R  注入权威校正（回环）     P  切换预测     L  中 / EN",
                "表现 Transform 只消费逻辑状态；确定性模拟不读取 Transform，也不依赖 Update 时间。",
                "▲ 预测路径 — 本地输入立即生效",
                "▲ 预测路径 — 已关闭",
                "▼ 原始路径 — 仅随网络状态到达"),
            new SceneText("客户端预测 / 回滚校正", "延迟状态流 / 对照组"));

        private static bool _initialized;
        private static DemoLanguage _language;
        private static Font _runtimeFont;

        public static DemoLanguage Language
        {
            get
            {
                Initialize();
                return _language;
            }
        }

        public static DemoTextPack Text
        {
            get
            {
                Initialize();
                return _language == DemoLanguage.ChineseSimplified ? Chinese : English;
            }
        }

        public static Font RuntimeFont
        {
            get
            {
                Initialize();
                return _runtimeFont;
            }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            int saved = PlayerPrefs.GetInt(PreferenceKey, -1);
            if (saved == (int)DemoLanguage.English || saved == (int)DemoLanguage.ChineseSimplified)
            {
                _language = (DemoLanguage)saved;
            }
            else
            {
                SystemLanguage systemLanguage = Application.systemLanguage;
                _language = systemLanguage == SystemLanguage.ChineseSimplified || systemLanguage == SystemLanguage.ChineseTraditional
                    ? DemoLanguage.ChineseSimplified
                    : DemoLanguage.English;
                PlayerPrefs.SetInt(PreferenceKey, (int)_language);
                PlayerPrefs.Save();
            }

            // 随包字体让 Editor/Player 的字形结果可复现，不依赖目标机器是否安装某个中文字体。
            // 该加载只发生一次，HUD 与 TextMesh 共享同一个 Font 和材质。
            _runtimeFont = Resources.Load<Font>("Fonts/NotoSansSC-Variable");
            if (_runtimeFont == null)
            {
                _runtimeFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }
        }

        public static void Toggle()
        {
            Initialize();
            _language = _language == DemoLanguage.English ? DemoLanguage.ChineseSimplified : DemoLanguage.English;
            PlayerPrefs.SetInt(PreferenceKey, (int)_language);
            PlayerPrefs.Save();
        }

    }
}
