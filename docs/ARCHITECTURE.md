# DMF 架构 / Architecture

[开发入口 / Start](DEVELOPER-GUIDE.md) · [传输实现 / Transport](TRANSPORT.md)

## 一次连接的路径 / Connection path

```mermaid
flowchart TD
    P[Plugin.Awake] --> A[DarkwoodAdapterRuntime]
    A -->|StartHost / ConnectClient| R[TransportRegistry.Shared]
    R -->|default| T[Telepathy TCP]
    R -->|registered| F[ITransportFactory]
    T --> E[IServerTransport / ITransport]
    F --> E
    A --> S[HostHandshakeSession / ClientHandshakeSession]
    S --> E
    S --> C[ProtocolEnvelopeCodec / HandshakeValidator]
    A --> W[Snapshots / Entities / Actions]
```

1. [Plugin](../src/DarkwoodMultiplayerFramework.DarkwoodAdapter/Plugin.cs) 初始化 BepInEx 和 Harmony。F6 面板、快捷键和世界状态由适配层协调。插件在开始会话前注册传输工厂。
   The adapter wires BepInEx, Harmony, the F6 panel and world state. Register before starting a session.
2. [运行时 / Runtime](../src/DarkwoodMultiplayerFramework.DarkwoodAdapter/DarkwoodAdapterRuntime.cs) 保留原有存档保护、人数和网络配置检查。主机请求服务端端点，访客请求客户端端点。只有这两个创建点经过全局注册表。
   Save protection, capacity and configuration stay in the runtime. Only the two production endpoint creation sites consult the shared registry.
3. [会话 / Sessions](../src/DarkwoodMultiplayerFramework.Network/HandshakeSessions.cs) 在 Tick 中接收事件、检查握手、序号和会话标识。传输层只交付消息字节。
   Sessions pump endpoint events and validate identity, sequence and session IDs. The transport carries complete messages.
4. 握手成功后，运行时再协调存档传输、加载、实体绑定与快照。握手成功不代表世界就绪。
   After handshake the runtime coordinates save transfer, loading, entity binding and snapshots. Handshake completion alone does not imply a playable world.

## 模块边界 / Module boundaries

| 源码 / Source | 责任 / Responsibility |
| --- | --- |
| [Core](../src/DarkwoodMultiplayerFramework.Core) | 连接生命周期、构建身份、存档隔离 / Lifecycle, build identity and save isolation |
| [Protocol](../src/DarkwoodMultiplayerFramework.Protocol) | 消息编号、二进制编解码 / Message IDs and binary codecs |
| [Network](../src/DarkwoodMultiplayerFramework.Network) | 端点、工厂、握手 / Endpoints, factories and sessions |
| [Entities](../src/DarkwoodMultiplayerFramework.Entities) | 跨端实体标识和注册 / Cross-peer identity and registration |
| [Snapshots](../src/DarkwoodMultiplayerFramework.Snapshots) | 世界状态快照 / World snapshots |
| [Actions](../src/DarkwoodMultiplayerFramework.Actions) | 动作请求及校验 / Action requests and validation |
| [DarkwoodAdapter](../src/DarkwoodMultiplayerFramework.DarkwoodAdapter) | Unity 对象、补丁、界面和会话协调 / Unity objects, patches, UI and orchestration |

## 边界与限制 / Scope

当前发布路线为玩家主持的 TCP 合作模式。替换传输后，游戏仍需 Unity 运行时和房主世界。F6 的地址校验与部分提示仍按 TCP 设计。自测客户端可直接构造 Telepathy，不受工厂影响。Steam P2P 和无头专服不在此接口的交付范围。

The game still uses a player-hosted Unity world. The F6 address validator and some messages assume TCP. Direct Telepathy construction in self-tests bypasses registration. This API does not implement Steam P2P or a headless server.

[设计记录 / Design history](architecture/) · [问题分析 / Case studies](problems/). 旧设计稿包含规划内容，以当前代码和测试为准。Historical plans can describe work that has not shipped.
