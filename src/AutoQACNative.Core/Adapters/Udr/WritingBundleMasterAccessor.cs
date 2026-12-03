using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Zero-reflection .NET <see cref="UnsafeAccessorAttribute"/> bridge for Mutagen's internal
/// <c>WritingBundle.SeparatedMasterPackage</c> property, which <c>FormKeyBinaryTranslation.Write</c>
/// dereferences during standalone single-record <c>WriteToBinary</c>.
/// </summary>
public static class WritingBundleMasterAccessor
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SeparatedMasterPackage")]
    private static extern void SetSeparatedMasterPackageUnsafe(
        WritingBundle bundle,
        IReadOnlySeparatedMasterPackage? package);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SeparatedMasterPackage")]
    private static extern IReadOnlySeparatedMasterPackage? GetSeparatedMasterPackageUnsafe(
        WritingBundle bundle);

    public static void SetSeparatedMasterPackage(
        WritingBundle bundle,
        IReadOnlySeparatedMasterPackage package)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(package);
        SetSeparatedMasterPackageUnsafe(bundle, package);
    }

    public static IReadOnlySeparatedMasterPackage? GetSeparatedMasterPackage(WritingBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return GetSeparatedMasterPackageUnsafe(bundle);
    }
}
