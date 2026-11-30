using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using BlueStar.Core.Interfaces;

namespace BlueStar.Infrastructure.Mods.Ue4ss;

/// <summary>Turns the GitHub releases JSON of UE4SS-RE/RE-UE4SS into selectable releases (pure, no network).</summary>
public static class Ue4ssReleaseParser
{
    public const string ExperimentalVersion = "experimental";

    /// <summary>The runtime zip: starts with "UE4SS_v". "zDEV-UE4SS_v..." and the config zips are not it.</summary>
    public static bool IsRuntimeAsset(string? name) =>
        !string.IsNullOrEmpty(name) &&
        name.StartsWith("UE4SS_v", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    public static bool IsExperimentalTag(string? tag) =>
        tag?.StartsWith("experimental", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Stable releases (newest first) followed by the experimental prerelease.</summary>
    public static IReadOnlyList<BepInExRelease> Parse(JsonElement releasesArray)
    {
        var stable = new List<BepInExRelease>();
        BepInExRelease? experimental = null;

        if (releasesArray.ValueKind != JsonValueKind.Array) return [];

        foreach (var rel in releasesArray.EnumerateArray())
        {
            var tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (tag.Length == 0) continue;
            if (rel.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;

            var isPre = rel.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
            var experimentalTag = IsExperimentalTag(tag);
            if (isPre && !experimentalTag) continue;
            if (experimentalTag && !tag.Equals("experimental-latest", StringComparison.OrdinalIgnoreCase)) continue;

            if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;

            JsonElement? asset = null;
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (IsRuntimeAsset(name)) { asset = a; break; }
            }
            if (asset is null) continue;

            var url = asset.Value.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            if (url.Length == 0) continue;
            var size = asset.Value.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
            var published = rel.TryGetProperty("published_at", out var pub) && pub.TryGetDateTimeOffset(out var dto)
                ? dto : DateTimeOffset.UtcNow;

            var version = experimentalTag ? ExperimentalVersion : BepInExService.CleanVersionString(tag) ?? tag;
            var item = new BepInExRelease(tag, version, url, "x64", size, published);

            if (experimentalTag) experimental ??= item;
            else stable.Add(item);
        }

        var result = stable.OrderByDescending(r => r.PublishedAt).ToList();
        if (experimental != null) result.Add(experimental);
        return result;
    }
}
