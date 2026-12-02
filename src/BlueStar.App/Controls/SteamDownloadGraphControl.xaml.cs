using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BlueStar.App.ViewModels;
using BlueStar.Infrastructure.Downloader;

namespace BlueStar.App.Controls;

public partial class SteamDownloadGraphControl : UserControl
{
    private const int MaxSamples = 60; // 60 seconds of history
    private readonly (double net, double disk)[] _samples = new (double net, double disk)[MaxSamples];
    private readonly Point[] _netPoints = new Point[MaxSamples];
    private readonly Point[] _diskPoints = new Point[MaxSamples];
    private readonly DispatcherTimer _renderTimer;
    private int _sampleHead;
    private int _nonZeroSamples;
    private Window? _hostWindow;
    private double _lastMaxScale = -1;

    private double _peakNetSpeed;
    private double _peakDiskSpeed;
    private double _currentNetSpeed;
    private double _currentDiskSpeed;

    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(
            nameof(IsCompact),
            typeof(bool),
            typeof(SteamDownloadGraphControl),
            new PropertyMetadata(false));

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public SteamDownloadGraphControl()
    {
        InitializeComponent();

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _renderTimer.Tick += OnRenderTick;

        Loaded += (s, e) =>
        {
            HookTelemetry();
            HookWindowState();
            UpdateTextMetrics();
            RedrawGraph();
            EvaluateTimerState();
        };

        Unloaded += (s, e) =>
        {
            _renderTimer.Stop();
            UnhookWindowState();
            UnhookTelemetry();
        };

        IsVisibleChanged += (s, e) => EvaluateTimerState();

        DataContextChanged += (s, e) =>
        {
            UnhookTelemetry();
            HookTelemetry();
            EvaluateTimerState();
        };

        SizeChanged += (s, e) => RedrawGraph();
    }

    private DownloadsViewModel? ViewModel => DataContext as DownloadsViewModel;
    private DownloadQueueManager? _hookedQueueManager;

    private void HookWindowState()
    {
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(win, _hostWindow))
        {
            UnhookWindowState();
            _hostWindow = win;
            if (_hostWindow != null) _hostWindow.StateChanged += OnHostWindowStateChanged;
        }
    }

    private void UnhookWindowState()
    {
        if (_hostWindow != null)
        {
            _hostWindow.StateChanged -= OnHostWindowStateChanged;
            _hostWindow = null;
        }
    }

    private void OnHostWindowStateChanged(object? sender, EventArgs e) => EvaluateTimerState();

    private void HookTelemetry()
    {
        if (ViewModel?.QueueManager is { } qm)
        {
            _hookedQueueManager = qm;
            qm.SpeedSampleReceived += OnSpeedSampleReceived;
            qm.QueueChanged += OnQueueChanged;
        }
    }

    private void UnhookTelemetry()
    {
        if (_hookedQueueManager != null)
        {
            _hookedQueueManager.SpeedSampleReceived -= OnSpeedSampleReceived;
            _hookedQueueManager.QueueChanged -= OnQueueChanged;
            _hookedQueueManager = null;
        }
    }

    private void OnQueueChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            EvaluateTimerState();
        }
        else
        {
            Dispatcher.BeginInvoke(EvaluateTimerState);
        }
    }

    private void OnSpeedSampleReceived(double netSpeed, double writeSpeed)
    {
        _currentNetSpeed = netSpeed;
        _currentDiskSpeed = writeSpeed;

        if (netSpeed > _peakNetSpeed) _peakNetSpeed = netSpeed;
        if (writeSpeed > _peakDiskSpeed) _peakDiskSpeed = writeSpeed;

        if ((netSpeed > 0 || writeSpeed > 0) && !_renderTimer.IsEnabled && IsLoaded && IsVisible)
        {
            if (Dispatcher.CheckAccess())
            {
                EvaluateTimerState();
            }
            else
            {
                Dispatcher.BeginInvoke(EvaluateTimerState);
            }
        }
    }

    private bool HasActiveDownloads()
    {
        if (_currentNetSpeed > 0 || _currentDiskSpeed > 0 || _nonZeroSamples > 0) return true;
        if (ViewModel?.QueueManager is { } qm)
        {
            if (qm.TotalDownloadSpeed > 0 || qm.TotalWriteSpeed > 0) return true;
            foreach (var job in qm.Queue)
            {
                if (job.IsActive) return true;
            }
        }
        return false;
    }

    private void EvaluateTimerState()
    {
        if (!IsLoaded || !IsVisible || (_hostWindow?.WindowState == WindowState.Minimized))
        {
            if (_renderTimer.IsEnabled) _renderTimer.Stop();
            return;
        }

        if (HasActiveDownloads())
        {
            if (!_renderTimer.IsEnabled) _renderTimer.Start();
        }
        else if (_renderTimer.IsEnabled)
        {
            _renderTimer.Stop();
        }
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        // Sample current speeds
        if (ViewModel?.QueueManager is { } qm)
        {
            _currentNetSpeed = qm.TotalDownloadSpeed;
            _currentDiskSpeed = qm.TotalWriteSpeed;
            if (qm.PeakDownloadSpeed > _peakNetSpeed) _peakNetSpeed = qm.PeakDownloadSpeed;
            if (qm.PeakWriteSpeed > _peakDiskSpeed) _peakDiskSpeed = qm.PeakWriteSpeed;
        }

        // Overwrite oldest slot in the ring buffer (O(1), zero allocations)
        var evicted = _samples[_sampleHead];
        if (evicted.net > 0 || evicted.disk > 0) _nonZeroSamples--;

        _samples[_sampleHead] = (_currentNetSpeed, _currentDiskSpeed);
        if (_currentNetSpeed > 0 || _currentDiskSpeed > 0) _nonZeroSamples++;

        _sampleHead = (_sampleHead + 1) % MaxSamples;

        UpdateTextMetrics();
        RedrawGraph();

        if (!HasActiveDownloads())
        {
            _renderTimer.Stop();
        }
    }

    private void UpdateTextMetrics()
    {
        TxtCurrentNetSpeed.Text = FormatSpeed(_currentNetSpeed);
        TxtPeakNetSpeed.Text = FormatSpeed(_peakNetSpeed);
        TxtCurrentDiskSpeed.Text = FormatSpeed(_currentDiskSpeed);
        TxtPeakDiskSpeed.Text = FormatSpeed(_peakDiskSpeed);

        if (ViewModel?.QueueManager is { } qm)
        {
            var activeJob = qm.Queue.FirstOrDefault(q => q.IsDownloading) ?? qm.Queue.FirstOrDefault(q => q.IsActive);
            if (activeJob != null && activeJob.TotalBytes > 0)
            {
                TxtTotalDownloaded.Text = $"{FormatBytes(activeJob.DownloadedBytes)} / {FormatBytes(activeJob.TotalBytes)}";
            }
            else
            {
                long totalDownloaded = qm.Queue.Sum(q => q.DownloadedBytes);
                TxtTotalDownloaded.Text = FormatBytes(totalDownloaded);
            }
        }
    }

    private void RedrawGraph()
    {
        double width = WaveformCanvas.ActualWidth;
        double height = WaveformCanvas.ActualHeight;

        if (width <= 10 || height <= 10) return;

        // Find max scale (minimum 5 MB/s to prevent tiny spikes taking up full height)
        double maxSample = 0;
        for (int i = 0; i < MaxSamples; i++)
        {
            var s = _samples[i];
            if (s.net > maxSample) maxSample = s.net;
            if (s.disk > maxSample) maxSample = s.disk;
        }
        double maxScale = Math.Max(5.0 * 1024 * 1024, maxSample * 1.15);

        // Update Scale Labels only when scale changes
        if (Math.Abs(maxScale - _lastMaxScale) > 1.0)
        {
            _lastMaxScale = maxScale;
            TxtScaleMax.Text = FormatSpeed(maxScale);
            TxtScaleMid.Text = FormatSpeed(maxScale / 2.0);
        }

        double stepX = width / (MaxSamples - 1);
        double usableHeight = height - 4;

        for (int i = 0; i < MaxSamples; i++)
        {
            var sample = _samples[(_sampleHead + i) % MaxSamples];
            double x = i * stepX;
            double yNet = height - (Math.Clamp(sample.net / maxScale, 0.0, 1.0) * usableHeight) - 2;
            double yDisk = height - (Math.Clamp(sample.disk / maxScale, 0.0, 1.0) * usableHeight) - 2;

            _netPoints[i] = new Point(x, yNet);
            _diskPoints[i] = new Point(x, yDisk);
        }

        // 1. Build Disk Line & Area
        var diskLineGeom = new StreamGeometry();
        using (var ctx = diskLineGeom.Open())
        {
            ctx.BeginFigure(_diskPoints[0], isFilled: false, isClosed: false);
            for (int i = 1; i < MaxSamples; i++) ctx.LineTo(_diskPoints[i], isStroked: true, isSmoothJoin: true);
        }
        diskLineGeom.Freeze();
        DiskLinePath.Data = diskLineGeom;

        var diskAreaGeom = new StreamGeometry();
        using (var ctx = diskAreaGeom.Open())
        {
            ctx.BeginFigure(new Point(0, height), isFilled: true, isClosed: true);
            for (int i = 0; i < MaxSamples; i++) ctx.LineTo(_diskPoints[i], isStroked: false, isSmoothJoin: i > 0);
            ctx.LineTo(new Point(width, height), isStroked: false, isSmoothJoin: false);
        }
        diskAreaGeom.Freeze();
        DiskAreaPath.Data = diskAreaGeom;

        // 2. Build Network Line & Area
        var netLineGeom = new StreamGeometry();
        using (var ctx = netLineGeom.Open())
        {
            ctx.BeginFigure(_netPoints[0], isFilled: false, isClosed: false);
            for (int i = 1; i < MaxSamples; i++) ctx.LineTo(_netPoints[i], isStroked: true, isSmoothJoin: true);
        }
        netLineGeom.Freeze();
        NetLinePath.Data = netLineGeom;

        var netAreaGeom = new StreamGeometry();
        using (var ctx = netAreaGeom.Open())
        {
            ctx.BeginFigure(new Point(0, height), isFilled: true, isClosed: true);
            for (int i = 0; i < MaxSamples; i++) ctx.LineTo(_netPoints[i], isStroked: false, isSmoothJoin: i > 0);
            ctx.LineTo(new Point(width, height), isStroked: false, isSmoothJoin: false);
        }
        netAreaGeom.Freeze();
        NetAreaPath.Data = netAreaGeom;
    }

    private static string FormatSpeed(double bytesPerSec) => bytesPerSec switch
    {
        > 1024 * 1024 * 1024 => $"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):F1} GB/s",
        > 1024 * 1024        => $"{bytesPerSec / (1024.0 * 1024.0):F1} MB/s",
        > 1024               => $"{bytesPerSec / 1024.0:F1} KB/s",
        _                    => $"{bytesPerSec:F0} B/s"
    };

    private static string FormatBytes(long bytes) => bytes switch
    {
        > 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB",
        > 1024L * 1024        => $"{bytes / (1024.0 * 1024.0):F1} MB",
        _                     => $"{bytes / 1024.0:F0} KB"
    };
}
