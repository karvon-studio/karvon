using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Karvon.Mcp.Views;

/// <summary>How the MCP views show what they show.</summary>
public static class McpConverters
{
    /// <summary>A choice of a list (a tool's rule) in Karvon's language; the choice itself stays as it is.</summary>
    public static readonly IValueConverter Translate = new FuncValueConverter<string?, string?>(text => text is null ? null : L.T(text));
}

/// <summary>Karvon's own tools for Claude Code (see <see cref="ViewModels.McpBuiltInDocument"/>).</summary>
public partial class McpBuiltInView : UserControl
{
    public McpBuiltInView() => InitializeComponent();
}
