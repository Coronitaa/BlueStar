using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

public sealed record CommandPaletteItem(
    string Id,
    string Title,
    string Subtitle,
    string Category,
    string IconKey,
    Action Execute,
    string? ImageUrl = null,
    string IconColorHex = "#38BDF8")
{
    public bool HasImage => !string.IsNullOrWhiteSpace(ImageUrl);
    public string IconBgHex => IconColorHex.Length == 7 && IconColorHex[0] == '#'
        ? "#1F" + IconColorHex[1..]
        : "#1A2230";
}

/// <summary>
/// Global Ctrl+K Command Palette searching library instances, navigation routes, Explore queries, and actions.
/// </summary>
public partial class CommandPaletteViewModel : ObservableObject
{
    private Func<IReadOnlyList<CommandPaletteItem>>? _provider;
    private Action<string>? _exploreSearchHandler;
    private Func<string, string, string>? _localizer;
    private IReadOnlyList<CommandPaletteItem> _allItems = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private int _selectedIndex;

    public ObservableCollection<CommandPaletteItem> Results { get; } = [];

    partial void OnQueryChanged(string value) => RebuildResults();

    public void Configure(
        Func<IReadOnlyList<CommandPaletteItem>> provider,
        Action<string> exploreSearchHandler,
        Func<string, string, string>? localizer = null)
    {
        _provider = provider;
        _exploreSearchHandler = exploreSearchHandler;
        _localizer = localizer;
    }

    private string L(string key, string fallback)
    {
        if (_localizer != null) return _localizer(key, fallback);
        try
        {
            if (System.Windows.Application.Current?.TryFindResource(key) is string text && !string.IsNullOrEmpty(text))
                return text;
        }
        catch { }
        return fallback;
    }

    [RelayCommand]
    public void Open()
    {
        _allItems = _provider?.Invoke() ?? [];
        Query = string.Empty;
        SelectedIndex = 0;
        RebuildResults();
        IsOpen = true;
    }

    public void UpdateItems(IReadOnlyList<CommandPaletteItem> items)
    {
        _allItems = items ?? [];
        RebuildResults();
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        Query = string.Empty;
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        int next = (SelectedIndex + delta) % Results.Count;
        if (next < 0) next += Results.Count;
        SelectedIndex = next;
    }

    [RelayCommand]
    public void ExecuteSelected()
    {
        if (Results.Count == 0) return;
        int idx = Math.Clamp(SelectedIndex, 0, Results.Count - 1);
        ExecuteItem(Results[idx]);
    }

    [RelayCommand]
    public void ExecuteItem(CommandPaletteItem? item)
    {
        if (item == null) return;
        Close();
        item.Execute();
    }

    private void RebuildResults()
    {
        Results.Clear();
        var q = Query?.Trim() ?? string.Empty;

        var scored = new List<(int Score, CommandPaletteItem Item)>();
        foreach (var item in _allItems)
        {
            if (string.IsNullOrEmpty(q))
            {
                scored.Add((0, item));
                continue;
            }

            int score = ScoreMatch(q, item.Title, item.Subtitle, item.Category);
            if (score > 0)
            {
                scored.Add((score, item));
            }
        }

        foreach (var entry in scored.OrderByDescending(s => s.Score).Take(12))
        {
            Results.Add(entry.Item);
        }

        if (!string.IsNullOrWhiteSpace(q) && _exploreSearchHandler != null)
        {
            string captured = q;
            Results.Add(new CommandPaletteItem(
                "explore_search",
                string.Format(L("String_PaletteSearchExploreFmt", "Search Explore for \"{0}\""), captured),
                L("String_PaletteSearchCatalogDesc", "Open catalog search results"),
                L("String_NavExplore", "Explore"),
                "IconSearch",
                () => _exploreSearchHandler(captured),
                IconColorHex: "#60A5FA"));
        }

        SelectedIndex = Results.Count > 0 ? 0 : -1;
    }

    private static int ScoreMatch(string query, string title, string subtitle, string category)
    {
        if (title.Equals(query, StringComparison.OrdinalIgnoreCase)) return 1000;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 500;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 250;
        if (subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)) return 120;
        if (category.Contains(query, StringComparison.OrdinalIgnoreCase)) return 80;

        // Fuzzy subsequence match across title characters
        int qi = 0;
        for (int ti = 0; ti < title.Length && qi < query.Length; ti++)
        {
            if (char.ToLowerInvariant(title[ti]) == char.ToLowerInvariant(query[qi]))
                qi++;
        }
        return qi == query.Length ? 40 : 0;
    }
}
