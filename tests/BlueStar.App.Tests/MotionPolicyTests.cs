using System.Windows;
using System.Windows.Markup;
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

    [Fact]
    public void MotionDuration_InAResourceDictionary_ResolvesToADurationThatFollowsThePolicy()
    {
        StaTestHelper.Run(() =>
        {
            const string xaml = """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:motion="clr-namespace:BlueStar.App.Helpers;assembly=BlueStar">
                    <motion:MotionDuration x:Key="Token" Ms="150"/>
                </ResourceDictionary>
                """;

            var dictionary = (ResourceDictionary)XamlReader.Parse(xaml);

            var duration = Assert.IsType<Duration>(dictionary["Token"]);
            Assert.Equal(TimeSpan.FromMilliseconds(MotionPolicy.IsEnabled ? 150 : 0), duration.TimeSpan);
        });
    }
}
