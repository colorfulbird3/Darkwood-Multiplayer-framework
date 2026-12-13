using System;
using HarmonyLib;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// v0.9.2 P0-5：Trusted Client 拾取——客户端允许 Darkwood 原版 <see cref="Item.getDroppedItem"/> 直接执行（地面物品 → 玩家背包，不经 Cursor），
/// Postfix 上报 PickupCommit（原子事务：RuntimeEntityId + ItemType + Amount + PlayerInventoryRevision + BackpackAfter/HotbarAfter）。
/// 不再走旧 TryRequestPickup + ActionRequest Pickup 路径（P0-11：旧 Action 已被 Host 立即拒绝为 LEGACY_ACTION_DISABLED）。
/// </summary>
[HarmonyPatch(typeof(Item), nameof(Item.getDroppedItem))]
internal static class DarkwoodPickupPatch
{
    private sealed class PickupSource
    {
        internal EntityId Id;
        internal string Type = string.Empty;
        internal int Amount;
    }

    private static void Prefix(Inventory ___inventory, out PickupSource? __state)
    {
        __state = null;
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || runtime.State != ConnectionState.Ready || ___inventory == null ||
            ___inventory.slots == null || ___inventory.slots.Count == 0 ||
            !runtime.replication.TryGetId(___inventory, out var id)) return;
        var item = ___inventory.slots[0].invItem;
        if (!InvItemClass.isNull(item) && item.amount > 0)
            __state = new PickupSource { Id = id, Type = item.type, Amount = item.amount };
    }

    private static void Postfix(Inventory ___inventory, PickupSource? __state)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || runtime.State != ConnectionState.Ready || __state == null) return;
        // getDroppedItem returns void. A retained source stack means no complete transfer.
        if (___inventory != null && ___inventory.slots.Count > 0 && !InvItemClass.isNull(___inventory.slots[0].invItem)) return;
        var id = __state.Id;
        if (runtime.IsHost)
        {
            if (!id.IsPersistent && runtime.RuntimeEntities.BroadcastDespawn(id.Value, RuntimeEntityDespawnReason.Collected))
                runtime.replication.UnregisterRuntimeEntity(id);
            return;
        }
        if (!runtime.IsClient) return;
        var rid = id.Value;
        var persistent = id.IsPersistent;
        var itemType = __state.Type;
        var amount = __state.Amount;
        runtime.ForgetPickedInventory(id);
        var selfPeer = runtime.clientSession?.PeerId ?? 0;
        if (selfPeer <= 0) return;
        var rev = runtime.NextLocalInventoryRevision(selfPeer);
        var st = DarkwoodWorldAuthorityService.CaptureLocalPlayerInventory();
        var commit = new PickupCommitMessage(
            System.Guid.NewGuid(),
            rid, persistent,
            itemType, amount,
            selfPeer, rev,
            st.Backpack, st.Hotbar);
        runtime.clientSession.Send(ProtocolMessageType.PickupCommit, ReplicationProtocolCodec.Encode(commit));
        runtime.SyncHealth.IncPickupCommitSent();
        runtime.log?.LogInfo($"[PICKUP-COMMIT-SEND] peer={selfPeer} runtime=0x{rid:X8} type={itemType} x{amount} rev={rev} → 等待 Host Despawn。");
    }
}
