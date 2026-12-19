using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BlueStar.Core.Interfaces;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Activates and renews the licence in %APPDATA%\ReFix\blu.lic.
/// Port of ReFix's src/overlay/blu_activation.cpp (GPL-3.0-or-later). Nothing here logs.
/// </summary>
public sealed class BluActivationService : IBluActivation
{
    internal const string HttpClientName = "bluestar-blu";

    private const int MaxReply = 4096, WriteAttempts = 10;
    private const long RenewAfter = 48 * 60 * 60;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WriteRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan QuotaBackoffFallback = TimeSpan.FromHours(1);
    private static readonly TimeSpan ServerErrorBackoff = TimeSpan.FromMinutes(15);
    private static Uri? ResolveActivateUri()
    {
        var raw = Environment.GetEnvironmentVariable("BLUESTAR_BLU_ACTIVATE_URL")
                  ?? Storage.BundledSecrets.Load()?.BluActivateUrl;
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) ? uri : null;
    }

    private readonly HttpClient _http;
    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<byte[]?> _machineId;
    private readonly byte[] _publicKey;
    private readonly object _writeGate = new();
    private readonly object _refreshGate = new();
    private Task<BluActivationResult?>? _inFlightRefresh;
    private DateTimeOffset _refreshBackoffUntilUtc = DateTimeOffset.MinValue;

    public BluActivationService(HttpClient http)
        : this(http, BluMembershipService.DefaultPath(), () => DateTimeOffset.UtcNow,
            BluMembershipService.CurrentMachineId, BluMembershipService.PublicKey)
    {
    }

    internal BluActivationService(HttpClient http, string? path, Func<DateTimeOffset> now, Func<byte[]?> machineId, byte[] publicKey)
    {
        _http = http;
        _http.Timeout = RequestTimeout;
        _http.MaxResponseContentBufferSize = MaxReply;
        _path = path;
        _now = now;
        _machineId = machineId;
        _publicKey = publicKey;
    }

    public async Task<BluActivationResult> ActivateAsync(string typedCode, CancellationToken cancellationToken = default)
    {
        var code = BluMembershipService.NormalizeCode(typedCode);
        if (code.Length == 0) return BluActivationResult.BadCode;

        try
        {
            var device = BluMembershipService.DeviceTag(_machineId(), code);
            if (_path is null || device.Length == 0) return BluActivationResult.ServerError;

            var reply = await RequestAsync(code, device, refresh: false, cancellationToken).ConfigureAwait(false);
            if (reply.Result != BluActivationResult.Success) return reply.Result;

            return Replace(() => Licence(code, reply.Token, Now(), reply.Slots, slotLost: false))
                ? BluActivationResult.Success
                : BluActivationResult.SaveFailed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return BluActivationResult.Offline; // unreachable, timed out or oversized
        }
        catch (Exception)
        {
            return BluActivationResult.ServerError; // details are dropped: they could include licence data
        }
    }

    public Task RenewIfDueAsync(CancellationToken cancellationToken = default)
        => RefreshSavedAsync(forceServerCheck: false, cancellationToken);

    public Task<BluActivationResult?> VerifyWithServerAsync(CancellationToken cancellationToken = default)
        => RefreshSavedAsync(forceServerCheck: true, cancellationToken);

    private Task<BluActivationResult?> RefreshSavedAsync(bool forceServerCheck, CancellationToken cancellationToken)
    {
        lock (_refreshGate)
        {
            if (_now() < _refreshBackoffUntilUtc)
            {
                return Task.FromResult<BluActivationResult?>(BluActivationResult.Offline);
            }

            if (_inFlightRefresh is { IsCompleted: false } existing)
            {
                return existing;
            }

            var task = RefreshSavedCoreAsync(forceServerCheck, cancellationToken);
            _inFlightRefresh = task;
            return task;
        }
    }

    private async Task<BluActivationResult?> RefreshSavedCoreAsync(bool forceServerCheck, CancellationToken cancellationToken)
    {
        try
        {
            if (Read() is not { } saved) return null;

            var device = BluMembershipService.DeviceTag(_machineId(), saved.Code);
            var now = Now();
            var state = BluMembershipService.Verify(saved.Token, device, _publicKey, now, saved.LastSeen, out var issued).State;
            if (state is not (BluMembershipState.Active or BluMembershipState.Expired)) return null;

            // Like ReFix, only a genuine licence of this PC is renewed/checked.
            var due = forceServerCheck
                || state == BluMembershipState.Expired
                || (state == BluMembershipState.Active && now - issued >= RenewAfter);
            if (!due) return null;

            var reply = await RequestAsync(saved.Code, device, refresh: true, cancellationToken, applyBackoffOnTransient: true).ConfigureAwait(false);
            if (reply.Result == BluActivationResult.Revoked)
            {
                DeleteIfMatching(saved.Code, saved.Token);
                return BluActivationResult.Revoked;
            }

            if (reply.Result is not (BluActivationResult.Success or BluActivationResult.SlotLost))
                return reply.Result;

            Replace(() =>
            {
                // ReFix may have rewritten the file while we waited: act only on the licence we asked about.
                if (Read() is not { } current || current.Code != saved.Code || current.Token != saved.Token) return null;
                return reply.Result == BluActivationResult.Success
                    ? Licence(current.Code, reply.Token, Now(), reply.Slots, slotLost: false)
                    : Licence(current.Code, current.Token, current.LastSeen, current.Slots, slotLost: true);
            });
            return reply.Result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception)
        {
            // Offline or unreadable: nothing changes, and the next start tries again.
            return BluActivationResult.Offline;
        }
        finally
        {
            lock (_refreshGate)
            {
                _inFlightRefresh = null;
            }
        }
    }

    private void DeleteIfMatching(string code, string token)
    {
        if (_path is null) return;
        lock (_writeGate)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (Read() is not { } current || current.Code != code || current.Token != token) return;
                    File.Delete(_path);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < WriteAttempts)
                {
                    Thread.Sleep(WriteRetryDelay);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return;
                }
            }
        }
    }

    private long Now() => _now().ToUnixTimeSeconds();

    private async Task<(BluActivationResult Result, string Token, int Slots)> RequestAsync(
        string code, string device, bool refresh, CancellationToken cancellationToken, bool applyBackoffOnTransient = false)
    {
        var activateUri = ResolveActivateUri();
        if (activateUri == null) return (BluActivationResult.Offline, "", 0);
        // The code and device tag are [A-Z0-9-] and hex: nothing to escape. Same body as ReFix.
        var body = $"{{\"code\":\"{code}\",\"device\":\"{device}\"{(refresh ? ",\"refresh\":true" : "")}}}";
        using var content = new StringContent(body, new MediaTypeHeaderValue("application/json"));
        using var response = await _http.PostAsync(activateUri, content, cancellationToken).ConfigureAwait(false);
        var rawText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        // As in ReFix, the body decides whatever the status code for known JSON replies (e.g. 400 BadRequest).
        JsonDocument? json = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(rawText))
            {
                json = JsonDocument.Parse(rawText);
            }
        }
        catch (JsonException)
        {
            if (applyBackoffOnTransient &&
                (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500))
            {
                ApplyTransientBackoff(response, rawText);
                return (BluActivationResult.Offline, "", 0);
            }
            throw;
        }

        using (json)
        {
            if (json == null)
            {
                if (applyBackoffOnTransient &&
                    (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500))
                {
                    ApplyTransientBackoff(response, rawText);
                    return (BluActivationResult.Offline, "", 0);
                }
                return (BluActivationResult.ServerError, "", 0);
            }

            var root = json.RootElement;
            string Text(string name) =>
                root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()!
                    : "";

            var token = Text("token");
            if (token.Length > 0)
            {
                // Nothing is stored unless it is a genuine, current licence for this PC.
                var state = BluMembershipService.Verify(token, device, _publicKey, Now(), 0).State;
                // A fresh token that is already expired or "from the future" means this PC's clock is off.
                if (state is BluMembershipState.ClockWrong or BluMembershipState.Expired)
                    return (BluActivationResult.ClockWrong, "", 0);
                if (state != BluMembershipState.Active)
                    return (BluActivationResult.ServerError, "", 0);
                var slots = root.TryGetProperty("slots_used", out var used) && int.TryParse(used.ToString(), out var n) ? n : 0;
                return (BluActivationResult.Success, token, slots);
            }

            var error = Text("error");
            var knownResult = error switch
            {
                "unknown" => (BluActivationResult?)BluActivationResult.UnknownCode,
                "slot_lost" => BluActivationResult.SlotLost,
                "expired" => BluActivationResult.Expired,
                "revoked" => BluActivationResult.Revoked,
                _ => null
            };
            if (knownResult.HasValue)
                return (knownResult.Value, "", 0);

            if (applyBackoffOnTransient &&
                (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500))
            {
                ApplyTransientBackoff(response, rawText);
                return (BluActivationResult.Offline, "", 0);
            }

            return (BluActivationResult.ServerError, "", 0);
        }
    }

    private void ApplyTransientBackoff(HttpResponseMessage response, string? rawText)
    {
        TimeSpan backoff;
        if (WorkerCircuitBreaker.IsQuotaExhaustionResponse(response.StatusCode, rawText))
        {
            backoff = WorkerCircuitBreaker.ResolveRetryAfterDuration(response) ?? QuotaBackoffFallback;
        }
        else
        {
            backoff = WorkerCircuitBreaker.ResolveRetryAfterDuration(response) ?? ServerErrorBackoff;
        }

        lock (_refreshGate)
        {
            var candidate = _now().Add(backoff);
            if (candidate > _refreshBackoffUntilUtc)
            {
                _refreshBackoffUntilUtc = candidate;
            }
        }
    }

    private (string Code, string Token, long LastSeen, int Slots)? Read()
    {
        if (_path is null || !File.Exists(_path)) return null;
        var lines = BluMembershipService.ReadShared(_path).Split('\n');
        if (lines.Length < 2) return null;
        var code = BluMembershipService.NormalizeCode(lines[0]);
        if (code.Length == 0) return null;
        long Number(int i) => lines.Length > i ? BluMembershipService.ParseLeadingNumber(lines[i]) : 0;
        return (code, lines[1], Number(2), (int)Number(3));
    }

    // ReFix's exact format: five lines, each ended by '\n'.
    private static string Licence(string code, string token, long lastSeen, int slots, bool slotLost)
        => $"{code}\n{token}\n{lastSeen}\n{slots}\n{(slotLost ? 1 : 0)}\n";

    /// <summary>
    /// Atomically replaces the licence with what <paramref name="build"/> returns (null: leave it alone).
    /// ReFix holding the file open blocks the swap, so it is retried, rebuilding each time. False if it could not be saved.
    /// </summary>
    private bool Replace(Func<string?> build)
    {
        lock (_writeGate)
        {
            var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (build() is not { } text) return true;
                        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            stream.Write(Encoding.ASCII.GetBytes(text));
                            stream.Flush(flushToDisk: true);
                        }

                        // The disk flush is slow: check again that ReFix has not saved another licence meanwhile.
                        if (build() is null) return true;
                        File.Move(temp, _path!, overwrite: true);
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < WriteAttempts)
                    {
                        Thread.Sleep(WriteRetryDelay);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
            finally
            {
                // The temp file holds the code: never leave it behind. A no-op after a successful move.
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
