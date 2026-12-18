using System;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.DarkwoodAdapter.Actions;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

[HarmonyPatch]
internal static class DarkwoodCoopInteractions
{
    [HarmonyPostfix, HarmonyPatch(typeof(Generator), nameof(Generator.addFuel))]
    private static void Fuel(Generator __instance, float addFuelAmount)
    {
        var r = DarkwoodAdapterRuntime.Instance;
        // Vanilla Player pours one unit per fuel-can tick. The host caps it
        // against its own tank and the action cache deduplicates retransmits.
        if (r == null || !r.IsClient || !r.IsPartyLocation || addFuelAmount != 1f || r.replication.ApplyingRemote) return;
        var item = __instance.GetComponentInParent<Item>();
        if (item != null && r.replication.TryGetId(item, out var id))
            r.TryRequestStateObjectInteract(id, "fuel");
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Generator), nameof(Generator.drainFuel))]
    private static bool Drain() => DarkwoodAdapterRuntime.Instance?.IsClient != true ||
        DarkwoodAdapterRuntime.Instance?.IsPartyLocation != true;

    [HarmonyPrefix, HarmonyPatch(typeof(Controller), "refreshActiveItemsInInventories")]
    private static void ActiveItem(Controller __instance)
    {
        var r = DarkwoodAdapterRuntime.Instance;
        var player = Player.Instance;
        if (r == null || !r.IsClient || !r.IsPartyLocation || player == null) return;
        var item = player.currentItem;
        if (InvItemClass.isNull(item) || item.baseClass == null || item.baseClass.lightEmitter == null ||
            item.baseClass.isFlashlight || item.durability <= 0 || player.itemLightEmitter == null) return;
        var bag = item.slot?.inventory;
        if (bag == null || (bag != player.Hotbar && bag != player.Inventory) || item.slot?.invItem != item) return;
        // Old client profiles may already contain a multiplied torch value.
        if (item.baseClass.maxDurability > 0 && item.durability > item.baseClass.maxDurability)
            item.durability = item.baseClass.maxDurability;
        if (!item.activated) item.switchActive(true);
        r.MarkContainerOrInventoryChangedEx(bag);
        // RefreshingItems may still be true after a client world reload even
        // when the new controller no longer has the inventory in its list.
        if (!__instance.refreshingInventories.Contains(bag)) __instance.refreshingInventories.Add(bag);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Constructible), nameof(Constructible.construct))]
    private static void BeforeBuild(Constructible __instance, bool manual, out EntityId? __state)
    {
        __state = null;
        var r = DarkwoodAdapterRuntime.Instance;
        if (!manual || __instance.onlyWhenDestroyed || r == null || !r.IsPartyLocation || r.replication.ApplyingRemote) return;
        var item = __instance.GetComponent<Item>();
        if (item != null && r.replication.TryGetId(item, out var id)) __state = id;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Constructible), nameof(Constructible.construct))]
    private static void Built(Constructible __instance, EntityId? __state)
    {
        var r = DarkwoodAdapterRuntime.Instance;
        if (!__state.HasValue || r == null || __instance == null || !__instance.constructed) return;
        var option = __instance.chosenOption;
        if (option < 0 || option >= __instance.options.Count || option > byte.MaxValue) return;
        if (r.IsClient) r.TryRequestStateObjectInteract(__state.Value, "build/" + option);
        else if (r.IsHost) r.Actions?.BroadcastExecuted(r, __state.Value, ActionSyncManager.Keys.Construct, new[] { (byte)option });
    }
}

internal sealed class ConstructAction : ActionSyncManager.IWorldObjectAction
{
    public byte ActionKey => ActionSyncManager.Keys.Construct;
    public void ExecuteHost(DarkwoodAdapterRuntime runtime, EntityId id, byte[] param)
    {
        if (runtime.replication.TryGetComponent(id, out var target)) Replay(runtime, target, param);
    }
    public void Replay(DarkwoodAdapterRuntime runtime, Component target, byte[] param)
    {
        if (param.Length == 1) Apply(target, param[0]);
    }

    internal static bool Apply(Component target, byte option)
    {
        var build = target.GetComponent<Constructible>();
        if (build == null || option >= build.options.Count || build.onlyWhenDestroyed) return false;
        if (build.constructed) return build.chosenOption == option;
        build.chosenOption = option;
        build.construct(false, option);
        return true;
    }
}
