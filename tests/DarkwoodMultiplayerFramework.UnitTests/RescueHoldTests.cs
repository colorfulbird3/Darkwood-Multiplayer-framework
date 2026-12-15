using System;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class RescueHoldTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void ContinuousHoldCompletesAtSevenSeconds(int rescuer, int target)
    {
        var hold = new RescueHold(rescuer, target, 100f);
        Assert.Equal(0f, hold.Progress(100));
        for (int i = 1; i <= 70; i++)
        {
            float now = 100f + i / 10f;
            Assert.True(hold.Pulse(rescuer, now));
            if (i == 35) Assert.Equal(0.5f, hold.Progress(now));
            if (i < 70) Assert.True(hold.Progress(now) < 1f);
        }
        Assert.Equal(1f, hold.Progress(107));
        Assert.Equal(1f, hold.Progress(107.1f));
    }

    [Fact]
    public void OneRequestOrAnotherPlayersPulseCannotCompleteRescue()
    {
        var hold = new RescueHold(1, 0, 2f);
        Assert.False(hold.Pulse(2, 2.7f));
        Assert.False(hold.IsHeld(3f));
        Assert.False(hold.Pulse(1, 3f));
        Assert.Equal(0f, hold.Progress(9f));
        Assert.Equal(0f, new RescueHold(1, 0, 9f).Progress(9f));
    }

    [Fact]
    public void RescueRejectsSelfAndInvalidPeer()
    {
        Assert.Throws<ArgumentException>(() => new RescueHold(1, 1, 0));
        Assert.Throws<ArgumentException>(() => new RescueHold(-1, 0, 0));
        Assert.Throws<ArgumentException>(() => new RescueHold(0, -1, 0));
    }

    [Fact]
    public void ReachUsesPlanarDistanceAndIncludesBoundary()
    {
        Assert.True(RescueHold.InRange(72, 96));
        Assert.False(RescueHold.InRange(72, 97));
        Assert.False(RescueHold.InRange(float.NaN, 0));
        Assert.False(RescueHold.InRange(0, float.PositiveInfinity));
    }

    [Theory]
    [InlineData(100, 10)]
    [InlineData(135, 13.5f)]
    [InlineData(250, 25)]
    public void ReviveUsesOneTenthOfTargetHealthLimit(float maxHealth, float expected)
        => Assert.Equal(expected, RescueHold.RevivedValue(maxHealth));

    [Fact]
    public void RejectsInvalidRescuePackets()
    {
        var invalid = new byte[] { 1, 0, 0, 0, 2 };
        Assert.Throws<System.IO.InvalidDataException>(() => ReplicationProtocolCodec.DecodeRescueRequest(invalid));
        foreach (var msg in new[]
        {
            new RescueProgressMessage(0, 1, float.NaN, true),
            new RescueProgressMessage(0, 1, 1.1f, true),
            new RescueProgressMessage(1, 1, 0f, true),
            new RescueProgressMessage(2, 1, 0.4f, false)
        })
            Assert.Throws<System.IO.InvalidDataException>(() => ReplicationProtocolCodec.DecodeRescueProgress(ReplicationProtocolCodec.Encode(msg)));
    }

    [Fact]
    public void HoldCancelAndProgressKeepExistingWireFormat()
    {
        foreach (var cancel in new[] { false, true })
        {
            var data = ReplicationProtocolCodec.Encode(new RescueRequestMessage(3, cancel));
            Assert.Equal(5, data.Length);
            var msg = ReplicationProtocolCodec.DecodeRescueRequest(data);
            Assert.Equal(3, msg.PlayerId);
            Assert.Equal(cancel, msg.Cancel);
        }
        foreach (var fraction in new[] { 0f, 0.5f, 1f })
        {
            var bytes = ReplicationProtocolCodec.Encode(new RescueProgressMessage(0, 3, fraction, fraction < 1f));
            var msg = ReplicationProtocolCodec.DecodeRescueProgress(bytes);
            Assert.Equal(0, msg.TargetId);
            Assert.Equal(3, msg.RescuerId);
            Assert.Equal(fraction, msg.Progress);
            Assert.Equal(fraction < 1f, msg.Active);
        }
    }
}
