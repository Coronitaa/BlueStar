using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>
/// Standalone 10-foot Big Picture experience — 100% free of BLU membership checks.
/// Supports keyboard + XInput gamepad navigation across Library, Downloads, and quick ReFix Mixed profile switching.
/// </summary>
public partial class BigPictureViewModel : ObservableObject, IDisposable
{
    private readonly IInstanceManager _instanceManager;
    private readonly IGameLauncher _gameLauncher;
    private readonly DownloadQueueManager _downloadQueueManager;
    private readonly IReFixProfileSaveService? _refixProfiles;
    private readonly IGamepadInputService? _gamepad;
    private readonly ILocalizationService? _localizationService;
    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationTokenSource _cts = new();

    public ObservableCollection<GameInstance> Games { get; } = [];
    public ObservableCollection<DownloadJobItem> Downloads => _downloadQueueManager.Queue;
    public ObservableCollection<ReFixProfileInfo> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGame))]
    private GameInstance? _selectedGame;

    public bool HasSelectedGame => SelectedGame != null;

    [ObservableProperty]
    private int _selectedIndex;

    [ObservableProperty]
    private string _activeSection = "Library"; // "Library" | "Downloads"

    [ObservableProperty]
    private string _activeProfileBadgeText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public Action? OnExitRequested { get; set; }

    public BigPictureViewModel(
        IInstanceManager instanceManager,
        IGameLauncher gameLauncher,
        DownloadQueueManager downloadQueueManager,
        IReFixProfileSaveService? refixProfiles = null,
        IGamepadInputService? gamepad = null,
        ILocalizationService? localizationService = null)
    {
        _instanceManager = instanceManager ?? throw new ArgumentNullException(nameof(instanceManager));
        _gameLauncher = gameLauncher ?? throw new ArgumentNullException(nameof(gameLauncher));
        _downloadQueueManager = downloadQueueManager ?? throw new ArgumentNullException(nameof(downloadQueueManager));
        _refixProfiles = refixProfiles;
        _gamepad = gamepad;
        _localizationService = localizationService;
        _uiContext = SynchronizationContext.Current;
        _activeProfileBadgeText = L("String_UiDefault", "Default");

        if (_gamepad != null)
        {
            _gamepad.ButtonPressed += OnGamepadButtonPressed;
            _gamepad.Start();
        }
    }

    public async Task InitializeAsync()
    {
        var all = await _instanceManager.GetAllAsync(_cts.Token).ConfigureAwait(true);
        Games.Clear();
        foreach (var g in all.OrderByDescending(i => i.LastPlayedAt.HasValue).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        {
            Games.Add(g);
        }

        if (Games.Count > 0)
        {
            SelectedIndex = 0;
            SelectedGame = Games[0];
        }

        if (_refixProfiles != null)
        {
            try
            {
                var profs = await _refixProfiles.GetProfilesAsync(_cts.Token).ConfigureAwait(true);
                Profiles.Clear();
                foreach (var p in profs) Profiles.Add(p);
                await RefreshActiveProfileBadgeAsync().ConfigureAwait(true);
            }
            catch { }
        }
    }

    partial void OnSelectedIndexChanged(int value)
    {
        if (Games.Count == 0)
        {
            SelectedGame = null;
            return;
        }
        int idx = Math.Clamp(value, 0, Games.Count - 1);
        if (idx != value)
        {
            SelectedIndex = idx;
            return;
        }
        SelectedGame = Games[idx];
        _ = RefreshActiveProfileBadgeAsync();
    }

    private async Task RefreshActiveProfileBadgeAsync()
    {
        if (_refixProfiles == null || SelectedGame == null)
        {
            ActiveProfileBadgeText = string.Empty;
            return;
        }

        try
        {
            var id = await _refixProfiles.GetActiveProfileForGameAsync(SelectedGame.Name, SelectedGame.ExecutablePath, _cts.Token).ConfigureAwait(true);
            var matched = Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            ActiveProfileBadgeText = matched?.Name ?? string.Empty;
        }
        catch { }
    }

    [RelayCommand]
    public void MoveLeft()
    {
        if (ActiveSection == "Library" && Games.Count > 0)
            SelectedIndex = SelectedIndex > 0 ? SelectedIndex - 1 : Games.Count - 1;
    }

    [RelayCommand]
    public void MoveRight()
    {
        if (ActiveSection == "Library" && Games.Count > 0)
            SelectedIndex = (SelectedIndex + 1) % Games.Count;
    }

    [RelayCommand]
    public void ToggleSection()
    {
        ActiveSection = ActiveSection == "Library" ? "Downloads" : "Library";
    }

    [RelayCommand]
    public void SelectSection(string section)
    {
        if (section is "Library" or "Downloads") ActiveSection = section;
    }

    [RelayCommand]
    public async Task LaunchSelectedAsync()
    {
        if (ActiveSection == "Downloads")
        {
            var first = Downloads.FirstOrDefault();
            if (first != null)
            {
                if (first.CanPause) await _downloadQueueManager.PauseAsync(first.Instance.Id).ConfigureAwait(true);
                else if (first.CanResume) await _downloadQueueManager.ResumeAsync(first.Instance.Id).ConfigureAwait(true);
            }
            return;
        }

        if (SelectedGame == null) return;
        StatusMessage = string.Format(L("String_LaunchingGameFormat", "Launching {0}..."), SelectedGame.Name);
        var res = await _gameLauncher.LaunchAsync(SelectedGame, null, _cts.Token).ConfigureAwait(true);
        StatusMessage = res.Success ? SelectedGame.Name : res.Message;
    }

    [RelayCommand]
    public async Task CycleReFixProfileAsync()
    {
        if (_refixProfiles == null || SelectedGame == null || Profiles.Count == 0) return;

        var currentId = await _refixProfiles.GetActiveProfileForGameAsync(SelectedGame.Name, SelectedGame.ExecutablePath, _cts.Token).ConfigureAwait(true);
        int curIdx = -1;
        for (int i = 0; i < Profiles.Count; i++)
        {
            if (string.Equals(Profiles[i].Id, currentId, StringComparison.OrdinalIgnoreCase))
            {
                curIdx = i;
                break;
            }
        }
        var next = Profiles[(curIdx + 1) % Profiles.Count];
        await _refixProfiles.SetActiveProfileForGameAsync(SelectedGame.AppId, SelectedGame.Name, SelectedGame.ExecutablePath, next.Id, _cts.Token).ConfigureAwait(true);
        ActiveProfileBadgeText = next.Name;
        StatusMessage = string.Format(L("String_ReFixProfileSwitchedFormat", "Active profile for this game: {0}"), next.Name);
    }

    private string L(string key, string fallback) => _localizationService?.GetString(key, fallback) ?? fallback;

    [RelayCommand]
    public void ExitBigPicture() => OnExitRequested?.Invoke();

    private void OnGamepadButtonPressed(object? sender, GamepadButtonEventArgs e)
    {
        void Dispatch()
        {
            switch (e.Button)
            {
                case GamepadButton.DPadLeft: MoveLeft(); break;
                case GamepadButton.DPadRight: MoveRight(); break;
                case GamepadButton.LeftShoulder:
                case GamepadButton.RightShoulder: ToggleSection(); break;
                case GamepadButton.A: _ = LaunchSelectedAsync(); break;
                case GamepadButton.X: _ = CycleReFixProfileAsync(); break;
                case GamepadButton.B: ExitBigPicture(); break;
            }
        }

        if (_uiContext != null) _uiContext.Post(_ => Dispatch(), null);
        else Dispatch();
    }

    public void Dispose()
    {
        if (_gamepad != null)
        {
            _gamepad.ButtonPressed -= OnGamepadButtonPressed;
            _gamepad.Stop();
        }
        _cts.Cancel();
        _cts.Dispose();
    }
}
