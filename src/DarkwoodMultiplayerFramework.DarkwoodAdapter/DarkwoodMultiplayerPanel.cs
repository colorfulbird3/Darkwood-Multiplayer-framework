using System;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>Small IMGUI control surface for the standalone host/client runtime.</summary>
public sealed class DarkwoodMultiplayerPanel : MonoBehaviour
{
    private Rect windowRect = new Rect(40f, 20f, 430f, 520f);
    private Vector2 scrollPosition;
    private bool visible;
    private bool closeAfterSteamJoin;
    internal bool IsVisible => visible;
    private bool f6WasDown;
    private bool f9WasDown;
    // 自动化联机测试（环境变量 DMF_AUTOTEST=host|client）：绕过 UI/输入层，直接走生产路径。
    private string? autoTestRole;
    private bool autoTestRead;
    private bool autoQuickLoaded;
    private bool autoHostStarted;
    private bool autoClientConnected;
    private float autoTestTimer;
    private bool initialized;
    private string address = "127.0.0.1";
    private string port = "17777";
    private string playerName = string.Empty;
    private string notice = string.Empty;
    private CursorLockMode previousLockMode;
    private bool previousCursorVisible;
    private GUIStyle? titleStyle;
    private GUIStyle? statusStyle;
    private GUIStyle? mutedStyle;
    private GUIStyle? errorStyle;
    private Font? uiFont;

    private void Update()
    {
        TickAutoTest();
        if (closeAfterSteamJoin && DarkwoodAdapterRuntime.Instance?.State == ConnectionState.Ready)
            SetVisible(false);
        var f6 = Input.GetKey(KeyCode.F6);
        if (f6 && !f6WasDown) SetVisible(!visible);
        f6WasDown = f6;
        var f9 = Input.GetKey(KeyCode.F9);
        if (f9 && !f9WasDown) TryQuickLoad();
        f9WasDown = f9;
    }

    /// <summary>自动化联机测试入口（仅当环境变量 DMF_AUTOTEST=host|client 时生效；正常玩家完全不受影响）。
    /// host：主菜单自动读档进世界 → 等 Player 就绪 → runtime.StartHost()；client：自动 runtime.ConnectClient()。</summary>
    private void TickAutoTest()
    {
        if (!autoTestRead)
        {
            autoTestRead = true;
            var raw = Environment.GetEnvironmentVariable("DMF_AUTOTEST");
            autoTestRole = string.IsNullOrEmpty(raw) ? null : raw.Trim().ToLowerInvariant();
            if (autoTestRole != null) DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] role=" + autoTestRole + "（环境变量 DMF_AUTOTEST）");
        }
        if (autoTestRole != "host" && autoTestRole != "client") return;
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null) return;
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (autoTestRole == "host")
        {
            if (!autoQuickLoaded && scene == "Darkwood" && global::Player.Instance == null)
            {
                autoQuickLoaded = true;
                DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] host：主菜单 → 自动读档进世界。");
                TryQuickLoad();
                return;
            }
            if (autoQuickLoaded && !autoHostStarted && DarkwoodAdapterRuntime.HostWorldLoaded)
            {
                autoTestTimer += Time.unscaledDeltaTime;
                if (autoTestTimer >= 5f)
                {
                    autoHostStarted = true;
                    DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] host：世界就绪 → StartHost()。");
                    try { runtime.StartHost(); } catch (Exception error) { DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] StartHost 失败：" + error.Message); }
                }
            }
        }
        else
        {
            if (!autoClientConnected)
            {
                autoTestTimer += Time.unscaledDeltaTime;
                if (autoTestTimer >= 8f)
                {
                    autoClientConnected = true;
                    DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] client：自动 ConnectClient()。");
                    try { runtime.ConnectClient(); } catch (Exception error) { DarkwoodAdapterRuntime.LogMessage("[AUTOTEST] ConnectClient 失败：" + error.Message); }
                }
            }
        }
    }

    /// <summary>F9：vanilla 快速读档（主菜单 → 进入世界）。真机测试/日常使用都方便，等同于原版"继续游戏"。</summary>
    private void TryQuickLoad()
    {
        DarkwoodAdapterRuntime.LogMessage("[UI] F9 快速读档请求。");
        try
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            DarkwoodAdapterRuntime.LogMessage($"[UI] F9 场景={scene}，Player={(global::Player.Instance != null)}，UI={(Singleton<global::UI>.Instance != null)}，profiles={(global::Core.profiles?.Count ?? -1)}");
            if (scene != "Darkwood")
            {
                notice = "F9 快速读档只在主菜单可用";
                DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：当前不在主菜单场景。");
                return;
            }
            var ui = Singleton<global::UI>.Instance;
            if (ui == null) { notice = "游戏尚未就绪（UI 为空）"; DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：UI 单例为空。"); return; }
            if (global::Player.Instance != null) { notice = "已经在游戏世界中"; DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：Player 已存在（已在世界）。"); return; }
            var profiles = global::Core.profiles;
            if (profiles == null || profiles.Count == 0)
            {
                var managerForProfiles = Singleton<global::SaveManager>.Instance;
                if (managerForProfiles != null)
                {
                    var state = managerForProfiles.loadGameProfiles();
                    if (state?.profiles != null) { global::Core.profiles = state.profiles; profiles = state.profiles; }
                }
            }
            if (profiles == null || profiles.Count == 0) { notice = "没有可用存档档案（profs.dat 未加载）"; DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：profiles 为空（已尝试 loadGameProfiles）。"); return; }
            var profile = profiles.FirstOrDefault(p => p != null && p.Active) ?? profiles.FirstOrDefault(p => p != null && p.id == 1);
            if (profile == null) { notice = "没有激活的存档档案"; DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：没有可用 profile。"); return; }
            global::Core.currentProfile = profile;
            var manager = Singleton<global::SaveManager>.Instance;
            if (manager != null) manager.updateFilePaths();
            // quickLoadGame() 只重载“当前场景”（主菜单 → 主菜单），不能从主菜单进入章节。
            // 这里复刻 vanilla initNewGame 的前戏，并直接加载章节场景，让 WorldGenerator.Start
            // 走 SaveManager.Load() 分支恢复存档。
            var sceneName = profile.chapter >= 2 ? "chapter2" : "chapter1";
            global::Core.coreStarted = false;
            global::Core.forbidInputs = true;
            global::Core.loadingGame = true;
            global::Core.loadedGame = true;
            var controller = Singleton<global::Controller>.Instance;
            if (controller != null)
            {
                controller.buttonsDisabled = true;
                try { controller.unloadTextures(); } catch (Exception) { }
            }
            try { global::Core.unpause(); } catch (Exception) { }
            UnityEngine.SceneManagement.SceneManager.LoadScene(sceneName);
            global::Core.mainMenu = false;
            notice = $"正在读档进入 {sceneName}（prof{profile.id}）";
            DarkwoodAdapterRuntime.LogMessage($"[UI] F9 读档：prof{profile.id} → LoadScene({sceneName})，loadingGame=true，等待 WorldGenerator.Start → SaveManager.Load。");
        }
        catch (Exception error)
        {
            notice = "快速读档失败，请查看 BepInEx 日志。";
            DarkwoodAdapterRuntime.LogMessage("[UI] F9 快速读档失败：" + error);
        }
    }

    internal void ShowSteamJoin()
    {
        notice = string.Empty;
        if (visible) return;
        SetVisible(true);
        closeAfterSteamJoin = true;
    }

    private void SetVisible(bool next)
    {
        visible = next;
        if (!next) closeAfterSteamJoin = false;
        DarkwoodAdapterRuntime.LogMessage(next ? "联机面板已显示（F6）。" : "联机面板已隐藏（F6）。");
        if (visible)
        {
            var runtime = DarkwoodAdapterRuntime.Instance;
            if (runtime != null) { address = runtime.ConfiguredAddress; port = runtime.ConfiguredPort.ToString(); playerName = runtime.ConfiguredPlayerName; }
            previousLockMode = UnityEngine.Cursor.lockState;
            previousCursorVisible = UnityEngine.Cursor.visible;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;
        }
        else
        {
            UnityEngine.Cursor.lockState = previousLockMode;
            UnityEngine.Cursor.visible = previousCursorVisible;
        }
    }

    private void OnDestroy()
    {
        if (visible) { UnityEngine.Cursor.lockState = previousLockMode; UnityEngine.Cursor.visible = previousCursorVisible; }
    }

    private void OnGUI()
    {
        if (!visible) return;
        InitializeStyles();
        windowRect.height = Mathf.Clamp(Screen.height - 40f, 300f, 600f);
        windowRect.width = Mathf.Min(430f, Screen.width - 20f);
        windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, Screen.width - windowRect.width));
        windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, Screen.height - windowRect.height));
        var previousFont = GUI.skin.font;
        if (uiFont != null) GUI.skin.font = uiFont;
        windowRect = GUI.Window(7087, windowRect, DrawWindow, "");
        GUI.skin.font = previousFont;
    }

    private void InitializeStyles()
    {
        if (initialized) return;
        initialized = true;
        uiFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 14);
        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
        titleStyle.font = uiFont;
        titleStyle.normal.textColor = new Color(.88f, .9f, .92f, 1f);
        statusStyle = new GUIStyle(GUI.skin.label) { fontSize = 13 };
        statusStyle.font = uiFont;
        statusStyle.normal.textColor = new Color(.72f, .86f, .78f, 1f);
        mutedStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
        mutedStyle.font = uiFont;
        mutedStyle.normal.textColor = new Color(.68f, .68f, .68f, 1f);
        errorStyle = new GUIStyle(statusStyle) { wordWrap = true, richText = false };
        errorStyle.normal.textColor = new Color(1f, .72f, .56f, 1f);
    }

    private void DrawWindow(int id)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        GUILayout.BeginVertical();
        GUILayout.Label("DARKWOOD 联机框架", titleStyle!);
        GUILayout.Label(Plugin.DisplayVersion + "  |  F6 关闭", mutedStyle!);
        GUILayout.Space(8f);

        scrollPosition = GUILayout.BeginScrollView(scrollPosition, false, true, GUILayout.ExpandHeight(true));

        if (runtime != null)
        {
            var old = GUI.enabled;
            GUI.enabled = old && !runtime.IsHost && !runtime.IsClient;
            var allowed = GUILayout.Toggle(runtime.AllowSteamFriends, "启用 Steam P2P，开房后允许好友右键加入");
            GUI.enabled = old;
            if (allowed != runtime.AllowSteamFriends) runtime.AllowSteamFriends = allowed;
            GUILayout.Label(runtime.SteamStatus, mutedStyle!);
        }
        GUILayout.Label("主机 IP 或 SteamID64（好友右键加入无需填写）");
        address = GUILayout.TextField(address, 128);
        GUILayout.Label("TCP 端口");
        port = GUILayout.TextField(port, 5);
        GUILayout.Label("玩家名称（热加入身份，主机据此保存你的物品）");
        playerName = GUILayout.TextField(playerName, 64);

        GUILayout.Label("联机人数（含主机；新生成的柜子物品倍率）");
        GUILayout.BeginHorizontal();
        for (var players = 1; players <= 4; players++)
        {
            var oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && runtime != null && !runtime.IsHost && !runtime.IsClient;
            if (GUILayout.Button(runtime != null && runtime.ConfiguredPlayerCount == players ? "[" + players + "]" : players.ToString(), GUILayout.Height(26f)))
                runtime?.SetPlayerCount(players);
            GUI.enabled = oldEnabled;
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("保存", GUILayout.Height(30f))) Save(runtime);
        if (GUILayout.Button("创建", GUILayout.Height(30f))) { if (Save(runtime)) Run(runtime, true); }
        // A failed attempt before ServerHello can safely start a new transport.
        // Never interrupt a save transfer or world load with another Join.
        var retry = runtime?.CanRetryJoin == true;
        var joinEnabled = retry || (runtime != null && !runtime.IsHost && !runtime.IsClient && runtime.State == ConnectionState.Disconnected);
        var oldGuiEnabled = GUI.enabled;
        GUI.enabled = oldGuiEnabled && joinEnabled;
        if (GUILayout.Button(retry ? "重试加入" : "加入", GUILayout.Height(30f)))
        {
            if ((retry && runtime?.UsingSteam == true) || Save(runtime)) Run(runtime, false);
        }
        GUI.enabled = oldGuiEnabled;
        if (GUILayout.Button("停止", GUILayout.Height(30f))) { runtime?.StopNetwork(); notice = "联机会话已停止。"; }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        if (!string.IsNullOrEmpty(notice)) GUILayout.Label(notice, mutedStyle!);
        var statusNotice = GetStatusNotice(runtime);
        if (!string.IsNullOrEmpty(statusNotice))
            GUILayout.Label(statusNotice, runtime?.State == ConnectionState.Failed ? errorStyle! : mutedStyle!);
        GUILayout.Space(6f);
        GUILayout.Label("连接状态", statusStyle!);
        if (runtime == null) GUILayout.Label("联机运行时不可用");
        else
        {
            GUILayout.Label("角色        " + (runtime.IsHost ? "主机" : runtime.IsClient ? "客户端" : "离线"));
            GUILayout.Label("状态        " + runtime.StateDisplay);
            if (!string.IsNullOrEmpty(runtime.TransferProgress)) GUILayout.Label("进度        " + runtime.TransferProgress, mutedStyle!);
            if (runtime.IsHost) GUILayout.Label("主机端口    " + (runtime.TcpListening ? "TCP " : "Steam ") + runtime.SessionPort);
            else if (runtime.IsClient) GUILayout.Label(runtime.UsingSteam ? "连接方式    Steam P2P" : "连接地址    " + runtime.SessionAddress + ":" + runtime.SessionPort);
            GUILayout.Label("玩家 ID     " + runtime.LocalPeerId);
            if (runtime.IsHost) GUILayout.Label("就绪玩家    " + runtime.ReadyPeerCount);
            GUILayout.Label("场景        " + runtime.CurrentScene);
            if (runtime.IsClient) GUILayout.Label("已绑定实体  " + runtime.replication.BoundEntityCount);
            else GUILayout.Label("实体注册表  " + runtime.RegistryCount + (runtime.RegistryDigest.Length > 10 ? "  " + runtime.RegistryDigest.Substring(0, 10) + "..." : string.Empty));
            if (runtime.IsClient) GUILayout.Label("握手完成    " + (runtime.HandshakeComplete ? "是" : "否"));
            GUILayout.Space(8f);
            GUILayout.Label("动作统计", statusStyle!);
            GUILayout.Label("已接受 " + runtime.AcceptedActionCount + "   已拒绝 " + runtime.RejectedActionCount + "   重复 " + runtime.DuplicateActionCount);
        }
        GUILayout.Space(8f);
        GUILayout.Label("F1 创建主机  |  F2 加入  |  F3 停止  |  F6 面板", mutedStyle!);
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
        GUI.DragWindow(new Rect(0f, 0f, windowRect.width, 42f));
    }

    private static string GetStatusNotice(DarkwoodAdapterRuntime? runtime)
    {
        if (runtime == null) return string.Empty;
        if (runtime.State == ConnectionState.Failed)
            return ConnectionErrors.Describe(runtime.SessionError, runtime.SessionPort);
        if (runtime.IsHost)
        {
            if (runtime.State != ConnectionState.Ready) return $"正在启动联机监听（端口 {runtime.SessionPort}）……";
            if (!runtime.TcpListening) return "TCP 尚未就绪，请通过 Steam 好友列表加入。";
            return DarkwoodAdapterRuntime.HostWorldLoaded
                ? $"正在监听 TCP {runtime.SessionPort}。使用 Radmin 时，请让队友填写你在 Radmin 中的 IP 地址。"
                : $"正在监听 TCP {runtime.SessionPort}。请先读档，等待世界加载完成后再让队友加入。";
        }
        if (runtime.IsClient)
        {
            if (runtime.UsingSteam && runtime.State == ConnectionState.Connecting) return "正在通过 Steam P2P 连接好友……";
            if (runtime.UsingSteam && runtime.State == ConnectionState.VersionChecking) return "Steam 已连接，正在核对联机版本……";
            if (runtime.State == ConnectionState.Connecting) return $"正在连接主机的 TCP 端口 {runtime.SessionPort}……";
            if (runtime.State == ConnectionState.VersionChecking) return "TCP 已接通，正在等待主机确认联机版本……";
            if (runtime.State == ConnectionState.Ready) return "联机已就绪。";
        }
        return string.Empty;
    }

    private bool Save(DarkwoodAdapterRuntime? runtime)
    {
        if (runtime == null) { notice = "联机运行时不可用。"; return false; }
        try
        {
            if (!runtime.ApplyNetworkConfiguration(address, port, out var error)) { notice = error; return false; }
            if (!runtime.ApplyPlayerName(playerName, out var nameError)) { notice = nameError; return false; }
            notice = "网络配置已保存。";
            return true;
        }
        catch (Exception error)
        {
            notice = "无法保存联机配置，请检查配置文件的写入权限。";
            DarkwoodAdapterRuntime.LogMessage("[UI] " + notice + " " + error);
            return false;
        }
    }

    private void Run(DarkwoodAdapterRuntime? runtime, bool host)
    {
        notice = string.Empty;
        try { if (host) runtime?.StartHost(); else if (runtime?.CanRetryJoin == true) runtime.RetryJoin(); else runtime?.ConnectClient(); }
        catch (Exception error)
        {
            notice = host ? "无法创建主机，请查看 BepInEx 日志。" : "无法启动连接，请查看 BepInEx 日志。";
            DarkwoodAdapterRuntime.LogMessage("[UI] " + notice + " " + error);
        }
    }
}
