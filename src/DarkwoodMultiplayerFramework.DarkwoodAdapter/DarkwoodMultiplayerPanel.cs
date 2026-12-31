using System;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>Small IMGUI control surface for the standalone host/client runtime.</summary>
public sealed class DarkwoodMultiplayerPanel : MonoBehaviour
{
    internal static BepInEx.Configuration.ConfigEntry<string>? Language;
    internal static bool English => Language?.Value == "en";
    private static string L(string zh, string en) => English ? en : zh;
    private bool choosingLanguage;

    private void SelectLanguage(string value)
    {
        choosingLanguage = false;
        notice = string.Empty;
        try { if (Language != null) Language.Value = value; }
        catch (Exception) { notice = L("语言设置保存失败。", "Could not save language."); }
    }

    private Rect windowRect = new Rect(40f, 20f, 430f, 520f);
    private Vector2 scrollPosition;
    private bool visible;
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

    private bool wasInLobby;
    private void Update()
    {
        TickAutoTest();
        var inLobby = DarkwoodAdapterRuntime.Instance?.InLobby == true;
        if (inLobby != wasInLobby)
        {
            wasInLobby = inLobby;
            scrollPosition = Vector2.zero;
            var show = inLobby || DarkwoodAdapterRuntime.Instance?.State == ConnectionState.Failed;
            if (visible != show) SetVisible(show);
        }
        var f6 = Input.GetKey(KeyCode.F6);
        if (!inLobby && f6 && !f6WasDown) SetVisible(!visible);
        f6WasDown = f6;
        var f9 = Input.GetKey(KeyCode.F9);
        if (!inLobby && f9 && !f9WasDown) TryQuickLoad();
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
        if (runtime.InLobby && runtime.Lobby != null)
        {
            if (autoTestRole == "host" && runtime.CanLaunch && runtime.Lobby.Members.Count > 1) runtime.LaunchRoom();
            if (autoTestRole == "client" && runtime.IsClient && runtime.Lobby.Members.Any(m => m.Id == runtime.LocalPeerId && !m.Ready))
                runtime.SetLobbyReady(true);
            return;
        }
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
                notice = L("F9 快速读档只在主菜单可用", "Quick load (F9) is only available in the main menu.");
                DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：当前不在主菜单场景。");
                return;
            }
            var ui = Singleton<global::UI>.Instance;
            if (ui == null) { notice = L("游戏尚未就绪（UI 为空）", "Game UI is not ready."); DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：UI 单例为空。"); return; }
            if (global::Player.Instance != null) { notice = L("已经在游戏世界中", "Already in the game world."); DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：Player 已存在（已在世界）。"); return; }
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
            if (profiles == null || profiles.Count == 0) { notice = L("没有可用存档档案（profs.dat 未加载）", "No save profiles available."); DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：profiles 为空（已尝试 loadGameProfiles）。"); return; }
            var profile = profiles.FirstOrDefault(p => p != null && p.Active) ?? profiles.FirstOrDefault(p => p != null && p.id == 1);
            if (profile == null) { notice = L("没有激活的存档档案", "No active profile."); DarkwoodAdapterRuntime.LogMessage("[UI] F9 拒绝：没有可用 profile。"); return; }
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
            notice = L($"正在读档进入 {sceneName}（prof{profile.id}）", $"Loading {sceneName} (prof{profile.id})");
            DarkwoodAdapterRuntime.LogMessage($"[UI] F9 读档：prof{profile.id} → LoadScene({sceneName})，loadingGame=true，等待 WorldGenerator.Start → SaveManager.Load。");
        }
        catch (Exception error)
        {
            notice = L("快速读档失败，请查看 BepInEx 日志。", "Quick load failed. Check the BepInEx log.");
            DarkwoodAdapterRuntime.LogMessage("[UI] F9 快速读档失败：" + error);
        }
    }

    internal void ShowSteamJoin()
    {
        notice = string.Empty;
        if (visible) return;
        SetVisible(true);
    }

    private void SetVisible(bool next)
    {
        visible = next;
        DarkwoodAdapterRuntime.LogMessage(next ? L("联机面板已显示（F6）。", "Panel open (F6).") : L("联机面板已隐藏（F6）。", "Panel hidden (F6)."));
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
        if (paper != null) Destroy(paper);
        if (visible) { UnityEngine.Cursor.lockState = previousLockMode; UnityEngine.Cursor.visible = previousCursorVisible; }
    }

    private void OnGUI()
    {
        if (!visible) return;
        InitializeStyles();
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime?.InLobby == true)
        {
            DrawLobby(runtime);
            return;
        }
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

    private static string ProgressText(string progress)
    {
        if (!English) return progress;
        return progress.Replace("正在接收存档：", "Receiving save: ")
            .Replace("正在校验并安装存档", "Verifying and installing save")
            .Replace("正在接收世界快照：", "Receiving world snapshot: ")
            .Replace("（", " (").Replace("）", ")");
    }

    private Texture2D? paper;
    private GUIStyle? lobbyText;
    private static readonly Color Bone = new Color(.91f,.88f,.79f);
    private static readonly Color Ochre = new Color(.86f,.67f,.38f);
    private static readonly Color Ash = new Color(.67f,.65f,.59f);
    private static readonly Color Ink = new Color(.08f,.075f,.06f);

    // Small repeatable grain, generated once without changing Unity's random state.
    private Texture2D LobbyPaper()
    {
        if (paper != null) return paper;
        paper = new Texture2D(256, 128, TextureFormat.RGBA32, false);
        var rng = new System.Random(73);
        var pixels = new Color32[256 * 128];
        for (int i = 0; i < pixels.Length; i++)
        {
            int tone = 23 + rng.Next(-6,7) + (rng.Next(200) == 0 ? 28 : 0);
            pixels[i] = new Color32((byte)(tone+2),(byte)(tone+1),(byte)(tone-2),252);
        }
        paper.SetPixels32(pixels);
        paper.Apply(false, true);
        return paper;
    }

    private static void Fill(Rect rect, Color color)
    {
        var before = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = before;
    }

    private void Letter(Rect rect, string value, int size, Color color, TextAnchor align = TextAnchor.MiddleLeft, bool bold = false)
    {
        var style = lobbyText ??= new GUIStyle { font = uiFont, richText = false, clipping = TextClipping.Clip };
        style.fontSize = size;
        style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        style.normal.textColor = color;
        style.alignment = align;
        GUI.Label(rect, value, style);
    }

    private bool LobbyButton(Rect rect, string label, bool primary = false, bool enabled = true)
    {
        var hover = enabled && rect.Contains(Event.current.mousePosition);
        var hot = primary && enabled;
        Fill(rect, hot || hover ? Ochre : new Color(.38f,.35f,.29f));
        if (!hot) Fill(new Rect(rect.x+1,rect.y+1,rect.width-2,rect.height-2), hover ? new Color(.24f,.21f,.16f) : Ink);
        else if (hover) Fill(rect, new Color(1f,.88f,.62f,.4f));
        Letter(rect,label,16,hot ? Ink : enabled ? Bone : Ash,TextAnchor.MiddleCenter,hot);
        return enabled && GUI.Button(rect, GUIContent.none, GUIStyle.none);
    }

    private void DrawLobby(DarkwoodAdapterRuntime runtime)
    {
        var room = runtime.Lobby!;
        var local = room.Members.First(m => m.Id == runtime.LocalPeerId);
        const float w = 540f;
        float h = 216 + 46 * room.Members.Count;
        var scale = Mathf.Min(Mathf.Clamp(Screen.height / 900f, 1f, 1.5f), (Screen.width-24)/w, (Screen.height-24)/h);
        var old = GUI.matrix;
        Fill(new Rect(0,0,Screen.width,Screen.height),new Color(.02f,.015f,.01f,.56f));
        GUI.matrix = Matrix4x4.TRS(new Vector3(Mathf.Round((Screen.width-w*scale)/2),Mathf.Round((Screen.height-h*scale)/2),0), Quaternion.identity, new Vector3(scale,scale,1));
        try
        {
            Fill(new Rect(-6,-6,w+12,h+12),new Color(0,0,0,.68f));
            Fill(new Rect(-1,-1,w+2,h+2),new Color(.52f,.43f,.29f));
            GUI.DrawTexture(new Rect(0,0,w,h),LobbyPaper());
            Fill(new Rect(26,0,48,3),Ochre);
            Letter(new Rect(26,13,396,20),"D A R K W O O D    /    " + runtime.LobbyTransportLabel,12,Ochre);
            Letter(new Rect(26,34,295,40),L("联机大厅","CO-OP LOBBY"),26,Bone,TextAnchor.MiddleLeft,true);
            Letter(new Rect(300,34,214,40),$"{room.Members.Count}  /  {room.Capacity}",22,Ochre,TextAnchor.MiddleRight,true);
            var lang = new Rect(427,8,87,26);
            Letter(lang,L("中文  /  EN","EN  /  中文"),12,lang.Contains(Event.current.mousePosition) ? Ochre : Ash,TextAnchor.MiddleRight);
            if (GUI.Button(lang,GUIContent.none,GUIStyle.none)) SelectLanguage(English ? "zh-CN" : "en");
            Fill(new Rect(26,81,488,1),new Color(.4f,.35f,.26f));
            int row = 0;
            foreach (var m in room.Members)
            {
                var y = 91 + row * 46;
                var tint = m.Id == 0 ? Ochre : m.Ready ? new Color(.68f,.79f,.57f) : new Color(.85f,.56f,.42f);
                Fill(new Rect(26,y,488,42),new Color(.92f,.83f,.64f,m == local ? .10f : .042f));
                if (m == local) Fill(new Rect(26,y,3,42),Ochre);
                Letter(new Rect(40,y,34,42),(++row).ToString("D2"),13,Ash);
                Letter(new Rect(77,y,283,42),m.Name,17,Bone);
                if (m == local) Letter(new Rect(361,y,46,42),L("你","You"),13,Ochre,TextAnchor.MiddleCenter);
                Letter(new Rect(411,y,88,42),m.Id == 0 ? L("房主","Host") : m.Ready ? L("已准备","Ready") : L("未准备","Not ready"),15,tint,TextAnchor.MiddleRight);
            }
            var hint = runtime.IsHost ? !room.CanStart ? L("等待所有访客准备","Waiting for all guests to ready up") :
                DarkwoodAdapterRuntime.HostWorldLoaded ? L("确认后进入当前世界","Continue in the current world") :
                L("确认开始后，请在主菜单选择存档","Select a save in the main menu after starting") :
                !local.Ready ? L("准备好后，等待房主开始游戏","Ready up to let the host start") :
                room.Started ? L("等待房主加载存档…","Waiting for the host to load…") : L("等待房主确认开始","Waiting for the host to start");
            Letter(new Rect(26,h-118,488,42),hint,14,Ash);
            var main = new Rect(208,h-68,306,43);
            if (runtime.IsHost)
            {
                if (LobbyButton(main,L("确认开始","Start game"),true,runtime.CanLaunch)) runtime.LaunchRoom();
            }
            else if (room.Started && local.Ready) Letter(main,L("载入中…","Loading…"),16,Ochre,TextAnchor.MiddleCenter);
            else if (LobbyButton(main,local.Ready ? L("取消准备","Unready") : L("准备","Ready"),!local.Ready)) runtime.SetLobbyReady(!local.Ready);
            if (LobbyButton(new Rect(26,h-68,169,43),runtime.IsHost ? L("解散房间","Close room") : L("退出大厅","Leave lobby")))
                runtime.StopNetwork();
        }
        finally { GUI.matrix = old; }
    }

    private void DrawWindow(int id)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        GUILayout.BeginVertical();
        var x = windowRect.width - 146f;
        if (!choosingLanguage)
        {
            if (GUI.Button(new Rect(x, 8f, 136f, 28f), L("Language · 中文", "Language · EN")))
                choosingLanguage = true;
        }
        else
        {
            if (GUI.Button(new Rect(x, 8f, 60f, 28f), "中文")) SelectLanguage("zh-CN");
            if (GUI.Button(new Rect(x + 62f, 8f, 74f, 28f), "English")) SelectLanguage("en");
        }
        GUILayout.Label(L("DARKWOOD 联机框架", "DARKWOOD CO-OP"), titleStyle!);
        GUILayout.Label(Plugin.DisplayVersion + L("  |  F6 关闭", "  ·  F6 Close"), mutedStyle!);
        GUILayout.Space(8f);

        scrollPosition = GUILayout.BeginScrollView(scrollPosition, false, true, GUILayout.ExpandHeight(true));

        if (runtime != null)
        {
            var old = GUI.enabled;
            GUI.enabled = old && !runtime.IsHost && !runtime.IsClient;
            var allowed = GUILayout.Toggle(runtime.AllowSteamFriends, L("Steam P2P · 允许好友右键加入大厅（同时保留 TCP）","Steam P2P · Allow friends to join the lobby alongside TCP"));
            GUI.enabled = old;
            if (allowed != runtime.AllowSteamFriends) runtime.AllowSteamFriends = allowed;
            GUILayout.Label(runtime.SteamStatus, mutedStyle!);
        }
        GUILayout.Label(L("主机 IP 或 SteamID64（通过好友列表加入时无需填写）","IP or SteamID64 (optional for friend joins)"));
        address = GUILayout.TextField(address, 128);
        GUILayout.Label(L("TCP 端口", "TCP port"));
        port = GUILayout.TextField(port, 5);
        GUILayout.Label(L("玩家名称（热加入身份，主机据此保存你的物品）", "Player name (used to restore your inventory)"));
        playerName = GUILayout.TextField(playerName, 64);

        GUILayout.Label(L("联机人数（含主机；新生成的柜子物品倍率）", "Players including host (scales new container loot)"));
        GUILayout.BeginHorizontal();
        for (var players = 2; players <= 8; players++)
        {
            var oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && runtime != null && !runtime.IsHost && !runtime.IsClient;
            if (GUILayout.Button(runtime != null && runtime.ConfiguredPlayerCount == players ? "[" + players + "]" : players.ToString(), GUILayout.Height(26f)))
                runtime?.SetPlayerCount(players);
            GUI.enabled = oldEnabled;
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(L("保存", "Save"), GUILayout.Height(30f))) Save(runtime);
        var beforeHost = GUI.enabled;
        GUI.enabled = beforeHost && runtime != null && !runtime.IsHost && !runtime.IsClient;
        if (GUILayout.Button(L("创建", "Host"), GUILayout.Height(30f))) { if (Save(runtime)) Run(runtime, true); }
        GUI.enabled = beforeHost;
        // A failed attempt before ServerHello can safely start a new transport.
        // Never interrupt a save transfer or world load with another Join.
        var retry = runtime?.CanRetryJoin == true;
        var joinEnabled = retry || (runtime != null && !runtime.IsHost && !runtime.IsClient && runtime.State == ConnectionState.Disconnected);
        var oldGuiEnabled = GUI.enabled;
        GUI.enabled = oldGuiEnabled && joinEnabled;
        if (GUILayout.Button(retry ? L("重试加入","Retry") : L("加入","Join"), GUILayout.Height(30f)))
        {
            if ((retry && runtime?.UsingSteam == true) || Save(runtime)) Run(runtime, false);
        }
        GUI.enabled = oldGuiEnabled;
        if (GUILayout.Button(L("停止", "Stop"), GUILayout.Height(30f))) { runtime?.StopNetwork(); notice = L("联机会话已停止。", "Session stopped."); }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        if (!string.IsNullOrEmpty(notice)) GUILayout.Label(notice, mutedStyle!);
        var statusNotice = GetStatusNotice(runtime);
        if (!string.IsNullOrEmpty(statusNotice))
            GUILayout.Label(statusNotice, runtime?.State == ConnectionState.Failed ? errorStyle! : mutedStyle!);
        GUILayout.Space(6f);
        GUILayout.Label(L("连接状态", "Connection"), statusStyle!);
        if (runtime == null) GUILayout.Label(L("联机运行时不可用", "Multiplayer unavailable"));
        else
        {
            GUILayout.Label(L("角色        ", "Role        ") + (runtime.IsHost ? L("主机", "Host") : runtime.IsClient ? L("客户端", "Client") : L("离线", "Offline")));
            GUILayout.Label(L("状态        ", "State        ") + (English ? System.Text.RegularExpressions.Regex.Replace(runtime.State.ToString(), "([a-z])([A-Z])", "$1 $2") : runtime.StateDisplay));
            if (!string.IsNullOrEmpty(runtime.TransferProgress)) GUILayout.Label(L("进度        ", "Progress        ") + ProgressText(runtime.TransferProgress), mutedStyle!);
            if (runtime.IsHost) GUILayout.Label(L("监听端口    ", "Listening on ") + (runtime.TcpListening ? "TCP " : "Steam ") + runtime.SessionPort);
            else if (runtime.IsClient) GUILayout.Label(runtime.UsingSteam ? L("连接方式    Steam P2P","Transport    Steam P2P") : L("连接地址    ", "Server    ") + runtime.SessionAddress + ":" + runtime.SessionPort);
            GUILayout.Label(L("玩家 ID     ", "Player ID     ") + runtime.LocalPeerId);
            if (runtime.IsHost) GUILayout.Label(L("就绪玩家    ", "Ready players    ") + runtime.ReadyPeerCount);
            GUILayout.Label(L("场景        ", "Scene        ") + runtime.CurrentScene);
            if (runtime.IsClient) GUILayout.Label(L("已绑定实体  ", "Bound entities  ") + runtime.replication.BoundEntityCount);
            else GUILayout.Label(L("实体注册表  ", "Registry  ") + runtime.RegistryCount + (runtime.RegistryDigest.Length > 10 ? "  " + runtime.RegistryDigest.Substring(0, 10) + "..." : string.Empty));
            if (runtime.IsClient) GUILayout.Label(L("握手完成    ", "Handshake complete    ") + (runtime.HandshakeComplete ? L("是", "Yes") : L("否", "No")));
            GUILayout.Space(8f);
            GUILayout.Label(L("动作统计", "Actions"), statusStyle!);
            GUILayout.Label(L("已接受 ", "Accepted ") + runtime.AcceptedActionCount + L("   已拒绝 ", "   Rejected ") + runtime.RejectedActionCount + L("   重复 ", "   Duplicates ") + runtime.DuplicateActionCount);
        }
        GUILayout.Space(8f);
        GUILayout.Label(L("F1 创建主机  |  F2 加入  |  F3 停止  |  F6 面板", "F1 Host   •   F2 Join   •   F3 Stop   •   F6 Panel"), mutedStyle!);
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
        GUI.DragWindow(new Rect(0f, 0f, x, 42f));
    }

    private static string GetStatusNotice(DarkwoodAdapterRuntime? runtime)
    {
        if (runtime == null) return string.Empty;
        if (runtime.State == ConnectionState.Failed)
            return ConnectionErrors.Describe(runtime.SessionError, runtime.SessionPort, English);
        if (runtime.IsHost)
        {
            if (runtime.State != ConnectionState.Ready) return L($"正在启动 联机监听（端口 {runtime.SessionPort}）……", $"Opening port {runtime.SessionPort}…");
            if (!runtime.TcpListening) return L("TCP 不可用，请通过 Steam 好友列表加入。","TCP unavailable. Join via Steam Friends.");
            return DarkwoodAdapterRuntime.HostWorldLoaded
                ? L($"正在监听 TCP {runtime.SessionPort}。使用 Radmin 时，请让队友填写你在 Radmin 中的 IP 地址。", $"Listening on TCP {runtime.SessionPort}. On Radmin, share your Radmin IP with your teammates.")
                : L($"正在监听 TCP {runtime.SessionPort}。请在主菜单选择存档，加载完成后，已准备的队友将自动进入。", $"Listening on TCP {runtime.SessionPort}. Select a save in the main menu. Ready guests will join when the world loads.");
        }
        if (runtime.IsClient)
        {
            if (runtime.UsingSteam && runtime.State == ConnectionState.Connecting) return L("正在通过 Steam P2P 连接好友……","Connecting via Steam P2P…");
            if (runtime.UsingSteam && runtime.State == ConnectionState.VersionChecking) return L("Steam 已连接，正在核对联机版本……","Connected via Steam. Verifying versions…");
            if (runtime.State == ConnectionState.Connecting) return L($"正在连接主机的 TCP 端口 {runtime.SessionPort}……", $"Connecting to TCP port {runtime.SessionPort}…");
            if (runtime.State == ConnectionState.VersionChecking) return L("TCP 已接通，正在等待主机确认联机版本……", "Connected. Waiting for the host to verify the version…");
            if (runtime.State == ConnectionState.Ready) return L("联机已就绪。", "Ready to play.");
        }
        return string.Empty;
    }

    private bool Save(DarkwoodAdapterRuntime? runtime)
    {
        if (runtime == null) { notice = L("联机运行时不可用。", "Multiplayer unavailable."); return false; }
        try
        {
            if (!runtime.ApplyNetworkConfiguration(address, port, out var error)) { notice = L(error, "Check the host address and TCP port (1–65535)."); return false; }
            if (!runtime.ApplyPlayerName(playerName, out var nameError)) { notice = L(nameError, "Please enter a valid player name."); return false; }
            notice = L("网络配置已保存。", "Network settings saved.");
            return true;
        }
        catch (Exception error)
        {
            notice = L("无法保存联机配置，请检查配置文件的写入权限。", "Cannot save settings. Check write permissions.");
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
            notice = host ? L("无法创建主机，请查看 BepInEx 日志。", "Hosting failed. Check the BepInEx log.") : L("无法启动连接，请查看 BepInEx 日志。", "Connection failed. Check the BepInEx log.");
            DarkwoodAdapterRuntime.LogMessage("[UI] " + notice + " " + error);
        }
    }
}
