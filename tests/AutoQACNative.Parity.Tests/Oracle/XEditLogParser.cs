using System.Globalization;
using System.Text.RegularExpressions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Per-pass counts extracted from a single Quick Auto Clean pass in an xEdit <c>-R</c> log.
/// </summary>
public sealed record XEditPassSummary(
    int PassNumber,
    int ProcessedUdrRecords,
    int UndeletedRecords,
    string? UdrElapsedTime,
    int ProcessedItmRecords,
    int RemovedRecords,
    string? ItmElapsedTime,
    int DeletedNavmeshWarningCount,
    int UnundeletableReferenceWarningCount);

/// <summary>
/// Parsed outcome of a <c>TES5Edit</c>/<c>SSEEdit</c>/<c>FO4Edit</c> <c>4.1.5s</c> <c>-quickautoclean</c>
/// <c>-R</c> log file.
/// </summary>
public sealed record XEditLogParseResult
{
    public string? AppName { get; init; }
    public string? XEditVersion { get; init; }
    public string? BannerLine { get; init; }
    public int PassCount => Passes.Count;
    public int TotalUdrCount { get; init; }
    public int TotalItmCount { get; init; }
    public int DeletedNavmeshCount { get; init; }
    public int UnundeletableReferenceCount { get; init; }
    public bool FileModified { get; init; }
    public bool FinishedCleanly { get; init; }
    public string? SavedFileName { get; init; }
    public string? UnchangedRemovedFileName { get; init; }
    public IReadOnlyList<XEditPassSummary> Passes { get; init; } = Array.Empty<XEditPassSummary>();
    public IReadOnlyList<string> UndeletedRecordLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SkippedRecordLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RemovedRecordLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> CantRemoveRecordLines { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Result of Layer 1 outcome parity verification.
/// </summary>
public sealed record OutcomeParityResult(
    IReadOnlyList<ParityViolation> Violations,
    IReadOnlyList<RecordedDivergence> Divergences)
{
    public bool Passed => Violations.Count == 0;
}

/// <summary>
/// Layer 1 exact parser for <c>TES5Edit 4.1.5s</c> (<c>SSEEdit</c>/<c>FO4Edit</c>) <c>-R</c>
/// Quick Auto Clean logs.
/// </summary>
public static partial class XEditLogParser
{
    [GeneratedRegex(@"^\[\d{2}:\d{2}(?::\d{2})?\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTimestampRegex();

    [GeneratedRegex(
        @"^(?<app>[A-Za-z0-9]+Edit)\s+(?<version>\d+\.\d+\.\d+[A-Za-z0-9._-]*)\b.*\bstarting session\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex VersionBannerRegex();

    [GeneratedRegex(
        @"^\[Undeleting and Disabling References done\]\s+Processed Records:\s*(?<processed>\d+),\s*Undeleted Records:\s*(?<undeleted>\d+),\s*Elapsed Time:\s*(?<elapsed>.+)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex UdrSummaryRegex();

    [GeneratedRegex(
        @"^\[Removing ""Identical to Master"" records done\]\s+Processed Records:\s*(?<processed>\d+),\s*Removed Records:\s*(?<removed>\d+),\s*Elapsed Time:\s*(?<elapsed>.+)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ItmSummaryRegex();

    [GeneratedRegex(
        @"^<Warning:\s*Plugin contains\s+(?<count>\d+)\s+deleted NavMeshes which can ?not be undeleted>$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeletedNavmeshWarningRegex();

    [GeneratedRegex(
        @"^<Warning:\s*Plugin contains\s+(?<count>\d+)\s+deleted references which can ?not be undeleted>$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnundeletableRefWarningRegex();

    [GeneratedRegex(@"^Undeleting:\s*(?<detail>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex UndeletingLineRegex();

    [GeneratedRegex(@"^Skipping:\s*(?<detail>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SkippingLineRegex();

    [GeneratedRegex(@"^Removing:\s*(?<detail>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RemovingLineRegex();

    [GeneratedRegex(@"^Can't remove:\s*(?<detail>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CantRemoveLineRegex();

    [GeneratedRegex(@"^Saving:\s*(?<file>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SavingLineRegex();

    [GeneratedRegex(@"^File has not changed,\s*removing:\s*(?<file>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnchangedRemovingLineRegex();

    [GeneratedRegex(
        @"^(?:Error:|Fatal:|<Error:|<Fatal:|Error saving\b|Exactly one module must be selected for Quick Clean mode\.)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLineRegex();

    public static XEditLogParseResult Parse(string logText)
    {
        ArgumentNullException.ThrowIfNull(logText);

        string? appName = null;
        string? version = null;
        string? bannerLine = null;

        var passes = new List<PassAccumulator>();
        PassAccumulator? currentPass = null;

        var undeletedLines = new List<string>();
        var skippedLines = new List<string>();
        var removedLines = new List<string>();
        var cantRemoveLines = new List<string>();
        var errors = new List<string>();

        var saveOccurrenceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? lastSavedFile = null;
        string? lastUnchangedRemovedFile = null;
        var sawFinishedMarker = false;

        using var reader = new StringReader(logText);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var line = LeadingTimestampRegex().Replace(trimmed, string.Empty).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (appName is null)
            {
                var bannerMatch = VersionBannerRegex().Match(line);
                if (bannerMatch.Success)
                {
                    appName = bannerMatch.Groups["app"].Value;
                    version = bannerMatch.Groups["version"].Value;
                    bannerLine = line;
                    continue;
                }
            }

            var udrSummary = UdrSummaryRegex().Match(line);
            if (udrSummary.Success)
            {
                if (currentPass is null || currentPass.HasUdrSummary || currentPass.HasItmSummary)
                {
                    currentPass = new PassAccumulator(passes.Count + 1);
                    passes.Add(currentPass);
                }

                currentPass.HasUdrSummary = true;
                currentPass.ProcessedUdrRecords = ParseInt(udrSummary.Groups["processed"].Value);
                currentPass.UndeletedRecords = ParseInt(udrSummary.Groups["undeleted"].Value);
                currentPass.UdrElapsedTime = udrSummary.Groups["elapsed"].Value.Trim();
                continue;
            }

            var itmSummary = ItmSummaryRegex().Match(line);
            if (itmSummary.Success)
            {
                if (currentPass is null || currentPass.HasItmSummary)
                {
                    currentPass = new PassAccumulator(passes.Count + 1);
                    passes.Add(currentPass);
                }

                currentPass.HasItmSummary = true;
                currentPass.ProcessedItmRecords = ParseInt(itmSummary.Groups["processed"].Value);
                currentPass.RemovedRecords = ParseInt(itmSummary.Groups["removed"].Value);
                currentPass.ItmElapsedTime = itmSummary.Groups["elapsed"].Value.Trim();
                continue;
            }

            var navmWarning = DeletedNavmeshWarningRegex().Match(line);
            if (navmWarning.Success)
            {
                currentPass ??= StartPass(passes);
                currentPass.DeletedNavmeshWarningCount = Math.Max(
                    currentPass.DeletedNavmeshWarningCount,
                    ParseInt(navmWarning.Groups["count"].Value));
                continue;
            }

            var unundeletableWarning = UnundeletableRefWarningRegex().Match(line);
            if (unundeletableWarning.Success)
            {
                currentPass ??= StartPass(passes);
                currentPass.UnundeletableReferenceWarningCount = Math.Max(
                    currentPass.UnundeletableReferenceWarningCount,
                    ParseInt(unundeletableWarning.Groups["count"].Value));
                continue;
            }

            var undeletingMatch = UndeletingLineRegex().Match(line);
            if (undeletingMatch.Success)
            {
                undeletedLines.Add(undeletingMatch.Groups["detail"].Value.Trim());
                continue;
            }

            var skippingMatch = SkippingLineRegex().Match(line);
            if (skippingMatch.Success)
            {
                skippedLines.Add(skippingMatch.Groups["detail"].Value.Trim());
                continue;
            }

            var removingMatch = RemovingLineRegex().Match(line);
            if (removingMatch.Success)
            {
                removedLines.Add(removingMatch.Groups["detail"].Value.Trim());
                continue;
            }

            var cantRemoveMatch = CantRemoveLineRegex().Match(line);
            if (cantRemoveMatch.Success)
            {
                cantRemoveLines.Add(cantRemoveMatch.Groups["detail"].Value.Trim());
                continue;
            }

            var savingMatch = SavingLineRegex().Match(line);
            if (savingMatch.Success)
            {
                var file = savingMatch.Groups["file"].Value.Trim();
                saveOccurrenceCounts[file] = saveOccurrenceCounts.GetValueOrDefault(file) + 1;
                lastSavedFile = file;
                continue;
            }

            var unchangedMatch = UnchangedRemovingLineRegex().Match(line);
            if (unchangedMatch.Success)
            {
                var file = unchangedMatch.Groups["file"].Value.Trim();
                saveOccurrenceCounts[file] = Math.Max(0, saveOccurrenceCounts.GetValueOrDefault(file) - 1);
                lastUnchangedRemovedFile = file;
                continue;
            }

            if (line.Equals("Quick Clean mode finished.", StringComparison.Ordinal))
            {
                sawFinishedMarker = true;
                continue;
            }

            if (ErrorLineRegex().IsMatch(line))
            {
                errors.Add(line);
            }
        }

        var passSummaries = new List<XEditPassSummary>(passes.Count);
        var totalUdr = 0;
        var totalItm = 0;
        var maxDeletedNavm = 0;
        var maxUnundeletableRefs = 0;

        foreach (var pass in passes)
        {
            passSummaries.Add(new XEditPassSummary(
                pass.PassNumber,
                pass.ProcessedUdrRecords,
                pass.UndeletedRecords,
                pass.UdrElapsedTime,
                pass.ProcessedItmRecords,
                pass.RemovedRecords,
                pass.ItmElapsedTime,
                pass.DeletedNavmeshWarningCount,
                pass.UnundeletableReferenceWarningCount));

            // Multi-pass QAC rule: sum UDR and ITM mutations across passes,
            // but DO NOT sum deleted-NAVM or un-undeletable warning counts (untouched records repeat on passes 2/3).
            totalUdr += pass.UndeletedRecords;
            totalItm += pass.RemovedRecords;
            maxDeletedNavm = Math.Max(maxDeletedNavm, pass.DeletedNavmeshWarningCount);
            maxUnundeletableRefs = Math.Max(maxUnundeletableRefs, pass.UnundeletableReferenceWarningCount);
        }

        // A file was modified if any Saving: occurrence was NOT subsequently cancelled by a matching
        // "File has not changed, removing: <SaveName>" line (preserving multi-pass saves within the same second).
        var fileModified = false;
        foreach (var count in saveOccurrenceCounts.Values)
        {
            if (count > 0)
            {
                fileModified = true;
                break;
            }
        }

        return new XEditLogParseResult
        {
            AppName = appName,
            XEditVersion = version,
            BannerLine = bannerLine,
            TotalUdrCount = totalUdr,
            TotalItmCount = totalItm,
            DeletedNavmeshCount = maxDeletedNavm,
            UnundeletableReferenceCount = maxUnundeletableRefs,
            FileModified = fileModified,
            FinishedCleanly = sawFinishedMarker && errors.Count == 0,
            SavedFileName = lastSavedFile,
            UnchangedRemovedFileName = lastUnchangedRemovedFile,
            Passes = passSummaries,
            UndeletedRecordLines = undeletedLines,
            SkippedRecordLines = skippedLines,
            RemovedRecordLines = removedLines,
            CantRemoveRecordLines = cantRemoveLines,
            Errors = errors
        };
    }

    private static PassAccumulator StartPass(List<PassAccumulator> passes)
    {
        var acc = new PassAccumulator(passes.Count + 1);
        passes.Add(acc);
        return acc;
    }

    private static int ParseInt(string value)
        => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private sealed class PassAccumulator(int passNumber)
    {
        public int PassNumber { get; } = passNumber;
        public bool HasUdrSummary { get; set; }
        public int ProcessedUdrRecords { get; set; }
        public int UndeletedRecords { get; set; }
        public string? UdrElapsedTime { get; set; }
        public bool HasItmSummary { get; set; }
        public int ProcessedItmRecords { get; set; }
        public int RemovedRecords { get; set; }
        public string? ItmElapsedTime { get; set; }
        public int DeletedNavmeshWarningCount { get; set; }
        public int UnundeletableReferenceWarningCount { get; set; }
    }
}

/// <summary>
/// Layer 1 comparator verifying AutoQACNative's <see cref="PluginCleaningResult"/> against
/// <see cref="XEditLogParseResult"/>.
/// </summary>
public static class OutcomeParityChecker
{
    public static OutcomeParityResult Compare(
        PluginCleaningResult autoQacResult,
        XEditLogParseResult xEditLog,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(autoQacResult);
        ArgumentNullException.ThrowIfNull(xEditLog);

        options ??= OracleComparisonOptions.Default;

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        if (options.HasDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed))
        {
            if (autoQacResult.Status != CleaningStatus.Failed)
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "STRUCTURAL_CORRUPTION_NOT_FAILED_CLOSED",
                    $"Expected AutoQACNative to fail closed on structurally corrupt plugin '{autoQacResult.Plugin.FileName}', but got status '{autoQacResult.Status}'.",
                    AutoQacValue: autoQacResult.Status.ToString(),
                    XEditValue: xEditLog.FinishedCleanly ? "FinishedCleanly" : "Errors"));
            }
            else
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed,
                    $"AutoQACNative failed closed as expected ({autoQacResult.ErrorMessage ?? "structural corruption"})."));
            }

            return new OutcomeParityResult(violations, divergences);
        }

        var recordParseSkippedCount = CountDistinctWarnings(
            autoQacResult.Warnings,
            CleaningWarningCategory.RecordParseSkipped);
        var unknownSubrecordPreservedCount = CountDistinctWarnings(
            autoQacResult.Warnings,
            CleaningWarningCategory.UnknownSubrecordPreserved);

        if (!xEditLog.FinishedCleanly)
        {
            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
                && recordParseSkippedCount > 0)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                    $"xEdit reported parse/log errors on intentionally malformed record body while AutoQACNative recovered cleanly with {recordParseSkippedCount} RecordParseSkipped warning(s)."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "XEDIT_DID_NOT_FINISH_CLEANLY",
                    $"xEdit did not finish Quick Auto Clean cleanly (Errors: {xEditLog.Errors.Count}).",
                    AutoQacValue: autoQacResult.Status.ToString(),
                    XEditValue: xEditLog.Errors.Count > 0 ? string.Join(" | ", xEditLog.Errors) : "Missing 'Quick Clean mode finished.'"));
            }
        }

        if (autoQacResult.Status is not (CleaningStatus.Cleaned or CleaningStatus.AlreadyClean or CleaningStatus.WouldClean))
        {
            violations.Add(new ParityViolation(
                ParityLayer.Outcome,
                "AUTOQAC_UNEXPECTED_STATUS",
                $"AutoQACNative did not finish cleanly: status={autoQacResult.Status}, error={autoQacResult.ErrorMessage ?? "<none>"}.",
                AutoQacValue: autoQacResult.Status.ToString(),
                XEditValue: xEditLog.FinishedCleanly ? "FinishedCleanly" : "Error"));
        }

        // 1. ITM count parity
        var itmDelta = autoQacResult.ItmCount - xEditLog.TotalItmCount;
        var negativeItmDeltaExplained = false;
        if (itmDelta != 0)
        {
            if (itmDelta > 0
                && options.HasDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm)
                && (!options.ExpectedCompressedOnlyItmCount.HasValue || options.ExpectedCompressedOnlyItmCount.Value == itmDelta))
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.CompressedOnlyItm,
                    $"AutoQACNative removed {itmDelta} additional Compressed-only ITM record(s) (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
            }
            else if (itmDelta < 0)
            {
                var xEditExtraItms = -itmDelta;
                var multiLangAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved)
                    ? options.ExpectedLocalizedMultiLanguageItmPreservedCount ?? 1
                    : 0;
                var unknownSubAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved)
                    ? Math.Min(unknownSubrecordPreservedCount, options.ExpectedUnknownSubrecordPreservedCount ?? unknownSubrecordPreservedCount)
                    : 0;
                var malformedAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
                    ? Math.Min(recordParseSkippedCount, options.ExpectedMalformedRecordBodyRecoveredCount ?? recordParseSkippedCount)
                    : 0;
                var persistencePass2Allowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm)
                    ? options.ExpectedXEditMasterUpdatePersistencePass2ItmCount ?? 0
                    : 0;
                var udrContainerCellAllowance = options.HasDeliberate(FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained)
                    ? options.ExpectedSurgicalInPlaceUdrContainerCellRetainedCount ?? 0
                    : 0;

                var totalAllowedExtraXEditItms = multiLangAllowance + unknownSubAllowance + malformedAllowance + persistencePass2Allowance + udrContainerCellAllowance;
                if (totalAllowedExtraXEditItms > 0 && xEditExtraItms <= totalAllowedExtraXEditItms)
                {
                    negativeItmDeltaExplained = true;
                    var remaining = xEditExtraItms;

                    if (multiLangAllowance > 0 && remaining > 0)
                    {
                        var used = Math.Min(remaining, multiLangAllowance);
                        remaining -= used;
                        divergences.Add(RecordedDivergence.Deliberate(
                            ParityLayer.Outcome,
                            FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved,
                            $"AutoQACNative preserved {used} multi-language localized override(s) that single-language xEdit removed as ITM (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
                    }

                    if (unknownSubAllowance > 0 && remaining > 0)
                    {
                        var used = Math.Min(remaining, unknownSubAllowance);
                        remaining -= used;
                        divergences.Add(RecordedDivergence.Deliberate(
                            ParityLayer.Outcome,
                            FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
                            $"AutoQACNative preserved {used} record(s) with unknown subrecords that xEdit removed as ITM (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
                    }

                    if (malformedAllowance > 0 && remaining > 0)
                    {
                        var used = Math.Min(remaining, malformedAllowance);
                        remaining -= used;
                        divergences.Add(RecordedDivergence.Deliberate(
                            ParityLayer.Outcome,
                            FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                            $"AutoQACNative preserved {used} record(s) with malformed bodies that xEdit removed as ITM (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
                    }

                    if (persistencePass2Allowance > 0 && remaining > 0)
                    {
                        var used = Math.Min(remaining, persistencePass2Allowance);
                        remaining -= used;
                        divergences.Add(RecordedDivergence.Deliberate(
                            ParityLayer.Outcome,
                            FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm,
                            $"xEdit removed {used} record(s) on Pass 2 after MasterUpdateFixPersistence set Persistent on Pass 1 (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
                    }

                    if (udrContainerCellAllowance > 0 && remaining > 0)
                    {
                        var used = Math.Min(remaining, udrContainerCellAllowance);
                        divergences.Add(RecordedDivergence.Deliberate(
                            ParityLayer.Outcome,
                            FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained,
                            $"AutoQACNative retained {used} container CELL record(s) for in-place UDR repairs that xEdit relocated across cells (AutoQAC={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount})."));
                    }
                }
                else
                {
                    violations.Add(new ParityViolation(
                        ParityLayer.Outcome,
                        "ITM_COUNT_MISMATCH",
                        $"ITM count mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount}.",
                        FieldOrSubrecord: "ItmCount",
                        AutoQacValue: autoQacResult.ItmCount.ToString(CultureInfo.InvariantCulture),
                        XEditValue: xEditLog.TotalItmCount.ToString(CultureInfo.InvariantCulture)));
                }
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "ITM_COUNT_MISMATCH",
                    $"ITM count mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative={autoQacResult.ItmCount}, xEdit={xEditLog.TotalItmCount}.",
                    FieldOrSubrecord: "ItmCount",
                    AutoQacValue: autoQacResult.ItmCount.ToString(CultureInfo.InvariantCulture),
                    XEditValue: xEditLog.TotalItmCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        // 2. UDR count parity
        var localizedMapMarkerSkippedCount = CountDistinctWarnings(
            autoQacResult.Warnings,
            CleaningWarningCategory.LocalizedMapMarkerSkipped);
        var udrDelta = xEditLog.TotalUdrCount - autoQacResult.UdrCount;
        if (udrDelta != 0)
        {
            if (udrDelta > 0
                && options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
                && localizedMapMarkerSkippedCount == udrDelta
                && (!options.ExpectedLocalizedMapMarkerUdrSkipCount.HasValue || options.ExpectedLocalizedMapMarkerUdrSkipCount.Value == udrDelta))
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                    $"AutoQACNative skipped {localizedMapMarkerSkippedCount} localized MapMarker UDR record(s) (AutoQAC={autoQacResult.UdrCount}, xEdit={xEditLog.TotalUdrCount})."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "UDR_COUNT_MISMATCH",
                    $"UDR count mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative={autoQacResult.UdrCount} (LocalizedMapMarkerSkipped={localizedMapMarkerSkippedCount}), xEdit={xEditLog.TotalUdrCount}.",
                    FieldOrSubrecord: "UdrCount",
                    AutoQacValue: autoQacResult.UdrCount.ToString(CultureInfo.InvariantCulture),
                    XEditValue: xEditLog.TotalUdrCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        // 3. Deleted NAVM count parity
        if (autoQacResult.DeletedNavmeshCount != xEditLog.DeletedNavmeshCount)
        {
            violations.Add(new ParityViolation(
                ParityLayer.Outcome,
                "DELETED_NAVM_COUNT_MISMATCH",
                $"Deleted NAVM count mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative={autoQacResult.DeletedNavmeshCount}, xEdit={xEditLog.DeletedNavmeshCount}.",
                FieldOrSubrecord: "DeletedNavmeshCount",
                AutoQacValue: autoQacResult.DeletedNavmeshCount.ToString(CultureInfo.InvariantCulture),
                XEditValue: xEditLog.DeletedNavmeshCount.ToString(CultureInfo.InvariantCulture)));
        }

        // 4. Un-undeletable reference warning count parity
        var autoQacUnundeletableCount = CountDistinctWarnings(
            autoQacResult.Warnings,
            CleaningWarningCategory.UnundeletableUdr);
        if (autoQacUnundeletableCount != xEditLog.UnundeletableReferenceCount)
        {
            violations.Add(new ParityViolation(
                ParityLayer.Outcome,
                "UNUNDELETABLE_REF_COUNT_MISMATCH",
                $"Un-undeletable deleted reference count mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative={autoQacUnundeletableCount}, xEdit={xEditLog.UnundeletableReferenceCount}.",
                FieldOrSubrecord: "UnundeletableReferenceCount",
                AutoQacValue: autoQacUnundeletableCount.ToString(CultureInfo.InvariantCulture),
                XEditValue: xEditLog.UnundeletableReferenceCount.ToString(CultureInfo.InvariantCulture)));
        }

        // 5. File modified / unchanged parity
        var autoQacModified = autoQacResult.Status is CleaningStatus.Cleaned or CleaningStatus.WouldClean;
        if (autoQacModified != xEditLog.FileModified)
        {
            var explainedByCompressedOnlyItm = autoQacModified
                && !xEditLog.FileModified
                && options.HasDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm)
                && itmDelta > 0;
            var explainedByLocalizedMapMarkerGuard = !autoQacModified
                && xEditLog.FileModified
                && options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
                && localizedMapMarkerSkippedCount > 0
                && autoQacResult.ItmCount == 0
                && autoQacResult.UdrCount == 0
                && xEditLog.TotalItmCount == 0
                && xEditLog.TotalUdrCount == localizedMapMarkerSkippedCount;

            var explainedByDeliberatePreservedItms = !autoQacModified
                && xEditLog.FileModified
                && negativeItmDeltaExplained
                && autoQacResult.ItmCount == 0
                && autoQacResult.UdrCount == 0
                && xEditLog.TotalUdrCount == 0;

            if (explainedByCompressedOnlyItm)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.CompressedOnlyItm,
                    "AutoQACNative modified the plugin to remove Compressed-only ITM(s) whereas xEdit left the plugin unchanged."));
            }
            else if (explainedByLocalizedMapMarkerGuard)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                    "AutoQACNative left the plugin unchanged after skipping localized MapMarker UDR(s) whereas xEdit modified the plugin."));
            }
            else if (explainedByDeliberatePreservedItms)
            {
                var kind = options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved)
                    ? FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved
                    : options.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved)
                        ? FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved
                        : FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered;
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.Outcome,
                    kind,
                    "AutoQACNative left the plugin unchanged after preserving deliberately retained record(s) whereas xEdit modified the plugin."));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "FILE_MODIFIED_MISMATCH",
                    $"File modification state mismatch for '{autoQacResult.Plugin.FileName}': AutoQACNative modified={autoQacModified} (Status={autoQacResult.Status}), xEdit FileModified={xEditLog.FileModified}.",
                    FieldOrSubrecord: "FileModified",
                    AutoQacValue: autoQacModified.ToString(),
                    XEditValue: xEditLog.FileModified.ToString()));
            }
        }

        return new OutcomeParityResult(violations, divergences);
    }

    /// <summary>
    /// Counts distinct warnings of <paramref name="category"/> deduplicated by <see cref="RecordIdentity"/>
    /// so multi-pass repeated warnings on the same untouched record are never double-counted.
    /// </summary>
    public static int CountDistinctWarnings(
        IReadOnlyList<CleaningWarning> warnings,
        CleaningWarningCategory category)
    {
        ArgumentNullException.ThrowIfNull(warnings);

        var seenRecords = new HashSet<(PluginKey OriginatingPlugin, uint FormId, string Signature)>();
        var unattributedCount = 0;

        foreach (var warning in warnings)
        {
            if (warning.Category != category)
            {
                continue;
            }

            if (warning.Record is { } rec)
            {
                seenRecords.Add((rec.OriginatingPlugin, rec.FormId, rec.Signature));
            }
            else
            {
                unattributedCount++;
            }
        }

        return seenRecords.Count + unattributedCount;
    }
}
