using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BlueStar.App.Services;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

// PageLayoutState.Current is process-wide, so these do not run in parallel with other appearance tests.
[Collection("Accent")]
public sealed class PageLayoutServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pages_test_{Guid.NewGuid():N}.json");
    private readonly AppearanceService _appearance;
    private readonly AppSettingsService _settings;

    public PageLayoutServiceTests()
    {
        _settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path);
        _appearance = new AppearanceService(new Mock<IBluMembership>().Object, _settings);
        _service = new PageLayoutService(_settings, _appearance);
        Member(true);
    }

    private readonly PageLayoutService _service;

    public void Dispose()
    {
        _service.Dispose();
        File.Delete(_path);
    }

    private void Member(bool active) => _appearance.NotifyMembership(active);

    private PageLayoutService Service() => _service;

    [Fact]
    public void Effective_Auto_FollowsTheShellLayout()
    {
        var s = Service();
        _appearance.ShowLayout("theater");
        s.Effective("home").Should().Be("featured");
        s.Effective("explore").Should().Be("grid");
        s.Effective("library").Should().Be("compact");
        s.Effective("instance").Should().Be("immersive");
        _appearance.ShowLayout("compact");
        s.Effective("home").Should().Be("compact");
        s.Effective("library").Should().Be("compact");
        s.Effective("instance").Should().Be("side");
        _appearance.ShowLayout("classic");
        s.Effective("home").Should().Be("panel");
    }

    [Fact]
    public void SectionItem_EffectiveNameKey_ResolvesAutoToTheVariantName()
    {
        _appearance.ShowLayout("theater");
        var home = new PageLayoutsViewModel(Service()).Sections.Single(x => x.Id == "home");
        home.Selected.Should().Be("auto");
        home.EffectiveNameKey.Should().Be("String_PageVariantHomeFeatured");
        _appearance.ShowLayout("classic");
    }

    [Fact]
    public async Task Effective_SavedChoice_BeatsTheDistribution_AndIsLive()
    {
        var s = Service();
        _appearance.ShowLayout("theater");
        await s.SetAsync("home", "compact");
        s.Effective("home").Should().Be("compact");
        PageLayoutState.Current.Home.Should().Be("compact");
        await s.SetAsync("home", "auto");
        PageLayoutState.Current.Home.Should().Be("featured");
        _appearance.ShowLayout("classic");
    }

    [Fact]
    public async Task NonMember_GetsFreeDefaults_AndNoLibraryOverride()
    {
        var s = Service();
        await s.SetAsync("instance", "immersive");
        Member(false);
        var free = new PageLayoutService(_settings, _appearance);
        _appearance.ShowLayout("theater");
        free.Effective("instance").Should().Be("side");
        free.Effective("home").Should().Be("panel");
        PageLayoutState.Current.Library.Should().BeNull();
        free.Selected("classic", "instance").Should().Be("immersive", "the choice stays saved");
        _appearance.ShowLayout("classic");
    }

    [Fact]
    public async Task Persistence_RoundTrips_AndUnknownIdsFallBackToAuto()
    {
        await _settings.SetPageLayoutAsync("explore", "rows");
        await _settings.SetPageLayoutAsync("home", "from-the-future");
        var reloaded = new AppSettingsService(NullLogger<AppSettingsService>.Instance, _path);
        var s = new PageLayoutService(reloaded, _appearance);
        s.Selected("explore").Should().Be("auto", "the removed rows variant falls back to automatic");
        s.Selected("home").Should().Be("auto");
        s.Selected("library").Should().Be("auto");
        await reloaded.SetPageLayoutAsync("explore", "auto");
        reloaded.PageLayouts.Should().NotContainKey("explore");
    }

    [Fact]
    public void ViewModel_ListsSectionsWithAutoFirst_AndSavesSelection()
    {
        var s = Service();
        var vm = new PageLayoutsViewModel(s);
        vm.Sections.Select(x => x.Id).Should().Equal("home", "explore", "library", "instance", "downloads", "bigpicture");
        vm.Sections.Should().OnlyContain(x => x.Options[0].Id == "auto" && x.Options.Count == PageLayoutCatalog.Sections.Single(c => c.Id == x.Id).Options.Count + 1 && x.Selected == "auto");
        vm.Sections[2].Selected = "list";
        s.Selected("library").Should().Be("list");
    }

    [Fact]
    public async Task BigPictureLayout_DefaultsToHorizon_AndSwitchesLiveForMembers()
    {
        var s = Service();
        s.Effective(PageLayoutCatalog.BigPicture).Should().Be("horizon");
        PageLayoutState.Current.BigPicture.Should().Be("horizon");

        await s.SetAsync(PageLayoutCatalog.BigPicture, "dock");
        PageLayoutState.Current.BigPicture.Should().Be("dock");

        await s.SetAsync(PageLayoutCatalog.BigPicture, "spotlight");
        PageLayoutState.Current.BigPicture.Should().Be("spotlight");

        Member(false);
        s.Effective(PageLayoutCatalog.BigPicture).Should().Be("horizon");
        PageLayoutState.Current.BigPicture.Should().Be("horizon");
    }

    [Fact]
    public async Task Choices_AreKeptPerDistribution()
    {
        var s = Service();
        await s.SetAsync("theater", "home", "compact");
        s.Selected("theater", "home").Should().Be("compact");
        s.Selected("classic", "home").Should().Be("auto");
        s.Effective("theater", "home").Should().Be("compact");
        s.Effective("compact", "home").Should().Be("compact", "that distribution's own default");
        _appearance.ShowLayout("theater");
        PageLayoutState.Current.Home.Should().Be("compact");
        _appearance.ShowLayout("classic");
        PageLayoutState.Current.Home.Should().Be("panel");
        _settings.PageLayouts.Should().ContainKey("theater/home");
    }

    [Fact]
    public async Task Migration_MovesPlainKeys_ToTheGivenDistribution()
    {
        await _settings.SetPageLayoutAsync("library", "list");
        await _settings.SetPageLayoutAsync("classic/home", "compact");
        await _settings.MigratePageLayoutsAsync("theater");
        _settings.PageLayouts.Should().NotContainKey("library");
        _settings.PageLayouts["theater/library"].Should().Be("list");
        _settings.PageLayouts["classic/home"].Should().Be("compact");
    }

    [Theory]
    [InlineData(1000, 340, 460, 3)]
    [InlineData(1400, 340, 460, 4)]
    [InlineData(300, 340, 460, 1)]
    [InlineData(2000, 340, 460, 5)]
    [InlineData(0, 340, 460, 1)]
    public void AdaptiveColumns_KeepsCardsBetweenMinAndMaxWidth(double width, double min, double max, int expected)
    {
        AdaptiveColumns.Compute(width, min, max, 1, 6).Should().Be(expected);
    }

    [Fact]
    public void AdaptiveColumns_RespectsBounds()
    {
        AdaptiveColumns.Compute(5000, 170, 240, 2, 12).Should().Be(12);
        AdaptiveColumns.Compute(100, 170, 240, 2, 12).Should().Be(2);
    }
}
