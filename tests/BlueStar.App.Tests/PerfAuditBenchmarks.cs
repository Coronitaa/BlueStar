using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BlueStar.App.Controls;
using BlueStar.App.Services;
using BlueStar.App.ViewModels;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Steam;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

/// <summary>Opt-in perf benchmark + non-flaky regression checks for idle, UI, explore, and folder scan optimizations.</summary>
public sealed class PerfAuditBenchmarks
{
    [Fact]
    public async Task DetectSteamAppIdFromFolderAsync_RespectsPriorityDepthAndSizeBounds()
    {
        var root = Path.Combine(Path.GetTempPath(), "bs_appid_unit_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);

            // SmokeAPI fallback at depth 1
            var sub1 = Path.Combine(root, "Sub1");
            Directory.CreateDirectory(sub1);
            await File.WriteAllTextAsync(Path.Combine(sub1, "SmokeAPI.config.json"), "{\"appid\": 111111}");
            Assert.Equal(111111u, await PathHelper.DetectSteamAppIdFromFolderAsync(root));

            // .ini beats SmokeAPI regardless of file order
            await File.WriteAllTextAsync(Path.Combine(sub1, "steam_emu.ini"), "[Settings]\nAppId=222222\n");
            Assert.Equal(222222u, await PathHelper.DetectSteamAppIdFromFolderAsync(root));

            // steam_appid.txt beats .ini
            await File.WriteAllTextAsync(Path.Combine(sub1, "steam_appid.txt"), "333333");
            Assert.Equal(333333u, await PathHelper.DetectSteamAppIdFromFolderAsync(root));

            // Deep nesting beyond depth 4 is ignored cleanly
            var deepRoot = Path.Combine(Path.GetTempPath(), "bs_appid_deep_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(deepRoot);
            var cur = deepRoot;
            for (int d = 0; d < 6; d++)
            {
                cur = Path.Combine(cur, $"d{d}");
                Directory.CreateDirectory(cur);
            }
            await File.WriteAllTextAsync(Path.Combine(cur, "steam_appid.txt"), "444444");
            Assert.Equal(0u, await PathHelper.DetectSteamAppIdFromFolderAsync(deepRoot));
            try { Directory.Delete(deepRoot, true); } catch { }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void SteamDownloadGraphControl_IdleTick_DoesNotStartTimerWhileUnloaded() => StaTestHelper.Run(() =>
    {
        var ctrl = new SteamDownloadGraphControl { Width = 800, Height = 160 };
        ctrl.Measure(new Size(800, 160));
        ctrl.Arrange(new Rect(0, 0, 800, 160));

        var timerField = typeof(SteamDownloadGraphControl).GetField("_renderTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var timer = (DispatcherTimer)timerField.GetValue(ctrl)!;
        Assert.False(timer.IsEnabled);

        var onTick = typeof(SteamDownloadGraphControl).GetMethod("OnRenderTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        onTick.Invoke(ctrl, new object?[] { null, EventArgs.Empty });
        Assert.False(timer.IsEnabled);
    });

    [Fact]
    public void ImageCacheService_NegativeCache_StaysBounded()
    {
        var cache = ImageCacheService.Instance;
        var markMethod = typeof(ImageCacheService).GetMethod("MarkNegativeCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var negField = typeof(ImageCacheService).GetField("_negativeCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var negDict = (System.Collections.ICollection)negField.GetValue(cache)!;

        for (int i = 0; i < 650; i++)
        {
            markMethod.Invoke(cache, new object[] { "neg_bound_test_" + i });
        }

        Assert.True(negDict.Count <= 512, $"Expected bounded negative cache <= 512, got {negDict.Count}");
    }

    [Fact]
    public void Measure_baseline_hotspots_when_env_var_set() => StaTestHelper.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("BLUESTAR_PERF_BENCH") is not { Length: > 0 } outFile) return;

        var lines = new List<string> { $"Timestamp: {DateTimeOffset.Now:O}" };

        // 1. SteamStatusService.CheckStatusNow() (50 iterations)
        using (var steamSvc = new SteamStatusService(NullLogger<SteamStatusService>.Instance))
        {
            steamSvc.CheckStatusNow();
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 50; i++) steamSvc.CheckStatusNow();
            sw.Stop();
            long alloc1 = GC.GetTotalAllocatedBytes(true);
            lines.Add($"SteamStatusService x50: {sw.Elapsed.TotalMilliseconds:F2} ms ({sw.Elapsed.TotalMilliseconds / 50:F3} ms/call), alloc={(alloc1 - alloc0) / 1024.0:F1} KB");
        }

        // 2. SteamDownloadGraphControl idle/redraw ticks (120 ticks at 800x160)
        {
            var ctrl = new SteamDownloadGraphControl { Width = 800, Height = 160 };
            ctrl.Measure(new Size(800, 160));
            ctrl.Arrange(new Rect(0, 0, 800, 160));
            var onTick = typeof(SteamDownloadGraphControl).GetMethod("OnRenderTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            onTick.Invoke(ctrl, new object?[] { null, EventArgs.Empty });
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 120; i++) onTick.Invoke(ctrl, new object?[] { null, EventArgs.Empty });
            sw.Stop();
            long alloc1 = GC.GetTotalAllocatedBytes(true);
            lines.Add($"SteamDownloadGraphControl OnRenderTick x120: {sw.Elapsed.TotalMilliseconds:F2} ms, alloc={(alloc1 - alloc0) / 1024.0:F1} KB");
        }

        // 3. ImageCacheService.LoadImageAsync caller-thread sync block (cache miss with realistic url/appId)
        {
            var cache = ImageCacheService.Instance;
            _ = cache.LoadImageAsync("https://127.0.0.1:1/warmup_1.jpg", 99999991);
            var sw = Stopwatch.StartNew();
            var tasks = new List<Task>(40);
            for (int i = 0; i < 40; i++)
            {
                tasks.Add(cache.LoadImageAsync($"https://127.0.0.1:1/miss_bench_{Guid.NewGuid():N}.jpg", (uint)(99990000 + i)));
            }
            sw.Stop();
            lines.Add($"ImageCacheService.LoadImageAsync caller-sync x40: {sw.Elapsed.TotalMilliseconds:F2} ms ({sw.Elapsed.TotalMilliseconds / 40:F3} ms/call)");
        }

        // 4. BrowseViewModel.RebuildVisible x30 over 500 results (with hidef2p filter active)
        {
            using var vm = new BrowseViewModel(
                new Mock<IDepotBoxApiClient>().Object,
                new Mock<IInstanceManager>().Object,
                new Mock<IDepotBoxArchiveParser>().Object,
                new Mock<IEngineDetector>().Object,
                NullLogger<BrowseViewModel>.Instance,
                autoSearch: false);
            var hideF2P = vm.FilterGroups.FirstOrDefault(g => g.Key == "price")?.AllOptions.FirstOrDefault(o => o.Option.Value == "hidef2p");
            if (hideF2P != null) hideF2P.State = FacetState.Include;

            var fetchedField = typeof(BrowseViewModel).GetField("_fetched", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var fetched = (List<SearchResult>)fetchedField.GetValue(vm)!;
            for (int i = 0; i < 500; i++)
            {
                fetched.Add(new SearchResult
                {
                    AppId = (uint)(1000 + i),
                    Name = $"Game {i}",
                    PriceText = i % 3 == 0 ? "Free To Play" : "$19.99",
                    DiscountPercent = i % 5 == 0 ? 50 : 0,
                    HasWindows = true,
                    ReviewPercent = 85,
                    IsEnriched = i < 400,
                    TagIds = new List<int> { 19, 21 }
                });
            }
            var rebuild = typeof(BrowseViewModel).GetMethod("RebuildVisible", BindingFlags.Instance | BindingFlags.NonPublic)!;
            rebuild.Invoke(vm, null);
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 30; i++) rebuild.Invoke(vm, null);
            sw.Stop();
            long alloc1 = GC.GetTotalAllocatedBytes(true);
            lines.Add($"BrowseViewModel.RebuildVisible (500 items x30): {sw.Elapsed.TotalMilliseconds:F2} ms, alloc={(alloc1 - alloc0) / 1024.0:F1} KB");
        }

        // 5. PathHelper.DetectSteamAppIdFromFolderAsync on a simulated deep game tree with nested files & non-app ini files
        {
            var root = Path.Combine(Path.GetTempPath(), "bs_perf_tree_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var current = root;
                for (int d = 0; d < 7; d++)
                {
                    current = Path.Combine(current, $"Layer_{d}");
                    Directory.CreateDirectory(current);
                    for (int f = 0; f < 10; f++)
                    {
                        File.WriteAllText(Path.Combine(current, $"config_{f}.ini"), "[Engine]\nSomeKey=SomeValue\n");
                    }
                }
                File.WriteAllText(Path.Combine(root, "Layer_0", "steam_emu.ini"), "[Settings]\nAppId=730\n");
                long alloc0 = GC.GetTotalAllocatedBytes(true);
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 10; i++)
                {
                    PathHelper.DetectSteamAppIdFromFolderAsync(root).GetAwaiter().GetResult();
                }
                sw.Stop();
                long alloc1 = GC.GetTotalAllocatedBytes(true);
                lines.Add($"DetectAppIdFromFolderAsync x10: {sw.Elapsed.TotalMilliseconds:F2} ms, alloc={(alloc1 - alloc0) / 1024.0:F1} KB");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        File.WriteAllLines(outFile, lines);
    });
}
