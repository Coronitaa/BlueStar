using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using BlueStar.App.Services;
using FluentAssertions;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class OnColourContrastTests
{
    public static IEnumerable<object[]> Pairs() =>
        AppearanceService.Styles.Select(s => (s.Id, s.Primary, s.Secondary, s.Surface))
            .Concat(AppearanceService.Presets.Select(p => ("preset-" + p.Id, p.Primary, p.Secondary, AppearanceService.Free.Surface)))
            .Concat(AppearanceService.Colours.Select(c => ("colour-" + c.Id, c.Base, c.Base, AppearanceService.Free.Surface)))
            .Select(t => new object[] { t.Item1, t.Item2, t.Item3, t.Item4 });

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Text_on_primary_and_secondary_fills_reads_at_4_5(string name, Color primary, Color secondary, Color surface)
    {
        foreach (var (what, colour) in new[] { ("primary", primary), ("secondary", secondary) })
        {
            var shades = ColourMath.Derive(colour, surface);
                        foreach (var (state, fill) in new[] { ("base", shades.Base), ("hover", shades.Hover), ("pressed", shades.Pressed) })
                ColourMath.Contrast(ColourMath.OnColor(fill), fill).Should().BeGreaterThanOrEqualTo(4.5, $"{name} {what} {state}");
        }
    }
}
