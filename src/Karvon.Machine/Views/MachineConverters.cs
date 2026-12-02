using Avalonia.Data.Converters;

namespace Karvon.Machine.Views;

/// <summary>The Resources page's converters.</summary>
public static class MachineConverters
{
    /// <summary>A share (0-100) as its ring's sweep, in degrees.</summary>
    public static readonly IValueConverter Sweep = new FuncValueConverter<double, double>(share => Math.Clamp(share, 0, 100) * 3.6);
}
