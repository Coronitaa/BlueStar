namespace BlueStar.App.Services;

/// <summary>Column math for grids whose cards stretch to fill the row evenly.</summary>
public static class AdaptiveColumns
{
    /// <summary>
    /// As many columns as fit with cards at least <paramref name="minCardWidth"/> wide, but enough that no card passes
    /// <paramref name="maxCardWidth"/>; always within [<paramref name="minColumns"/>, <paramref name="maxColumns"/>].
    /// </summary>
    public static int Compute(double availableWidth, double minCardWidth, double maxCardWidth, int minColumns = 1, int maxColumns = 12)
    {
        var lo = Math.Max(1, minColumns);
        var hi = Math.Max(lo, maxColumns);
        if (availableWidth <= 0 || minCardWidth <= 0) return lo;
        var fit = (int)Math.Floor(availableWidth / minCardWidth);
        var needed = maxCardWidth > 0 ? (int)Math.Ceiling(availableWidth / maxCardWidth) : 1;
        return Math.Clamp(Math.Max(fit, needed), lo, hi);
    }
}
