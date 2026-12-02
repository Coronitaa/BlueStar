using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BlueStar.App.Controls;
using BlueStar.App.Services;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

// SkinState and AppearanceService.Applied are process-wide.
[Collection("Accent")]
public sealed class SkinTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"skin_test_{Guid.NewGuid():N}.json");
    private readonly Mock<IBluMembership> _membership = new();

    public SkinTests() => Member(true);

    public void Dispose()
    {
        Member(false);
        StaTestHelper.Run(() => Service().Apply(Theme()));
        File.Delete(_path);
    }

    private void Member(bool active) => _membership.Setup(m => m.GetCurrent()).Returns(
        new BluMembershipInfo(active ? BluMembershipState.Active : BluMembershipState.Expired, null));

    private AppearanceService Service(AppSettingsService? settings = null) =>
        new(_membership.Object, settings ?? new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path));

    private static ResourceDictionary Theme()
    {
        var root = new ResourceDictionary();
        root.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/BlueStar;component/Themes/Colors.xaml", UriKind.Absolute)
        });
        return root;
    }

    [Fact]
    public void Every_style_has_a_skin_and_classic_draws_nothing()
    {
        StyleCatalog.Styles.Should().OnlyContain(s => s.Skin != null);
        StyleCatalog.Styles.Single(s => s.Id == "classic").Skin.Should().Be(SkinSpec.Plain);
        SkinSpec.Plain.HasOrnaments.Should().BeFalse();
        StyleCatalog.Styles.Where(s => s.Id != "classic").Should().OnlyContain(s => !s.Skin.IsPlain);
        StyleCatalog.Styles.Select(s => s.Skin).Distinct().Count().Should().BeGreaterThanOrEqualTo(24);
    }

    [Fact]
    public async Task Switching_style_updates_SkinState_live_and_classic_restores_the_theme_brushes()
    {
        var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path);
        var service = Service(settings);
        await service.SaveStyleAsync("classic");
        StaTestHelper.Run(() =>
        {
            var theme = Theme();
            service.Apply(theme);
            var fill0 = theme["SkinCardFill"];
            var border0 = theme["SkinCardBorder"];
            SkinState.Current.Skin.Should().Be(SkinSpec.Plain);
            SkinState.Current.Kit.Should().BeNull();
            SkinState.Current.TextureBrush.Should().BeNull();

            settings.SetStyleAsync("neon").GetAwaiter().GetResult();
            service.ApplyLive(true);
            SkinState.Current.Skin.Should().Be(StyleCatalog.Styles.Single(s => s.Id == "neon").Skin);
            SkinState.Current.Kit.Should().NotBeNull();
            theme["SkinCardFill"].Should().NotBeSameAs(fill0).And.BeOfType<LinearGradientBrush>();
            theme["SkinCardBorder"].Should().NotBeSameAs(border0);

            settings.SetStyleAsync("tactical").GetAwaiter().GetResult();
            service.ApplyLive(true);
            SkinState.Current.TextureBrush.Should().NotBeNull();
            ((Thickness)theme["SkinCardBorderThickness"]).Left.Should().Be(2);

            settings.SetStyleAsync("classic").GetAwaiter().GetResult();
            service.ApplyLive(true);
            SkinState.Current.Skin.Should().Be(SkinSpec.Plain);
            SkinState.Current.Kit.Should().BeNull();
            SkinState.Current.TextureBrush.Should().BeNull();
            theme["SkinCardFill"].Should().BeSameAs(fill0);
            theme["SkinCardBorder"].Should().BeSameAs(border0);
            ((Thickness)theme["SkinCardBorderThickness"]).Left.Should().Be(1);
        });
    }

    [Fact]
    public async Task Panel_adorner_exists_only_while_loaded_with_ornaments_and_is_released_on_close()
    {
        var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path);
        var service = Service(settings);
        await service.SaveStyleAsync("classic");
        StaTestHelper.Run(() =>
        {
            service.Apply(Theme());
            var border = new Border { Width = 200, Height = 120 };
            SkinDecor.SetEnabled(border, true);
            var window = new Window { Content = border, Width = 300, Height = 200, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            var before = SkinDecor.LiveAdorners;
            window.Show();
            try
            {
                SkinDecor.LiveAdorners.Should().Be(before, "classic has no ornaments");
                settings.SetStyleAsync("brutalist").GetAwaiter().GetResult();
                service.ApplyLive(true);
                SkinDecor.LiveAdorners.Should().Be(before + 1);
                settings.SetStyleAsync("classic").GetAwaiter().GetResult();
                service.ApplyLive(true);
                SkinDecor.LiveAdorners.Should().Be(before);
                settings.SetStyleAsync("neon").GetAwaiter().GetResult();
                service.ApplyLive(true);
                SkinDecor.LiveAdorners.Should().Be(before + 1);
                border.Visibility = Visibility.Collapsed;
                SkinDecor.LiveAdorners.Should().Be(before, "a collapsed card must not leave a ghost adorner");
                border.Visibility = Visibility.Visible;
                SkinDecor.LiveAdorners.Should().Be(before + 1);
                SkinDecor.SetSuppress(border, true);
                SkinDecor.LiveAdorners.Should().Be(before, "suppressed (modal) cards get no adorner");
            }
            finally { window.Close(); }
            // Unloaded is queued by WPF, not raised inside Close.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SkinDecor.LiveAdorners.Should().Be(before);
        });
    }
}
