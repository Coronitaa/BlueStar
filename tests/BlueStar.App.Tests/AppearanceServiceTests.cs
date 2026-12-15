using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using BlueStar.App.Controls;
using BlueStar.App.Services;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

// AppearanceService.Applied is process-wide, so the classes that change or read it do not run in parallel.
[Collection("Accent")]
public sealed class AppearanceServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"accent_test_{Guid.NewGuid():N}.json");
    private readonly Mock<IBluMembership> _membership = new();

    public AppearanceServiceTests() => Member(false);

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

    private AppearanceService Service() => new(_membership.Object, Settings());

    private static ColourChoice Colour(string id) => AppearanceService.Colours.Single(c => c.Id == id);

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

    private static readonly Color Black = Hex("#0B0B0E");

    [Fact]
    public void Catalogs_StartWithTheFreeChoices_AndHaveUniqueIds()
    {
        AppearanceService.Colours.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        AppearanceService.Styles.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        AppearanceService.Layouts.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        AppearanceService.Free.Primary.Id.Should().Be("blue");
        AppearanceService.Free.Secondary.Id.Should().Be("aqua");
        AppearanceService.Free.Style.Id.Should().Be("classic");
        AppearanceService.Free.Layout.Id.Should().Be("classic");
        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            AppearanceService.Free.Primary.Base.Should().Be((Color)theme["AccentColor"]);
            AppearanceService.Free.Secondary.Base.Should().Be((Color)theme["PlayColor"]);
            AppearanceService.Free.Style.Background.Should().Be(Brush(theme, "BaseBackgroundBrush"));
        });
    }

    [Fact]
    public void Derive_MakesHoverLighter_PressedDarker_AndKeepsTheHue()
    {
        var shades = AppearanceService.Derive(Colour("violet").Base, Black);

        shades.Base.Should().Be(Colour("violet").Base);
        Lightness(shades.Hover).Should().BeGreaterThan(Lightness(shades.Base));
        Lightness(shades.Pressed).Should().BeLessThan(Lightness(shades.Base));
        shades.Hover.B.Should().BeGreaterThan(shades.Hover.G); // still violet
    }

    private static double Lightness(Color c) => (Math.Max(c.R, Math.Max(c.G, c.B)) + Math.Min(c.R, Math.Min(c.G, c.B))) / 510.0;

    [Fact]
    public void OnColor_IsWhiteOnDarkFills_AndNearBlackOnLightOnes()
    {
        AppearanceService.OnColor(Hex("#1D4ED8")).Should().Be(Colors.White);
        AppearanceService.OnColor(Colour("gold").Base).Should().Be(Hex("#09090B"));
        foreach (var colour in AppearanceService.Colours)
            AppearanceService.Contrast(AppearanceService.OnColor(colour.Base), colour.Base)
                .Should().BeGreaterThanOrEqualTo(3, colour.Id);
    }

    private static readonly Color[] Extremes =
        [Colors.White, Colors.Yellow, Hex("#FF00FF"), Hex("#00FFFF"), Hex("#808080"), Colors.Black, Hex("#FF0000")];

    private static void AssertReadable(Color background, Color surface, double border, string what)
    {
        foreach (var (key, token) in ColourMath.SurfaceTokens(background, surface, border).Where(t => !t.Key.EndsWith("BorderBrush")))
        {
            ColourMath.Contrast(Hex("#FAFAFA"), token).Should().BeGreaterThanOrEqualTo(7, $"{what} {key}");
            ColourMath.Contrast(Hex("#A1A1AA"), token).Should().BeGreaterThanOrEqualTo(4.5, $"{what} {key}");
            ColourMath.Contrast(Hex("#8E8E9E"), token).Should().BeGreaterThanOrEqualTo(4.5, $"{what} {key}");
        }
    }

    [Fact]
    public void Styles_AreTheRequiredTwentySix_InOrderWithDistinctPalettes()
    {
        string[] required = ["classic", "oled", "abyss", "coffee", "slate", "aurora", "crimson", "neon", "cyberpunk", "retrowave",
            "terminal", "matrix", "steampunk", "space", "blackglass", "inferno", "blueprint", "goldluxury", "vaporwave", "frost",
            "sakura", "brutalist", "holographic", "lavalamp", "tactical", "storm"];
        var effects = ThemeBackdrop.AllEffectIds.ToList();

        AppearanceService.Styles.Select(s => s.Id).Should().Equal(required);
        AppearanceService.Styles.Should().OnlyContain(s => effects.Contains(s.Effect) && s.Radius >= 0 && s.Radius <= 1.6
            && s.Border >= 0 && s.Border <= 1);
        AppearanceService.Styles.Select(s => (s.Primary, s.Secondary, s.Background, s.Surface)).Should().OnlyHaveUniqueItems();
        AppearanceService.Layouts.Select(l => l.Id).Should().Equal(
            "classic", "modern", "right", "wide", "top", "bottom", "theater", "floating", "compact");
        AppearanceService.Presets.Should().HaveCountGreaterThanOrEqualTo(16);
    }

    [Fact]
    public void EveryStyle_DefaultsAreAlreadyDark_AndReadable()
    {
        foreach (var style in AppearanceService.Styles)
        {
            ColourMath.ClampDark(style.Background).Should().Be(style.Background, style.Id);
            ColourMath.ClampDark(style.Surface).Should().Be(style.Surface, style.Id);
            AssertReadable(style.Background, style.Surface, style.Border, style.Id);
            foreach (var accent in new[] { style.Primary, style.Secondary })
                AppearanceService.Contrast(AppearanceService.Derive(accent, style.Surface).Text, style.Surface)
                    .Should().BeGreaterThanOrEqualTo(7, style.Id);
        }
    }

    [Fact]
    public void ExtremeOverrides_AreClamped_AndStayReadable()
    {
        foreach (var style in AppearanceService.Styles)
            foreach (var bg in Extremes)
                foreach (var surface in Extremes)
                {
                    var (b, sf) = (ColourMath.ClampDark(bg), ColourMath.ClampDark(surface));
                    ColourMath.Luminance(b).Should().BeLessThanOrEqualTo(ColourMath.MaxDarkLuminance);
                    AssertReadable(b, sf, style.Border, $"{style.Id} {bg}/{surface}");
                }
    }

    [Fact]
    public async Task Overrides_AreSavedPerStyle_Clamped_AndReset()
    {
        Member(true);
        await Service().SaveStyleAsync("neon");
        await Service().SetColourAsync("neon", "primary", Colors.Red);
        await Service().SetColourAsync("neon", "background", Colors.White);

        var neon = AppearanceService.Styles.Single(s => s.Id == "neon");
        var set = Service().ResolveColours(neon);
        set.Primary.Should().Be(Colors.Red);
        set.Secondary.Should().Be(neon.Secondary);
        ColourMath.Luminance(set.Background).Should().BeLessThanOrEqualTo(ColourMath.MaxDarkLuminance);
        var oled = AppearanceService.Styles.Single(s => s.Id == "oled");
        Service().ResolveColours(oled).Primary.Should().Be(oled.Primary);
        Service().Current().Primary.Base.Should().Be(Colors.Red);
        Service().Current().Effect.Should().Be("neon");

        await Service().SetColourAsync("neon", "primary", null);
        Service().OverrideOf("neon")!.Primary.Should().BeNull();

        await Service().ResetColoursAsync("neon");
        Service().OverrideOf("neon").Should().BeNull();
        Service().ResolveColours(neon).Should().Be(new StyleColourSet(neon.Primary, neon.Secondary, neon.Background, neon.Surface));
    }

    [Fact]
    public async Task LegacyAccentIds_MigrateOnceIntoTheSavedStyle()
    {
        Member(true);
        await Settings().SetStyleAsync("coffee");
        await Settings().SetAccentAsync("violet");
        await Settings().SetSecondaryColorAsync("aqua"); // the free default is not migrated
        var service = Service();
        var coffee = AppearanceService.Styles.Single(s => s.Id == "coffee");

        var now = service.Current();

        now.Primary.Base.Should().Be(Colour("violet").Base);
        now.Secondary.Base.Should().Be(coffee.Secondary);
        service.OverrideOf("coffee")!.Primary.Should().Be("#A78BFA");

        await service.SetColourAsync("coffee", "primary", null);
        service.Current().Primary.Base.Should().Be(coffee.Primary); // not migrated again
    }

    [Fact]
    public async Task AnimationsAreOnByDefault_AndSaved()
    {
        Service().AnimationsEnabled.Should().BeTrue();

        await Service().SaveAnimationsAsync(false);

        Service().AnimationsEnabled.Should().BeFalse();
    }

    [Fact]
    public void NotifyMembership_RaisesOnlyOnChange()
    {
        var service = Service();
        var seen = new List<bool>();
        service.MembershipChanged += seen.Add;

        service.NotifyMembership(false);
        service.NotifyMembership(true);
        service.NotifyMembership(true);
        service.NotifyMembership(false);

        seen.Should().Equal(true, false);
    }

    [Fact]
    public async Task Choices_AreKeptAcrossRestarts()
    {
        Member(true);
        await Service().SaveStyleAsync("coffee");
        await Service().SaveLayoutAsync("wide");
        await Service().SetColourAsync("coffee", "primary", Colour("violet").Base);
        await Service().SetColourAsync("coffee", "secondary", Colour("gold").Base);

        var now = Service().Current();

        (now.Primary.Id, now.Secondary.Id, now.Style.Id, now.Layout.Id).Should().Be(("violet", "gold", "coffee", "wide"));
    }

    [Fact]
    public async Task NonMember_GetsFreeValues_ButTheSavedChoiceStays()
    {
        await Service().SaveStyleAsync("oled");
        await Service().SetColourAsync("oled", "primary", Colour("violet").Base);

        Service().Current().Should().Be(AppearanceService.Free);
        Service().OverrideOf("oled")!.Primary.Should().Be("#A78BFA");

        Member(true);
        Service().Current().Primary.Id.Should().Be("violet");
    }

    [Fact]
    public void NothingChosen_NeverReadsTheLicence()
    {
        Service().Current().Should().Be(AppearanceService.Free);

        _membership.Verify(m => m.GetCurrent(), Times.Never);
    }

    [Fact]
    public async Task UnknownSavedIds_MeanFree()
    {
        Member(true);
        await Settings().SetStyleAsync("nope");
        await Settings().SetLayoutAsync("nope");
        await Settings().SetStyleColoursAsync("nope", new StyleColourOverride { Primary = "#FF0000" });

        Service().Current().Should().Be(AppearanceService.Free);
    }

    [Fact]
    public async Task Apply_WithoutMembership_LeavesTheThemeAlone()
    {
        await Service().SaveStyleAsync("oled");
        await Service().SetColourAsync("oled", "primary", Colour("violet").Base);

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var before = ((SolidColorBrush)theme.MergedDictionaries[0]["AccentBrush"]).Color;

            Service().Apply(theme);

            // The brush is swapped once for a bound (unfreezable) one, but keeps the free colour.
            ((SolidColorBrush)theme["AccentBrush"]).Color.Should().Be(before);
            AppearanceService.Applied.Should().Be(AppearanceService.Free);
        });
    }

    [Fact]
    public async Task PrimaryButtonText_OnALightPrimary_IsDark()
    {
        Member(true);
        await Service().SaveStyleAsync("space");

        StaTestHelper.Run(() =>
        {
            var root = new ResourceDictionary();
            foreach (var name in new[] { "Colors", "Icons", "Typography", "Motion", "Controls", "DarkTheme", "Strings.en" })
                root.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/BlueStar;component/Themes/{name}.xaml", UriKind.Absolute)
                });
            Service().Apply(root);

            var text = new System.Windows.Controls.TextBlock { Text = "Jugar" };
            var button = new System.Windows.Controls.Button { Style = (Style)root["PrimaryButton"], Content = text };
            var host = new System.Windows.Controls.Border { Resources = root, Child = button };
            host.Measure(new Size(200, 50));
            host.Arrange(new Rect(0, 0, 200, 50));
            host.UpdateLayout();

            var fill = ((SolidColorBrush)button.Background).Color;
            var ink = ((SolidColorBrush)text.Foreground).Color;
            AppearanceService.Contrast(ink, fill).Should().BeGreaterThanOrEqualTo(4.5, $"text {ink} on {fill}");
        });
    }

    [Fact]
    public void Apply_BrushesCannotBeFrozen_SoTheyRepaintLive() => StaTestHelper.Run(() =>
    {
        var theme = Theme();
        Service().Apply(theme);

        var brush = (SolidColorBrush)theme["AccentBrush"];
        brush.CanFreeze.Should().BeFalse("WPF freezes application resources it can freeze");
        AppearanceService.Palette["AccentBrush"] = Colors.Red;
        brush.Color.Should().Be(Colors.Red);
    });

    [Fact]
    public async Task Apply_Radius_ScalesCornersButNotThePill()
    {
        Member(true);
        await Service().SaveStyleAsync("brutalist");

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            Service().Apply(theme);
            ((CornerRadius)theme["RadiusMd"]).Should().Be(new CornerRadius(0));
            ((CornerRadius)theme["RadiusPill"]).Should().Be(new CornerRadius(999));
            ((FontFamily)theme["MainFontFamily"]).Source.Should().Contain("Bahnschrift");
        });

        await Service().SaveStyleAsync("sakura");
        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            Service().Apply(theme);
            ((CornerRadius)theme["RadiusMd"]).Should().Be(new CornerRadius(12.8));
            AppearanceService.Applied.Effect.Should().Be("sakura");
        });
    }

    [Fact]
    public async Task Apply_Primary_RepaintsOnlyAccentResources()
    {
        Member(true);
        await Service().SetColourAsync("classic", "primary", Colour("violet").Base);

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var violet = AppearanceService.Derive(Colour("violet").Base, AppearanceService.Free.Surface);

            Service().Apply(theme);

            ((Color)theme["AccentColor"]).Should().Be(violet.Base);
            foreach (var key in new[] { "AccentBrush", "AccentBlueBrush", "AccentGreenBrush", "ActiveBorderBrush" })
                Brush(theme, key).Should().Be(violet.Base, key);
            Brush(theme, "AccentHoverBrush").Should().Be(violet.Hover);
            Brush(theme, "AccentPressedBrush").Should().Be(violet.Pressed);
            Brush(theme, "AccentTextBrush").Should().Be(violet.Text);
            Brush(theme, "AccentOnBrush").Should().Be(violet.OnBase);
            Brush(theme, "AccentTint16Brush").Should().Be(Color.FromArgb(0x16, violet.Base.R, violet.Base.G, violet.Base.B));
            ((Freezable)theme["AccentBrush"]).IsFrozen.Should().BeFalse(); // live: its Color is changed in place

            // Everything else stays: play, surfaces and the semantic blues.
            Brush(theme, "PlayBrush").Should().Be(Hex("#14B8A6"));
            Brush(theme, "BaseBackgroundBrush").Should().Be(Hex("#0B0B0E"));
            Brush(theme, "InfoBrush").Should().Be(Hex("#3B82F6"));
            Brush(theme, "StatusDownloadingBrush").Should().Be(Hex("#1B90FF"));

            var chip = TrendingChipItem.Create("x", 1);
            ((SolidColorBrush)chip.RankBadgeBackgroundBrush).Color.Should().Be(violet.Base);
            ((SolidColorBrush)chip.RankBadgeTextBrush).Color.Should().Be(violet.OnBase);
        });
    }

    [Fact]
    public async Task Apply_Secondary_RepaintsPlayKeysOnly()
    {
        Member(true);
        await Service().SetColourAsync("classic", "secondary", Colour("gold").Base);

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var gold = AppearanceService.Derive(Colour("gold").Base, AppearanceService.Free.Surface);

            Service().Apply(theme);

            ((Color)theme["PlayColor"]).Should().Be(gold.Base);
            Brush(theme, "PlayBrush").Should().Be(gold.Base);
            Brush(theme, "PlayHoverBrush").Should().Be(gold.Hover);
            Brush(theme, "PlayPressedBrush").Should().Be(gold.Pressed);
            Brush(theme, "PlayOnBrush").Should().Be(gold.OnBase);
            Brush(theme, "AccentBrush").Should().Be(Hex("#1B90FF"));
        });
    }

    [Fact]
    public async Task Apply_Style_RepaintsSurfaceKeys_AndKeepsThemLive()
    {
        Member(true);
        await Service().SaveStyleAsync("oled");

        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var oled = AppearanceService.Styles.Single(s => s.Id == "oled");

            Service().Apply(theme);

            Brush(theme, "BaseBackgroundBrush").Should().Be(Hex("#000000"));
            foreach (var (key, colour) in ColourMath.SurfaceTokens(oled.Background, oled.Surface, oled.Border))
            {
                Brush(theme, key).Should().Be(colour, key);
                ((Freezable)theme[key]).IsFrozen.Should().BeFalse(key);
            }

            Brush(theme, "SurfaceCardBrush").Should().Be(Hex("#0A0A0A"));
            Brush(theme, "PrimaryTextBrush").Should().Be(Hex("#FAFAFA"));
            Brush(theme, "AccentBrush").Should().Be(Hex("#1B90FF"));
        });
    }

    [Fact]
    public void ShowLayout_RaisesOnlyOnChange()
    {
        var service = Service();
        var raised = 0;
        service.LayoutChanged += (_, _) => raised++;

        service.ShowLayout("classic");
        service.ShowLayout("top");
        service.ShowLayout("top");

        raised.Should().Be(1);
        service.LayoutId.Should().Be("top");
    }

    [Fact]
    public async Task ApplyLive_ChangesTheSameBrushInPlace_AndIsIdempotent()
    {
        Member(true);
        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            var service = Service();
            service.Apply(theme);
            var accent = (SolidColorBrush)theme["AccentBrush"]; // what a StaticResource consumer holds
            var accentColor = (Color)theme["AccentColor"];
            accent.IsFrozen.Should().BeFalse();

            var violet = AppearanceService.Derive(Colour("violet").Base, AppearanceService.Free.Surface);
            service.ShowLive("classic", "primary", Colour("violet").Base);
            service.ApplyLive(true);
            var once = accent.Color;
            service.ApplyLive(true);

            theme["AccentBrush"].Should().BeSameAs(accent);
            accent.Color.Should().Be(violet.Base).And.Be(once);
            ((Color)theme["AccentColor"]).Should().Be(violet.Base);

            service.ClearLive();
            service.ApplyLive(true);
            accent.Color.Should().Be(accentColor);
            ((Color)theme["AccentColor"]).Should().Be(accentColor);
        });
        await Task.CompletedTask;
    }

    [Fact]
    public void OnlySettingsAndAccentCodeUseTheBluInterfaces()
    {
        // From this source file, not the binaries: builds may go to an output folder outside the repo.
        var root = new DirectoryInfo(Path.GetDirectoryName(ThisFile())!);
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
            "BlueStar.Infrastructure/Cli/BlueStarCli.cs", // gates CLI mods and exposes blu status/activate/verify
            "BlueStar.App/App.xaml.cs", // renews the licence and applies the accent
            "BlueStar.App/Services/AppearanceService.cs",
            "BlueStar.App/ViewModels/BluCardViewModel.cs",
            "BlueStar.App/ViewModels/MainViewModel.cs", // title-bar BLU tag
            "BlueStar.App/ViewModels/SettingsViewModel.cs",
            "BlueStar.App/ViewModels/InstanceDetailViewModel.cs", // passes it on to the mods tab
            "BlueStar.App/ViewModels/ModsTabViewModel.cs"); // locks the mod manager
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
