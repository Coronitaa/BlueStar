using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Thread-safe, disk-persisted circuit breaker for Cloudflare Worker scopes.
/// Survives app restarts so clients respect daily KV quota exhaustion (resetting at 00:00 UTC)
/// instead of hammering Workers on every relaunch.
/// </summary>
public sealed class WorkerCircuitBreaker
{
    private static readonly TimeSpan MinQuotaBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxQuotaBackoff = TimeSpan.FromHours(24);
    private static readonly string[] QuotaKeywords =
    [
        "kv",
        "quota",
        "limit exceeded",
        "daily limit",
        "too many requests"
    ];

    private readonly string _statePath;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private Dictionary<string, DateTimeOffset> _openUntil = new(StringComparer.OrdinalIgnoreCase);

    public WorkerCircuitBreaker(string? statePath = null, Func<DateTimeOffset>? now = null)
    {
        _statePath = !string.IsNullOrWhiteSpace(statePath)
            ? statePath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar",
                "worker_circuit_state.json");
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    public bool IsOpen(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return false;
        lock (_lock)
        {
            if (!_openUntil.TryGetValue(scope, out var until))
                return false;

            if (_now() >= until)
            {
                _openUntil.Remove(scope);
                SaveLocked();
                return false;
            }

            return true;
        }
    }

    public DateTimeOffset? GetOpenUntil(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return null;
        lock (_lock)
        {
            if (!_openUntil.TryGetValue(scope, out var until))
                return null;

            if (_now() >= until)
            {
                _openUntil.Remove(scope);
                SaveLocked();
                return null;
            }

            return until;
        }
    }

    public void Trip(string scope, TimeSpan duration, string reason)
    {
        if (string.IsNullOrWhiteSpace(scope) || duration <= TimeSpan.Zero) return;
        lock (_lock)
        {
            var candidate = _now().Add(duration);
            if (_openUntil.TryGetValue(scope, out var existing) && existing >= candidate)
                return;

            _openUntil[scope] = candidate;
            SaveLocked();
        }
    }

    public void TripForQuotaExhaustion(string scope, HttpResponseMessage? response, string? bodySnippet = null)
    {
        var duration = ResolveRetryAfterDuration(response) ?? ComputeUntilNextUtcMidnightWithJitter(_now());
        Trip(scope, duration, "Cloudflare KV quota exhausted");
    }

    public static bool IsQuotaExhaustionResponse(HttpStatusCode statusCode, string? responseBody)
    {
        if (statusCode == HttpStatusCode.TooManyRequests)
            return true;

        if (statusCode is HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable &&
            !string.IsNullOrWhiteSpace(responseBody))
        {
            foreach (var keyword in QuotaKeywords)
            {
                if (responseBody.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public static TimeSpan? ResolveRetryAfterDuration(HttpResponseMessage? response)
    {
        var retryAfter = response?.Headers?.RetryAfter;
        if (retryAfter == null) return null;

        TimeSpan? duration = null;
        if (retryAfter.Delta.HasValue)
        {
            duration = retryAfter.Delta.Value;
        }
        else if (retryAfter.Date.HasValue)
        {
            duration = retryAfter.Date.Value - DateTimeOffset.UtcNow;
        }

        if (!duration.HasValue || duration.Value <= TimeSpan.Zero)
            return null;

        if (duration.Value < MinQuotaBackoff) return MinQuotaBackoff;
        if (duration.Value > MaxQuotaBackoff) return MaxQuotaBackoff;
        return duration.Value;
    }

    public static TimeSpan ComputeUntilNextUtcMidnightWithJitter(DateTimeOffset nowUtc)
    {
        var utc = nowUtc.ToUniversalTime();
        var nextMidnight = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 5, 0, TimeSpan.Zero).AddDays(1);
        var jitterMinutes = Random.Shared.Next(0, 21);
        var duration = (nextMidnight - utc).Add(TimeSpan.FromMinutes(jitterMinutes));
        if (duration < MinQuotaBackoff) return MinQuotaBackoff;
        if (duration > MaxQuotaBackoff) return MaxQuotaBackoff;
        return duration;
    }

    public void Reset(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return;
        lock (_lock)
        {
            if (_openUntil.Remove(scope))
            {
                SaveLocked();
            }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var json = File.ReadAllText(_statePath);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(json);
            if (parsed == null) return;

            var now = _now();
            var loaded = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value > now)
                {
                    loaded[kvp.Key] = kvp.Value;
                }
            }
            lock (_lock)
            {
                _openUntil = loaded;
            }
        }
        catch
        {
            // Ignore unreadable circuit breaker state files.
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var tmp = _statePath + ".tmp";
            var json = JsonSerializer.Serialize(_openUntil);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch
        {
            // Never fail callers if circuit breaker persistence fails.
        }
    }
}
