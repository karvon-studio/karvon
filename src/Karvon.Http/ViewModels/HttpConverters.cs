using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Karvon.Http.ViewModels;

public static class HttpConverters
{
    /// <summary>A method's color, as API tools show them: GET blue, POST green, PUT and PATCH amber, DELETE red.</summary>
    public static readonly IValueConverter MethodBrush = new FuncValueConverter<string, IBrush>(method => new SolidColorBrush(Karvon.Views.KarvonTheme.Color(method switch
    {
        "GET" => "#5B8DEF",
        "POST" => "#4FB97F",
        "PUT" or "PATCH" => "#E0B341",
        "DELETE" => "#E5636E",
        _ => "#A7A7AE",
    })));
}
