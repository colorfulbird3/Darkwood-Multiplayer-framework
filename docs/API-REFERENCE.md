# 传输 API v1 / Transport API v1

[开发指南 / Guide](DEVELOPER-GUIDE.md) · [注册示例 / Registration](TRANSPORT.md)

命名空间 / Namespace: `DarkwoodMultiplayerFramework.Network`. [端点定义 / Endpoints](../src/DarkwoodMultiplayerFramework.Network/Transport.cs) · [工厂 / Factory](../src/DarkwoodMultiplayerFramework.Network/TransportRegistry.cs)

## 注册与生命周期 / Registration and lifetime

| 成员 / Member | 契约 / Contract |
| --- | --- |
| `TransportRegistry.Shared` | 游戏运行时共用实例。测试可使用 `new TransportRegistry()`。Shared by the game. Use private instances for isolated tests. |
| `Register(int apiVersion, ITransportFactory factory)` | 返回 `IDisposable` 注册凭据，传入编译时常量 `TransportRegistry.ApiVersion`。Returns a lease. Pass the compile-time API version constant. |
| `ITransportFactory.CreateClient(string telepathyPath)` | 返回新的 `ITransport`。Return a fresh, stopped client. |
| `ITransportFactory.CreateServer(string telepathyPath)` | 返回新的 `IServerTransport`。Return a fresh, stopped listener. |
| `TransportRegistry.CreateClient / CreateServer` | 获取当前工厂并调用相应方法。无注册时构造 Telepathy。Snapshot the provider or use the built-in TCP endpoint. |

单个注册表只允许一个提供者。版本不符抛 `NotSupportedException`，空工厂抛 `ArgumentNullException`，冲突或返回空端点抛 `InvalidOperationException`。不支持 `Reliable` 的自定义端点会被释放并拒绝。工厂异常向上传递，游戏沿用创建房间或连接失败的处理。禁止出错后静默切换后端。

Only one provider can register. An API mismatch throws `NotSupportedException`, a null factory throws `ArgumentNullException`, and a conflict or null endpoint throws `InvalidOperationException`. An endpoint without `Reliable` is disposed and rejected. Factory exceptions propagate into the existing host/client failure paths without fallback.

注册表在锁外调用工厂。释放凭据只影响之后的查找，不取消正在创建的端点，也不关闭已建立的连接。重复释放同一凭据不会移除其他注册。扩展卸载前应先停止其会话。

Provider code runs outside the registry lock. Disposing a lease changes future lookups only. In-flight calls and live sessions retain their endpoints. Repeated disposal cannot remove a later registration. Stop your sessions before unloading provider code.

## 端点 / Endpoints

| 客户端 / Client | 服务端 / Server | 语义 / Semantics |
| --- | --- | --- |
| `Connect(string, ushort)` | `Start(ushort)` | 发起连接或监听。Initiate connection or listening. |
| `IsConnected` | `IsActive` | 传输状态，不代表世界已就绪。Transport status only. |
| `Connected()` | `Connected(int id)` | 建立连接后通知一次。Signal once per new connection. |
| `DataReceived(segment)` | `DataReceived(id, segment)` | 每次一个完整信封。One complete envelope per callback. |
| `Send(segment, channel)` | `Send(id, segment, channel)` | 默认 `ReliableGameplay`。Honor offset and count. Copy if queued. |
| `Disconnected()` | `Disconnected(id)` | 结束连接。Server may initiate with `Disconnect(id)`. |
| `Tick(int processLimit = 100)` | 同左 / same | 在游戏线程派发有限事件。Dispatch bounded events on the game thread. |
| `Stop()`, `Dispose()` | 同左 / same | 停止、释放、取消回调。Stop and release resources without late callbacks. |

`segment` 是 `ArraySegment<byte>`，`id` 是当前连接的整数编号。两个接口的 `Capabilities` 均返回 `TransportCapabilities`。`Reliable` 为必需能力，`Unreliable` 为可选能力。声明能力不会自动实现有序传输。

A segment is an `ArraySegment<byte>`. IDs identify live server connections. Both endpoints expose `Capabilities`. Implement reliable ordered delivery yourself. Merely advertising capabilities provides no delivery guarantees.

## 会话事件 / Session events

[HandshakeSessions.cs](../src/DarkwoodMultiplayerFramework.Network/HandshakeSessions.cs) 提供下列低层事件。它们属于会话实例，未开放运行时全局游戏事件总线。

These are instance events on sessions you own. There is no global gameplay event bus.

- `ClientHandshakeSession` — `HandshakeSucceeded`, `HandshakeFailed(string)`, `MessageReceived(ProtocolEnvelope)`.
- `HostHandshakeSession` — `PeerAccepted(int)`, `PeerRejected(int, string)`, `PeerDisconnected(int)`, `MessageReceived(int, ProtocolEnvelope)`.

扩展契约限于本文列出的工厂与端点。不要依赖私有字段、Harmony 补丁顺序或未记录的内部类。API versioning covers this transport boundary only. Internal classes and patch order may change.
