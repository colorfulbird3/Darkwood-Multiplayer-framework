using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using DarkwoodMultiplayerFramework.Actions;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Entities;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;


namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private bool f8WasDown;
    private void PollHotkeys()
    {
        var f1 = Input.GetKey(KeyCode.F1); var f2 = Input.GetKey(KeyCode.F2); var f3 = Input.GetKey(KeyCode.F3); var f8 = Input.GetKey(KeyCode.F8);
        try
        {
            if (f1 && !f1WasDown && !IsHost && !IsClient) StartHost();
            if (f2 && !f2WasDown && !InLobby) ConnectClient();
            if (f3 && !f3WasDown) { StopNetwork(); log?.LogInfo("联机会话已停止。"); }
            if (f8 && !f8WasDown) DumpSelectedEntityTrace();
        }
        catch (Exception error) { log?.LogError($"Standalone network command failed: {error}"); }
        finally { f1WasDown = f1; f2WasDown = f2; f3WasDown = f3; f8WasDown = f8; }
    }

    /// <summary>F8 DEBUG：鼠标指向世界对象时，打印 EntityId / 组件类型 / Schema / 本端 typed 状态哈希，
    /// 真机可直接指着同一个捕兽夹比较 Host 与 Client 的状态。</summary>
    private void DumpSelectedEntityTrace()
    {
        var player = Player.Instance;
        var target = player != null ? player.selectedObject : null;
        if (target == null) { log?.LogInfo("[WORLD-TRACE] 未选中任何对象（对准世界对象后按 F8）。"); return; }
        Component component = target.GetComponent<Inventory>();
        if (component == null) component = target.GetComponent<Character>();
        if (component == null) component = target.GetComponent<Door>();
        if (component == null) component = target.GetComponent<Window>();
        if (component == null) component = target.GetComponent<Item>();
        if (component == null) { log?.LogInfo($"[WORLD-TRACE] {target.name} 无同步组件（Item/Character/Door/Window/Inventory）。"); return; }
        if (!replication.TryGetId(component, out var id)) { log?.LogInfo($"[WORLD-TRACE] {target.name} 尚未绑定 EntityId（未登录/未 ready）。"); return; }
        var adapter = replication.Adapters.Resolve(component);
        var extra = Array.Empty<byte>();
        if (adapter != null) { try { extra = adapter.Capture(component); } catch (Exception) { } }
        var hash = extra.Length > 0 ? $"{BitConverter.ToString(System.Security.Cryptography.SHA256.Create().ComputeHash(extra),0,4).Replace("-","")}" : "n/a";
        log?.LogInfo($"[WORLD-TRACE] id={id} type={component.GetType().Name} name={target.name} schema={(adapter?.SchemaId ?? 0)} extraHash={hash} pos=({component.transform.position.x:F1},{component.transform.position.y:F1},{component.transform.position.z:F1}) side={(Session.IsHost ? "HOST" : "CLIENT")}");
    }

    private void OnHandshakeSucceeded()
    {
        Session.LocalPeerId = clientSession?.PeerId ?? -1;
        Session.SessionId = clientSession?.HostSessionId ?? Guid.Empty;
        Session.IsMultiplayerActive = true;
        log?.LogInfo($"握手成功。玩家 ID：{clientSession?.PeerId}，主机会话：{clientSession?.HostSessionId}。");
        // Wait for the host to admit this peer after the world is stable.
    }
    private void OnHandshakeFailed(string error)
    {
        Session.IsMultiplayerActive = false;
        Session.Error = error;
        log?.LogError($"联机失败：{ConnectionErrors.Describe(error, SessionPort)} 详细信息：{error}");
    }
    private void OnPeerAccepted(int connectionId)
    {
        var key = "player";
        if (hostSession != null && hostSession.TryGetPeerGuestKey(connectionId, out var guestKey) && !string.IsNullOrWhiteSpace(guestKey)) key = DarkwoodPlayerService.NormalizeGuestKey(guestKey);
        if (Lobby?.Join(connectionId, key) == true) lobbyDirty = true;
        Players.SetGuestKey(connectionId, key);
        if (entry.Waiting) PublishEntry();
        log?.LogInfo($"已接受玩家连接：{connectionId}（身份 {key}）。");
    }
    private void OnPeerRejected(int connectionId, string error) => log?.LogWarning($"已拒绝玩家连接 {connectionId}：{error}");
    private void OnPeerDisconnected(int connectionId)
    {
        if (Lobby?.Leave(connectionId) == true) lobbyDirty = true;
        chapterPeers.Remove(connectionId);
        guestDrags.Remove(connectionId);
        flowSequence.Remove(connectionId);
        commitHandlers?.ReleasePeer(connectionId);
        Players.PersistGuestProfile(connectionId);
        readyPeers.Remove(connectionId);
        story.Remove(connectionId);
        loadedLocations.Remove(connectionId);
        if (entry.Waiting) ResetEntry(false);
        Combat.OnPeerDisconnected(connectionId); // 血量/倒地/攻击/营救清理归战斗服务
        outgoing.Remove(connectionId);ReleaseJoin(connectionId);RuntimeEntities.ReleasePeer(connectionId);SaveState.OnPeerDisconnected(connectionId);Players.OnPeerDisconnected(connectionId); // 远端状态清理归玩家服务
    }

    private void OnHostMessage(int peer,ProtocolEnvelope envelope)
    {
        try
        {
            if (envelope.MessageType == ProtocolMessageType.LobbyReady)
            {
                if (Lobby?.SetReady(peer, envelope.Payload) == true)
                {
                    lobbyDirty = true;
                    log?.LogInfo($"[Lobby] peer={peer} ready={envelope.Payload[0]}");
                }
                return;
            }
            if (Lobby?.Admitted(peer) != true) return;
            if (!(TestAgent != null && envelope.MessageType == ProtocolMessageType.TestControl) &&
                !HostMessagePolicy.Accepts(envelope.MessageType, readyPeers.Contains(peer), Players.IsInventoryBootstrapReady(peer)))
            {
                log?.LogWarning($"[AUTHORITY] ignored {envelope.MessageType} peer={peer}");
                return;
            }
            if(!DispatchToRouter(new PeerContext(peer,false),envelope))
                log?.LogWarning($"主机收到未注册的消息类型 {envelope.MessageType}（玩家 {peer}），已忽略。");
        }
        catch(Exception error){log?.LogError($"Host protocol handler failed for peer {peer}: {error}");Queue(peer,ProtocolMessageType.Error,ReplicationProtocolCodec.Encode(new ProtocolErrorMessage("HOST_HANDLER_FAILED",error.Message)));}
    }

    private void OnClientMessage(ProtocolEnvelope envelope)
    {
        try
        {
            if (returnChapter.Length != 0) return;
            if (envelope.MessageType == ProtocolMessageType.LobbyRoster)
            {
                Lobby = RoomLobby.Decode(envelope.Payload, LocalPeerId);
                log?.LogInfo($"[Lobby] transport={LobbyTransportLabel} count={Lobby.Members.Count}/{Lobby.Capacity} started={Lobby.Started}");
                return;
            }
            if (envelope.MessageType == ProtocolMessageType.LobbyEnter)
            {
                if (Lobby?.Started != true || !Lobby.Members.Any(m => m.Id == LocalPeerId && m.Ready)) return;
                Lobby = null;
                clientSession?.Send(ProtocolMessageType.SaveTransferRequest, ReplicationProtocolCodec.Encode(new SaveTransferRequest(Guid.NewGuid())));
                return;
            }
            if(!DispatchToRouter(new PeerContext(0,true),envelope))
                log?.LogWarning($"客户端收到未注册的消息类型 {envelope.MessageType}，已忽略。");
        }
        catch(Exception error){FailClient("CLIENT_PROTOCOL_FAILED",error);}
    }

    private void PrepareSave(int peer)
    {
        if (readyPeers.Contains(peer) || saveWindows.ContainsKey(peer) || joinStates.ContainsKey(peer)) return;
        if (!hostRegistryStable || registryDirty || !HostWorldLoaded)
        {
            if (!pendingSavePeers.ContainsKey(peer)) pendingSavePeers.Add(peer, Time.unscaledTime);
            log?.LogInfo($"[WORLD-GATE] peer={peer} waiting for loaded world and stable registry");
            return;
        }
        var manager=Singleton<SaveManager>.Instance;if(manager==null)throw new InvalidOperationException("SaveManager is unavailable.");
        var profile=global::Core.currentProfile;
        if(profile==null||!profile.Active)
        {
            // 自测：quickLoadGame 等路径不会激活档案——从档案列表恢复（主机侧通用健壮性）。
            var state=manager.loadGameProfiles();
            if(state?.profiles!=null){global::Core.profiles=state.profiles;profile=state.profiles.FirstOrDefault(p=>p!=null&&p.Active);if(profile!=null){global::Core.currentProfile=profile;manager.updateFilePaths();log?.LogWarning("主机档案未激活，已从档案列表恢复当前档案。");}}
        }
        if(profile==null||!profile.Active)throw new InvalidOperationException("Host has no active save profile.");
        if (manager.dontSave || !WorldFlowCodec.IsChapter(CurrentScene) ||
            (profile.chapter >= 2 ? "chapter2" : "chapter1") != CurrentScene)
            throw new InvalidOperationException("Host chapter/profile not ready to save");
        // 防线②：发送存档前先备份本机玩家原档（联机写档出问题可一键恢复）。
        DarkwoodSaveBackup.BackupActiveProfile(manager.baseSaveDirectory,profile.id,"主机发送存档前");
        // ★存档格式修复（坏档根因）：vanilla 的 SaveManager.Save(bool doJson, …) 第一个参数是 doJson；
        // vanilla 全部保存调用都传 doJson:true（doJson:false 分支写出的是游戏读取器无法解析的旧格式 →
        // 造成 "profs.dat not a valid Base-64 string" 与 "ERROR WHEN LOADING DYNAMIC AND STATIC SAVE!" → 坏档）。
        // A chapter switch requires a fresh static world in addition to the dynamic save.
        manager.Save(true, true, true, forceChapterSave, false, true, false);
        manager.saveProfilesFile();
        log?.LogInfo($"[CHAPTER] saved scene={CurrentScene} static={forceChapterSave} peer={peer}");
        var bundle=DarkwoodSaveBundle.BuildForClient(manager.baseSaveDirectory,profile.id);var id=Guid.NewGuid();SaveState.SetSentSave(peer,id);
        forceChapterSave = false;
        // Saving a newly visited location can reassign save UIDs. Describe exactly
        // this save, retaining network IDs and including late-bound room objects.
        // A concurrent join must not replace the manifest for this peer.
        var bindings = scanner.BuildAuthoritativeDescriptors(replication.EntitySnapshot().Where(x => x.Key.IsPersistent));
        saveWindows[peer] = (new SaveJoinWindow(id, worldEpoch, Time.unscaledTime), bindings);
        CreateFlowTrialDrop();
        var chunks=ChunkTransferAssembler.Split(bundle,128*1024);Queue(peer,ProtocolMessageType.SaveTransferManifest,ReplicationProtocolCodec.Encode(new SaveTransferManifest(id,profile.id,bundle.LongLength,chunks.Length,ChunkTransferAssembler.Hash(bundle),$"Day {profile.day}, chapter {profile.chapter}")));for(var i=0;i<chunks.Length;i++)Queue(peer,ProtocolMessageType.SaveTransferChunk,ReplicationProtocolCodec.Encode(new SaveTransferChunk(id,i,chunks.Length,chunks[i],ChunkTransferAssembler.Hash(chunks[i]))),"存档",i,chunks.Length);log?.LogInfo($"已为玩家 {peer} 准备实时存档：传输 {id}，{bundle.Length} 字节，{chunks.Length} 个数据块。");
    }

    private void ReceiveSaveChunk(SaveTransferChunk chunk)
    {
        if(!SaveState.AcceptSaveChunk(chunk))return;
        var data=SaveState.FinishSaveReceive();
        var manifest=SaveState.PendingSaveManifest;
        InstallDownloadedSave(data,manifest.ProfileId);
        clientSession?.Send(ProtocolMessageType.SaveTransferApplied,ReplicationProtocolCodec.Encode(new SaveTransferApplied(manifest.TransferId,manifest.ProfileId,"isolated-client-save")));
        StartCoroutine(LoadDownloadedSave(manifest.ProfileId));
    }

    private void InstallDownloadedSave(byte[] data,int profile)
    {
        // P0 存档隔离：每次联机使用唯一会话目录（Sessions/<guid>/profile），staging → 校验 → 原子替换，
        // 失败回滚并保留会话目录；绝不写入玩家 prof1–prof5，也不与其它主机/会话共享可写目录。
        var key=HostKey();
        var sessionId=SaveIsolationCoordinator.BeginSession(key);
        var sessionRoot=SaveIsolationCoordinator.CurrentSessionRoot;
        var profileDir=SaveIsolationCoordinator.CurrentProfileDirectory;
        var staging=Path.Combine(sessionRoot,".incoming-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var extracted=DarkwoodSaveBundle.Extract(data,staging);
            if(extracted!=profile)throw new InvalidDataException("下载的存档档案 ID 不一致。");
            // bundle 内路径是 prof<id>/sav.dat（与 vanilla baseSaveDirectory 结构一致），校验必须落在 prof<id> 子目录。
            var extractedProfileDir=Path.Combine(staging,"prof"+profile);
            if(!File.Exists(Path.Combine(extractedProfileDir,"sav.dat"))||!File.Exists(Path.Combine(extractedProfileDir,"savs.dat")))throw new InvalidDataException("下载的存档缺少关键文件（prof"+profile+"/sav.dat|savs.dat）。");
            var previous=Path.Combine(sessionRoot,"previous-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
            var movedOld=false;
            if(Directory.Exists(profileDir)){Directory.Move(profileDir,previous);movedOld=true;}
            try{ Directory.Move(staging,profileDir); }
            catch
            {
                if(movedOld&&Directory.Exists(previous)&&!Directory.Exists(profileDir)){try{Directory.Move(previous,profileDir);}catch(Exception){/*由启动恢复扫描处理*/}}
                throw;
            }
            Directory.CreateDirectory(Path.Combine(sessionRoot,"journal"));
            Directory.CreateDirectory(Path.Combine(sessionRoot,"recovery"));
            SaveIsolationCoordinator.MarkReady("installed");
            ActiveClientSaveDirectory=profileDir;
            SaveHostSnapshot(key,data);
            log?.LogInfo($"下载的存档已安装到独立会话目录：{profileDir}（session={sessionId}）");
        }
        catch
        {
            try{if(Directory.Exists(staging))Directory.Delete(staging,true);}catch(Exception){}
            SaveIsolationCoordinator.EndSession("install-failed");
            throw;
        }
    }

    private static void SaveHostSnapshot(string hostKey,byte[] data)
    {
        try
        {
            var dir=DarkwoodMultiplayerFramework.Core.SaveIsolationPlan.HostSnapshotDirectory(Paths.BepInExRootPath,hostKey);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir,"save.bundle"),data);
        }
        catch(Exception error){DarkwoodAdapterRuntime.LogMessage("[SAVE-ISOLATION] 写主机快照失败（不影响会话）："+error.Message);}
    }

    private IEnumerator LoadDownloadedSave(int profileId)
    {
        yield return null;
        // ── FIX-019 重载编排（可 yield 区域，不放 try：C# 禁止在带 catch 的 try 内 yield）──
        // 绝不在 chapter 场景内重载同名场景（真机 NRE 洪水 + WorldGenerator 起不来）。
        // 需要换世界时走原版 returnToMainMenu 路径：先 LoadScene("Darkwood")（主菜单），等 SaveManager 就绪再进章节。
        if(clientSession==null||!clientSession.HandshakeComplete||clientSession.Session.Lifecycle.State==ConnectionState.Failed){FailClient("CLIENT_DISCONNECTED",new InvalidOperationException("客户端连接已断开，取消存档加载。"));yield break;}
        var activeSceneName0=UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        var inChapterScene=activeSceneName0=="chapter1"||activeSceneName0=="chapter2";
        var worldGen0=Singleton<WorldGenerator>.Instance;
        var loadingNow0=worldGen0!=null&&worldGen0.percentLoaded<90f;
        if(inChapterScene&&worldGen0!=null)
        {
            var currentManager=Singleton<SaveManager>.Instance;
            if(currentManager!=null)AttachLoadFinishedCallback(currentManager);
            if(loadingNow0){SaveState.MarkLoadStarted(Time.unscaledTime);log?.LogInfo($"目标场景已是当前场景且存档恢复进行中（{(int)worldGen0.percentLoaded}%），跳过重复场景加载，等待完成。");yield break;}
            if(clientWorldFreshForSession&&worldGen0.percentLoaded>=90f){log?.LogInfo($"当前场景已完成存档恢复（{(int)worldGen0.percentLoaded}%）且为本会话新鲜世界，直接推进联机流程。");OnDownloadedSaveFinished();yield break;}
            // 章节场景存在但非本会话新鲜（上次失败残留）→ 由下方 FIX-020 判定：DMF 残留→提示重启；单机世界→覆盖。
        }
        if(inChapterScene&&worldGen0!=null&&!loadingNow0&&!clientWorldFreshForSession&&everLoadedDmfWorld)
        {
            // FIX-020：DMF 残留脏世界——本进程内再切场景会破坏 Darkwood 常驻单例
            // （真机 NRE 洪水：Core/Controller/Rain 全崩）。无法安全重载，直接 fast-fail 明示重启。
            FailClient("CLEAN_START_REQUIRED",new InvalidDataException("客户端世界状态异常（上次联机会话失败的残留世界）。请重启游戏后在主菜单重新连接——当前进程内重载会破坏 Darkwood 常驻组件。"));
            yield break;
        }
        // 干净单机世界或主菜单：直接 LoadScene 覆盖/进入（FIX-020：单机世界重载安全，28 号实证）。
        clientWorldFreshForSession=false;
        SaveState.SetProgress("正在加载存档");SaveState.MarkLoadStarted(Time.unscaledTime);
        // ── 数据装载 + 切场景（无 yield，可 safe try/catch）──
        try{
        var manager=Singleton<SaveManager>.Instance;if(manager==null)throw new InvalidOperationException("SaveManager 不可用。");var state=manager.loadGameProfiles();if(state?.profiles==null)throw new InvalidDataException("下载的存档档案信息不可用。");var profile=state.profiles.FirstOrDefault(p=>p!=null&&p.id==profileId&&p.Active);if(profile==null)throw new InvalidDataException("下载的存档档案信息不可用。");if (expectedChapter.Length != 0 && expectedChapter != (profile.chapter >= 2 ? "chapter2" : "chapter1"))
            throw new InvalidDataException("Downloaded save belongs to another chapter");
        global::Core.profiles=state.profiles;global::Core.currentProfile=profile;manager.updateFilePaths();if(clientSession.Session.Lifecycle.State==ConnectionState.SaveTransfer)clientSession.Session.Lifecycle.MoveTo(ConnectionState.LoadingSave);
        // FIX-006：不在此处挂 onFinishedLoading——SaveManager 是场景内单例（非 DontDestroyOnLoad），
        // 此处挂到的是主菜单场景的实例，LoadScene 后随场景销毁；Load() 跑在 chapter1 场景的
        // 新实例上，回调永远不触发（实测：加载卡 92%、timeScale 无人恢复、界面永不隐藏）。
        // 改由 DarkwoodLoadFinishedPatch 在 SaveManager.Load 入口挂到 __instance。
        // FIX-002：initLoadGame() 内部先跑 initNewGame()，会把 Core.loadingGame 重置为 false，
        // WorldGenerator.Start 因此走“生成新世界”分支（教学梦境，约 8 个实体），且
        // SaveManager.onFinishedLoading 不触发（客户端永远卡在加载界面）。
        // 正确路径：保持 loadingGame=true 直接加载章节场景，WorldGenerator.Start
        // 会走 SaveManager.Load() 恢复主机存档世界，完成后回调 onFinishedLoading。
        // ── 远程真机事故修复（LOAD-FIX 二期）：手工 LoadScene 漏掉了 vanilla initNewGame() 的前戏初始化，
        // 导致新场景 Core.init() 不重跑（coreStarted 仍 true）→ 场景对象依赖缺失 → NRE 洪水
        // （LocalizedText/Cursor/Journal/ItemMenu）且 WorldGenerator 被销毁。这里按 vanilla initNewGame
        // 的顺序补齐前戏（coreStarted=false / forbidInputs / buttonsDisabled / unloadTextures / unpause），
        // 同时保留“提前置 loadingGame=true”的时序策略（避免 WorldGenerator.Start 走生成新世界分支）。
        global::Core.coreStarted=false;                          // vanilla initNewGame 94982：让 Core.init() 在新场景重跑
        global::Core.loadingGame=true;global::Core.loadedGame=true;global::Core.forbidInputs=true;
        var controller=Singleton<Controller>.Instance;
        if(controller!=null){controller.buttonsDisabled=true;try{controller.unloadTextures();}catch(Exception){}}
        try{global::Core.unpause();}catch(Exception){}            // vanilla initNewGame 94997：清除暂停/timeScale 冻结
        SaveState.ClientSaveLoadPending=true;DarkwoodLoadFinishedPatch.ResetAttempts();
        LogMessage($"正在切换到章节场景 {(profile.chapter>=2?"chapter2":"chapter1")} 并启动存档恢复（已补齐 vanilla 前戏：coreStarted=false/unpause；WorldGenerator.Start 将调度 SaveManager.Load）。");UnityEngine.SceneManagement.SceneManager.LoadScene(profile.chapter>=2?"chapter2":"chapter1");global::Core.mainMenu=false;
        }catch(Exception error){FailClient("SAVE_LOAD_FAILED",error);}
    }

    private void OnDownloadedSaveFinished()
    {
        SaveState.ClientSaveLoadPending=false;LogMessage($"存档加载完成回调已触发（用时 {(SaveState.LoadStartedAt>0f?Time.unscaledTime-SaveState.LoadStartedAt:0f):F1} 秒）。");
        if(Time.timeScale<=0.01f){Time.timeScale=1f;LogMessage("已强制恢复 timeScale=1（加载期间曾被冻结）。");}
        // FIX-018：LoadDownloadedSave 设置的 forbidInputs/buttonsDisabled 必须在此恢复。
        // 真机：客户端打开共享容器后无法退出（UI 关闭按钮被 buttonsDisabled 禁用 / 输入被 forbidInputs 锁）。
        global::Core.forbidInputs=false;var controller=Singleton<Controller>.Instance;if(controller!=null)controller.buttonsDisabled=false;clientWorldFreshForSession=true;everLoadedDmfWorld=true;
        var manager=Singleton<SaveManager>.Instance;if(manager!=null)manager.onFinishedLoading=(saveDelegate)Delegate.Remove(manager.onFinishedLoading,new saveDelegate(OnDownloadedSaveFinished));if(clientSession==null||!clientSession.HandshakeComplete||clientSession.Session.Lifecycle.State==ConnectionState.Failed){log?.LogWarning("客户端连接已断开，忽略已完成的存档加载回调。");return;}if(clientSession.Session.Lifecycle.State==ConnectionState.LoadingSave)clientSession.Session.Lifecycle.MoveTo(ConnectionState.BuildingRegistry);registryDirty=true;StartCoroutine(WaitForRegistryThenReady());
    }

    /// <summary>FIX-006：把完成回调幂等挂到“真正执行 Load 的 SaveManager 实例”上。
    /// SaveManager 是场景内单例（无 DontDestroyOnLoad），主菜单场景的实例会在
    /// LoadScene 后销毁；只有当前场景实例上挂的回调才会被 Load() 触发。</summary>
    internal static void AttachLoadFinishedCallback(SaveManager manager)
    {
        var runtime = Instance;
        if (runtime == null) return;
        manager.onFinishedLoading = (saveDelegate)Delegate.Remove(manager.onFinishedLoading, new saveDelegate(runtime.OnDownloadedSaveFinished));
        manager.onFinishedLoading = (saveDelegate)Delegate.Combine(manager.onFinishedLoading, new saveDelegate(runtime.OnDownloadedSaveFinished));
    }

    private IEnumerator WaitForRegistryThenReady()
    {
        var deadline=Time.realtimeSinceStartup+90f;
        // 世界在存档加载后仍可能流式生成：等待本地候选集合稳定（连续 3 次一致），
        // 之后收到的 BindingManifest 才有完整的本地对象可绑定。
        var previousFingerprint = string.Empty;
        var stableChecks = 0;
        var candidates = Array.Empty<LocalEntityCandidate>();
        while(Time.realtimeSinceStartup<deadline)
        {
            if(Player.Instance==null){yield return null;continue;}
            candidates=scanner.BuildLocalCandidates(out var comps);
            var fingerprint = ScanFingerprint(comps); // 真实对象集合指纹（type+InstanceID），非 count
            if(fingerprint==previousFingerprint)
            {
                stableChecks++;
                if(stableChecks>=3)break;
            }
            else
            {
                stableChecks=0;
                previousFingerprint=fingerprint;
            }
            yield return new WaitForSecondsRealtime(1f);
        }
        try
        {
            if(Player.Instance==null)throw new InvalidOperationException("本地场景在 90 秒内未就绪。");
            registryDirty=false; // 客户端场景稳定：清 dirty 否则握手永远被拦（客户端不再重建注册表）
            clientCandidatesReady=true;
            clientCandidatesCount=candidates.Length;
            clientCandidateDigest=CandidateDigest(candidates);
            if(stableChecks<3)log?.LogWarning($"本地候选在超时前未能稳定（最后 {candidates.Length} 个），继续尝试就绪。");
            log?.LogInfo($"客户端本地候选已稳定：{candidates.Length} 个实体，摘要 {clientCandidateDigest}。");
            SaveState.MarkRegistryStabilized();
            TrySendClientRegistryReady();
        }
        catch(Exception error){FailClient("REGISTRY_BUILD_FAILED",error);}
    }

    /// <summary>客户端候选摘要（诊断用，不再作为就绪门槛与主机比对）。</summary>
    private static string CandidateDigest(LocalEntityCandidate[] candidates)
    {
        var items=new List<string>(candidates.Length);
        foreach(var c in candidates)items.Add(c.ComponentType+":"+c.SaveableUid);
        items.Sort(StringComparer.Ordinal);
        ulong hash=14695981039346656037UL;
        foreach(var s in items)foreach(var b in System.Text.Encoding.UTF8.GetBytes(s)){hash^=b;hash*=1099511628211UL;}
        return hash.ToString("X16").Substring(0,16);
    }

    private void PrepareSnapshot(int peer,ReadyMessage ready)
    {
        if (joinStates.ContainsKey(peer) || readyPeers.Contains(peer)) return;
        if (!saveWindows.TryGetValue(peer, out var saved)) { AbortJoin(peer, "missing save window"); return; }
        var stableGate = EntityBindingGate.SnapshotReady(hostRegistryStable);
        if (stableGate != null)
        {
            SaveState.SetPendingSnapshotRequest(peer, ready);
            SaveState.SetProgress("正在等待主机世界稳定");
            log?.LogInfo($"Peer {peer} ready 到达但主机注册表未稳定（{stableGate}），快照请求挂起。");
            return;
        }
        if(!string.Equals(ready.Scene,CurrentScene,StringComparison.Ordinal)){Queue(peer,ProtocolMessageType.Error,ReplicationProtocolCodec.Encode(new ProtocolErrorMessage("SCENE_MISMATCH",$"host={CurrentScene};client={ready.Scene}")));return;}
        EnsureHostExistingLootScaled();
        if(!hostLootScaleScanComplete)
        {
            SaveState.SetPendingSnapshotRequest(peer,ready);
            SaveState.SetProgress("正在按联机人数准备共享容器");
            log?.LogInfo($"Peer {peer} handshake is valid; delaying world snapshot until shared-container preparation completes.");
            return;
        }
        if(!string.Equals(ready.RegistryDigest,RegistryDigest,StringComparison.Ordinal))log?.LogWarning($"[SYNC] Peer {peer} local candidate digest differs (host={RegistryDigest}, client={ready.RegistryDigest}); sending authoritative binding manifest + snapshot.");
        if(SaveState.TryGetSentSnapshot(peer,out _))return;
        // 1) Entity Binding Manifest（权威描述符，分块）——客户端必须先完成绑定才能应用快照
        var authoritativeDescriptors = saved.Bindings;
        if (authoritativeDescriptors.Length == 0) { log?.LogError($"无法为玩家 {peer} 发送绑定清单：主机权威描述符为空（注册表未构建）。"); return; }
        var transferId = Guid.NewGuid();
        var bindingManifestBytes = ReplicationProtocolCodec.Encode(authoritativeDescriptors);
        var chunks = ChunkTransferAssembler.Split(bindingManifestBytes, 64 * 1024);
        Queue(peer, ProtocolMessageType.EntityBindingManifest, ReplicationProtocolCodec.Encode(new EntityBindingManifest(transferId, bindingManifestBytes.LongLength, chunks.Length, ChunkTransferAssembler.Hash(bindingManifestBytes), CurrentScene, registryGeneration, authoritativeDescriptors.Length)));
        for (var i = 0; i < chunks.Length; i++) Queue(peer, ProtocolMessageType.EntityBindingChunk, ReplicationProtocolCodec.Encode(new EntityBindingChunk(transferId, i, chunks.Length, chunks[i], ChunkTransferAssembler.Hash(chunks[i]))), "实体绑定清单", i, chunks.Length);
        log?.LogInfo($"已为玩家 {peer} 发送实体绑定清单（第 {registryGeneration} 代）：{authoritativeDescriptors.Length} 个描述符，{bindingManifestBytes.Length} 字节，{chunks.Length} 块。");
        // 2) 世界快照（绑定完成后客户端才会应用）
        var id = Guid.NewGuid();
        // 后加入者的快照不能吃掉尚未向其他玩家广播的 delta。
        var updateBaseline = readyPeers.Count == 0 && !HasCatchingUpPeers;
        JoinBeginSnapshot(peer, id, hostSession!.SessionId, registryGeneration, serverTick);
        try
        {
            var entities = replication.Snapshot(updateBaseline);
            var inventories = replication.CaptureInventorySnapshot(updateBaseline);
            var revision = JoinCommitSnapshot(peer);
            var spawns = RuntimeEntities.CaptureSnapshotSpawns(entities);
            var state = DarkwoodWorldSnapshotCodec.Encode(CurrentScene, RegistryDigest, serverTick, entities, inventories, spawns);
            RuntimeEntities.MarkSnapshotRecipients(peer, spawns);
            log?.LogInfo($"[RUNTIME-BASE] peer={peer} count={spawns.Length}");
            SaveState.SetSentSnapshot(peer, id);
            var snapshotChunks = ChunkTransferAssembler.Split(state, 64 * 1024);
            var manifest = new WorldSnapshotManifest(id, state.LongLength, snapshotChunks.Length, ChunkTransferAssembler.Hash(state),
                CurrentScene, RegistryDigest, serverTick, revision);
            Queue(peer, ProtocolMessageType.WorldSnapshotManifest, ReplicationProtocolCodec.Encode(manifest));
            for (var i = 0; i < snapshotChunks.Length; i++)
                Queue(peer, ProtocolMessageType.WorldSnapshotChunk, ReplicationProtocolCodec.Encode(
                    new WorldSnapshotChunk(id, i, snapshotChunks.Length, snapshotChunks[i], ChunkTransferAssembler.Hash(snapshotChunks[i]))),
                    "世界快照", i, snapshotChunks.Length);
            log?.LogInfo($"已为玩家 {peer} 准备世界快照 {id}：{entities.Length} 个实体，{inventories.Length} 个库存，{state.Length} 字节，注册表 {RegistryDigest}。");
        }
        catch (Exception error) { AbortJoin(peer, error.Message); }
    }

    private void EnsureHostExistingLootScaled()
    {
        if(hostSession==null||hostLootScaleScanStarted||hostLootScaleScanComplete||ConfiguredPlayerCount<=1||registry==null)return;
        hostLootScaleScanStarted=true;
        hostLootScaleCoroutine=StartCoroutine(ScaleExistingLootCoroutine());
    }

    private IEnumerator ScaleExistingLootCoroutine()
    {
        var inventories=new List<Inventory>();
        foreach(var component in scanner.ScanScene())
        {
            if(component is Inventory inventory && (inventory.invType==Inventory.InvType.itemInv||inventory.invType==Inventory.InvType.deathDrop)) inventories.Add(inventory);
            if((inventories.Count%32)==0)yield return null;
        }
        var hostToken=HostSaveToken();var scenePrefix=hostToken+"|"+CurrentScene+"|";var legacyLedger=scaledHostInventoryKeys.Any(value=>value.StartsWith(scenePrefix,StringComparison.Ordinal));var scaled=0;var migrated=0;var processed=0;
        foreach(var inventory in inventories)
        {
            var id=scanner.ToPersistentId(inventory);var key=hostToken+"|"+CurrentScene+"|"+id.Value.ToString("X16");
            if(scaledHostInventoryKeys.Add(key))
            {
                // alpha.8 used the pre-indexed EntityId. If its ledger already
                // contains this save/scene, keep the existing scaled quantities
                // and migrate the entries instead of multiplying them again.
                if(legacyLedger){migrated++;}
                else{DarkwoodLootScalingPatch.ScaleExistingInventory(inventory,ConfiguredPlayerCount);scaled++;}
            }
            processed++;
            if((processed%8)==0){SaveState.SetProgress($"正在准备共享容器：{processed}/{inventories.Count}");yield return null;}
        }
        hostLootScaleScanComplete=true;hostLootScaleScanStarted=false;hostLootScaleCoroutine=null;
        if(scaled>0)SaveLootScaleLedger();
        SaveState.SetProgress(string.Empty);
        log?.LogInfo($"已按 {ConfiguredPlayerCount} 人完成共享柜子准备：扫描 {inventories.Count} 个，扩容 {scaled} 个，迁移旧账本 {migrated} 个。");
        foreach(var request in SaveState.DrainPendingSnapshotRequests())
        {
            if(hostSession!=null)PrepareSnapshot(request.Key,request.Value);
        }
    }

    internal string HostSaveToken()
    {
        // FIX-008：不再用 savs.dat 的文件创建时间——游戏保存会重写该文件，创建时间随之变化，
        // 扩容账本因此全部失效，导致每次开服对共享柜子重复翻倍物品，最终溢出损坏主机存档。
        // 改用稳定身份：存档目录名 + profile id。新档的 uniqueId 会全新分配，账本不会误命中。
        try
        {
            var manager=Singleton<SaveManager>.Instance;
            var dir=manager!=null&&!string.IsNullOrEmpty(manager.staticFile)?Path.GetDirectoryName(manager.staticFile):string.Empty;
            if(!string.IsNullOrEmpty(dir))return Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar))+"|"+(global::Core.currentProfile?.id??-1);
        }
        catch{}
        return "profile:"+(global::Core.currentProfile?.id??-1);
    }

    private void LoadLootScaleLedger()
    {
        scaledHostInventoryKeys.Clear();
        try{if(File.Exists(lootScaleLedgerPath))foreach(var line in File.ReadAllLines(lootScaleLedgerPath))if(!string.IsNullOrWhiteSpace(line))scaledHostInventoryKeys.Add(line.Trim());}
        catch(Exception error){log?.LogWarning("读取柜子扩容账本失败："+error.Message);}
    }

    private void SaveLootScaleLedger()
    {
        try{Directory.CreateDirectory(Path.GetDirectoryName(lootScaleLedgerPath));File.WriteAllLines(lootScaleLedgerPath,scaledHostInventoryKeys.OrderBy(value=>value).ToArray());}
        catch(Exception error){log?.LogWarning("保存柜子扩容账本失败："+error.Message);}
    }

    private void ReceiveSnapshotChunk(WorldSnapshotChunk chunk)
    {
        if(!SaveState.AcceptSnapshotChunk(chunk))return;
        var bytes=SaveState.FinishSnapshotReceive();
        var manifest=SaveState.PendingSnapshotManifest;
        var snapshot=DarkwoodWorldSnapshotCodec.Decode(bytes);if(snapshot.Scene!=CurrentScene||snapshot.Scene!=manifest.Scene)throw new InvalidDataException("世界快照场景不一致。");if(snapshot.RegistryDigest!=manifest.RegistryDigest)throw new InvalidDataException($"快照摘要不一致：payload={snapshot.RegistryDigest}，manifest={manifest.RegistryDigest}。");if(snapshot.ServerTick!=manifest.ServerTick)throw new InvalidDataException("世界快照 tick 不一致。");
        foreach (var spawn in snapshot.RuntimeSpawns)
            if (!RuntimeEntities.TryApplySnapshotSpawn(spawn))
                throw new InvalidDataException($"Failed to bind runtime baseline {spawn.RuntimeEntityId}");
        log?.LogInfo($"[RUNTIME-BASE] applied={snapshot.RuntimeSpawns.Length}");
        var stats = replication.ApplySnapshot(snapshot.Entities);
        // Ready gate 1/2：硬 critical（Character）unmatched 一律禁止 Ready
        var gate = EntityBindingGate.Evaluate(stats, EntityKindWire.Character);
        if (gate != null)
        {
            var details = string.Join(" | ", stats.MissingDetails.ToArray());
            FailClient("ENTITY_BINDING_INCOMPLETE", new InvalidDataException($"{gate} missing 前 20：{details}"));
            return;
        }
        // Ready gate 2/2：非 Character 关键类别（Door/Window/Item/Shared Inventory）missing 超容差 → 禁止 Ready
        var criticalMissing = EntityBindingGate.CountMissing(stats, EntityKindWire.Door, EntityKindWire.Window, EntityKindWire.Item, EntityKindWire.Inventory);
        if (criticalMissing > 0 && !SnapshotTolerance.Tolerate(criticalMissing, stats.Received))
        {
            var details2 = string.Join(" | ", stats.MissingDetails.ToArray());
            FailClient("ENTITY_BINDING_INCOMPLETE", new InvalidDataException($"关键实体类别（Door/Window/Item/Inventory）绑定缺失 {criticalMissing}/{stats.Received} 个，超过容差，禁止进入就绪。missing 前 20：{details2}"));
            return;
        }
var appliedInventories=0;var failedInventories=0;var loggedFailures=0;var skippedDeathDrop=0;foreach(var inventory in snapshot.Inventories){if(replication.Apply(inventory)){appliedInventories++; SeedClientContainerRevision(new EntityId(inventory.Value, inventory.Persistent),checked((uint)inventory.Revision));}else if(inventory.InventoryType==(int)Inventory.InvType.deathDrop){skippedDeathDrop++;}else{failedInventories++;missingEntities.Add(new EntityId(inventory.Value,inventory.Persistent));if(loggedFailures<8){loggedFailures++;log?.LogError($"共享容器快照无法绑定：ID={inventory.Value:X16}，名称={inventory.Name}，位置=({inventory.X:F1},{inventory.Y:F1},{inventory.Z:F1})，类型={inventory.InventoryType}。客户端候选：{replication.DescribeNearestInventory(inventory)}");}}}if(failedInventories>0){if(!DarkwoodMultiplayerFramework.Core.SnapshotTolerance.Tolerate(failedInventories,snapshot.Inventories.Length))throw new InvalidDataException($"有 {failedInventories} 个共享容器无法应用主机权威快照（客户端共享容器 {replication.SharedInventoryCount} 个），已阻止客户端误进入就绪状态。");log?.LogWarning($"FIX-007：{failedInventories}/{snapshot.Inventories.Length} 个共享容器在客户端世界中缺失（主机运行时生成物，如乌鸦/动物尸体），已跳过并继续就绪；等待 0.8.8 Spawn 生命周期补发。");}if(skippedDeathDrop>0)log?.LogWarning($"已跳过 {skippedDeathDrop} 个死亡掉落容器（跨端独立生成，ID 不一致属常态，不阻断就绪）。");if (stats.Missing > 0) log?.LogWarning($"[SYNC] 快照 missing 前 20：{string.Join(" | ", stats.MissingDetails.ToArray())}");
        clientCatchUp = new ClientJoinCatchUp(manifest.SnapshotId, lastBindingGeneration, manifest.WorldRevision);
        log?.LogInfo($"[JOIN] client snapshot={manifest.SnapshotId} epoch={lastBindingGeneration} baseRev={manifest.WorldRevision}");
        SaveState.RecordSnapshotApplied(new WorldSnapshotApplied(manifest.SnapshotId,snapshot.Scene,snapshot.RegistryDigest,snapshot.ServerTick,stats.Applied));
        SendSnapshotAcknowledgement();
        log?.LogInfo($"世界快照应用完成：received={stats.Received} applied={stats.Applied} missing={stats.Missing} stale={stats.Stale}，共享容器 {appliedInventories}/{snapshot.Inventories.Length}，tick {snapshot.ServerTick}；等待主机确认。");
    }

    private ChunkTransferAssembler? bindingAssembler;
    private EntityBindingManifest pendingBindingManifest;

    internal void BeginBindingReceive(EntityBindingManifest manifest)
    {
        bindingAssembler = new ChunkTransferAssembler(manifest.TransferId, manifest.TotalBytes, manifest.ChunkCount, manifest.Sha256);
        pendingBindingManifest = manifest;
        log?.LogInfo($"开始接收实体绑定清单（第 {manifest.Generation} 代）：{manifest.EntityCount} 个描述符，{manifest.TotalBytes} 字节，{manifest.ChunkCount} 块。");
    }

    internal void ReceiveBindingChunk(EntityBindingChunk chunk)
    {
        if (bindingAssembler == null) return;
        bindingAssembler.Add(chunk.TransferId, chunk.Index, chunk.Total, chunk.Data, chunk.Hash);
        if (!bindingAssembler.IsComplete) return;
        var bytes = bindingAssembler.Build(); // SHA-256 全量校验
        bindingAssembler = null;
        var entries = ReplicationProtocolCodec.DecodeEntityBindingEntries(bytes);
        if (entries.Length != pendingBindingManifest.EntityCount)
        {
            FailClient("BINDING_COUNT_MISMATCH", new InvalidDataException($"绑定清单实体数不一致：manifest={pendingBindingManifest.EntityCount}，实际={entries.Length}。"));
            return;
        }
        CompleteEntityBinding(entries, pendingBindingManifest.Generation);
    }

    private void CompleteEntityBinding(EntityBindingEntryWire[] entries, int generation)
    {
        var candidates = scanner.BuildLocalCandidates(out var localComponents);
        var outcome = new EntityBindingMatcher().Match(entries, candidates);
        if (generation != replication.RegistryGeneration) replication.BeginNewGeneration(generation); // 代际换代：旧映射失效
        replication.BindFromManifest(entries, outcome, localComponents);
        replication.FreezeUnboundCharacters(localComponents); // 未绑定 Character 禁止静默本地模拟
        // P0（World State Adapter）：绑定非玩家 Character 进入纯视觉代理——关闭 simulation owner 组件 + Rigidbody kinematic，
        // 防止客户端本地组件把位置/状态改写回「各玩各的」。Host 仍是唯一 AI authority。
        foreach (var pair in replication.EntitySnapshot())
        {
            try
            {
                var adapter = replication.Adapters.Resolve(pair.Value);
                if (adapter is DarkwoodMultiplayerFramework.DarkwoodAdapter.World.CharacterStateAdapter && pair.Value is Character) adapter.EnterClientProxyMode(pair.Value);
            }
            catch (Exception) { }
        }
        lastBindingGeneration = generation;
        log?.LogInfo($"[SYNC] binding host={entries.Length} bound={outcome.Bound} missing={outcome.Missing.Count} ambiguous={outcome.Ambiguous.Count} generation={generation}");
        log?.LogInfo($"[BINDDIAG] {outcome.Diagnostics.Summary()}");
        if (outcome.Missing.Count > 0) log?.LogWarning($"[SYNC] 绑定 missing 前 20：{string.Join(" | ", outcome.MissingDetails.ToArray())}");
        if (outcome.Ambiguous.Count > 0) log?.LogWarning($"[SYNC] 绑定 ambiguous 前 20：{string.Join(" | ", outcome.AmbiguousDetails.ToArray())}");
    }

    private void RetrySnapshotAcknowledgement()
    {
        if(!SaveState.ShouldRetrySnapshotAck(Time.realtimeSinceStartup))return;
        SendSnapshotAcknowledgement();
    }

    private void SendSnapshotAcknowledgement()
    {
        if(SaveState.LastSnapshotApplied==null||clientSession==null)return;
        SaveState.RecordSnapshotAckSent(Time.realtimeSinceStartup);
        clientSession.Send(ProtocolMessageType.WorldSnapshotApplied,ReplicationProtocolCodec.Encode(SaveState.LastSnapshotApplied.Value));
        SaveState.SetProgress($"快照已应用，等待主机确认（第 {SaveState.SnapshotAckRetryCount} 次）");
        if(SaveState.SnapshotAckRetryCount>1)log?.LogWarning($"主机 Ready 确认尚未到达，正在重发快照应用确认：第 {SaveState.SnapshotAckRetryCount} 次。");
    }

    public bool TryRequestPickup(Item item)
    {
        if(clientSession?.Session.Lifecycle.State!=ConnectionState.Ready||item==null)return false;
        if(!replication.TryGetId(item,out var id)||!replication.TryGetState(id,out var state)){log?.LogWarning("Pickup was not sent because the target has no registered EntityId.");return true;}
        // 阶段三：payload 携带真实物品类型/数量（供 Host 校验）——从 dropped Inventory 槽读取（Item 组件本身无 type/amount）。
        string pickupType=string.Empty; int pickupAmount=1;
        try { var inv=DarkwoodDroppedItemAccessor.GetInventory(item); if(inv!=null&&inv.slots!=null&&inv.slots.Count>0&&!InvItemClass.isNull(inv.slots[0].invItem)){pickupType=inv.slots[0].invItem.type??string.Empty;pickupAmount=Math.Max(1,inv.slots[0].invItem.amount);} } catch (Exception) { }
        var request=new ActionRequestMessage(Guid.NewGuid(),clientSession.PeerId,ActionKindWire.Pickup,id.Value,id.IsPersistent,state.Revision,ReplicationProtocolCodec.Encode(new PickupPayload(pickupType,pickupAmount)));
        pendingActions[request.RequestId]=request;
        clientSession.Send(ProtocolMessageType.ActionRequest,ReplicationProtocolCodec.Encode(request));
        log?.LogInfo($"Pickup request {request.RequestId} sent for {id} revision {state.Revision}.");
        return true;
    }

    public bool TryRequestMeleeAttack(Player player,bool special)
    {
        if(clientSession?.Session.Lifecycle.State!=ConnectionState.Ready||player==null)return false;
        if(InvItemClass.isNull(player.currentItem))return false;
        var item=player.currentItem;
        var hotbar=TryFindItemSlot(player.Hotbar,item,out var slotIndex);
        if(!hotbar&&!TryFindItemSlot(player.Inventory,item,out slotIndex)){log?.LogWarning("Melee attack was not sent because the active item has no inventory slot.");return false;}
        // Darkwood fires melee hits along transform.up; send the horizontal aim direction.
        var aim=player.transform.up;var pos=player.transform.position;
        var payload=ReplicationProtocolCodec.Encode(new AttackPayload(special?(byte)2:(byte)1,hotbar,slotIndex,aim.x,aim.z,pos.x,pos.z));
        // Equipment can be crafted or moved locally since the last transaction.
        MarkContainerOrInventoryChangedEx(player.Hotbar);
        nextDirtyReportAt = 0f;
        TickDirtyReport();
        var request=new ActionRequestMessage(Guid.NewGuid(),clientSession.PeerId,ActionKindWire.Attack,0,false,0,payload);
        pendingActions[request.RequestId]=request;
        pendingWeapons[request.RequestId] = item;
        clientSession.Send(ProtocolMessageType.ActionRequest,ReplicationProtocolCodec.Encode(request));
        log?.LogInfo($"Melee attack request {request.RequestId} sent: {(special?"special":"normal")}, {(hotbar?"hotbar":"backpack")} slot {slotIndex}.");
        return true;
    }

    private static bool TryFindItemSlot(Inventory inventory,InvItemClass item,out int slotIndex)
    {
        slotIndex=-1;
        if(inventory?.slots==null||InvItemClass.isNull(item))return false;
        for(var i=0;i<inventory.slots.Count;i++)
        {
            var slot=inventory.slots[i];
            if(slot!=null&&!InvItemClass.isNull(slot.invItem)&&ReferenceEquals(slot.invItem,item)){slotIndex=i;return true;}
        }
        return false;
    }

    public bool TryRequestDoorToggle(Door door)
    {
        if(clientSession?.Session.Lifecycle.State!=ConnectionState.Ready||door==null)return false;
        if(!replication.TryGetId(door,out var id)){log?.LogWarning("Door toggle was not sent because the door has no registered EntityId.");return false;}
        ulong expectedRevision=0;
        if(replication.TryGetState(id,out var state))expectedRevision=state.Revision;
        var request=new ActionRequestMessage(Guid.NewGuid(),clientSession.PeerId,ActionKindWire.DoorInteract,id.Value,id.IsPersistent,expectedRevision,ReplicationProtocolCodec.Encode(new InteractPayload(0)));
        pendingActions[request.RequestId]=request;
        clientSession.Send(ProtocolMessageType.ActionRequest,ReplicationProtocolCodec.Encode(request));
        log?.LogInfo($"Door interact request {request.RequestId} sent for {id}, revision {expectedRevision}.");
        return true;
    }

    public bool TryRequestWindowBarricade(Window window,int destHealth)
    {
        if(clientSession?.Session.Lifecycle.State!=ConnectionState.Ready||window==null)return false;
        if(!replication.TryGetId(window,out var id)){log?.LogWarning("Window barricade was not sent because the window has no registered EntityId.");return false;}
        ulong expectedRevision=0;
        if(replication.TryGetState(id,out var state))expectedRevision=state.Revision;
        var request=new ActionRequestMessage(Guid.NewGuid(),clientSession.PeerId,ActionKindWire.WindowInteract,id.Value,id.IsPersistent,expectedRevision,ReplicationProtocolCodec.Encode(new InteractPayload(destHealth)));
        pendingActions[request.RequestId]=request;
        clientSession.Send(ProtocolMessageType.ActionRequest,ReplicationProtocolCodec.Encode(request));
        log?.LogInfo($"Window barricade request {request.RequestId} sent for {id}, destHealth {destHealth}, revision {expectedRevision}.");
        return true;
    }
}

