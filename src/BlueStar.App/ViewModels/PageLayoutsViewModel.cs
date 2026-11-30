using BlueStar.App.Services;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>One option of a section; Id "auto" follows the shell layout.</summary>
public sealed record PageOptionItem(string Id, string NameKey);

/// <summary>One page with its options and the user's choice (two-way; saved immediately).</summary>
public sealed partial class PageSectionItem : ObservableObject
{
    private readonly PageLayoutService _service;

    private readonly string _distribution;

    public PageSectionItem(PageSection section, PageLayoutService service, string distribution)
    {
        _service = service;
        _distribution = distribution;
        Id = section.Id;
        NameKey = section.NameKey;
        Options = [new PageOptionItem(PageLayoutCatalog.Auto, "String_PageVariantAuto"), .. section.Options.Select(o => new PageOptionItem(o.Id, o.NameKey))];
        _selected = service.Selected(distribution, section.Id);
    }

    public string Id { get; }
    public string NameKey { get; }
    public IReadOnlyList<PageOptionItem> Options { get; }

    [ObservableProperty] private string _selected;

    /// <summary>The variant in force (differs from the selection when "auto" or when the user is not a member).</summary>
    public string Effective => _service.Effective(_distribution, Id);

    /// <summary>Name key of <see cref="Effective"/> (for the "Automatic: x" caption).</summary>
    public string EffectiveNameKey => Options.FirstOrDefault(o => o.Id == Effective)?.NameKey ?? "String_PageVariantAuto";

    partial void OnSelectedChanged(string value)
    {
        _ = _service.SetAsync(_distribution, Id, value);
        OnPropertyChanged(nameof(Effective));
        OnPropertyChanged(nameof(EffectiveNameKey));
    }
}

/// <summary>
/// For the "sections of a distribution" modal: <see cref="Sections"/> are the choices of <see cref="EditingLayout"/> (each distribution keeps its own).
/// The distribution is made the active one first (by the caller), so choices show live.
/// </summary>
public sealed partial class PageLayoutsViewModel : ObservableObject
{
    private readonly PageLayoutService _service;

    public PageLayoutsViewModel(PageLayoutService service)
    {
        _service = service;
        _sections = Build(service.ActiveDistribution);
        CloseCommand = new RelayCommand(() => IsOpen = false);
        ResetCommand = new RelayCommand(Reset);
    }

    [ObservableProperty] private IReadOnlyList<PageSectionItem> _sections;
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private AppearanceOption? _editingLayout;

    public ICommand CloseCommand { get; }
    public ICommand ResetCommand { get; }
    public bool IsMember => _service.IsMember;

    /// <summary>Opens the modal for a distribution (members only).</summary>
    public void Open(AppearanceOption layout)
    {
        if (!IsMember) return;
        EditingLayout = layout;
        Sections = Build(layout.Id);
        IsOpen = true;
    }

    private void Reset()
    {
        foreach (var s in Sections) s.Selected = PageLayoutCatalog.Auto;
    }

    private List<PageSectionItem> Build(string distribution) =>
        PageLayoutCatalog.Sections.Select(s => new PageSectionItem(s, _service, distribution)).ToList();
}
