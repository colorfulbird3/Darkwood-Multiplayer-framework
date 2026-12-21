# DMF 开发指南 / Developer guide

[架构 / Architecture](ARCHITECTURE.md) · [API](API-REFERENCE.md) · [传输 / Transport](TRANSPORT.md) · [协议 / Protocol](PROTOCOL.md) · [扩展 / Extensions](EXTENDING.md) · [测试 / Tests](TESTING.md)

## 从这里开始 / Start here

只想玩联机，请使用 [Releases](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework/releases)。这里介绍的是 main 开发源码。传输扩展 API v1 在 pre.6 发布后加入，旧安装包不包含它。不要把 main 的单个 DLL 覆盖进 pre.6。

Use Releases for normal play. These instructions cover main. Transport API v1 was added after pre.6. Never replace an individual pre.6 DLL with a development binary.

## 环境 / Requirements

- Windows x64、Git、Python 3（`python`）、.NET 7 SDK。网络测试无需启动游戏。首次还原需可访问 NuGet 或已有缓存。
- Windows x64, Git, Python 3 on PATH as `python`, and .NET 7 SDK. Network checks run without launching Darkwood. Restore needs NuGet or a populated cache.
- 构建游戏插件另需 .NET Framework 4.7.2 开发包和 Windows 版 Darkwood 1.4 的程序集。仓库内的 `libs` 提供 BepInEx 与 Harmony 引用。
- For plugins, install the .NET Framework 4.7.2 developer pack and use the managed assemblies from your own Windows build of Darkwood 1.4. BepInEx and Harmony references live in `libs`.

在包含 `Darkwood_Data` 的文件夹打开 PowerShell。仓库和 `Darkwood_Data` 必须是同级目录，游戏本体不进仓库。以下命令均从仓库根目录运行（克隆步骤除外）。

Open PowerShell in the folder containing `Darkwood_Data`. The checkout must sit beside that directory for the adapter references. Keep game files out of Git. After cloning, run all commands from the repo root.

```powershell
git clone https://github.com/colorfulbird3/Darkwood-Multiplayer-framework.git DMF-dev
Set-Location DMF-dev
git status --short
dotnet build src/DarkwoodMultiplayerFramework.DarkwoodAdapter -c Release
dotnet build examples/TransportProbe -f net472 -c Release
```

`src/DarkwoodMultiplayerFramework.DarkwoodAdapter/bin/Release/net472/` 包含 Adapter 及其依赖。示例 DLL 在 `examples/TransportProbe/bin/Release/net472/`。编译本身不安装任何插件。

The adapter and its dependencies are built under the first directory above. The example DLL is in the second. Building installs nothing.

## 不启动游戏的路线 / Without a game process

从可信 DMF 安装包的 `Payload/BepInEx/plugins` 取得 `Telepathy.dll`，或使用已安装副本。网络层运行时反射加载它。不要使用未知来源的 DLL。

Use a trusted `Telepathy.dll` from the DMF release payload or your existing installation. The network layer loads it by reflection. Adjust the path if using an extracted package.

```powershell
./examples/verify.ps1 -TelepathyPath ../BepInEx/plugins/Telepathy.dll -Rounds 10
```

如不需要 TCP 测试，只运行 `dotnet test tests/DarkwoodMultiplayerFramework.UnitTests -c Release`。需要同时验证两个插件时给脚本加 `-WithGame`。

For unit tests alone run the command above. Add `-WithGame` to the script to compile both plugins as well.

## 构建失败排查 / Troubleshooting

| 现象 / Symptom | 检查 / Check |
| --- | --- |
| cannot read git HEAD | 从 Git 克隆构建，检查 `git rev-parse HEAD`。Use a Git clone, not a source archive. |
| CS0246 / UnityEngine | 核对 `../Darkwood_Data/Managed`。Check the sibling game directory and targeting pack. |
| Telepathy missing | 指向 DLL 文件而非文件夹。Point to the DLL itself. |
| BUILD_MISMATCH / BUILD_DIRTY | 核对双方日志的 [BUILD] 行。Distribute one clean build to both peers. |

提交前阅读 [贡献指南 / Contributing](../CONTRIBUTING.md)。不要提交本机日志、游戏程序集、个人存档或打包目录。Keep logs, game assemblies, saves and build output private.
