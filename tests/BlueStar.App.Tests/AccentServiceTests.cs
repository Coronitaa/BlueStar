using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using BlueStar.App.Services;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

// AccentService.Applied is process-wide, so the classes that change or read it do not run in parallel.
[Collection("Accent")]
public sealed class AccentServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"accent_test_{Guid.NewGuid():N}.json");
    private readonly Mock<IBluMembership> _membership = new();

    public AccentServiceTests() => Member(false);

    public void Dispose()
    {
        // Back to blue for whoever runs next.
        Member(false);
        StaTestHelper.Run(() => Service().Apply(Theme()));
        File.Delete(_path);
    }

    private void Member(bool active) => _membership.Setup(m => m.GetCurrent()).Returns(
        new BluMembershipInfo(active ? BluMembershipState.Active : BluMembershipState.Expired, null));

    private AppSettingsService Settings() => new(NullLogger<AppSettingsService>.Instance, _path);

    private AccentService Service() => new(_membership.Object, Settings());

    private static AccentPreset Violet => AccentService.Presets.Single(p => p.Id == "violet");

    private static ResourceDictionary Theme()
    {
        var root = new ResourceDictionary();
        root.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/BlueStar;component/Themes/Colors.xaml", UriKind.Absolute)
        });
        return root;
    }

    private static Color Brush(ResourceDictionary theme, string key) => ((SolidColorBrush)theme[key]).Color;

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    [Fact]
    public void Presets_AreFourToSix_AndTheFirstIsTodaysBlue()
    {
        AccentService.Presets.Count.Should().BeInRange(4, 6);
        AccentService.Presets.Select(p => p.Id).Should().OnlyHaveUniqueItems();
        AccentService.Default.Should().Be(AccentService.Presets[0]);
        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            AccentService.Default.Base.Should().Be((Color)theme["AccentColor"]);
            AccentService.Default.Hover.Should().Be((Color)theme["AccentHoverColor"]);
            AccentService.Default.Pressed.Should().Be((Color)theme["AccentPressedColor"]);
            AccentService.Default.Text.Should().Be(Brush(theme, "AccentTextBrush"));
            AccentService.Default.OnAccent.Should().Be(Brush(theme, "AccentOnBrush"));
            // Button text is painted by the app-wide TextBlock style, not by the button: same near-white as today.
            Brush(theme, "AccentButtonTextBrush").Should().Be(Brush(theme, "PrimaryTextBrush"));
        });
    }

    [Fact]
    public async Task Choice_IsKeptAcrossRestarts()
    {
        Member(true);

        await Service().SaveAsync(Violet);

        Service().Current().Should().Be(Violet);
    }

    [Fact]
    public async Task Expired_ReturnsToBlue_AndKeepsTheChoice()
    {
        await Service().SaveAsync(Violet);

        Service().Current().Should().Be(AccentService.Default);
        Settings().AccentId.Should().Be("violet");

        Member(true);
        Service().Current().Should().Be(Violet);
    }

    [Fact]
    public void NothingChosen_NeverReadsTheLicence()
    {
        Service().Current().Should().Be(AccentService.Default);

        _membership.Verify(m => m.GetCurrent(), Times.Never);
    }

    [Fact]
    public async Task UnknownSavedId_MeansBlue()
    {
        Member(true);
        await Settings().SetAccentAsync("chartreuse");

        Service().Current().Should().Be(AccentService.Default);
    }

    [Fact]
    public async Task Apply_WithoutMembership_LeavesTheThemeAlone()
    {
        await Service().SaveAsync(Violet);

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var before = theme.MergedDictionaries[0]["AccentBrush"];

            Service().Apply(theme);

            theme["AccentBrush"].Should().BeSameAs(before);
            AccentService.Applied.Should().Be(AccentService.Default);
        });
    }

    [Fact]
    public async Task Apply_Member_RepaintsOnlyAccentResources()
    {
        Member(true);
        await Service().SaveAsync(Violet);

        StaTestHelper.Run(() =>
        {
            var theme = Theme();

            Service().Apply(theme);

            ((Color)theme["AccentColor"]).Should().Be(Violet.Base);
            foreach (var key in new[] { "AccentBrush", "AccentBlueBrush", "AccentGreenBrush", "ActiveBorderBrush" })
                Brush(theme, key).Should().Be(Violet.Base, key);
            Brush(theme, "AccentHoverBrush").Should().Be(Violet.Hover);
            Brush(theme, "AccentPressedBrush").Should().Be(Violet.Pressed);
            Brush(theme, "AccentTextBrush").Should().Be(Violet.Text);
            Brush(theme, "AccentOnBrush").Should().Be(Violet.OnAccent);
            Brush(theme, "AccentButtonTextBrush").Should().Be(Violet.OnAccent);
            Brush(theme, "AccentTranslucentBrush").Should().Be(Color.FromArgb(0x22, Violet.Base.R, Violet.Base.G, Violet.Base.B));
            Brush(theme, "AccentTint16Brush").Should().Be(Color.FromArgb(0x16, Violet.Base.R, Violet.Base.G, Violet.Base.B));
            Brush(theme, "AccentHoverTint40Brush").Should().Be(Color.FromArgb(0x40, Violet.Hover.R, Violet.Hover.G, Violet.Hover.B));
            ((Freezable)theme["AccentBrush"]).IsFrozen.Should().BeTrue();

            // Semantic colours stay, including the blue ones.
            Brush(theme, "InfoBrush").Should().Be(Hex("#3B82F6"));
            Brush(theme, "StatusDownloadingBrush").Should().Be(Hex("#1B90FF"));
            Brush(theme, "SuccessBrush").Should().Be(Hex("#10B981"));

            var chip = TrendingChipItem.Create("x", 1);
            ((SolidColorBrush)chip.RankBadgeBackgroundBrush).Color.Should().Be(Violet.Base);
            ((SolidColorBrush)chip.RankBadgeTextBrush).Color.Should().Be(Violet.OnAccent);
            ((SolidColorBrush)chip.TextBrush).Color.Should().Be(Colors.White);
        });
    }

    [Fact]
    public void TrendingChips_InBlue_AreUnchanged()
    {
        StaTestHelper.Run(() =>
        {
            var chip = TrendingChipItem.Create("x", 3);
            ((SolidColorBrush)chip.RankBadgeBackgroundBrush).Color.Should().Be(Hex("#2563EB"));
            ((SolidColorBrush)chip.RankBadgeTextBrush).Color.Should().Be(Hex("#E2E8F0"));
        });
    }

    // ── Contrast (WCAG 2.x AA, 4.5:1 for text) ─────────────────────────────

    private static readonly string[] DarkSurfaces = ["#0B0B0E", "#16161B", "#1B1B22", "#202028", "#24242E"];
    private static Color InverseText => Hex("#09090B");

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static Color Over(Color top, byte alpha, Color bottom)
    {
        byte Mix(byte t, byte b) => (byte)Math.Round((t * alpha + b * (255 - alpha)) / 255.0);
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    [Fact]
    public void EveryPreset_ReadsAsTextOnTheDarkBackground()
    {
        foreach (var preset in AccentService.Presets)
        {
            foreach (var surface in DarkSurfaces.Select(Hex))
            {
                Contrast(preset.Base, surface).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} on {surface}");
                Contrast(preset.Text, surface).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} light on {surface}");
            }

            // Accent text on its own translucent chip, over the window and card surfaces.
            foreach (var surface in DarkSurfaces.Take(2).Select(Hex))
                Contrast(preset.Base, Over(preset.Base, 0x22, surface)).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} tint");
        }
    }

    [Fact]
    public void EveryPreset_ReadsDarkTextOnTheSolidAccent()
    {
        foreach (var preset in AccentService.Presets)
        {
            // Primary buttons, the BLU badge and the "Install" buttons.
            Contrast(InverseText, preset.Base).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} base");
            Contrast(InverseText, preset.Hover).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} hover");
        }
    }

    [Fact]
    public void ColourPresets_ReadTheirOnAccentTextInEveryState()
    {
        // The free blue keeps today's white-on-blue (3.2:1 base, 3.7:1 hover): it must look as before.
        foreach (var preset in AccentService.Presets.Skip(1))
        {
            foreach (var (state, colour) in new[] { ("base", preset.Base), ("hover", preset.Hover), ("pressed", preset.Pressed) })
            {
                Contrast(preset.OnAccent, colour).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} {state}");
                Contrast(InverseText, colour).Should().BeGreaterThanOrEqualTo(4.5, $"{preset.Id} {state}");
            }
        }
    }

    [Fact]
    public void OnlySettingsAndAccentCodeUseTheBluInterfaces()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "BlueStar.sln"))) root = root.Parent;
        root.Should().NotBeNull();
        var src = Path.Combine(root!.FullName, "src");

        var users = new[] { "BlueStar.App", "BlueStar.Core", "BlueStar.Infrastructure" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(src, project), "*.cs", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(src, file).Replace('\\', '/'))
            .Where(file => !file.Contains("/bin/") && !file.Contains("/obj/"))
            .Where(file => Regex.IsMatch(File.ReadAllText(Path.Combine(src, file)), @"\bIBlu(Membership|Activation)\b"));

        users.Should().BeEquivalentTo(
            "BlueStar.Core/Interfaces/IBluMembership.cs",
            "BlueStar.Core/Interfaces/IBluActivation.cs",
            "BlueStar.Infrastructure/Services/BluMembershipService.cs",
            "BlueStar.Infrastructure/Services/BluActivationService.cs",
            "BlueStar.Infrastructure/BlueStarServiceCollectionExtensions.cs",
            "BlueStar.App/App.xaml.cs", // renews the licence and applies the accent
            "BlueStar.App/Services/AccentService.cs",
            "BlueStar.App/ViewModels/BluCardViewModel.cs",
            "BlueStar.App/ViewModels/SettingsViewModel.cs");
    }
}
