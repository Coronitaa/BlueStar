using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using BlueStar.App.Services;
using BlueStar.Core.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>One accent colour in the BLU card.</summary>
public sealed class AccentSwatch : ObservableObject
{
    private readonly Func<string> _name;
    private readonly Action<AccentSwatch> _chosen;
    private bool _isSelected;

    public AccentSwatch(AccentPreset preset, Func<string> name, Action<AccentSwatch> chosen)
    {
        Preset = preset;
        _name = name;
        _chosen = chosen;
        var brush = new SolidColorBrush(preset.Base);
        brush.Freeze();
        Brush = brush;
    }

    public AccentPreset Preset { get; }
    public Brush Brush { get; }
    public string Name => _name();

    // Set by the radio button (click, Space or a screen reader).
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value) _chosen(this);
        }
    }

    /// <summary>Moves the selection indicator without choosing anything.</summary>
    public void Show(bool selected) => SetProperty(ref _isSelected, selected, nameof(IsSelected));

    public void Relocalize() => OnPropertyChanged(nameof(Name));
}

/// <summary>The collapsed BLU card in Settings: membership status, code activation and accent colour.</summary>
public partial class BluCardViewModel : ObservableObject
{
    private readonly IBluMembership _membership;
    private readonly IBluActivation _activation;
    private readonly ILocalizationService _localization;
    private readonly AccentService _accent;
    private BluActivationResult? _lastResult;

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

    public BluCardViewModel(IBluMembership membership, IBluActivation activation, ILocalizationService localization,
        AccentService accent)
    {
        _membership = membership;
        _activation = activation;
        _localization = localization;
        _accent = accent;
        Swatches = AccentService.Presets.Select(p => new AccentSwatch(p, () => L(p.NameKey), Choose)).ToList();
    }

    public IReadOnlyList<AccentSwatch> Swatches { get; }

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

    // Read on every opening: ReFix may have changed the file since.
    partial void OnIsExpandedChanged(bool value)
    {
        if (value) Refresh();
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
        ShowAccent(info);
    }

    private void ShowAccent(BluMembershipInfo info)
    {
        var effective = _accent.Effective(info);
        IsMember = info.IsActive;
        RestartNeeded = effective != AccentService.Applied;
        foreach (var swatch in Swatches) swatch.Show(swatch.Preset == effective);
    }

    private void Choose(AccentSwatch swatch)
    {
        // Checked again here: the membership may have ended since the card was opened.
        var info = _membership.GetCurrent();
        // Not awaited: the new value is readable at once and the settings service logs a failed write.
        if (info.IsActive) _ = _accent.SaveAsync(swatch.Preset);
        ShowAccent(info);
    }

    public void Relocalize()
    {
        if (IsExpanded) Refresh();
        foreach (var swatch in Swatches) swatch.Relocalize();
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
