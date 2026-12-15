using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Detects local PC hardware (DXGI GPU/VRAM, CPU, RAM) completely offline and compares it against
/// Steam <c>pc_requirements</c> using the embedded <c>hardware_scores.json</c> table.
/// </summary>
public sealed class HardwareProfileService : IHardwareProfileService
{
    private readonly ILogger<HardwareProfileService>? _logger;
    private readonly ScoreCatalog _scores;
    private readonly Lazy<HardwareProfile> _localProfile;

    public HardwareProfileService(ILogger<HardwareProfileService>? logger = null)
    {
        _logger = logger;
        _scores = LoadScoreCatalog();
        _localProfile = new Lazy<HardwareProfile>(DetectHardware);
    }

    internal HardwareProfileService(HardwareProfile fixedProfile, ILogger<HardwareProfileService>? logger = null)
    {
        _logger = logger;
        _scores = LoadScoreCatalog();
        _localProfile = new Lazy<HardwareProfile>(() => fixedProfile);
    }

    public HardwareProfile GetLocalProfile() => _localProfile.Value;

    public (ParsedRequirementTier? Minimum, ParsedRequirementTier? Recommended) ParseSteamRequirements(string? minimumHtml, string? recommendedHtml)
    {
        var min = ParseTier(minimumHtml);
        var rec = ParseTier(recommendedHtml);
        return (min, rec);
    }

    public RequirementsEvaluation Evaluate(string? minimumHtml, string? recommendedHtml)
    {
        var (min, rec) = ParseSteamRequirements(minimumHtml, recommendedHtml);
        if (min == null && rec == null)
        {
            return new RequirementsEvaluation
            {
                Verdict = RequirementsVerdict.Unknown,
                UnknownReason = "No structured system requirements available."
            };
        }

        var local = GetLocalProfile();
        var minComparisons = min != null ? BuildComparisons(local, min) : [];
        var recComparisons = rec != null ? BuildComparisons(local, rec) : [];

        var meetsMin = min != null ? EvaluateTier(minComparisons) : (bool?)null;
        var meetsRec = rec != null ? EvaluateTier(recComparisons) : (bool?)null;

        RequirementsVerdict verdict;
        if (meetsMin == false)
        {
            verdict = RequirementsVerdict.BelowMinimum;
        }
        else if (meetsRec == true)
        {
            verdict = RequirementsVerdict.MeetsRecommended;
        }
        else if (meetsMin == true)
        {
            verdict = RequirementsVerdict.MeetsMinimum;
        }
        else if (meetsRec == false)
        {
            verdict = RequirementsVerdict.MeetsMinimum;
        }
        else
        {
            verdict = RequirementsVerdict.Unknown;
        }

        return new RequirementsEvaluation
        {
            Verdict = verdict,
            Minimum = min,
            Recommended = rec,
            MinimumComponents = minComparisons,
            RecommendedComponents = recComparisons,
            UnknownReason = verdict == RequirementsVerdict.Unknown ? "Could not match hardware components." : null
        };
    }

    private static bool? EvaluateTier(IReadOnlyList<RequirementComponentComparison> comparisons)
    {
        if (comparisons.Count == 0) return null;
        bool hasAnyDecided = false;
        foreach (var c in comparisons)
        {
            if (c.Meets == false) return false;
            if (c.Meets == true) hasAnyDecided = true;
        }
        return hasAnyDecided ? true : null;
    }

    private List<RequirementComponentComparison> BuildComparisons(HardwareProfile local, ParsedRequirementTier tier)
    {
        var list = new List<RequirementComponentComparison>();

        if (tier.MinRamGb.HasValue)
        {
            bool? meets = local.RamGb > 0 ? local.RamGb >= tier.MinRamGb.Value : null;
            int? delta = local.RamGb > 0 && tier.MinRamGb.Value > 0
                ? (int)Math.Round((local.RamGb - tier.MinRamGb.Value) * 100.0 / tier.MinRamGb.Value)
                : null;
            list.Add(new RequirementComponentComparison
            {
                Component = "RAM",
                LocalValue = local.RamGb > 0 ? $"{local.RamGb} GB" : "-",
                RequiredValue = $"{tier.MinRamGb.Value} GB",
                Meets = meets,
                DeltaPercent = delta,
                IsEstimated = false
            });
        }

        if (!string.IsNullOrWhiteSpace(tier.RawGraphics))
        {
            var gpu = local.PrimaryGpu;
            bool? meets = null;
            int? delta = null;
            if (gpu?.MatchedScore is int localScore && tier.RequiredGpuScore is int reqScore && reqScore > 0)
            {
                meets = localScore >= reqScore;
                delta = (int)Math.Round((localScore - reqScore) * 100.0 / reqScore);
            }
            else if (gpu != null && tier.MinVramGb.HasValue && gpu.VramMb > 0)
            {
                int reqMb = tier.MinVramGb.Value * 1024;
                meets = gpu.VramMb >= reqMb;
                delta = (int)Math.Round((gpu.VramMb - reqMb) * 100.0 / reqMb);
            }

            list.Add(new RequirementComponentComparison
            {
                Component = "GPU",
                LocalValue = gpu != null ? (gpu.VramMb > 0 ? $"{gpu.Name} ({Math.Round(gpu.VramMb / 1024.0, 1)} GB)" : gpu.Name) : "-",
                RequiredValue = tier.RawGraphics!,
                Meets = meets,
                DeltaPercent = delta,
                IsEstimated = true
            });
        }

        if (!string.IsNullOrWhiteSpace(tier.RawProcessor))
        {
            bool? meets = null;
            int? delta = null;
            if (local.CpuScore is int localCpu && tier.RequiredCpuScore is int reqCpu && reqCpu > 0)
            {
                meets = localCpu >= reqCpu;
                delta = (int)Math.Round((localCpu - reqCpu) * 100.0 / reqCpu);
            }

            list.Add(new RequirementComponentComparison
            {
                Component = "CPU",
                LocalValue = !string.IsNullOrWhiteSpace(local.CpuName) ? local.CpuName : "-",
                RequiredValue = tier.RawProcessor!,
                Meets = meets,
                DeltaPercent = delta,
                IsEstimated = true
            });
        }

        return list;
    }

    private ParsedRequirementTier? ParseTier(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        var plain = WebUtility.HtmlDecode(
            Regex.Replace(html, @"<(?:br|li|/li|/p|/div)[^>]*>", "\n", RegexOptions.IgnoreCase));
        plain = Regex.Replace(plain, @"<[^>]+>", " ");

        string? cpu = null;
        string? gpu = null;
        int? ramGb = null;
        int? vramGb = null;
        long? storageBytes = null;

        foreach (var rawLine in plain.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = Regex.Replace(rawLine, @"\s+", " ").Trim();
            if (TryExtractAfterLabel(line, ["Processor:", "Procesador:", "CPU:"], out var cpuVal))
                cpu = cpuVal;
            else if (TryExtractAfterLabel(line, ["Graphics:", "Gráficos:", "Video Card:", "Tarjeta gráfica:", "GPU:"], out var gpuVal))
                gpu = gpuVal;
            else if (TryExtractAfterLabel(line, ["Memory:", "Memoria:", "RAM:"], out var memVal))
                ramGb = ParseRamGb(memVal);
            else if (TryExtractAfterLabel(line, ["Storage:", "Almacenamiento:", "Hard Drive:", "Disco duro:"], out var stoVal))
                storageBytes = ParseStorageBytes(stoVal);
        }

        if (gpu != null)
        {
            vramGb = ParseRamGb(gpu);
        }

        if (cpu == null && gpu == null && !ramGb.HasValue && !storageBytes.HasValue)
            return null;

        var (cpuScore, matchedCpu, cpuEst) = MatchComponent(cpu, _scores.Cpus);
        var (gpuScore, matchedGpu, gpuEst) = MatchComponent(gpu, _scores.Gpus);

        return new ParsedRequirementTier
        {
            RawProcessor = cpu,
            RawGraphics = gpu,
            MinRamGb = ramGb,
            MinVramGb = vramGb,
            StorageBytes = storageBytes,
            RequiredCpuScore = cpuScore,
            MatchedCpuName = matchedCpu,
            CpuEstimated = cpuEst,
            RequiredGpuScore = gpuScore,
            MatchedGpuName = matchedGpu,
            GpuEstimated = gpuEst
        };
    }

    private static bool TryExtractAfterLabel(string line, string[] labels, out string value)
    {
        foreach (var label in labels)
        {
            var idx = line.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                value = line[(idx + label.Length)..].Trim();
                return !string.IsNullOrWhiteSpace(value);
            }
        }
        value = string.Empty;
        return false;
    }

    internal static int? ParseRamGb(string text)
    {
        var gb = Regex.Match(text, @"(\d+(?:[.,]\d+)?)\s*GB", RegexOptions.IgnoreCase);
        if (gb.Success && double.TryParse(gb.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var valGb))
            return Math.Max(1, (int)Math.Round(valGb));

        var mb = Regex.Match(text, @"(\d+)\s*MB", RegexOptions.IgnoreCase);
        if (mb.Success && int.TryParse(mb.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var valMb))
            return Math.Max(1, (int)Math.Round(valMb / 1024.0));

        return null;
    }

    internal static long? ParseStorageBytes(string text)
    {
        var gb = Regex.Match(text, @"(\d+(?:[.,]\d+)?)\s*GB", RegexOptions.IgnoreCase);
        if (gb.Success && double.TryParse(gb.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var valGb))
            return (long)(valGb * 1024L * 1024L * 1024L);

        var mb = Regex.Match(text, @"(\d+)\s*MB", RegexOptions.IgnoreCase);
        if (mb.Success && long.TryParse(mb.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var valMb))
            return valMb * 1024L * 1024L;

        return null;
    }

    private static (int? Score, string? MatchedName, bool Estimated) MatchComponent(string? raw, IReadOnlyList<ScoreEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(raw) || entries.Count == 0)
            return (null, null, false);

        // Steam often lists "AMD / NVIDIA" alternatives separated by "/" or "or"; take the lowest matching option for minimum comparison
        var candidates = Regex.Split(raw, @"\s*(?:/|\bor\b|\bo\b|,)\s*", RegexOptions.IgnoreCase)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        if (candidates.Count == 0) candidates.Add(raw);

        int? bestMinScore = null;
        string? matchedName = null;
        bool estimated = false;

        foreach (var cand in candidates)
        {
            var normalized = cand.ToLowerInvariant();
            foreach (var entry in entries)
            {
                if (entry.Patterns.Any(p => normalized.Contains(p, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!bestMinScore.HasValue || entry.Score < bestMinScore.Value)
                    {
                        bestMinScore = entry.Score;
                        matchedName = entry.Name;
                        estimated = true;
                    }
                    break;
                }
            }
        }

        return (bestMinScore, matchedName, estimated);
    }

    private HardwareProfile DetectHardware()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return DetectWindowsHardware();
            return DetectLinuxHardware();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Hardware detection failed; returning empty profile");
            return new HardwareProfile { CpuCores = Environment.ProcessorCount };
        }
    }

    private HardwareProfile DetectWindowsHardware()
    {
        string cpuName = string.Empty;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                cpuName = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? string.Empty;
            }
        }
        catch { }

        int ramMb = 0;
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
                ramMb = (int)(mem.ullTotalPhys / (1024UL * 1024UL));
        }
        catch { }

        var gpus = DetectWindowsDxgiGpus();
        var (cpuScore, matchedCpu, cpuEst) = MatchComponent(cpuName, _scores.Cpus);

        return new HardwareProfile
        {
            CpuName = cpuName,
            CpuCores = Environment.ProcessorCount,
            CpuScore = cpuScore,
            MatchedCpuName = matchedCpu,
            CpuEstimated = cpuEst,
            RamMb = ramMb,
            Gpus = gpus,
            OperatingSystem = Environment.OSVersion.VersionString,
            DetectedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private HardwareProfile DetectLinuxHardware()
    {
        string cpuName = string.Empty;
        int ramMb = 0;

        try
        {
            if (File.Exists("/proc/cpuinfo"))
            {
                var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.OrdinalIgnoreCase));
                if (line != null && line.Contains(':'))
                    cpuName = line.Split(':', 2)[1].Trim();
            }
        }
        catch { }

        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.OrdinalIgnoreCase));
                if (line != null)
                {
                    var m = Regex.Match(line, @"(\d+)");
                    if (m.Success && long.TryParse(m.Groups[1].Value, out var kb))
                        ramMb = (int)(kb / 1024L);
                }
            }
        }
        catch { }

        var (cpuScore, matchedCpu, cpuEst) = MatchComponent(cpuName, _scores.Cpus);
        return new HardwareProfile
        {
            CpuName = cpuName,
            CpuCores = Environment.ProcessorCount,
            CpuScore = cpuScore,
            MatchedCpuName = matchedCpu,
            CpuEstimated = cpuEst,
            RamMb = ramMb,
            OperatingSystem = Environment.OSVersion.VersionString,
            DetectedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private List<DetectedGpuInfo> DetectWindowsDxgiGpus()
    {
        var result = new List<DetectedGpuInfo>();
        if (!OperatingSystem.IsWindows()) return result;

        var factoryGuid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(ref factoryGuid, out var factoryPtr) != 0 || factoryPtr == IntPtr.Zero)
            return result;

        try
        {
            // IDXGIFactory1 vtable: QueryInterface(0), AddRef(1), Release(2), ..., EnumAdapters1(12)
            var factoryVtbl = Marshal.ReadIntPtr(factoryPtr);
            var enumAdapters1Ptr = Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size);
            var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(enumAdapters1Ptr);

            for (uint i = 0; i < 8; i++)
            {
                if (enumAdapters1(factoryPtr, i, out var adapterPtr) != 0 || adapterPtr == IntPtr.Zero)
                    break;
                try
                {
                    // IDXGIAdapter1 vtable: GetDesc1 is index 10
                    var adapterVtbl = Marshal.ReadIntPtr(adapterPtr);
                    var getDesc1Ptr = Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size);
                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(getDesc1Ptr);
                    if (getDesc1(adapterPtr, out var desc) == 0)
                    {
                        // Skip Microsoft Basic Render Driver (software adapter flag 0x2)
                        if ((desc.Flags & 0x2) != 0) continue;
                        var name = desc.Description?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        int vramMb = (int)(desc.DedicatedVideoMemory.ToUInt64() / (1024UL * 1024UL));
                        bool isDiscrete = desc.VendorId is 0x10DE or 0x1002 || vramMb >= 1024;
                        var (score, matched, est) = MatchComponent(name, _scores.Gpus);

                        result.Add(new DetectedGpuInfo
                        {
                            Name = name,
                            VendorId = desc.VendorId,
                            DeviceId = desc.DeviceId,
                            VramMb = vramMb,
                            IsDiscrete = isDiscrete,
                            Source = "dxgi",
                            MatchedScore = score,
                            MatchedName = matched,
                            IsEstimated = est
                        });
                    }
                }
                finally
                {
                    Marshal.Release(adapterPtr);
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "DXGI GPU enumeration failed");
        }
        finally
        {
            Marshal.Release(factoryPtr);
        }

        // Put discrete/highest-VRAM GPU first
        return result
            .OrderByDescending(g => g.IsDiscrete)
            .ThenByDescending(g => g.VramMb)
            .ToList();
    }

    private ScoreCatalog LoadScoreCatalog()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("hardware_scores.json");
            if (stream != null)
            {
                var parsed = JsonSerializer.Deserialize<ScoreCatalog>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (parsed != null) return parsed;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not load embedded hardware_scores.json");
        }
        return new ScoreCatalog();
    }

    private sealed class ScoreCatalog
    {
        public List<ScoreEntry> Gpus { get; set; } = [];
        public List<ScoreEntry> Cpus { get; set; } = [];
    }

    private sealed class ScoreEntry
    {
        public List<string> Patterns { get; set; } = [];
        public int Score { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapter, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DXGI_ADAPTER_DESC1 pDesc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public LUID AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }
}
