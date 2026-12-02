using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.LoadOrder;

public sealed class CleaningQueueSorterTests : IDisposable
{
    private readonly LoadOrderTestHarness _harness = new("QueueSorter");

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Sort_PlacesDirectAndTransitiveQueuedMastersBeforeDependentsWhilePreservingIndependentOrder()
    {
        var dataDir = _harness.CreateDir("StableTopo", "Data");
        SyntheticPluginBuilder.WritePlugin(dataDir, "Skyrim.esm", flags: SyntheticPluginBuilder.EsmFlag);
        SyntheticPluginBuilder.WritePlugin(dataDir, "BaseMaster.esm", flags: SyntheticPluginBuilder.EsmFlag, masters: ["Skyrim.esm"]);
        // Unqueued intermediate master bridges TransitiveDep.esp -> MidUnqueued.esp -> BaseMaster.esm
        SyntheticPluginBuilder.WritePlugin(dataDir, "MidUnqueued.esp", masters: ["BaseMaster.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "TransitiveDep.esp", masters: ["MidUnqueued.esp"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "DirectDep.esp", masters: ["BaseMaster.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "IndependentFirst.esp", masters: ["Skyrim.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "IndependentSecond.esp", masters: ["Skyrim.esm"]);

        var loadOrder = _harness.LoadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = dataDir
        });

        // User selected dependents ahead of BaseMaster.esm, interleaved with independent plugins
        var userQueue = new[]
        {
            PluginKey.Parse("TransitiveDep.esp"),   // index 0 (depends transitively on BaseMaster.esm)
            PluginKey.Parse("IndependentFirst.esp"),// index 1 (independent)
            PluginKey.Parse("DirectDep.esp"),       // index 2 (depends directly on BaseMaster.esm)
            PluginKey.Parse("BaseMaster.esm"),      // index 3 (prerequisite)
            PluginKey.Parse("IndependentSecond.esp")// index 4 (independent)
        };

        var plan = _harness.QueueSorter.Sort(loadOrder, userQueue);

        plan.HasBlockers.ShouldBeFalse();
        plan.IsReordered.ShouldBeTrue();
        plan.DuplicateEntriesRemoved.ShouldBe(0);
        plan.SelectionOrder.Select(static p => p.FileName).ShouldBe(
        [
            "TransitiveDep.esp",
            "IndependentFirst.esp",
            "DirectDep.esp",
            "BaseMaster.esm",
            "IndependentSecond.esp"
        ]);

        // Stable Kahn with min-user-index tie-breaking:
        // Ready initially: IndependentFirst(1), BaseMaster(3), IndependentSecond(4)
        // Pop 1 -> IndependentFirst
        // Pop 3 -> BaseMaster (unlocks TransitiveDep(0) and DirectDep(2))
        // Pop 0 -> TransitiveDep (preserves user order TransitiveDep before DirectDep!)
        // Pop 2 -> DirectDep
        // Pop 4 -> IndependentSecond
        plan.ExecutionOrder.Select(static e => e.Plugin.FileName).ShouldBe(
        [
            "IndependentFirst.esp",
            "BaseMaster.esm",
            "TransitiveDep.esp",
            "DirectDep.esp",
            "IndependentSecond.esp"
        ]);

        for (var i = 0; i < plan.ExecutionOrder.Count; i++)
        {
            plan.ExecutionOrder[i].ExecutionIndex.ShouldBe(i);
        }

        var baseEntry = plan.ExecutionOrder.Single(static e => e.Plugin.FileName == "BaseMaster.esm");
        baseEntry.QueuedPrerequisites.ShouldBeEmpty();
        baseEntry.QueuedDependents.Select(static p => p.FileName).ShouldBe(["TransitiveDep.esp", "DirectDep.esp"]);

        var transitiveDepEntry = plan.ExecutionOrder.Single(static e => e.Plugin.FileName == "TransitiveDep.esp");
        transitiveDepEntry.OriginalSelectionIndex.ShouldBe(0);
        transitiveDepEntry.QueuedPrerequisites.Select(static p => p.FileName).ShouldBe(["BaseMaster.esm"]);
        transitiveDepEntry.QueuedDependents.ShouldBeEmpty();
    }

    [Fact]
    public void Sort_ReportsNotReorderedWhenUserOrderAlreadySatisfiesMasterDependenciesAndDeduplicatesCaseInsensitively()
    {
        var dataDir = _harness.CreateDir("AlreadyOrdered", "Data");
        SyntheticPluginBuilder.WritePlugin(dataDir, "Skyrim.esm", flags: SyntheticPluginBuilder.EsmFlag);
        SyntheticPluginBuilder.WritePlugin(dataDir, "Master.esm", flags: SyntheticPluginBuilder.EsmFlag, masters: ["Skyrim.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "Child.esp", masters: ["Master.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "Solo.esp", masters: ["Skyrim.esm"]);

        var loadOrder = _harness.LoadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = dataDir
        });

        var plan = _harness.QueueSorter.Sort(
            loadOrder,
            [
                PluginKey.Parse("Solo.esp"),
                PluginKey.Parse("master.esm"),
                PluginKey.Parse("Child.esp"),
                PluginKey.Parse("MASTER.ESM")
            ]);

        plan.HasBlockers.ShouldBeFalse();
        plan.IsReordered.ShouldBeFalse();
        plan.DuplicateEntriesRemoved.ShouldBe(1);
        plan.SelectionOrder.Select(static p => p.FileName).ShouldBe(["Solo.esp", "Master.esm", "Child.esp"]);
        plan.ExecutionOrder.Select(static e => e.Plugin.FileName).ShouldBe(["Solo.esp", "Master.esm", "Child.esp"]);
    }

    [Fact]
    public void Sort_FlagsMissingMasterUnreadableAndCyclicPreFlightBlockersWithoutBlockingValidIndependentPlugins()
    {
        var dataDir = _harness.CreateDir("Blockers", "Data");
        SyntheticPluginBuilder.WritePlugin(dataDir, "Skyrim.esm", flags: SyntheticPluginBuilder.EsmFlag);
        SyntheticPluginBuilder.WritePlugin(dataDir, "GoodFirst.esp", masters: ["Skyrim.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "GoodSecond.esp", masters: ["Skyrim.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "MissingMasterMod.esp", masters: ["Skyrim.esm", "GhostMaster.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "CycleA.esp", masters: ["CycleB.esp"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "CycleB.esp", masters: ["CycleA.esp"]);
        File.WriteAllBytes(Path.Combine(dataDir, "Corrupt.esp"), [0x00, 0x01, 0x02]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "DependsOnCorrupt.esp", masters: ["Corrupt.esp"]);

        var loadOrder = _harness.LoadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = dataDir
        });

        var plan = _harness.QueueSorter.Sort(
            loadOrder,
            [
                PluginKey.Parse("GoodFirst.esp"),
                PluginKey.Parse("MissingMasterMod.esp"),
                PluginKey.Parse("CycleA.esp"),
                PluginKey.Parse("Corrupt.esp"),
                PluginKey.Parse("DependsOnCorrupt.esp"),
                PluginKey.Parse("NotInData.esp"),
                PluginKey.Parse("GoodSecond.esp")
            ]);

        plan.HasBlockers.ShouldBeTrue();
        // GoodFirst(0) and GoodSecond(6) kept their relative user order — no topological swap occurred.
        plan.IsReordered.ShouldBeFalse();
        plan.ExecutionOrder.Select(static e => e.Plugin.FileName).ShouldBe(["GoodFirst.esp", "GoodSecond.esp"]);

        plan.Blockers.Count.ShouldBe(5);
        plan.Blockers.Single(static b => b.Plugin.FileName == "MissingMasterMod.esp").Kind.ShouldBe(MasterClosureFailureKind.MissingMaster);
        plan.Blockers.Single(static b => b.Plugin.FileName == "CycleA.esp").Kind.ShouldBe(MasterClosureFailureKind.CircularDependency);
        plan.Blockers.Single(static b => b.Plugin.FileName == "Corrupt.esp").Kind.ShouldBe(MasterClosureFailureKind.UnreadableHeader);
        plan.Blockers.Single(static b => b.Plugin.FileName == "DependsOnCorrupt.esp").Kind.ShouldBe(MasterClosureFailureKind.UnreadableMaster);
        plan.Blockers.Single(static b => b.Plugin.FileName == "NotInData.esp").Kind.ShouldBe(MasterClosureFailureKind.TargetPluginMissing);
        plan.Blockers.ShouldAllBe(static b => !string.IsNullOrWhiteSpace(b.Reason));
    }

    [Fact]
    public void Sort_HandlesEmptyQueueCleanly()
    {
        var dataDir = _harness.CreateDir("EmptyQueue", "Data");
        SyntheticPluginBuilder.WritePlugin(dataDir, "Skyrim.esm", flags: SyntheticPluginBuilder.EsmFlag);

        var loadOrder = _harness.LoadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = dataDir
        });

        var plan = _harness.QueueSorter.Sort(loadOrder, Array.Empty<PluginKey>());

        plan.HasBlockers.ShouldBeFalse();
        plan.IsReordered.ShouldBeFalse();
        plan.DuplicateEntriesRemoved.ShouldBe(0);
        plan.SelectionOrder.ShouldBeEmpty();
        plan.ExecutionOrder.ShouldBeEmpty();
        plan.Blockers.ShouldBeEmpty();
    }

    [Fact]
    public void Sort_ReportsBothBlockersAndReorderingForDeepChainMixedWithBrokenPlugin()
    {
        var dataDir = _harness.CreateDir("MixedChain", "Data");
        SyntheticPluginBuilder.WritePlugin(dataDir, "Skyrim.esm", flags: SyntheticPluginBuilder.EsmFlag);
        SyntheticPluginBuilder.WritePlugin(dataDir, "A.esm", flags: SyntheticPluginBuilder.EsmFlag, masters: ["Skyrim.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "B.esm", flags: SyntheticPluginBuilder.EsmFlag, masters: ["A.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "C.esp", masters: ["B.esm"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "D.esp", masters: ["C.esp"]);
        SyntheticPluginBuilder.WritePlugin(dataDir, "Broken.esp", masters: ["MissingBase.esm"]);

        var loadOrder = _harness.LoadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = dataDir
        });

        var plan = _harness.QueueSorter.Sort(
            loadOrder,
            [
                PluginKey.Parse("D.esp"),
                PluginKey.Parse("Broken.esp"),
                PluginKey.Parse("C.esp"),
                PluginKey.Parse("B.esm"),
                PluginKey.Parse("A.esm")
            ]);

        plan.HasBlockers.ShouldBeTrue();
        plan.IsReordered.ShouldBeTrue();
        plan.Blockers.Select(static b => b.Plugin.FileName).ShouldBe(["Broken.esp"]);
        plan.ExecutionOrder.Select(static e => e.Plugin.FileName).ShouldBe(["A.esm", "B.esm", "C.esp", "D.esp"]);

        plan.ExecutionOrder[0].QueuedDependents.Select(static p => p.FileName).ShouldBe(["B.esm", "C.esp", "D.esp"]);
        plan.ExecutionOrder[3].QueuedPrerequisites.Select(static p => p.FileName).ShouldBe(["A.esm", "B.esm", "C.esp"]);

        Should.Throw<ArgumentException>(() => _harness.QueueSorter.Sort(loadOrder, [PluginKey.Null]));
    }
}
