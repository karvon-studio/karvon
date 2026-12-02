using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Karvon.Browser.Views;

/// <summary>The Browser tool window (see <see cref="ViewModels.BrowserViewModel"/>).</summary>
public partial class BrowserView : UserControl
{
    public BrowserView() => InitializeComponent();
}

public static class BrowserConverters
{
    /// <summary>Whether two values are the same and not null (a tab's id and the id of the tab Claude acts on).</summary>
    public static readonly IMultiValueConverter Same = new FuncMultiValueConverter<object?, bool>(values =>
    {
        var list = values.ToList();
        return list.Count == 2 && list[0] is { } first && Equals(first, list[1]);
    });
}
