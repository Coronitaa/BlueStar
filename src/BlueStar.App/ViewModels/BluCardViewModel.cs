using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using BlueStar.App.Services;
using BlueStar.Core.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>The collapsed BLU card in Settings: membership status, code activation, style, layout and the style colours.</summary>
public partial class BluCardViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan PaintDebounce = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan VerifyCooldown = TimeSpan.FromMinutes(30);

    private readonly IBluMembership _membership;
    private readonly IBluActivation _activation;
    private readonly ILocalizationService _localization;
    private readonly AppearanceService _appearance;
    private readonly TimeSpan _debounce;
    private readonly Dictionary<string, PendingEdit> _pending = [];
    private string _styleId = AppearanceService.Free.Style.Id;
    private BluActivationResult? _lastResult;
    private CancellationTokenSource? _paintCts;
    private DateTimeOffset _lastServerVerifyUtc = DateTimeOffset.MinValue;
    private int _verifyInFlight;

    [ObservableProperty]
    private bool _isMember;

    [ObservableProperty]
    private bool _restartNeeded;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string? _memberUntilText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateCommand))]
    private string _codeInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private AppearanceOption? _selectedStyle;

    [ObservableProperty]
    private bool _animationsEnabled;

    /// <summary>The colour editor modal is open for <see cref="EditingStyle"/>.</summary>
    [ObservableProperty]
    private bool _isColourEditorOpen;

    [ObservableProperty]
    private AppearanceOption? _editingStyle;

    /// <summary>Text colours the editor's preview puts on the primary and secondary buttons.</summary>
    public Color PrimaryOnColor => ColourMath.OnColor(EditableColours.First(c => c.Key == "primary").Color);
    public Color SecondaryOnColor => ColourMath.OnColor(EditableColours.First(c => c.Key == "secondary").Color);

    public BluCardViewModel(IBluMembership membership, IBluActivation activation, ILocalizationService localization,
        AppearanceService appearance, TimeSpan? debounce = null)
    {
        _membership = membership;
        _activation = activation;
        _localization = localization;
        _appearance = appearance;
        _debounce = debounce ?? DefaultDebounce;
        _animationsEnabled = appearance.AnimationsEnabled;
        Styles = AppearanceService.Styles.Select(st => Option(st, st == AppearanceService.Free.Style, appearance.SaveStyleAsync, true,
            st.Primary, st.Background, st.Surface, st.Secondary)).ToList();
        Layouts = AppearanceService.Layouts.Select(l => Option(l, l == AppearanceService.Free.Layout, appearance.SaveLayoutAsync, false)).ToList();
        EditableColours = new[] { "primary", "secondary", "background", "surface" }
            .Select(key => new ColourSlot(key, () => L("String_BluSlot" + char.ToUpperInvariant(key[0]) + key[1..]), Edited, Reset))
            .ToList();
        Presets = AppearanceService.Presets.Select(p => new PresetItem(p, () => L(p.NameKey), ApplyPreset)).ToList();
        ResetStyleColoursCommand = new RelayCommand(ResetAll);
        OpenColoursCommand = new RelayCommand<AppearanceOption>(OpenColours);
        CloseColoursCommand = new RelayCommand(() => IsColourEditorOpen = false);
        OpenSectionsCommand = new RelayCommand<AppearanceOption>(OpenSections);
    }

    public ICommand OpenSectionsCommand { get; }

    /// <summary>Raised when the per-section modal of a distribution should open (the distribution is already the active one).</summary>
    public event Action<AppearanceOption>? SectionsRequested;

    private void OpenSections(AppearanceOption? layout)
    {
        if (layout is null || !IsMember) return;
        Choose(layout, _appearance.SaveLayoutAsync, false);
        SectionsRequested?.Invoke(layout);
    }

    public ICommand OpenColoursCommand { get; }
    public ICommand CloseColoursCommand { get; }

    /// <summary>Opens the colour editor for a style (members only); the style is chosen first so the edits show live.</summary>
    private void OpenColours(AppearanceOption? style)
    {
        if (style is null || !IsMember) return;
        if (style.Id != _styleId) Choose(style, _appearance.SaveStyleAsync, true);
        EditingStyle = Styles.FirstOrDefault(s => s.Id == _styleId);
        IsColourEditorOpen = EditingStyle is not null;
    }

    public IReadOnlyList<AppearanceOption> Styles { get; }
    public IReadOnlyList<AppearanceOption> Layouts { get; }

    /// <summary>The four colours of <see cref="SelectedStyle"/>; edits are ignored (and shown back) when not a member.</summary>
    public IReadOnlyList<ColourSlot> EditableColours { get; }

    public IReadOnlyList<PresetItem> Presets { get; }
    public ICommand ResetStyleColoursCommand { get; }

    partial void OnAnimationsEnabledChanged(bool value) => _ = _appearance.SaveAnimationsAsync(value);

    // A free option stays selectable by non-members: choosing it only saves the free value, which changes nothing.
    private AppearanceOption Option(Choice choice, bool isFree, Func<string, Task> save, bool isStyle, Color? primary = null,
        Color? background = null, Color? surface = null, Color? secondary = null) =>
        new(choice, isFree, () => L(choice.NameKey), o => Choose(o, save, isStyle), primary, background, surface, secondary);

    /// <summary>Result of the last activation in words; null before one.</summary>
    public string? Message => _lastResult switch
    {
        null => null,
        BluActivationResult.Success => L("String_BluActivated"),
        BluActivationResult.BadCode => L("String_BluErrorBadCode"),
        BluActivationResult.UnknownCode => L("String_BluErrorUnknown"),
        BluActivationResult.SlotLost => L("String_BluErrorSlotLost"),
        BluActivationResult.Expired => L("String_BluErrorExpired"),
        BluActivationResult.Revoked => L("String_BluErrorRevoked"),
        BluActivationResult.Offline => L("String_BluErrorOffline"),
        BluActivationResult.SaveFailed => L("String_BluErrorSave"),
        BluActivationResult.ClockWrong => L("String_BluErrorClock"),
        _ => L("String_BluErrorServer")
    };

    public bool IsError => _lastResult is not (null or BluActivationResult.Success);

    private string L(string key) => _localization.GetString(key, key);

    // Read on every opening and check server status with a 30m cooldown in case the licence was revoked or renewed.
    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            Refresh();
            if ((_lastServerVerifyUtc == DateTimeOffset.MinValue || DateTimeOffset.UtcNow - _lastServerVerifyUtc >= VerifyCooldown)
                && Interlocked.CompareExchange(ref _verifyInFlight, 1, 0) == 0)
            {
                _ = VerifyWithServerAsync();
            }
        }
    }

    private async Task VerifyWithServerAsync()
    {
        try
        {
            var result = await Task.Run(() => _activation.VerifyWithServerAsync()).ConfigureAwait(true);
            _lastServerVerifyUtc = DateTimeOffset.UtcNow;
            if (result == BluActivationResult.Revoked)
            {
                SetResult(BluActivationResult.Revoked);
                Refresh();
            }
            else if (result is BluActivationResult.Success or BluActivationResult.SlotLost)
            {
                Refresh();
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _verifyInFlight, 0);
        }
    }

    public void Refresh()
    {
        var info = _membership.GetCurrent();
        StatusText = L(info switch
        {
            { SlotLost: true } => "String_BluErrorSlotLost",
            { State: BluMembershipState.Active } => "String_BluStatusActive",
            { State: BluMembershipState.Expired } => "String_BluStatusExpired",
            { State: BluMembershipState.WrongDevice } => "String_BluStatusWrongDevice",
            { State: BluMembershipState.Invalid } => "String_BluStatusInvalid",
            { State: BluMembershipState.ClockWrong } => "String_BluStatusClockWrong",
            _ => "String_BluStatusNone"
        });
        MemberUntilText = info.MemberUntil is { } until
            ? string.Format(L("String_BluMemberUntil"), until.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : null;
        ShowAppearance(info);
    }

    private void ShowAppearance(BluMembershipInfo info)
    {
        var effective = _appearance.Effective(info);
        IsMember = info.IsActive;
        _appearance.NotifyMembership(info.IsActive);
        _styleId = effective.Style.Id;
        // Colours, style, font and layout are live; only the corner radii are painted once, at startup.
        _appearance.ApplyLive(effective);
        RestartNeeded = effective.Style.Radius != AppearanceService.StartupRadius;
        if (!IsMember) IsColourEditorOpen = false;
        Show(Styles, effective.Style.Id);
        Show(Layouts, effective.Layout.Id);
        SelectedStyle = Styles.First(s => s.Id == effective.Style.Id);
        ShowColours();
        _appearance.ShowLayout(effective.Layout.Id);
    }

    // Previews follow the overrides of every style; the editor slots follow the selected one.
    private void ShowColours()
    {
        foreach (var option in Styles)
        {
            var c = _appearance.ResolveColours(AppearanceService.Styles.Single(s => s.Id == option.Id));
            option.ShowColours(c.Primary, c.Background, c.Surface, c.Secondary);
        }

        var set = _appearance.ResolveColours(AppearanceService.Styles.Single(s => s.Id == _styleId));
        var over = _appearance.OverrideOf(_styleId);
        Color[] colours = [set.Primary, set.Secondary, set.Background, set.Surface];
        string?[] saved = [over?.Primary, over?.Secondary, over?.Background, over?.Surface];
        for (var i = 0; i < EditableColours.Count; i++) EditableColours[i].Show(colours[i], saved[i] is not null);
        OnPropertyChanged(nameof(PrimaryOnColor));
        OnPropertyChanged(nameof(SecondaryOnColor));
    }

    private void Show(IReadOnlyList<AppearanceOption> options, string selectedId)
    {
        foreach (var option in options) option.Show(option.Id == selectedId, IsMember);
    }

    private void Choose(AppearanceOption option, Func<string, Task> save, bool isStyle)
    {
        if (isStyle) CancelPending(); // edits of the style being left must not land on the new one
        // Checked again here: the membership may have ended since the card was opened.
        var info = _membership.GetCurrent();
        // Not awaited: the new value is readable at once and the settings service logs a failed write.
        if (info.IsActive) _ = save(option.Id);
        ShowAppearance(info);
    }

    // Debounced per slot: a colour picker drag raises many edits, only the last one is saved.
    private async void Edited(ColourSlot slot)
    {
        if (!IsMember)
        {
            ShowColours();
            return;
        }

        // Painted at once (debounced a little), saved later: the colour shows before it is on disk.
        _appearance.ShowLive(_styleId, slot.Key, slot.Color);
        OnPropertyChanged(nameof(PrimaryOnColor));
        OnPropertyChanged(nameof(SecondaryOnColor));
        PaintSoon();
        if (_pending.Remove(slot.Key, out var previous)) previous.Cts.Cancel();
        // Style and colour are taken now: by the time the delay ends the card may show another style.
        var edit = new PendingEdit(new CancellationTokenSource(), _styleId, slot.Key, slot.Color);
        _pending[slot.Key] = edit;
        try
        {
            await Task.Delay(_debounce, edit.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _pending.Remove(slot.Key);
        edit.Cts.Dispose();
        Commit(() => _ = _appearance.SetColourAsync(edit.StyleId, edit.Key, edit.Colour));
    }

    private async void PaintSoon()
    {
        _paintCts?.Cancel();
        var cts = _paintCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(_debounce < PaintDebounce ? _debounce : PaintDebounce, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _appearance.ApplyLive(IsMember);
    }

    private void Reset(ColourSlot slot)
    {
        CancelPending();
        Commit(() => _ = _appearance.SetColourAsync(_styleId, slot.Key, null));
    }

    private void ResetAll()
    {
        CancelPending();
        Commit(() => _ = _appearance.ResetColoursAsync(_styleId));
    }

    private void ApplyPreset(ColourPreset preset)
    {
        CancelPending();
        Commit(() =>
        {
            _ = _appearance.SetColourAsync(_styleId, "primary", preset.Primary);
            _ = _appearance.SetColourAsync(_styleId, "secondary", preset.Secondary);
        });
    }

    private void CancelPending()
    {
        _appearance.ClearLive();
        foreach (var edit in _pending.Values)
        {
            edit.Cts.Cancel();
            edit.Cts.Dispose();
        }
        _pending.Clear();
    }

    /// <summary>Saves the edits still waiting in their debounce (bounded wait, for shutdown) and releases them.</summary>
    public void Dispose()
    {
        _paintCts?.Cancel();
        var edits = _pending.Values.ToList();
        CancelPending();
        if (!IsMember || edits.Count == 0) return;
        var saves = edits.Select(e => Task.Run(() => _appearance.SetColourAsync(e.StyleId, e.Key, e.Colour))).ToArray();
        try { Task.WaitAll(saves, TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* the settings service already logged the failed write */ }
    }

    private sealed record PendingEdit(CancellationTokenSource Cts, string StyleId, string Key, Color Colour);

    // Not awaited, as in Choose: the new value is readable at once and the settings service logs a failed write.
    private void Commit(Action save)
    {
        var info = _membership.GetCurrent();
        if (info.IsActive) save();
        ShowAppearance(info);
    }

    public void Relocalize()
    {
        if (IsExpanded) Refresh();
        foreach (var option in Styles.Concat(Layouts)) option.Relocalize();
        foreach (var slot in EditableColours) slot.Relocalize();
        OnPropertyChanged(nameof(Message));
    }

    private bool CanActivate => !IsBusy && !string.IsNullOrWhiteSpace(CodeInput);

    [RelayCommand(CanExecute = nameof(CanActivate))]
    private async Task ActivateAsync()
    {
        IsBusy = true;
        SetResult(null);
        try
        {
            // Off the UI thread: saving may wait for ReFix to release the file.
            var code = CodeInput;
            var result = await Task.Run(() => _activation.ActivateAsync(code)).ConfigureAwait(true);
            if (result == BluActivationResult.Success) CodeInput = string.Empty; // not shown again once activated
            SetResult(result);
            Refresh();
        }
        catch (Exception)
        {
            SetResult(BluActivationResult.ServerError); // the details could include the code
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetResult(BluActivationResult? result)
    {
        _lastResult = result;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(IsError));
    }
}
