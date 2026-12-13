using DarkwoodMultiplayerFramework.Core;
using Xunit;
using Seen = DarkwoodMultiplayerFramework.Core.GuestObservation;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class GuestPerceptionTests
{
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
