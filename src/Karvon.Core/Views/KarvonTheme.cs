using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Karvon.Views;

/// <summary>
/// Karvon's colors, dark or light. They are written as the dark theme's (the design's dark artboards); in the light theme
/// each is the light artboards' color that stands where it stands in the dark ones (<see cref="Map(Color)"/>), else one made
/// from it: a gray's lightness turned around, a dark tint made a pale one, a pale one (text on dark) made deep. The theme is
/// chosen as Karvon Studio starts (Settings > Environment > General > Color theme) and holds until it ends.
/// </summary>
public static class KarvonTheme
{
    /// <summary>The light theme is on (the dark one otherwise).</summary>
    public static bool IsLight { get; private set; }

    /// <summary>Settings' value: dark, light, or the system's.</summary>
    public const string Dark = "dark", Light = "light", System = "system";

    /// <summary>The theme to use, before any window or style is made (they take their colors as they are made).</summary>
    public static void Use(bool light)
    {
        IsLight = light;
        Brushes.Clear();
    }

    /// <summary>
    /// The design's light colors for its dark ones: the shapes at the same place in each artboard's dark and light versions
    /// (start, editor, Git, settings, database console, Jira board, Claude's plan), the most common pair of each.
    /// </summary>
    static readonly Dictionary<uint, uint> DesignLight = new()
    {
        // Surfaces: the frame, panels, cards and inputs, raised and hovered ones, the code's.
        [0x1B1B1D] = 0xEDEDF0, [0x222225] = 0xFFFFFF, [0x2B2B2F] = 0xF3F3F5, [0x303035] = 0xFFFFFF, [0x2C2C30] = 0xFFFFFF,
        [0x29292D] = 0xF4F4F6, [0x1C1C1F] = 0xF7F7F9, [0x1F1F22] = 0xF7F7F9, [0x3A3A40] = 0xEBEBEE, [0x333338] = 0xDADADF,
        [0x26262B] = 0xF0F0F3, [0x323237] = 0xEBEBEE, [0x38383E] = 0xE1E1E6, [0x0C0C0E] = 0x1C1C1F,
        // The selection, Claude's bubble.
        [0x2B3A54] = 0xDDEAF8, [0x26344B] = 0xDDEAF8, [0xBCD0F8] = 0x1C2A44,
        // Text: the main, the second, the dim; line numbers; code.
        [0xE6E6E8] = 0x1C1C1F, [0xA7A7AE] = 0x56565E, [0x75757D] = 0x8A8A93, [0x5E5E66] = 0x9E9EA6, [0xD4D4D4] = 0x1F1F22,
        // The accent and the statuses.
        [0x5B8DEF] = 0x0F6CBD, [0x7AA5F5] = 0x0B5AA0, [0x1F5FBF] = 0x0F6CBD, [0x4FA3E8] = 0x1877C9,
        [0x4FB97F] = 0x1E8E50, [0x3F8A5C] = 0x53A877, [0xE5636E] = 0xC93441, [0xA9505A] = 0xD7646E,
        [0xE0B341] = 0xB87400, [0xD9A03F] = 0xB87400, [0xE8B04B] = 0xE0A030, [0xFFCD6B] = 0xF2BC4A,
        // Code: keywords, types, methods, strings, comments, numbers, control words.
        [0x569CD6] = 0x1A47D6, [0x4EC9B0] = 0x1E7C93, [0xDCDCAA] = 0x7A5A1C, [0xCE9178] = 0xB0281E, [0x6A9955] = 0x3D8A3D,
        [0x57A64A] = 0x3D8A3D, [0xB5CEA8] = 0x0B7D57, [0xC586C0] = 0x9A20C8, [0x9CDCFE] = 0x1F377F, [0x4DB3A6] = 0x1A7D72,
        // A diff's changed words, over its changed lines.
        [0x8A3434] = 0xF2B8BD, [0x2E7D3A] = 0xA8DDB5,
        // As they are: white (text on the accent, avatars), and the colors of things (logos, icons, avatars).
        [0xFFFFFF] = 0xFFFFFF, [0xD97757] = 0xD97757,
    };

    /// <summary>A terminal's 16 colors: VS Code's dark terminal's, or its light one's (black stays black on white).</summary>
    public static Color[] AnsiPalette() =>
        [.. (IsLight
            ? new[] { "#000000", "#CD3131", "#00BC00", "#949800", "#0451A5", "#BC05BC", "#0598BC", "#555555", "#666666", "#CD3131", "#14CE14", "#B5BA00", "#0451A5", "#BC05BC", "#0598BC", "#A5A5A5" }
            : new[] { "#000000", "#CD3131", "#0DBC79", "#E5E510", "#2472C8", "#BC3FBC", "#11A8CD", "#E5E5E5", "#666666", "#F14C4C", "#23D18B", "#F5F543", "#3B8EEA", "#D670D6", "#29B8DB", "#FFFFFF" }).Select(Avalonia.Media.Color.Parse)];

    /// <summary>The color to use for a dark theme's color.</summary>
    public static Color Map(Color dark) => IsLight ? ToLight(dark) : dark;

    /// <summary>The light theme's color for a dark theme's.</summary>
    internal static Color ToLight(Color dark)
    {
        var rgb = (uint)(dark.R << 16 | dark.G << 8 | dark.B);
        if (DesignLight.TryGetValue(rgb, out var light))
            return Avalonia.Media.Color.FromArgb(dark.A, (byte)(light >> 16), (byte)(light >> 8), (byte)light);
        var hsl = dark.ToHsl();
        double l = hsl.L, s = hsl.S;
        // Black and see-through: a shade or a shadow, as it is.
        if (l < 0.06 && dark.A < 255)
            return dark;
        if (s < 0.14)
        {
            // A gray: a dark one (a surface, a line) a light one; a light one (text) a dark one.
            l = l < 0.3 ? 1.0 - (l - 0.04) * 0.55 : Math.Clamp(1.05 - l * 1.03, 0.08, 0.75);
            return HslColor.ToRgb(hsl.H, s, l, dark.A / 255.0);
        }
        // A tint: dark ones (a selection, a badge's ground) pale; pale ones (text on dark) deep; the rest a little deeper.
        l = l <= 0.28 ? 0.93 + (0.28 - l) * 0.2 : l >= 0.72 ? 0.36 : Math.Min(l, 0.5);
        return HslColor.ToRgb(hsl.H, s, Math.Clamp(l, 0, 0.98), dark.A / 255.0);
    }

    /// <summary>The color to use for a dark theme's color, written as "#RRGGBB" or "#AARRGGBB".</summary>
    public static Color Color(string dark) => Map(Avalonia.Media.Color.Parse(dark));

    /// <summary><see cref="Color(string)"/> written as "#RRGGBB" (or "#AARRGGBB"), for what takes a color as text.</summary>
    public static string Hex(string dark)
    {
        if (!IsLight)
            return dark;
        var c = Color(dark);
        return c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    static readonly Dictionary<string, IImmutableSolidColorBrush> Brushes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A brush of <see cref="Color(string)"/>, one for each color.</summary>
    public static IImmutableSolidColorBrush Brush(string dark)
    {
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(dark, out var brush))
                Brushes[dark] = brush = new ImmutableSolidColorBrush(Color(dark));
            return brush;
        }
    }
}

/// <summary><c>{v:ThemeBrush '#2B2B2F'}</c>: a dark theme's color as a brush, the light theme's in its place when it is on.</summary>
public sealed class ThemeBrushExtension(string color) : MarkupExtension
{
    public string Color { get; } = color;

    public override object ProvideValue(IServiceProvider serviceProvider) => KarvonTheme.Brush(Color);
}

/// <summary><c>{v:ThemeColor '#2B2B2F'}</c>: a dark theme's color, the light theme's in its place when it is on.</summary>
public sealed class ThemeColorExtension(string color) : MarkupExtension
{
    public string Color { get; } = color;

    public override object ProvideValue(IServiceProvider serviceProvider) => KarvonTheme.Color(Color);
}
