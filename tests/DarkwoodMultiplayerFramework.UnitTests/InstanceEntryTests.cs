using System;
using System.IO;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class InstanceEntryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    public void StoryFailureOverridesPassesAndClearsForRetry(int failed)
    {
        var s = new StoryAttempt();
        var guests = Enumerable.Range(1,7).ToArray();
        for (int i=0; i<=7; i++) if (i!=failed) s.Report(i,false);
        Assert.False(s.CanResolve(guests));
        s.Report(failed,true);
        s.Report(failed,false);
        Assert.True(s.CanResolve(guests));
        Assert.True(s.Failed);
        s.Reset();
        Assert.False(s.Active);
        foreach (var id in guests) s.Report(id,false);
        Assert.False(s.CanResolve(guests));
        s.Report(0,false);
        Assert.True(s.CanResolve(guests));
        Assert.False(s.Failed);
        s.Remove(1);
        Assert.False(s.CanResolve(guests));
        Assert.Equal("dream_doctor_01",InstanceEntry.StoryStart("dream_doctor_02"));
        Assert.Equal("dream_oneChance_01_2",InstanceEntry.StoryStart("dream_oneChance_01_2"));
        Assert.Equal("",InstanceEntry.StoryStart("dream_home"));
    }

    [Theory]
    [InlineData("dream_doctor_01")]
    [InlineData("dream_doctor_02")]
    [InlineData("dream_oneChance_01_2")]
    public void StoryDreamSharedTrigger(string name)
    {
        foreach (var first in new[] {0, 1})
        foreach (var prefix in new[] {"movie:", "dream:"})
        {
            var g = new InstanceEntry();
            Assert.True(g.Vote(1, first, prefix + name, name));
            Assert.False(g.Vote(1, 1-first, "outside:" + name, name));
            Assert.False(g.Vote(1, 1-first, "dream:other", "other"));
            Assert.False(g.CanEnter(new[]{1}));
            Assert.True(g.Vote(1, 1-first, (prefix == "movie:" ? "dream:" : "movie:") + name, name));
            Assert.Equal(prefix + name, g.Entrance);
            Assert.True(g.CanEnter(new[]{1}));
            Assert.False(g.CanEnter(new[]{1,2}));
            for (int i=2; i<=7; i++) Assert.True(g.Vote(1, i, "dream:" + name, name));
            Assert.True(g.CanEnter(Enumerable.Range(1,7).ToArray()));
            g.Clear();
            Assert.False(g.Vote(1, first, prefix + name, name));
        }
    }
    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    public void BothSidesMustVoteAtTheSameEntrance(int first, int second)
    {
        var gate = new InstanceEntry();
        var guests = new[] {4};
        Assert.True(gate.Vote(1, first, "dream:acid", "acid"));
        Assert.False(gate.Vote(1, first, "dream:acid", "acid"));
        Assert.False(gate.Vote(1, second, "outside:acid", "acid"));
        Assert.False(gate.Vote(1, second, "dream:acid", "other"));
        Assert.False(gate.CanEnter(guests));
        Assert.Equal(1, gate.Count);
        Assert.True(gate.Vote(1, second, "dream:acid", "acid"));
        Assert.True(gate.CanEnter(guests));
        gate.Clear();
        Assert.False(gate.Vote(1, first, "dream:acid", "acid"));
        Assert.Equal(0, gate.Count);
    }

    [Fact]
    public void LoadingGuestCountsBeforeCatchUpAndMustVoteAfterwards()
    {
        var gate = new InstanceEntry();
        gate.Vote(1, 0, "outside:well", "well");
        Assert.False(gate.CanEnter(Array.Empty<int>(), 1));
        gate.Vote(1, 2, "outside:well", "well");
        Assert.True(gate.CanEnter(new[] {2}, 1));
        Assert.False(gate.CanEnter(new[] {2}, 2));
        Assert.False(gate.CanEnter(new[] {2,3}, 2));
        gate.Vote(1, 3, "outside:well", "well");
        Assert.True(gate.CanEnter(new[] {2,3}, 2));
        gate.Clear();
        Assert.False(gate.CanEnter(new[] {2}, 1));
    }

    [Fact]
    public void NewArrivalAndReplacementCannotInheritVotes()
    {
        var gate = new InstanceEntry();
        foreach (var id in new[] {0,1,2}) gate.Vote(gate.Round,id,"outside:well","well");
        Assert.True(gate.CanEnter(new[] {1,2}));
        Assert.False(gate.CanEnter(new[] {1,2,3}));
        Assert.False(gate.CanEnter(new[] {1,3}));
        Assert.False(gate.CanEnter(Array.Empty<int>()));
        gate.Clear();
        Assert.False(gate.CanEnter(new[] {1,2}));
        Assert.False(gate.Waiting);
    }

    [Theory]
    [InlineData("random", "dream_acid")]
    [InlineData("dream_bunker_underground_01", "dream_bunker_underground_01")]
    public void CancelledVoteDoesNotSpendTheLevelTwice(string earned, string selected)
    {
        var pending = new PendingStoveDream();
        var gate = new InstanceEntry();
        pending.Remember("stove:1:2", earned);
        gate.Vote(1, 0, "stove:1:2", earned);
        gate.Clear();
        Assert.Equal("", pending.Retry("stove:3:4"));
        pending.Entered("dream:other", selected);
        Assert.Equal(earned, pending.Retry("stove:1:2"));
        Assert.True(gate.Vote(2, 0, "stove:1:2", pending.Retry("stove:1:2")));
        Assert.False(gate.CanEnter(new[] {1}));
        Assert.True(gate.Vote(2, 1, "stove:1:2", ""));
        Assert.True(gate.CanEnter(new[] {1}));
        pending.Entered("stove:1:2", selected);
        Assert.Equal("", pending.Retry("stove:1:2"));
    }

    [Fact]
    public void CookingDoesNotLockOtherEntrancesOrCarryOverVotes()
    {
        var gate = new InstanceEntry();
        gate.Vote(1, 0, "stove:1:2", "");
        Assert.True(gate.Vote(1, 1, "outside:well", "well"));
        Assert.Equal(1, gate.Count);
        Assert.False(gate.CanEnter(new[] {1}));
        Assert.False(gate.Vote(1, 0, "stove:1:2", ""));
        Assert.True(gate.Vote(1, 0, "outside:well", "well"));
        Assert.True(gate.CanEnter(new[] {1}));
    }

    [Fact]
    public void OvenNeedsAnEarnedDreamAndDoesNotChargeTeammates()
    {
        var gate = new InstanceEntry();
        Assert.True(gate.Vote(1,0,"stove:12:-2",""));
        Assert.False(gate.Vote(1,1,"stove:12:2",""));
        Assert.True(gate.Vote(1,1,"stove:12:-2",""));
        Assert.False(gate.CanEnter(new[]{1}));
        Assert.True(gate.Vote(1,1,"stove:12:-2","random"));
        Assert.Equal(2, gate.Count);
        Assert.True(gate.CanEnter(new[]{1}));
        Assert.False(gate.Vote(1,0,"stove:12:-2","another"));
        Assert.Equal("random",gate.Destination);
    }

    [Theory]
    [InlineData(InstanceOp.Vote, "dream:acid","acid",0,0)]
    [InlineData(InstanceOp.Waiting,"stove:1:-2","",1,2)]
    [InlineData(InstanceOp.Enter,"stove:1:-2","dream_bunker_underground_01",2,2)]
    [InlineData(InstanceOp.Reset,"","",0,0)]
    [InlineData(InstanceOp.Loaded,"loaded","outside_well_underground_01",0,0)]
    [InlineData(InstanceOp.Restored,"restored","",0,0)]
    public void WireRoundTrip(InstanceOp op,string entrance,string target,int count,int total)
    {
        var sent = new InstanceMessage(op,2,7,entrance,target,count,total);
        var bytes = sent.Encode();
        Assert.Equal(sent,InstanceMessage.Decode(bytes));
        Assert.Throws<InvalidDataException>(() => InstanceMessage.Decode(bytes.Concat(new byte[]{0}).ToArray()));
        bytes[0] = 255;
        Assert.Throws<InvalidDataException>(() => InstanceMessage.Decode(bytes));
    }

    [Fact]
    public void HostAcceptsOnlyLiveVotesAndIssuesTheStart()
    {
        Assert.False(HostMessagePolicy.Accepts(ProtocolMessageType.InstanceState,true,true));
        Assert.False(HostMessagePolicy.Accepts(ProtocolMessageType.InstanceVote,false,true));
        Assert.True(HostMessagePolicy.Accepts(ProtocolMessageType.InstanceVote,true,true));
        foreach (var m in new[]
        {
            new InstanceMessage(InstanceOp.Vote,1,1,"stove:1","",1,1),
            new InstanceMessage(InstanceOp.Enter,1,1,"dream:x","x",1,2),
            new InstanceMessage(InstanceOp.Waiting,1,1,"dream:x","x",3,2),
            new InstanceMessage(InstanceOp.Enter,1,1,"dream:x","",2,2),
            new InstanceMessage(InstanceOp.Vote,1,1,"../other","x"),
            new InstanceMessage(InstanceOp.Restored,1,1,"loaded","x"),
            new InstanceMessage(InstanceOp.Loaded,1,1,"loaded",""),
            new InstanceMessage(InstanceOp.Vote,0,1,"dream:x","x")
        }) Assert.Throws<InvalidDataException>(()=>m.Encode());
    }
}
