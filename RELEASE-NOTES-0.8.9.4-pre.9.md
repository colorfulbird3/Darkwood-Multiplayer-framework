# DMF 0.8.9.4-pre.9 · Steam 好友联机与梦境同步 / Steam friend joins and dream sync

作者 / Author · colorfulbird3

## 中文

**全员升级后再联机。** 退出游戏，备份存档，解压本页安装包并运行「安装.bat」。握手协议升级为 0.8.9.19-story.1，pre.8 和更早的客户端会被拒绝。

- 房主按 F6 开启 Steam P2P 并创建房间。访客在 Steam 好友列表右键房主，选择「加入游戏」，进入大厅后点击准备。房主确认后选档。TCP 与 Steam 共用 2–8 个席位（含主机）。仅和可信好友联机，关闭 Steam P2P 可保留 TCP。
- 医生和无线电塔梦境会等待全员完成。有人失败时全队重试。修复重试后的场景绑定和访客读档时部分剧情物件缺失的问题。
- 修正同一物体上多个容器的匹配、缺失父实体引用及访客端怪物攻击状态引发的移动异常。

**测试范围** 本机 TCP 双开使用脚本定位和游戏内交互，完成医生梦境主要剧情及两轮无线电塔结算。医生从梦境内开始，塔内通过过场入梦，地下拉杆的自然触发和失败重开仍待复测。医生梦境部分增量同步仍有缺失。本轮未做跨网 Steam 验收。

## English

**Update everyone together.** Close Darkwood, back up saves, extract the installer and run 安装.bat. The handshake now uses 0.8.9.19-story.1. Clients on pre.8 or earlier cannot join.

- Enable Steam P2P in F6 and create a room. Guests can right-click the host in Steam Friends, choose Join Game and ready up. The host confirms before selecting a save. TCP and Steam share 2–8 seats including the host. Play with trusted friends only. Disable Steam P2P for TCP-only hosting.
- Doctor and Radio Tower dreams wait for the group to finish. A failure triggers a group retry. This build fixes scene rebinding on retries and restores missing story objects on guest load.
- Fixed ambiguous inventories on the same object, orphaned parent references and a guest movement error involving mirrored enemy attacks.

**Test coverage** Two local TCP instances used scripted waypoints and in-game interactions. The Doctor run began inside the dream. Both Radio Tower runs completed via the dream cutscene. Natural lever activation and failure retries still need verification. Some Doctor dream updates were missed. Cross-network Steam play was not retested for this build.