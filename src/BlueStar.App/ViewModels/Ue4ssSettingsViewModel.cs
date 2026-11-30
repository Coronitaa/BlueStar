using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using BlueStar.Infrastructure.Mods.Ue4ss;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>One hotkey-like entry (any key named *Key) of UE4SS-settings.ini.</summary>
public sealed partial class Ue4ssHotkeyItem : ObservableObject
{
    public Ue4ssHotkeyItem(string section, string key, string value)
    {
        Section = section;
        Key = key;
        _value = value;
    }

    public string Section { get; }
    public string Key { get; }

    [ObservableProperty]
    private string _value;
}

/// <summary>Modal editor for ue4ss\UE4SS-settings.ini: typed controls for common settings plus a raw editor.</summary>
public sealed partial class Ue4ssSettingsViewModel : ObservableObject
{
    private const string General = "General";
    private const string EngineOverride = "EngineVersionOverride";
    private const string Debug = "Debug";

    private readonly Func<string, string, string> _t;
    private string _path = string.Empty;
    private Ue4ssIniDocument _doc = Ue4ssIniDocument.Parse(null);

    public Ue4ssSettingsViewModel(Func<string, string, string>? translate = null)
    {
        _t = translate ?? ((_, fallback) => fallback);
    }

    public string[] GraphicsApiOptions { get; } = ["opengl", "dx11", "d3d11"];

    public ObservableCollection<Ue4ssHotkeyItem> Hotkeys { get; } = [];

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isAdvanced;
    [ObservableProperty] private string _rawText = string.Empty;
    [ObservableProperty] private string _settingsPath = string.Empty;
    [ObservableProperty] private string _engineVersionHint = string.Empty;
    [ObservableProperty] private string _majorVersion = "-1";
    [ObservableProperty] private string _minorVersion = "-1";
    [ObservableProperty] private bool _useUObjectArrayCache;
    [ObservableProperty] private bool _consoleEnabled;
    [ObservableProperty] private bool _guiConsoleEnabled;
    [ObservableProperty] private bool _guiConsoleVisible;
    [ObservableProperty] private string _graphicsApi = "opengl";
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isStatusError;

    /// <summary>Loads the ini for the given exe folder and opens the modal.</summary>
    public void Open(string targetDirectory, (int Major, int Minor)? detectedEngine)
    {
        _path = Ue4ssPaths.SettingsPath(targetDirectory);
        SettingsPath = _path;
        StatusMessage = null;
        IsAdvanced = false;

        EngineVersionHint = detectedEngine is { } v
            ? string.Format(_t("String_Ue4ssEngineHintDetected", "Detected Unreal Engine {0}.{1} (from the executable). Use -1 for automatic detection."), v.Major, v.Minor)
            : _t("String_Ue4ssEngineHintUnknown", "Unreal version not detected. Use -1 for automatic detection.");

        if (!File.Exists(_path))
        {
            Report(_t("String_Ue4ssSettingsMissing", "UE4SS-settings.ini was not found. Run the game once after installing UE4SS."), true);
            _doc = Ue4ssIniDocument.Parse(null);
        }
        else
        {
            _doc = Ue4ssIniDocument.Parse(Ue4ssSettingsFile.Read(_path));
        }

        LoadTypedFromDocument();
        RawText = _doc.ToString();
        IsOpen = true;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void ToggleAdvanced()
    {
        if (!IsAdvanced)
        {
            if (!TryApplyTyped(out var error)) { Report(error!, true); return; }
            RawText = _doc.ToString();
            IsAdvanced = true;
        }
        else
        {
            _doc = Ue4ssIniDocument.Parse(RawText);
            LoadTypedFromDocument();
            IsAdvanced = false;
        }

        StatusMessage = null;
    }

    [RelayCommand]
    private void Save()
    {
        try
        {
            string text;
            if (IsAdvanced)
            {
                text = RawText;
            }
            else
            {
                if (!TryApplyTyped(out var error)) { Report(error!, true); return; }
                text = _doc.ToString();
            }

            Ue4ssSettingsFile.SaveAtomic(_path, text);
            _doc = Ue4ssIniDocument.Parse(text);
            RawText = text;
            Report(_t("String_Ue4ssSettingsSaved", "Settings saved. A backup (.bak) of the previous file was kept."), false);
        }
        catch (Exception ex)
        {
            Report(string.Format(_t("String_Ue4ssSettingsSaveFailed", "Could not save the settings: {0}"), ex.Message), true);
        }
    }

    private void LoadTypedFromDocument()
    {
        MajorVersion = _doc.Get(EngineOverride, "MajorVersion") ?? "-1";
        MinorVersion = _doc.Get(EngineOverride, "MinorVersion") ?? "-1";
        UseUObjectArrayCache = ToBool(_doc.Get(General, "bUseUObjectArrayCache"), true);
        ConsoleEnabled = ToBool(_doc.Get(Debug, "ConsoleEnabled"), false);
        GuiConsoleEnabled = ToBool(_doc.Get(Debug, "GuiConsoleEnabled"), false);
        GuiConsoleVisible = ToBool(_doc.Get(Debug, "GuiConsoleVisible"), false);
        GraphicsApi = _doc.Get(Debug, "GraphicsAPI") ?? "opengl";

        Hotkeys.Clear();
        foreach (var (section, key, value) in _doc.Entries().Where(e => e.Key.EndsWith("Key", StringComparison.OrdinalIgnoreCase)))
            Hotkeys.Add(new Ue4ssHotkeyItem(section, key, value));
    }

    private bool TryApplyTyped(out string? error)
    {
        error = null;
        if (!IsVersionNumber(MajorVersion) || !IsVersionNumber(MinorVersion))
        {
            error = _t("String_Ue4ssVersionInvalid", "Major and minor version must be whole numbers (-1 for automatic).");
            return false;
        }

        SetIfChanged(EngineOverride, "MajorVersion", MajorVersion.Trim());
        SetIfChanged(EngineOverride, "MinorVersion", MinorVersion.Trim());
        SetIfChanged(General, "bUseUObjectArrayCache", FromBool(UseUObjectArrayCache));
        SetIfChanged(Debug, "ConsoleEnabled", FromBool(ConsoleEnabled));
        SetIfChanged(Debug, "GuiConsoleEnabled", FromBool(GuiConsoleEnabled));
        SetIfChanged(Debug, "GuiConsoleVisible", FromBool(GuiConsoleVisible));
        SetIfChanged(Debug, "GraphicsAPI", GraphicsApi);
        foreach (var h in Hotkeys) SetIfChanged(h.Section, h.Key, h.Value);
        return true;
    }

    // Untouched settings stay out of the file; keys the user never changed are not added.
    private void SetIfChanged(string section, string key, string value)
    {
        var current = _doc.Get(section, key);
        if (current == null)
        {
            if (!IsDefault(section, key, value)) _doc.Set(section, key, value);
            return;
        }

        var same = ToBoolOrNull(current) is { } a && ToBoolOrNull(value) is { } b
            ? a == b
            : string.Equals(current, value, StringComparison.OrdinalIgnoreCase);
        if (!same) _doc.Set(section, key, value);
    }

    private static bool IsDefault(string section, string key, string value) =>
        (key, value) switch
        {
            ("MajorVersion" or "MinorVersion", "-1") => true,
            ("bUseUObjectArrayCache", "1") => true,
            ("ConsoleEnabled" or "GuiConsoleEnabled" or "GuiConsoleVisible", "0") => true,
            ("GraphicsAPI", "opengl") => true,
            _ => string.IsNullOrEmpty(value) && section.Length >= 0
        };

    private static bool IsVersionNumber(string s) =>
        int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= -1;

    private static bool? ToBoolOrNull(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => null
    };

    private static bool ToBool(string? s, bool fallback) => ToBoolOrNull(s) ?? fallback;

    private static string FromBool(bool b) => b ? "1" : "0";

    private void Report(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }
}
