using System.Buffers.Binary;
using System.Globalization;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Meta;
using Noggog;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Canonical sorted surviving major-record identifier (<c>OriginatingPlugin:FormIdHex</c> + 4-char signature).
/// </summary>
public sealed record SurvivingRecordKey(string FormKey, string Signature) : IComparable<SurvivingRecordKey>
{
    public int CompareTo(SurvivingRecordKey? other)
    {
        if (other is null)
        {
            return 1;
        }

        var fkCmp = StringComparer.OrdinalIgnoreCase.Compare(FormKey, other.FormKey);
        return fkCmp != 0 ? fkCmp : StringComparer.Ordinal.Compare(Signature, other.Signature);
    }

    public static SurvivingRecordKey From(RecordIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new SurvivingRecordKey(FormatCanonicalFormKey(identity.OriginatingPlugin, identity.FormId), identity.Signature);
    }

    public static SurvivingRecordKey From(FramedRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return From(record.Identity);
    }

    public static string FormatCanonicalFormKey(PluginFormKey formKey)
        => FormatCanonicalFormKey(formKey.OriginatingPlugin, formKey.FormId);

    public static string FormatCanonicalFormKey(PluginKey originatingPlugin, uint formId)
        => string.Create(CultureInfo.InvariantCulture, $"{originatingPlugin.FileName}:{formId:X6}");
}

/// <summary>
/// Structural summary of a plugin's <c>TES4</c> header extracted directly via <see cref="IPluginFrameScanner"/>
/// and Mutagen's <see cref="ModHeaderFrame"/>.
/// </summary>
public sealed record Tes4Summary
{
    public IReadOnlyList<string> Masters { get; init; } = Array.Empty<string>();
    public uint NumRecords { get; init; }
    public uint? Incc { get; init; }
    public IReadOnlyList<uint> OnamFormIds { get; init; } = Array.Empty<uint>();
    public bool IsMaster { get; init; }
    public bool IsLight { get; init; }
    public bool IsLocalized { get; init; }
}

/// <summary>
/// Complete Layer 2 raw structural and framing snapshot of a plugin binary.
/// </summary>
public sealed record PluginStructuralSnapshot
{
    public required PluginKey Plugin { get; init; }
    public required TargetGame TargetGame { get; init; }
    public IReadOnlyList<SurvivingRecordKey> SurvivingRecords { get; init; } = Array.Empty<SurvivingRecordKey>();
    public IReadOnlyList<string> TopLevelGrupOrder { get; init; } = Array.Empty<string>();
    public int EmptyGrupCount { get; init; }
    public IReadOnlyList<string> EmptyGrupDescriptions { get; init; } = Array.Empty<string>();
    public required Tes4Summary Tes4 { get; init; }
}

/// <summary>
/// Result of Layer 2 structural parity comparison.
/// </summary>
public sealed record StructuralParityResult(
    PluginStructuralSnapshot AutoQacSnapshot,
    PluginStructuralSnapshot XEditSnapshot,
    IReadOnlyList<ParityViolation> Violations,
    IReadOnlyList<RecordedDivergence> Divergences)
{
    public bool Passed => Violations.Count == 0;
}

/// <summary>
/// Layer 2 structural and framing snapshot builder and strict comparator.
/// Uses <see cref="IPluginFrameScanner"/> and Mutagen's public <see cref="ModHeaderFrame"/>
/// on <c>[0, Header.Tes4Length)</c>.
/// </summary>
public static class StructuralParityChecker
{
    private static readonly RecordType InccType = new("INCC");
    private static readonly RecordType OnamType = new("ONAM");

    private static readonly Lazy<IPluginFrameScanner> DefaultScanner = new(CreateDefaultFrameScanner);

    public static IPluginFrameScanner GetDefaultScanner() => DefaultScanner.Value;

    public static GameRelease ToGameRelease(TargetGame targetGame) => targetGame switch
    {
        TargetGame.SkyrimSE => GameRelease.SkyrimSE,
        TargetGame.Fallout4 => GameRelease.Fallout4,
        _ => throw new ArgumentOutOfRangeException(nameof(targetGame), targetGame, "Unsupported TargetGame.")
    };

    public static PluginStructuralSnapshot BuildSnapshotFromFile(
        string filePath,
        PluginKey pluginKey,
        TargetGame targetGame,
        IPluginFrameScanner? frameScanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = File.ReadAllBytes(filePath);
        return BuildSnapshot(bytes, pluginKey, targetGame, frameScanner);
    }

    public static PluginStructuralSnapshot BuildSnapshot(
        byte[] pluginBytes,
        PluginKey pluginKey,
        TargetGame targetGame,
        IPluginFrameScanner? frameScanner = null)
    {
        ArgumentNullException.ThrowIfNull(pluginBytes);
        if (pluginKey.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(pluginKey));
        }

        var scanner = frameScanner ?? DefaultScanner.Value;
        PluginFrameIndex frameIndex;
        using (var stream = new MemoryStream(pluginBytes, writable: false))
        {
            frameIndex = scanner.Scan(stream, pluginKey, targetGame);
        }

        return BuildSnapshot(pluginBytes, frameIndex);
    }

    public static PluginStructuralSnapshot BuildSnapshot(
        byte[] pluginBytes,
        PluginFrameIndex frameIndex)
    {
        ArgumentNullException.ThrowIfNull(pluginBytes);
        ArgumentNullException.ThrowIfNull(frameIndex);

        var release = ToGameRelease(frameIndex.TargetGame);
        var constants = GameConstants.Get(release);
        var tes4Length = checked((int)frameIndex.Header.Tes4Length);
        var tes4Slice = new ReadOnlyMemorySlice<byte>(pluginBytes, 0, tes4Length);
        var modHeader = new ModHeaderFrame(constants, tes4Slice);

        uint? incc = null;
        var onamList = new List<uint>();

        foreach (var pin in modHeader.EnumerateSubrecords())
        {
            if (pin.RecordType == InccType && pin.Content.Length >= 4)
            {
                incc = BinaryPrimitives.ReadUInt32LittleEndian(pin.Content);
            }
            else if (pin.RecordType == OnamType)
            {
                var content = pin.Content;
                for (var offset = 0; offset + 4 <= content.Length; offset += 4)
                {
                    onamList.Add(BinaryPrimitives.ReadUInt32LittleEndian(content.Slice(offset, 4)));
                }
            }
        }

        onamList.Sort();

        var masters = new List<string>(frameIndex.Header.DeclaredMasters.Count);
        foreach (var master in frameIndex.Header.DeclaredMasters)
        {
            masters.Add(master.FileName);
        }

        var tes4Summary = new Tes4Summary
        {
            Masters = masters,
            NumRecords = frameIndex.Header.OriginalHedrNumRecords,
            Incc = incc,
            OnamFormIds = onamList,
            IsMaster = frameIndex.Header.HasEsmFlag,
            IsLight = frameIndex.Header.HasEslFlag,
            IsLocalized = frameIndex.Header.IsLocalized
        };

        var surviving = new List<SurvivingRecordKey>(frameIndex.Records.Count);
        foreach (var rec in frameIndex.Records)
        {
            surviving.Add(SurvivingRecordKey.From(rec));
        }

        surviving.Sort();

        var topLevelOrder = new List<string>();
        foreach (var group in frameIndex.Groups)
        {
            if (group.IsTopLevel && group.TopLevelSignature is not null)
            {
                topLevelOrder.Add(group.TopLevelSignature);
            }
        }

        var hasDescendantRecord = ComputeGroupHasDescendantRecord(frameIndex.Groups);
        var emptyDescriptions = new List<string>();
        for (var i = 0; i < frameIndex.Groups.Count; i++)
        {
            if (!hasDescendantRecord[i])
            {
                var g = frameIndex.Groups[i];
                var label = g.IsTopLevel && g.TopLevelSignature is not null
                    ? g.TopLevelSignature
                    : $"0x{g.RawLabel:X8}";
                emptyDescriptions.Add($"GRUP(type={g.GroupType}, label={label}, offset=0x{g.StartOffset:X})");
            }
        }

        return new PluginStructuralSnapshot
        {
            Plugin = frameIndex.Plugin,
            TargetGame = frameIndex.TargetGame,
            SurvivingRecords = surviving,
            TopLevelGrupOrder = topLevelOrder,
            EmptyGrupCount = emptyDescriptions.Count,
            EmptyGrupDescriptions = emptyDescriptions,
            Tes4 = tes4Summary
        };
    }

    public static StructuralParityResult Compare(
        PluginStructuralSnapshot autoQac,
        PluginStructuralSnapshot xEdit,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(autoQac);
        ArgumentNullException.ThrowIfNull(xEdit);

        options ??= OracleComparisonOptions.Default;

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        // 1. Assert zero empty GRUPs in AutoQACNative output (except when an AlreadyClean plugin was left
        //    byte-for-byte untouched by BOTH AutoQACNative and xEdit with identical pre-existing empty GRUPs).
        if (autoQac.EmptyGrupCount > 0)
        {
            if (options.AllowUntouchedPreExistingEmptyGrups
                && autoQac.EmptyGrupCount == xEdit.EmptyGrupCount
                && autoQac.EmptyGrupDescriptions.SequenceEqual(xEdit.EmptyGrupDescriptions, StringComparer.Ordinal))
            {
                divergences.Add(RecordedDivergence.Allowed(
                    ParityLayer.Structural,
                    AllowedDivergenceKind.UntouchedPhysicalLayout,
                    $"AlreadyClean plugin '{autoQac.Plugin.FileName}' was left byte-for-byte untouched by both AutoQACNative and xEdit with {autoQac.EmptyGrupCount} pre-existing empty GRUP(s).",
                    fieldOrSubrecord: "EmptyGrupCount"));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "AUTOQAC_EMPTY_GRUP_PRESENT",
                    $"AutoQACNative output for '{autoQac.Plugin.FileName}' contains {autoQac.EmptyGrupCount} empty GRUP(s): {string.Join(", ", autoQac.EmptyGrupDescriptions)}.",
                    FieldOrSubrecord: "EmptyGrupCount",
                    AutoQacValue: autoQac.EmptyGrupCount.ToString(CultureInfo.InvariantCulture),
                    XEditValue: xEdit.EmptyGrupCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        // 2. Compare surviving (FormKey, Signature) sets
        var autoQacSet = new HashSet<SurvivingRecordKey>(autoQac.SurvivingRecords);
        var xEditSet = new HashSet<SurvivingRecordKey>(xEdit.SurvivingRecords);

        var hasDeliberateSurvivingRecordDelta = false;

        foreach (var extra in autoQac.SurvivingRecords)
        {
            if (xEditSet.Contains(extra))
            {
                continue;
            }

            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved, extra.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
                    $"AutoQACNative preserved record [{extra.Signature}] {extra.FormKey} containing unknown subrecord(s).",
                    recordKey: extra.FormKey));
            }
            else if (options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered, extra.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                    $"AutoQACNative preserved record [{extra.Signature}] {extra.FormKey} after recovering from malformed record body.",
                    recordKey: extra.FormKey));
            }
            else if (options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved, extra.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved,
                    $"AutoQACNative preserved multi-language localized record [{extra.Signature}] {extra.FormKey} that single-language xEdit removed as ITM.",
                    recordKey: extra.FormKey));
            }
            else if (options.HasDeliberate(FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm, extra.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm,
                    $"xEdit removed [{extra.Signature}] {extra.FormKey} on Pass 2 after MasterUpdateFixPersistence set Persistent on Pass 1.",
                    recordKey: extra.FormKey));
            }
            else if (options.HasDeliberate(FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained, extra.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained,
                    $"AutoQACNative retained container [{extra.Signature}] {extra.FormKey} for an in-place UDR repair that xEdit relocated across cells.",
                    recordKey: extra.FormKey));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "SURVIVING_RECORD_EXTRA_IN_AUTOQAC",
                    $"Record [{extra.Signature}] {extra.FormKey} survived in AutoQACNative output but was removed by xEdit.",
                    RecordKey: extra.FormKey,
                    AutoQacValue: extra.Signature,
                    XEditValue: "<removed>"));
            }
        }

        foreach (var missing in xEdit.SurvivingRecords)
        {
            if (autoQacSet.Contains(missing))
            {
                continue;
            }

            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.CompressedOnlyItm, missing.FormKey))
            {
                hasDeliberateSurvivingRecordDelta = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    FixtureDeliberateDivergenceKind.CompressedOnlyItm,
                    $"AutoQACNative removed Compressed-only ITM record [{missing.Signature}] {missing.FormKey} that xEdit kept.",
                    recordKey: missing.FormKey));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "SURVIVING_RECORD_MISSING_IN_AUTOQAC",
                    $"Record [{missing.Signature}] {missing.FormKey} survived in xEdit output but is missing from AutoQACNative output.",
                    RecordKey: missing.FormKey,
                    AutoQacValue: "<missing>",
                    XEditValue: missing.Signature));
            }
        }

        // 3. Top-level GRUP ordering (order difference is allowed via TopLevelGrupOrder; set mismatch is a violation unless explained by deliberate surviving-record delta)
        if (!autoQac.TopLevelGrupOrder.SequenceEqual(xEdit.TopLevelGrupOrder, StringComparer.Ordinal))
        {
            var autoQacSortedGrups = autoQac.TopLevelGrupOrder.OrderBy(static s => s, StringComparer.Ordinal).ToList();
            var xEditSortedGrups = xEdit.TopLevelGrupOrder.OrderBy(static s => s, StringComparer.Ordinal).ToList();

            if (autoQacSortedGrups.SequenceEqual(xEditSortedGrups, StringComparer.Ordinal))
            {
                divergences.Add(RecordedDivergence.Allowed(
                    ParityLayer.Structural,
                    AllowedDivergenceKind.TopLevelGrupOrder,
                    $"Preserved top-level GRUP order [{string.Join(", ", autoQac.TopLevelGrupOrder)}] vs. xEdit canonical order [{string.Join(", ", xEdit.TopLevelGrupOrder)}].",
                    fieldOrSubrecord: "TopLevelGrupOrder"));
            }
            else if (!hasDeliberateSurvivingRecordDelta)
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "TOP_LEVEL_GRUP_SET_MISMATCH",
                    $"Top-level GRUP signature sets differ between AutoQACNative and xEdit.",
                    FieldOrSubrecord: "TopLevelGrupOrder",
                    AutoQacValue: string.Join(", ", autoQac.TopLevelGrupOrder),
                    XEditValue: string.Join(", ", xEdit.TopLevelGrupOrder)));
            }
        }

        // 4. TES4 header comparison
        CompareTes4(autoQac, xEdit, hasDeliberateSurvivingRecordDelta, options, violations, divergences);

        return new StructuralParityResult(autoQac, xEdit, violations, divergences);
    }

    private static void CompareTes4(
        PluginStructuralSnapshot autoQacSnapshot,
        PluginStructuralSnapshot xEditSnapshot,
        bool hasDeliberateSurvivingRecordDelta,
        OracleComparisonOptions options,
        List<ParityViolation> violations,
        List<RecordedDivergence> divergences)
    {
        var autoQac = autoQacSnapshot.Tes4;
        var xEdit = xEditSnapshot.Tes4;
        // Masters list in exact order
        if (!autoQac.Masters.SequenceEqual(xEdit.Masters, StringComparer.OrdinalIgnoreCase))
        {
            violations.Add(new ParityViolation(
                ParityLayer.Structural,
                "TES4_MASTERS_MISMATCH",
                "TES4 MAST list or ordering differs between AutoQACNative and xEdit.",
                FieldOrSubrecord: "TES4\\MAST",
                AutoQacValue: string.Join(", ", autoQac.Masters),
                XEditValue: string.Join(", ", xEdit.Masters)));
        }

        // HEDR.NumRecords
        if (autoQac.NumRecords != xEdit.NumRecords)
        {
            if (autoQacSnapshot.EmptyGrupCount == 0
                && xEditSnapshot.EmptyGrupCount > 0
                && AreAllEmptyGrupsParentedTopicOrQuestChildren(xEditSnapshot.EmptyGrupDescriptions)
                && checked(autoQac.NumRecords + (uint)xEditSnapshot.EmptyGrupCount) == xEdit.NumRecords)
            {
                divergences.Add(RecordedDivergence.IncidentalFixup(
                    ParityLayer.Structural,
                    XEditIncidentalFixupKind.EmptyParentedGrupRetained,
                    $"TES4\\HEDR.NumRecords differs by exact empty parented GRUP count ({xEditSnapshot.EmptyGrupCount}): AutoQACNative pruned all empty TopicChildren/QuestChildren GRUPs (NumRecords={autoQac.NumRecords}) whereas xEdit retained them (NumRecords={xEdit.NumRecords}).",
                    fieldOrSubrecord: "TES4\\HEDR.NumRecords"));
            }
            else if (hasDeliberateSurvivingRecordDelta)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    ResolvePrimaryDeliberateKind(options),
                    $"TES4\\HEDR.NumRecords differs (AutoQAC={autoQac.NumRecords}, xEdit={xEdit.NumRecords}) due to declared deliberate surviving-record divergence.",
                    fieldOrSubrecord: "TES4\\HEDR.NumRecords"));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "TES4_HEDR_NUMRECORDS_MISMATCH",
                    $"TES4\\HEDR.NumRecords mismatch: AutoQACNative={autoQac.NumRecords}, xEdit={xEdit.NumRecords}.",
                    FieldOrSubrecord: "TES4\\HEDR.NumRecords",
                    AutoQacValue: autoQac.NumRecords.ToString(CultureInfo.InvariantCulture),
                    XEditValue: xEdit.NumRecords.ToString(CultureInfo.InvariantCulture)));
            }
        }

        // INCC
        if (autoQac.Incc != xEdit.Incc)
        {
            var explainedByDeliberateModificationDelta = hasDeliberateSurvivingRecordDelta
                || options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard);

            if (explainedByDeliberateModificationDelta)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    ResolvePrimaryDeliberateKind(options),
                    $"TES4\\INCC differs (AutoQAC={autoQac.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}, xEdit={xEdit.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}) due to declared deliberate divergence.",
                    fieldOrSubrecord: "TES4\\INCC"));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "TES4_INCC_MISMATCH",
                    $"TES4\\INCC mismatch: AutoQACNative={autoQac.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}, xEdit={xEdit.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}.",
                    FieldOrSubrecord: "TES4\\INCC",
                    AutoQacValue: autoQac.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>",
                    XEditValue: xEdit.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"));
            }
        }

        // ONAM sorted FormID list
        if (!autoQac.OnamFormIds.SequenceEqual(xEdit.OnamFormIds))
        {
            if (hasDeliberateSurvivingRecordDelta)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Structural,
                    ResolvePrimaryDeliberateKind(options),
                    $"TES4\\ONAM differs due to declared deliberate surviving-record divergence.",
                    fieldOrSubrecord: "TES4\\ONAM"));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Structural,
                    "TES4_ONAM_MISMATCH",
                    $"TES4\\ONAM FormID set mismatch: AutoQACNative has {autoQac.OnamFormIds.Count} entries, xEdit has {xEdit.OnamFormIds.Count} entries.",
                    FieldOrSubrecord: "TES4\\ONAM",
                    AutoQacValue: FormatFormIdList(autoQac.OnamFormIds),
                    XEditValue: FormatFormIdList(xEdit.OnamFormIds)));
            }
        }

        // TES4 flags
        if (autoQac.IsMaster != xEdit.IsMaster)
        {
            violations.Add(new ParityViolation(
                ParityLayer.Structural,
                "TES4_MASTER_FLAG_MISMATCH",
                $"TES4 Master (.esm) flag mismatch: AutoQACNative={autoQac.IsMaster}, xEdit={xEdit.IsMaster}.",
                FieldOrSubrecord: "TES4\\Flags.Master",
                AutoQacValue: autoQac.IsMaster.ToString(),
                XEditValue: xEdit.IsMaster.ToString()));
        }

        if (autoQac.IsLight != xEdit.IsLight)
        {
            violations.Add(new ParityViolation(
                ParityLayer.Structural,
                "TES4_LIGHT_FLAG_MISMATCH",
                $"TES4 Light (.esl) flag mismatch: AutoQACNative={autoQac.IsLight}, xEdit={xEdit.IsLight}.",
                FieldOrSubrecord: "TES4\\Flags.Light",
                AutoQacValue: autoQac.IsLight.ToString(),
                XEditValue: xEdit.IsLight.ToString()));
        }

        if (autoQac.IsLocalized != xEdit.IsLocalized)
        {
            violations.Add(new ParityViolation(
                ParityLayer.Structural,
                "TES4_LOCALIZED_FLAG_MISMATCH",
                $"TES4 Localized flag mismatch: AutoQACNative={autoQac.IsLocalized}, xEdit={xEdit.IsLocalized}.",
                FieldOrSubrecord: "TES4\\Flags.Localized",
                AutoQacValue: autoQac.IsLocalized.ToString(),
                XEditValue: xEdit.IsLocalized.ToString()));
        }
    }

    private static bool AreAllEmptyGrupsParentedTopicOrQuestChildren(IReadOnlyList<string> descriptions)
    {
        if (descriptions.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < descriptions.Count; i++)
        {
            var d = descriptions[i];
            if (!d.StartsWith("GRUP(type=TopicChildren,", StringComparison.Ordinal)
                && !d.StartsWith("GRUP(type=QuestChildren,", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static FixtureDeliberateDivergenceKind ResolvePrimaryDeliberateKind(OracleComparisonOptions options)
    {
        foreach (var kind in options.DeliberateDivergences)
        {
            return kind;
        }

        return FixtureDeliberateDivergenceKind.CompressedOnlyItm;
    }

    private static bool[] ComputeGroupHasDescendantRecord(IReadOnlyList<FramedGroup> groups)
    {
        var hasRecord = new bool[groups.Count];
        // Groups are in preorder (parent index < child index), so reverse pass propagates bottom-up in O(N).
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            var g = groups[i];
            if (g.DirectChildRecordIndices.Count > 0)
            {
                hasRecord[i] = true;
                continue;
            }

            foreach (var childGroupIndex in g.DirectChildGroupIndices)
            {
                if (hasRecord[childGroupIndex])
                {
                    hasRecord[i] = true;
                    break;
                }
            }
        }

        return hasRecord;
    }

    private static string FormatFormIdList(IReadOnlyList<uint> formIds)
    {
        if (formIds.Count == 0)
        {
            return "[]";
        }

        const int maxPreview = 12;
        var items = formIds.Take(maxPreview).Select(static id => $"0x{id:X8}");
        var joined = string.Join(", ", items);
        return formIds.Count > maxPreview
            ? $"[{joined}, ... (+{formIds.Count - maxPreview} more)]"
            : $"[{joined}]";
    }

    private static IPluginFrameScanner CreateDefaultFrameScanner()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IPluginFrameScanner>();
    }
}
