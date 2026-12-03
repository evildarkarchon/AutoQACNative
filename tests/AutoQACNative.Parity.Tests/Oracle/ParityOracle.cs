using System.Globalization;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Result of Layer 4 dual-direction idempotency cross-check.
/// </summary>
public sealed record DualDirectionIdempotencyResult(
    IReadOnlyList<ParityViolation> Violations,
    IReadOnlyList<RecordedDivergence> Divergences)
{
    public bool Passed => Violations.Count == 0;
}

/// <summary>
/// Layer 4 dual-direction idempotency validator verifying:
/// (a) xEdit QAC re-clean of AutoQACNative's cleaned output yields 0 ITMs, 0 UDRs, unchanged file, and identical deleted-NAVM warnings;
/// (b) AutoQACNative DryRun of xEdit's cleaned output yields 0 ITMs, 0 UDRs, and identical deleted-NAVM warnings.
/// </summary>
public static class DualDirectionIdempotencyValidator
{
    public static DualDirectionIdempotencyResult ValidateXEditRecleanOfAutoQacOutput(
        XEditLogParseResult xEditRecleanLog,
        int expectedDeletedNavmeshCount,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xEditRecleanLog);
        options ??= OracleComparisonOptions.Default;

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        if (!xEditRecleanLog.FinishedCleanly)
        {
            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered))
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.DualDirectionIdempotency,
                    FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                    $"xEdit re-clean reported parse/log errors on intentionally malformed record body preserved by AutoQACNative (Errors: {xEditRecleanLog.Errors.Count})."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.DualDirectionIdempotency,
                    "RECLEAN_XEDIT_DID_NOT_FINISH_CLEANLY",
                    $"xEdit re-clean of AutoQACNative output did not finish cleanly (Errors: {xEditRecleanLog.Errors.Count}).",
                    XEditValue: xEditRecleanLog.Errors.Count > 0 ? string.Join(" | ", xEditRecleanLog.Errors) : "Missing 'Quick Clean mode finished.'"));
            }
        }

        var deliberateItmDeltaExplained = false;
        if (xEditRecleanLog.TotalItmCount != 0)
        {
            var multiLangAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved)
                ? options.ExpectedLocalizedMultiLanguageItmPreservedCount ?? 1
                : 0;
            var unknownSubAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved)
                ? options.ExpectedUnknownSubrecordPreservedCount ?? 1
                : 0;
            var malformedAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
                ? options.ExpectedMalformedRecordBodyRecoveredCount ?? 1
                : 0;
            var persistencePass2Allowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm)
                ? options.ExpectedXEditMasterUpdatePersistencePass2ItmCount ?? 0
                : 0;
            var udrContainerCellAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained)
                ? options.ExpectedSurgicalInPlaceUdrContainerCellRetainedCount ?? 0
                : 0;
            var maxAllowedRecleanItms = multiLangAllowance + unknownSubAllowance + malformedAllowance + persistencePass2Allowance + udrContainerCellAllowance;

            if (maxAllowedRecleanItms > 0 && xEditRecleanLog.TotalItmCount > 0 && xEditRecleanLog.TotalItmCount <= maxAllowedRecleanItms)
            {
                deliberateItmDeltaExplained = true;
                var remaining = xEditRecleanLog.TotalItmCount;

                if (multiLangAllowance > 0 && remaining > 0)
                {
                    var used = Math.Min(remaining, multiLangAllowance);
                    remaining -= used;
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.DualDirectionIdempotency,
                        FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved,
                        $"xEdit re-clean removed {used} multi-language localized record(s) intentionally preserved by AutoQACNative."));
                }

                if (unknownSubAllowance > 0 && remaining > 0)
                {
                    var used = Math.Min(remaining, unknownSubAllowance);
                    remaining -= used;
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.DualDirectionIdempotency,
                        FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
                        $"xEdit re-clean removed {used} record(s) with unknown subrecords intentionally preserved by AutoQACNative."));
                }

                if (malformedAllowance > 0 && remaining > 0)
                {
                    var used = Math.Min(remaining, malformedAllowance);
                    remaining -= used;
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.DualDirectionIdempotency,
                        FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                        $"xEdit re-clean removed {used} record(s) with malformed bodies intentionally preserved by AutoQACNative."));
                }

                if (persistencePass2Allowance > 0 && remaining > 0)
                {
                    var used = Math.Min(remaining, persistencePass2Allowance);
                    remaining -= used;
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.DualDirectionIdempotency,
                        FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm,
                        $"xEdit re-clean removed {used} record(s) after MasterUpdateFixPersistence set Persistent on Pass 1."));
                }

                if (udrContainerCellAllowance > 0 && remaining > 0)
                {
                    var used = Math.Min(remaining, udrContainerCellAllowance);
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.DualDirectionIdempotency,
                        FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained,
                        $"xEdit re-clean removed {used} container CELL record(s) retained by AutoQACNative for in-place UDR repairs."));
                }
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.DualDirectionIdempotency,
                    "RECLEAN_XEDIT_FOUND_REMAINING_ITMS",
                    $"xEdit re-clean of AutoQACNative output unexpectedly removed {xEditRecleanLog.TotalItmCount} ITM record(s).",
                    FieldOrSubrecord: "ItmCount",
                    AutoQacValue: "0 expected",
                    XEditValue: xEditRecleanLog.TotalItmCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        var localizedUdrDeltaExplained = false;
        if (xEditRecleanLog.TotalUdrCount != 0)
        {
            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
                && (!options.ExpectedLocalizedMapMarkerUdrSkipCount.HasValue
                    || options.ExpectedLocalizedMapMarkerUdrSkipCount.Value == xEditRecleanLog.TotalUdrCount))
            {
                localizedUdrDeltaExplained = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.DualDirectionIdempotency,
                    FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                    $"xEdit re-clean repaired {xEditRecleanLog.TotalUdrCount} localized MapMarker UDR record(s) intentionally skipped by AutoQACNative."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.DualDirectionIdempotency,
                    "RECLEAN_XEDIT_FOUND_REMAINING_UDRS",
                    $"xEdit re-clean of AutoQACNative output unexpectedly repaired {xEditRecleanLog.TotalUdrCount} UDR record(s).",
                    FieldOrSubrecord: "UdrCount",
                    AutoQacValue: "0 expected",
                    XEditValue: xEditRecleanLog.TotalUdrCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        if (xEditRecleanLog.FileModified && !localizedUdrDeltaExplained && !deliberateItmDeltaExplained)
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_XEDIT_MODIFIED_FILE",
                "xEdit re-clean of AutoQACNative output modified the plugin file instead of leaving it unchanged.",
                FieldOrSubrecord: "FileModified",
                AutoQacValue: "False expected",
                XEditValue: "True"));
        }

        if (xEditRecleanLog.DeletedNavmeshCount != expectedDeletedNavmeshCount)
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_XEDIT_DELETED_NAVM_MISMATCH",
                $"xEdit re-clean deleted-NAVM warning count ({xEditRecleanLog.DeletedNavmeshCount}) differs from expected ({expectedDeletedNavmeshCount}).",
                FieldOrSubrecord: "DeletedNavmeshCount",
                AutoQacValue: expectedDeletedNavmeshCount.ToString(CultureInfo.InvariantCulture),
                XEditValue: xEditRecleanLog.DeletedNavmeshCount.ToString(CultureInfo.InvariantCulture)));
        }

        return new DualDirectionIdempotencyResult(violations, divergences);
    }

    public static DualDirectionIdempotencyResult ValidateAutoQacDryRunOfXEditOutput(
        PluginCleaningResult autoQacDryRunResult,
        int expectedDeletedNavmeshCount,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(autoQacDryRunResult);
        options ??= OracleComparisonOptions.Default;

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        if (autoQacDryRunResult.Status is not (CleaningStatus.AlreadyClean or CleaningStatus.WouldClean))
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_AUTOQAC_UNEXPECTED_STATUS",
                $"AutoQACNative DryRun on xEdit output failed or returned unexpected status '{autoQacDryRunResult.Status}': {autoQacDryRunResult.ErrorMessage ?? "<none>"}.",
                FieldOrSubrecord: "Status",
                AutoQacValue: autoQacDryRunResult.Status.ToString(),
                XEditValue: "AlreadyClean"));
        }

        var compressedItmExplained = false;
        if (autoQacDryRunResult.ItmCount != 0)
        {
            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm)
                && (!options.ExpectedCompressedOnlyItmCount.HasValue
                    || options.ExpectedCompressedOnlyItmCount.Value == autoQacDryRunResult.ItmCount))
            {
                compressedItmExplained = true;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.DualDirectionIdempotency,
                    FixtureDeliberateDivergenceKind.CompressedOnlyItm,
                    $"AutoQACNative DryRun detected {autoQacDryRunResult.ItmCount} Compressed-only ITM record(s) retained by xEdit."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.DualDirectionIdempotency,
                    "RECLEAN_AUTOQAC_FOUND_REMAINING_ITMS",
                    $"AutoQACNative DryRun on xEdit output unexpectedly detected {autoQacDryRunResult.ItmCount} ITM record(s).",
                    FieldOrSubrecord: "ItmCount",
                    AutoQacValue: autoQacDryRunResult.ItmCount.ToString(CultureInfo.InvariantCulture),
                    XEditValue: "0 expected"));
            }
        }

        if (autoQacDryRunResult.UdrCount != 0)
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_AUTOQAC_FOUND_REMAINING_UDRS",
                $"AutoQACNative DryRun on xEdit output unexpectedly detected {autoQacDryRunResult.UdrCount} UDR record(s).",
                FieldOrSubrecord: "UdrCount",
                AutoQacValue: autoQacDryRunResult.UdrCount.ToString(CultureInfo.InvariantCulture),
                XEditValue: "0 expected"));
        }

        if (autoQacDryRunResult.Status == CleaningStatus.WouldClean && !compressedItmExplained)
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_AUTOQAC_WOULD_MODIFY_XEDIT_OUTPUT",
                $"AutoQACNative DryRun reported WouldClean (ITMs={autoQacDryRunResult.ItmCount}, UDRs={autoQacDryRunResult.UdrCount}, EmptyGroups={autoQacDryRunResult.EmptyGroupsRemoved}) on xEdit's cleaned output.",
                FieldOrSubrecord: "Status",
                AutoQacValue: autoQacDryRunResult.Status.ToString(),
                XEditValue: "AlreadyClean"));
        }

        if (autoQacDryRunResult.DeletedNavmeshCount != expectedDeletedNavmeshCount)
        {
            violations.Add(new ParityViolation(
                ParityLayer.DualDirectionIdempotency,
                "RECLEAN_AUTOQAC_DELETED_NAVM_MISMATCH",
                $"AutoQACNative DryRun deleted-NAVM count ({autoQacDryRunResult.DeletedNavmeshCount}) differs from expected ({expectedDeletedNavmeshCount}).",
                FieldOrSubrecord: "DeletedNavmeshCount",
                AutoQacValue: autoQacDryRunResult.DeletedNavmeshCount.ToString(CultureInfo.InvariantCulture),
                XEditValue: expectedDeletedNavmeshCount.ToString(CultureInfo.InvariantCulture)));
        }

        return new DualDirectionIdempotencyResult(violations, divergences);
    }

    public static DualDirectionIdempotencyResult ValidateBoth(
        XEditLogParseResult? xEditRecleanLog,
        PluginCleaningResult? autoQacDryRunResult,
        int expectedDeletedNavmeshCount,
        OracleComparisonOptions? options = null)
    {
        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        if (xEditRecleanLog is not null)
        {
            var r1 = ValidateXEditRecleanOfAutoQacOutput(xEditRecleanLog, expectedDeletedNavmeshCount, options);
            violations.AddRange(r1.Violations);
            divergences.AddRange(r1.Divergences);
        }

        if (autoQacDryRunResult is not null)
        {
            var r2 = ValidateAutoQacDryRunOfXEditOutput(autoQacDryRunResult, expectedDeletedNavmeshCount, options);
            violations.AddRange(r2.Violations);
            divergences.AddRange(r2.Divergences);
        }

        return new DualDirectionIdempotencyResult(violations, divergences);
    }
}

/// <summary>
/// Input bundle for a full 4-layer <see cref="ParityOracle"/> differential evaluation.
/// </summary>
public sealed record ParityEvaluationInput
{
    public required TargetGame TargetGame { get; init; }
    public required PluginKey Plugin { get; init; }
    public required PluginCleaningResult AutoQacResult { get; init; }
    public required XEditLogParseResult XEditLog { get; init; }
    public byte[]? InputPluginBytes { get; init; }
    public byte[]? AutoQacOutputBytes { get; init; }
    public byte[]? XEditOutputBytes { get; init; }
    public XEditLogParseResult? XEditRecleanOfAutoQacLog { get; init; }
    public PluginCleaningResult? AutoQacDryRunOfXEditResult { get; init; }
    public OracleComparisonOptions? Options { get; init; }
}

/// <summary>
/// Unified immutable verdict emitted by <see cref="ParityOracle"/> across Layers 1–4.
/// </summary>
public sealed record ParityVerdict
{
    public required TargetGame TargetGame { get; init; }
    public required PluginKey Plugin { get; init; }
    public OutcomeParityResult? OutcomeResult { get; init; }
    public StructuralParityResult? StructuralResult { get; init; }
    public SemanticDiffResult? SemanticResult { get; init; }
    public DualDirectionIdempotencyResult? IdempotencyResult { get; init; }
    public IReadOnlyList<RecordedDivergence> RecordedDivergences { get; init; } = Array.Empty<RecordedDivergence>();
    public IReadOnlyList<ParityViolation> Violations { get; init; } = Array.Empty<ParityViolation>();

    public bool Passed => Violations.Count == 0;

    /// <summary>
    /// Formats a deterministic, human-readable summary suitable for <c>diff-summary.txt</c>
    /// and xUnit failure messages.
    /// </summary>
    public string FormatDiffSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"=== AutoQACNative Differential Parity Verdict: {(Passed ? "PASSED" : "FAILED")} ===");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Target Game : {TargetGame}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Plugin      : {Plugin.FileName}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Violations  : {Violations.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Divergences : {RecordedDivergences.Count}");

        if (StructuralResult is { } structural)
        {
            sb.AppendLine();
            sb.AppendLine("--- Layer 2 Structural Summary ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"AutoQAC Surviving Records : {structural.AutoQacSnapshot.SurvivingRecords.Count} (Empty GRUPs: {structural.AutoQacSnapshot.EmptyGrupCount}, HEDR.NumRecords: {structural.AutoQacSnapshot.Tes4.NumRecords}, INCC: {structural.AutoQacSnapshot.Tes4.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}, ONAM: {structural.AutoQacSnapshot.Tes4.OnamFormIds.Count})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"xEdit   Surviving Records : {structural.XEditSnapshot.SurvivingRecords.Count} (Empty GRUPs: {structural.XEditSnapshot.EmptyGrupCount}, HEDR.NumRecords: {structural.XEditSnapshot.Tes4.NumRecords}, INCC: {structural.XEditSnapshot.Tes4.Incc?.ToString(CultureInfo.InvariantCulture) ?? "<absent>"}, ONAM: {structural.XEditSnapshot.Tes4.OnamFormIds.Count})");
        }

        if (SemanticResult is { } semantic)
        {
            sb.AppendLine();
            sb.AppendLine("--- Layer 3 Repaired UDRs ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Repaired UDR Count: {semantic.RepairedUdrs.Count}");
            foreach (var udr in semantic.RepairedUdrs)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - [{udr.Signature}] {udr.FormKey}: Persistent={udr.IsPersistent}, PosZ={udr.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<none>"}, Disabled={udr.InitiallyDisabled}, HasXtel={udr.HasXtel}, XespParent={(udr.XespParentFormId.HasValue ? $"0x{udr.XespParentFormId.Value:X8}" : "<none>")}, XespFlags={(udr.XespFlags.HasValue ? $"0x{udr.XespFlags.Value:X2}" : "<none>")}");
            }
        }

        if (Violations.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Violations (Hard Failures) ---");
            for (var i = 0; i < Violations.Count; i++)
            {
                var v = Violations[i];
                sb.Append(CultureInfo.InvariantCulture, $"[{i + 1}] Layer={v.Layer} Code={v.Code}");
                if (v.RecordKey is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" Record={v.RecordKey}");
                }

                if (v.FieldOrSubrecord is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" Field={v.FieldOrSubrecord}");
                }

                sb.AppendLine();
                sb.AppendLine(CultureInfo.InvariantCulture, $"    Message : {v.Message}");
                if (v.AutoQacValue is not null || v.XEditValue is not null)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"    AutoQAC : {v.AutoQacValue ?? "<none>"}");
                    sb.AppendLine(CultureInfo.InvariantCulture, $"    xEdit   : {v.XEditValue ?? "<none>"}");
                }
            }
        }

        if (RecordedDivergences.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Recorded Allowed / Deliberate Divergences ---");
            for (var i = 0; i < RecordedDivergences.Count; i++)
            {
                var d = RecordedDivergences[i];
                sb.Append(CultureInfo.InvariantCulture, $"[{i + 1}] Layer={d.Layer} Kind={d.KindLabel}");
                if (d.RecordKey is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" Record={d.RecordKey}");
                }

                if (d.FieldOrSubrecord is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" Field={d.FieldOrSubrecord}");
                }

                sb.AppendLine(CultureInfo.InvariantCulture, $" — {d.Description}");
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Unified 4-layer differential parity oracle orchestrating:
/// Layer 1 (<see cref="OutcomeParityChecker"/>),
/// Layer 2 (<see cref="StructuralParityChecker"/>),
/// Layer 3 (<see cref="SemanticRecordDiffOracle"/>), and
/// Layer 4 (<see cref="DualDirectionIdempotencyValidator"/>).
/// </summary>
public sealed class ParityOracle
{
    private readonly IPluginFrameScanner _frameScanner;

    public ParityOracle(IPluginFrameScanner? frameScanner = null)
    {
        _frameScanner = frameScanner ?? StructuralParityChecker.GetDefaultScanner();
    }

    public ParityVerdict Evaluate(ParityEvaluationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var options = input.Options ?? OracleComparisonOptions.Default;
        var allViolations = new List<ParityViolation>();
        var allDivergences = new List<RecordedDivergence>();

        // Layer 1: Outcome & xEdit log parity
        var outcomeResult = OutcomeParityChecker.Compare(input.AutoQacResult, input.XEditLog, options);
        allViolations.AddRange(outcomeResult.Violations);
        allDivergences.AddRange(outcomeResult.Divergences);

        if (options.HasDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed))
        {
            return new ParityVerdict
            {
                TargetGame = input.TargetGame,
                Plugin = input.Plugin,
                OutcomeResult = outcomeResult,
                RecordedDivergences = allDivergences,
                Violations = allViolations
            };
        }

        StructuralParityResult? structuralResult = null;
        SemanticDiffResult? semanticResult = null;

        // Layers 2 & 3: Structural and semantic record-level parity
        if (input.AutoQacOutputBytes is not null && input.XEditOutputBytes is not null)
        {
            var autoIndex = ScanBytes(input.AutoQacOutputBytes, input.Plugin, input.TargetGame);
            var xEditIndex = ScanBytes(input.XEditOutputBytes, input.Plugin, input.TargetGame);

            var autoSnapshot = StructuralParityChecker.BuildSnapshot(input.AutoQacOutputBytes, autoIndex);
            var xEditSnapshot = StructuralParityChecker.BuildSnapshot(input.XEditOutputBytes, xEditIndex);

            var structuralOptions = options;
            if (!structuralOptions.AllowUntouchedPreExistingEmptyGrups
                && input.AutoQacResult.Status == CleaningStatus.AlreadyClean
                && input.InputPluginBytes is not null
                && input.InputPluginBytes.AsSpan().SequenceEqual(input.AutoQacOutputBytes)
                && input.InputPluginBytes.AsSpan().SequenceEqual(input.XEditOutputBytes))
            {
                structuralOptions = structuralOptions with { AllowUntouchedPreExistingEmptyGrups = true };
            }

            structuralResult = StructuralParityChecker.Compare(autoSnapshot, xEditSnapshot, structuralOptions);
            allViolations.AddRange(structuralResult.Violations);
            allDivergences.AddRange(structuralResult.Divergences);

            if (input.InputPluginBytes is not null)
            {
                var inputIndex = ScanBytes(input.InputPluginBytes, input.Plugin, input.TargetGame);
                semanticResult = SemanticRecordDiffOracle.Compare(
                    input.InputPluginBytes,
                    inputIndex,
                    input.AutoQacOutputBytes,
                    autoIndex,
                    input.XEditOutputBytes,
                    xEditIndex,
                    input.AutoQacResult,
                    options);

                allViolations.AddRange(semanticResult.Violations);
                allDivergences.AddRange(semanticResult.Divergences);
            }
        }

        // Layer 4: Dual-direction idempotency cross-check
        DualDirectionIdempotencyResult? idempotencyResult = null;
        if (input.XEditRecleanOfAutoQacLog is not null || input.AutoQacDryRunOfXEditResult is not null)
        {
            idempotencyResult = DualDirectionIdempotencyValidator.ValidateBoth(
                input.XEditRecleanOfAutoQacLog,
                input.AutoQacDryRunOfXEditResult,
                expectedDeletedNavmeshCount: input.XEditLog.DeletedNavmeshCount,
                options);

            allViolations.AddRange(idempotencyResult.Violations);
            allDivergences.AddRange(idempotencyResult.Divergences);
        }

        return new ParityVerdict
        {
            TargetGame = input.TargetGame,
            Plugin = input.Plugin,
            OutcomeResult = outcomeResult,
            StructuralResult = structuralResult,
            SemanticResult = semanticResult,
            IdempotencyResult = idempotencyResult,
            RecordedDivergences = allDivergences,
            Violations = allViolations
        };
    }

    private PluginFrameIndex ScanBytes(byte[] bytes, PluginKey plugin, TargetGame targetGame)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        return _frameScanner.Scan(ms, plugin, targetGame);
    }
}
