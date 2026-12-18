using System;
using System.IO;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class DraggedItemTests
{
    private static byte[] Packet(DraggedItemPose? drag) => ReplicationProtocolCodec.Encode(
        new PlayerPoseMessage(1, 2, "chapter1", -74840, 16, -80400, 0, 0, 0, 1, 100, 0, "Pushing", 3, "", 0, drag));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PoseCarriesHeldAndFinalPositions(bool persistent, bool release)
    {
        var drag = new DraggedItemPose(81, persistent, -74842, -80409, 347.4f, release);
        var bytes = Packet(drag);
        Assert.Equal(drag, ReplicationProtocolCodec.DecodePlayerPose(bytes).Drag);
        Assert.Null(ReplicationProtocolCodec.DecodePlayerPose(Packet(null)).Drag);
        Assert.Throws<EndOfStreamException>(() => ReplicationProtocolCodec.DecodePlayerPose(bytes[..^1]));
        Assert.Throws<InvalidDataException>(() => ReplicationProtocolCodec.DecodePlayerPose(bytes.Append((byte)0).ToArray()));
        bytes[Packet(null).Length - 1] = 3;
        Assert.Throws<InvalidDataException>(() => ReplicationProtocolCodec.DecodePlayerPose(bytes));
    }

    [Fact]
    public void InvalidDragCannotMoveDistantOrUnboundFurniture()
    {
        var drag = new DraggedItemPose(1, true, 50, 20, 0, false);
        Assert.True(drag.InReach(0, 0, 51, 22));
        Assert.False(drag.InReach(900, 0, 50, 20));
        Assert.False(drag.InReach(0, 0, 50, 900));
        Assert.False(drag.InReach(float.NaN, 0, 50, 20));
        Assert.Throws<InvalidDataException>(() => Packet(new DraggedItemPose(0,true,1,1,0,false)));
        Assert.Throws<InvalidDataException>(() => Packet(new DraggedItemPose(1,true,float.NaN,1,0,false)));
        var bytes = Packet(drag);
        BitConverter.GetBytes(float.PositiveInfinity).CopyTo(bytes, bytes.Length - 4);
        Assert.Throws<InvalidDataException>(() => ReplicationProtocolCodec.DecodePlayerPose(bytes));
    }

    [Fact]
    public void OldPre3WithoutDragFieldCannotJoin()
    {
        Assert.False(HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework, "game"),
            new ProtocolIdentity("0.8.9.17-pre3", "game")).Accepted);
    }
}
