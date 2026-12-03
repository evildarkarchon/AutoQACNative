namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Canonical filter chips for the Cleaning Queue DataGrid on the Clean view.
/// </summary>
public enum CleanQueueFilterKind
{
    All = 0,
    Queued = 1,
    LootDirty = 2,
    SkipList = 3,
    Issues = 4
}

/// <summary>
/// Canonical display label and string conversion helpers for <see cref="CleanQueueFilterKind"/>.
/// </summary>
public static class CleanQueueFilterLabels
{
    public const string All = "All";
    public const string Queued = "Queued";
    public const string LootDirty = "LOOT Dirty";
    public const string SkipList = "Skip List";
    public const string Issues = "Issues";

    public static string ToDisplayLabel(CleanQueueFilterKind kind) => kind switch
    {
        CleanQueueFilterKind.All => All,
        CleanQueueFilterKind.Queued => Queued,
        CleanQueueFilterKind.LootDirty => LootDirty,
        CleanQueueFilterKind.SkipList => SkipList,
        CleanQueueFilterKind.Issues => Issues,
        _ => All
    };

    public static bool TryParse(string? label, out CleanQueueFilterKind kind)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            kind = CleanQueueFilterKind.All;
            return false;
        }

        var trimmed = label.Trim();
        if (trimmed.Equals(All, StringComparison.OrdinalIgnoreCase))
        {
            kind = CleanQueueFilterKind.All;
            return true;
        }

        if (trimmed.Equals(Queued, StringComparison.OrdinalIgnoreCase))
        {
            kind = CleanQueueFilterKind.Queued;
            return true;
        }

        if (trimmed.Equals(LootDirty, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("LootDirty", StringComparison.OrdinalIgnoreCase))
        {
            kind = CleanQueueFilterKind.LootDirty;
            return true;
        }

        if (trimmed.Equals(SkipList, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("SkipList", StringComparison.OrdinalIgnoreCase))
        {
            kind = CleanQueueFilterKind.SkipList;
            return true;
        }

        if (trimmed.Equals(Issues, StringComparison.OrdinalIgnoreCase))
        {
            kind = CleanQueueFilterKind.Issues;
            return true;
        }

        kind = CleanQueueFilterKind.All;
        return false;
    }
}
