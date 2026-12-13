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
    public void InvalidNestedMutationCountFailsBeforeAllocation()
    {
        var tx = new InventoryTransactionCommitMessage(Guid.NewGuid(),1,1,Array.Empty<InventorySlotWire>(),
            Array.Empty<InventorySlotWire>(),Array.Empty<ContainerMutation>());
        var data = ReplicationProtocolCodec.Encode(tx);
        Array.Copy(BitConverter.GetBytes(50000),0,data,data.Length-4,4);
        Assert.Throws<InvalidDataException>(()=>ReplicationProtocolCodec.DecodeInventoryTransactionCommit(data));
    }
}
