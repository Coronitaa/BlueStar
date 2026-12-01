using BlueStar.App.Helpers;
using Xunit;

namespace BlueStar.App.Tests;

public class MotionPolicyTests
{
    [Fact]
    public void Durations_StayInTheLightMotionRange()
    {
        Assert.InRange(MotionPolicy.Micro.TotalMilliseconds, 80, 120);
        Assert.InRange(MotionPolicy.Fast.TotalMilliseconds, 120, 220);
        Assert.InRange(MotionPolicy.Normal.TotalMilliseconds, 120, 220);
        Assert.True(MotionPolicy.Micro < MotionPolicy.Fast);
        Assert.True(MotionPolicy.Fast <= MotionPolicy.Normal);
    }

    [Fact]
    public void EaseOut_IsAlwaysAvailable()
    {
        Assert.NotNull(MotionPolicy.EaseOut);
    }
}
