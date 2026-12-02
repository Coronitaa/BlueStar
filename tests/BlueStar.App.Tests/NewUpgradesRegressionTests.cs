using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Search;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class NewUpgradesRegressionTests
{
    [Fact]
    public async Task BrowseViewModel_QuickPresets_MaxSize_And_ClearAllFilters_WorkCleanly()
    {
        var api = new Mock<IDepotBoxApiClient>();
        var inst = new Mock<IInstanceManager>();
        var parser = new Mock<IDepotBoxArchiveParser>();
        var detector = new Mock<IEngineDetector>();
        var hw = new Mock<IHardwareProfileService>();
        hw.Setup(h => h.GetLocalProfile()).Returns(new HardwareProfile { RamMb = 16384, CpuCores = 8, CpuName = "Ryzen", Gpus = [new DetectedGpuInfo { Name = "RTX 3060", VramMb = 12288, IsDiscrete = true }] });
        hw.Setup(h => h.Evaluate(It.Is<string?>(s => s != null && s.Contains("4 GB")), It.IsAny<string?>()))
            .Returns(new RequirementsEvaluation { Verdict = RequirementsVerdict.MeetsRecommended });
        hw.Setup(h => h.Evaluate(It.Is<string?>(s => s != null && s.Contains("64 GB")), It.IsAny<string?>()))
            .Returns(new RequirementsEvaluation { Verdict = RequirementsVerdict.BelowMinimum });

        var catalogSearch = new Mock<ISteamCatalogSearchService>();

        var items = new List<SearchResult>
        {
            new()
            {
                AppId = 1, Name = "Compact Gem", EstimatedSizeBytes = 3L * 1024 * 1024 * 1024,
                MinimumRequirementsHtml = "Memory: 4 GB RAM", IsRequirementsEnriched = true,
                Requirements = RequirementsVerdict.MeetsRecommended,
                IsCommunityTested = true, IsCommunityTestedEvaluated = true
            },
            new()
            {
                AppId = 2, Name = "Heavy AAA", EstimatedSizeBytes = 85L * 1024 * 1024 * 1024,
                MinimumRequirementsHtml = "Memory: 64 GB RAM", IsRequirementsEnriched = true,
                Requirements = RequirementsVerdict.BelowMinimum,
                IsCommunityTested = false, IsCommunityTestedEvaluated = true
            }
        };

        var pipeline = new Mock<ISearchPipeline>();
        pipeline.Setup(p => p.ExecuteAsync(It.IsAny<SearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SearchResponse { Items = items, TotalCount = items.Count, IsFromLocalCatalog = true });

        var vm = new BrowseViewModel(
            api.Object, inst.Object, parser.Object, detector.Object,
            NullLogger<BrowseViewModel>.Instance,
            catalogSearch: catalogSearch.Object,
            searchPipeline: pipeline.Object,
            hardwareProfileService: hw.Object,
            autoSearch: false);
        await vm.InitTask;

        // 1. Utility ordering puts requirements/rating/content before platform/accessibility
        var keys = vm.FilterGroups.Select(g => g.Key).ToList();
        keys.IndexOf("requirements").Should().BeLessThan(keys.IndexOf("platform"));
        keys.IndexOf("rating").Should().BeLessThan(keys.IndexOf("accessibility"));

        // 2. Hidden Gems preset sets SortHiddenGems and toggles off on second call
        vm.ApplyQuickPreset("hidden_gems");
        await Task.Delay(50);
        vm.ActiveQuickPreset.Should().Be("hidden_gems");
        vm.SelectedSort!.Value.Should().Be(SteamStoreFacets.SortHiddenGems);
        vm.ApplyQuickPreset("hidden_gems");
        vm.ActiveQuickPreset.Should().BeNull();

        // 3. <10 GB quick size filter excludes Heavy AAA (85 GB)
        await vm.RunSearchAsync(reset: true);
        vm.SetMaxSizeGb(10);
        vm.Results.Select(r => r.AppId).Should().Equal(1u);

        // 4. My PC preset keeps only compatible game
        vm.ClearAllFilters();
        vm.ApplyQuickPreset("my_pc");
        await vm.RunSearchAsync(reset: true);
        vm.Results.Select(r => r.AppId).Should().Equal(1u);

        // 5. Community tested preset keeps only verified game
        vm.ClearAllFilters();
        vm.ApplyQuickPreset("community_tested");
        await vm.RunSearchAsync(reset: true);
        vm.Results.Select(r => r.AppId).Should().Equal(1u);

        // 6. Strict Tag AND toggle flips cleanly, reads localized label (not double-prefixed), and ClearAllFilters resets everything
        vm.TagMatchModeLabel.Should().NotContain("String_");
        await vm.ToggleTagMatchMode();
        vm.IsStrictTagAnd.Should().BeTrue();
        vm.ClearAllFilters();
        vm.IsStrictTagAnd.Should().BeFalse();
        vm.SelectedMaxSizeGb.Should().Be(0);
        vm.ActiveQuickPreset.Should().BeNull();
    }

    [Fact]
    public void DownloadsViewModel_QueuedHeroJob_ShowsQueuedSummaryInsteadOfZeroDownloading()
    {
        StaTestHelper.Run(() =>
        {
            var provider = new Mock<IDownloadProvider>();
            var mgr = new DownloadQueueManager(provider.Object, NullLogger<DownloadQueueManager>.Instance);
            var vm = new DownloadsViewModel(mgr);

            var queued = new DownloadJobItem
            {
                Instance = new GameInstance { Name = "Pending Game", InstallPath = @"C:\Games\Pending" },
                JobStatus = DownloadJobStatus.Queued,
                Percentage = 0
            };

            mgr.Queue.Add(queued);
            vm.HeroJob.Should().BeSameAs(queued);
            vm.HeroActiveStageSummary.Should().NotContain("0%");
            vm.QueuedWaitingJobs.Should().BeEmpty();
        });
    }

    [Fact]
    public void DownloadsViewModel_DeduplicatesHeroFromQueue_AndTracksThreeStages()
    {
        StaTestHelper.Run(() =>
        {
            var provider = new Mock<IDownloadProvider>();
            var mgr = new DownloadQueueManager(provider.Object, NullLogger<DownloadQueueManager>.Instance);
            var vm = new DownloadsViewModel(mgr);

            var active = new DownloadJobItem
            {
                Instance = new GameInstance { Name = "Active Game", InstallPath = @"C:\Games\Active" },
                JobStatus = DownloadJobStatus.Downloading,
                Phase = "Downloading",
                Percentage = 42,
                TotalBytes = 2L * 1024 * 1024 * 1024,
                DownloadedBytes = 800L * 1024 * 1024
            };
            var waiting = new DownloadJobItem
            {
                Instance = new GameInstance { Name = "Queued Game", InstallPath = @"C:\Games\Queued" },
                JobStatus = DownloadJobStatus.Queued
            };

            mgr.Queue.Add(active);
            mgr.Queue.Add(waiting);

            vm.HeroJob.Should().BeSameAs(active);
            vm.QueuedWaitingJobs.Should().ContainSingle().Which.Should().BeSameAs(waiting);
            vm.QueueCountBadgeText.Should().Contain("2");
            vm.ActiveStageIndex.Should().Be(0);
            vm.DownloadStagePercent.Should().Be(42);
            vm.VerifyStagePercent.Should().Be(0);
            vm.InstallStagePercent.Should().Be(0);

            active.Phase = "Verifying";
            active.Percentage = 60;
            vm.ActiveStageIndex.Should().Be(1);
            vm.DownloadStagePercent.Should().Be(100);
            vm.VerifyStagePercent.Should().Be(60);
            vm.InstallStagePercent.Should().Be(0);

            active.Phase = "Installing";
            active.Percentage = 85;
            vm.ActiveStageIndex.Should().Be(2);
            vm.DownloadStagePercent.Should().Be(100);
            vm.VerifyStagePercent.Should().Be(100);
            vm.InstallStagePercent.Should().Be(85);
        });
    }

    [Fact]
    public void CommandPaletteViewModel_ExposesArtworkFlag_AndLocalizesExploreSearchRow()
    {
        var palette = new CommandPaletteViewModel();
        palette.Configure(
            () =>
            [
                new CommandPaletteItem("nav_settings", "Ajustes", "Preferencias", "Ir a", "IconSettings", () => { }),
                new CommandPaletteItem("inst_1", "Balatro", "Instalado", "Biblioteca", "IconGamepad", () => { }, ImageUrl: "https://cdn.example/balatro.jpg")
            ],
            _ => { },
            (key, fallback) => key switch
            {
                "String_PaletteSearchExploreFmt" => "Buscar \"{0}\" en Explorar",
                "String_PaletteSearchCatalogDesc" => "Abrir resultados del catálogo",
                "String_NavExplore" => "Explorar",
                _ => fallback
            });

        palette.Open();
        palette.Results.Should().HaveCount(2);
        palette.Results[0].HasImage.Should().BeFalse();
        palette.Results[0].IconKey.Should().Be("IconSettings");
        palette.Results[1].HasImage.Should().BeTrue();

        palette.Query = "bal";
        var searchRow = palette.Results.Single(r => r.Id == "explore_search");
        searchRow.Title.Should().Be("Buscar \"bal\" en Explorar");
        searchRow.Subtitle.Should().Be("Abrir resultados del catálogo");
        searchRow.Category.Should().Be("Explorar");
    }
}
