using System.Globalization;
using Avalonia;
using Avalonia.Controls;

using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Karvon.ViewModels;

namespace Karvon.Views;

public sealed class IconConverter : IValueConverter
{
    public static readonly IconConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        string key when key.StartsWith("material:", StringComparison.Ordinal) && MaterialIcons.Image(key[9..]) is { } image =>
            new Image { Source = image, Width = 16, Height = 16 },
        string key => new VsIcon { Kind = key.StartsWith("material:", StringComparison.Ordinal) ? "file" : key },
        _ => null,
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Status bar color: blue when ready, orange while building/running, purple without a solution.</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    public static readonly StatusBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        StatusKind.Busy or StatusKind.Running => new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#B5622A")),
        StatusKind.NoSolution => new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#68217A")),
        _ => new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#1F5FBF")),
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>1 when any input is true, else 0: VS shows a tab's close button only on the active or hovered tab.</summary>
public sealed class AnyTrueToOpacityConverter : IMultiValueConverter
{
    public static readonly AnyTrueToOpacityConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Any(v => v is true) ? 1.0 : 0.0;
}

/// <summary>
/// A document tab's close button: shown over the tab the pointer is on, and on the chosen tab unless it has changes (its
/// dot shows then). Values: selected, pointer over, dirty.
/// </summary>
public sealed class TabCloseOpacityConverter : IMultiValueConverter
{
    public static readonly TabCloseOpacityConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [var selected, var over, var dirty] && (over is true || selected is true && dirty is not true) ? 1.0 : 0.0;
}

public sealed class ColorStringConverter : IValueConverter
{
    public static readonly ColorStringConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s ? new SolidColorBrush(Karvon.Views.KarvonTheme.Color(s)) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Repository and shared-folder rows of Git Changes in semibold, folders and files regular.</summary>
public sealed class GitRowWeightConverter : IValueConverter
{
    public static readonly GitRowWeightConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ViewModels.GitRowKind.Repository or ViewModels.GitRowKind.Root ? FontWeight.SemiBold : FontWeight.Normal;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A path's file name and its folder (the home folder as ~), for lists of recent solutions.</summary>
public static class PathConverters
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static readonly IValueConverter Name = new FuncValueConverter<string?, string>(path => System.IO.Path.GetFileName((path ?? "").TrimEnd('/', '\\')));

    public static readonly IValueConverter Folder = new FuncValueConverter<string?, string>(path =>
    {
        var folder = System.IO.Path.GetDirectoryName((path ?? "").TrimEnd('/', '\\')) ?? "";
        return Home.Length > 0 && (folder == Home || folder.StartsWith(Home + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)) ? "~" + folder[Home.Length..] : folder;
    });
}

/// <summary>An HTTP method's color, as the design's request lists show it: GET blue, POST green, PUT and PATCH amber, DELETE red.</summary>
public sealed class HttpMethodBrush : IValueConverter
{
    public static readonly HttpMethodBrush Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new SolidColorBrush(Karvon.Views.KarvonTheme.Color((value as string)?.ToUpperInvariant() switch
    {
        "GET" => "#5B8DEF",
        "POST" => "#4FB97F",
        "PUT" or "PATCH" => "#E0B341",
        "DELETE" => "#E5636E",
        _ => "#A7A7AE",
    }));

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
