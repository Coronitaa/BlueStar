using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Infrastructure.Storage;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Shared token-bucket rate limiter honoring <see cref="AppSettingsService.MaxDownloadSpeedKbps"/>.
/// Supports hot changes from Settings while a download is already active.
/// </summary>
public sealed class DownloadBandwidthLimiter
{
    private readonly AppSettingsService? _settings;
    private readonly Func<int>? _limitKbpsOverride;
    private readonly object _gate = new();
    private double _availableTokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public DownloadBandwidthLimiter(AppSettingsService? settings = null)
    {
        _settings = settings;
    }

    internal DownloadBandwidthLimiter(Func<int> limitKbpsOverride)
    {
        _limitKbpsOverride = limitKbpsOverride;
    }

    public int LimitBytesPerSecond
    {
        get
        {
            int kbps = _limitKbpsOverride?.Invoke() ?? _settings?.MaxDownloadSpeedKbps ?? 0;
            return kbps > 0 ? kbps * 1024 : 0;
        }
    }

    /// <summary>
    /// Waits asynchronously until <paramref name="byteCount"/> bytes are permitted by the active ceiling.
    /// </summary>
    public async Task ThrottleAsync(int byteCount, CancellationToken ct)
    {
        if (byteCount <= 0) return;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int rate = LimitBytesPerSecond;
            if (rate <= 0) return;

            int delayMs = 0;
            lock (_gate)
            {
                long now = Stopwatch.GetTimestamp();
                double elapsedSec = (double)(now - _lastTimestamp) / Stopwatch.Frequency;
                _lastTimestamp = now;

                double maxBurst = Math.Max(rate * 0.5, 64 * 1024);
                _availableTokens = Math.Min(maxBurst, _availableTokens + elapsedSec * rate);

                if (_availableTokens >= byteCount)
                {
                    _availableTokens -= byteCount;
                    return;
                }

                double deficit = byteCount - _availableTokens;
                _availableTokens = 0;
                delayMs = Math.Clamp((int)Math.Ceiling((deficit / rate) * 1000.0), 10, 500);
            }

            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
    }
}
