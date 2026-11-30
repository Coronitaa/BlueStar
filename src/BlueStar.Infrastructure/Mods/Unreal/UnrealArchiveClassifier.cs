using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BlueStar.Core.Helpers;

namespace BlueStar.Infrastructure.Mods.Unreal;

/// <summary>One pak-family file: the archive path, and whether it belongs in Paks\LogicMods instead of Paks\~mods.</summary>
public sealed record UnrealPakFile(string Source, string FileName, bool IsLogicMod);

/// <summary>A UE4SS mod folder and its files; <c>Destination</c> is relative to ue4ss\Mods\&lt;Name&gt;.</summary>
public sealed record Ue4ssModPart(string Name, IReadOnlyList<(string Source, string Destination)> Files, bool HasRuntime);

public sealed record UnrealArchiveClassification(IReadOnlyList<UnrealPakFile> Paks, IReadOnlyList<Ue4ssModPart> Ue4ssMods)
{
    public bool HasPaks => Paks.Count > 0;
    public bool HasLogicMods => Paks.Any(p => p.IsLogicMod);
    public bool HasUe4ssMods => Ue4ssMods.Count > 0;
    public bool IsEmpty => !HasPaks && !HasUe4ssMods;
}

/// <summary>
/// Decides, from archive-relative paths alone, which files are native pak mods and which belong to UE4SS mods.
/// Signals for a UE4SS mod: Scripts\*.lua, dlls\main.dll, enabled.txt, a loose .lua, or an explicit Mods\&lt;Name&gt; / ue4ss\Mods\&lt;Name&gt; tree.
/// </summary>
public static class UnrealArchiveClassifier
{
    private static readonly HashSet<string> PakExtensions = new(StringComparer.OrdinalIgnoreCase) { ".pak", ".ucas", ".utoc", ".sig" };
    private static readonly string[] SharedFolders = ["shared"];

    public static UnrealArchiveClassification Classify(IEnumerable<string> relativePaths, string? fallbackModName)
    {
        var paks = new List<UnrealPakFile>();
        var others = new List<(string Source, string[] Segs)>();

        foreach (var raw in relativePaths)
        {
            var segs = raw.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0) continue;
            if (PakExtensions.Contains(Path.GetExtension(segs[^1])))
            {
                var logic = segs[..^1].Any(s => s.Equals("LogicMods", StringComparison.OrdinalIgnoreCase));
                paks.Add(new UnrealPakFile(raw, segs[^1], logic));
            }
            else others.Add((raw, segs));
        }

        // A root is the folder (segments) that holds a mod, plus its display name and whether it came from an explicit Mods\<Name> tree.
        var roots = new Dictionary<string, (string[] Segs, string Name, bool Explicit)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, segs) in others)
        {
            var root = FindRoot(segs);
            if (root == null) continue;
            var key = string.Join('/', root.Value.Segs);
            var (rootSegs, rootName, isExplicit) = root.Value;
            roots.TryAdd(key, (rootSegs, rootName.Length > 0 ? rootName : Safe(fallbackModName), isExplicit));
        }

        var parts = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
        var runtime = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var partNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (source, segs) in others)
        {
            var owner = roots.Values
                .Where(r => r.Segs.Length <= segs.Length - 1 && segs.Take(r.Segs.Length).SequenceEqual(r.Segs, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Segs.Length)
                .Cast<(string[] Segs, string Name, bool Explicit)?>()
                .FirstOrDefault();
            if (owner == null) continue;

            var (rootSegs, name, isExplicit) = owner.Value;
            var inside = segs.Skip(rootSegs.Length).ToArray();
            var looseLua = !isExplicit && inside.Length == 1 && inside[0].EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
            var dest = string.Join('\\', looseLua ? new[] { "Scripts", inside[0] } : inside);

            if (!parts.TryGetValue(name, out var list)) parts[name] = list = [];
            list.Add((source, dest));
            partNames[name] = name;

            var top = inside[0];
            if (top.Equals("Scripts", StringComparison.OrdinalIgnoreCase) || top.Equals("dlls", StringComparison.OrdinalIgnoreCase) ||
                inside[^1].Equals("enabled.txt", StringComparison.OrdinalIgnoreCase) || looseLua)
                runtime.Add(name);
        }

        var mods = parts
            .Select(kv => new Ue4ssModPart(kv.Key, kv.Value, runtime.Contains(kv.Key) && !SharedFolders.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new UnrealArchiveClassification(paks, mods);
    }

    private static (string[] Segs, string Name, bool Explicit)? FindRoot(string[] segs)
    {
        var dirs = segs[..^1];
        var file = segs[^1];

        // Explicit tree: [...\ue4ss]\Mods\<Name>\...
        for (var i = 0; i < dirs.Length - 1; i++)
        {
            if (!dirs[i].Equals("Mods", StringComparison.OrdinalIgnoreCase)) continue;
            var viaUe4ss = i > 0 && dirs[i - 1].Equals("ue4ss", StringComparison.OrdinalIgnoreCase);
            if (viaUe4ss || HasSignature(dirs[(i + 1)..], file))
                return (dirs[..(i + 2)], Safe(dirs[i + 1]), true);
        }

        // Scripts\ or dlls\ marks the mod folder as its parent.
        for (var i = 0; i < dirs.Length; i++)
        {
            if (dirs[i].Equals("Scripts", StringComparison.OrdinalIgnoreCase) || dirs[i].Equals("dlls", StringComparison.OrdinalIgnoreCase))
                return (dirs[..i], i > 0 ? Safe(dirs[i - 1]) : string.Empty, false);
        }

        // Loose .lua / enabled.txt: its own folder is the mod.
        if (file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || file.Equals("enabled.txt", StringComparison.OrdinalIgnoreCase))
            return (dirs, dirs.Length > 0 ? Safe(dirs[^1]) : string.Empty, false);

        return null;
    }

    private static bool HasSignature(string[] dirsBelowName, string file) =>
        dirsBelowName.Any(d => d.Equals("Scripts", StringComparison.OrdinalIgnoreCase) || d.Equals("dlls", StringComparison.OrdinalIgnoreCase)) ||
        file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || file.Equals("enabled.txt", StringComparison.OrdinalIgnoreCase);

    private static string Safe(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Mod" : PathHelper.SanitizeFolderName(name);
}
