using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.DarkwoodAdapter.World;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private Item? localDrag;
    private EntityId localDragId;
    private readonly Dictionary<int, (Item Item, float Seen)> guestDrags = new();

    // Send the original Rigidbody result and the last point after releasing
    // the hinge. Never start a second native drag on the other players.
    private DraggedItemPose? CaptureDrag(Player player)
    {
        if (player == null || DarkwoodDownedPatch.LocalDowned)
        {
            localDrag = null;
            return null;
        }
        var current = player.itemBeingDragged;
        var held = current != null && current.draggable && current.beingDragged;
        if (held && current != null && current != localDrag)
        {
            localDrag = null;
            if (!replication.TryGetId(current, out localDragId)) return null;
            localDrag = current;
        }
        var item = localDrag;
        if (!held) localDrag = null;
        if (item == null || item.destroyed || !item.gameObject.activeInHierarchy ||
            !replication.TryGetItem(localDragId, out var bound) || bound != item) return null;

        var t = item.transform;
        return new DraggedItemPose(localDragId.Value, localDragId.IsPersistent, t.position.x, t.position.z,
            Mathf.Repeat(t.eulerAngles.y, 360f), !held);
    }

    // Item.StateB is reserved for the current holder (0 free, 1 host, peer + 1 guest).
    // Expiry covers a stalled connection before the transport disconnect arrives.
    internal int DragHolder(Item item)
    {
        if (!IsHost || !item.draggable) return 0;
        if (item.beingDragged) return 1;
        foreach (var pair in guestDrags)
            if (pair.Value.Item == item && Time.unscaledTime - pair.Value.Seen <= 1.5f)
                return pair.Key + 1;
        return 0;
    }

    private void ApplyGuestDrag(int peer, PlayerPoseMessage pose, byte flags)
    {
        if (!pose.Drag.HasValue || (flags & PlayerPoseFlags.Downed) != 0)
        {
            guestDrags.Remove(peer);
            return;
        }
        var drag = pose.Drag.Value;
        var id = new EntityId(drag.Entity, drag.Persistent);
        if (!replication.TryGetItem(id, out var item) || !item.draggable || item.destroyed ||
            !item.isActiveAndEnabled || item.beingDragged) return;
        var owner = DragHolder(item);
        if (owner != 0 && owner != peer + 1) return;
        if (drag.Released && owner != peer + 1) return;
        var t = item.transform;
        var p = t.position;
        if (!drag.InReach(pose.X, pose.Z, p.x, p.z)) return;
        if (drag.Released) guestDrags.Remove(peer);
        else guestDrags[peer] = (item, Time.unscaledTime);

        var rotation = Quaternion.AngleAxis(Mathf.DeltaAngle(t.eulerAngles.y, drag.Yaw), Vector3.up) * t.rotation;
        DarkwoodEntityStateAdapter.MoveFurniture(item, new Vector3(drag.X, p.y, drag.Z), rotation);
    }
}
