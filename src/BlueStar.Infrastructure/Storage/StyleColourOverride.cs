namespace BlueStar.Infrastructure.Storage;

/// <summary>The user's colours for one BLU style as "#RRGGBB"; null means the style's own default.</summary>
public sealed record StyleColourOverride
{
    public string? Primary { get; init; }
    public string? Secondary { get; init; }
    public string? Background { get; init; }
    public string? Surface { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Primary is null && Secondary is null && Background is null && Surface is null;
}
