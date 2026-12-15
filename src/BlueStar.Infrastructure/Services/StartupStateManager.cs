using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Tracks incomplete startup attempts across launches so repeated crashes enter safe mode automatically,
/// matching the <c>--safe-mode</c> recovery pattern.
/// </summary>
public sealed class StartupStateManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _statePath;
    private readonly ILogger? _logger;

    public StartupStateManager(string? statePath = null, ILogger? logger = null)
    {
        _logger = logger;
        _statePath = !string.IsNullOrWhiteSpace(statePath)
            ? statePath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "startup-state.json");
    }

    public bool IsSafeMode { get; private set; }
    public int IncompleteStarts { get; private set; }

    /// <summary>
    /// Evaluates <paramref name="args"/> and persisted state, incrementing <see cref="IncompleteStarts"/>
    /// until <see cref="MarkFirstFrameSucceeded"/> clears it.
    /// </summary>
    public bool BeginStartup(string[]? args = null)
    {
        var forced = args?.Any(a => string.Equals(a, "--safe-mode", StringComparison.OrdinalIgnoreCase)) == true;
        var state = Load();
        var nextIncomplete = state.IncompleteStarts + 1;
        IsSafeMode = forced || state.SafeMode || state.IncompleteStarts >= 2;
        IncompleteStarts = nextIncomplete;

        Save(new StartupStateData { SafeMode = IsSafeMode, IncompleteStarts = nextIncomplete });
        return IsSafeMode;
    }

    /// <summary>
    /// Resets the incomplete-start counter once the UI reaches its first rendered frame cleanly.
    /// </summary>
    public void MarkFirstFrameSucceeded()
    {
        IncompleteStarts = 0;
        Save(new StartupStateData { SafeMode = false, IncompleteStarts = 0 });
    }

    private StartupStateData Load()
    {
        try
        {
            if (File.Exists(_statePath))
            {
                var json = File.ReadAllText(_statePath);
                var data = JsonSerializer.Deserialize<StartupStateData>(json, JsonOptions);
                if (data != null) return data;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not read startup-state.json");
        }
        return new StartupStateData();
    }

    private void Save(StartupStateData data)
    {
        try
        {
            var dir = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Could not persist startup-state.json");
        }
    }

    private sealed class StartupStateData
    {
        public bool SafeMode { get; set; }
        public int IncompleteStarts { get; set; }
    }
}
