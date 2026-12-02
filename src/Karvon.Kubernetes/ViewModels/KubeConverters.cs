using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Karvon.Kubernetes.ViewModels;

/// <summary>How the Kubernetes pages show a kind, a problem, a condition and an event.</summary>
public static class KubeConverters
{
    public static readonly IValueConverter KindIcon = new FuncValueConverter<KubeKind, string>(kind => kind.Icon());

    public static readonly IValueConverter ProblemBrush = new FuncValueConverter<bool, IBrush>(problem =>
        new SolidColorBrush(Karvon.Views.KarvonTheme.Color(problem ? "#E5636E" : "#E6E6E8")));

    public static readonly IValueConverter TrueIcon = new FuncValueConverter<bool, string>(yes => yes ? "Ok" : "Pending");

    public static readonly IValueConverter WarningIcon = new FuncValueConverter<bool, string>(warning => warning ? "Warning" : "Info");
}
