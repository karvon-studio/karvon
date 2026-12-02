using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Karvon.Skills.Views;

/// <summary>How the skills views show what they show.</summary>
public static class SkillsConverters
{
    /// <summary>A choice of a list (All, Every source) in Karvon's language; the choice itself stays as it is.</summary>
    public static readonly IValueConverter Translate = new FuncValueConverter<string?, string?>(text => text is null ? null : L.T(text));
}

/// <summary>The skills marketplace (see <see cref="ViewModels.SkillsMarketplaceViewModel"/>).</summary>
public partial class SkillsMarketplaceView : UserControl
{
    public SkillsMarketplaceView() => InitializeComponent();
}
