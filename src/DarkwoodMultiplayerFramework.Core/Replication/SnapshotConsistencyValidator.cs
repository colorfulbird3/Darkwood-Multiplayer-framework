using System;
using System.Collections.Generic;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>
/// Phase 4B：快照 + CatchUp 一致性校验（纯逻辑，可单测）。
/// 只有全部通过才允许客户端进入 Ready；任何不一致都返回错误并建议 resync，
/// 不允许“忽略错误来 Ready”。
/// </summary>
public sealed class SnapshotConsistencyValidator
{
    public sealed class Expectations
    {
        public Guid SnapshotId;
        public int WorldEpoch;
        public int RegistryGeneration;
        public string Scene = string.Empty;
        public long BaseWorldRevision;
        public long CurrentWorldRevision;
    }

    public sealed class Applied
    {
        public Guid SnapshotId;
        public Guid SessionId;
        public int WorldEpoch;
        public int RegistryGeneration;
        public string Scene = string.Empty;
        public long SnapshotWorldRevision;
        public long AppliedWorldRevision;
        public long LastWorldEventId;
        public int BatchCount;
        public List<long> OrderedRevisions = new List<long>();
        public List<long> EventIds = new List<long>();
        public List<ulong> SpawnedEntities = new List<ulong>();
        public List<ulong> DespawnedEntities = new List<ulong>();
    }

    public sealed class Result
    {
        public bool Ok;
        public bool NeedsResync;
        public readonly List<string> Errors = new List<string>();
        public string Summary => Ok ? "ok" : string.Join(" | ", Errors);
    }

    public Result Validate(Expectations expected, Applied applied)
    {
        var result = new Result();
        if (expected == null || applied == null) { result.Errors.Add("missing expectations/applied"); result.NeedsResync = true; return result; }

        if (applied.SnapshotId != expected.SnapshotId) { result.Errors.Add($"snapshotId mismatch (host={expected.SnapshotId}, client={applied.SnapshotId})"); result.NeedsResync = true; }
        if (applied.WorldEpoch != expected.WorldEpoch) { result.Errors.Add($"worldEpoch mismatch (host={expected.WorldEpoch}, client={applied.WorldEpoch})"); result.NeedsResync = true; }
        if (applied.RegistryGeneration != expected.RegistryGeneration) { result.Errors.Add($"registryGeneration mismatch (host={expected.RegistryGeneration}, client={applied.RegistryGeneration})"); result.NeedsResync = true; }
        if (!string.IsNullOrEmpty(expected.Scene) && !string.Equals(applied.Scene, expected.Scene, StringComparison.Ordinal)) { result.Errors.Add($"scene mismatch ({expected.Scene} vs {applied.Scene})"); result.NeedsResync = true; }

        if (applied.SnapshotWorldRevision < expected.BaseWorldRevision) { result.Errors.Add($"snapshot revision behind base ({applied.SnapshotWorldRevision} < {expected.BaseWorldRevision})"); result.NeedsResync = true; }
        if (applied.AppliedWorldRevision < expected.BaseWorldRevision) { result.Errors.Add($"applied revision behind base ({applied.AppliedWorldRevision} < {expected.BaseWorldRevision})"); result.NeedsResync = true; }
        if (applied.AppliedWorldRevision > expected.CurrentWorldRevision) { result.Errors.Add($"applied revision ahead of host ({applied.AppliedWorldRevision} > {expected.CurrentWorldRevision})"); result.NeedsResync = true; }

        long previousOrdered = -1;
        foreach (var revision in applied.OrderedRevisions)
        {
            if (revision <= previousOrdered) { result.Errors.Add($"ordered revision not increasing ({previousOrdered} -> {revision})"); result.NeedsResync = true; break; }
            previousOrdered = revision;
        }

        var eventIds = new HashSet<long>();
        foreach (var eventId in applied.EventIds)
        {
            if (eventId <= 0) continue;
            if (!eventIds.Add(eventId)) { result.Errors.Add("duplicate eventId " + eventId); result.NeedsResync = true; break; }
        }

        var spawned = new HashSet<ulong>();
        foreach (var id in applied.SpawnedEntities)
        {
            if (!spawned.Add(id)) { result.Errors.Add("duplicate spawn " + id.ToString("X16")); result.NeedsResync = true; break; }
        }
        var despawned = new HashSet<ulong>();
        foreach (var id in applied.DespawnedEntities)
        {
            if (!despawned.Add(id)) { result.Errors.Add("duplicate despawn " + id.ToString("X16")); result.NeedsResync = true; break; }
        }

        result.Ok = result.Errors.Count == 0;
        return result;
    }
}
