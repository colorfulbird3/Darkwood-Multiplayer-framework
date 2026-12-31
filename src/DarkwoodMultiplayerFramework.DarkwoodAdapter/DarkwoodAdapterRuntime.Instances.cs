using System;
using System.Collections;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private readonly InstanceEntry entry = new();
    private readonly PendingStoveDream earnedDream = new();
    private InstanceMessage entryStatus;
    private int clientRound = 1;
    private float entryDeadline, startAfter;
    private bool replayEntry;
    private string startingDream = "", startingOutside = "";
    private Transform? entrySource;
    private GUIStyle? countStyle;

    private int ConnectedGuests => hostSession?.ReadyPeerCount ?? 0;
    private bool PartyActive => IsMultiplayerActive && State == ConnectionState.Ready && HostWorldLoaded &&
        (IsLiveClient || (IsHost && ConnectedGuests > 0)) && !quitting && !DarkwoodDownedPatch.AllDowned;

    internal bool IsPartyLocation => PartyActive;
    private static string StoveKey()
    {
        var oven = Player.Instance.experienceMachine;
        if (oven == null) return "";
        var p = oven.transform.position;
        return $"stove:{Mathf.RoundToInt(p.x)}:{Mathf.RoundToInt(p.z)}";
    }

    internal bool VisitStove()
    {
        if (!PartyActive || replayEntry) return true;
        var key = StoveKey();
        if (key.Length == 0) return true;
        var joiningDream = entryStatus.Entrance == key && entryStatus.Destination.Length != 0;
        var retry = earnedDream.Retry(key);
        VoteEntry(key, joiningDream ? "" : retry);
        // The first cook must still earn the level. After a dream is earned the
        // same oven becomes the confirmation point, without charging other players.
        return !joiningDream && retry.Length == 0;
    }

    internal bool VisitTransition(DreamTransition transition)
    {
        if (!PartyActive || replayEntry) return true;
        var d = Singleton<Dreams>.Instance;
        if (d == null || d.startTransition != transition || d.dreaming || d.switchingDream || transition.isCutsceneTransition) return true;
        var name = transition.dreamToTransitionTo;
        var stove = Singleton<SkillsMenu>.Instance?.opened == true ? StoveKey() : "";
        var target = string.IsNullOrEmpty(name) ? "random" : name;
        if (stove.Length > 0) earnedDream.Remember(stove, target);
        VoteEntry(stove.Length > 0 ? stove : "movie:" + target, target);
        transition.dreamToTransitionTo = "";
        d.wantToDream = false;
        global::Core.forbidInputs = false;
        return false;
    }

    internal bool VisitDream(Dreams d, string name, int dreamId)
    {
        if (!PartyActive || replayEntry || d.loadingSaveGameInDream || d.switchingDream || dreamId != 0) return true;
        if (d.dreaming || d.dreamPrepared) return false;
        var target = string.IsNullOrEmpty(name) ? "random" : name;
        if (startingDream == target) return true;
        VoteEntry("dream:" + target, target);
        d.wantToDream = false;
        global::Core.forbidInputs = false;
        return false;
    }

    internal bool VisitOutside(string location, Transform? source)
    {
        if (!PartyActive || replayEntry || replication.ApplyingRemote || Singleton<Dreams>.Instance?.dreamPrepared == true)
            return true;
        if (string.IsNullOrEmpty(location) || startingOutside.Length != 0) return false;
        entrySource = source;
        VoteEntry("outside:" + location, location);
        return false;
    }

    internal bool ReplayingEntry => replayEntry;
    private void VoteEntry(string entrance, string destination)
    {
        if (DarkwoodDownedPatch.LocalDowned || startingDream.Length != 0 || startingOutside.Length != 0) return;
        var m = new InstanceMessage(InstanceOp.Vote, IsHost ? worldEpoch : lastBindingGeneration,
            IsHost ? entry.Round : clientRound, entrance, destination);
        if (IsHost) AcceptEntryVote(0, m);
        else clientSession?.Send(ProtocolMessageType.InstanceVote, m.Encode());
    }

    private void AcceptEntryVote(int peer, InstanceMessage m)
    {
        if (m.Op == InstanceOp.Vote && m.Entrance == "story:" + m.Destination)
        {
            if (IsHost && readyPeers.Contains(peer) && m.Epoch == worldEpoch && m.Round == entry.Round &&
                m.Destination == StoryName && StoryName.Length > 0) StoryResult(peer, false);
            return;
        }
        if (m.Op == InstanceOp.Vote && m.Entrance == "failed:" + m.Destination)
        {
            if (IsHost && readyPeers.Contains(peer) && m.Epoch == worldEpoch && m.Round == entry.Round &&
                m.Destination == StoryName && StoryName.Length > 0) StoryResult(peer, true);
            return;
        }
        if (m.Op == InstanceOp.Restored)
        {
            if (IsHost && readyPeers.Contains(peer) && m.Epoch == worldEpoch && m.Round == entry.Round)
            {
                Players.FinishDream(peer);
                log?.LogInfo($"[INSTANCE] restored inventory peer={peer}");
            }
            return;
        }
        if (m.Op == InstanceOp.Loaded)
        {
            if (IsHost && readyPeers.Contains(peer) && m.Epoch == worldEpoch && m.Round == entry.Round)
                loadedLocations[peer] = m.Destination;
            return;
        }
        if (!PartyActive || !IsHost || m.Op != InstanceOp.Vote || m.Epoch != worldEpoch ||
            m.Round != entry.Round || (peer != 0 && !readyPeers.Contains(peer)) || Combat.IsDown(peer) ||
            startingDream.Length != 0 || startingOutside.Length != 0) return;
        if (m.Entrance.StartsWith("stove:", StringComparison.Ordinal))
        {
            if (m.Destination != "" && m.Destination != "random" && m.Destination != "dream_bunker_underground_01") return;
        }
        else if (m.Destination.Length == 0 || (m.Entrance != "dream:" + m.Destination &&
                 m.Entrance != "movie:" + m.Destination && m.Entrance != "outside:" + m.Destination)) return;
        if (!entry.Vote(m.Round, peer, m.Entrance, m.Destination)) return;
        entryDeadline = Time.unscaledTime + 120f;
        PublishEntry();
    }

    private void PublishEntry()
    {
        var m = entry.Waiting
            ? new InstanceMessage(InstanceOp.Waiting, worldEpoch, entry.Round, entry.Entrance, entry.Destination, entry.Count, ConnectedGuests+1)
            : new InstanceMessage(InstanceOp.Reset, worldEpoch, entry.Round, "", "");
        entryStatus = m;
        var data = m.Encode();
        foreach (var id in readyPeers.ToArray()) Queue(id, ProtocolMessageType.InstanceState, data);
        if (entry.Waiting)
            log?.LogInfo($"[INSTANCE] {entry.Entrance} {m.Count}/{m.Total} destination={entry.Destination} round={entry.Round}");
    }

    private void ReceiveEntry(InstanceMessage m)
    {
        if (!IsLiveClient || m.Epoch != lastBindingGeneration || m.Op == InstanceOp.Vote || m.Round < clientRound) return;
        clientRound = m.Round;
        entryStatus = m;
        if (m.Op == InstanceOp.Waiting)
            log?.LogInfo($"[INSTANCE] {m.Entrance} {m.Count}/{m.Total} destination={m.Destination} round={m.Round}");
        if (m.Op == InstanceOp.Enter)
        {
            clientRound++;
            RunEntry(m);
        }
        else if (m.Op == InstanceOp.Reset) entrySource = null;
    }

    private void ResetEntry(bool session)
    {
        entry.Clear();
        entryStatus = default;
        entrySource = null;
        if (session)
        {
            ResetStory();
            loadedLocations.Clear();
            pendingLocation = boundLocation = null;
            earnedDream.Clear();
            replayEntry = false;
            startingDream = startingOutside = "";
            clientRound = 1;
        }
        else PublishEntry();
    }

    private bool StoryConfirmation => entryStatus.Op == InstanceOp.Waiting &&
        entryStatus.Count < entryStatus.Total &&
        InstanceEntry.IsStoryDream(entryStatus.Entrance, entryStatus.Destination) &&
        (!IsHost || !entry.HasVote(0));

    private void TickEntry()
    {
        TickLocationBindings();
        TickStory();
        if (StoryConfirmation && PartyActive && Input.GetKeyDown(KeyCode.F5) &&
            !global::Core.Paused && Player.Instance != null && !Player.Instance.inMenu() &&
            Singleton<Dreams>.Instance?.dreaming == false)
            VoteEntry(entryStatus.Entrance, entryStatus.Destination);
        if (startingDream.Length != 0 || startingOutside.Length != 0)
        {
            var o = Singleton<OutsideLocations>.Instance;
            if ((o != null && !o.loading && (o.currentLocationName == startingDream && startingDream.Length > 0 ||
                o.currentLocationName == startingOutside && startingOutside.Length > 0)) || Time.unscaledTime > startAfter)
                startingDream = startingOutside = "";
        }
        if (!IsHost || !entry.Waiting) return;
        if (!PartyActive || Time.unscaledTime >= entryDeadline || Combat.IsDown(0) || readyPeers.Any(Combat.IsDown))
        {
            ResetEntry(false);
            return;
        }
        if (!entry.CanEnter(readyPeers, ConnectedGuests) || !readyPeers.All(Players.IsInventoryBootstrapReady) ||
            global::Core.Paused || Player.Instance == null || Player.Instance.inLevelingMenu || Player.Instance.inMenu()) return;
        // A dream may report completion before its final movie has released
        // the camera and time scale. Do not start a second loading coroutine.
        if (Singleton<Controller>.Instance?.playingCutscene == true ||
            Singleton<Dreams>.Instance?.currentTransition?.isPlaying == true) return;
        var target = entry.Destination;
        var outside = entry.Entrance.StartsWith("outside:", StringComparison.Ordinal);
        if (!outside)
        {
            var dreams = Singleton<Dreams>.Instance;
            if (dreams == null || dreams.dreaming || dreams.dreamPrepared) return;
            if (target == "random")
            {
                if (!dreams.hasUnspawnedRandomPresetForChapter(Singleton<WorldGenerator>.Instance.chapterID))
                {
                    ResetEntry(false);
                    return;
                }
                target = dreams.getPreset().name;
            }
            if (!dreams.allPresets.Any(x => x != null && x.name == target)) { ResetEntry(false); return; }
        }
        if (!Application.CanStreamedLevelBeLoaded(PartyLocationPatch.SceneName(target)))
        {
            log?.LogWarning($"[INSTANCE] unavailable scene {target}, cancelled before loading");
            ResetEntry(false);
            return;
        }
        var m = new InstanceMessage(InstanceOp.Enter, worldEpoch, entry.Round, entry.Entrance, target, entry.Count, readyPeers.Count+1);
        var data = m.Encode();
        entry.Clear();
        entryStatus = default;
        foreach (var peer in readyPeers.ToArray()) Queue(peer, ProtocolMessageType.InstanceState, data);
        RunEntry(m);
    }

    private void RunEntry(InstanceMessage m)
    {
        log?.LogInfo($"[INSTANCE] starting {m.Destination} ready={m.Count}/{m.Total} round={m.Round}");
        loadedLocations.Clear();
        startAfter = Time.unscaledTime + 120f;
        replayEntry = true;
        try
        {
            if (m.Entrance.StartsWith("outside:", StringComparison.Ordinal))
            {
                startingOutside = m.Destination;
                Singleton<OutsideLocations>.Instance.prepareLocation(m.Destination, entrySource);
                return;
            }
            earnedDream.Entered(m.Entrance, m.Destination);
            if (IsHost) foreach (var peer in readyPeers) Players.BeginDream(peer);
            var d = Singleton<Dreams>.Instance;
            startingDream = m.Destination;
            if (!IsHost && (m.Entrance.EndsWith(":random", StringComparison.Ordinal) || m.Entrance.StartsWith("stove:", StringComparison.Ordinal)))
                d.presetList.RemoveAll(p => p != null && p.isRandomDream && p.name == m.Destination);
            d.wantToDream = true;
            Player.Instance.halt();
            global::Core.forbidInputs = true;
            if (m.Entrance.StartsWith("dream:", StringComparison.Ordinal))
                d.StartCoroutine(d.prepareDream(m.Destination));
            else
            {
                d.startTransition.dreamToTransitionTo = m.Destination;
                d.startTransition.transition();
            }
        }
        finally { replayEntry = false; entrySource = null; }
    }

    internal void FinishLocalDream(Dreams dreams)
    {
        if (!IsLiveClient || dreams.dreaming || dreams.dreamPrepared || dreams.switchingDream) return;
        // The vanilla routine has now moved the original inventory slots back.
        // Commit it before allowing the host to write the persistent guest profile.
        var state = DarkwoodWorldAuthorityService.CaptureLocalPlayerInventory();
        var rev = NextLocalInventoryRevision(LocalPeerId);
        clientSession!.Send(ProtocolMessageType.InventoryCommit, ReplicationProtocolCodec.Encode(
            new InventoryCommitMessage(LocalPeerId, rev, state.Backpack, state.Hotbar)));
        clientSession.Send(ProtocolMessageType.InstanceVote, new InstanceMessage(InstanceOp.Restored,
            lastBindingGeneration, clientRound, "restored", "").Encode());
        log?.LogInfo($"[INSTANCE] sent restored inventory rev={rev}");
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;
        if ((storyPassed || storyFailed) && !storyResolving && StoryName.Length > 0)
        {
            GUI.Box(new Rect(Screen.width/2f - 150f, 18f, 300f, 32f), DarkwoodMultiplayerPanel.English
                ? (storyFailed ? "Retrying together..." : "Waiting for teammates...")
                : (storyFailed ? "全队即将重新进入梦境" : "已通过，等待队友通过"));
            return;
        }
        if (entryStatus.Op != InstanceOp.Waiting) return;
        var k = Mathf.Clamp(Screen.height/900f, .85f, 1.6f);
        var prompt = StoryConfirmation
            ? (DarkwoodMultiplayerPanel.English ? "  F5  Confirm dream" : "  F5 确认进入梦境") : "";
        var width = (prompt.Length == 0 ? 78f : 290f) * k;
        var rect = new Rect((Screen.width - width)*.5f, 18f*k, width, 32f*k);
        countStyle ??= new GUIStyle(GUI.skin.label) { alignment=TextAnchor.MiddleCenter, fontStyle=FontStyle.Bold };
        countStyle.normal.textColor = Color.white;
        countStyle.fontSize = Mathf.RoundToInt(20f*k);
        var color = GUI.color;
        var depth = GUI.depth;
        try
        {
            GUI.depth = -120;
            GUI.color = new Color(0,0,0,.85f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(rect, $"{entryStatus.Count}/{entryStatus.Total}{prompt}", countStyle);
        }
        finally { GUI.color=color; GUI.depth=depth; }
    }
}

[HarmonyPatch(typeof(LevelingMenu), nameof(LevelingMenu.show))]
internal static class PartyStovePatch
{
    private static bool Prefix() => DarkwoodAdapterRuntime.Instance?.VisitStove() != false;
}

[HarmonyPatch(typeof(DreamTransition), nameof(DreamTransition.transition))]
internal static class PartyDreamTransitionPatch
{
    private static bool Prefix(DreamTransition __instance) => DarkwoodAdapterRuntime.Instance?.VisitTransition(__instance) != false;
}

[HarmonyPatch(typeof(Dreams), nameof(Dreams.prepareDream))]
internal static class PartyDreamPreparePatch
{
    private static bool Prefix(Dreams __instance, string presetName, int dreamId, ref IEnumerator __result)
    {
        if (DarkwoodAdapterRuntime.Instance?.VisitDream(__instance, presetName, dreamId) != false) return true;
        __result = WaitForParty();
        return false;
    }
    private static IEnumerator WaitForParty() { yield break; }
}

[HarmonyPatch(typeof(OutsideLocations), nameof(OutsideLocations.prepareLocation))]
internal static class PartyOutsidePatch
{
    private static bool Prefix(string locationName, Transform _objectThatTransportedMe)
        => DarkwoodAdapterRuntime.Instance?.VisitOutside(locationName, _objectThatTransportedMe) != false;
}
