using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.LoadOrder;

/// <summary>
/// Pre-flight topological sorter for a user-ordered Cleaning Queue using deterministic Kahn sorting
/// with user-selection-index tie-breaking.
/// </summary>
public sealed class CleaningQueueSorter : ICleaningQueueSorter
{
    private readonly ILoadOrderResolver _loadOrderResolver;

    public CleaningQueueSorter(ILoadOrderResolver loadOrderResolver)
    {
        _loadOrderResolver = loadOrderResolver ?? throw new ArgumentNullException(nameof(loadOrderResolver));
    }

    public CleaningQueuePlan Sort(
        ResolvedLoadOrder loadOrder,
        IReadOnlyList<PluginKey> queuedPlugins)
    {
        ArgumentNullException.ThrowIfNull(loadOrder);
        ArgumentNullException.ThrowIfNull(queuedPlugins);

        if (queuedPlugins.Count == 0)
        {
            return new CleaningQueuePlan(
                SelectionOrder: Array.Empty<PluginKey>(),
                ExecutionOrder: Array.Empty<CleaningQueuePlanEntry>(),
                Blockers: Array.Empty<CleaningQueueBlocker>(),
                IsReordered: false,
                DuplicateEntriesRemoved: 0);
        }

        var seen = new HashSet<PluginKey>(queuedPlugins.Count);
        var selectionOrder = new List<PluginKey>(queuedPlugins.Count);
        var runnableNodes = new List<RunnableNode>(queuedPlugins.Count);
        var blockers = new List<CleaningQueueBlocker>();
        var duplicateCount = 0;

        for (var i = 0; i < queuedPlugins.Count; i++)
        {
            var rawKey = queuedPlugins[i];
            if (rawKey.IsNull)
            {
                throw new ArgumentException($"Queued plugin at index {i} must not be null.", nameof(queuedPlugins));
            }

            if (!seen.Add(rawKey))
            {
                duplicateCount++;
                continue;
            }

            var selectionIndex = selectionOrder.Count;
            var closure = _loadOrderResolver.ResolveTransitiveMasters(loadOrder, rawKey);
            var canonicalKey = closure.TargetPlugin;
            selectionOrder.Add(canonicalKey);

            if (!closure.IsValid || !loadOrder.TryGetPlugin(canonicalKey, out var loadOrderEntry))
            {
                blockers.Add(new CleaningQueueBlocker(
                    Plugin: canonicalKey,
                    OriginalSelectionIndex: selectionIndex,
                    Kind: closure.FailureKind ?? MasterClosureFailureKind.TargetPluginMissing,
                    Reason: closure.FailureReason ?? $"Plugin '{canonicalKey.FileName}' failed pre-flight validation.",
                    Closure: closure));
                continue;
            }

            runnableNodes.Add(new RunnableNode(
                canonicalKey,
                selectionIndex,
                loadOrderEntry,
                closure));
        }

        var nodeCount = runnableNodes.Count;
        var nodeIndexByPlugin = new Dictionary<PluginKey, int>(nodeCount);
        for (var i = 0; i < nodeCount; i++)
        {
            nodeIndexByPlugin[runnableNodes[i].Plugin] = i;
        }

        var inDegree = new int[nodeCount];
        var prerequisites = new List<int>[nodeCount];
        var dependents = new List<int>[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            prerequisites[i] = [];
            dependents[i] = [];
        }

        for (var dependentIdx = 0; dependentIdx < nodeCount; dependentIdx++)
        {
            var seenPrereqs = new HashSet<int>();
            foreach (var masterEntry in runnableNodes[dependentIdx].Closure.OrderedMasters)
            {
                if (nodeIndexByPlugin.TryGetValue(masterEntry.Plugin, out var prereqIdx)
                    && prereqIdx != dependentIdx
                    && seenPrereqs.Add(prereqIdx))
                {
                    prerequisites[dependentIdx].Add(prereqIdx);
                    dependents[prereqIdx].Add(dependentIdx);
                    inDegree[dependentIdx]++;
                }
            }
        }

        // Stable topological sort: min-heap keyed by OriginalSelectionIndex guarantees queued Masters
        // execute ahead of dependents while preserving the user's relative order for independent Plugins.
        var ready = new PriorityQueue<int, int>(nodeCount);
        for (var i = 0; i < nodeCount; i++)
        {
            if (inDegree[i] == 0)
            {
                ready.Enqueue(i, runnableNodes[i].OriginalSelectionIndex);
            }
        }

        var sortedNodeIndices = new List<int>(nodeCount);
        var executionIndexByNode = new int[nodeCount];
        Array.Fill(executionIndexByNode, -1);

        while (ready.Count > 0)
        {
            var currentIdx = ready.Dequeue();
            executionIndexByNode[currentIdx] = sortedNodeIndices.Count;
            sortedNodeIndices.Add(currentIdx);

            foreach (var depIdx in dependents[currentIdx])
            {
                inDegree[depIdx]--;
                if (inDegree[depIdx] == 0)
                {
                    ready.Enqueue(depIdx, runnableNodes[depIdx].OriginalSelectionIndex);
                }
            }
        }

        // Defensive guard if an injected ILoadOrderResolver returned mutually cyclic closures despite IsValid = true.
        if (sortedNodeIndices.Count < nodeCount)
        {
            for (var i = 0; i < nodeCount; i++)
            {
                if (executionIndexByNode[i] < 0)
                {
                    var node = runnableNodes[i];
                    blockers.Add(new CleaningQueueBlocker(
                        Plugin: node.Plugin,
                        OriginalSelectionIndex: node.OriginalSelectionIndex,
                        Kind: MasterClosureFailureKind.CircularDependency,
                        Reason: $"Circular dependency detected among queued Plugins involving '{node.Plugin.FileName}'.",
                        Closure: node.Closure));
                }
            }

            blockers.Sort(static (a, b) => a.OriginalSelectionIndex.CompareTo(b.OriginalSelectionIndex));
        }

        var isReordered = false;
        for (var i = 1; i < sortedNodeIndices.Count; i++)
        {
            if (runnableNodes[sortedNodeIndices[i - 1]].OriginalSelectionIndex
                > runnableNodes[sortedNodeIndices[i]].OriginalSelectionIndex)
            {
                isReordered = true;
                break;
            }
        }

        var executionOrder = new CleaningQueuePlanEntry[sortedNodeIndices.Count];
        for (var execIdx = 0; execIdx < sortedNodeIndices.Count; execIdx++)
        {
            var nodeIdx = sortedNodeIndices[execIdx];
            var node = runnableNodes[nodeIdx];

            var queuedPrerequisites = prerequisites[nodeIdx]
                .Where(p => executionIndexByNode[p] >= 0)
                .Select(p => runnableNodes[p].Plugin)
                .ToArray();

            var queuedDependents = dependents[nodeIdx]
                .Where(d => executionIndexByNode[d] >= 0)
                .OrderBy(d => executionIndexByNode[d])
                .Select(d => runnableNodes[d].Plugin)
                .ToArray();

            executionOrder[execIdx] = new CleaningQueuePlanEntry(
                Plugin: node.Plugin,
                OriginalSelectionIndex: node.OriginalSelectionIndex,
                ExecutionIndex: execIdx,
                LoadOrderEntry: node.LoadOrderEntry,
                TransitiveMasterClosure: node.Closure,
                QueuedPrerequisites: queuedPrerequisites,
                QueuedDependents: queuedDependents);
        }

        return new CleaningQueuePlan(
            SelectionOrder: selectionOrder,
            ExecutionOrder: executionOrder,
            Blockers: blockers,
            IsReordered: isReordered,
            DuplicateEntriesRemoved: duplicateCount);
    }

    private sealed record RunnableNode(
        PluginKey Plugin,
        int OriginalSelectionIndex,
        ResolvedLoadOrderEntry LoadOrderEntry,
        TransitiveMasterClosure Closure);
}
