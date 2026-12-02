using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Karvon.Views;

/// <summary>Karvon Studio Installer (see <see cref="ViewModels.InstallerViewModel"/>).</summary>
public partial class InstallerWindow : Window
{
    /// <summary>Modify's second button: Close, or Back once a change needs Karvon Studio to start again (Restart is on the product).</summary>
    public static readonly IValueConverter CloseText = new FuncValueConverter<bool, string>(restart => restart ? L.T("Back") : L.T("Close"));

    /// <summary>"Modifying — Karvon Studio — 0.1.0" as the design's heading under "Modifying": the product and its version.</summary>
    public static readonly IValueConverter ProductTitle = new FuncValueConverter<string?, string>(title =>
        (title ?? "").Replace("Modifying — ", "", StringComparison.Ordinal).Replace(" — ", " ", StringComparison.Ordinal));

    public InstallerWindow() => InitializeComponent();

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as ViewModels.InstallerViewModel)?.Detach();
        base.OnClosed(e);
    }
}
