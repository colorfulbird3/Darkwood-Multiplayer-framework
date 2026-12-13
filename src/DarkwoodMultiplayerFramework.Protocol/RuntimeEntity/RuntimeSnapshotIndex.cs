using System;
using System.Collections.Generic;
using System.IO;

namespace DarkwoodMultiplayerFramework.Protocol;

public static class RuntimeSnapshotIndex
{
    // Runtime IDs are a separate namespace. Each dynamic record must have one and only one origin.
    public static void Validate(string scene, long tick, EntityStateWire[] states, RuntimeEntitySpawnMessage[] spawns)
    {
        var expected = new Dictionary<ulong, byte>();
        foreach (var state in states)
        {
            if (state.Persistent) continue;
            if (state.Value == 0 || expected.ContainsKey(state.Value)) throw new InvalidDataException("Invalid runtime entity ID");
            expected.Add(state.Value, state.Kind);
        }
        foreach (var spawn in spawns)
        {
            if (!expected.TryGetValue(spawn.RuntimeEntityId, out var kind) || scene != spawn.Scene ||
                spawn.ServerTick < 0 || spawn.ServerTick > tick || string.IsNullOrWhiteSpace(spawn.PrototypeId) ||
                !Finite(spawn.X) || !Finite(spawn.Y) || !Finite(spawn.Z) ||
                !Finite(spawn.Qx) || !Finite(spawn.Qy) || !Finite(spawn.Qz) || !Finite(spawn.Qw))
                throw new InvalidDataException("Invalid runtime snapshot record");
            var enemy = spawn.Kind == RuntimeEntityKind.Enemy;
            var inventory = spawn.Kind == RuntimeEntityKind.DroppedItem || spawn.Kind == RuntimeEntityKind.LootContainer;
            if (!(enemy && kind == 1 || inventory && kind == 5)) throw new InvalidDataException("Runtime kind mismatch");
            if (inventory && spawn.InitialState.Length > 0) ReplicationProtocolCodec.DecodeInventoryState(spawn.InitialState);
            expected.Remove(spawn.RuntimeEntityId);
        }
        if (expected.Count != 0) throw new InvalidDataException("Missing runtime spawn");
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
