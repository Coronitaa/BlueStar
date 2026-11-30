using System.Text.RegularExpressions;
using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace BlueStar.App.Views;

public partial class HomeView : UserControl
{
    private bool _webViewReady;
    private ViewModels.HomeViewModel? _viewModel;

    public HomeView()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null && DataContext is ViewModels.HomeViewModel vm)
        {
            _viewModel = vm;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        if (StorePageView.CoreWebView2 != null) HookStorePageEvents(); // re-attach after OnUnloaded
    }

    // ── Embedded store page (the same panel Explore opens) ───────────────

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel != null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = e.NewValue as ViewModels.HomeViewModel;

        if (_viewModel != null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;

        _scrollTimer?.Stop();
        _scrollTimer = null;

        UnhookStorePageEvents();

        if (StorePageView?.CoreWebView2 != null)
        {
            try { StorePageView.CoreWebView2.Navigate("about:blank"); } catch { }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        if (e.PropertyName != nameof(ViewModels.HomeViewModel.DetailUrl)) return;

        var url = _viewModel?.DetailUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            // Detail closed: unload the store page so its videos and scripts stop using CPU and memory
            if (StorePageView?.CoreWebView2 != null)
            {
                _pendingStoreUrl = null;
                StorePageView.CoreWebView2.Navigate("about:blank");
            }
            return;
        }

        _ = LoadStorePageAsync(url);
    }

    private string? _pendingStoreUrl;

    private async System.Threading.Tasks.Task LoadStorePageAsync(string url)
    {
        _pendingStoreUrl = url;
        try
        {
            if (!BlueStar.App.Services.WebView2AvailabilityService.IsAvailable())
            {
                ShowWebViewFallback();
                return;
            }

            await EnsureWebViewAsync().ConfigureAwait(true);
            HookStorePageEvents();
            WebViewFallbackOverlay.Visibility = Visibility.Collapsed;
            StorePageView.Visibility = Visibility.Visible;

            if (StorePageView.CoreWebView2 != null)
            {
                if (string.Equals(StorePageView.CoreWebView2.Source?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                StorePageView.CoreWebView2.Navigate(url);
            }
        }
        catch (Exception)
        {
            ShowWebViewFallback();
        }
    }

    private void ShowWebViewFallback()
    {
        StorePageView.Visibility = Visibility.Collapsed;
        WebViewFallbackOverlay.Visibility = Visibility.Visible;
    }

    private void OnInstallWebView2Clicked(object sender, RoutedEventArgs e)
    {
        BlueStar.App.Services.WebView2AvailabilityService.OpenOfficialDownloadPage();
    }

    private void OnOpenInBrowserClicked(object sender, RoutedEventArgs e)
    {
        var target = _pendingStoreUrl ?? (_viewModel?.DetailTarget != null && _viewModel.DetailTarget.AppId > 0 ? $"https://store.steampowered.com/app/{_viewModel.DetailTarget.AppId}" : null);
        if (!string.IsNullOrWhiteSpace(target))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch { }
        }
    }

    /// <summary>
    /// Creates the WebView2 environment against the same profile folder Explore uses, so a Steam
    /// sign-in made in either panel is remembered by both.
    /// </summary>
    private async System.Threading.Tasks.Task EnsureWebViewAsync()
    {
        if (_webViewReady) return;

        var profileFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar", "webview");

        Directory.CreateDirectory(profileFolder);

        var environment = await BlueStar.App.Services.WebView2AvailabilityService
            .CreateEnvironmentAsync(profileFolder)
            .ConfigureAwait(true);

        await StorePageView.EnsureCoreWebView2Async(environment).ConfigureAwait(true);

        StorePageView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 27, 40, 56);
        if (StorePageView.CoreWebView2 != null)
        {
            StorePageView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            StorePageView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            StorePageView.CoreWebView2.NewWindowRequested += (s, args) =>
            {
                args.Handled = true;
                if (!string.IsNullOrWhiteSpace(args.Uri))
                {
                    StorePageView.CoreWebView2.Navigate(args.Uri);
                }
            };

            _ = BlueStar.App.Services.SteamWebSessionHelper.TrySyncSteamCookiesAsync(StorePageView.CoreWebView2);
        }

        _webViewReady = true;
    }

    // Called on every visit: the view is reused, so handlers are detached in OnUnloaded and
    // re-attached here. Detach-then-attach keeps repeated calls from double-subscribing.
    private void HookStorePageEvents()
    {
        StorePageView.NavigationCompleted -= OnStorePageNavigationCompleted;
        StorePageView.NavigationCompleted += OnStorePageNavigationCompleted;

        if (StorePageView.CoreWebView2 is { } core)
        {
            core.SourceChanged -= OnStorePageNavigated;
            core.SourceChanged += OnStorePageNavigated;
        }
    }

    private void UnhookStorePageEvents()
    {
        StorePageView.NavigationCompleted -= OnStorePageNavigationCompleted;
        if (StorePageView.CoreWebView2 is { } core)
            core.SourceChanged -= OnStorePageNavigated;
    }

    private void OnStorePageNavigated(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        TryUpdateTargetFromWebView();
    }

    private void OnStorePageNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        TryUpdateTargetFromWebView();
    }

    private void TryUpdateTargetFromWebView()
    {
        if (_viewModel is null || StorePageView?.CoreWebView2 is null) return;

        var uri = StorePageView.CoreWebView2.Source;
        if (string.IsNullOrWhiteSpace(uri)) return;

        var match = Regex.Match(uri, @"store\.steampowered\.com/app/(\d+)(?:/([^/?#]+))?", RegexOptions.IgnoreCase);
        if (!match.Success) return;

        if (!uint.TryParse(match.Groups[1].Value, out var appId) || appId == 0) return;

        if (_viewModel.DetailTarget?.AppId == appId) return;

        string extractedName = string.Empty;
        var docTitle = StorePageView.CoreWebView2.DocumentTitle;
        if (!string.IsNullOrWhiteSpace(docTitle))
        {
            extractedName = docTitle.Replace(" on Steam", "", StringComparison.OrdinalIgnoreCase).Trim();
        }

        if (string.IsNullOrWhiteSpace(extractedName) && match.Groups.Count > 2 && match.Groups[2].Success)
        {
            var slug = match.Groups[2].Value;
            extractedName = slug.Replace('_', ' ').Trim();
        }

        if (string.IsNullOrWhiteSpace(extractedName))
        {
            extractedName = $"App {appId}";
        }

        _ = _viewModel.UpdateDetailTargetFromWebAsync(appId, extractedName, uri);
    }

    private System.Windows.Threading.DispatcherTimer? _scrollTimer;
    private double _scrollStart;
    private double _scrollTarget;
    private DateTime _scrollStartTime;
    private const double ScrollDurationMs = 300.0;

    private void SmoothScrollTo(ScrollViewer scrollViewer, double targetOffset)
    {
        _scrollTimer?.Stop();
        _scrollTimer = null;

        _scrollStart = scrollViewer.HorizontalOffset;
        _scrollTarget = Math.Max(0, Math.Min(scrollViewer.ScrollableWidth, targetOffset));
        _scrollStartTime = DateTime.UtcNow;

        if (Math.Abs(_scrollTarget - _scrollStart) < 1.0)
        {
            scrollViewer.ScrollToHorizontalOffset(_scrollTarget);
            return;
        }

        _scrollTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };

        _scrollTimer.Tick += (s, args) =>
        {
            var elapsed = (DateTime.UtcNow - _scrollStartTime).TotalMilliseconds;
            var progress = Math.Min(1.0, elapsed / ScrollDurationMs);

            // Cubic Ease-Out curve for natural, modern inertia feel
            var eased = 1.0 - Math.Pow(1.0 - progress, 3);
            var current = _scrollStart + (_scrollTarget - _scrollStart) * eased;

            scrollViewer.ScrollToHorizontalOffset(current);

            if (progress >= 1.0)
            {
                _scrollTimer?.Stop();
                _scrollTimer = null;
                scrollViewer.ScrollToHorizontalOffset(_scrollTarget);
            }
        };

        _scrollTimer.Start();
    }

    private void OnScrollLeftClick(object sender, RoutedEventArgs e)
    {
        if (RecentInstancesScrollViewer != null)
        {
            var target = RecentInstancesScrollViewer.HorizontalOffset - 330;
            SmoothScrollTo(RecentInstancesScrollViewer, target);
        }
    }

    private void OnScrollRightClick(object sender, RoutedEventArgs e)
    {
        if (RecentInstancesScrollViewer != null)
        {
            var target = RecentInstancesScrollViewer.HorizontalOffset + 330;
            SmoothScrollTo(RecentInstancesScrollViewer, target);
        }
    }
}
