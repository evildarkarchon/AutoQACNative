namespace AutoQACNative.Core.Domain;

/// <summary>
/// Non-fatal warning categories attached orthogonally to Cleaning Report entries.
/// </summary>
public enum CleaningWarningCategory
{
    General = 0,
    DeletedNavmesh = 1,
    UnundeletableUdr = 2,
    LocalizedMapMarkerSkipped = 3,
    UnknownSubrecordPreserved = 4,
    RecordParseSkipped = 5,
    MasterMetadata = 6
}

/// <summary>
/// Orthogonal non-fatal finding attached to a PluginCleaningResult or CleaningRunReport.
/// </summary>
public sealed record CleaningWarning(
    CleaningWarningCategory Category,
    string Message,
    RecordIdentity? Record = null,
    int? PassNumber = null,
    string? Detail = null);
