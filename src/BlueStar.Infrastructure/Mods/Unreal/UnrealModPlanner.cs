using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Mods.Installation;
using BlueStar.Infrastructure.Mods.Ue4ss;

namespace BlueStar.Infrastructure.Mods.Unreal;

/// <summary>
/// Routes Unreal archives that carry UE4SS mods and/or LogicMods paks:
/// UE4SS mods go to ue4ss\Mods\&lt;Name&gt; (plus enabled.txt), LogicMods paks to Content\Paks\LogicMods, other paks to ~mods.
/// Pak-only archives are left to the regular rules.
/// </summary>
internal static class UnrealModPlanner
{
    public const string RequiredLoaderUe4ss = "UE4SS";

    public static ModInstallPlan? TryPlan(GameInstance instance, string stagingDirectory, ModPlacementHints hints)
    {
        var install = instance.InstallPath;
        var target = Ue4ssPaths.ResolveTarget(install);
        if (target == null && instance.Engine?.Type != EngineType.UnrealEngine) return null;

        var files = Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(stagingDirectory, f)).ToList();
        var cls = UnrealArchiveClassifier.Classify(files, hints.ModName);
        if (!cls.HasUe4ssMods && !cls.HasLogicMods) return null;

        return Build(install, stagingDirectory, target, cls);
    }

    /// <summary>Pure placement given a classification and the resolved executable folder (null when unknown).</summary>
    public static ModInstallPlan Build(string installPath, string stagingDirectory, UnrealTarget? target, UnrealArchiveClassification cls)
    {
        var ops = new List<ModFileOperation>();
        var low = false;

        if (cls.HasUe4ssMods)
        {
            string modsRel;
            if (target != null) modsRel = Path.GetRelativePath(installPath, Ue4ssPaths.ModsDirectory(target.Directory));
            else { modsRel = Path.Combine("ue4ss", "Mods"); low = true; }

            var enabledSource = EnsureEnabledMarker();
            foreach (var mod in cls.Ue4ssMods)
            {
                var hasEnabled = false;
                foreach (var (source, dest) in mod.Files)
                {
                    var platformDest = dest.Replace('\\', Path.DirectorySeparatorChar);
                    ops.Add(new ModFileOperation(Path.Combine(stagingDirectory, source), Path.Combine(modsRel, mod.Name, platformDest)));
                    hasEnabled |= platformDest.Equals("enabled.txt", StringComparison.OrdinalIgnoreCase);
                }
                if (mod.HasRuntime && !hasEnabled)
                    ops.Add(new ModFileOperation(enabledSource, Path.Combine(modsRel, mod.Name, "enabled.txt")));
            }
        }

        if (cls.HasPaks)
        {
            string? paksRel = null;
            if (target != null) paksRel = Path.GetRelativePath(installPath, target.PaksDirectory);
            else if (Directory.Exists(installPath))
            {
                var found = new InstallTree(installPath).FindContentPaks();
                if (found != null) paksRel = found;
            }
            if (paksRel == null) { paksRel = Path.Combine("Content", "Paks"); low = true; }

            foreach (var pak in cls.Paks)
            {
                ops.Add(new ModFileOperation(Path.Combine(stagingDirectory, pak.Source),
                    Path.Combine(paksRel, pak.IsLogicMod ? "LogicMods" : "~mods", pak.FileName)));
            }
        }

        var installed = target != null && Ue4ssPaths.IsInstalled(target.Directory);
        var needsLoader = cls.HasUe4ssMods && !installed;
        return new ModInstallPlan
        {
            Strategy = "UnrealUe4ss",
            Confidence = low ? PlacementConfidence.Low : needsLoader ? PlacementConfidence.Medium : PlacementConfidence.High,
            Reason = low
                ? "The Unreal executable folder was not found. Check the destination before installing."
                : "Unreal mod: UE4SS mods go to ue4ss\\Mods, paks to Content\\Paks (~mods or LogicMods).",
            RequiredLoader = needsLoader ? RequiredLoaderUe4ss : null,
            Operations = ops.GroupBy(o => o.RelativeDestination, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList()
        };
    }

    private static string EnsureEnabledMarker()
    {
        var path = Path.Combine(Path.GetTempPath(), "BlueStar", "ue4ss-enabled.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) File.WriteAllText(path, string.Empty);
        return path;
    }
}
