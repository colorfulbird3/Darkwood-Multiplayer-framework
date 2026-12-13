using System;
using System.IO;
using System.Linq;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class WorldFlowTests
{
    private static WorldFlow Flow(long sequence, DreamCommand command = DreamCommand.None, bool paused = false)
        => new(3,sequence,"chapter1",paused,command,command == DreamCommand.None ? "" : "dream_01",
            command == DreamCommand.Exit ? "default" : "");

    [Fact]
    public void WorldFlowRoundTripRejectsTruncatedAndOldPeers()
    {
        var bytes = WorldFlowCodec.Encode(Flow(2,DreamCommand.Exit,true));
        var read = WorldFlowCodec.Decode(bytes);
        Assert.True(read.Paused);
        Assert.Equal("dream_01",read.Preset);
        Assert.Equal("default",read.Outcome);
        Assert.Equal(2,read.Sequence);
        Assert.Equal(3,read.Epoch);
        Assert.Equal("chapter1",read.Scene);
        Assert.Equal(DreamCommand.Exit,read.Command);
        Assert.Throws<EndOfStreamException>(()=>WorldFlowCodec.Decode(bytes.Take(bytes.Length-1).ToArray()));
        Assert.Throws<InvalidDataException>(()=>WorldFlowCodec.Decode(bytes.Concat(new byte[]{0}).ToArray()));
        Assert.Throws<InvalidDataException>(()=>WorldFlowCodec.Encode(new WorldFlow(1,1,"chapter2",false,DreamCommand.Enter,"","")));
        Assert.Throws<InvalidDataException>(()=>WorldFlowCodec.Encode(new WorldFlow(1,1,"Darkwood",false,DreamCommand.None,"","")));
        Assert.False(HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework,"game"),
            new ProtocolIdentity("0.8.9.12-pre.1","game")).Accepted);
        Assert.False(HostMessagePolicy.Accepts(ProtocolMessageType.WorldFlow,true,true));
    }

    [Fact]
    public void PauseAndResumeDoNotOvertakeDreamOrder()
    {
        var q = new WorldFlowQueue();
        Assert.True(q.Accept(Flow(1,DreamCommand.Enter),3,"chapter1"));
        Assert.True(q.Accept(Flow(2,paused:true),3,"chapter1"));
        Assert.True(q.Paused);
        Assert.False(q.Accept(Flow(1,DreamCommand.Enter),3,"chapter1"));
        Assert.True(q.Accept(Flow(3,DreamCommand.Exit),3,"chapter1"));
        Assert.False(q.Paused);
        Assert.Equal(2,q.Count);
        Assert.Throws<InvalidDataException>(()=>q.Complete(3));
        q.Complete(1);
        Assert.Equal(DreamCommand.Exit,q.Peek().Command);
        q.Complete(3);
        Assert.Equal(0,q.Count);
    }

    [Fact]
    public void NewChapterRequiresFreshSequenceAndMatchingGeneration()
    {
        var q = new WorldFlowQueue();
        Assert.Throws<InvalidDataException>(()=>q.Accept(Flow(1),4,"chapter1"));
        Assert.Throws<InvalidDataException>(()=>q.Accept(Flow(1),3,"chapter2"));
        Assert.Throws<InvalidDataException>(()=>q.Accept(Flow(2),3,"chapter1"));
        q.Accept(Flow(1,DreamCommand.Enter,true),3,"chapter1");
        q.Reset();
        Assert.Equal(0,q.Count);
        Assert.False(q.Paused);
        Assert.True(q.Accept(new WorldFlow(4,1,"chapter2",false,DreamCommand.None,"",""),4,"chapter2"));
    }

    [Fact]
    public void QueueOverflowNeverAdvancesSequence()
    {
        var q = new WorldFlowQueue();
        for (var i=1;i<=32;i++) q.Accept(Flow(i,DreamCommand.Enter),3,"chapter1");
        Assert.Throws<InvalidDataException>(()=>q.Accept(Flow(33,DreamCommand.Exit),3,"chapter1"));
        Assert.Equal(32,q.Sequence);
    }
}
