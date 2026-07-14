# KCP-Sync-Core：状态同步、客户端预测与回滚沙盒

这是一个面向大型游戏客户端岗位的 Unity 网络同步技术 Demo。它把固定 Tick 逻辑、定点数模拟、状态快照、客户端预测、服务器校正、回滚重演、视觉追赶和弱网注入放进同一套可观测沙盒，重点展示“为什么角色在 200 ms 延迟下仍然跟手”，而不只是展示一张能联网的地图。

| 简体中文 HUD | English HUD |
| --- | --- |
| ![KCP Sync Core 中文界面](Docs/Images/kcp-sync-core-zh.png) | ![KCP Sync Core English HUD](Docs/Images/kcp-sync-core-en.png) |

## 当前可演示能力

- 独立固定 Tick 逻辑层，不依赖 `MonoBehaviour.Update`、`Time.deltaTime` 或 `Transform` 参与权威计算。
- 客户端立即消费本地输入进行预测；服务器状态到达后按确认 Tick 清理输入并执行 reconciliation。
- 客户端输入实际经过内置的 kcp2k 低层状态机（ACK、RTO、快速重传）；世界快照走不可靠时序通道，避免旧快照造成队头阻塞。
- 远端实体使用快照环形缓冲、插值播放与简单的 jitter-buffer time dilation。
- 逻辑坐标与渲染坐标分离，校正后的视觉对象以临界阻尼弹簧（`SmoothDamp`）追赶，避免硬瞬移；该平滑只存在于表现层。
- 可在运行时调整基础延迟、抖动和丢包率，并对比预测开启/关闭时的手感差异。
- 核心序列化、定点运算和模拟代码位于不引用 UnityEngine 的 `KcpSyncCore.Core` 程序集，可独立测试。

## 快速运行

项目使用 Unity `6000.3.9f1`。

1. 用 Unity Hub 打开本目录。
2. 选择菜单 `KCP Sync Core > Build Demo Scene`。该命令会生成 `Assets/KcpSyncCore/Scenes/KcpSyncLab.unity`，写入 Build Settings，并设置作品名。
3. 打开生成的场景并进入 Play Mode。
4. 进入 Play Mode 后按下表操作。HUD 可直接调整延迟、抖动和丢包率，也可用快捷键切换预设与中英文。

## 控制表

| 输入 | 功能 |
| --- | --- |
| `WASD` / 方向键 | 移动本地玩家；输入会量化后进入固定 Tick 模拟。 |
| `J` | 跳跃。 |
| `Space` | 开火；本地立即播放预测弹道反馈，命中结果由同步会话推进。 |
| `P` | 开启/关闭客户端预测，用于和纯延迟状态流做 A/B 对比。 |
| `R` | 注入一次权威位置校正，观察 reconciliation 与视觉平滑追赶。 |
| `F1` | LAN 预设：18 ms 基础延迟、±2 ms 抖动、0% 丢包。 |
| `F2` | 4G 预设：105 ms 基础延迟、±38 ms 抖动、5% 丢包。 |
| `F3` | Chaos 预设：200 ms 基础延迟、±80 ms 抖动、12% 丢包。 |
| `L` | 在简体中文和 English HUD 之间切换。 |
| 鼠标 / 触控板 | 操作 HUD 的弱网滑杆、预设按钮和语言切换按钮。 |

## 中英文切换 / Language

HUD 支持简体中文和 English。可以点击 HUD 内的语言按钮，也可以按 `L` 即时切换。首次运行且尚无已保存偏好时，界面会依据系统语言选择初始语言；用户切换后会通过 `PlayerPrefs` 记住选择，后续启动优先恢复该偏好。

语言切换只影响 Runtime/Presentation 的静态文本和界面显示，不改变输入、网络包、状态哈希或权威模拟结果。字体加载与界面文本生成不属于后文所述的 Core `0 B` 热路径测量范围。

本地验收会生成 `Builds/macOS/KcpSyncCoreDemo.app`。`Builds/` 是可复现产物，不纳入 Git 历史；可通过菜单 `KCP Sync Core > Build macOS Portfolio Player` 或下面的批处理入口生成：

```bash
"/Applications/Unity/Hub/Editor/6000.3.9f1/Unity.app/Contents/MacOS/Unity" \
  -batchmode -quit \
  -projectPath "$PWD" \
  -executeMethod KcpSyncCore.Editor.PortfolioBuild.BuildMacBatch \
  -logFile "$PWD/Builds/macOS/build.log"
```

也可以在 CI 或终端中生成场景：

```bash
"/Applications/Unity/Hub/Editor/6000.3.9f1/Unity.app/Contents/MacOS/Unity" \
  -batchmode -quit \
  -projectPath "$PWD" \
  -executeMethod KcpSyncCore.Editor.DemoSceneBuilder.Execute \
  -logFile -
```

运行 EditMode 测试：

```bash
mkdir -p "$PWD/TestResults"

"/Applications/Unity/Hub/Editor/6000.3.9f1/Unity.app/Contents/MacOS/Unity" \
  -batchmode \
  -projectPath "$PWD" \
  -runTests -testPlatform EditMode \
  -testResults "$PWD/TestResults/editmode.xml" \
  -logFile "$PWD/TestResults/editmode.log"
```

当前测试矩阵覆盖 12 项证据：Q16.16 原始位确定性、定点向量重复运算、输入批序列化 roundtrip、世界快照 roundtrip、双模拟逐 Tick 一致性、1,200 Tick replay rolling hash、弱网延迟队列、同种子丢包/调度一致性、真实 kcp2k 单消息在首包必丢和后续 35% 丢包下的重传交付、默认/自定义 `ISyncTransport` 与历史溢出诊断边界、双语言文本包完整性与可逆切换，以及 `200 ms + 80 ms jitter + 12% loss` 下连续 10,000 Tick 的追帧水位与预热后核心热路径 `0 B` 分配检查。

## 架构

```text
输入采样 (Unity Runtime)
        │ PlayerInput + Tick
        ▼
客户端固定 Tick ───────► 预测状态 / 未确认输入环形缓冲
        │                                │
        │ 弱网注入                       │ Server Ack
        ▼                                ▼
服务器固定 Tick ───────► 权威快照 ─────► 校验 / 回滚 / 重演
                                             │
                                             ▼
                                       视觉平滑追赶
```

- `Assets/KcpSyncCore/Core`：纯 C# 逻辑与数据结构；程序集启用 `noEngineReferences`。
- `Assets/KcpSyncCore/Runtime`：Unity 输入、Tick 驱动、场景表现和 HUD 数据注入。
- `Assets/KcpSyncCore/Editor`：可重复生成 Demo 场景与构建配置。
- `Assets/KcpSyncCore/Tests`：确定性、序列化、弱网队列和模拟一致性测试。

更详细的边界与数据流见 [ARCHITECTURE.md](ARCHITECTURE.md)。

## 面试展示建议

推荐录制同一输入下的三段对照：

1. `0 ms / 0% loss`，解释本地预测与权威状态完全重合。
2. `150–200 ms / 30 ms jitter / 10% loss`，展示预测开启后的即时响应和偶发 reconciliation。
3. 保持弱网参数不变并关闭预测，直观看到 RTT 等待造成的输入迟滞。

讲解时可以从一个 Tick 的生命周期切入：输入为什么带 Tick、服务器确认如何裁剪历史、为何校正后必须重演未确认输入、为何逻辑坐标不应直接驱动渲染坐标。测试代码则用于证明相同初态与输入序列得到逐位一致的状态，而不是靠“画面看起来差不多”。

## 0 GC 的测量边界

“0 GC”指预热并预分配以后，核心逻辑热路径中的固定 Tick、定点数状态推进、环形缓冲读写和二进制序列化不产生托管堆分配。它不等于整个 Unity Player 每帧绝对 `0 B`：Editor、Profiler 本身、IMGUI/HUD 字符串格式化、日志、首次 JIT/泛型初始化以及场景创建都可能分配。

建议在 Development Player 中关闭 Deep Profile，先预热数秒，再用 Profiler 的 `GC Alloc` 列和 `ProfilerRecorder` 只包围核心 Tick/Serialize 调用测量；同时记录测试平台、脚本后端和采样窗口。若 HUD 导致噪声，应先关闭 HUD 再采样。不要把 Editor 总分配量当作核心算法结论。

## kcp2k 的真实接入边界

仓库已按 MIT 许可内置 kcp2k V1.41 的低层 KCP 状态机，默认 `SyncSession` 使用 `KcpLoopbackTransport`。客户端输入包进入 KCP send window，经确定性 datagram 弱网层承受延迟、抖动和丢包，再由服务器端 KCP 重组交付；ACK 反向经过同一弱网。世界快照刻意绕过可靠流，以不可靠时序消息发送。第三方版本与范围见 `Assets/KcpSyncCore/ThirdParty/THIRD_PARTY_NOTICES.md`。

当前 KCP 算法是真实执行的，但底层 datagram 仍是单进程、可复现的内存弱网，不应表述成“已完成真实 UDP Dedicated Server”。生产化时保留协议与 Tick 语义，将 `ISyncTransport` 的 datagram 边界换成 Socket/Relay，并补 MTU 探测、会话认证、超时/重连、限带宽、抓包和双进程 soak。这个边界在面试中应主动讲清楚。

## 已知边界

- Demo 是单进程客户端/服务器沙盒；执行真实 KCP 状态机，但不冒充生产级 UDP Dedicated Server。
- 定点数可以消除浮点平台差异，但完整跨平台确定性仍需锁定溢出策略、碰撞算法、随机数和编译后端，并做多平台回放哈希验证。
- 丢包模拟器用于可重复实验；真实网络还应覆盖乱序、重复包、带宽限制、突发丢包与进程暂停。

## License

项目自有源码使用 [MIT License](LICENSE)。内置的 kcp2k 低层核心与 Noto Sans SC 字体继续适用各自许可证，版本、来源和使用范围见 [`Assets/KcpSyncCore/ThirdParty/THIRD_PARTY_NOTICES.md`](Assets/KcpSyncCore/ThirdParty/THIRD_PARTY_NOTICES.md)。
