# Darkwood Multiplayer Framework 0.8.9.4-pre.8

**colorfulbird3** · Windows x64 · TCP · [GitHub](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework)

## 中文

### 先集合，再选档

房主现在可以在主菜单开房。大厅居中显示，面板高度随人数调整。金色标出房主和自己的行，绿色表示已准备，橙色表示还在等待。右上角可以切换中英文。

1. 所有人退出游戏、备份存档，解压同一份安装包并运行「安装.bat」。已用 DMM 管理插件时，先切到联机整合包，避免同时启用 DarkwoodMP。
2. 房主按 F6 设置固定玩家名、TCP 端口和 2–8 人上限（含房主），保存后按 F1。人数设置也会影响新容器的战利品倍率。
3. 访客在主菜单按 F6，填写房主地址、端口和各自独立的玩家名，保存后按 F2。默认端口为 17777。跨电脑请使用对方可达的地址。
4. 访客点「准备」。开局前可以取消。已连接的访客全部准备后，房主点「确认开始」，再点原版主菜单的「开始」选择存档或新游戏。房间无需满员。房主已在世界内时直接沿用当前世界。
5. 访客留在大厅等待。房主世界加载并稳定后才开始传档。中途加入或重连也要重新准备。进入世界后等同步完成再操作背包。F3 停止联机。

### 升级和排查

- 握手协议更新为 0.8.9.19-lobby.1。pre.7 和更早版本会被拒绝。全员安装同一构建，使用一致的玩法模组。此包仅含 TCP，未包含 Steam P2P。
- 进入大厅后仍在等待时，先检查每名访客的准备状态，再确认房主已选档。不要在传档期间反复加入。访客切回单机或改当房主前，请完全退出并重启游戏。
- 验证范围包括同机双开、局域网地址 TCP、取消准备、房主确认与第一章同步。8 个席位及满员拒绝使用 TCP 测试客户端验证。未做八人跨机实测。

## English

### Meet in the lobby before loading a save

The centered lobby grows with the roster. Gold highlights the host and your row. Green means ready and orange means waiting. Switch languages in the upper right.

1. Close the game, back up saves and install the same ZIP on every PC. Extract the archive and run the included batch file. If using DMM, select your co-op playset first. Keep DarkwoodMP in a separate playset.
2. From the main menu, the host opens F6, sets a stable name, TCP port and capacity of 2–8 including the host, saves and presses F1. Capacity also affects loot scaling in new containers.
3. Guests enter the reachable host address, matching port (default 17777) and distinct persistent names in F6, save and press F2.
4. Guests choose Ready. They can undo it before launch. Once all connected guests are ready, the host selects Start game, then opens Start in the original menu to choose a save or a new game. Empty seats do not block launch. Hosting from a loaded world keeps that world.
5. Guests wait in the lobby until the world stabilizes and save transfer begins. Late arrivals and returning players must ready up again. Wait for sync before using inventory. F3 stops multiplayer.

### Compatibility and checks

Protocol 0.8.9.19-lobby.1 rejects pre.7 and older builds. Match builds and gameplay mods. This release uses TCP only. Steam P2P remains separate. If waiting, check guest readiness and host save selection. Do not repeatedly rejoin during transfer. Guests should restart the game before playing solo or hosting.

Two local game instances reached Chapter 1 over a LAN address. TCP test clients verified eight seats and rejection of an extra player. An eight-PC session has not been tested.
