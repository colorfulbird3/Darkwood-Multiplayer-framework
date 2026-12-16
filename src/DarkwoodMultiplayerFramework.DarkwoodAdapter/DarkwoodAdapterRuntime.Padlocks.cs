using System;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Vanilla calls unlock(true) only after checking the keypad. Wrong guesses
// stay local. Scripted unlock(false) and single-player retain vanilla behavior.
[HarmonyPatch(typeof(Padlock), nameof(Padlock.unlock))]
internal static class PartyPadlockPatch
{
    private static bool Prefix(Padlock __instance, bool manually)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        return !manually || runtime == null || !runtime.RequestPadlockUnlock(__instance);
    }
}

public sealed partial class DarkwoodAdapterRuntime
{
    internal bool RequestPadlockUnlock(Padlock padlock)
    {
        if (!IsLiveClient || replication.ApplyingRemote || quitting || !padlock.locked) return false;
        Component target = (Component)padlock.GetComponent<Door>() ?? padlock.GetComponent<Item>();
        if (target == null || !replication.TryGetId(target, out var id)) return false;
        var digits = PadlockSync.Encode(padlock.currentCombination);
        if (digits.Length == 0) return false;
        var request = new ActionRequestMessage(Guid.NewGuid(), clientSession!.PeerId,
            ActionKindWire.PadlockUnlock, id.Value, id.IsPersistent, 0, digits);
        pendingActions[request.RequestId] = request;
        clientSession.Send(ProtocolMessageType.ActionRequest, ReplicationProtocolCodec.Encode(request));
        // Release the local pause immediately. The host owns the resulting state.
        padlock.deactivate();
        return true;
    }

    private void HandlePadlockUnlock(int peer, ActionRequestMessage request)
    {
        var id = new EntityId(request.TargetValue, request.TargetPersistent);
        if (!replication.TryGetComponent(id, out var target) || target == null ||
            !(target is Item || target is Door) || !target.TryGetComponent<Padlock>(out var padlock))
        {
            RejectAction(peer, request, "PADLOCK_NOT_FOUND", 0);
            return;
        }
        if (!PadlockSync.Matches(padlock.combination, request.Payload))
        {
            RejectAction(peer, request, "PADLOCK_MISMATCH", 0);
            SendEntityState(peer, target);
            return;
        }
        if (padlock.locked)
        {
            // Never run the host's keypad UI for another user's action.
            var openHere = IsOpenPadlock(padlock);
            padlock.unlock(false);
            global::Core.sendTriggerInfo(target.gameObject, EventTrigger.Type.onTryToOpenLocked);
            global::Core.sendTriggerInfo(target.gameObject, EventTrigger.Type.onUnlockPadlock);
            if (openHere) padlock.deactivate();
            else global::Core.sendTriggerInfo(target.gameObject, EventTrigger.Type.onActivate);
            log?.LogInfo($"[PADLOCK] unlocked peer={peer} entity={id}");
        }
        AcceptInteract(peer, request, id, target, 0);
    }

    private static bool IsOpenPadlock(Padlock padlock) => Player.Instance != null &&
        Player.Instance.itemInteractingWith == padlock.transform && Singleton<UI>.Instance?.padlockOpened == true;

    internal static void ApplyPadlockState(Padlock padlock, bool locked)
    {
        if (padlock.locked == locked) return;
        padlock.locked = locked;
        if (!locked && IsOpenPadlock(padlock)) padlock.deactivate();
    }
}
