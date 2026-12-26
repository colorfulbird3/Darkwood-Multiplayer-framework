# DMF Steam 好友联机

## 开房与加入

1. 两人从 Steam 启动 Darkwood，使用相同的 DMF 测试包。确认双方各自登录不同账号并互为好友。
2. 房主读档，在 F6 面板启用 Steam P2P，设置人数（含房主，至少 2 人），再按 F1 或点击“创建”。等待面板显示允许好友加入。
3. 访客停在游戏主菜单，在 Steam 好友列表右键房主，选择“加入游戏”。DMF 会打开面板并完成握手、下载主机存档、绑定世界和同步快照。看到“已就绪”后再操作。
4. 房主按 F3 可关闭房间。满员、切换场景或停止时会撤下加入入口。开房前取消 F6 的 Steam P2P 勾选，可只使用 TCP。

启用后，房主的 Steam 好友都可以在有空位时申请加入。游戏使用主机权威和信任模式，请只和可信好友组队。联机时仍按面板里的玩家名称恢复访客物品，请使用稳定且互不重复的名字。

## 排查

- 没有“加入游戏”时，检查 Steam 在线状态、双方好友关系、主机世界是否就绪、空位和版本。已有 TCP 房间可在 Steam 登录后自动开启好友入口。监听失败时每 5 秒重试一次。启动时最多等待主菜单和好友列表 60 秒，超时后请重新点击加入。访客已经在其他世界或正在读档时，自动加入不会替换当前进程的世界。
- 备用方式是在 F6 地址栏填写房主的 SteamID64，或填写 steam:SteamID64:虚拟端口，点击“加入”。端口默认 17777。使用普通 IP 或主机名仍走 TCP。两种传输共用人数限制。
- 主机完全退出或 F3 停止后，访客可在主菜单重新通过好友列表加入。访客若已经加载了联机世界，建议完全退出游戏再切换房主或本地存档。
- 日志位于 BepInEx/LogOutput.log。搜索 [P2P]、[BUILD]、握手和已就绪。排查前保留两端同一时段的日志，并在分享前遮盖个人信息。

## 实现与验证范围

沿用候选版的 +connect_dmf_p2p 连接串。Steam Rich Presence 的 connect 字段提供好友入口，GameRichPresenceJoinRequested_t 处理游戏运行时的加入，游戏启动参数提供冷启动路径。游戏负责 Steam 初始化和回调调度。连接由 SteamNetworkingSockets 建立，可靠消息共用 DMF 的握手、版本校验和同步流程。

自动测试使用内存 Steam 后端，不验证真实好友菜单、Steam 中继或跨网可达性。本机双开只验证 TCP。双账号验收应覆盖右键热加入、满员隐藏、离开后重新加入、F3 停止、章节切换和大存档同步。

## Steam friend joins (isolated pre.7 build)

Use the same experimental build on both PCs with separate Steam accounts that are friends. Load a save on the host, enable Steam P2P in F6 and create a room. The guest can right-click the host in Steam and select **Join Game** from the main menu. A launch request waits up to 60 seconds for the menu and friend list. Retry manually after a timeout.

Only join trusted friends. Use distinct player names. A full or loading room hides the join option. F3 closes the room. If Steam comes online late, the host retries the listener every five seconds while TCP stays active. Automated Steam tests use a simulated backend. Two-account testing is still required for the overlay, relay, and cross-network connections.
