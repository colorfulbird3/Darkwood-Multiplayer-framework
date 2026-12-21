# 扩展开发 / Extension development

[开发入口 / Guide](DEVELOPER-GUIDE.md) · [接口 / API](API-REFERENCE.md) · [源码示例 / Example](../examples/TransportProbe/)

## 选择接入点 / Choose an integration point

| 目标 / Goal | 入口 / Entry point |
| --- | --- |
| 记录客户端和服务端创建 / Observe endpoint creation | [ProbeFactory](../examples/TransportProbe/ProbeFactory.cs) |
| 替换网络后端 / Replace the backend | [ITransportFactory + endpoints](TRANSPORT.md) |
| 模拟断线和异常 / Simulate failures | [FakeTransport](../tests/DarkwoodMultiplayerFramework.UnitTests/FaultInjectionTests.cs) |
| 处理新游戏动作 / Add gameplay actions | [动作设计 / Action design](architecture/dmf-action-sync-design.zh-CN.md) 与 [Actions](../src/DarkwoodMultiplayerFramework.Actions) |
| 改动握手 / Change handshake | [协议 / Protocol](PROTOCOL.md) 与 [贡献要求 / Contribution rules](../CONTRIBUTING.md) |

目前只有传输工厂支持这里描述的运行时注册。新增动作或消息需要同时修改并构建两端。没有通用 RPC、模组自动同步、传输自动协商或独立专服 API。

Only the transport factory has this runtime registration path. New actions and packets require changes and matching builds on both ends. There is no generic RPC, automatic mod distribution, backend negotiation or standalone server API here.

## 从示例创建插件 / Build your own plugin

1. 编译原示例，运行 TCP 测试并保存基线。Build the unmodified example and run the TCP probe first.
2. 复制示例到自己的代码库，修改程序集名、插件 GUID、引用路径。保留 DMF 依赖声明，避免把新旧两个示例同时加载。
   Copy the example, change its assembly name, plugin GUID and reference paths. Keep the DMF dependency. Load one provider at a time.
3. 替换工厂，不改游戏的存档保护逻辑。只有需要记录端点创建时，直接返回原端点即可。包装器会改变运行时能看到的端点类型，务必回归连接失败提示。
   Change the factory and leave save protection intact. Return the original endpoint for creation-only logging. Wrappers can change type-specific error handling, so retest failures.
4. 在隔离安装中关闭游戏后，只复制自己的插件 DLL 到 `BepInEx/plugins`。禁止把示例输出目录里的框架副本一起部署。两端必须已安装包含 API v1 的同一构建。
   Close both isolated installations before copying only your plugin DLL. Do not copy framework dependencies from the sample output. Both peers must already run the same API-v1-capable build.
5. 用 F1/F2 创建和加入，查看 BepInEx 日志。F3 停止后再次连接。回退时退出游戏并移走扩展 DLL，再次启动验证默认 TCP。
   Host with F1 and join with F2. Inspect BepInEx logs. Stop with F3 and reconnect. To roll back, exit, remove the extension DLL, restart and verify stock TCP.

扩展在游戏进程内执行，具备读取网络数据的能力。只安装可信插件，日志中不要记录存档内容、玩家密钥或原始网络数据。

Extensions execute in-process and can read traffic. Install trusted code only. Keep saves, guest keys and raw payloads out of logs.
