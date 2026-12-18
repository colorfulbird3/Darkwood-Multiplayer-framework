using DarkwoodMultiplayerFramework.Core;
using Xunit;
using Seen = DarkwoodMultiplayerFramework.Core.GuestObservation;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class GuestPerceptionTests
{
    [Fact]
    public void VisibleGuestCompetesWithTheHostByDistance()
    {
        Assert.True(GuestPerception.PreferGuest(80 * 80, 350 * 350, true, false));
        Assert.False(GuestPerception.PreferGuest(300 * 300, 60 * 60, true, false));
        Assert.False(GuestPerception.PreferGuest(25, 25, true, false));
        Assert.True(GuestPerception.PreferGuest(25, 16, true, true));
        Assert.True(GuestPerception.PreferGuest(25, 16, false, false));
        Assert.False(GuestPerception.PreferGuest(float.PositiveInfinity, 16, false, false));
    }

    [Fact]
    public void SwingNeedsFreshVisibleOverlapAndOnlyHitsOnce()
    {
        Assert.True(GuestPerception.CanMeleeHit(true,true,false,false,false,.1f));
        Assert.False(GuestPerception.CanMeleeHit(false,true,false,false,false,.1f));
        Assert.False(GuestPerception.CanMeleeHit(true,false,false,false,false,.1f));
        Assert.False(GuestPerception.CanMeleeHit(true,true,true,false,false,.1f));
        Assert.False(GuestPerception.CanMeleeHit(true,true,false,true,false,.1f));
        Assert.False(GuestPerception.CanMeleeHit(true,true,false,false,true,.1f));
        Assert.False(GuestPerception.CanMeleeHit(true,true,false,false,false,1.6f));
    }
    [Theory]
    [InlineData(100,true,false,false,1,Seen.Visible)]
    [InlineData(110,true,false,false,1,Seen.None)]
    [InlineData(1,false,false,false,1,Seen.None)]
    [InlineData(1,false,true,false,1,Seen.Footsteps)]
    [InlineData(1,true,true,true,1,Seen.None)]
    [InlineData(1,true,true,false,2,Seen.None)]
    [InlineData(float.NaN,true,true,false,1,Seen.None)]
    public void RespectsRangeSightMovementAndFreshness(float distance,bool sight,bool run,bool down,float age,Seen expected)
        => Assert.Equal(expected,GuestPerception.Evaluate(distance,10,4,sight,run,down,age));

    [Fact]
    public void VisibleGuestWinsOverNoiseAndTiesUsePeerId()
    {
        Assert.True(GuestPerception.Prefer(Seen.Visible,25,3,Seen.Footsteps,1,2));
        Assert.True(GuestPerception.Prefer(Seen.Visible,4,1,Seen.Visible,4,2));
        Assert.False(GuestPerception.Prefer(Seen.Visible,4,2,Seen.Visible,4,1));
    }
}
