namespace DarkwoodMultiplayerFramework.Protocol;

/// <summary>Only join traffic is legal before the host confirms a peer. World mirrors are outbound only.</summary>
public static class HostMessagePolicy
{
    public static bool Accepts(ProtocolMessageType type, bool live, bool inventoryReady)
    {
        switch (type)
        {
            case ProtocolMessageType.SaveTransferRequest:
            case ProtocolMessageType.SaveTransferApplied:
                return !live;
            case ProtocolMessageType.Ready:
            case ProtocolMessageType.WorldSnapshotApplied:
            case ProtocolMessageType.SnapshotCatchUpApplied:
            case ProtocolMessageType.SnapshotResyncRequest:
                return true; // Join state validates the transfer, epoch and any duplicate ACK.
            case ProtocolMessageType.PlayerInventoryState: // topology only until GuestProfileApplied
            case ProtocolMessageType.GuestProfileApplied:
            case ProtocolMessageType.PlayerPose:
            case ProtocolMessageType.RescueRequest:
            case ProtocolMessageType.InstanceVote:
            case ProtocolMessageType.ActionRequest:
                return live;
            case ProtocolMessageType.InventoryState:
            case ProtocolMessageType.ContainerStateReport:
            case ProtocolMessageType.InventoryCommit:
            case ProtocolMessageType.InventoryTransactionCommit:
            case ProtocolMessageType.ContainerCommit:
            case ProtocolMessageType.PickupCommit:
            case ProtocolMessageType.DropCommit:
            case ProtocolMessageType.RemoveWorldItem:
            case ProtocolMessageType.TrapTriggered:
                return live && inventoryReady;
            default:
                return false;
        }
    }
}
