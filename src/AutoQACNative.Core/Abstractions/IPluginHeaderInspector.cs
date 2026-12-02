using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Header-only metadata extracted from a Bethesda Plugin's TES4 record without loading full record groups.
/// </summary>
public sealed record PluginHeaderInfo(
    PluginKey Plugin,
    string FilePath,
    uint RawFlags,
    bool HasEsmFlag,
    bool HasEslFlag,
    bool IsLocalized,
    float? HeaderVersion,
    ushort? FormVersion,
    IReadOnlyList<PluginKey> DeclaredMasters,
    DateTimeOffset LastWriteTimeUtc)
{
    /// <summary>
    /// Effective xEdit master classification (mfIsESM) for Skyrim SE/AE and Fallout 4:
    /// true for .esm, .esl, or .esp with the ESM (0x00000001) header flag.
    /// An ESL-flagged .esp without the ESM flag loads in the regular ESP tier.
    /// </summary>
    public bool IsMasterForLoadOrder
        => Plugin.Type is PluginType.Master or PluginType.Light || HasEsmFlag;

    /// <summary>
    /// Effective xEdit light-plugin classification (mfHasLightFlag):
    /// true for .esl files or any Plugin with the ESL (0x00000200) header flag.
    /// </summary>
    public bool IsLightPlugin
        => Plugin.Type == PluginType.Light || HasEslFlag;
}

/// <summary>
/// Structured outcome of inspecting a single Plugin's TES4 header.
/// </summary>
public sealed record PluginHeaderInspectionResult(
    PluginKey Plugin,
    string FilePath,
    PluginHeaderInfo? Header,
    string? ErrorMessage)
{
    public bool IsValid => Header is not null && ErrorMessage is null;
}

/// <summary>
/// Inspects only the TES4 header record of .esm/.esp/.esl files to extract flags and MAST dependencies
/// without parsing subsequent GRUPs or loading full Plugins.
/// </summary>
public interface IPluginHeaderInspector
{
    PluginHeaderInspectionResult Inspect(string filePath, TargetGame targetGame);
}
