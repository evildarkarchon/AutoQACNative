using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Structured pre-flight diagnostic for a queued Plugin that cannot be executed.
/// </summary>
public sealed record CleaningQueueBlocker(
    PluginKey Plugin,
    int OriginalSelectionIndex,
    MasterClosureFailureKind Kind,
    string Reason,
    TransitiveMasterClosure Closure);

/// <summary>
/// A runnable Plugin in the topologically sorted Cleaning Queue execution plan.
/// </summary>
public sealed record CleaningQueuePlanEntry(
    PluginKey Plugin,
    int OriginalSelectionIndex,
    int ExecutionIndex,
    ResolvedLoadOrderEntry LoadOrderEntry,
    TransitiveMasterClosure TransitiveMasterClosure,
    IReadOnlyList<PluginKey> QueuedPrerequisites,
    IReadOnlyList<PluginKey> QueuedDependents);

/// <summary>
/// Pre-flight execution plan produced by ICleaningQueueSorter for a user-ordered Cleaning Queue.
/// </summary>
public sealed record CleaningQueuePlan(
    IReadOnlyList<PluginKey> SelectionOrder,
    IReadOnlyList<CleaningQueuePlanEntry> ExecutionOrder,
    IReadOnlyList<CleaningQueueBlocker> Blockers,
    bool IsReordered,
    int DuplicateEntriesRemoved)
{
    public bool HasBlockers => Blockers.Count > 0;
}

/// <summary>
/// Pre-flight topological sorter for a user-ordered Cleaning Queue.
/// Places queued Masters ahead of queued dependents while preserving the user's relative order
/// for independent Plugins, reports reordering, and flags missing-Master, unreadable, or cyclic blockers.
/// </summary>
public interface ICleaningQueueSorter
{
    CleaningQueuePlan Sort(
        ResolvedLoadOrder loadOrder,
        IReadOnlyList<PluginKey> queuedPlugins);
}
