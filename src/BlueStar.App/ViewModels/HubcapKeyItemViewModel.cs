using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BlueStar.App.ViewModels;

/// <summary>
/// The "Hubcap Manifest" settings card: the user's own Hubcap API key, saved in secure storage like the
/// DepotBox key. Without a key the Hubcap source is skipped.
/// </summary>
public partial class HubcapKeyItemViewModel : ObservableObject
{
    public const string PortalUrl = "https://hubcapmanifest.com/api-keys/stats";

    private readonly IHubcapApiClient _client;
    private readonly ILocalizationService _localization;
    private readonly ILogger _logger;

    [ObservableProperty]
    private string _keyText = string.Empty;

    [ObservableProperty]
    private bool _hasKey;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string? _testResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private bool _isTesting;

    public bool CanTest => !IsTesting;

    public HubcapKeyItemViewModel(IHubcapApiClient client, ILocalizationService localization, ILogger logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        StatusMessage = T("String_HubcapStatusNone", "⚠ No key: Hubcap is skipped.");
    }

    /// <summary>Loads the saved key.</summary>
    public async Task LoadAsync()
    {
        try
        {
            KeyText = await _client.GetKeyAsync(CancellationToken.None).ConfigureAwait(true) ?? string.Empty;
            Refresh();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the Hubcap API key");
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            await _client.SetKeyAsync(KeyText, CancellationToken.None).ConfigureAwait(true);
            Refresh();
            TestResult = HasKey
                ? T("String_HubcapKeySaved", "✅ Hubcap key saved.")
                : T("String_HubcapKeyCleared", "ℹ Hubcap key removed. Hubcap is skipped.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the Hubcap API key");
            TestResult = string.Format(T("String_HubcapNetworkError", "❌ Could not complete the request: {0}"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        KeyText = string.Empty;
        await SaveAsync().ConfigureAwait(true);
    }

    /// <summary>Saves the typed key, then checks it against the API.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        IsTesting = true;
        TestResult = null;

        try
        {
            if (string.IsNullOrWhiteSpace(KeyText))
            {
                TestResult = T("String_HubcapKeyMissing", "⚠ There is no key to test.");
                return;
            }

            await _client.SetKeyAsync(KeyText, CancellationToken.None).ConfigureAwait(true);
            Refresh();
            await _client.ValidateKeyAsync(CancellationToken.None).ConfigureAwait(true);
            TestResult = T("String_HubcapKeyValid", "✅ Key is valid.");
        }
        catch (UnauthorizedAccessException)
        {
            TestResult = T("String_HubcapKeyInvalid", "❌ Invalid or revoked key.");
        }
        catch (HttpRequestException ex)
        {
            TestResult = string.Format(T("String_HubcapNetworkError", "❌ Could not complete the request: {0}"), ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test the Hubcap API key");
            TestResult = string.Format(T("String_HubcapNetworkError", "❌ Could not complete the request: {0}"), ex.Message);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void OpenPortal()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = PortalUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open the Hubcap API key page");
        }
    }

    private void Refresh()
    {
        HasKey = !string.IsNullOrWhiteSpace(KeyText);
        StatusMessage = HasKey
            ? T("String_HubcapStatusActive", "🔑 Using your Hubcap key (after DepotBox).")
            : T("String_HubcapStatusNone", "⚠ No key: Hubcap is skipped.");
    }

    private string T(string key, string fallback) => _localization.GetString(key, fallback);
}
