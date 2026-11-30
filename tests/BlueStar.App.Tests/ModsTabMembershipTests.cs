using System;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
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
}
