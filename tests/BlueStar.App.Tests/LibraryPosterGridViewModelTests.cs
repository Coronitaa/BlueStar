using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public class LibraryPosterGridViewModelTests
{
    private static LibraryViewModel CreateViewModel()
    {
        var mockManager = new Mock<IInstanceManager>();
        mockManager.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameInstance>());

        var mockParser = new Mock<IDepotBoxArchiveParser>();
        var mockEngineDetector = new Mock<IEngineDetector>();
        var mockLauncher = new Mock<IGameLauncher>();

        return new LibraryViewModel(
            mockManager.Object,
            mockParser.Object,
            mockEngineDetector.Object,
            mockLauncher.Object,
            NullLogger<LibraryViewModel>.Instance);
    }

    [Fact]
    public void DefaultColumnCount_IsVerticalListLayout()
    {
        var vm = CreateViewModel();
        Assert.Equal(0, vm.ColumnCount);
        Assert.True(vm.IsListLayout);
        Assert.False(vm.IsPosterGridLayout);
        Assert.False(vm.IsLargeCardLayout);
        Assert.Equal(1, vm.EffectiveColumnCount);
    }

    [Fact]
    public async Task CycleColumnCount_CyclesThreeModes()
    {
        var vm = CreateViewModel();
        vm.ColumnCount = 3;
        await vm.CycleColumnCountCommand.ExecuteAsync(null);
        Assert.Equal(-1, vm.ColumnCount);
        Assert.Equal(vm.ResponsiveColumnCount, vm.EffectiveColumnCount);
        await vm.CycleColumnCountCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.ColumnCount);
        Assert.Equal(1, vm.EffectiveColumnCount);
        await vm.CycleColumnCountCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.ColumnCount);
        Assert.Equal(vm.LargeColumnCount, vm.EffectiveColumnCount);
    }

    [Fact]
    public void UpdateResponsiveColumns_AdaptsToAvailableWidth()
    {
        var vm = CreateViewModel();
        vm.ColumnCount = -1;
        vm.UpdateResponsiveColumns(400);
        Assert.Equal(2, vm.EffectiveColumnCount);
        vm.UpdateResponsiveColumns(1100);
        Assert.Equal(5, vm.EffectiveColumnCount);
        vm.UpdateResponsiveColumns(1540);
        Assert.Equal(7, vm.EffectiveColumnCount);

        vm.ColumnCount = 3; // large cards adapt too
        Assert.Equal(3, vm.EffectiveColumnCount);
    }

    [Fact]
    public void CapsuleImageUrl_FallsBackCorrectly_AndExposedInInstanceCardItem()
    {
        var steamInst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Steam Game",
            AppId = 730,
            InstallPath = @"C:\Games\CS2",
            Status = InstanceStatus.Ready
        };

        Assert.Equal("https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/730/library_600x900.jpg", steamInst.CapsuleImageUrl);

        var cardItem = new InstanceCardItem(steamInst, []);
        Assert.Equal(steamInst.CapsuleImageUrl, cardItem.CapsuleImageUrl);

        var folderInst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Custom Folder Game",
            AppId = 0,
            InstallPath = @"C:\Games\Custom",
            Status = InstanceStatus.Ready
        };

        // For non-Steam game without custom capsule, falls back to HeaderImageUrl
        Assert.Equal(folderInst.HeaderImageUrl, folderInst.CapsuleImageUrl);
    }
}
