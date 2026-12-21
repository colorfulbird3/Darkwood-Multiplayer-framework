# 验证与排错 / Testing and troubleshooting

[开发指南 / Setup](DEVELOPER-GUIDE.md) · [验证脚本 / Runner](../examples/verify.ps1)

## 自动化 / Automated checks

在干净的 Git 克隆根目录执行。路径可替换为可信安装包里的 Telepathy.dll。脚本遇到失败返回错误，不复制任何 DLL 到游戏目录。

Run from the root of a clean checkout. Point the script at a trusted Telepathy DLL. It fails on a nonzero exit and never installs plugins.

```powershell
./examples/verify.ps1 -TelepathyPath ../BepInEx/plugins/Telepathy.dll -Rounds 10 -WithGame
```

| 步骤 / Stage | 范围 / Coverage | 成功信号 / Expected |
| --- | --- | --- |
| [UnitTests](../tests/DarkwoodMultiplayerFramework.UnitTests) | 握手、编解码、存档保护和故障注入 / Handshake, codecs, save guards and fault injection | 0 failed |
| [注册测试 / Registry](../tests/DarkwoodMultiplayerFramework.UnitTests/TransportRegistryTests.cs) | 版本、冲突、注销、空返回、异常、能力、资源所有权 / Version, exclusivity, disposal, null, failures, capabilities and ownership | Included in UnitTests |
| [SelfTests](../src/DarkwoodMultiplayerFramework.SelfTests/Program.cs) | TCP 端口占用、拒绝、静默监听、容量与快照 / Port conflicts, refusal, silent listeners, capacity and snapshots | PASS, exit 0 |
| [Probe](../examples/TransportProbe/Program.cs) | 默认、扩展、恢复默认，每个会话都检查握手、双向数据和断开 / Default, extension, restored default. Handshake, round trip and disconnect per session | 10 rounds → 30 sessions, 20 provider endpoints |
| -WithGame | 编译真实 Adapter 和示例插件，不启动游戏 / Compile the actual adapter and sample plugin without starting the game | Both builds succeed |

单独复测故障注入和工厂 / Focused checks:

```powershell
dotnet test tests/DarkwoodMultiplayerFramework.UnitTests -c Release --filter "FullyQualifiedName`FaultInjectingTransportTests|FullyQualifiedName`TransportRegistryTests"
```

测试程序用合成身份、回环 TCP 和 131328 字节测试负载，校验原样回传。它不反序列化游戏存档。连续运行时只在独立测试进程将 Telepathy 日志排队，避免监听线程停止时争用控制台锁。Windows 停止监听可能打印 `Server Thread stopped` 和 10004。检查最终 PASS、退出码与异常上下文。

The standalone probe uses synthetic identities and verifies a 131,328-byte echo over TCP loopback. It does not load saves. It queues Telepathy logs only in the console process to avoid interrupting a thread waiting for the console writer. Windows may report 10004 when stopping a listener. Check the final PASS, exit status and surrounding errors.

## 真机验收 / In-game checklist

以下是执行步骤，不代表已通过。先隔离两端游戏和存档。不要用正式存档测试。
These are manual steps, not test results. Use isolated game installations and disposable saves.

1. 不安装示例，核对两端 [BUILD]，房主读档后 F1，访客填写房主实际 IPv4 地址并 F2。记录双方握手、场景和实体就绪状态。
   Without the probe, compare build logs, host a loaded world and join via the host’s LAN IPv4 address. Check handshake, scene and entity readiness on both sides.
2. 验证走动、交互、救援、存档隔离。F3 断开再加入，确认无重复玩家。
   Test movement, interactions, rescue and save isolation. Disconnect and rejoin. Check for duplicate players.
3. 双端退出，添加示例后重复以上流程，检查端点创建日志。退出并移除示例，再验证默认路径。
   Exit both games. Repeat with the example installed, check creation logs, then remove it and repeat with default settings.
4. 单独测试不同构建拒绝和房满。保存脱敏日志，分别标注单机双开或两台电脑。
   Test mismatched builds and capacity separately. Redact logs and distinguish two processes on one PC from two physical machines.
