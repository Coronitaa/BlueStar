namespace BlueStar.Core.Models;

/// <summary>
/// A user-facing message produced below the UI: a resource key plus the English text that doubles as the fallback.
/// The UI looks <see cref="Key"/> up in its string tables; <see cref="Args"/> may hold nested texts (localized the same way).
/// </summary>
public sealed record LocalizedText(string Key, string EnglishFormat, params object[] Args)
{
    /// <summary>English text, used in logs and when no translation exists.</summary>
    public override string ToString() => Format((_, english) => english);

    /// <summary>Formats with <paramref name="lookup"/>(key, english) as the string table.</summary>
    public string Format(Func<string, string, string> lookup) =>
        string.Format(lookup(Key, EnglishFormat), Args.Select(a => a is LocalizedText t ? (object)t.Format(lookup) : a).ToArray());
}

/// <summary>An install failure whose reason the UI can translate; <see cref="Exception.Message"/> is the English text.</summary>
public sealed class LocalizedModException(LocalizedText text, Exception? inner = null)
    : InvalidOperationException(text.ToString(), inner)
{
    public LocalizedText Text { get; } = text;
}
