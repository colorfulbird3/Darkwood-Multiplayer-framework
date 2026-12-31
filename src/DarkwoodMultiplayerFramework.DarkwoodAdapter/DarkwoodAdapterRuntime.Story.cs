using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private readonly StoryAttempt story = new();
    private bool storyRetry, storyResolving, dispatchingStory, storyPassed, storyFailed;

    private string StoryName
    {
        get
        {
            var d = Singleton<Dreams>.Instance;
            if (d == null || !d.dreaming || d.preset == null || d.switchingDream) return "";
            var name = d.preset.name;
            return InstanceEntry.StoryStart(name).Length == 0 ? "" : name;
        }
    }

    internal void ResetStory()
    {
        story.Reset();
        storyRetry = storyResolving = storyPassed = storyFailed = false;
    }

    internal bool FailStory(int peer)
    {
        if (!PartyActive || StoryName.Length == 0) return false;
        StoryResult(peer, true);
        return true;
    }

    private void StoryResult(int peer, bool failed)
    {
        if (storyResolving) return;
        var name = StoryName;
        if (peer == 0)
        {
            if (storyFailed || (storyPassed && !failed)) return;
            storyFailed = failed;
            storyPassed = !failed;
        }
        if (IsHost) story.Report(peer, failed);
        else
        {
            var key = (failed ? "failed:" : "story:") + name;
            clientSession?.Send(ProtocolMessageType.InstanceVote, new InstanceMessage(
                InstanceOp.Vote, lastBindingGeneration, clientRound, key, name).Encode());
        }
        log?.LogInfo($"[STORY] {name} peer={peer} failed={failed}");
    }

    internal bool InterceptStory(Dreams d)
    {
        var name = StoryName;
        if (name.Length == 0) return false;
        if (storyResolving && !dispatchingStory) return true;
        if (applyingDreamExit || dispatchingStory)
        {
            storyResolving = true;
            storyRetry = d.outcome == "playerDeath";
            if (storyRetry)
            {
                if (IsHost) entry.Clear(); else clientRound++;
                loadedLocations.Clear();
                // Vanilla destroys the old location four seconds later. Keep it
                // marked as bound so it cannot acknowledge the new round.
                pendingLocation = null;
                log?.LogInfo($"[STORY] retry {name} -> {InstanceEntry.StoryStart(name)}");
            }
            return false;
        }
        if (!PartyActive) return false;
        StoryResult(0, d.outcome == "playerDeath" || (name == "dream_oneChance_01_2" && d.outcome != "won"));
        return true;
    }

    private void TickStory()
    {
        if (!IsHost || storyResolving || !story.Active || !hostRegistryStable || registryDirty) return;
        var name = StoryName;
        if (name.Length == 0 || !story.CanResolve(readyPeers) || ConnectedGuests != readyPeers.Count) return;
        if (readyPeers.Any(id => !loadedLocations.TryGetValue(id, out var loc) || loc != name)) return;
        var d = Singleton<Dreams>.Instance;
        if (d.currentTransition?.isPlaying == true) return;
        d.outcome = story.Failed ? "playerDeath" : name == "dream_oneChance_01_2" ? "won" : "default";
        storyResolving = true;
        log?.LogInfo($"[STORY] resolve {name} outcome={d.outcome}");
        dispatchingStory = true;
        try { d.initiateEndDreaming(); }
        finally { dispatchingStory = false; }
    }

    internal bool RetryingStory => storyRetry;
}

// Keep the original inventory snapshot. Replace only this transition's effects,
// never the vanilla preset or its one-shot progression flags.
[HarmonyPatch(typeof(Dreams), "getOutcome")]
internal static class StoryRetryPatch
{
    private static void Postfix(Dreams __instance, ref DreamPreset.Outcome __result)
    {
        if (DarkwoodAdapterRuntime.Instance?.RetryingStory != true || __result == null ||
            __instance.preset == null || __instance.outcome != "playerDeath") return;
        var target = InstanceEntry.StoryStart(__instance.preset.name);
        if (target.Length == 0) return;
        var preset = __instance.allPresets.First(p => p != null && p.name == target);
        var retry = new DreamPreset.Outcome { name = __result.name, transition = __result.transition,
            dontLieDown = true };
        retry.effects.Add(new DreamPreset.Outcome.Effect {
            type = DreamPreset.Outcome.Effect.Type.transferToDream, destPrefab = preset });
        __result = retry;
    }
}
