using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;
using Kind = DarkwoodMultiplayerFramework.Core.JoinCatchUpBuffer.EntryKind;

namespace DarkwoodMultiplayerFramework.UnitTests;

/// <summary>使用生产主机/客户端状态机和实际编解码。模拟时钟、传输和 Unity 的应用回调。</summary>
public class CatchUpFaultInjectionTests
{
    private sealed class Join
    {
        public readonly JoinCatchUpBuffer Buffer;
        public readonly JoinCatchUpBuffer.Context Ctx;
        public readonly HostJoinCatchUp Host;
        public readonly ClientJoinCatchUp Client;
        public readonly List<CatchUpEntryWire> Applied = new();
        public Join(int peer = 1, JoinCatchUpBuffer? buffer = null, int epoch = 3, long baseline = 100)
        {
            Buffer = buffer ?? new JoinCatchUpBuffer();
            Ctx = Buffer.BeginJoin(peer, Guid.NewGuid(), Guid.NewGuid(), epoch, epoch, 15, baseline, 0);
            Host = new HostJoinCatchUp(Buffer, Ctx);
            Client = new ClientJoinCatchUp(Ctx.SnapshotId, epoch, baseline);
        }

        public byte[] SnapshotAck => ReplicationProtocolCodec.Encode(
            new WorldSnapshotApplied(Ctx.SnapshotId, "chapter1", "digest", 15, 3272));

        public byte[] Begin()
        {
            Assert.Equal(CatchUpResult.SendBatch, Host.SnapshotApplied(ReplicationProtocolCodec.DecodeWorldSnapshotApplied(SnapshotAck)));
            return SnapshotCatchUpCodec.EncodeBatch(Host.Pending);
        }

        public void Add(long rev, Kind kind = Kind.EntityDelta, byte[]? payload = null, long eventId = 0, double now = 1)
        {
            Assert.True(Buffer.RecordOrdered(Ctx.PeerId, kind, rev, eventId, payload ?? Delta(rev), now));
        }

        public SnapshotCatchUpApplied Apply(byte[]? batch = null) =>
            Client.Apply(SnapshotCatchUpCodec.DecodeBatch(batch ?? SnapshotCatchUpCodec.EncodeBatch(Host.Pending)), Applied.Add);

        public CatchUpResult Confirm(SnapshotCatchUpApplied applied) =>
            Host.CatchUpApplied(SnapshotCatchUpCodec.DecodeApplied(SnapshotCatchUpCodec.EncodeApplied(applied)));

        public void Finish()
        {
            Assert.Equal(CatchUpResult.ConfirmReady, Confirm(Apply()));
            Assert.Equal(JoinPhase.Live, Host.Phase);
            Assert.False(Buffer.TryGet(Ctx.PeerId, out _));
        }
    }

    private static byte[] Delta(long rev) => ReplicationProtocolCodec.Encode(new EntityDeltaMessage(
        "chapter1", rev, new[] { new EntityStateWire(10, true, 1, 2, 3, 4, 0, 0, 0, 1, 1, 0, 0, 0, "walk", 1, (ulong)rev) },
        Array.Empty<EntityStateWire>()));

    private static byte[] Inventory(ulong rev) => ReplicationProtocolCodec.Encode(
        new InventoryStateMessage(7, true, rev, new[] { new InventorySlotWire("item", (int)rev, 1, 0, false) }));

    private static List<byte[]> Inject(byte[] payload, FaultOptions options)
    {
        var wire = new FakeTransport();
        using var link = new FaultInjectingTransport(wire, options);
        link.Send(new ArraySegment<byte>(payload));
        return wire.Sent;
    }

    [Fact]
    public void Loading85Seconds_At15Hz_PagesAll1275Revisions()
    {
        var j = new Join();
        for (int i = 1; i <= 85 * 15; i++) j.Add(100 + i, now: i / 15.0);
        Assert.Empty(j.Buffer.Prune(85));
        j.Begin();
        foreach (var end in new long[] { 612, 1124 })
        {
            Assert.Equal(end, j.Host.Pending.ToWorldRevision);
            Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
            Assert.Equal(end, j.Host.Pending.BaseWorldRevision);
        }
        j.Finish();
        Assert.Equal(Enumerable.Range(101, 1275).Select(i => (long)i), j.Applied.Select(e => e.Revision));
        Assert.Equal(0, j.Ctx.BufferedBytes);
    }

    [Fact]
    public void Loading_EntityDelta_PreservesPayloadAcrossPage513()
    {
        var j = new Join();
        for (int i = 101; i <= 613; ++i) j.Add(i);
        j.Begin();
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
        Assert.Equal(613, Assert.Single(j.Host.Pending.Entries).Revision);
        j.Finish();
        Assert.Equal((ulong)613, ReplicationProtocolCodec.DecodeEntityDelta(j.Applied.Last().Payload).Entities.Single().Revision);
    }

    [Fact]
    public void Loading_InventoryOverwrite_InFlightKeepsNewestAndOrdersBothChannels()
    {
        var j = new Join();
        void Put(long revision) => Assert.True(j.Buffer.RecordState(1, "inventory:7", Kind.InventoryDelta, revision, Inventory((ulong)revision), 1));
        Put(101); Put(102); j.Add(103);
        var frozen = j.Begin();
        Put(104);
        Assert.Equal(frozen, j.Begin());
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
        j.Finish();
        Assert.Equal(new long[] { 102, 103, 104 }, j.Applied.Select(e => e.Revision));
        Assert.Equal((ulong)104, ReplicationProtocolCodec.DecodeInventoryState(j.Applied.Last().Payload).Revision);
    }

    [Fact]
    public void Loading_SpawnThenDespawn_ReplaysExactlyOnce()
    {
        var j = new Join();
        j.Add(101, Kind.Spawn, ReplicationProtocolCodec.Encode(new RuntimeEntitySpawnMessage(
            34, RuntimeEntityKind.DroppedItem, "Items/DroppedItem", "chapter1", 0, 0, 0, 0, 0, 0, 1, Inventory(1), 15)));
        j.Add(102, Kind.Despawn, ReplicationProtocolCodec.Encode(new RuntimeEntityDespawnMessage(34, 16, RuntimeEntityDespawnReason.Collected)));
        j.Begin();
        var ack = j.Apply();
        j.Apply();
        Assert.Equal(CatchUpResult.ConfirmReady, j.Confirm(ack));
        Assert.Collection(j.Applied,
            e => Assert.Equal(34UL, ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(e.Payload).RuntimeEntityId),
            e => Assert.Equal(34UL, ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(e.Payload).RuntimeEntityId));
    }

    [Fact]
    public void DuplicateBatch_RepliesAgain_ButReadyOnlyOnce()
    {
        var j = new Join();
        j.Add(101);
        var copies = Inject(j.Begin(), new FaultOptions { DuplicateEveryN = 1 });
        Assert.Equal(2, copies.Count);
        var a = j.Apply(copies[0]);
        var b = j.Apply(copies[1]);
        Assert.Equal(CatchUpResult.ConfirmReady, j.Confirm(a));
        Assert.Equal(CatchUpResult.Ignore, j.Confirm(b));
        Assert.Single(j.Applied);
    }

    [Fact]
    public void ReorderedBatch_NeverAppliesBeyondGap()
    {
        var j = new Join();
        j.Add(101); j.Begin(); j.Add(102);
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
        var late = new ClientJoinCatchUp(j.Ctx.SnapshotId, 3, 100);
        Assert.Throws<InvalidDataException>(() => late.Apply(j.Host.Pending, _ => throw new Exception("must not apply")));
        Assert.True(late.Failed);
        Assert.Equal(100, late.AppliedRevision);
        Assert.Equal(JoinPhase.CatchingUp, j.Host.Phase);
    }

    [Fact]
    public void DroppedBatch_SnapshotAckRetryReplaysIdenticalBytes()
    {
        var j = new Join();
        j.Add(101);
        var bytes = j.Begin();
        Assert.Empty(Inject(bytes, new FaultOptions { DropEveryN = 1 }));
        j.Add(102);
        Assert.Equal(bytes, j.Begin());
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
        j.Finish();
        Assert.Equal(2, j.Applied.Count);
    }

    [Fact]
    public void DroppedSnapshotApplied_NoEarlyReadyThenRetry()
    {
        var j = new Join();
        Assert.Empty(Inject(j.SnapshotAck, new FaultOptions { DropEveryN = 1 }));
        Assert.Equal(JoinPhase.Snapshotting, j.Host.Phase);
        Assert.Throws<InvalidDataException>(() => j.Confirm(new SnapshotCatchUpApplied(j.Ctx.SnapshotId, 3, 100, 0, 1)));
        j.Begin();
        j.Finish();
        Assert.Equal(100, j.Client.AppliedRevision);
    }

    [Fact]
    public void DroppedBatchAck_RetransmissionDoesNotRepeatApplication()
    {
        var j = new Join();
        j.Add(101); j.Begin();
        Assert.Empty(Inject(SnapshotCatchUpCodec.EncodeApplied(j.Apply()), new FaultOptions { DropEveryN = 1 }));
        Assert.Equal(JoinPhase.CatchingUp, j.Host.Phase);
        Assert.Equal(CatchUpResult.ConfirmReady, j.Confirm(j.Apply(j.Begin())));
        Assert.Single(j.Applied);
    }

    [Fact]
    public void Overflow_RequiresResnapshotEvenWhenWaitingForAck()
    {
        var j = new Join();
        j.Begin();
        for (int i = 1; i <= JoinCatchUpBuffer.DefaultMaxOrderedEntries; ++i) j.Add(100 + i);
        Assert.False(j.Buffer.RecordOrdered(1, Kind.Spawn, 5000, 0, new byte[] { 1 }, 1));
        Assert.Throws<InvalidDataException>(() => j.Confirm(j.Apply()));
        Assert.Throws<InvalidDataException>(() => j.Begin());
        Assert.Contains(1, j.Buffer.Prune(2));
        Assert.True(j.Ctx.NeedsResnapshot);
    }

    [Fact]
    public void Disconnect_ReleasesAndRejectsLateAck()
    {
        var j = new Join();
        j.Begin();
        var ack = j.Apply();
        using var link = new FaultInjectingTransport(new FakeTransport(), new FaultOptions { DisconnectAfterMessages = 1 });
        link.Disconnected += () => j.Buffer.Release(1);
        link.Send(new ArraySegment<byte>(SnapshotCatchUpCodec.EncodeApplied(ack)));
        Assert.Equal(0, j.Buffer.Count);
        Assert.Throws<InvalidDataException>(() => j.Confirm(ack));
    }

    [Fact]
    public void NewEpoch_RejectsOldBatchAndOldAcknowledgement()
    {
        var j = new Join();
        j.Add(101); j.Begin();
        var old = j.Host.Pending;
        var ack = j.Apply();
        var next = new Join(buffer: j.Buffer, epoch: 4, baseline: 1);
        next.Begin();
        Assert.True(j.Ctx.Released);
        Assert.Throws<InvalidDataException>(() => next.Confirm(new SnapshotCatchUpApplied(next.Ctx.SnapshotId, 3, 1, 0, 1)));
        Assert.Throws<InvalidDataException>(() => j.Confirm(ack));
        Assert.Throws<InvalidDataException>(() => next.Client.Apply(
            new SnapshotCatchUpBatch(next.Ctx.SnapshotId, old.WorldEpoch, 1, 1, Array.Empty<CatchUpEntryWire>(), 1), _ => { }));
    }

    [Fact]
    public void AckRacingNewDelta_FastForwardAndOldAckCannotOpenReady()
    {
        var j = new Join();
        j.Add(101); j.Begin();
        var first = j.Apply();
        j.Add(102);
        Assert.Throws<InvalidDataException>(() => j.Confirm(new SnapshotCatchUpApplied(j.Ctx.SnapshotId, 3, 102, 0, 1)));
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(first));
        Assert.Equal(CatchUpResult.Ignore, j.Confirm(first));
        Assert.Equal(JoinPhase.CatchingUp, j.Host.Phase);
        j.Finish();
        Assert.Equal(102, j.Client.AppliedRevision);
    }

    [Fact]
    public void ConcurrentPeers_IndependentWatermarksAndRelease()
    {
        var a = new Join();
        a.Add(101);
        var b = new Join(2, a.Buffer, baseline: 103);
        a.Add(104); b.Add(104);
        a.Begin(); b.Begin();
        b.Finish();
        Assert.Equal(1, a.Buffer.Count);
        a.Add(105);
        Assert.Equal(CatchUpResult.SendBatch, a.Confirm(a.Apply()));
        a.Finish();
        Assert.Single(b.Applied);
        Assert.Equal(new long[] { 101, 104, 105 }, a.Applied.Select(e => e.Revision));
    }

    [Fact]
    public void ExistingReadyPeer_RemainsLiveWhenAnotherOverflowsOrTimesOut()
    {
        var live = new Join();
        var initial = live.Begin(); live.Finish();
        var pending = new Join(2, live.Buffer);
        pending.Begin();
        Assert.False(live.Buffer.RecordOrdered(1, Kind.EntityDelta, 110, 0, Delta(110), 2));
        pending.Add(110);
        Assert.Equal(new[] { 2 }, live.Buffer.Prune(301));
        Assert.Throws<InvalidDataException>(() => pending.Confirm(pending.Apply()));
        Assert.Equal(JoinPhase.Live, live.Host.Phase);
        Assert.Equal(CatchUpResult.Ignore, live.Confirm(live.Apply(initial)));
    }

    [Fact]
    public void RebuildSnapshot_SameEpochOldIdsCannotConsumeNewContext()
    {
        var first = new Join();
        first.Begin();
        var old = first.Apply();
        var fresh = new Join(buffer: first.Buffer);
        fresh.Begin();
        Assert.NotEqual(first.Ctx.SnapshotId, fresh.Ctx.SnapshotId);
        Assert.Throws<InvalidDataException>(() => fresh.Confirm(old));
        Assert.Throws<InvalidDataException>(() => first.Confirm(old));
        fresh.Finish();
    }

    [Fact]
    public void StoryAndBothFlags_PreserveOrderAcrossRetryAndVerifyEventId()
    {
        var j = new Join();
        j.Add(101, Kind.Flag, ReplicationProtocolCodec.Encode(new FlagBoolChangedMessage("flag", true)), 101);
        j.Add(102, Kind.FlagInt, ReplicationProtocolCodec.Encode(new FlagIntChangedMessage("count", 4)), 102);
        j.Add(103, Kind.WorldEvent, ReplicationProtocolCodec.Encode(new WorldEventFiredMessage("event", "", 16)), 103);
        var bytes = j.Begin();
        var ack = j.Apply(bytes);
        j.Apply(bytes);
        Assert.Equal(103, ack.LastWorldEventId);
        Assert.Throws<InvalidDataException>(() => j.Confirm(new SnapshotCatchUpApplied(j.Ctx.SnapshotId, 3, 103, 102, 1)));
        Assert.Equal(CatchUpResult.ConfirmReady, j.Confirm(ack));
        Assert.Collection(j.Applied,
            e => Assert.True(ReplicationProtocolCodec.DecodeFlagBoolChanged(e.Payload).Value),
            e => Assert.Equal(4, ReplicationProtocolCodec.DecodeFlagIntChanged(e.Payload).Value),
            e => Assert.Equal("event", ReplicationProtocolCodec.DecodeWorldEventFired(e.Payload).EventName));
    }

    [Fact]
    public void ApplyException_NeverAcknowledgesPartiallyAppliedBatch()
    {
        var j = new Join();
        j.Add(101); j.Add(102); j.Begin();
        Assert.Throws<InvalidOperationException>(() => j.Client.Apply(j.Host.Pending, entry =>
        {
            if (entry.Revision == 102) throw new InvalidOperationException("missing inventory");
        }));
        Assert.True(j.Client.Failed);
        Assert.Equal(100, j.Client.AppliedRevision);
        Assert.Throws<InvalidDataException>(() => j.Apply());
        Assert.Equal(JoinPhase.CatchingUp, j.Host.Phase);
    }

    [Fact]
    public void ByteLimit_SplitsBeforeTransportLimit_AndFailsOversizedEntry()
    {
        var j = new Join();
        for (int i = 1; i <= 4; i++) j.Add(100 + i, payload: new byte[CatchUpLimits.MaxPayloadBytes]);
        var bytes = j.Begin();
        Assert.True(bytes.Length + ProtocolEnvelope.HeaderSize < 256 * 1024);
        Assert.Equal(3, j.Host.Pending.Entries.Length);
        Assert.Equal(CatchUpResult.SendBatch, j.Confirm(j.Apply()));
        j.Finish();
        Assert.Equal(4, j.Applied.Count);
        var large = new Join();
        large.Add(101, payload: new byte[CatchUpLimits.MaxPayloadBytes + 1]);
        Assert.Throws<InvalidDataException>(() => large.Begin());
        Assert.True(large.Ctx.NeedsResnapshot);
    }

    [Fact]
    public void CoalescedOverwriteCannotExceedByteBudget()
    {
        var j = new Join(buffer: new JoinCatchUpBuffer(16, 16, 65536, 10));
        j.Add(101);
        Assert.True(j.Buffer.RecordState(1, "a", Kind.InventoryDelta, 102, Inventory(2), 1));
        Assert.False(j.Buffer.RecordState(1, "a", Kind.InventoryDelta, 103, new byte[65536], 2));
        Assert.Throws<InvalidDataException>(() => j.Begin());
    }

    [Fact]
    public void MalformedBatchAndAck_RejectTruncationOrderCountAndTrailingBytes()
    {
        var j = new Join();
        j.Add(101); j.Add(102);
        var valid = j.Begin();
        Assert.Throws<EndOfStreamException>(() => SnapshotCatchUpCodec.DecodeBatch(valid[..^1]));
        Assert.Throws<InvalidDataException>(() => SnapshotCatchUpCodec.DecodeBatch(valid.Append((byte)1).ToArray()));
        var reversed = j.Host.Pending.Entries.Reverse().ToArray();
        Assert.Throws<InvalidDataException>(() => SnapshotCatchUpCodec.EncodeBatch(new SnapshotCatchUpBatch(
            j.Ctx.SnapshotId, 3, 100, 102, reversed, 1)));
        var ack = SnapshotCatchUpCodec.EncodeApplied(j.Apply());
        Assert.Throws<InvalidDataException>(() => SnapshotCatchUpCodec.DecodeApplied(ack.Append((byte)1).ToArray()));
        Array.Clear(ack, ack.Length - 4, 4);
        Assert.Throws<InvalidDataException>(() => SnapshotCatchUpCodec.DecodeApplied(ack));
        Array.Clear(valid, CatchUpLimits.BatchHeaderBytes - 8, 4);
        Assert.Throws<InvalidDataException>(() => SnapshotCatchUpCodec.DecodeBatch(valid));
    }

    [Fact]
    public void ManifestWatermarkRoundTrip_RejectsLegacyAndWrongVersion()
    {
        var msg = new WorldSnapshotManifest(Guid.NewGuid(), 16, 1, new byte[32], "chapter1", "digest", 50, 1234);
        var wire = ReplicationProtocolCodec.Encode(msg);
        var decoded = ReplicationProtocolCodec.DecodeWorldSnapshotManifest(wire);
        Assert.Equal(msg.SnapshotId, decoded.SnapshotId);
        Assert.Equal(1234, decoded.WorldRevision);
        Assert.Throws<EndOfStreamException>(() => ReplicationProtocolCodec.DecodeWorldSnapshotManifest(wire[..^8]));
        Array.Clear(wire, wire.Length - 8, 8);
        Assert.Throws<InvalidDataException>(() => ReplicationProtocolCodec.DecodeWorldSnapshotManifest(wire));
        var check = HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework, "1.4"),
            new ProtocolIdentity("0.8.9.9-pre.1", "1.4"));
        Assert.False(check.Accepted);
        Assert.Equal("INCOMPATIBLE_FRAMEWORK_VERSION", check.ErrorCode);
    }
}
