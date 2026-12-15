using System.Globalization;
using System.Windows.Media;
using BlueStar.App.Converters;
using Xunit;

namespace BlueStar.App.Tests;

public class ReviewScoreToBrushConverterTests
{
    private readonly ReviewScoreToBrushConverter _converter = new();

    [Theory]
    [InlineData(100, 45, 212, 191)] // #2DD4BF (Overwhelmingly Positive / Teal)
    [InlineData(95, 45, 212, 191)]  // #2DD4BF (Overwhelmingly Positive boundary)
    [InlineData(70, 56, 189, 248)]  // #38BDF8 (Positive / Sky Blue boundary)
    [InlineData(69, 251, 146, 60)]  // #FB923C (Mixed boundary)
    [InlineData(40, 251, 146, 60)]  // #FB923C (Mixed)
    [InlineData(39, 239, 68, 68)]   // #EF4444 (Negative boundary)
    [InlineData(1, 239, 68, 68)]    // #EF4444 (Negative)
    [InlineData(0, 143, 152, 160)]  // #8F98A0 (Unrated)
    public void Convert_IntScore_ReturnsExpectedSteamColor(int percent, byte r, byte g, byte b)
    {
        var result = _converter.Convert(percent, typeof(SolidColorBrush), null!, CultureInfo.InvariantCulture);
        var brush = Assert.IsType<SolidColorBrush>(result);
        Assert.Equal(Color.FromRgb(r, g, b), brush.Color);
    }

    [Theory]
    [InlineData("Overwhelmingly Positive (98%)", 45, 212, 191)]
    [InlineData("Very Positive (92%)", 56, 189, 248)]
    [InlineData("Mixed (55%)", 251, 146, 60)]
    [InlineData("Mostly Negative (32%)", 239, 68, 68)]
    public void Convert_StringSummary_ReturnsExpectedSteamColor(string summary, byte r, byte g, byte b)
    {
        var result = _converter.Convert(summary, typeof(SolidColorBrush), null!, CultureInfo.InvariantCulture);
        var brush = Assert.IsType<SolidColorBrush>(result);
        Assert.Equal(Color.FromRgb(r, g, b), brush.Color);
    }
}
