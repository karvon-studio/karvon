using System.Runtime.InteropServices;

namespace Karvon.Documents;

/// <summary>
/// MuCraft's native library where Karvon's Windows packages have it: beside MuCraft.dll, its mucraft.dll would be the same
/// file to Windows, so it is in a folder of its own (Karvon.csproj puts it there). Elsewhere .NET finds it by itself.
/// </summary>
static class MuCraftLibrary
{
    static MuCraftLibrary()
    {
        // MUCRAFT_LIB names another one, which MuCraft loads itself.
        if (Environment.GetEnvironmentVariable("MUCRAFT_LIB") is not { Length: > 0 } && In(AppContext.BaseDirectory) is { } path)
            NativeLibrary.SetDllImportResolver(typeof(MuCraft.Document).Assembly, (name, _, _) => name == "mucraft" ? NativeLibrary.Load(path) : 0);
    }

    /// <summary>Before MuCraft is used the first time.</summary>
    public static void Ready()
    {
    }

    /// <summary>The library in its own folder of a package; null where it is not apart.</summary>
    public static string? In(string package) => Path.Combine(package, "native", "mucraft.dll") is var path && File.Exists(path) ? path : null;
}
