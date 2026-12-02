using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using BlueStar.App.Controls;
using BlueStar.App.ViewModels;
using BlueStar.App.Views;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

/// <summary>The real LibraryView in each view mode: the rows must take their natural height, not the one of another mode.</summary>
public sealed class LibraryLayoutModeTests
{
    private static VirtualizingWrapPanel? FindPanel(DependencyObject d)
    {
        if (d is VirtualizingWrapPanel p) return p;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindPanel(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private static List<FrameworkElement> LayOut(int mode)
    {
        var manager = new Mock<IInstanceManager>();
        manager.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<GameInstance>());
        var vm = new LibraryViewModel(manager.Object, new Mock<IDepotBoxArchiveParser>().Object, new Mock<IEngineDetector>().Object,
            new Mock<IGameLauncher>().Object, NullLogger<LibraryViewModel>.Instance);
        vm.FilteredInstances = new ObservableCollection<InstanceCardItem>(Enumerable.Range(0, 5).Select(i =>
            new InstanceCardItem(new GameInstance { Id = Guid.NewGuid(), Name = "Game " + i, AppId = (uint)(1000 + i), InstallPath = @"C:\G", Status = InstanceStatus.Ready }, [])
            { LayoutMode = mode }));
        vm.ColumnCount = mode;
        var view = new LibraryView { DataContext = vm };
        view.Measure(new Size(1280, 800));
        view.Arrange(new Rect(0, 0, 1280, 800));
        view.UpdateLayout();
        return FindPanel(view)!.Children.Cast<FrameworkElement>().ToList();
    }

    [Fact]
    public void ListMode_RowsKeepTheirNaturalHeight() => StaTestHelper.Run(() =>
    {
        var rows = LayOut(0);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.InRange(r.ActualHeight, 60, 120));
    });

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void CardModes_RowsShareOneHeightBelowAFullScreen(int mode) => StaTestHelper.Run(() =>
    {
        var rows = LayOut(mode);
        Assert.NotEmpty(rows);
        Assert.Single(rows.Select(r => Math.Round(r.ActualHeight)).Distinct());
        Assert.InRange(rows[0].ActualHeight, 100, 800);
    });
}
