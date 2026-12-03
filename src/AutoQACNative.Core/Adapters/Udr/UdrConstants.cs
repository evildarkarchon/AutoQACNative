namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Canonical Bethesda major-record flag bitmasks and xEdit Quick Auto Clean (QAC)
/// Undelete and Disable Reference (UDR) constants.
/// </summary>
public static class UdrConstants
{
    public const uint DeletedFlag = 0x0000_0020;
    public const uint PersistentFlag = 0x0000_0400;
    public const uint InitiallyDisabledFlag = 0x0000_0800;
    public const uint PartialFormFlag = 0x0000_4000;
    public const uint CompressedFlag = 0x0004_0000;

    /// <summary>
    /// Default Z coordinate assigned to non-persistent (temporary) UDR references
    /// (<c>TES5Edit/Core/wbInterface.pas:7781</c>).
    /// </summary>
    public const float DefaultTemporaryUdrZ = -30000.0f;

    /// <summary>
    /// Local FormID of <c>PlayerRef</c> in both <c>Skyrim.esm</c> and <c>Fallout4.esm</c>
    /// (<c>TES5Edit/Core/wbImplementation.pas:21224</c>).
    /// </summary>
    public const uint PlayerRefFormId = 0x0000_0014;
}
