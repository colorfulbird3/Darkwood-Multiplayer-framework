# Darkwood Multiplayer Framework (DMF)

**作者 / Author** · [colorfulbird3](https://github.com/colorfulbird3/)

DMF 为《阴暗森林》（Darkwood）提供 TCP 和 Steam 好友合作联机。玩家可以共享房主的世界、救援倒地队友，并在所有人确认后一起进入梦境。

DMF adds TCP and Steam P2P co-op to Darkwood. Explore the host’s world, revive teammates and enter dreams together once everyone is ready.

[GitHub Releases](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework/releases) · [Nexus Mods](https://www.nexusmods.com/darkwood/mods/53) · [Mod DB](https://www.moddb.com/mods/darkwood-multiplayer-framework-dmf) · [截图 / Screenshots](https://www.nexusmods.com/darkwood/mods/53?tab=images)

**同一作者的项目 / Also by colorfulbird3** · [Darkwood Mod Manager (DMM)](https://github.com/colorfulbird3/Darkwood-Mod-Manager) · [Nexus Mods](https://www.nexusmods.com/darkwood/mods/52) · [Mod DB](https://www.moddb.com/games/darkwood/downloads/darkwood-mod-manager-dmm-v011-windows-x64)

**开发者 / Developers** · [从源码构建 / Build](docs/DEVELOPER-GUIDE.md) · [架构 / Architecture](docs/ARCHITECTURE.md) · [API v1](docs/API-REFERENCE.md) · [传输 / Transport](docs/TRANSPORT.md) · [协议 / Protocol](docs/PROTOCOL.md) · [扩展 / Extensions](docs/EXTENDING.md) · [测试 / Testing](docs/TESTING.md) · [示例 / Example](examples/TransportProbe/)

传输工厂仅在 pre.6 之后的开发源码中提供。正常游玩请使用同一份发布包。Transport API v1 is a post-pre.6 development feature. Use matching release packages for normal play.

DMF 无需 DMM。想分别管理单人和联机模组时，可选用 DMM。DMM is optional and lets you switch between solo and co-op setups.

[0.8.9.4-pre.9](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework/releases/tag/v0.8.9.4-pre.9) 是预发布版。房主和访客请使用同一安装包。This is a prerelease. Everyone in the session must install the same build.

## 2–8 人大厅 / Lobby

F6 设置 → F1 开房 / F2 加入 → 访客准备 → 房主确认 → 原版菜单选档。全员更新后再联机，旧版无法加入。

Configure with F6, host with F1 or join with F2. Guests ready up before the host confirms and chooses a save. Update every client first.

![房主视角，2/8 人，访客已准备 / Host view, 2 of 8 players, guest ready](docs/lobby/host-ready.png)

<details>
<summary>访客准备、房主选档与等待载入 / Ready up, choose a save and join</summary>

**1. 访客点击「准备」。 / The guest selects Ready.**

![访客视角 / Guest view](docs/lobby/client-waiting.png)

**2. 房主点击「确认开始」，再从主菜单进入存档选择。 / The host confirms, then opens the save menu from the main menu.**

![房主选档 / Host save selection](docs/lobby/host-slots.png)

**3. 访客留在大厅，等房主载入后自动加入。 / Guests stay in the lobby and join automatically once the host loads the save.**

![访客等待载入 / Guest waiting for the host](docs/lobby/client-loading.png)

</details>

[操作、兼容性与测试范围 / Setup, compatibility and testing](RELEASE-NOTES-0.8.9.4-pre.9.md)

## What it does

- Host / client multiplayer over TCP (Telepathy)
- Player synchronization (15 Hz poses, interpolation)
- Save and world snapshot transfer (SHA-256 chunked)
- Runtime entity replication (loot containers, dropped items, night event enemies)
- Shared container / inventory sync with optimistic revision checks
- Downed players stay in place while a teammate holds F nearby for seven seconds. Health and stamina each return to 10% of maximum health.
- For group entry, every connected player must interact at the same entrance. The count at the top of the screen shows how many players are ready. Cooking alone does not trigger a dream.

## Current limitations

- Real two-machine testing is still incomplete.
- Some runtime entities still rely on tolerant snapshot handling.
- [Steam 好友加入 / Steam friend joins](docs/STEAM-P2P.zh-CN.md) · TCP and Steam share one lobby.
- No wire compatibility: host and client must run the same version.
- The codebase is still being reorganized.

## Installation

Close the game. Download the installer ZIP for the chosen version from [Releases](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework/releases). Extract the entire archive to a separate folder and run **安装.bat**. Select the game directory that contains **Darkwood.exe** when prompted. Everyone must use the same ZIP.

Hotkeys:

| Key | Action |
|---|---|
| F6 | multiplayer panel |
| F1 | host |
| F2 | join |
| F3 | stop |
| Hold F | revive a downed teammate nearby |

Host and client need the same version. Steam online required (saves carry achievement data).

## Development

BepInEx 5 · Harmony · Telepathy · .NET / C# (net472 / netstandard2.0)

Building needs a local Darkwood install: the projects reference `Darkwood_Data/Managed/` assemblies, so clone the repo inside the game directory (e.g. `.../steamapps/common/Darkwood/Darkwood Multiplayer framework`).

```
dotnet build '.\src\DarkwoodMultiplayerFramework.sln' -c Release -m:1 -p:MSBuildEnableWorkloadResolver=false
dotnet test '.\tests\DarkwoodMultiplayerFramework.UnitTests\DarkwoodMultiplayerFramework.UnitTests.csproj'
```

See each version’s release notes for test results. The in-game loopback test covers handshake → save transfer → snapshot → READY.

See `docs/` for architecture notes and problem write-ups. See `CONTRIBUTING.md` for development rules.

## 许可证 / License

DMF 源码、开发文档和扩展示例采用 [MIT 许可证](LICENSE)。第三方组件各自的许可证见[第三方声明](THIRD-PARTY-NOTICES.md)。

DMF source code, developer documentation and examples are available under the [MIT License](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md) for dependencies and their licenses.
