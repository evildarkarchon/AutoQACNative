namespace AutoQACNative.Core.Domain;

/// <summary>
/// Categories of record- or group-level findings recorded in a Cleaning Report.
/// </summary>
public enum CleaningFindingCategory
{
    Itm = 0,
    Udr = 1,
    DeletedNavmesh = 2,
    EmptyGroup = 3
}

/// <summary>
/// Canonical action performed on or reported for a finding during Quick Auto Clean.
/// </summary>
public enum CleaningFindingAction
{
    Removed = 0,
    UndeletedAndDisabled = 1,
    Reported = 2,
    Pruned = 3
}

/// <summary>
/// Structured affected-record or group finding produced during a Quick Auto Clean pass.
/// </summary>
public sealed record CleaningFinding(
    CleaningFindingCategory Category,
    int PassNumber,
    RecordIdentity? Record,
    CleaningFindingAction Action,
    string? Detail = null);
