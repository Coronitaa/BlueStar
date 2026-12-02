using BlueStar.Core.Models;
using BlueStar.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class HardwareProfileServiceTests
{
    private static HardwareProfile MakeProfile(string cpuName, int cpuScore, string gpuName, int gpuScore, int vramMb, int ramMb)
        => new()
        {
            CpuName = cpuName,
            CpuCores = 8,
            CpuScore = cpuScore,
            MatchedCpuName = cpuName,
            RamMb = ramMb,
            Gpus =
            [
                new DetectedGpuInfo
                {
                    Name = gpuName,
                    VramMb = vramMb,
                    IsDiscrete = true,
                    Source = "test",
                    MatchedScore = gpuScore,
                    MatchedName = gpuName
                }
            ]
        };

    [Fact]
    public void ParseSteamRequirements_ParsesEnglishAndSpanishHtml()
    {
        var svc = new HardwareProfileService(
            MakeProfile("AMD Ryzen 5 5600X", 60, "NVIDIA GeForce RTX 3060", 62, 12288, 16384),
            NullLogger<HardwareProfileService>.Instance);

        var enMin = "<strong>Minimum:</strong><ul><li><strong>OS:</strong> Windows 10</li><li><strong>Processor:</strong> Intel Core i5-8400 / AMD Ryzen 5 2600</li><li><strong>Memory:</strong> 8 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce GTX 1060 6GB</li><li><strong>Storage:</strong> 45 GB available space</li></ul>";
        var esRec = "<strong>Recomendado:</strong><ul><li><strong>Procesador:</strong> AMD Ryzen 5 5600X</li><li><strong>Memoria:</strong> 16 GB de RAM</li><li><strong>Gráficos:</strong> NVIDIA GeForce RTX 3070</li><li><strong>Almacenamiento:</strong> 50 GB de espacio disponible</li></ul>";

        var (min, rec) = svc.ParseSteamRequirements(enMin, esRec);

        min.Should().NotBeNull();
        min!.MinRamGb.Should().Be(8);
        min.RequiredGpuScore.Should().NotBeNull();
        min.RequiredCpuScore.Should().NotBeNull();
        min.StorageBytes.Should().Be(45L * 1024 * 1024 * 1024);

        rec.Should().NotBeNull();
        rec!.MinRamGb.Should().Be(16);
        rec.RequiredGpuScore.Should().BeGreaterThan(min.RequiredGpuScore!.Value);
    }

    [Fact]
    public void Evaluate_ReturnsMeetsRecommended_WhenHardwareExceedsRecommended()
    {
        var svc = new HardwareProfileService(
            MakeProfile("AMD Ryzen 7 7800X3D", 88, "NVIDIA GeForce RTX 4080", 92, 16384, 32768),
            NullLogger<HardwareProfileService>.Instance);

        var min = "<ul><li><strong>Processor:</strong> Intel Core i5-8400</li><li><strong>Memory:</strong> 8 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce GTX 1060</li></ul>";
        var rec = "<ul><li><strong>Processor:</strong> Intel Core i7-10700K</li><li><strong>Memory:</strong> 16 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce RTX 3060</li></ul>";

        var eval = svc.Evaluate(min, rec);

        eval.Verdict.Should().Be(RequirementsVerdict.MeetsRecommended);
        eval.RecommendedComponents.Should().NotBeEmpty();
        eval.RecommendedComponents.Should().OnlyContain(c => c.Meets == true);
    }

    [Fact]
    public void Evaluate_ReturnsMeetsMinimum_WhenBetweenMinimumAndRecommended()
    {
        var svc = new HardwareProfileService(
            MakeProfile("Intel Core i5-10400", 52, "NVIDIA GeForce GTX 1660 Super", 46, 6144, 16384),
            NullLogger<HardwareProfileService>.Instance);

        var min = "<ul><li><strong>Processor:</strong> Intel Core i5-8400</li><li><strong>Memory:</strong> 8 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce GTX 1060</li></ul>";
        var rec = "<ul><li><strong>Processor:</strong> AMD Ryzen 7 7800X3D</li><li><strong>Memory:</strong> 32 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce RTX 4080</li></ul>";

        var eval = svc.Evaluate(min, rec);

        eval.Verdict.Should().Be(RequirementsVerdict.MeetsMinimum);
        eval.MinimumComponents.Should().OnlyContain(c => c.Meets != false);
    }

    [Fact]
    public void Evaluate_ReturnsBelowMinimum_WhenRamOrGpuIsInsufficient()
    {
        var svc = new HardwareProfileService(
            MakeProfile("Intel Core i3-8100", 28, "NVIDIA GeForce GTX 750 Ti", 18, 2048, 4096),
            NullLogger<HardwareProfileService>.Instance);

        var min = "<ul><li><strong>Processor:</strong> AMD Ryzen 5 3600</li><li><strong>Memory:</strong> 16 GB RAM</li><li><strong>Graphics:</strong> NVIDIA GeForce RTX 2060</li></ul>";

        var eval = svc.Evaluate(min, null);

        eval.Verdict.Should().Be(RequirementsVerdict.BelowMinimum);
        eval.MinimumComponents.Should().Contain(c => c.Meets == false);
    }

    [Fact]
    public void Evaluate_ReturnsUnknown_WhenHtmlMissing()
    {
        var svc = new HardwareProfileService(
            MakeProfile("AMD Ryzen 5 5600X", 60, "NVIDIA GeForce RTX 3060", 62, 12288, 16384),
            NullLogger<HardwareProfileService>.Instance);

        var eval = svc.Evaluate(null, string.Empty);

        eval.Verdict.Should().Be(RequirementsVerdict.Unknown);
        eval.UnknownReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void GetLocalProfile_CompletesSafelyOnHost()
    {
        var svc = new HardwareProfileService(NullLogger<HardwareProfileService>.Instance);
        var profile = svc.GetLocalProfile();

        profile.Should().NotBeNull();
        profile.CpuCores.Should().BeGreaterThan(0);
        profile.RamMb.Should().BeGreaterThan(0);
    }
}
