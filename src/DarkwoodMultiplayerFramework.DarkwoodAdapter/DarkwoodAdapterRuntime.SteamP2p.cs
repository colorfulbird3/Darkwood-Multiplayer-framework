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
    private SteamP2pEndpoint? pendingFriend, steamHost, chapterSteamHost;
    private readonly List<SteamP2pJoinRequest> friendRequests = new();
    private readonly List<SteamP2pBackendEvent> staleEvents = new();
    private float nextSteamCheck, pendingUntil;
    private bool checkedLaunch;
    private readonly bool isolatedTest = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DMF_AUTOTEST"));
    private bool IsolatedSteamTest => isolatedTest || autoSelfTestConfig?.Value == true;
    internal bool UsingSteam => steamHost.HasValue;
    internal bool TcpListening => tcpListener?.IsActive == true;
    internal string SteamStatus { get; private set; } = "等待 Steam 初始化。";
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

    private bool HasRoom => hostSession != null && hostSession.IsActive &&
        hostSession.ReadyPeerCount < hostSession.MaxPeers;
    private bool HostAcceptsSteam() => !quitting && IsHost && AllowSteamFriends && HasRoom &&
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
        tcpListener = new TelepathyServerTransport(telepathyPath);
        try { EnsureSteam(); }
        catch (Exception e) { log?.LogWarning("[P2P] Steam 初始化失败，保留 TCP：" + e.Message); }
        if (steam == null || !AllowSteamFriends) return tcpListener;
        steamListener = new SteamP2pServerTransport(steam, s => log?.LogInfo(s));
        return new CompositeServerTransport(new IServerTransport[] { tcpListener, steamListener }, s => log?.LogInfo(s));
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
        if (!CanDialSteam(target)) return;
        if (hostSession != null || (clientSession != null && !CanRetryJoin) ||
            waitingChapter.Length != 0 || Player.Instance != null)
        {
            log?.LogWarning("[P2P] 当前游戏未退出，已忽略加入请求。请回到主菜单后重试。");
            return;
        }
        pendingUntil = Time.unscaledTime + 60f;
        pendingFriend = target;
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
            if (!pendingFriend.HasValue) return;
            if (!AllowSteamFriends || Time.unscaledTime > pendingUntil || hostSession != null ||
                Player.Instance != null || (clientSession != null && !CanRetryJoin) || waitingChapter.Length != 0)
            {
                pendingFriend = null;
                return;
            }
            if (CurrentScene != "Darkwood" || global::Core.loadingGame || Singleton<SaveManager>.Instance == null) return;
            var target = pendingFriend.Value;
            pendingFriend = null;
            ConnectClientVia(target);
            GetComponent<DarkwoodMultiplayerPanel>()?.ShowSteamJoin();
        }
        catch (Exception error)
        {
            nextSteamCheck = Time.unscaledTime + 10f;
            SteamStatus = "Steam P2P 暂不可用，请检查 Steam 登录状态。";
            log?.LogWarning("[P2P] " + error.Message);
        }
    }

    private void UpdatePresence()
    {
        if (!AllowSteamFriends) { SteamStatus = "Steam 好友联机已关闭。"; return; }
        if (steam == null || !SteamUser.BLoggedOn())
        {
            advertiser?.Clear();
            SteamStatus = "Steam 未连接。请从 Steam 启动游戏，或使用 TCP。";
            return;
        }
        if (!IsHost)
        {
            SteamStatus = UsingSteam ? "连接方式：Steam P2P" : "在主菜单右键 Steam 好友，选择“加入游戏”。";
            return;
        }
        if (!HostAcceptsSteam() || !hostRegistryStable || registryDirty || !HostWorldLoaded)
        {
            advertiser?.Clear();
            SteamStatus = steamListener?.IsActive != true ? "Steam 监听未启动，请停止后重新创建。" :
                !HasRoom ? "房间已满，Steam 加入入口已隐藏。" : "等待主机世界就绪后开放 Steam 加入。";
            return;
        }
        if (!advertiser!.IsAdvertising && advertiser.Advertise(steam.LocalSteamId, (ushort)SessionPort))
            log?.LogInfo("[P2P] Steam 好友加入已开放。");
        SteamStatus = advertiser.IsAdvertising ? "Steam 好友可右键你的名字选择“加入游戏”。" : "Steam 好友入口设置失败，正在重试。";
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
        pendingFriend = steamHost = chapterSteamHost = null;
        tcpListener = steamListener = null;
        nextSteamCheck = 0;
        advertiser?.Clear();
    }
}
