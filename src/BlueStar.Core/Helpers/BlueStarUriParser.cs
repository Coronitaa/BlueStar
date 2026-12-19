using System;

namespace BlueStar.Core.Helpers;

/// <summary>Action encoded by a <c>bluestar://</c> deep link.</summary>
public enum BlueStarLinkAction
{
    /// <summary>Open the game's detail view in Explore (e.g. <c>bluestar://explore/730</c>).</summary>
    ExploreGame,

    /// <summary>Open an existing installed instance for the AppID if present; otherwise open it in Explore.</summary>
    InstanceOrExploreGame
}

/// <summary>Parsed target of a <c>bluestar://</c> deep link.</summary>
public sealed record BlueStarLinkTarget(BlueStarLinkAction Action, uint AppId);

/// <summary>
/// Parses <c>bluestar://</c> protocol links used by the website (e.g. <c>bluestar://explore/{appId}</c>).
/// </summary>
public static class BlueStarUriParser
{
    public const string Scheme = "bluestar";
    private const string SchemePrefix = "bluestar://";

    /// <summary>Returns true when <paramref name="value"/> uses the <c>bluestar://</c> URI scheme.</summary>
    public static bool IsBlueStarUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim().Trim('"');
        return trimmed.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses a <c>bluestar://</c> link into a typed navigation target, or returns <c>null</c> if invalid.
    /// Supported forms:
    /// <list type="bullet">
    ///   <item><description><c>bluestar://explore/{appId}</c> and <c>bluestar://explore?appId={appId}</c></description></item>
    ///   <item><description><c>bluestar://app/{appId}</c>, <c>bluestar://game/{appId}</c>, <c>bluestar://open/{appId}</c>, <c>bluestar://{appId}</c></description></item>
    ///   <item><description><c>bluestar://instance/{appId}</c>, <c>bluestar://library/{appId}</c></description></item>
    /// </list>
    /// </summary>
    public static BlueStarLinkTarget? TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Trim().Trim('"');
        if (!cleaned.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase)) return null;

        if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var host = uri.Host.Trim().ToLowerInvariant();
        var pathSegment = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var firstSegment = pathSegment.Length > 0 ? pathSegment[0] : string.Empty;

        // Direct numeric host: bluestar://730
        if (TryParsePositiveAppId(host, out var directAppId))
        {
            return new BlueStarLinkTarget(BlueStarLinkAction.ExploreGame, directAppId);
        }

        BlueStarLinkAction? action = host switch
        {
            "explore" or "app" or "game" or "open" => BlueStarLinkAction.ExploreGame,
            "instance" or "library" => BlueStarLinkAction.InstanceOrExploreGame,
            _ => null
        };

        if (action is null) return null;

        if (TryParsePositiveAppId(firstSegment, out var pathAppId))
        {
            return new BlueStarLinkTarget(action.Value, pathAppId);
        }

        if (TryParseQueryAppId(uri.Query, out var queryAppId))
        {
            return new BlueStarLinkTarget(action.Value, queryAppId);
        }

        return null;
    }

    private static bool TryParseQueryAppId(string query, out uint appId)
    {
        appId = 0;
        if (string.IsNullOrWhiteSpace(query)) return false;

        var trimmed = query.TrimStart('?');
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = Uri.UnescapeDataString(part[..eq]);
            if (key.Equals("appId", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("id", StringComparison.OrdinalIgnoreCase))
            {
                var val = Uri.UnescapeDataString(part[(eq + 1)..]);
                return TryParsePositiveAppId(val, out appId);
            }
        }

        return false;
    }

    private static bool TryParsePositiveAppId(string? text, out uint appId)
    {
        appId = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return uint.TryParse(text.Trim(), out appId) && appId > 0;
    }
}
