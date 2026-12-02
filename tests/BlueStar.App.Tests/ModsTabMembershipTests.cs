using System;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class ModsTabMembershipTests
{
    private sealed class FakeMembership(BluMembershipState state) : IBluMembership
    {
        public BluMembershipState State { get; set; } = state;
        public BluMembershipInfo GetCurrent() => new(State, null);
    }

    private static ModsTabViewModel CreateTab(IBluMembership? membership)
    {
        var tab = new ModsTabViewModel(null, null, null, NullLogger.Instance, bluMembership: membership);
        tab.SetInstance(new GameInstance { Id = Guid.NewGuid(), Name = "Game", InstallPath = "C:\nonexistent" });
        tab.HasWorkshopSupport = true;
        return tab;
    }

    [Fact]
    public async Task OpenContentBrowser_DoesNothing_WhenMembershipInactive()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.Expired));

        await tab.OpenContentBrowserAsync();

        tab.IsModManagerUnlocked.Should().BeFalse();
        tab.IsModManagerLocked.Should().BeTrue();
        tab.ModBrowser.IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task OpenContentBrowser_Opens_WhenMembershipActive()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.Active));

        await tab.OpenContentBrowserAsync();

        tab.IsModManagerUnlocked.Should().BeTrue();
        tab.ModBrowser.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void WithoutMembershipService_StaysLocked()
    {
        CreateTab(null).IsModManagerUnlocked.Should().BeFalse();
    }

    [Fact]
    public async Task LoadAsync_ReEvaluatesMembership()
    {
        var membership = new FakeMembership(BluMembershipState.None);
        var tab = CreateTab(membership);
        tab.IsModManagerUnlocked.Should().BeFalse();

        membership.State = BluMembershipState.Active;
        await tab.LoadAsync();
        tab.IsModManagerUnlocked.Should().BeTrue();

        membership.State = BluMembershipState.Expired;
        await tab.LoadAsync();
        tab.IsModManagerLocked.Should().BeTrue();
    }

    [Fact]
    public async Task InstallNxmUrl_OpensBlu_AndFails_WhenLocked()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.None));
        var opened = false;
        tab.OpenBluAction = () => opened = true;

        var ok = await tab.InstallNxmUrlAsync("nxm://game/mods/1/files/2");

        ok.Should().BeFalse();
        opened.Should().BeTrue();
    }

    [Fact]
    public async Task LockedTab_StillLoadsInstalledMods()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.Expired));

        await tab.LoadAsync();

        tab.IsModManagerLocked.Should().BeTrue();
        tab.IsBusy.Should().BeFalse();
    }

    [Theory]
    [InlineData("Workshop", true)]
    [InlineData("Thunderstore", true)]
    [InlineData("CurseForge", true)]
    [InlineData("Nexus", true)]
    [InlineData("unknown", true)]
    public void ProviderPolicy_EveryProviderRequiresBlu(string provider, bool requires)
    {
        ModProviderPolicy.RequiresBlu(provider).Should().Be(requires);
        ModProviderPolicy.IsAvailable(provider, hasBlu: false).Should().Be(!requires);
        ModProviderPolicy.IsAvailable(provider, hasBlu: true).Should().BeTrue();
    }

    [Fact]
    public async Task OpenContentBrowser_StaysClosed_ForAnyProvider_WhenLocked()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.None));
        tab.HasWorkshopSupport = false;
        tab.HasThunderstoreSupport = true;
        tab.ThunderstoreCommunity = "game";

        tab.CanOpenContentBrowser.Should().BeFalse();
        await tab.OpenContentBrowserAsync();

        tab.ModBrowser.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void CanOpenContentBrowser_False_WhenOnlyWorkshopAndLocked()
    {
        CreateTab(new FakeMembership(BluMembershipState.None)).CanOpenContentBrowser.Should().BeFalse();
    }

    [Fact]
    public async Task EngineAndModpacks_AreGatedBehindBlu_WhenLocked()
    {
        var bep = new Mock<IBepInExService>();
        var tab = new ModsTabViewModel(null, null, null, NullLogger.Instance, bepInExService: bep.Object, bluMembership: new FakeMembership(BluMembershipState.None));
        var inst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "UnityGame",
            InstallPath = "C:\\nonexistent",
            Engine = new EngineInfo { Id = "unity", Name = "Unity", Type = EngineType.Unity, Capabilities = EngineCapabilities.BepInExSupported }
        };
        tab.SetInstance(inst);
        tab.SelectedEngineRelease = new BepInExRelease("5.4.23.2", "5.4.23.2", "http://example.invalid/bep.zip", "x64", 1000, DateTimeOffset.UtcNow);

        tab.CanInteractWithEngine.Should().BeFalse();
        tab.RequestUninstallEngine();
        tab.IsUninstallEngineConfirmOpen.Should().BeFalse();

        await tab.InstallOrUpdateEngineAsync();
        await tab.UninstallEngineAsync();
        bep.Verify(b => b.InstallAsync(It.IsAny<string>(), It.IsAny<BepInExRelease>(), It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()), Times.Never);
        bep.Verify(b => b.UninstallAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);

        tab.OpenCreateModpack();
        tab.IsCreateModpackOpen.Should().BeFalse();

        var pack = new Modpack { Name = "Pack" };
        tab.RequestDeleteModpack(pack);
        tab.IsDeleteModpackConfirmOpen.Should().BeFalse();
        tab.OpenModpackDetails(pack);
        tab.IsModpackDetailsOpen.Should().BeFalse();
        await tab.ApplyModpackAsync(pack);
        tab.SelectedModpack.Should().BeNull();
    }

    [Fact]
    public void CanInteractWithEngine_True_WhenUnlockedAndNotLoading()
    {
        var tab = CreateTab(new FakeMembership(BluMembershipState.Active));
        tab.RefreshMembership();
        tab.CanInteractWithEngine.Should().BeTrue();
    }
}
