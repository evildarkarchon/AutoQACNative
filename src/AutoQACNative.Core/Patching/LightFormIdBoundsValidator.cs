using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Meta;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Shared Light (ESL) FormID range validator enforcing Skyrim SE/AE (&gt;= 1.71) and Fallout 4 (&gt;= 1.00)
/// lower-range vs. high-range local FormID bounds for records originating in a Light Plugin.
/// </summary>
internal static class LightFormIdBoundsValidator
{
    public static (uint MinFormId, uint MaxFormId) GetAllowedLocalFormIdRange(
        GameConstants constants,
        float headerVersion,
        int declaredMasterCount)
    {
        var minFormId = constants.UseLowerRangeFormIDVersion is { } threshold
            && headerVersion >= threshold
            && declaredMasterCount > 0
            ? 0x0000_0001u
            : constants.DefaultHighRangeFormID;

        return (minFormId, FormID.SmallIdMask);
    }

    public static void ValidateNewRecordFormId(
        PluginKey pluginKey,
        GameConstants constants,
        float headerVersion,
        int declaredMasterCount,
        uint rawFormId,
        string signature,
        long? offset)
    {
        var masterIndex = (byte)(rawFormId >> 24);
        if (masterIndex < declaredMasterCount)
        {
            // Overrides of declared Masters inherit their Master's FormID and are unconstrained by ESL local bounds.
            return;
        }

        var localId = rawFormId & FormID.FullIdMask;
        var (minId, maxId) = GetAllowedLocalFormIdRange(constants, headerVersion, declaredMasterCount);
        if (localId < minId || localId > maxId)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Light Plugin '{pluginKey.FileName}' contains {signature} record with out-of-bounds local FormID 0x{localId:X6} "
                + $"(allowed range for header version {headerVersion:0.##} with {declaredMasterCount} master(s): 0x{minId:X3}..0x{maxId:X3}).",
                offset);
        }
    }
}
