# 协议与兼容性 / Protocol and compatibility

[开发指南 / Guide](DEVELOPER-GUIDE.md) · [握手校验 / Validator](../src/DarkwoodMultiplayerFramework.Protocol/Handshake/HandshakeProtocol.cs) · [会话 / Sessions](../src/DarkwoodMultiplayerFramework.Network/HandshakeSessions.cs)

## 三种版本 / Three version domains

| 标识 / Identifier | 当前值 / Value | 含义 / Meaning |
| --- | --- | --- |
| TransportRegistry.ApiVersion | 1 | 本机插件契约 / Local extension contract |
| ProtocolVersions.EnvelopeProtocol | 3 | 二进制信封协议 / Envelope protocol |
| ProtocolVersions.Framework | 0.8.9.19-story.1 | 握手框架协议 / Handshake protocol |

[协议常量 / Constants](../src/DarkwoodMultiplayerFramework.Protocol/Common/ReplicationProtocol.cs) 与发布标签独立。即使版本菜单显示相同，构建也可能不同。扩展 API v1 不增加网络消息或握手字段。

Release labels are separate. Two builds can display the same version yet fail the handshake. API v1 adds no wire fields or message types.

## 从 TCP 到游戏 / From TCP to gameplay

```mermaid
sequenceDiagram
    participant C as Client
    participant H as Host
    C->>H: ClientHello (identity, guest key)
    alt incompatible or full
        H-->>C: HandshakeReject
    else accepted
        H-->>C: ServerHello (identity, peer ID)
        C->>C: Validate host identity
        Note over C,H: Save transfer, load, binding and world snapshot
    end
```

客户端默认连接超时 20 秒，版本检查超时 30 秒。握手期限不用于整个存档传输。握手通过后，消息还要符合会话 ID 和递增序号约束。传输插件不要伪造 Hello、重排序或重复派发。

Client defaults are 20 seconds to connect and 30 seconds for version checking. The handshake deadline does not cover the entire save transfer. Preserve session IDs and increasing sequence numbers. Never synthesize Hello packets, reorder or replay events.

| 拒绝码 / Rejection | 处理 / Action |
| --- | --- |
| INCOMPATIBLE_FRAMEWORK_VERSION | 核对框架协议 / Match framework protocols |
| INCOMPATIBLE_GAME_BUILD | 核对游戏版本 / Match game versions |
| BUILD_MISMATCH | Git 提交不同 / Build both peers from one commit |
| BUILD_DIRTY | 任一端构建含本地更改 / Rebuild from clean source |
| BUILD_SOURCE_FINGERPRINT_MISMATCH | 发布指纹不同 / Match release fingerprints |
| BUILD_SOURCE_HASH_MISMATCH | 源码内容不同 / Compare generated source hashes |
| SESSION_FULL | 检查含房主在内的人数 / Check capacity including host |

[构建脚本 / Generator](../src/tools/dmf-build-identity.py) 对源文件字节计算摘要，换行差异也会影响结果。请分发同一套 DLL，勿手改 BuildIdentity。新 main 与已发布 pre.6 的 Git 提交不同，不能混连。两端继续使用原 pre.6 则不受影响。

Source hashes use file bytes, including line endings. Distribute a single clean build and never edit BuildIdentity. A new main build and the released pre.6 differ in commit and cannot mix. Two existing pre.6 installations are unaffected.

## 二进制边界 / Wire boundary

信封头 38 字节，按顺序为 magic、头版本、协议号、消息类型、标志、序号、负载长度、会话 GUID，然后是负载。编解码器 16 MiB 上限不等于 TCP 允许发送 16 MiB 单包。默认 Telepathy 单条消息最多 256 KiB，含信封头。

The 38-byte header carries magic, header version, protocol, message type, flags, sequence, payload length and session GUID, in that order. The codec limit is 16 MiB. Telepathy limits each complete message, header included, to 256 KiB.

握手和摘要用于兼容性与一致性检查。仅与可信队友联机。Identity checks detect incompatibility. They do not authenticate a remote player or encrypt traffic. Use trusted peers.


## 大厅准入 / Lobby admission

ServerHello 只表示握手完成。房主广播 LobbyRoster (4)，访客通过 LobbyReady (5) 提交自己的准备状态。房主确认且世界稳定后，按连接发送一次 LobbyEnter (6)，此后才接受该访客的 SaveTransferRequest。断线移除席位，重连必须重新准备。

ServerHello completes the handshake. LobbyRoster (4) carries the host roster. LobbyReady (5) changes only the sender’s state. After confirmation and world stabilization the host sends LobbyEnter (6) once per ready connection. Earlier save requests are ignored. Disconnecting clears the seat and admission.
