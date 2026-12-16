using System;
using System.Collections.Generic;
using System.IO;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;
using Type = DarkwoodMultiplayerFramework.Protocol.ProtocolMessageType;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class InteractionAuthorityTests
{
    [Fact]
    public void HostOnlyAcceptsClientTrafficAtTheRightStage()
    {
        foreach (var type in new[]{Type.EntityDelta,Type.SceneChange,Type.WorldEventFired,Type.PlayerHealth,Type.GuestProfile})
            Assert.False(HostMessagePolicy.Accepts(type,true,true));
        foreach (var type in new[]{Type.DropCommit,Type.ContainerStateReport,Type.InventoryTransactionCommit,Type.PickupCommit})
        {
            Assert.False(HostMessagePolicy.Accepts(type,false,true));
            Assert.False(HostMessagePolicy.Accepts(type,true,false));
            Assert.True(HostMessagePolicy.Accepts(type,true,true));
        }
        Assert.True(HostMessagePolicy.Accepts(Type.GuestProfileApplied,true,false));
        Assert.True(HostMessagePolicy.Accepts(Type.SnapshotCatchUpApplied,false,false));
        Assert.False(HostMessagePolicy.Accepts(Type.SaveTransferRequest,true,true));
    }

    [Fact]
    public void BatchValidatesAllVersionsBeforeMutatingAnything()
    {
        var id = new EntityId(1,true);
        var touched = 0;
        bool Commit(params (EntityId,uint,uint)[] bases) =>
            ContainerCommitBatch.TryApply(bases, _=>touched++, _=>touched++, ()=>touched++);
        Assert.False(Commit((id,1,1),(new EntityId(2,true),4,5)));
        Assert.False(Commit((id,1,1),(id,1,1)));
        Assert.False(Commit((id,uint.MaxValue,uint.MaxValue)));
        Assert.False(ContainerRevisionGate.TryAdvance(0,ulong.MaxValue,out _));
        Assert.Equal(0,touched);
        Assert.True(Commit((id,1,1),(new EntityId(1,false),1,1)));
        Assert.Equal(3,touched);
    }

    [Fact]
    public void ThrowingContainerRestoresItselfAndAllPriorSlotsBeforeOwnerCommit()
    {
        var order = new List<int>();
        var inputs = new[]{(new EntityId(1,true),1u,1u),(new EntityId(2,false),3u,3u)};
        Assert.Throws<AggregateException>(() => ContainerCommitBatch.TryApply(inputs,
            i=>{ order.Add(i+1); if(i==1) throw new InvalidOperationException(); },
            i=>order.Add(-(i+1)), ()=>order.Add(99)));
        Assert.Equal(new[]{1,2,-2,-1},order);
    }

    [Fact]
    public void QuickTransferCannotRemoveAnItemWithoutTheMatchingPlayerSnapshot()
    {
        var empty = Array.Empty<InventorySlotWire>();
        var bag = new[] { new InventorySlotWire("wood", 3, 1, 0, false) };
        var bar = new InventorySlotWire[3];
        var boxes = new[] { new ContainerMutation(42, true, 2, new InventorySlotWire[4]) };
        InventoryTransactionCommitMessage Transfer(InventorySlotWire[] backpack, InventorySlotWire[] hotbar) =>
            new InventoryTransactionCommitMessage(Guid.NewGuid(), 1, 5, backpack, hotbar, boxes);
        Assert.False(Transfer(empty, empty).CanCommit(4));
        Assert.False(Transfer(bag, empty).CanCommit(4));
        Assert.False(Transfer(empty, bar).CanCommit(4));
        var transfer = ReplicationProtocolCodec.DecodeInventoryTransactionCommit(
            ReplicationProtocolCodec.Encode(Transfer(bag, bar)));
        Assert.True(transfer.CanCommit(4));
        Assert.False(transfer.CanCommit(5));
        Assert.Equal(3, transfer.Backpack[0].Amount);
    }

    [Fact]
    public void InvalidNestedMutationCountFailsBeforeAllocation()
    {
        var tx = new InventoryTransactionCommitMessage(Guid.NewGuid(),1,1,Array.Empty<InventorySlotWire>(),
            Array.Empty<InventorySlotWire>(),Array.Empty<ContainerMutation>());
        var data = ReplicationProtocolCodec.Encode(tx);
        Array.Copy(BitConverter.GetBytes(50000),0,data,data.Length-4,4);
        Assert.Throws<InvalidDataException>(()=>ReplicationProtocolCodec.DecodeInventoryTransactionCommit(data));
    }
}
