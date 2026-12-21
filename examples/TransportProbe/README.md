# TransportProbe

[中文与英文开发指南 / Bilingual guide](../../docs/DEVELOPER-GUIDE.md) · [扩展步骤 / Integration](../../docs/EXTENDING.md)

两个目标共用 [ProbeFactory.cs](ProbeFactory.cs)。工厂记录端点创建并返回真实 Telepathy 端点，不修改协议。
Both targets share a factory that logs endpoint creation and returns real Telepathy endpoints without changing messages.

从仓库根目录执行 / Run from the repository root:

```powershell
$env:DMF_TELEPATHY_PATH = (Resolve-Path ../BepInEx/plugins/Telepathy.dll).Path
dotnet run --project examples/TransportProbe -f net7.0 -c Release -- 10
dotnet build examples/TransportProbe -f net472 -c Release
```

- [Program.cs](Program.cs) 使用临时 TCP 端口，每轮测试默认、注册、注销三条路径。10 轮期望 `PASS: 30 TCP sessions, 20 custom endpoints`。参数范围 1–100。仅在可信的隔离网络测试，Telepathy 监听端口可能对其他网卡开放。
- The console app uses an ephemeral port and connects via loopback. Each round checks default, registered and restored paths. Use 1–100 rounds. Run on an isolated network because Telepathy may listen beyond loopback.
- [Plugin.cs](Plugin.cs) 编译为 `bin/Release/net472/DMF.Examples.TransportProbe.dll`。仅用于包含 API v1 的开发构建。创建主机和访客时分别预期 `DMF host / TCP`、`DMF client / TCP`。
- The BepInEx target is for API v1 development builds only. Look for those two messages in the host and client logs. A successful console run does not test Unity plugin loading.
