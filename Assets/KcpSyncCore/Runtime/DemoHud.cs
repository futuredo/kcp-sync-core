using KcpSyncCore.Networking;
using UnityEngine;

namespace KcpSyncCore.Runtime
{
    internal struct DemoHudData
    {
        public bool PredictionEnabled;
        public bool RealUdp;
        public UdpConnectionState ConnectionState;
        public uint LocalTick;
        public uint ObservedServerWorldTick;
        public uint ServerAckTick;
        public uint InputLead;
        public int CorrectionCount;
        public int HitCount;
        public float LastCorrectionError;
        public long CoreAllocatedBytes;
        public long PacketsSent;
        public long PacketsDelivered;
        public long PacketsDropped;
        public int QueuedPackets;
        public int QueueHighWatermark;
        public long InputFramesResent;
        public int OverflowCount;
        public ulong StateHash;
        public float PlaybackSpeed;
        public float SnapshotBufferDepth;
        public float Fps;
    }

    /// <summary>
    /// IMGUI 是可替换的观测面板，不属于同步核心。动态数值格式化发生在 OnGUI，
    /// SyncSession 的 GC 计数则严格包围 Step，因此二者的分配口径不会混淆。
    /// </summary>
    internal sealed class DemoHud
    {
        private const int GraphSamples = 72;
        private readonly float[] _errorGraph = new float[GraphSamples];
        private int _graphCursor;
        private GUIStyle _panel;
        private GUIStyle _title;
        private GUIStyle _subtitle;
        private GUIStyle _label;
        private GUIStyle _value;
        private GUIStyle _cyanValue;
        private GUIStyle _amberValue;
        private GUIStyle _button;
        private GUIStyle _badgeOn;
        private GUIStyle _badgeOff;
        private GUIStyle _mini;
        private GUIStyle _hashValue;
        private bool _initialized;

        public void PushError(float error)
        {
            _errorGraph[_graphCursor] = Mathf.Clamp(error, 0f, 1.25f);
            _graphCursor = (_graphCursor + 1) % GraphSamples;
        }

        public bool Draw(DemoHudData data, ref int latencyMs, ref int jitterMs, ref int lossPercent, out bool languageToggleRequested)
        {
            EnsureStyles();
            DemoTextPack text = DemoLocalization.Text;
            float scale = Mathf.Clamp(Screen.height / 900f, 0.78f, 1.15f);
            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            float height = Screen.height / scale;
            bool networkChanged = false;
            languageToggleRequested = false;

            Rect header = new Rect(18f, 16f, width - 36f, 66f);
            GUI.Box(header, GUIContent.none, _panel);
            GUI.Label(new Rect(38f, 24f, 520f, 28f), text.Header.Title, _title);
            GUI.Label(new Rect(39f, 51f, 650f, 20f), text.Header.Subtitle, _subtitle);
            GUI.Label(
                new Rect(width - 570f, 31f, 200f, 34f),
                GetTransportLabel(data.RealUdp, data.ConnectionState, in text.Header),
                data.RealUdp && data.ConnectionState != UdpConnectionState.Connected ? _badgeOff : _badgeOn);
            if (GUI.Button(new Rect(width - 355f, 32f, 92f, 28f), text.Header.SwitchLanguage, _button))
            {
                languageToggleRequested = true;
            }
            GUI.Label(new Rect(width - 250f, 31f, 210f, 34f), data.PredictionEnabled ? text.Header.PredictionOnline : text.Header.PredictionBypassed, data.PredictionEnabled ? _badgeOn : _badgeOff);

            DrawNetworkPanel(data, ref latencyMs, ref jitterMs, ref lossPercent, ref networkChanged, in text.Network);
            DrawTelemetryPanel(data, width, in text.Telemetry);
            DrawFooter(width, height, in text.Help);
            DrawLaneBadges(width, height, data.PredictionEnabled, in text.Help);

            GUI.matrix = oldMatrix;
            return networkChanged;
        }

        private void DrawNetworkPanel(DemoHudData data, ref int latencyMs, ref int jitterMs, ref int lossPercent, ref bool changed, in NetworkText text)
        {
            Rect panel = new Rect(18f, 96f, 330f, 442f);
            GUI.Box(panel, GUIContent.none, _panel);
            GUI.Label(new Rect(38f, 112f, 280f, 24f), data.RealUdp ? text.RealUdpTitle : text.Title, _subtitle);
            bool previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && !data.RealUdp;
            GUI.Label(new Rect(38f, 142f, 190f, 20f), text.BaseLatency, _label);
            GUI.Label(new Rect(242f, 140f, 78f, 22f), latencyMs + " ms", _cyanValue);
            int nextLatency = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(38f, 166f, 282f, 18f), latencyMs, 0f, 300f));
            GUI.Label(new Rect(38f, 196f, 190f, 20f), text.JitterWindow, _label);
            GUI.Label(new Rect(242f, 194f, 78f, 22f), "±" + jitterMs + " ms", _cyanValue);
            int nextJitter = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(38f, 220f, 282f, 18f), jitterMs, 0f, 120f));
            GUI.Label(new Rect(38f, 250f, 190f, 20f), text.PacketLoss, _label);
            GUI.Label(new Rect(242f, 248f, 78f, 22f), lossPercent + " %", _amberValue);
            int nextLoss = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(38f, 274f, 282f, 18f), lossPercent, 0f, 35f));

            if (nextLatency != latencyMs || nextJitter != jitterMs || nextLoss != lossPercent)
            {
                latencyMs = nextLatency;
                jitterMs = nextJitter;
                lossPercent = nextLoss;
                changed = true;
            }

            if (data.RealUdp)
            {
                GUI.enabled = previousEnabled;
                GUI.Label(new Rect(38f, 306f, 282f, 54f), text.RealUdpNote, _mini);
            }
            else
            {
                GUI.Label(new Rect(38f, 306f, 280f, 20f), text.Presets, _label);
                if (GUI.Button(new Rect(38f, 332f, 86f, 31f), text.LanPreset, _button))
                {
                    latencyMs = 18; jitterMs = 2; lossPercent = 0; changed = true;
                }
                if (GUI.Button(new Rect(134f, 332f, 86f, 31f), text.MobilePreset, _button))
                {
                    latencyMs = 105; jitterMs = 38; lossPercent = 5; changed = true;
                }
                if (GUI.Button(new Rect(230f, 332f, 90f, 31f), text.ChaosPreset, _button))
                {
                    latencyMs = 200; jitterMs = 80; lossPercent = 12; changed = true;
                }

                GUI.enabled = previousEnabled;
            }

            GUI.Label(new Rect(38f, 386f, 142f, 20f), text.PacketsTx, _label);
            GUI.Label(new Rect(184f, 384f, 136f, 22f), data.PacketsSent.ToString("N0"), _value);
            GUI.Label(new Rect(38f, 412f, 142f, 20f), text.Delivered, _label);
            GUI.Label(new Rect(184f, 410f, 136f, 22f), data.PacketsDelivered.ToString("N0"), _cyanValue);
            GUI.Label(new Rect(38f, 438f, 142f, 20f), text.Dropped, _label);
            GUI.Label(new Rect(184f, 436f, 136f, 22f), data.PacketsDropped.ToString("N0"), _amberValue);
            GUI.Label(new Rect(38f, 464f, 142f, 20f), text.InFlight, _label);
            GUI.Label(new Rect(184f, 462f, 136f, 22f), data.QueuedPackets.ToString(), _value);
            GUI.Label(new Rect(38f, 500f, 282f, 18f), text.Resent + " " + data.InputFramesResent.ToString("N0") + "  ·  " + text.QueueHigh + " " + data.QueueHighWatermark + "  ·  " + text.Overflow + " " + data.OverflowCount, data.OverflowCount == 0 ? _mini : _amberValue);
        }

        private void DrawTelemetryPanel(DemoHudData data, float screenWidth, in TelemetryText text)
        {
            float x = screenWidth - 348f;
            Rect panel = new Rect(x, 96f, 330f, 442f);
            GUI.Box(panel, GUIContent.none, _panel);
            GUI.Label(new Rect(x + 20f, 112f, 280f, 24f), text.Title, _subtitle);

            GUI.Label(new Rect(x + 20f, 150f, 136f, 20f), text.LocalTick, _label);
            GUI.Label(new Rect(x + 160f, 146f, 140f, 26f), data.LocalTick.ToString(), _cyanValue);
            GUI.Label(new Rect(x + 20f, 178f, 136f, 20f), text.ServerAck, _label);
            // 同时显示世界时钟与玩家输入确认，直观暴露二者在弱网下相互独立的语义。
            GUI.Label(new Rect(x + 160f, 174f, 140f, 26f), data.ObservedServerWorldTick + " / " + data.ServerAckTick, _value);
            GUI.Label(new Rect(x + 20f, 206f, 136f, 20f), text.InputLead, _label);
            GUI.Label(new Rect(x + 160f, 202f, 140f, 26f), data.InputLead + " " + text.TicksUnit, _amberValue);
            GUI.Label(new Rect(x + 20f, 234f, 136f, 20f), text.Corrections, _label);
            GUI.Label(new Rect(x + 160f, 230f, 140f, 26f), data.CorrectionCount.ToString(), _value);
            GUI.Label(new Rect(x + 20f, 262f, 136f, 20f), text.HitConfirms, _label);
            GUI.Label(new Rect(x + 160f, 258f, 140f, 26f), data.HitCount.ToString(), _value);

            GUI.Label(new Rect(x + 20f, 298f, 200f, 20f), text.LastCorrectionError, _label);
            GUI.Label(new Rect(x + 214f, 294f, 86f, 26f), data.LastCorrectionError.ToString("0.000") + " m", data.LastCorrectionError > 0.05f ? _amberValue : _cyanValue);
            DrawErrorGraph(new Rect(x + 20f, 326f, 280f, 66f));

            GUI.Label(new Rect(x + 20f, 407f, 172f, 20f), text.CoreAllocationPerTick, _label);
            GUI.Label(new Rect(x + 190f, 403f, 110f, 26f), data.CoreAllocatedBytes + " B", data.CoreAllocatedBytes == 0 ? _cyanValue : _amberValue);
            GUI.Label(new Rect(x + 20f, 435f, 172f, 20f), text.JitterBuffer, _label);
            GUI.Label(new Rect(x + 190f, 431f, 110f, 26f), data.SnapshotBufferDepth.ToString("0.0") + " " + text.FramesUnit, _value);
            GUI.Label(new Rect(x + 20f, 463f, 172f, 20f), text.TimeDilation, _label);
            GUI.Label(new Rect(x + 190f, 459f, 110f, 26f), data.PlaybackSpeed.ToString("0.000") + "x", _value);
            GUI.Label(new Rect(x + 20f, 491f, 172f, 20f), text.PresentationFps, _label);
            GUI.Label(new Rect(x + 190f, 487f, 110f, 26f), data.Fps.ToString("0") + " " + text.FpsUnit, _value);
            GUI.Label(new Rect(x + 20f, 517f, 90f, 20f), text.StateHash, _label);
            GUI.Label(new Rect(x + 105f, 515f, 195f, 22f), data.StateHash.ToString("X16"), _hashValue);
        }

        private void DrawErrorGraph(Rect rect)
        {
            GUI.Box(rect, GUIContent.none, _panel);
            float barWidth = (rect.width - 8f) / GraphSamples;
            for (int i = 0; i < GraphSamples; i++)
            {
                int sampleIndex = (_graphCursor + i) % GraphSamples;
                float normalized = Mathf.Clamp01(_errorGraph[sampleIndex] / 0.3f);
                float h = Mathf.Max(1f, normalized * (rect.height - 8f));
                Color oldColor = GUI.color;
                GUI.color = normalized > 0.17f ? new Color(1f, 0.22f, 0.08f, 0.9f) : new Color(0.03f, 0.8f, 1f, 0.75f);
                GUI.DrawTexture(new Rect(rect.x + 4f + i * barWidth, rect.yMax - 4f - h, Mathf.Max(1f, barWidth - 1f), h), Texture2D.whiteTexture);
                GUI.color = oldColor;
            }
        }

        private void DrawFooter(float width, float height, in HelpText text)
        {
            Rect panel = new Rect(18f, height - 74f, width - 36f, 56f);
            GUI.Box(panel, GUIContent.none, _panel);
            GUI.Label(new Rect(38f, height - 63f, width - 76f, 22f), text.Controls, _subtitle);
            GUI.Label(new Rect(38f, height - 39f, width - 76f, 17f), text.ArchitectureNote, _mini);
        }

        private void DrawLaneBadges(float width, float height, bool predictionEnabled, in HelpText text)
        {
            if (height < 650f || width < 950f) return;
            GUI.Label(new Rect(width * 0.5f - 210f, 102f, 420f, 26f), predictionEnabled ? text.PredictedPathActive : text.PredictedPathDisabled, predictionEnabled ? _cyanValue : _amberValue);
            GUI.Label(new Rect(width * 0.5f - 210f, height * 0.61f, 420f, 26f), text.RawPath, _amberValue);
        }

        private static string GetTransportLabel(bool realUdp, UdpConnectionState state, in HeaderText text)
        {
            if (!realUdp) return text.TransportLoopback;
            switch (state)
            {
                case UdpConnectionState.Connected:
                    return text.TransportConnected;
                case UdpConnectionState.TimedOut:
                    return text.TransportTimedOut;
                default:
                    return text.TransportConnecting;
            }
        }

        private void EnsureStyles()
        {
            if (_initialized) return;
            _initialized = true;
            Font runtimeFont = DemoLocalization.RuntimeFont;
            Texture2D panelTexture = MakeTexture(new Color(0.018f, 0.035f, 0.052f, 0.94f));
            Texture2D buttonTexture = MakeTexture(new Color(0.035f, 0.105f, 0.145f, 0.96f));
            _panel = new GUIStyle(GUI.skin.box) { normal = { background = panelTexture }, border = new RectOffset(1, 1, 1, 1) };
            _title = new GUIStyle(GUI.skin.label) { font = runtimeFont, fontSize = 20, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.83f, 0.94f, 1f) } };
            _subtitle = new GUIStyle(GUI.skin.label) { font = runtimeFont, fontSize = 11, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.27f, 0.7f, 0.85f) } };
            _label = new GUIStyle(GUI.skin.label) { font = runtimeFont, fontSize = 11, normal = { textColor = new Color(0.46f, 0.59f, 0.68f) } };
            _value = new GUIStyle(GUI.skin.label) { font = runtimeFont, fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(0.82f, 0.9f, 0.94f) } };
            _cyanValue = new GUIStyle(_value) { normal = { textColor = new Color(0.05f, 0.86f, 1f) } };
            _amberValue = new GUIStyle(_value) { normal = { textColor = new Color(1f, 0.48f, 0.1f) } };
            _button = new GUIStyle(GUI.skin.button) { font = runtimeFont, fontSize = 10, fontStyle = FontStyle.Bold, normal = { background = buttonTexture, textColor = new Color(0.66f, 0.9f, 1f) }, hover = { textColor = Color.white } };
            _badgeOn = new GUIStyle(_subtitle) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(0.08f, 1f, 0.63f) } };
            _badgeOff = new GUIStyle(_subtitle) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(1f, 0.3f, 0.08f) } };
            _mini = new GUIStyle(GUI.skin.label) { font = runtimeFont, fontSize = 10, normal = { textColor = new Color(0.34f, 0.48f, 0.56f) } };
            _hashValue = new GUIStyle(_mini) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(0.05f, 0.86f, 1f) } };
        }

        private static Texture2D MakeTexture(Color color)
        {
            Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color);
            texture.Apply(false, true);
            return texture;
        }
    }
}
