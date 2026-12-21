# 接入自定义传输 / Implementing a transport

[API](API-REFERENCE.md) · [完整示例 / Working example](../examples/TransportProbe/) · [协议 / Protocol](PROTOCOL.md)

## 最小接入 / Minimal integration

在 BepInEx 插件里引用 DMF 的 Network 程序集。声明对 `com.darkwood.multiplayer.framework.rebuilt.adapter` 的依赖，确保工厂在第一次开房或加入前注册。以下代码使用 [ProbeFactory](../examples/TransportProbe/ProbeFactory.cs)。

Reference the DMF Network assembly from a BepInEx plugin. Depend on the adapter GUID above. Register before hosting or joining. This snippet uses the example factory.

```csharp
private IDisposable? registration;

private void Awake()
{
    registration = TransportRegistry.Shared.Register(
        TransportRegistry.ApiVersion,
        new ProbeFactory(message => Logger.LogInfo(message)));
}

private void OnDestroy() => registration?.Dispose();
```

完整 [Plugin.cs](../examples/TransportProbe/Plugin.cs) 演示冲突处理。示例只记录端点创建，然后返回原生 Telepathy 端点，方便对照现有 TCP 行为。若要改用自己的传输，实现两个端点并修改工厂返回值，保留握手层。

The full plugin handles conflicts. The example logs endpoint creation and returns ordinary Telepathy endpoints. To use your own backend, implement both endpoint interfaces and change the factory return values. Keep the handshake layer intact.

## 实现检查表 / Implementation checklist

1. 每次创建独立端点。构造阶段不要联网，等会话订阅事件后再响应 `Start` 或 `Connect`。
   Create fresh endpoints. Wait for Start or Connect so the session can subscribe first.
2. 网络线程只入队，在 Tick 内按顺序派发。断开后丢弃旧连接排队的数据。停止操作允许重复调用。
   Queue on worker threads and dispatch in order from Tick. Drop stale events after disconnect. Make stopping idempotent.
3. 保留消息边界。流式协议自行分帧，发送队列复制有效字节区间。为队列设置上限，并明确处理过载。
   Frame byte streams, copy queued slices and bound queues. Handle overload explicitly.
4. 保持可靠、有序交付。当前会话检查递增序号，多通道乱序可能导致合法包被拒。不要直接把实时通道改成无序 UDP。
   Preserve order across channels. Session sequence checks can reject reordered packets. Unordered UDP is not a drop-in substitute.
5. 用相同后端测试两端。检查超时、拒绝、断开、重连、房满和大包。先做[独立测试](TESTING.md)，再用隔离存档真机验证。
   Test both peers on the same backend. Cover timeout, rejection, disconnect, reconnect, capacity and large payloads before isolated in-game tests.

## 通道 / Channels

| TransportChannel | 意图 / Intent |
| --- | --- |
| Control | 控制与握手 / Control and handshake |
| ReliableGameplay | 默认游戏消息 / Default gameplay messages |
| Realtime | 实时更新提示 / Time-sensitive updates |
| Bulk | 大数据块 / Large transfers |

这些是逻辑提示。默认适配器仍将所有通道放在可靠 TCP 上，单条消息上限 256 KiB。大数据要在上层分块。注册表不协商地址、后端或额外协议，也不自动添加 Steam 好友邀请。

These are logical hints. Telepathy uses reliable TCP for every channel and limits messages to 256 KiB. Chunk larger data above the transport. The registry does not negotiate addresses, select matching peer backends or implement Steam invitations.
