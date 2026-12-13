using System;
using System.IO;
using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Core;
using Xunit;
using Kind = DarkwoodMultiplayerFramework.Core.JoinCatchUpBuffer.EntryKind;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class SaveJoinWindowTests
{
    [Fact]
    public void SlowAndFastPeersOnlyReplayChangesAfterTheirOwnSave()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var slow = new SaveJoinWindow(first,3,0);
        var payload = new byte[]{11};
        Assert.True(slow.Append(Kind.FlagInt,payload,1));
        payload[0] = 12;
        var fast = new SaveJoinWindow(second,3,2);
        Assert.True(slow.Append(Kind.WorldEvent,payload,3));
        Assert.True(fast.Append(Kind.WorldEvent,payload,3));
        fast.Acknowledge(second);
        Assert.Equal(1,fast.Replay(3,4,(_,bytes) => Assert.Equal(12,bytes[0])));
        slow.Acknowledge(first);
        var events = new List<int>();
        Assert.Equal(2,slow.Replay(3,85,(_,bytes) => events.Add(bytes[0])));
        Assert.Equal(new[]{11,12},events);
        Assert.Throws<InvalidDataException>(() => slow.Replay(3,86,(_,_)=>{}));
    }

    [Fact]
    public void MissingAckWrongTransferEpochAndTimeoutFailClosed()
    {
        var id = Guid.NewGuid();
        var window = new SaveJoinWindow(id,1,1);
        Assert.Throws<InvalidDataException>(() => window.Acknowledge(Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => window.Replay(1,2,(_,_)=>{}));
        window.Acknowledge(id);
        Assert.Throws<InvalidDataException>(() => window.Replay(2,2,(_,_)=>{}));
        Assert.Throws<InvalidDataException>(() => window.Replay(1,301,(_,_)=>{}));
    }

    [Fact]
    public void OverflowInvalidatesWindowAndEntitiesAreNeverReplayedHere()
    {
        var id = Guid.NewGuid();
        var window = new SaveJoinWindow(id,1,1);
        window.Acknowledge(id);
        Assert.Throws<ArgumentException>(() => window.Append(Kind.EntityDelta,new byte[1],2));
        Assert.False(window.Append(Kind.Flag,new byte[65537],2));
        Assert.Throws<InvalidDataException>(() => window.Replay(1,3,(_,_)=>{}));
    }
}
