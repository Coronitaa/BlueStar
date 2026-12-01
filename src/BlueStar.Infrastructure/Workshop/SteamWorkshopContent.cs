using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Mods;
using BlueStar.Infrastructure.Steam;

namespace BlueStar.Infrastructure.Workshop;

/// <summary>A subscribed Steam Workshop item folder: &lt;library&gt;/steamapps/workshop/content/&lt;appid&gt;/&lt;itemid&gt;.</summary>
public sealed record SteamWorkshopItem(ulong ItemId, string Folder);

/// <summary>
/// The one place that knows where Steam keeps Workshop content, and when BlueStar deploys into it.
/// <list type="number">
/// <item>Steam stores every subscribed item in <c>&lt;SteamLibrary&gt;/steamapps/workshop/content/&lt;appid&gt;/&lt;itemid&gt;/</c>,
/// in whichever library holds the game (or any other library); <see cref="FindItems"/> scans all libraries from libraryfolders.vdf.</item>
/// <item>Deployment (<c>ModPlacementResolver</c>), in order: Steam emulator settings (steam_settings/mods/&lt;id&gt;), then the engine
/// rules (Unity BepInEx/plugins, Unreal Paks/~mods, a "Mods" folder, known game profiles), then
/// <see cref="OwnContentFolder"/>: games that read the Workshop folder directly find their items there, so when the game sits in a
/// Steam library whose workshop/content/&lt;appid&gt; already exists the item goes to &lt;that folder&gt;/&lt;itemid&gt;, and only then
/// the generic fallbacks.</item>
/// </list>
/// </summary>
public static class SteamWorkshopContent
{
    /// <summary>Item folders for <paramref name="appId"/> in every given library (default: all Steam libraries).</summary>
    public static IReadOnlyList<SteamWorkshopItem> FindItems(uint appId, IEnumerable<string>? libraries = null)
    {
        if (appId == 0) return [];

        var items = new List<SteamWorkshopItem>();
        foreach (var library in (libraries ?? SteamLibraryScanner.GetAllLibraryFolders()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var content = Path.Combine(library, "steamapps", "workshop", "content", appId.ToString());
            if (!Directory.Exists(content)) continue;

            try
            {
                items.AddRange(Directory.EnumerateDirectories(content)
                    .Select(dir => (Dir: dir, Ok: ulong.TryParse(Path.GetFileName(dir), out var id), Id: id))
                    .Where(x => x.Ok)
                    .Select(x => new SteamWorkshopItem(x.Id, x.Dir)));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // An unreadable library only hides its own items.
            }
        }

        return items;
    }

    /// <summary>
    /// <c>steamapps/workshop/content/&lt;appid&gt;</c> of the library holding the instance, only when it already exists
    /// (Steam created it for this game) so a game that never used Workshop is not given a folder it does not read.
    /// </summary>
    public static string? OwnContentFolder(GameInstance instance)
    {
        if (instance.AppId == 0 || string.IsNullOrWhiteSpace(instance.InstallPath)) return null;
        var folder = GameModPathResolver.GetSteamWorkshopContentPath(instance.InstallPath, instance.AppId);
        return folder != null && Directory.Exists(folder) ? folder : null;
    }

    /// <summary>
    /// List row for a subscribed item. The title and preview come from Steam's web API (<see cref="IWorkshopService.GetItemSummariesAsync"/>);
    /// without them the row is named from <paramref name="fallbackNameFormat"/> ("Workshop item {0}", localized by the caller).
    /// </summary>
    public static ModItem ToModItem(SteamWorkshopItem item, WorkshopItemSummary? summary = null, string fallbackNameFormat = "Workshop item {0}") => new()
    {
        Id = $"steam-workshop:{item.ItemId}",
        Name = summary?.Title ?? string.Format(fallbackNameFormat, item.ItemId),
        IconPath = summary?.PreviewUrl,
        Category = "Steam Workshop",
        FilePath = item.Folder,
        SizeBytes = SafeSize(item.Folder)
    };

    private static long SafeSize(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }
}
