using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace BlueStar.Infrastructure.Mods.Ue4ss;

/// <summary>
/// Line-preserving INI model for UE4SS-settings.ini: comments, blank lines, order and spacing survive a round trip.
/// Only the value part of a changed key is rewritten.
/// </summary>
public sealed class Ue4ssIniDocument
{
    private static readonly Regex SectionLine = new(@"^\s*\[(?<name>[^\]]+)\]\s*$", RegexOptions.Compiled);
    private static readonly Regex KeyLine = new(@"^(?<prefix>\s*(?<key>[^=;\[][^=]*?)\s*=\s*)(?<value>.*?)\s*$", RegexOptions.Compiled);

    private readonly List<string> _lines;
    private readonly string _newline;
    private readonly bool _endsWithNewline;

    private Ue4ssIniDocument(List<string> lines, string newline, bool endsWithNewline)
    {
        _lines = lines;
        _newline = newline;
        _endsWithNewline = endsWithNewline;
    }

    public static Ue4ssIniDocument Parse(string? text)
    {
        text ??= string.Empty;
        var newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
        var endsWithNewline = text.EndsWith('\n');
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (endsWithNewline && lines.Count > 0) lines.RemoveAt(lines.Count - 1);
        return new Ue4ssIniDocument(lines, newline, endsWithNewline);
    }

    public override string ToString() =>
        string.Join(_newline, _lines) + (_endsWithNewline && _lines.Count > 0 ? _newline : string.Empty);

    /// <summary>Every active (non-comment) key as (section, key, value), in file order.</summary>
    public IEnumerable<(string Section, string Key, string Value)> Entries()
    {
        var section = string.Empty;
        foreach (var line in _lines)
        {
            if (TrySection(line, out var s)) { section = s; continue; }
            if (TryKey(line, out var key, out var value, out _)) yield return (section, key, value);
        }
    }

    public string? Get(string section, string key)
    {
        foreach (var e in Entries())
            if (e.Section.Equals(section, StringComparison.OrdinalIgnoreCase) && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                return e.Value;
        return null;
    }

    public bool Has(string section, string key) => Get(section, key) != null;

    /// <summary>Updates the value in place (keeping its spacing), or adds the key at the end of its section.</summary>
    public void Set(string section, string key, string value)
    {
        var current = string.Empty;
        var lastInSection = -1;
        var sectionFound = false;

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (TrySection(line, out var s))
            {
                current = s;
                if (current.Equals(section, StringComparison.OrdinalIgnoreCase)) { sectionFound = true; lastInSection = i; }
                continue;
            }

            if (!current.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(line)) lastInSection = i;

            if (TryKey(line, out var k, out _, out var prefixLen) && k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                _lines[i] = line[..prefixLen] + value;
                return;
            }
        }

        if (sectionFound)
        {
            _lines.Insert(lastInSection + 1, $"{key} = {value}");
            return;
        }

        if (_lines.Count > 0 && !string.IsNullOrWhiteSpace(_lines[^1])) _lines.Add(string.Empty);
        _lines.Add($"[{section}]");
        _lines.Add($"{key} = {value}");
    }

    private static bool TrySection(string line, out string name)
    {
        var m = SectionLine.Match(line);
        name = m.Success ? m.Groups["name"].Value.Trim() : string.Empty;
        return m.Success;
    }

    private static bool TryKey(string line, out string key, out string value, out int prefixLength)
    {
        key = value = string.Empty;
        prefixLength = 0;
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is ';' or '#' or '[') return false;
        var m = KeyLine.Match(line);
        if (!m.Success) return false;
        key = m.Groups["key"].Value.Trim();
        value = m.Groups["value"].Value;
        prefixLength = m.Groups["prefix"].Length;
        return true;
    }
}

/// <summary>Reads and saves UE4SS-settings.ini atomically, keeping a .bak of the previous file.</summary>
public static class Ue4ssSettingsFile
{
    public static string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;

    public static void SaveAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
        else File.Move(tmp, path);
    }
}
