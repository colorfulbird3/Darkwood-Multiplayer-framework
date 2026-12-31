using System;
using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using Steamworks;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private SteamworksSteamP2pBackend? steam;
    private SteamP2pHostAdvertiser? advertiser;
    private SteamP2pServerTransport? steamListener;
    private IServerTransport? tcpListener;
    private readonly SteamFriendJoinQueue invites = new();
    private CompositeServerTransport? roomTransport;
    private SteamP2pEndpoint? steamHost, chapterSteamHost;
    private readonly List<SteamP2pJoinRequest> friendRequests = new();
    private readonly List<SteamP2pBackendEvent> staleEvents = new();
    private float nextSteamCheck, nextSteamListen;
    private bool checkedLaunch;
    private readonly bool isolatedTest = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DMF_AUTOTEST"));
    private bool IsolatedSteamTest => isolatedTest || autoSelfTestConfig?.Value == true;
    internal bool UsingSteam => steamHost.HasValue;
    internal bool TcpListening => tcpListener?.IsActive == true;
    private static string SteamText(string zh, string en) => DarkwoodMultiplayerPanel.English ? en : zh;
    internal string SteamStatus { get; private set; } = SteamText("等待 Steam 初始化。", "Waiting for Steam…");
    internal bool AllowSteamFriends
    {
        get => steamFriendsConfig?.Value == true;
        set
        {
            if (steamFriendsConfig == null || hostSession != null || clientSession != null) return;
            steamFriendsConfig.Value = value;
            nextSteamCheck = 0;
        }
    }

    internal string LobbyTransportLabel
    {
        get
        {
            if (!IsHost) return UsingSteam ? "Steam P2P" : "TCP " + SessionPort;
            var tcp = TcpListening ? "TCP " + SessionPort : "";
            if (steamListener?.IsActive == true)
                return (TcpListening ? tcp + "  +  " : "") + "Steam P2P";
            if (AllowSteamFriends && !IsolatedSteamTest)
                return tcp + SteamText("  /  Steam 等待中", "  /  Steam pending");
            return TcpListening ? tcp : SteamText("正在监听…", "Starting…");
        }
    }

    private bool HasRoom => hostSession != null && hostSession.IsActive &&
        hostSession.ReadyPeerCount < hostSession.MaxPeers;
    private bool HostAcceptsSteam() => !quitting && IsHost && AllowSteamFriends && HasRoom &&
        Lobby?.CanAcceptSteamJoin(HostWorldLoaded && hostRegistryStable && !registryDirty) == true &&
        steamListener?.IsActive == true && SteamUser.BLoggedOn();

    // Vanilla SteamManager owns SteamAPI.Init, RunCallbacks and Shutdown.
    private void EnsureSteam()
    {
        if (IsolatedSteamTest || steam != null || !AllowSteamFriends ||
            UnityEngine.Object.FindObjectOfType<SteamManager>() == null ||
            !SteamManager.Initialized || !SteamUser.BLoggedOn() || SteamUtils.GetAppID().m_AppId != 274520) return;
        steam = new SteamworksSteamP2pBackend(log) { AllowIncoming = HostAcceptsSteam };
        advertiser = new SteamP2pHostAdvertiser(steam);
        steam.InitRelayNetworkAccess();
        log?.LogInfo("[P2P] 已注册好友加入回调。");
        if (checkedLaunch) return;
        checkedLaunch = true;
        if (SteamP2pJoinRules.TryExtractConnectFromCommandLine(steam.GetLaunchCommandLine(), out _, out var target) ||
            SteamP2pJoinRules.TryExtractConnectFromArgs(Environment.GetCommandLineArgs(), out _, out target))
            QueueFriend(target);
    }

    private IServerTransport CreateServer()
    {
        tcpListener = TransportRegistry.Shared.CreateServer(telepathyPath);
        try { EnsureSteam(); }
        catch (Exception e) { log?.LogWarning("[P2P] Steam 初始化失败，保留 TCP：" + e.Message); }
        if (IsolatedSteamTest || !AllowSteamFriends) return tcpListener;
        if (steam == null) return roomTransport = new CompositeServerTransport(new[] { tcpListener }, s => log?.LogInfo(s));
        steamListener = new SteamP2pServerTransport(steam, s => log?.LogInfo(s));
        return roomTransport = new CompositeServerTransport(new IServerTransport[] { tcpListener, steamListener }, s => log?.LogInfo(s));
    }

    private bool CanDialSteam(SteamP2pEndpoint target)
    {
        try
        {
            EnsureSteam();
            return AllowSteamFriends && steam != null && SteamUser.BLoggedOn() && steam.IsFriend(target.SteamId);
        }
        catch (Exception e) { log?.LogWarning("[P2P] " + e.Message); return false; }
    }

    private void QueueFriend(SteamP2pEndpoint target)
    {
        if (!AllowSteamFriends || quitting) return;
        if (hostSession != null || (clientSession != null && !CanRetryJoin) ||
            waitingChapter.Length != 0 || Player.Instance != null)
        {
            log?.LogWarning("[P2P] 当前游戏未退出，已忽略加入请求。请回到主菜单后重试。");
            return;
        }
        invites.Offer(target, Time.unscaledTime);
        log?.LogInfo("[P2P] 收到好友加入请求，等待主菜单就绪。");
    }

    private void TickSteam()
    {
        if (IsolatedSteamTest) return;
        try
        {
            if (Time.unscaledTime >= nextSteamCheck)
            {
                nextSteamCheck = Time.unscaledTime + 1f;
                EnsureSteam();
                UpdatePresence();
            }
            if (steam == null) return;
            friendRequests.Clear();
            steam.PollJoinRequests(friendRequests);
            foreach (var request in friendRequests)
            {
                if (request.FriendSteamId != 0 && SteamP2pJoinRules.TryResolve(request.FriendSteamId,
                    request.ConnectString, out var endpoint, out _)) QueueFriend(endpoint);
                else log?.LogWarning("[P2P] 已忽略无效的好友连接请求。");
            }
            if (steamListener == null && !UsingSteam)
            {
                staleEvents.Clear();
                steam.PollEvents(staleEvents);
            }
            if (!invites.Pending) return;
            var allowed = !quitting && AllowSteamFriends && hostSession == null && Player.Instance == null &&
                (clientSession == null || CanRetryJoin) && waitingChapter.Length == 0;
            var ready = CurrentScene == "Darkwood" && !global::Core.loadingGame && Singleton<SaveManager>.Instance != null;
            if (!invites.TryTake(Time.unscaledTime, allowed, ready, CanDialSteam, out var target)) return;
            ConnectClientVia(target);
            GetComponent<DarkwoodMultiplayerPanel>()?.ShowSteamJoin();
        }
        catch (Exception error)
        {
            nextSteamCheck = Time.unscaledTime + 10f;
            SteamStatus = SteamText("Steam P2P 暂不可用，请检查 Steam 登录状态。", "Steam P2P unavailable. Check your sign-in.");
            log?.LogWarning("[P2P] " + error.Message);
        }
    }

    private void UpdatePresence()
    {
        if (!AllowSteamFriends) { SteamStatus = SteamText("Steam 好友联机已关闭。", "Steam friend joins disabled."); return; }
        if (steam == null || !SteamUser.BLoggedOn())
        {
            advertiser?.Clear();
            SteamStatus = SteamText("Steam 未连接。请从 Steam 启动游戏，或使用 TCP。", "Steam offline. Launch from Steam or use TCP.");
            return;
        }
        if (!IsHost)
        {
            SteamStatus = UsingSteam ? SteamText("连接方式：Steam P2P", "Transport: Steam P2P") : SteamText("在主菜单右键 Steam 好友，选择“加入游戏”。", "At the main menu, right-click a Steam friend and select Join Game.");
            return;
        }
        if (roomTransport != null && steamListener?.IsActive != true && Time.unscaledTime >= nextSteamListen)
        {
            nextSteamListen = Time.unscaledTime + 5f;
            steamListener ??= new SteamP2pServerTransport(steam, s => log?.LogInfo(s));
            roomTransport.TryStartSteam(steamListener);
        }
        if (!HostAcceptsSteam())
        {
            advertiser?.Clear();
            SteamStatus = steamListener?.IsActive != true ? SteamText("Steam 监听暂不可用，正在重试。", "Steam listener unavailable. Retrying…") :
                !HasRoom ? SteamText("房间已满，Steam 加入入口已隐藏。", "Room full. Steam join hidden.") : SteamText("正在加载存档，世界就绪后恢复 Steam 加入。", "Loading a save. Steam joins resume when the world is ready.");
            return;
        }
        if (!advertiser!.IsAdvertising && advertiser.Advertise(steam.LocalSteamId, (ushort)SessionPort))
            log?.LogInfo("[P2P] Steam 好友加入已开放。");
        SteamStatus = advertiser.IsAdvertising ? SteamText("Steam 好友可右键你的名字选择“加入游戏”。", "Your Steam friends can now select Join Game.") : SteamText("Steam 好友入口设置失败，正在重试。", "Could not publish Steam presence. Retrying…");
    }

    public void ConnectClient()
    {
        var value = ConfiguredAddress.Trim();
        if (!SteamP2pAddress.LooksLikeSteamAddress(value)) { ConnectClientVia(null); return; }
        if (SteamP2pAddress.TryParse(value, (ushort)Port, out var target)) ConnectClientVia(target);
        else log?.LogWarning("[P2P] SteamID 或虚拟端口无效。");
    }

    private void StopSteamRoom()
    {
        invites.Clear();
        roomTransport = null;
        nextSteamListen = 0;
        steamHost = chapterSteamHost = null;
        tcpListener = steamListener = null;
        nextSteamCheck = 0;
        advertiser?.Clear();
    }
}
