using System.Globalization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Subdued secondary advisory LOOT Reference view model for the Report → Summary tab.
/// Intentionally neutral/factual metadata only — never warning or error tone, as on-disk QAC
/// results are always authoritative.
/// </summary>
public sealed class ReportLootReferenceViewModel
{
    public const string SubduedDisclaimer =
        "Advisory LOOT reference only — on-disk Quick Auto Clean counts above are authoritative.";

    public ReportLootReferenceViewModel(PluginCleaningResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var comparison = result.LootComparison;
        PreCleanStatus = comparison?.PreCleanStatus ?? result.LootStatus;
        PreCleanUnknownReason = comparison?.PreCleanUnknownReason;
        PreCleanStatusLabel = FormatLootStatusLabel(PreCleanStatus);
        PreCleanUtility = string.IsNullOrWhiteSpace(comparison?.PreCleanUtility)
            ? null
            : comparison.PreCleanUtility.Trim();
        PreCleanDetailText = BuildPreCleanDetailText(PreCleanStatus, PreCleanUnknownReason, comparison);

        ExpectedItmCount = comparison?.ExpectedItmCount;
        ExpectedUdrCount = comparison?.ExpectedUdrCount;
        ExpectedNavCount = comparison?.ExpectedNavCount;
        HasExpectedCounts = ExpectedItmCount.HasValue || ExpectedUdrCount.HasValue || ExpectedNavCount.HasValue;
        ExpectedCountsSummary = HasExpectedCounts
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"LOOT advisory counts: {ExpectedItmCount ?? 0} ITM, {ExpectedUdrCount ?? 0} UDR, {ExpectedNavCount ?? 0} NAVM")
            : null;

        PostCleanStatus = comparison?.PostCleanStatus;
        PostCleanUnknownReason = comparison?.PostCleanUnknownReason;
        PostCleanUtility = string.IsNullOrWhiteSpace(comparison?.PostCleanUtility)
            ? null
            : comparison.PostCleanUtility.Trim();
        HasPostCleanStatus = PostCleanStatus.HasValue;
        IsPostCleanVerifiedClean = comparison?.PostCleanVerifiedClean == true;
        PostCleanVerificationText = BuildPostCleanVerificationText(PostCleanStatus, PostCleanUnknownReason, PostCleanUtility);

        var countsDifferByComparison = comparison is not null && comparison.CountsDivergedFromLoot;
        var countsDifferByNumbers = HasExpectedCounts
            && result.Status is CleaningStatus.Cleaned or CleaningStatus.WouldClean or CleaningStatus.AlreadyClean
            && ((ExpectedItmCount.HasValue && ExpectedItmCount.Value != (uint)Math.Max(0, result.ItmCount))
                || (ExpectedUdrCount.HasValue && ExpectedUdrCount.Value != (uint)Math.Max(0, result.UdrCount))
                || (ExpectedNavCount.HasValue && ExpectedNavCount.Value != (uint)Math.Max(0, result.DeletedNavmeshCount)));

        CountsDivergedFromLoot = countsDifferByComparison || countsDifferByNumbers;
        CountDifferenceNote = BuildCalmCountDifferenceNote(result, comparison, CountsDivergedFromLoot);
        HasCountDifferenceNote = !string.IsNullOrWhiteSpace(CountDifferenceNote);
    }

    public LootCleaningStatus PreCleanStatus { get; }

    public LootUnknownReason? PreCleanUnknownReason { get; }

    public string PreCleanStatusLabel { get; }

    public string PreCleanDetailText { get; }

    public string? PreCleanUtility { get; }

    public uint? ExpectedItmCount { get; }

    public uint? ExpectedUdrCount { get; }

    public uint? ExpectedNavCount { get; }

    public bool HasExpectedCounts { get; }

    public string? ExpectedCountsSummary { get; }

    public LootCleaningStatus? PostCleanStatus { get; }

    public LootUnknownReason? PostCleanUnknownReason { get; }

    public string? PostCleanUtility { get; }

    public bool HasPostCleanStatus { get; }

    public bool IsPostCleanVerifiedClean { get; }

    public string? PostCleanVerificationText { get; }

    public bool CountsDivergedFromLoot { get; }

    public bool HasCountDifferenceNote { get; }

    public string? CountDifferenceNote { get; }

    public string ReferenceDisclaimerText => SubduedDisclaimer;

    private static string FormatLootStatusLabel(LootCleaningStatus status) => status switch
    {
        LootCleaningStatus.KnownDirty => "LOOT: Dirty",
        LootCleaningStatus.KnownClean => "LOOT: Clean",
        LootCleaningStatus.Unknown => "LOOT: Unknown",
        _ => "LOOT: Unknown"
    };

    private static string BuildPreCleanDetailText(
        LootCleaningStatus status,
        LootUnknownReason? unknownReason,
        LootCleaningComparison? comparison)
    {
        if (status == LootCleaningStatus.KnownDirty)
        {
            if (!string.IsNullOrWhiteSpace(comparison?.PreCleanDetail))
            {
                return comparison.PreCleanDetail.Trim();
            }

            return comparison?.PreCleanRequiresManualFix == true
                ? "Pre-clean CRC-32 matched a LOOT dirty entry flagged for manual review."
                : "Pre-clean CRC-32 matched a LOOT dirty entry.";
        }

        if (status == LootCleaningStatus.KnownClean)
        {
            return !string.IsNullOrWhiteSpace(comparison?.PreCleanUtility)
                ? $"Pre-clean CRC-32 matched a LOOT clean entry ({comparison.PreCleanUtility.Trim()})."
                : "Pre-clean CRC-32 matched a LOOT clean entry.";
        }

        return unknownReason switch
        {
            LootUnknownReason.NotInLoot =>
                "Plugin filename is not listed in loaded LOOT metadata.",
            LootUnknownReason.UnrecognizedCrc =>
                "Pre-clean CRC-32 did not match any listed LOOT entry (for example, a different or downgraded build).",
            LootUnknownReason.MetadataUnavailable =>
                "LOOT metadata was unavailable during this run.",
            _ => "No matching pre-clean LOOT entry."
        };
    }

    private static string? BuildPostCleanVerificationText(
        LootCleaningStatus? postCleanStatus,
        LootUnknownReason? postCleanUnknownReason,
        string? postCleanUtility)
    {
        if (postCleanStatus is not { } status)
        {
            return null;
        }

        return status switch
        {
            LootCleaningStatus.KnownClean => string.IsNullOrWhiteSpace(postCleanUtility)
                ? "Post-clean CRC-32 matches a LOOT clean: entry."
                : $"Post-clean CRC-32 matches a LOOT clean: entry ({postCleanUtility}).",
            LootCleaningStatus.KnownDirty =>
                "Post-clean CRC-32 matches a LOOT dirty: entry (for example, residual deleted navmeshes requiring manual review).",
            LootCleaningStatus.Unknown => postCleanUnknownReason switch
            {
                LootUnknownReason.MetadataUnavailable =>
                    "Post-clean LOOT verification was unavailable.",
                _ => "Post-clean CRC-32 is not currently listed in loaded LOOT clean: metadata."
            },
            _ => null
        };
    }

    private static string? BuildCalmCountDifferenceNote(
        PluginCleaningResult result,
        LootCleaningComparison? comparison,
        bool countsDiverged)
    {
        if (!string.IsNullOrWhiteSpace(comparison?.InformationalNote))
        {
            return comparison.InformationalNote.Trim();
        }

        if (!countsDiverged || comparison is null)
        {
            return null;
        }

        var expectedItm = comparison.ExpectedItmCount ?? 0;
        var expectedUdr = comparison.ExpectedUdrCount ?? 0;
        var expectedNav = comparison.ExpectedNavCount ?? 0;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"On-disk findings ({result.ItmCount} ITM, {result.UdrCount} UDR, {result.DeletedNavmeshCount} NAVM) differ from LOOT's reference counts ({expectedItm} ITM, {expectedUdr} UDR, {expectedNav} NAVM). On-disk QAC results are authoritative; LOOT metadata can reflect another build or cleaning tool.");
    }
}
