using Avalonia.Media;
using Karvon.Views;

namespace Karvon.Tests;

/// <summary>The light theme's colors, made from the dark theme's.</summary>
public class KarvonThemeTests
{
    static string Light(string dark) => KarvonTheme.ToLight(Color.Parse(dark)) is var c ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : "";

    [Theory]
    // The design's own pairs: the panels, the cards, the lines, the text, the accent, the selection.
    [InlineData("#222225", "#FFFFFFFF")]
    [InlineData("#2B2B2F", "#FFF3F3F5")]
    [InlineData("#333338", "#FFDADADF")]
    [InlineData("#E6E6E8", "#FF1C1C1F")]
    [InlineData("#A7A7AE", "#FF56565E")]
    [InlineData("#5B8DEF", "#FF0F6CBD")]
    [InlineData("#2B3A54", "#FFDDEAF8")]
    // A see-through one keeps how much it shows.
    [InlineData("#1F4FB97F", "#1F1E8E50")]
    // White stays (text on the accent); a shadow stays.
    [InlineData("#FFFFFF", "#FFFFFFFF")]
    [InlineData("#99000000", "#99000000")]
    public void The_design_s_colors_have_its_light_ones(string dark, string light) => Assert.Equal(light, Light(dark));

    [Fact]
    public void Other_colors_are_turned_around_as_the_light_theme_needs()
    {
        // A dark gray (a surface) light, a light gray (text) dark.
        Assert.True(KarvonTheme.ToLight(Color.Parse("#2E2E33")).ToHsl().L > 0.85);
        Assert.True(KarvonTheme.ToLight(Color.Parse("#C8C8C8")).ToHsl().L < 0.3);
        // A dark tint (a badge's ground) pale, keeping its hue; a pale one (text on dark) deep.
        var badge = KarvonTheme.ToLight(Color.Parse("#3A2A1A"));
        Assert.True(badge.ToHsl().L > 0.9);
        Assert.InRange(badge.ToHsl().H, 20, 40);
        Assert.True(KarvonTheme.ToLight(Color.Parse("#FFD7D5")).ToHsl().L < 0.5);
        // The dark theme's colors are as written while it is on.
        Assert.False(KarvonTheme.IsLight);
        Assert.Equal(Color.Parse("#2E2E33"), KarvonTheme.Color("#2E2E33"));
    }
}
