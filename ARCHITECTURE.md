# KCP-Sync-Core 架构说明

## 分层约束

### Core：可重放的纯逻辑

Core 只接收显式输入和 Tick，不读取 Unity 时间、输入设备或 Transform。所有状态推进都通过值类型输入输出完成。同一初态和同一输入序列必须得到一致的最终状态，这既是客户端预测可用的前提，也是服务器回滚验证的基础。

角色状态在 Core 内进一步隔离：`PredictionClientSession` 只持有本地预测、输入历史、客户端已观察到的快照和插值播放头；`AuthorityServerSession` 只持有服务端输入窗口、权威状态和世界时钟。`SyncSession` 是 loopback Demo 的兼容 facade，只负责每 Tick 推进一次共享 Transport；`RemoteClientSession` 与 `DedicatedServerSession` 则分别编排独立进程内的 Endpoint 和单一角色。无论拓扑如何，HUD 和 `IClientSyncSession` 都不能直接读取尚未穿过网络的权威命中或 ACK。

Core 不引用 UnityEngine。这样可以避免把表现层类型误带进权威逻辑，也让测试在 EditMode 中快速运行。网络消息使用明确字段和固定字节序；序列化应逐字段写入已有缓冲区，不依赖结构体内存布局、运行时 padding 或主机端序。

### Runtime：时钟、传输适配与表现

Runtime 负责：

- 从 Unity 输入系统采样并量化为 `PlayerInput`。
- 用 accumulator 驱动固定频率 Tick。
- 根据启动参数选择 `KcpLoopbackTransport` 或真实 `UdpKcpClientTransport`。
- 在 `--kcp-server` 模式创建无相机、无 HUD、无预测角色的 Dedicated Server bootstrap。
- 把逻辑层输出注入 Transform、相机和 HUD。
- 维护渲染状态，不让视觉追赶反向污染权威状态。

### Editor 与 Tests：可重复构建和回归验证

Editor 构建器保证 Demo 场景不是手工点击的隐式产物；菜单和 `-executeMethod` 走同一入口。默认可生成图形客户端与启动后只运行 Dedicated Runner 的通用 Server Player；安装对应 Unity 模块后，还可生成精简的 Standalone Server subtarget。Tests 除确定性、协议、弱网、回滚和本地化外，还使用真实 localhost Socket 验证握手、KCP ACK、裸 UDP 快照、方向约束、超时、重连与旧 Hello 重放拒绝。

### Localization：表现层本地化

中英文静态文案集中在 Runtime/Presentation 范围的静态文本表中，由 HUD 根据当前语言取值。首次启动且没有已保存偏好时，表现层依据系统语言选择初始语言；HUD 按钮或 `L` 键切换后，通过 `PlayerPrefs` 保存用户偏好。语言选择是界面状态，不写入输入帧、网络协议、回滚历史或确定性状态哈希。

本地化查表和字体处理不进入 Core 固定 Tick 热路径。Core 不引用 UnityEngine，也不感知当前语言；同一输入序列不会因 HUD 语言不同而改变模拟结果。随包的 Noto Sans SC 字体首次加载、字体纹理准备、GUIStyle 初始化以及切换语言时的文本生成可能产生启动期或表现层分配，因此这些开销应与“预热后 Core Tick/序列化 `0 B`”的测量边界分开记录，不能用 Core 指标概括整个 HUD。

## 一个输入的生命周期

1. 客户端在 Tick `N` 采样输入，将其写入未确认输入缓冲。
2. 客户端立即从本地预测状态执行 Tick `N`，渲染层追踪预测结果。
3. 输入包经过 Transport；沙盒 Transport 可注入延迟、抖动和丢包。
4. `ServerWorldTick` 每个权威逻辑帧独立推进；该玩家的命令流只严格消费连续输入，并在快照中分别回传 `serverWorldTick` 与 `lastProcessedInputTick`。
5. 客户端收到快照后删除所有已确认输入，比较历史预测与权威状态。
6. 误差超过阈值时，以权威状态为基线，重演仍未确认的输入。
7. 逻辑状态在同一 Tick 内更新为以最新权威快照为基线、重演未确认输入后的结果；渲染状态随后平滑追赶。

## UDP 连接代际与分帧

UDP 外层头固定为 24 字节，包含 magic、wire version、kind、header size、`SessionId`、`Epoch`、payload length 和保留字段。当前总 datagram 上限为 576 字节；输入应用消息上限与 Core 预分配缓冲保持一致。所有字段显式小端编解码，不依赖结构体内存布局。

`Hello(nonce)` 与 `Welcome(conv, echoNonce)` 建立动态 KCP conversation。Server 在 Connected 期间只幂等响应同一 endpoint 与 nonce；不同 nonce 必须等旧 Peer 超时，避免迟到 Hello 推翻新会话。重复 Hello 不刷新活性计时，避免重放长期占用单 Peer 槽位。

`SessionId` 或 `Epoch` 变化代表 fresh gameplay session。Client Runner 重建预测历史、快照序号与 ACK；Server Runner 重建输入环、权威世界与命中计数。这是明确的 fresh-session 语义，不是 resume。

可靠输入仍走 kcp2k。接收窗口装不下的 KCP 分片（`frg + 1 > rcv_wnd`）会在 `PeekSize` 之前从队首移除，避免这种报文让后续输入永远不可读。仍能装进窗口的分片，包括超过单段 MSS 的正常输入，会按 KCP 重组；重组结果若超过应用层缓冲，则整条消息丢弃而不是重置会话。预分配 scratch 仍然放不下时，端点发送 Disconnect 并进入可观察的 TimedOut，而不是把队首留在原地。

## 缓冲区与容量策略

热路径应使用启动时分配的定长环形缓冲。写满时必须有显式策略：输入历史通常不能静默覆盖未确认数据，应计数并暴露为诊断错误；远端快照可以按 Tick 淘汰最旧项；弱网调度队列应以交付 Tick/时间排序，并统计因容量或模拟丢包造成的丢弃。

容量值不是越大越好。它由最大 RTT、Tick Rate、允许的突发抖动以及重演预算共同决定。例如 60 Hz、最大 500 ms RTT 至少需要覆盖 30 个未确认输入，工程上还应留出突发余量并监控高水位。

## 确定性边界

保证确定性需要同时固定：

- 数值表示、舍入和溢出策略。
- Tick 顺序与相同 Tick 内系统执行顺序。
- 输入量化与缺失输入策略。
- 随机数种子和调用次数。
- 碰撞/运动算法；不要默认 PhysX 跨平台逐位确定。

可对完整状态序列计算滚动哈希，并在 Mono、IL2CPP 和目标平台回放同一输入文件。当前单元测试只覆盖当前运行环境与给定输入序列；跨平台一致性需要由各目标平台的 replay hash 和首个分歧 Tick 记录支持。

## 生产化路线

1. 将单 Peer 协议扩展为显式 `ConnectionId -> PlayerEntity` 映射和多实体 `WorldSnapshot`，同时保留每玩家独立输入 ACK。
2. 在现有 session/epoch、协议版本和长度校验之外增加 cookie/会话认证、加密、MTU 探测、分片预算与恶意流量限速。
3. 将 Endpoint 的 monotonic wall clock 与游戏逻辑 Tick 解耦，为主线程长帧、暂停和进程挂起建立明确策略。
4. 加入乱序、重复、突发丢包、限带宽、断线续玩和服务器迁移测试。
5. 为回滚次数、校正距离、输入缓冲高水位、快照年龄、插值欠载、RTT 和 KCP 重传建立可导出遥测。
6. 建立双进程长时间 soak test，分别观察 GC、内存水位、Tick 超时和网络队列增长。
