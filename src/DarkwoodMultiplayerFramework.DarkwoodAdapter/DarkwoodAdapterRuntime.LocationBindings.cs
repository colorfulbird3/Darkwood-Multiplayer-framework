using System.Collections.Generic;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private readonly Dictionary<int,string> loadedLocations = new();
    private Location? boundLocation, pendingLocation;
    private int bindAfterFrame;

    internal bool IsLocationObject(Component component)
    {
        var generator = Singleton<WorldGenerator>.Instance;
        return generator != null && generator.OutsideLocationsGO != null &&
            component.transform.IsChildOf(generator.OutsideLocationsGO.transform);
    }

    // Add only the new room to the live registry. A chapter-wide rebuild would
    // invalidate the other players' current entity and inventory revisions.
    private void TickLocationBindings()
    {
        if (!PartyActive || (IsHost && readyPeers.Count == 0)) return;
        var outside = Singleton<OutsideLocations>.Instance;
        if (outside == null || outside.loading || Singleton<Dreams>.Instance?.switchingDream == true) return;
        var name = outside.currentLocationName;
        if (string.IsNullOrEmpty(name))
        {
            if (boundLocation != null) loadedLocations.Clear();
            pendingLocation = boundLocation = null;
            return;
        }
        if (!outside.spawnedLocations.TryGetValue(name, out var loc) || loc == null || loc == boundLocation) return;
        // The village spawns its animals in Start, after the location has
        // announced loading=false. Bind only once those children have started.
        if (pendingLocation != loc)
        {
            pendingLocation = loc;
            bindAfterFrame = Time.frameCount + 4;
            return;
        }
        if (Time.frameCount < bindAfterFrame) return;
        // Do not publish the first authoritative contents until clients can resolve them.
        if (IsHost && readyPeers.Any(id => !loadedLocations.TryGetValue(id, out var current) || current != name)) return;
        var props = 0;
        var containers = 0;
        foreach (var c in loc.GetComponentsInChildren<Component>(true))
        {
            if (!(c is Door || c is Window || c is Item || c is Inventory || c is Character)) continue;
            if (c.GetComponentInParent<Player>() != null || replication.TryGetId(c, out _)) continue;
            var id = DarkwoodEntityScanner.InstanceId(name, loc.transform, c);
            if (replication.TryGetComponent(id, out var previous))
            {
                // IDs include the preset and relative path. A retry can recreate
                // that exact path while the previous Unity object still exists.
                if (previous != null && (InstanceEntry.StoryStart(name).Length == 0 ||
                    previous.transform.IsChildOf(loc.transform))) continue;
                replication.UnregisterRuntimeEntity(id);
            }
            replication.RegisterBinding(WorldEntityBinding.FromComponent(id, c));
            if (c is Inventory inv && DarkwoodEntityStateAdapter.IsShared(inv))
            {
                containers++;
                // Send the initial contents before the first interaction, without
                // waiting for the next periodic delta or advancing unrelated slots.
                if (IsHost && inv.slots != null)
                    BroadcastInventory(replication.CaptureAuthoritativeInventory(id));
            }
            else props++;
        }
        boundLocation = loc;
        if (!IsHost)
        {
            var ack = new InstanceMessage(InstanceOp.Loaded, lastBindingGeneration, clientRound, "loaded", name);
            clientSession?.Send(ProtocolMessageType.InstanceVote, ack.Encode());
        }
        log?.LogInfo($"[INSTANCE] bound {name} containers={containers} props={props}");
    }
}
