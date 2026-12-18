using System.ComponentModel;
using BlueStar.Infrastructure.Storage;

namespace BlueStar.App.Services;

/// <summary>One selectable page variant. <see cref="NameKey"/> is the localized display name.</summary>
public sealed record PageVariant(string Id, string NameKey);

/// <summary>A page that has variants, e.g. "home". <see cref="Options"/> excludes "auto"; the first one is the free default.</summary>
public sealed record PageSection(string Id, string NameKey, IReadOnlyList<PageVariant> Options);

/// <summary>Catalog of page variants and the per-shell-layout defaults. Ids are saved in settings, so they never change.</summary>
public static class PageLayoutCatalog
{
    public const string Auto = "auto";
    public const string Home = "home", Explore = "explore", Library = "library", Instance = "instance", Downloads = "downloads", BigPicture = "bigpicture";

    public static IReadOnlyList<PageSection> Sections { get; } =
    [
        new(Home, "String_PageSectionHome", [V(Home, "panel"), V(Home, "featured"), V(Home, "compact")]),
        new(Explore, "String_PageSectionExplore", [V(Explore, "grid"), V(Explore, "compact")]),
        new(Library, "String_PageSectionLibrary", [V(Library, "compact"), V(Library, "large"), V(Library, "list")]),
        new(Instance, "String_PageSectionInstance", [V(Instance, "side"), V(Instance, "top"), V(Instance, "immersive")]),
        new(Downloads, "String_PageSectionDownloads", [V(Downloads, "split"), V(Downloads, "stacked")]),
        new(BigPicture, "String_PageSectionBigPicture", [V(BigPicture, "horizon"), V(BigPicture, "steam"), V(BigPicture, "inline"), V(BigPicture, "spotlight"), V(BigPicture, "dock")]),
    ];

    // Keys are per section ("String_PageVariantHomeCompact") because "compact" reads differently on each page.
    private static PageVariant V(string section, string id) =>
        new(id, "String_PageVariant" + char.ToUpperInvariant(section[0]) + section[1..] + char.ToUpperInvariant(id[0]) + id[1..]);

    /// <summary>What a section looks like for a shell layout when the user left it on automatic.</summary>
    public static string DefaultFor(string section, string shellLayout) => (shellLayout, section) switch
    {
        ("theater", Home) => "featured",
        ("theater", Library) => "compact",
        ("theater", Instance) => "immersive",
        ("compact", Home) => "compact",
        ("compact", Explore) => "compact",
        ("compact", Library) => "compact",
        _ => Sections.FirstOrDefault(s => s.Id == section)?.Options[0].Id ?? "",
    };

    /// <summary>The choice if it is a known variant of the section, otherwise null (unknown ids mean automatic).</summary>
    public static string? Known(string section, string? id) =>
        Sections.FirstOrDefault(s => s.Id == section)?.Options.FirstOrDefault(o => o.Id == id)?.Id;
}

/// <summary>
/// The variant each page shows right now. Views bind to the singleton <see cref="Current"/> (it exists before the service is built,
/// holding the free defaults) and switch live. <see cref="Library"/> is null for non-members, so the library keeps the user's own view mode.
/// </summary>
public sealed class PageLayoutState : INotifyPropertyChanged
{
    public static PageLayoutState Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Home { get; private set; } = "panel";
    public string Explore { get; private set; } = "grid";
    public string? Library { get; private set; }
    public string Instance { get; private set; } = "side";
    public string Downloads { get; private set; } = "split";
    public string BigPicture { get; private set; } = "horizon";

    internal void Set(string section, string? value)
    {
        switch (section)
        {
            case PageLayoutCatalog.Home when Home != value: Home = value ?? "panel"; break;
            case PageLayoutCatalog.Explore when Explore != value: Explore = value ?? "grid"; break;
            case PageLayoutCatalog.Library when Library != value: Library = value; break;
            case PageLayoutCatalog.Instance when Instance != value: Instance = value ?? "side"; break;
            case PageLayoutCatalog.Downloads when Downloads != value: Downloads = value ?? "split"; break;
            case PageLayoutCatalog.BigPicture when BigPicture != value:
                BigPicture = value ?? "horizon";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BigPicture)));
                return;
            default: return;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(char.ToUpperInvariant(section[0]) + section[1..]));
    }
}

/// <summary>Resolves the effective page variants (saved choice, else the shell layout's default; free defaults without BLU) and keeps <see cref="PageLayoutState.Current"/> live.</summary>
public sealed class PageLayoutService : IDisposable
{
    private readonly AppSettingsService _settings;
    private readonly AppearanceService _appearance;
    // Membership comes from AppearanceService.MembershipChanged (MainViewModel reports it at startup); free until then.
    private bool _isMember;

    public PageLayoutService(AppSettingsService settings, AppearanceService appearance)
    {
        _settings = settings;
        _appearance = appearance;
        _appearance.LayoutChanged += OnShellChanged;
        _appearance.MembershipChanged += OnMembershipChanged;
        // Older files keep one choice per section; they belong to the saved distribution.
        _ = _settings.MigratePageLayoutsAsync(_settings.LayoutId ?? _appearance.LayoutId);
        Publish();
    }

    public bool IsMember => _isMember;

    /// <summary>The distribution (shell layout) in use; plain section calls apply to it.</summary>
    public string ActiveDistribution => _appearance.LayoutId;

    /// <summary>Settings key of a choice: each distribution keeps its own section variants.</summary>
    public static string Key(string distribution, string section) => distribution + "/" + section;

    /// <summary>What the user picked for the section in the distribution in use, "auto" when nothing or an unknown id is saved.</summary>
    public string Selected(string section) => Selected(_appearance.LayoutId, section);

    public string Selected(string distribution, string section) =>
        _settings.PageLayouts.TryGetValue(Key(distribution, section), out var id) && PageLayoutCatalog.Known(section, id) is { } known ? known : PageLayoutCatalog.Auto;

    /// <summary>The variant the page shows: the saved one for the active distribution, else that distribution's default, else (not a member) the free default.</summary>
    public string Effective(string section) => Effective(_appearance.LayoutId, section);

    public string Effective(string distribution, string section)
    {
        if (!IsMember) return PageLayoutCatalog.DefaultFor(section, "classic");
        var chosen = Selected(distribution, section);
        return chosen != PageLayoutCatalog.Auto ? chosen : PageLayoutCatalog.DefaultFor(section, distribution);
    }

    public Task SetAsync(string section, string? variantId) => SetAsync(_appearance.LayoutId, section, variantId);

    public async Task SetAsync(string distribution, string section, string? variantId)
    {
        await _settings.SetPageLayoutAsync(Key(distribution, section), variantId).ConfigureAwait(false);
        Publish();
    }

    private void OnShellChanged(object? sender, EventArgs e) => Publish();

    private void OnMembershipChanged(bool isActive)
    {
        _isMember = isActive;
        Publish();
    }

    private void Publish()
    {
        foreach (var s in PageLayoutCatalog.Sections)
            PageLayoutState.Current.Set(s.Id, s.Id == PageLayoutCatalog.Library && !IsMember ? null : Effective(s.Id));
    }

    public void Dispose()
    {
        _appearance.LayoutChanged -= OnShellChanged;
        _appearance.MembershipChanged -= OnMembershipChanged;
    }
}
