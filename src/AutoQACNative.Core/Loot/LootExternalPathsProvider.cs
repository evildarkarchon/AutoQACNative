using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Loot;

/// <summary>
/// Default OS-boundary provider resolving read-only standalone LOOT/MO2 (%LOCALAPPDATA%\LOOT)
/// and Vortex (%APPDATA%\Vortex) metadata directories.
/// </summary>
public sealed class LootExternalPathsProvider : ILootExternalPathsProvider
{
    public static LootExternalPathsProvider Instance { get; } = new();

    public string? GetLootLocalAppDataDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData) ? null : Path.Combine(localAppData, "LOOT");
    }

    public string? GetVortexAppDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrWhiteSpace(appData) ? null : Path.Combine(appData, "Vortex");
    }
}
