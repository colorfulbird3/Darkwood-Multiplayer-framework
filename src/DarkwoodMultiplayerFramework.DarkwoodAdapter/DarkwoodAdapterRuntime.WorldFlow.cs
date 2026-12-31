using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private readonly WorldFlowQueue flow = new();
    private readonly Dictionary<int,long> flowSequence = new();
    private readonly HashSet<int> chapterPeers = new();
    private bool hostPause, ownsPause, applyingDreamExit;
    private long startedDreamCommand;
    private float dreamElapsed;
    private string endingPreset = string.Empty;
    private string returnChapter = string.Empty, waitingChapter = string.Empty, expectedChapter = string.Empty;
    private float menuDeadline, menuReadySince;
    private bool forceChapterSave;
    private bool IsLiveClient => IsClient && clientSession?.Session.Lifecycle.State == ConnectionState.Ready;
    internal bool AllowDreamExit => !IsLiveClient || applyingDreamExit;

    // Double opt-in for the local two-instance harness. Re-exercise the production
    // chapter barrier on the same loaded scene without modifying story progression.
    private bool? testFlow;
    private int testStep;
    private float testAt;
    private ulong trialDrop;
    private void CreateFlowTrialDrop()
    {
        // Insert only after serialization so this is a real late-join spawn, never a save record.
        if (testFlow != true || testStep != 0 || trialDrop != 0 ||
            Environment.GetEnvironmentVariable("DMF_AUTOTEST_RUNTIME") != "drop") return;
        var drop = World.CreateDroppedItemFromState("wood", 1, 1f, 0, false,
            Player.Instance.transform.position + Vector3.right * 3, Quaternion.identity);
        if (drop == null) throw new InvalidOperationException("AUTOTEST drop creation failed");
        var data = ReplicationProtocolCodec.Encode(replication.CaptureInventoryState(drop, 0));
        trialDrop = RuntimeEntities.RegisterAndBroadcastDroppedItem(drop, drop.transform.position, drop.transform.rotation, data);
        log?.LogInfo($"[AUTOTEST-RUNTIME] origin id={trialDrop}");
    }

    private void RemoveFlowTrialDrop()
    {
        if (trialDrop == 0) return;
        var id = new EntityId(trialDrop, false);
        if (replication.TryGetComponent(id, out var drop) && drop != null)
        {
            RuntimeEntities.BroadcastDespawn(trialDrop, RuntimeEntityDespawnReason.Collected);
            replication.UnregisterRuntimeEntity(id);
            UnityEngine.Object.Destroy(drop.gameObject);
            log?.LogInfo($"[AUTOTEST-RUNTIME] removed id={trialDrop}");
        }
        trialDrop = 0;
    }

    private void TickFlowTrial()
    {
        testFlow ??= Environment.GetEnvironmentVariable("DMF_AUTOTEST") == "host" &&
            Environment.GetEnvironmentVariable("DMF_AUTOTEST_FLOW") == "same-chapter";
        if (testFlow != true || testStep >= 4) return;
        if (testStep == 0 && readyPeers.Count == 1 && HostWorldLoaded)
        {
            testStep = 1;
            testAt = Time.unscaledTime + 8;
        }
        if (Time.unscaledTime < testAt) return;
        if (testStep == 1 && readyPeers.Count == 1 && !global::Core.Paused)
        {
            RemoveFlowTrialDrop();
            global::Core.pause();
            testStep = 2;
            testAt = Time.unscaledTime + 4;
            log?.LogInfo("[AUTOTEST-FLOW] pause");
        }
        else if (testStep == 2)
        {
            global::Core.unpause();
            testStep = 3;
            testAt = Time.unscaledTime + 14;
            log?.LogInfo("[AUTOTEST-FLOW] resume");
        }
        else if (testStep == 3 && readyPeers.Count == 1 && !global::Core.Paused && HostWorldLoaded)
        {
            testStep = 4;
            log?.LogInfo("[AUTOTEST-FLOW] same chapter full reload");
            MarkSceneChanged(CurrentScene);
        }
    }

    private void SendFlow(int peer, DreamCommand command = DreamCommand.None, string preset = "", string outcome = "")
    {
        if (!readyPeers.Contains(peer) || !WorldFlowCodec.IsChapter(CurrentScene)) return;
        flowSequence.TryGetValue(peer, out var seq);
        var message = new WorldFlow(worldEpoch, seq + 1, CurrentScene, global::Core.Paused, command, preset, outcome);
        Queue(peer, ProtocolMessageType.WorldFlow, WorldFlowCodec.Encode(message));
        flowSequence[peer] = message.Sequence;
        log?.LogInfo($"[FLOW] peer={peer} epoch={worldEpoch} seq={message.Sequence} paused={message.Paused} dream={command}");
    }

    private void SendInitialFlow(int peer)
    {
        PublishEntry();
        var dreams = Singleton<Dreams>.Instance;
        if (dreams != null && dreams.dreaming && dreams.preset != null)
        {
            Players.BeginDream(peer);
            SendFlow(peer, DreamCommand.Enter, dreams.preset.name);
        }
        else SendFlow(peer);
    }

    internal void SendDream(Dreams dreams, DreamCommand command)
    {
        if (!IsHost || registryDirty || !hostRegistryStable || dreams == null || dreams.preset == null) return;
        var name = dreams.preset.name;
        if (command == DreamCommand.Enter)
        {
            endingPreset = string.Empty;
            if (name == startingDream) return; // already started together by InstanceState
        }
        if (command == DreamCommand.Exit)
        {
            if (!dreams.dreaming || endingPreset == name) return;
            endingPreset = name;
        }
        foreach (var peer in readyPeers.ToArray())
            SendFlow(peer, command, name, command == DreamCommand.Exit ? dreams.outcome : "");
    }

    private void AcceptFlow(WorldFlow message)
    {
        if (!IsLiveClient || returnChapter.Length != 0) throw new InvalidDataException("World flow outside live session");
        if (!flow.Accept(message, lastBindingGeneration, CurrentScene)) return;
        log?.LogInfo($"[FLOW] received epoch={message.Epoch} seq={message.Sequence} paused={message.Paused} dream={message.Command}");
    }

    private void TickWorldFlow()
    {
        TickEntry();
        if (IsHost)
        {
            TickFlowTrial();
            if (global::Core.Paused == hostPause) return;
            hostPause = global::Core.Paused;
            foreach (var peer in readyPeers.ToArray()) SendFlow(peer);
            return;
        }
        if (!IsLiveClient || returnChapter.Length != 0)
        {
            ReleaseFlowPause();
            return;
        }
        // A local dream cinematic can own the pause. Its exit must still run,
        // otherwise both the cinematic and its unpause wait on each other.
        bool leavingDream = flow.Count > 0 && flow.Peek().Command == DreamCommand.Exit;
        if (flow.Paused && !leavingDream)
        {
            if (!global::Core.Paused) { global::Core.pause(); ownsPause = true; log?.LogInfo("[FLOW] applied pause"); }
            return;
        }
        ReleaseFlowPause();
        if (flow.Count == 0 || (global::Core.Paused && !leavingDream) || !HostWorldLoaded) return;
        var m = flow.Peek();
        dreamElapsed += Time.unscaledDeltaTime;
        if (dreamElapsed > 120f) throw new TimeoutException("Dream transition exceeded 120 seconds");
        var dreams = Singleton<Dreams>.Instance;
        if (dreams == null) return;
        var matching = dreams.preset != null && dreams.preset.name == m.Preset;
        if (m.Command == DreamCommand.Enter)
        {
            if (dreams.dreaming && !matching) throw new InvalidDataException("Dream preset mismatch");
            if (!dreams.dreaming)
            {
                if (startedDreamCommand == m.Sequence || dreams.dreamPrepared || dreams.switchingDream) return;
                if (dreams.getPreset(m.Preset) == null) throw new InvalidDataException("Missing dream preset");
                startedDreamCommand = m.Sequence;
                replayEntry = true;
                try { dreams.StartCoroutine(dreams.prepareDream(m.Preset, 0)); }
                finally { replayEntry = false; }
                return;
            }
        }
        else if (dreams.dreaming && matching)
        {
            if (startedDreamCommand == m.Sequence) return;
            if (dreams.preset == null || !dreams.preset.outcomes.Any(o => o != null && (o.name == m.Outcome || o.name == "default") && o.transition != null))
                throw new InvalidDataException("No matching dream outcome");
            startedDreamCommand = m.Sequence;
            dreams.outcome = m.Outcome;
            applyingDreamExit = true;
            try { dreams.initiateEndDreaming(); }
            finally { applyingDreamExit = false; }
            // A retry transfers directly into the same preset, without a non-dream frame.
            if (!storyRetry) return;
        }
        else if (startedDreamCommand != m.Sequence)
            throw new InvalidDataException("Unexpected dream exit");
        flow.Complete(m.Sequence);
        dreamElapsed = 0;
        startedDreamCommand = 0;
        log?.LogInfo($"[DREAM] completed seq={m.Sequence} command={m.Command}");
    }

    private void ReleaseFlowPause()
    {
        if (!ownsPause) return;
        // A local-only screen won't resume a network pause when it closes.
        // Keep ownership until vanilla accepts the resume outside the menu.
        if (global::Core.Paused && IsLiveClient && (DarkwoodMapPatch.LocalMapOpen ||
            (DarkwoodLocalMenuPatch.LocalMenuOpen && Player.Instance.inMenu()))) return;
        if (global::Core.Paused && (Player.Instance == null || !Player.Instance.inMenu())) global::Core.unpause();
        // A local menu owns its own resume. Never close it or force timeScale.
        ownsPause = false;
        log?.LogInfo($"[FLOW] released pause localPaused={(global::Core.Paused)}");
    }

    private void ResetWorldFlow()
    {
        if (trialDrop != 0 && hostSession != null) RemoveFlowTrialDrop();
        trialDrop = 0;
        if (testStep == 2) { global::Core.unpause(); testStep = 4; }
        ReleaseFlowPause();
        ResetEntry(true);
        flow.Reset(); flowSequence.Clear(); chapterPeers.Clear();
        guestDrags.Clear(); localDrag = null;
        pendingWeapons.Clear();
        hostPause = applyingDreamExit = forceChapterSave = false;
        dreamElapsed = menuReadySince = 0;
        startedDreamCommand = 0;
        endingPreset = returnChapter = waitingChapter = expectedChapter = string.Empty;
    }

    private void BeginChapterChange(string scene)
    {
        ResetEntry(true);
        foreach (var peer in readyPeers.ToArray())
        {
            Players.PersistGuestProfile(peer);
            outgoing.Remove(peer);
            chapterPeers.Add(peer);
            guestDrags.Remove(peer);
            readyPeers.Remove(peer);
            flowSequence.Remove(peer);
            Combat.OnPeerDisconnected(peer);
            Players.OnPeerDisconnected(peer);
            commitHandlers?.ReleasePeer(peer);
            SaveState.OnPeerDisconnected(peer);
        }
        RuntimeEntities.OnSceneChanged();
        endingPreset = string.Empty;
        if (!WorldFlowCodec.IsChapter(scene)) return;
        forceChapterSave = true;
        var payload = ReplicationProtocolCodec.Encode(new SceneChangeMessage(scene));
        foreach (var peer in chapterPeers) Queue(peer, ProtocolMessageType.SceneChange, payload);
        log?.LogInfo($"[CHAPTER] target={scene} peers={chapterPeers.Count} waiting for stable world");
        chapterPeers.Clear();
    }

    private void RequestChapter(string target)
    {
        if (!IsLiveClient || !WorldFlowCodec.IsChapter(target)) throw new InvalidDataException("Invalid chapter transition");
        returnChapter = target;
        SaveState.SetProgress("正在切换章节");
    }

    // Run outside transport dispatch. StopNetwork also cancels a user-interrupted transition.
    private bool TickChapterChange()
    {
        if (returnChapter.Length != 0)
        {
            var target = returnChapter;
            var previousHost = steamHost;
            StopNetwork();
            chapterSteamHost = previousHost;
            global::Core.returnToMainMenu();
            waitingChapter = target;
            menuDeadline = Time.unscaledTime + 60f;
            log?.LogInfo($"[CHAPTER] menu barrier target={target}");
            return true;
        }
        if (waitingChapter.Length == 0) return false;
        if (Time.unscaledTime >= menuDeadline)
        {
            waitingChapter = string.Empty;
            FailClient("CLEAN_START_REQUIRED", new TimeoutException("返回主菜单超时，已阻止在旧章节内加载新存档。"));
            return true;
        }
        if (CurrentScene != "Darkwood" || Player.Instance != null || Singleton<SaveManager>.Instance == null)
        {
            menuReadySince = 0;
            return true;
        }
        if (menuReadySince == 0) menuReadySince = Time.unscaledTime;
        if (Time.unscaledTime - menuReadySince < 3f) return true;
        var next = waitingChapter;
        ConnectClientVia(chapterSteamHost);
        expectedChapter = next;
        log?.LogInfo($"[CHAPTER] clean menu, requesting full save target={next}");
        return true;
    }
}

[HarmonyPatch(typeof(Dreams), nameof(Dreams.startDreaming))]
internal static class HostDreamStartPatch
{
    private static void Postfix(Dreams __instance)
    {
        DarkwoodAdapterRuntime.Instance?.ResetStory();
        DarkwoodAdapterRuntime.Instance?.SendDream(__instance, DreamCommand.Enter);
    }
}

[HarmonyPatch(typeof(Dreams), nameof(Dreams.initiateEndDreaming))]
internal static class HostDreamOutcomePatch
{
    private static bool Prefix(Dreams __instance)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null) return true;
        if (runtime.InterceptStory(__instance)) return false;
        if (!runtime.AllowDreamExit) return false;
        runtime.SendDream(__instance, DreamCommand.Exit);
        return true;
    }
}

[HarmonyPatch(typeof(Dreams), nameof(Dreams.endDreaming))]
internal static class HostDreamExitPatch
{
    private static void Prefix(Dreams __instance) => DarkwoodAdapterRuntime.Instance?.SendDream(__instance, DreamCommand.Exit);
    private static void Postfix(Dreams __instance) => DarkwoodAdapterRuntime.Instance?.FinishLocalDream(__instance);
}
