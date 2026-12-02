using System.Windows;
using System.Windows.Media;
using BlueStar.App.Controls;
using FluentAssertions;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class ColorPickerTests
{
    [Fact]
    public void SelectedColor_round_trips_through_hsv() => StaTestHelper.Run(() =>
    {
        var picker = new ColorPicker { SelectedColor = Color.FromRgb(0x33, 0x99, 0xCC) };

        picker.Hue.Should().BeApproximately(200, 0.01);
        picker.Saturation.Should().BeApproximately(0.75, 0.001);
        picker.Value.Should().BeApproximately(0.8, 0.001);
        ColorPicker.FromHsv(picker.Hue, picker.Saturation, picker.Value).Should().Be(picker.SelectedColor);
    });

    [Fact]
    public void Grey_keeps_the_previous_hue() => StaTestHelper.Run(() =>
    {
        var picker = new ColorPicker { SelectedColor = Colors.Blue };
        picker.SelectedColor = Colors.Gray;
        picker.Hue.Should().BeApproximately(240, 0.01);
        picker.Saturation.Should().Be(0);
    });

    [Fact]
    public void Hex_is_parsed_and_invalid_text_is_rejected() => StaTestHelper.Run(() =>
    {
        var picker = new ColorPicker { SelectedColor = Colors.Black };

        picker.TryApplyHex("#FF8000").Should().BeTrue();
        picker.SelectedColor.Should().Be(Color.FromRgb(0xFF, 0x80, 0x00));
        picker.TryApplyHex("nope").Should().BeFalse();
        picker.SelectedColor.Should().Be(Color.FromRgb(0xFF, 0x80, 0x00));
    });
}
