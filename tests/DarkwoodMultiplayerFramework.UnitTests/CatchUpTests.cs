using System;
using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

/// <summary>Phase 4B：WorldRevision / JoinCatchUpBuffer / SnapshotConsistencyValidator / CatchUp 协议。</summary>
public class CatchUpTests
{
    [Fact]
    public void WorldRevision_EpochSwitchResetsAndIncrements()
    {
        var manager = new WorldRevisionManager();
        manager.Reset(worldEpoch: 1);
        Assert.Equal(1, manager.Next(1));
        Assert.Equal(2, manager.Next(1));
        Assert.Equal(1, manager.Next(2)); // 新 epoch 从 1 开始
        Assert.Equal(2, manager.WorldEpoch);
    }

    [Fact]
    public void WorldRevision_Plausibility()
    {
        var manager = new WorldRevisionManager();
        manager.Reset(1);
        manager.Next(1);
        manager.Next(1);
        Assert.True(manager.IsPlausible(2, 1, out _));
        Assert.False(manager.IsPlausible(3, 1, out var ahead));
        Assert.Contains("ahead", ahead);
        Assert.False(manager.IsPlausible(1, 2, out var epoch));
        Assert.Contains("epoch", epoch);
    }

    [Fact]
    public void CatchUpBuffer_OrderedKeepsRevisionOrder()
    {
        var buffer = new JoinCatchUpBuffer();
        var snapshot = Guid.NewGuid();
        buffer.BeginJoin(1, snapshot, Guid.NewGuid(), worldEpoch: 1, registryGeneration: 1, baseServerTick: 10, baseWorldRevision: 100, now: 0);
        buffer.RecordOrdered(1, JoinCatchUpBuffer.EntryKind.Spawn, 103, 0, new byte[] { 3 }, 0);
        buffer.RecordOrdered(1, JoinCatchUpBuffer.EntryKind.Despawn, 101, 0, new byte[] { 1 }, 0);
        buffer.RecordOrdered(1, JoinCatchUpBuffer.EntryKind.Spawn, 102, 0, new byte[] { 2 }, 0);
        Assert.True(buffer.TryBuildBatch(1, maxEntries: 10, out var entries, out var toRevision));
        Assert.Equal(3, entries.Count);
        Assert.Equal(103, toRevision);
        Assert.Equal(new byte[] { 1 }, entries[0].Value);
        Assert.Equal(new byte[] { 2 }, entries[1].Value);
        Assert.Equal(new byte[] { 3 }, entries[2].Value);
    }

    [Fact]
    public void CatchUpBuffer_StateCoalescingKeepsNewestRevision()
    {
        var buffer = new JoinCatchUpBuffer();
        buffer.BeginJoin(2, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 50, 0);
        Assert.True(buffer.RecordState(2, "entity:1", JoinCatchUpBuffer.EntryKind.EntityDelta, 51, new byte[] { 1 }, 0));
        Assert.True(buffer.RecordState(2, "entity:1", JoinCatchUpBuffer.EntryKind.EntityDelta, 55, new byte[] { 5 }, 0));
        Assert.False(buffer.RecordState(2, "entity:1", JoinCatchUpBuffer.EntryKind.EntityDelta, 53, new byte[] { 3 }, 0)); // 过期不覆盖
        Assert.True(buffer.TryBuildBatch(2, 10, out var entries, out var toRevision));
        Assert.Single(entries);
        Assert.Equal(new byte[] { 5 }, entries[0].Value);
        Assert.Equal(55, toRevision);
        buffer.TryGet(2, out var context);
        Assert.Equal(1, context.CoalescedOverwrites);
    }

    [Fact]
    public void CatchUpBuffer_IgnoresOrderedBelowSnapshotBase()
    {
        var buffer = new JoinCatchUpBuffer();
        buffer.BeginJoin(3, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 100, 0);
        Assert.False(buffer.RecordOrdered(3, JoinCatchUpBuffer.EntryKind.WorldEvent, 100, 7, new byte[] { 1 }, 0));
        Assert.True(buffer.RecordOrdered(3, JoinCatchUpBuffer.EntryKind.WorldEvent, 101, 8, new byte[] { 1 }, 0));
    }

    [Fact]
    public void CatchUpBuffer_OverflowTriggersResnapshot()
    {
        var buffer = new JoinCatchUpBuffer(maxOrderedEntries: 16, maxCoalescedEntries: 16, maxBytes: 64 * 1024, timeoutSeconds: 60);
        buffer.BeginJoin(4, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 0, 0);
        for (var i = 1; i <= 20; i++) buffer.RecordOrdered(4, JoinCatchUpBuffer.EntryKind.Spawn, i, 0, new byte[] { (byte)i }, 0);
        buffer.TryGet(4, out var context);
        Assert.True(context.NeedsResnapshot);
        Assert.Contains("capacity", context.ResnapshotReason);
        Assert.False(buffer.TryBuildBatch(4, 10, out _, out _));
    }

    [Fact]
    public void CatchUpBuffer_TimeoutAndRelease()
    {
        var buffer = new JoinCatchUpBuffer(timeoutSeconds: 10);
        buffer.BeginJoin(5, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 0, now: 0);
        var expired = buffer.Prune(now: 20);
        Assert.Contains(5, expired);
        buffer.TryGet(5, out var context);
        Assert.True(context.NeedsResnapshot);

        buffer.BeginJoin(6, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 0, now: 0);
        Assert.False(buffer.Ack(6, 10)); // 从未发送
        Assert.True(buffer.RecordOrdered(6, JoinCatchUpBuffer.EntryKind.Spawn, 10, 0, new byte[] { 1 }, 0));
        Assert.True(buffer.TryBuildBatch(6, 10, out _, out _));
        Assert.True(buffer.Ack(6, 10));
        buffer.Release(6);
        Assert.False(buffer.TryGet(6, out _));
        Assert.False(buffer.RecordOrdered(6, JoinCatchUpBuffer.EntryKind.Spawn, 11, 0, new byte[] { 1 }, 0));
    }

    [Fact]
    public void Validator_AcceptsConsistentCatchUp()
    {
        var expected = new SnapshotConsistencyValidator.Expectations { SnapshotId = Guid.NewGuid(), WorldEpoch = 1, RegistryGeneration = 2, Scene = "chapter1", BaseWorldRevision = 100, CurrentWorldRevision = 120 };
        var applied = new SnapshotConsistencyValidator.Applied
        {
            SnapshotId = expected.SnapshotId, SessionId = Guid.NewGuid(), WorldEpoch = 1, RegistryGeneration = 2, Scene = "chapter1",
            SnapshotWorldRevision = 100, AppliedWorldRevision = 120, LastWorldEventId = 9, BatchCount = 2,
            OrderedRevisions = new List<long> { 101, 103, 110 }, EventIds = new List<long> { 7, 8, 9 },
            SpawnedEntities = new List<ulong> { 1, 2 }, DespawnedEntities = new List<ulong> { 3 },
        };
        var result = new SnapshotConsistencyValidator().Validate(expected, applied);
        Assert.True(result.Ok);
        Assert.False(result.NeedsResync);
    }

    [Fact]
    public void Validator_RejectsMismatchesAndDuplicates()
    {
        var expected = new SnapshotConsistencyValidator.Expectations { SnapshotId = Guid.NewGuid(), WorldEpoch = 1, RegistryGeneration = 2, Scene = "chapter1", BaseWorldRevision = 100, CurrentWorldRevision = 120 };
        var applied = new SnapshotConsistencyValidator.Applied { SnapshotId = Guid.NewGuid(), WorldEpoch = 2, RegistryGeneration = 3, Scene = "chapter2", SnapshotWorldRevision = 99, AppliedWorldRevision = 130, OrderedRevisions = new List<long> { 105, 104 }, EventIds = new List<long> { 1, 1 }, SpawnedEntities = new List<ulong> { 5, 5 } };
        var result = new SnapshotConsistencyValidator().Validate(expected, applied);
        Assert.False(result.Ok);
        Assert.True(result.NeedsResync);
        Assert.Contains(result.Errors, e => e.Contains("snapshotId"));
        Assert.Contains(result.Errors, e => e.Contains("worldEpoch"));
        Assert.Contains(result.Errors, e => e.Contains("registryGeneration"));
        Assert.Contains(result.Errors, e => e.Contains("scene"));
        Assert.Contains(result.Errors, e => e.Contains("ahead"));
    }

    [Fact]
    public void CatchUpBuffer_HasPendingAbove_TracksCoverageWatermark()
    {
        var buffer = new JoinCatchUpBuffer();
        buffer.BeginJoin(9, Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0, 100, 0);
        buffer.RecordOrdered(9, JoinCatchUpBuffer.EntryKind.Spawn, 101, 0, new byte[] { 1 }, 0);
        buffer.RecordState(9, "entity:9", JoinCatchUpBuffer.EntryKind.EntityDelta, 102, new byte[] { 2 }, 0);
        Assert.True(buffer.HasPendingAbove(9, 100));
        Assert.True(buffer.HasPendingAbove(9, 101));
        Assert.False(buffer.HasPendingAbove(9, 102));
        buffer.Release(9);
        Assert.False(buffer.HasPendingAbove(9, 100));
    }

    [Fact]
    public void Codec_RoundtripsWatermarkBatchAppliedResync()
    {
        var snapshot = Guid.NewGuid();
        var session = Guid.NewGuid();
        var watermark = new SnapshotWatermark(snapshot, session, 2, 3, 1234, 5678, 90);
        var decodedWatermark = SnapshotCatchUpCodec.DecodeWatermark(SnapshotCatchUpCodec.EncodeWatermark(watermark));
        Assert.Equal(snapshot, decodedWatermark.SnapshotId);
        Assert.Equal(session, decodedWatermark.SessionId);
        Assert.Equal(2, decodedWatermark.WorldEpoch);
        Assert.Equal(5678, decodedWatermark.WorldRevision);

        var entries = new[] { new CatchUpEntryWire(CatchUpEntryKind.Spawn, 101, 0, new byte[] { 1, 2, 3 }), new CatchUpEntryWire(CatchUpEntryKind.EntityDelta, 102, 0, new byte[] { 9 }) };
        var batch = new SnapshotCatchUpBatch(snapshot, 2, 100, 102, entries, 3);
        var decodedBatch = SnapshotCatchUpCodec.DecodeBatch(SnapshotCatchUpCodec.EncodeBatch(batch));
        Assert.Equal(3, decodedBatch.BatchId);
        Assert.Equal(2, decodedBatch.Entries.Length);
        Assert.Equal(CatchUpEntryKind.Spawn, decodedBatch.Entries[0].Kind);
        Assert.Equal(101, decodedBatch.Entries[0].Revision);
        Assert.Equal(102, decodedBatch.ToWorldRevision);

        var applied = new SnapshotCatchUpApplied(snapshot, 2, 102, 55, 3);
        var decodedApplied = SnapshotCatchUpCodec.DecodeApplied(SnapshotCatchUpCodec.EncodeApplied(applied));
        Assert.Equal(102, decodedApplied.AppliedWorldRevision);
        Assert.Equal(3, decodedApplied.BatchCount);

        var resync = new SnapshotResyncRequest(snapshot, 2, 101, "gap");
        var decodedResync = SnapshotCatchUpCodec.DecodeResync(SnapshotCatchUpCodec.EncodeResync(resync));
        Assert.Equal(101, decodedResync.ExpectedWorldRevision);
        Assert.Equal("gap", decodedResync.Reason);
    }
}
