using System.Runtime.InteropServices;
using System.Text;

namespace AutoQACNative.Core.Discovery;

/// <summary>
/// Windows registry root hives queried during store-edition game discovery.
/// </summary>
public enum RegistryHiveKind
{
    LocalMachine = 0,
    CurrentUser = 1
}

/// <summary>
/// OS-boundary abstraction for reading string values from the Windows Registry.
/// Always returns null on non-Windows platforms.
/// </summary>
public interface IGameRegistryReader
{
    string? ReadStringValue(RegistryHiveKind hive, string subKey, string valueName);
}

/// <summary>
/// OS-boundary abstraction checking whether Mod Organizer 2's USVFS module is loaded into the current process.
/// </summary>
public interface IUsvfsModuleProbe
{
    string? FindLoadedUsvfsModule();
}

/// <summary>
/// Windows Registry string reader guarded behind <see cref="OperatingSystem.IsWindows"/>.
/// Uses Win32 advapi32 APIs directly to keep AutoQACNative.Core platform-neutral on net10.0.
/// </summary>
public sealed class WindowsGameRegistryReader : IGameRegistryReader
{
    private const int ErrorSuccess = 0;
    private const uint KeyRead = 0x20019;
    private const uint KeyWow64_64Key = 0x0100;
    private const uint KeyWow64_32Key = 0x0200;
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;

    private static readonly nint HkeyCurrentUser = unchecked((nint)0x80000001);
    private static readonly nint HkeyLocalMachine = unchecked((nint)0x80000002);

    public static WindowsGameRegistryReader Instance { get; } = new();

    public string? ReadStringValue(RegistryHiveKind hive, string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(subKey))
        {
            return null;
        }

        var rootKey = hive switch
        {
            RegistryHiveKind.LocalMachine => HkeyLocalMachine,
            RegistryHiveKind.CurrentUser => HkeyCurrentUser,
            _ => throw new ArgumentOutOfRangeException(nameof(hive), hive, "Unsupported registry hive.")
        };

        var value = TryReadFromView(rootKey, subKey, valueName, KeyRead | KeyWow64_64Key);
        if (value is not null)
        {
            return value;
        }

        if (!subKey.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            return TryReadFromView(rootKey, subKey, valueName, KeyRead | KeyWow64_32Key);
        }

        return null;
    }

    private static string? TryReadFromView(nint rootKey, string subKey, string valueName, uint access)
    {
        if (RegOpenKeyExW(rootKey, subKey, 0, access, out var openedKey) != ErrorSuccess || openedKey == nint.Zero)
        {
            return null;
        }

        try
        {
            uint dataSize = 0;
            if (RegQueryValueExW(openedKey, valueName, nint.Zero, out var valueType, null, ref dataSize) != ErrorSuccess
                || dataSize == 0
                || (valueType != RegSz && valueType != RegExpandSz))
            {
                return null;
            }

            var buffer = new byte[dataSize];
            if (RegQueryValueExW(openedKey, valueName, nint.Zero, out valueType, buffer, ref dataSize) != ErrorSuccess
                || (valueType != RegSz && valueType != RegExpandSz))
            {
                return null;
            }

            var decoded = Encoding.Unicode.GetString(buffer, 0, (int)dataSize).TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(decoded))
            {
                return null;
            }

            return valueType == RegExpandSz
                ? Environment.ExpandEnvironmentVariables(decoded)
                : decoded;
        }
        finally
        {
            _ = RegCloseKey(openedKey);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(
        nint hKey,
        string lpSubKey,
        uint ulOptions,
        uint samDesired,
        out nint phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(
        nint hKey,
        string? lpValueName,
        nint lpReserved,
        out uint lpType,
        [Out] byte[]? lpData,
        ref uint lpcbData);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegCloseKey(nint hKey);
}

/// <summary>
/// Passive in-process USVFS detector checking GetModuleHandleW for usvfs_x64.dll / usvfs_x86.dll on Windows.
/// </summary>
public sealed class WindowsUsvfsModuleProbe : IUsvfsModuleProbe
{
    public static WindowsUsvfsModuleProbe Instance { get; } = new();

    private static readonly string[] UsvfsModuleNames = ["usvfs_x64.dll", "usvfs_x86.dll"];

    public string? FindLoadedUsvfsModule()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        foreach (var moduleName in UsvfsModuleNames)
        {
            if (GetModuleHandleW(moduleName) != nint.Zero)
            {
                return moduleName;
            }
        }

        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string lpModuleName);
}
