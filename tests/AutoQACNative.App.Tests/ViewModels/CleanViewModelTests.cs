using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Settings;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class CleanViewModelTests : IDisposable
{
    private readonly string _sandboxRoot;

    public CleanViewModelTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"CleanVM_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private static ResolvedLoadOrderEntry MakeEntry(
        string fileName,
        int index,
        PluginActivationState state = PluginActivationState.Active,
        params string[] declaredMasters)
    {
        var key = PluginKey.Parse(fileName);
        var path = $@"C:\Games\SkyrimSE\Data\{key.FileName}";
        var masters = declaredMasters.Select(PluginKey.Parse).ToArray();
        var header = new PluginHeaderInfo(
            Plugin: key,
            FilePath: path,
            RawFlags: key.Type == PluginType.Master ? 0x0000_0001u : 0u,
            HasEsmFlag: key.Type == PluginType.Master,
            HasEslFlag: key.Type == PluginType.Light,
            IsLocalized: false,
            HeaderVersion: 1.7f,
            FormVersion: 44,
            DeclaredMasters: masters,
            LastWriteTimeUtc: DateTimeOffset.UtcNow);

        return new ResolvedLoadOrderEntry(
            Plugin: key,
            FilePath: path,
            GlobalLoadOrderIndex: index,
            Header: header,
            ActivationState: state,
            OfficialIndex: state == PluginActivationState.ImplicitOfficial ? index : null,
            CreationClubIndex: state == PluginActivationState.ImplicitCreationClub ? index : null,
            PluginsTxtIndex: state is PluginActivationState.Active or PluginActivationState.Inactive ? index : null);
    }

    private static ILoadOrderResolver CreateResolver(
        ResolvedLoadOrder loadOrder,
        Dictionary<PluginKey, TransitiveMasterClosure> closures)
    {
        var resolver = Substitute.For<ILoadOrderResolver>();
        resolver.Resolve(Arg.Any<LoadOrderResolutionRequest>()).Returns(loadOrder);
        resolver.ResolveTransitiveMasters(loadOrder, Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var key = call.ArgAt<PluginKey>(1);
                if (closures.TryGetValue(key, out var closure))
                {
                    return closure;
                }

                if (loadOrder.TryGetPlugin(key, out var entry))
                {
                    return TransitiveMasterClosure.Success(key, Array.Empty<ResolvedLoadOrderEntry>(), [entry]);
                }

                return TransitiveMasterClosure.TargetMissing(key, loadOrder.DataDirectory);
            });
        return resolver;
    }

    private static SkipListEvaluation MakeSkipEval(
        TargetGame game,
        PluginKey plugin,
        SkipListDecision decision,
        string? reason = null,
        BundledSkipRule? bundled = null,
        UserSkipRule? userSkip = null,
        UserAllowOverride? allow = null)
        => new()
        {
            TargetGame = game,
            Plugin = plugin,
            Decision = decision,
            Reason = reason,
            MatchedBundledRule = bundled,
            MatchedUserSkipRule = userSkip,
            MatchedAllowOverride = allow
        };

    [Fact]
    public async Task LoadQueueAsync_PopulatesPlugins_FailsOpenWithoutLoot_AndTracksFiltersAndSearch()
    {
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var dawnguard = MakeEntry("Dawnguard.esm", 1, PluginActivationState.ImplicitOfficial, "Skyrim.esm");
        var ussep = MakeEntry("Unofficial Skyrim Special Edition Patch.esp", 2, PluginActivationState.Active, "Skyrim.esm", "Dawnguard.esm");
        var broken = MakeEntry("BrokenMod.esp", 3, PluginActivationState.Inactive, "Skyrim.esm", "MissingMaster.esm");
        var unreadable = new UnreadablePluginDiagnostic(
            PluginKey.Parse("CorruptHeader.esp"),
            @"C:\Games\SkyrimSE\Data\CorruptHeader.esp",
            "Truncated TES4 header.");

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            creationClubFilePath: null,
            pluginsTxtPath: null,
            plugins: [skyrim, dawnguard, ussep, broken],
            unreadablePlugins: [unreadable]);

        var closures = new Dictionary<PluginKey, TransitiveMasterClosure>
        {
            [skyrim.Plugin] = TransitiveMasterClosure.Success(skyrim.Plugin, [], [skyrim]),
            [dawnguard.Plugin] = TransitiveMasterClosure.Success(dawnguard.Plugin, [skyrim], [skyrim, dawnguard]),
            [ussep.Plugin] = TransitiveMasterClosure.Success(ussep.Plugin, [skyrim, dawnguard], [skyrim, dawnguard, ussep]),
            [broken.Plugin] = TransitiveMasterClosure.DependencyFailure(
                broken.Plugin,
                [new MissingMasterDiagnostic(broken.Plugin, PluginKey.Parse("MissingMaster.esm"), IsDirect: true)],
                [],
                [],
                "Missing required Master: MissingMaster.esm")
        };

        var resolver = CreateResolver(loadOrder, closures);
        var sorter = new CleaningQueueSorter(resolver);
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skyrim.Plugin, SkipListDecision.HardBlockedMaster, SkipListEvaluation.HardBlockedMasterReason));
        skipList.Evaluate(TargetGame.SkyrimSE, dawnguard.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, dawnguard.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, ussep.Plugin)
            .Returns(MakeSkipEval(
                TargetGame.SkyrimSE,
                ussep.Plugin,
                SkipListDecision.SkippedByBundledRule,
                "Maintained clean by USSEP authors.",
                bundled: new BundledSkipRule("bundled:ussep", TargetGame.SkyrimSE, ussep.Plugin, "Maintained clean by USSEP authors.")));
        skipList.Evaluate(TargetGame.SkyrimSE, broken.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, broken.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, unreadable.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, unreadable.Plugin, SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, sorter, skipList, lootMetadataService: null);

        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", lootSnapshot: null, cancellationToken: TestContext.Current.CancellationToken);

        sut.HasContent.ShouldBeTrue();
        sut.ShowEmptyState.ShouldBeFalse();
        sut.AllPlugins.Count.ShouldBe(5);
        sut.VisiblePlugins.Count.ShouldBe(5);
        sut.AllPluginCount.ShouldBe(5);
        sut.SkipListCount.ShouldBe(2); // Skyrim.esm (Hard-Blocked) + USSEP (Bundled Skip)
        sut.IssuesCount.ShouldBe(2); // BrokenMod.esp (missing master) + CorruptHeader.esp (unreadable header)

        var skyrimRow = sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin);
        skyrimRow.IsHardBlocked.ShouldBeTrue();
        skyrimRow.CanToggleQueue.ShouldBeFalse();
        skyrimRow.IsSubduedRow.ShouldBeFalse();
        skyrimRow.LootStatus.ShouldBe(LootCleaningStatus.Unknown);
        skyrimRow.LootUnknownReason.ShouldBe(LootUnknownReason.MetadataUnavailable);

        // Guarded checkbox rejects Hard-Blocked and non-overridden Skip List rows.
        skyrimRow.IsQueued = true;
        skyrimRow.IsQueued.ShouldBeFalse();

        var ussepRow = sut.AllPlugins.Single(r => r.Plugin == ussep.Plugin);
        ussepRow.IsSkipListBlocked.ShouldBeTrue();
        ussepRow.IsSubduedRow.ShouldBeTrue();
        ussepRow.CanToggleQueue.ShouldBeFalse();
        ussepRow.IsQueued = true;
        ussepRow.IsQueued.ShouldBeFalse();

        var dawnguardRow = sut.AllPlugins.Single(r => r.Plugin == dawnguard.Plugin);
        dawnguardRow.CanToggleQueue.ShouldBeTrue();
        dawnguardRow.IsQueued = true;
        dawnguardRow.IsQueued.ShouldBeTrue();
        sut.QueuedPluginCount.ShouldBe(1);

        // Filter chips work both via SelectedFilterKind and legacy SelectedFilter string.
        sut.SelectedFilter = "Queued";
        sut.SelectedFilterKind.ShouldBe(CleanQueueFilterKind.Queued);
        sut.VisiblePlugins.Select(r => r.FileName).ShouldBe(["Dawnguard.esm"]);

        sut.SetFilterCommand.Execute(CleanQueueFilterKind.SkipList);
        sut.SelectedFilter.ShouldBe("Skip List");
        sut.VisiblePlugins.Select(r => r.FileName).ShouldBe(["Skyrim.esm", "Unofficial Skyrim Special Edition Patch.esp"]);

        sut.SetFilterCommand.Execute(CleanQueueFilterKind.Issues);
        sut.VisiblePlugins.Select(r => r.FileName).ShouldBe(["BrokenMod.esp", "CorruptHeader.esp"]);

        // Search query filters case-insensitively across filename and protection label.
        sut.SetFilterCommand.Execute(CleanQueueFilterKind.All);
        sut.SearchQuery = "hard-blocked";
        sut.VisiblePlugins.Select(r => r.FileName).ShouldBe(["Skyrim.esm"]);

        sut.SearchQuery = "dawnguard";
        sut.VisiblePlugins.Select(r => r.FileName).ShouldBe(["Dawnguard.esm"]);

        sut.ClearSearch();
        sut.VisiblePlugins.Count.ShouldBe(5);
    }

    [Fact]
    public async Task SelectLootDirtyPluginsCommand_AutoExcludesHardBlockedSkipListAndNavOnly_RetainsMixedNav_AndAnnouncesPolite()
    {
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var dawnguard = MakeEntry("Dawnguard.esm", 1, PluginActivationState.ImplicitOfficial, "Skyrim.esm");
        var navOnly = MakeEntry("NavOnlyMod.esp", 2, PluginActivationState.Active, "Skyrim.esm");
        var skippedDirty = MakeEntry("UserSkippedDirty.esp", 3, PluginActivationState.Active, "Skyrim.esm");
        var cleanMod = MakeEntry("CleanMod.esp", 4, PluginActivationState.Active, "Skyrim.esm");

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [skyrim, dawnguard, navOnly, skippedDirty, cleanMod],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var sorter = new CleaningQueueSorter(resolver);

        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skyrim.Plugin, SkipListDecision.HardBlockedMaster, SkipListEvaluation.HardBlockedMasterReason));
        skipList.Evaluate(TargetGame.SkyrimSE, dawnguard.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, dawnguard.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, navOnly.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, navOnly.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, skippedDirty.Plugin)
            .Returns(MakeSkipEval(
                TargetGame.SkyrimSE,
                skippedDirty.Plugin,
                SkipListDecision.SkippedByUserRule,
                "User excluded",
                userSkip: new UserSkipRule("UserSkippedDirty.esp", SkipRuleMatchKind.Exact, "User excluded")));
        skipList.Evaluate(TargetGame.SkyrimSE, cleanMod.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, cleanMod.Plugin, SkipListDecision.Cleanable));

        var skyrimEval = new PluginLootEvaluation
        {
            Plugin = skyrim.Plugin,
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = 0x11111111,
            MatchedDirtyEntry = new LootDirtyEntry(0x11111111, 5, 1, 0, "SSEEdit 4.0.4")
        };
        var dawnguardEval = new PluginLootEvaluation
        {
            Plugin = dawnguard.Plugin,
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = 0x22222222,
            MatchedDirtyEntry = new LootDirtyEntry(0x22222222, 619, 82, 57, "SSEEdit 4.0.4", "Official DLC")
        };
        var navOnlyEval = new PluginLootEvaluation
        {
            Plugin = navOnly.Plugin,
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = 0x33333333,
            MatchedDirtyEntry = new LootDirtyEntry(0x33333333, 0, 0, 3, "SSEEdit 4.0.4")
        };
        var skippedDirtyEval = new PluginLootEvaluation
        {
            Plugin = skippedDirty.Plugin,
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = 0x44444444,
            MatchedDirtyEntry = new LootDirtyEntry(0x44444444, 12, 0, 0, "SSEEdit 4.0.4")
        };
        var cleanModEval = new PluginLootEvaluation
        {
            Plugin = cleanMod.Plugin,
            Status = LootCleaningStatus.KnownClean,
            ComputedCrc32 = 0x55555555,
            MatchedCleanEntry = new LootCleanEntry(0x55555555, "SSEEdit 4.0.4")
        };

        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.EvaluatePluginsAsync(
                snapshot,
                Arg.Any<IReadOnlyList<(PluginKey Plugin, string FilePath)>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
                [skyrimEval, dawnguardEval, navOnlyEval, skippedDirtyEval, cleanModEval]));

        lootService.SelectLootDirtyPlugins(TargetGame.SkyrimSE, Arg.Any<IReadOnlyList<PluginLootEvaluation>>())
            .Returns(new SelectLootDirtyResult(
                SelectedPlugins:
                [
                    new LootDirtySelectedPlugin(dawnguard.Plugin, dawnguardEval, HasDeletedNavmeshWarning: true)
                ],
                ExcludedPlugins:
                [
                    new LootDirtySelectionExclusion(skyrim.Plugin, LootDirtySelectionExclusionReason.HardBlockedMaster, SkipListEvaluation.HardBlockedMasterReason, skyrimEval),
                    new LootDirtySelectionExclusion(skippedDirty.Plugin, LootDirtySelectionExclusionReason.SkipListExcluded, "User excluded", skippedDirtyEval),
                    new LootDirtySelectionExclusion(navOnly.Plugin, LootDirtySelectionExclusionReason.NavOnlyManualFixRequired, SelectLootDirtyResult.NavOnlyExclusionMessage, navOnlyEval)
                ]));

        var uia = new UiaAnnouncementService();
        var sut = new CleanViewModel(resolver, sorter, skipList, lootService, uiaAnnouncementService: uia);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", lootSnapshot: snapshot, cancellationToken: TestContext.Current.CancellationToken);

        sut.LootDirtyCount.ShouldBe(4);
        sut.SelectLootDirtyPluginsCommand.CanExecute(null).ShouldBeTrue();
        sut.SelectLootDirtyPluginsCommand.Execute(null);

        sut.QueuedPluginCount.ShouldBe(1);
        sut.AllPlugins.Single(r => r.Plugin == dawnguard.Plugin).IsQueued.ShouldBeTrue();
        sut.AllPlugins.Single(r => r.Plugin == dawnguard.Plugin).HasDeletedNavmeshWarning.ShouldBeTrue();
        sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin).IsQueued.ShouldBeFalse();
        sut.AllPlugins.Single(r => r.Plugin == skippedDirty.Plugin).IsQueued.ShouldBeFalse();
        sut.AllPlugins.Single(r => r.Plugin == navOnly.Plugin).IsQueued.ShouldBeFalse();
        sut.AllPlugins.Single(r => r.Plugin == navOnly.Plugin).IsNavOnly.ShouldBeTrue();
        sut.AllPlugins.Single(r => r.Plugin == navOnly.Plugin).LootAdvisoryNote.ShouldBe(SelectLootDirtyResult.NavOnlyExclusionMessage);
        sut.AllPlugins.Single(r => r.Plugin == cleanMod.Plugin).IsQueued.ShouldBeFalse();

        sut.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        sut.StatusMessage!.ShouldContain("1");
        sut.StatusMessage.ShouldContain("3");
        uia.CurrentPoliteText.ShouldContain("1");
        uia.CurrentPoliteText.ShouldContain("excluded");
    }

    [Fact]
    public async Task ToggleQueueSelectionForRows_SkipsProtectedRows_AndEmitsPoliteAnnouncementWithSkippedCount()
    {
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var skipped = MakeEntry("Skipped.esp", 1);
        var modA = MakeEntry("ModA.esp", 2);
        var modB = MakeEntry("ModB.esp", 3);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [skyrim, skipped, modA, modB],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skyrim.Plugin, SkipListDecision.HardBlockedMaster));
        skipList.Evaluate(TargetGame.SkyrimSE, skipped.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skipped.Plugin, SkipListDecision.SkippedByBundledRule));
        skipList.Evaluate(TargetGame.SkyrimSE, modA.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, modA.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, modB.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, modB.Plugin, SkipListDecision.Cleanable));

        var uia = new UiaAnnouncementService();
        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList, uiaAnnouncementService: uia);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: TestContext.Current.CancellationToken);

        var result = sut.ToggleQueueSelectionForRows(sut.AllPlugins.ToArray());

        result.ToggledCount.ShouldBe(2);
        result.SkippedProtectedCount.ShouldBe(2);
        result.NewQueuedState.ShouldBeTrue();
        sut.QueuedPluginCount.ShouldBe(2);
        sut.AllPlugins.Single(r => r.Plugin == modA.Plugin).IsQueued.ShouldBeTrue();
        sut.AllPlugins.Single(r => r.Plugin == modB.Plugin).IsQueued.ShouldBeTrue();
        sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin).IsQueued.ShouldBeFalse();
        sut.AllPlugins.Single(r => r.Plugin == skipped.Plugin).IsQueued.ShouldBeFalse();

        uia.CurrentPoliteText.ShouldContain("Skipped 2");

        // Toggling again when all eligible rows are already queued unqueues them.
        var unqueueResult = sut.ToggleQueueSelectionForRows(sut.AllPlugins.ToArray());
        unqueueResult.NewQueuedState.ShouldBeFalse();
        unqueueResult.ToggledCount.ShouldBe(2);
        unqueueResult.SkippedProtectedCount.ShouldBe(2);
        sut.QueuedPluginCount.ShouldBe(0);
    }

    [Fact]
    public async Task TopologicalOrderPreview_AppearsWhenQueuedMasterRunsAheadOfDependent_AndTracksMissingMasters()
    {
        var master = MakeEntry("BaseMod.esm", 0);
        var dependent = MakeEntry("DependentPatch.esp", 1, PluginActivationState.Active, "BaseMod.esm");
        var broken = MakeEntry("BrokenAddon.esp", 2, PluginActivationState.Active, "Absent.esm");

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [master, dependent, broken],
            []);

        var closures = new Dictionary<PluginKey, TransitiveMasterClosure>
        {
            [master.Plugin] = TransitiveMasterClosure.Success(master.Plugin, [], [master]),
            [dependent.Plugin] = TransitiveMasterClosure.Success(dependent.Plugin, [master], [master, dependent]),
            [broken.Plugin] = TransitiveMasterClosure.DependencyFailure(
                broken.Plugin,
                [new MissingMasterDiagnostic(broken.Plugin, PluginKey.Parse("Absent.esm"), IsDirect: true)],
                [],
                [],
                "Missing required Master: Absent.esm")
        };

        var resolver = CreateResolver(loadOrder, closures);
        var sorter = new CleaningQueueSorter(resolver);
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => MakeSkipEval(TargetGame.SkyrimSE, call.ArgAt<PluginKey>(1), SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, sorter, skipList);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: TestContext.Current.CancellationToken);

        var masterRow = sut.AllPlugins.Single(r => r.Plugin == master.Plugin);
        var dependentRow = sut.AllPlugins.Single(r => r.Plugin == dependent.Plugin);
        var brokenRow = sut.AllPlugins.Single(r => r.Plugin == broken.Plugin);

        // User queues dependent first, then its Master -> sorter reorders Master ahead of dependent.
        dependentRow.IsQueued = true;
        sut.ShowTopologicalOrderPreview.ShouldBeFalse();

        masterRow.IsQueued = true;
        sut.ShowTopologicalOrderPreview.ShouldBeTrue();
        sut.PlannedExecutionOrder.ShouldBe([master.Plugin, dependent.Plugin]);
        sut.TopologicalOrderSummary.ShouldContain("BaseMod.esm");
        sut.TopologicalOrderSummary.ShouldContain("DependentPatch.esp");

        // Queueing a plugin with a missing Master surfaces it in QueuedMissingMasterDiagnostics.
        brokenRow.IsQueued = true;
        sut.QueuedMissingMasterDiagnostics.ShouldContain("BrokenAddon.esp");

        // Unqueueing the broken plugin clears its missing-Master diagnostic.
        brokenRow.IsQueued = false;
        sut.QueuedMissingMasterDiagnostics.ShouldBeEmpty();
    }

    [Fact]
    public async Task SinglePluginQuickActions_RaiseEventWithoutMutatingMultiPluginCheckboxes_AndEnforceGuards()
    {
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var skipped = MakeEntry("Skipped.esp", 1);
        var modA = MakeEntry("ModA.esp", 2);
        var modB = MakeEntry("ModB.esp", 3);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [skyrim, skipped, modA, modB],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skyrim.Plugin, SkipListDecision.HardBlockedMaster));
        skipList.Evaluate(TargetGame.SkyrimSE, skipped.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, skipped.Plugin, SkipListDecision.SkippedByUserRule));
        skipList.Evaluate(TargetGame.SkyrimSE, modA.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, modA.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, modB.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, modB.Plugin, SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: TestContext.Current.CancellationToken);

        var skyrimRow = sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin);
        var skippedRow = sut.AllPlugins.Single(r => r.Plugin == skipped.Plugin);
        var modARow = sut.AllPlugins.Single(r => r.Plugin == modA.Plugin);
        var modBRow = sut.AllPlugins.Single(r => r.Plugin == modB.Plugin);

        // User already queued ModA for multi-Plugin batch cleaning.
        modARow.IsQueued = true;
        sut.QueuedPluginCount.ShouldBe(1);

        var requests = new List<SinglePluginRunRequestedEventArgs>();
        sut.SinglePluginRunRequested += (_, args) => requests.Add(args);

        // Hard-Blocked and non-overridden Skip List rows cannot run quick actions.
        sut.DryRunPluginCommand.CanExecute(skyrimRow).ShouldBeFalse();
        sut.CleanPluginCommand.CanExecute(skyrimRow).ShouldBeFalse();
        sut.DryRunPluginCommand.CanExecute(skippedRow).ShouldBeFalse();
        sut.CleanPluginCommand.CanExecute(skippedRow).ShouldBeFalse();

        // Explicit row quick Dry Run on ModB does NOT touch ModA's checkbox or queue ModB.
        sut.DryRunPluginCommand.CanExecute(modBRow).ShouldBeTrue();
        sut.DryRunPluginCommand.Execute(modBRow);

        requests.Count.ShouldBe(1);
        requests[0].Plugin.ShouldBe(modB.Plugin);
        requests[0].Mode.ShouldBe(CleaningMode.DryRun);
        modARow.IsQueued.ShouldBeTrue();
        modBRow.IsQueued.ShouldBeFalse();
        sut.QueuedPluginCount.ShouldBe(1);

        // Defaulting to SelectedPlugin when command parameter is null.
        sut.SelectedPlugin = modBRow;
        sut.CleanPluginCommand.CanExecute(null).ShouldBeTrue();
        sut.CleanPluginCommand.Execute(null);

        requests.Count.ShouldBe(2);
        requests[1].Plugin.ShouldBe(modB.Plugin);
        requests[1].Mode.ShouldBe(CleaningMode.LiveClean);
        modARow.IsQueued.ShouldBeTrue();
        modBRow.IsQueued.ShouldBeFalse();

        // Active run blocks quick actions.
        sut.UpdateRunState(isRunActive: true);
        sut.DryRunPluginCommand.CanExecute(modBRow).ShouldBeFalse();
        sut.CleanPluginCommand.CanExecute(modBRow).ShouldBeFalse();
    }

    [Fact]
    public async Task PluginInspector_DisplaysMastersLootVariantsAndPrecedence_AndHandlesOverrideAndRestore()
    {
        var ct = TestContext.Current.CancellationToken;
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var bundled = MakeEntry("DLCworkshop01.esm", 1, PluginActivationState.ImplicitOfficial, "Skyrim.esm", "MissingDep.esm");
        var cyclic = MakeEntry("CyclicA.esp", 2, PluginActivationState.Active, "Skyrim.esm", "CyclicB.esp");
        var cleanPlugin = MakeEntry("VerifiedClean.esp", 3, PluginActivationState.Active, "Skyrim.esm");
        var unknownCrcPlugin = MakeEntry("Downgraded.esp", 4, PluginActivationState.Active, "Skyrim.esm");

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [skyrim, bundled, cyclic, cleanPlugin, unknownCrcPlugin],
            []);

        var closures = new Dictionary<PluginKey, TransitiveMasterClosure>
        {
            [skyrim.Plugin] = TransitiveMasterClosure.Success(skyrim.Plugin, [], [skyrim]),
            [bundled.Plugin] = TransitiveMasterClosure.DependencyFailure(
                bundled.Plugin,
                [new MissingMasterDiagnostic(bundled.Plugin, PluginKey.Parse("MissingDep.esm"), IsDirect: true)],
                [],
                [],
                "Missing required Master: MissingDep.esm"),
            [cyclic.Plugin] = TransitiveMasterClosure.DependencyFailure(
                cyclic.Plugin,
                [],
                [],
                [new DependencyCycleDiagnostic([cyclic.Plugin, PluginKey.Parse("CyclicB.esp"), cyclic.Plugin])],
                "Circular dependency detected: CyclicA.esp -> CyclicB.esp -> CyclicA.esp"),
            [cleanPlugin.Plugin] = TransitiveMasterClosure.Success(cleanPlugin.Plugin, [skyrim], [skyrim, cleanPlugin]),
            [unknownCrcPlugin.Plugin] = TransitiveMasterClosure.Success(unknownCrcPlugin.Plugin, [skyrim], [skyrim, unknownCrcPlugin])
        };

        var resolver = CreateResolver(loadOrder, closures);
        var overrideActive = false;
        var bundledRule = new BundledSkipRule("bundled:dlc", TargetGame.SkyrimSE, bundled.Plugin, "Official DLC excluded by default.");

        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(_ => MakeSkipEval(TargetGame.SkyrimSE, skyrim.Plugin, SkipListDecision.HardBlockedMaster, SkipListEvaluation.HardBlockedMasterReason));
        skipList.Evaluate(TargetGame.SkyrimSE, bundled.Plugin)
            .Returns(_ => overrideActive
                ? MakeSkipEval(
                    TargetGame.SkyrimSE,
                    bundled.Plugin,
                    SkipListDecision.AllowedByUserOverride,
                    "Overridden from Clean view",
                    bundled: bundledRule,
                    allow: new UserAllowOverride(bundled.Plugin, "Overridden from Clean view"))
                : MakeSkipEval(
                    TargetGame.SkyrimSE,
                    bundled.Plugin,
                    SkipListDecision.SkippedByBundledRule,
                    bundledRule.Reason,
                    bundled: bundledRule));
        skipList.Evaluate(TargetGame.SkyrimSE, cyclic.Plugin)
            .Returns(_ => MakeSkipEval(TargetGame.SkyrimSE, cyclic.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, cleanPlugin.Plugin)
            .Returns(_ => MakeSkipEval(TargetGame.SkyrimSE, cleanPlugin.Plugin, SkipListDecision.Cleanable));
        skipList.Evaluate(TargetGame.SkyrimSE, unknownCrcPlugin.Plugin)
            .Returns(_ => MakeSkipEval(TargetGame.SkyrimSE, unknownCrcPlugin.Plugin, SkipListDecision.Cleanable));

        skipList.AddAllowOverrideAsync(TargetGame.SkyrimSE, bundled.Plugin, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                overrideActive = true;
                return Task.FromResult(new UserAllowOverride(bundled.Plugin, call.ArgAt<string?>(2)));
            });
        skipList.RemoveAllowOverrideAsync(TargetGame.SkyrimSE, bundled.Plugin, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                overrideActive = false;
                return Task.FromResult(true);
            });

        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.EvaluatePluginsAsync(snapshot, Arg.Any<IReadOnlyList<(PluginKey, string)>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation { Plugin = skyrim.Plugin, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot },
                new PluginLootEvaluation
                {
                    Plugin = bundled.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0xDEADBEEF,
                    MatchedDirtyEntry = new LootDirtyEntry(0xDEADBEEF, 14, 2, 1, "FO4Edit 4.0.4", "Contains dirty edits.")
                },
                new PluginLootEvaluation { Plugin = cyclic.Plugin, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot },
                new PluginLootEvaluation
                {
                    Plugin = cleanPlugin.Plugin,
                    Status = LootCleaningStatus.KnownClean,
                    ComputedCrc32 = 0xCAFEBABE,
                    MatchedCleanEntry = new LootCleanEntry(0xCAFEBABE, "SSEEdit 4.0.4")
                },
                new PluginLootEvaluation
                {
                    Plugin = unknownCrcPlugin.Plugin,
                    Status = LootCleaningStatus.Unknown,
                    UnknownReason = LootUnknownReason.UnrecognizedCrc,
                    ComputedCrc32 = 0x12345678,
                    HasOtherVersionEntries = true
                }
            ]));

        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList, lootService);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", lootSnapshot: snapshot, cancellationToken: ct);

        // Hard-Blocked Master: Inspector NEVER allows Skip List override.
        var skyrimRow = sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin);
        sut.SelectedPlugin = skyrimRow;
        sut.Inspector.HasSelection.ShouldBeTrue();
        sut.Inspector.IsHardBlocked.ShouldBeTrue();
        sut.Inspector.CanRequestSkipListOverride.ShouldBeFalse();
        sut.Inspector.RequestOverrideCommand.CanExecute(null).ShouldBeFalse();
        sut.Inspector.LootStatusHeadline.ShouldBe("Unknown (not in LOOT)");
        sut.Inspector.ProtectionPrecedenceNote.ShouldContain("Hard-Blocked Master");

        // Unrecognized CRC vs KnownClean vs Cyclic Master flags.
        sut.SelectedPlugin = sut.AllPlugins.Single(r => r.Plugin == unknownCrcPlugin.Plugin);
        sut.Inspector.LootStatusHeadline.ShouldBe("Unknown (unrecognized CRC — LOOT lists other versions)");
        sut.Inspector.Crc32Hex.ShouldBe("0x12345678");

        sut.SelectedPlugin = sut.AllPlugins.Single(r => r.Plugin == cleanPlugin.Plugin);
        sut.Inspector.LootStatusHeadline.ShouldBe("LOOT: Clean");
        sut.Inspector.LootUtil.ShouldBe("SSEEdit 4.0.4");

        sut.SelectedPlugin = sut.AllPlugins.Single(r => r.Plugin == cyclic.Plugin);
        sut.Inspector.HasMasterIssues.ShouldBeTrue();
        sut.Inspector.Masters.ShouldContain(m => m.FileName == "CyclicB.esp" && m.IsInCycle);

        // Bundled Skip List row: inspect LOOT dirty details, missing master flag, and confirmation-gated override.
        var bundledRow = sut.AllPlugins.Single(r => r.Plugin == bundled.Plugin);
        sut.SelectedPlugin = bundledRow;
        sut.Inspector.Masters.ShouldContain(m => m.FileName == "Skyrim.esm" && !m.HasIssue);
        sut.Inspector.Masters.ShouldContain(m => m.FileName == "MissingDep.esm" && m.IsMissing);
        sut.Inspector.ShowLootDirtyCounts.ShouldBeTrue();
        sut.Inspector.LootItmCount.ShouldBe(14u);
        sut.Inspector.LootUdrCount.ShouldBe(2u);
        sut.Inspector.LootNavCount.ShouldBe(1u);
        sut.Inspector.HasDeletedNavmeshWarning.ShouldBeTrue();
        sut.Inspector.LootUtil.ShouldBe("FO4Edit 4.0.4");
        sut.Inspector.LootDetail.ShouldBe("Contains dirty edits.");
        sut.Inspector.Crc32Hex.ShouldBe("0xDEADBEEF");
        sut.Inspector.CanRequestSkipListOverride.ShouldBeTrue();
        sut.Inspector.IsOverrideActive.ShouldBeFalse();

        // RequestOverride raises confirmation event WITHOUT persisting immediately.
        SkipListOverrideConfirmationRequestedEventArgs? confirmationArgs = null;
        sut.SkipListOverrideConfirmationRequested += (_, args) => confirmationArgs = args;

        sut.Inspector.RequestOverrideCommand.Execute(null);
        confirmationArgs.ShouldNotBeNull();
        confirmationArgs!.Plugin.ShouldBe(bundled.Plugin);
        confirmationArgs.RuleRationale.ShouldContain("Official DLC");
        await skipList.DidNotReceive().AddAllowOverrideAsync(Arg.Any<TargetGame>(), Arg.Any<PluginKey>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        // Confirming persists allow override and makes row queueable.
        var confirmed = await sut.ConfirmAllowOverrideAsync(bundledRow, cancellationToken: ct);
        confirmed.ShouldBeTrue();
        await skipList.Received(1).AddAllowOverrideAsync(TargetGame.SkyrimSE, bundled.Plugin, Arg.Any<string?>(), ct);

        bundledRow.IsOverrideActive.ShouldBeTrue();
        bundledRow.IsSubduedRow.ShouldBeFalse();
        bundledRow.CanToggleQueue.ShouldBeTrue();
        sut.Inspector.IsOverrideActive.ShouldBeTrue();
        sut.Inspector.CanRequestSkipListOverride.ShouldBeFalse();
        sut.Inspector.CanRestoreDefaultProtection.ShouldBeTrue();

        // User queues the overridden plugin, then clicks one-click Restore default -> reverts and auto-unqueues!
        bundledRow.IsQueued = true;
        sut.QueuedPluginCount.ShouldBe(1);

        await sut.Inspector.RestoreDefaultProtectionCommand.ExecuteAsync(null);
        await skipList.Received(1).RemoveAllowOverrideAsync(TargetGame.SkyrimSE, bundled.Plugin, Arg.Any<CancellationToken>());

        bundledRow.IsOverrideActive.ShouldBeFalse();
        bundledRow.IsSkipListBlocked.ShouldBeTrue();
        bundledRow.IsSubduedRow.ShouldBeTrue();
        bundledRow.IsQueued.ShouldBeFalse();
        sut.QueuedPluginCount.ShouldBe(0);
    }

    [Fact]
    public async Task InspectorPreferences_ClampAndPersistWithoutFeedbackLoopOnApplyUiPreferences()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService();
        var sut = new CleanViewModel(settingsService: settings);

        // ApplyUiPreferences must NEVER trigger SettingsService.UpdateAsync.
        sut.ApplyUiPreferences(new UiPreferences
        {
            InspectorWidth = 420,
            InspectorExpanded = false
        });
        sut.InspectorWidth.ShouldBe(420);
        sut.IsInspectorExpanded.ShouldBeFalse();
        settings.UpdateCallCount.ShouldBe(0);

        // CommitInspectorWidthAsync clamps out-of-range values to [280, 520] and persists.
        await sut.CommitInspectorWidthAsync(999, ct);
        sut.InspectorWidth.ShouldBe(UiPreferences.MaxInspectorWidth);
        settings.Current.Ui.InspectorWidth.ShouldBe(UiPreferences.MaxInspectorWidth);
        settings.UpdateCallCount.ShouldBe(1);

        await sut.CommitInspectorWidthAsync(100, ct);
        sut.InspectorWidth.ShouldBe(UiPreferences.MinInspectorWidth);
        settings.Current.Ui.InspectorWidth.ShouldBe(UiPreferences.MinInspectorWidth);
        settings.UpdateCallCount.ShouldBe(2);

        // ToggleInspectorCommand toggles and persists InspectorExpanded.
        sut.ToggleInspectorCommand.Execute(null);
        sut.IsInspectorExpanded.ShouldBeTrue();
        settings.Current.Ui.InspectorExpanded.ShouldBeTrue();
        settings.UpdateCallCount.ShouldBe(3);

        // Responsive collapse hides Inspector without mutating persisted IsInspectorExpanded.
        sut.ApplyResponsiveInspectorCollapse(true);
        sut.IsInspectorEffectivelyVisible.ShouldBeFalse();
        sut.IsInspectorExpanded.ShouldBeTrue();
        settings.UpdateCallCount.ShouldBe(3);
    }

    [Fact]
    public async Task LiveExecutionLifecycle_UpdatesProgressCommitLockCancellation_AndRetainsInlineStatusesAfterCompletion()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = MakeEntry("ModA.esp", 0);
        var modB = MakeEntry("ModB.esp", 1);
        var modC = MakeEntry("ModC.esp", 2);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [modA, modB, modC],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => MakeSkipEval(TargetGame.SkyrimSE, call.ArgAt<PluginKey>(1), SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);

        var rowA = sut.AllPlugins.Single(r => r.Plugin == modA.Plugin);
        var rowB = sut.AllPlugins.Single(r => r.Plugin == modB.Plugin);
        var rowC = sut.AllPlugins.Single(r => r.Plugin == modC.Plugin);

        rowA.IsQueued = true;
        rowB.IsQueued = true;
        rowC.IsQueued = true;

        var cancelRaised = false;
        sut.CancelRunRequested += (_, _) => cancelRaised = true;

        var runId = Guid.NewGuid();
        sut.BeginRun(CleaningMode.LiveClean, [modA.Plugin, modB.Plugin, modC.Plugin], isSinglePluginQuickRun: false);

        sut.IsRunActive.ShouldBeTrue();
        sut.ExecutionStatus.IsActive.ShouldBeTrue();
        sut.ExecutionStatus.CounterText.ShouldBe("1 / 3");
        rowA.LiveState.ShouldBe(CleaningLiveState.Queued);
        rowB.LiveState.ShouldBe(CleaningLiveState.Queued);
        rowC.LiveState.ShouldBe(CleaningLiveState.Queued);

        // Multi-plugin checkboxes are preserved and locked during an active run.
        rowA.IsQueued = false;
        rowA.IsQueued.ShouldBeTrue();

        // Plugin 1 starts -> LoadingMasters (indeterminate) -> AnalyzingPass 2 -> Committing (non-cancellable) -> Completed.
        sut.ApplyProgressEvent(new PluginStartedProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modA.Plugin,
            PluginIndex = 0,
            CompletedPlugins = 0,
            TotalPlugins = 3,
            OverallProgress = 0.0,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        rowA.LiveState.ShouldBe(CleaningLiveState.Cleaning);
        sut.ExecutionStatus.ActivePluginName.ShouldBe("ModA.esp");

        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modA.Plugin,
            PluginIndex = 0,
            Phase = CleaningPhase.LoadingMasters,
            IsIndeterminate = true,
            CompletedPlugins = 0,
            TotalPlugins = 3,
            OverallProgress = 0.05,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        sut.ExecutionStatus.IsIndeterminate.ShouldBeTrue();

        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modA.Plugin,
            PluginIndex = 0,
            Phase = CleaningPhase.AnalyzingPass,
            PassNumber = 2,
            Processed = 50,
            Total = 100,
            IsIndeterminate = false,
            CompletedPlugins = 0,
            TotalPlugins = 3,
            OverallProgress = 0.2,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        sut.ExecutionStatus.PassNumber.ShouldBe(2);
        sut.ExecutionStatus.PhaseLabel.ShouldContain("Pass 2/3");
        sut.ExecutionStatus.IsIndeterminate.ShouldBeFalse();
        sut.ExecutionStatus.OverallProgress.ShouldBe(0.2);

        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modA.Plugin,
            PluginIndex = 0,
            Phase = CleaningPhase.Committing,
            IsNonCancellable = true,
            CompletedPlugins = 0,
            TotalPlugins = 3,
            OverallProgress = 0.32,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        sut.ExecutionStatus.IsNonCancellable.ShouldBeTrue();
        sut.ExecutionStatus.CancelButtonLabel.ShouldBe("Committing…");
        rowA.LiveState.ShouldBe(CleaningLiveState.Committing);

        var resultA = new PluginCleaningResult
        {
            Plugin = modA.Plugin,
            Status = CleaningStatus.Cleaned,
            ItmCount = 4,
            UdrCount = 1,
            PassesExecuted = 2,
            Warnings = [new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected.")]
        };

        sut.ApplyProgressEvent(new PluginCompletedProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            PluginIndex = 0,
            CompletedPlugins = 1,
            TotalPlugins = 3,
            OverallProgress = 0.34,
            Result = resultA,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        rowA.LiveState.ShouldBe(CleaningLiveState.None);
        rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
        rowA.WarningCount.ShouldBe(1);
        rowA.HasWarnings.ShouldBeTrue();
        rowA.HasIssues.ShouldBeTrue();

        // Plugin 2 starts and user clicks Cancel Run.
        sut.ApplyProgressEvent(new PluginStartedProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modB.Plugin,
            PluginIndex = 1,
            CompletedPlugins = 1,
            TotalPlugins = 3,
            OverallProgress = 0.34,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        sut.ExecutionStatus.CounterText.ShouldBe("2 / 3");
        sut.ExecutionStatus.CancelRunCommand.Execute(null);
        cancelRaised.ShouldBeTrue();

        sut.MarkCancelling();
        sut.ExecutionStatus.IsCancelling.ShouldBeTrue();
        sut.ExecutionStatus.CancelButtonLabel.ShouldBe("Cancelling…");
        sut.ExecutionStatus.CancelRunCommand.CanExecute(null).ShouldBeFalse();

        // CompleteRun with partial cancellation report: ModA=Cleaned, ModB=Cancelled, ModC=NotRun.
        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            WasCancelled = true,
            Results =
            [
                resultA,
                new PluginCleaningResult { Plugin = modB.Plugin, Status = CleaningStatus.Cancelled },
                new PluginCleaningResult { Plugin = modC.Plugin, Status = CleaningStatus.NotRun }
            ]
        };

        sut.CompleteRun(report);

        sut.IsRunActive.ShouldBeFalse();
        sut.ExecutionStatus.IsActive.ShouldBeFalse();
        rowA.LiveState.ShouldBe(CleaningLiveState.None);
        rowB.LiveState.ShouldBe(CleaningLiveState.None);
        rowC.LiveState.ShouldBe(CleaningLiveState.None);

        // Inline statuses remain visible on Clean after switching to Report and returning.
        rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
        rowA.WarningCount.ShouldBe(1);
        rowB.RunStatus.ShouldBe(CleaningStatus.Cancelled);
        rowC.RunStatus.ShouldBe(CleaningStatus.NotRun);

        // Single-Plugin quick run only resets that single plugin's status, leaving other rows untouched.
        sut.BeginRun(CleaningMode.DryRun, [modB.Plugin], isSinglePluginQuickRun: true);
        rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
        rowB.LiveState.ShouldBe(CleaningLiveState.Queued);
        rowB.RunStatus.ShouldBeNull();
        rowC.RunStatus.ShouldBe(CleaningStatus.NotRun);
        sut.QueuedPluginCount.ShouldBe(3);

        sut.CompleteRun(null);
        sut.IsRunActive.ShouldBeFalse();
        rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
    }

    [Fact]
    public async Task CorruptSkipList_FailsClosed_BlocksQuickActionsAndLootDirtyPreset_WithoutCrashingQueueLoad()
    {
        var ct = TestContext.Current.CancellationToken;
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var modA = MakeEntry("ModA.esp", 1);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [skyrim, modA],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var loadError = new SkipListLoadError(@"C:\cfg\skiplist.json", "Invalid JSON syntax");
        var skipList = Substitute.For<ISkipListService>();
        skipList.IsCorrupt.Returns(true);
        skipList.LoadError.Returns(loadError);
        skipList.IsHardBlocked(TargetGame.SkyrimSE, skyrim.Plugin).Returns(true);
        skipList.IsHardBlocked(TargetGame.SkyrimSE, modA.Plugin).Returns(false);
        skipList.Evaluate(Arg.Any<TargetGame>(), Arg.Any<PluginKey>())
            .Returns(_ => throw new SkipListCorruptException(loadError));

        var lootService = Substitute.For<ILootMetadataService>();
        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList, lootService);

        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);

        sut.IsSkipListCorrupt.ShouldBeTrue();
        sut.AllPlugins.Count.ShouldBe(2);
        sut.AllPlugins.Single(r => r.Plugin == skyrim.Plugin).IsHardBlocked.ShouldBeTrue();

        var modARow = sut.AllPlugins.Single(r => r.Plugin == modA.Plugin);
        sut.SelectLootDirtyPluginsCommand.CanExecute(null).ShouldBeFalse();
        sut.DryRunPluginCommand.CanExecute(modARow).ShouldBeFalse();
        sut.CleanPluginCommand.CanExecute(modARow).ShouldBeFalse();
        sut.RequestOverrideCommand.CanExecute(modARow).ShouldBeFalse();
    }

    [Fact]
    public async Task ApplyLootSnapshotAsync_UpdatesRowsInPlaceWithoutClearingCheckboxesOrRunStatus_AndFailsOpenOnError()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = MakeEntry("ModA.esp", 0);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [modA],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, modA.Plugin)
            .Returns(MakeSkipEval(TargetGame.SkyrimSE, modA.Plugin, SkipListDecision.Cleanable));

        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.EvaluatePluginsAsync(snapshot, Arg.Any<IReadOnlyList<(PluginKey, string)>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation
                {
                    Plugin = modA.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0xAABBCCDD,
                    MatchedDirtyEntry = new LootDirtyEntry(0xAABBCCDD, 3, 1, 0, "SSEEdit 4.0.4")
                }
            ]));

        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList, lootService);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", lootSnapshot: null, cancellationToken: ct);

        var rowA = sut.AllPlugins.Single();
        rowA.IsQueued = true;
        rowA.ApplyCleaningResult(new PluginCleaningResult
        {
            Plugin = modA.Plugin,
            Status = CleaningStatus.WouldClean,
            ItmCount = 3,
            UdrCount = 1,
            PassesExecuted = 1
        });
        rowA.LootStatus.ShouldBe(LootCleaningStatus.Unknown);

        // Apply LOOT snapshot in-place -> updates LOOT badge while preserving checkbox and run status.
        await sut.ApplyLootSnapshotAsync(snapshot, ct);
        rowA.LootStatus.ShouldBe(LootCleaningStatus.KnownDirty);
        rowA.IsQueued.ShouldBeTrue();
        rowA.RunStatus.ShouldBe(CleaningStatus.WouldClean);
        sut.LootDirtyCount.ShouldBe(1);

        // If LOOT evaluation throws, CleanViewModel fails open cleanly.
        lootService.EvaluatePluginsAsync(snapshot, Arg.Any<IReadOnlyList<(PluginKey, string)>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<PluginLootEvaluation>>>(_ => throw new IOException("Disk read failure"));

        await sut.ApplyLootSnapshotAsync(snapshot, ct);
        rowA.LootStatus.ShouldBe(LootCleaningStatus.Unknown);
        rowA.LootUnknownReason.ShouldBe(LootUnknownReason.MetadataUnavailable);
        rowA.IsQueued.ShouldBeTrue();
    }

    [Fact]
    public async Task ToggleQueueSelectionForRows_UnderAllFilter_PreservesVisiblePluginsWithoutRebuild_AndTogglesTwiceCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = MakeEntry("ModA.esp", 0);
        var modB = MakeEntry("ModB.esp", 1);
        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [modA, modB],
            []);

        var resolver = CreateResolver(loadOrder, new Dictionary<PluginKey, TransitiveMasterClosure>());
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => MakeSkipEval(TargetGame.SkyrimSE, call.ArgAt<PluginKey>(1), SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, new CleaningQueueSorter(resolver), skipList);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);

        var visibleCollectionChanges = 0;
        sut.VisiblePlugins.CollectionChanged += (_, _) => visibleCollectionChanges++;

        var selectedRows = sut.AllPlugins.ToArray();

        // Under All filter, toggling twice (ON then OFF) must NOT clear/rebuild VisiblePlugins.
        var first = sut.ToggleQueueSelectionForRows(selectedRows);
        first.NewQueuedState.ShouldBeTrue();
        first.ToggledCount.ShouldBe(2);
        visibleCollectionChanges.ShouldBe(0);
        sut.AllPlugins.All(static r => r.IsQueued).ShouldBeTrue();

        var second = sut.ToggleQueueSelectionForRows(selectedRows);
        second.NewQueuedState.ShouldBeFalse();
        second.ToggledCount.ShouldBe(2);
        visibleCollectionChanges.ShouldBe(0);
        sut.AllPlugins.All(static r => !r.IsQueued).ShouldBeTrue();

        // Under Queued filter, toggling DOES rebuild VisiblePlugins so membership stays accurate.
        sut.SetFilterCommand.Execute(CleanQueueFilterKind.Queued);
        visibleCollectionChanges = 0;
        sut.VisiblePlugins.ShouldBeEmpty();

        sut.ToggleQueueSelectionForRows(selectedRows);
        visibleCollectionChanges.ShouldBeGreaterThan(0);
        sut.VisiblePlugins.Count.ShouldBe(2);
    }

    [Fact]
    public async Task TopologicalOrderPreview_AppearsForAlreadyInOrderMasterDependentQueue_WithLiveAndDryRunExplanation()
    {
        var ct = TestContext.Current.CancellationToken;
        var master = MakeEntry("BaseMod.esm", 0);
        var dependent = MakeEntry("DependentPatch.esp", 1, PluginActivationState.Active, "BaseMod.esm");
        var independent = MakeEntry("Standalone.esp", 2, PluginActivationState.Active);

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            null,
            null,
            [master, dependent, independent],
            []);

        var closures = new Dictionary<PluginKey, TransitiveMasterClosure>
        {
            [master.Plugin] = TransitiveMasterClosure.Success(master.Plugin, [], [master]),
            [dependent.Plugin] = TransitiveMasterClosure.Success(dependent.Plugin, [master], [master, dependent]),
            [independent.Plugin] = TransitiveMasterClosure.Success(independent.Plugin, [], [independent])
        };

        var resolver = CreateResolver(loadOrder, closures);
        var sorter = new CleaningQueueSorter(resolver);
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => MakeSkipEval(TargetGame.SkyrimSE, call.ArgAt<PluginKey>(1), SkipListDecision.Cleanable));

        var sut = new CleanViewModel(resolver, sorter, skipList);
        await sut.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);

        var masterRow = sut.AllPlugins.Single(r => r.Plugin == master.Plugin);
        var dependentRow = sut.AllPlugins.Single(r => r.Plugin == dependent.Plugin);
        var independentRow = sut.AllPlugins.Single(r => r.Plugin == independent.Plugin);

        // Two unrelated queued plugins -> preview stays hidden.
        masterRow.IsQueued = true;
        independentRow.IsQueued = true;
        sut.ShowTopologicalOrderPreview.ShouldBeFalse();

        // Top-to-bottom queuing of Master followed by Dependent (IsReordered == false, QueuedDependents.Count > 0)
        // MUST show the topological preview strip and explain live disk/output reload vs Dry Run in-memory chaining.
        independentRow.IsQueued = false;
        dependentRow.IsQueued = true;

        sut.CurrentQueuePlan.ShouldNotBeNull();
        sut.CurrentQueuePlan!.IsReordered.ShouldBeFalse();
        sut.ShowTopologicalOrderPreview.ShouldBeTrue();
        sut.TopologicalOrderSummary.ShouldContain("BaseMod.esm");
        sut.TopologicalOrderSummary.ShouldContain("DependentPatch.esp");
        sut.TopologicalOrderSummary.ShouldContain("live Clean");
        sut.TopologicalOrderSummary.ShouldContain("Dry Run");
    }

    [Fact]
    public void ExecutionStatus_EffectiveIsIndeterminate_HonorsReducedMotion_AndDelegatesFormatting()
    {
        var sut = new CleanViewModel();
        var runId = Guid.NewGuid();
        var plugin = PluginKey.Parse("Dawnguard.esm");

        sut.BeginRun(CleaningMode.DryRun, [plugin]);
        sut.ExecutionStatus.ModeLabel.ShouldBe(AutoQACNative.App.Execution.CleaningRunFormatting.FormatLiveModeLabel(CleaningMode.DryRun));
        sut.ExecutionStatus.CounterText.ShouldBe("1 / 1");

        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = plugin,
            PluginIndex = 0,
            Phase = CleaningPhase.LoadingMasters,
            IsIndeterminate = true,
            CompletedPlugins = 0,
            TotalPlugins = 1,
            OverallProgress = 0.25,
            TimestampUtc = DateTimeOffset.UtcNow
        });

        sut.ExecutionStatus.IsIndeterminate.ShouldBeTrue();
        sut.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeTrue();
        sut.ExecutionStatus.PhaseLabel.ShouldBe(AutoQACNative.App.Execution.CleaningRunFormatting.FormatPhaseLabel(CleaningPhase.LoadingMasters));

        // Enabling Reduced Motion (or High Contrast) suppresses indeterminate animation while keeping deterministic progress & text.
        sut.ApplyReducedMotion(true);
        sut.IsReducedMotionEnabled.ShouldBeTrue();
        sut.ExecutionStatus.IsIndeterminate.ShouldBeTrue();
        sut.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeFalse();
        sut.ExecutionStatus.ProgressPercent.ShouldBe(25.0);
        sut.ExecutionStatus.PhaseLabel.ShouldBe("Loading Masters");

        sut.ApplyReducedMotion(false);
        sut.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeTrue();
    }

    [Fact]
    public void LootAdvisoryNote_PreservesBothDeletedNavmeshWarningAndRequiresManualFixNote()
    {
        var row = new CleanQueuePluginRowViewModel(
            plugin: PluginKey.Parse("ComplexMod.esp"),
            filePath: @"C:\Games\SkyrimSE\Data\ComplexMod.esp",
            loadOrderIndex: 1,
            activationState: PluginActivationState.Active,
            header: null,
            masters: Array.Empty<PluginMasterEntryViewModel>(),
            missingMasters: Array.Empty<MissingMasterDiagnostic>(),
            unreadableMasters: Array.Empty<UnreadableMasterDiagnostic>(),
            dependencyCycles: Array.Empty<DependencyCycleDiagnostic>(),
            dependencyFailureReason: null);

        row.ApplyLootEvaluation(new PluginLootEvaluation
        {
            Plugin = row.Plugin,
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = 0x11223344,
            MatchedDirtyEntry = new LootDirtyEntry(
                Crc32: 0x11223344,
                ItmCount: 5,
                UdrCount: 2,
                NavCount: 3,
                Utility: "SSEEdit 4.0.4",
                Detail: "Requires manual fix",
                RequiresManualFix: true)
        });

        row.HasDeletedNavmeshWarning.ShouldBeTrue();
        row.HasLootAdvisoryNote.ShouldBeTrue();
        row.LootAdvisoryNote.ShouldNotBeNull();
        row.LootAdvisoryNote!.ShouldContain("3 deleted navmeshes");
        row.LootAdvisoryNote!.ShouldContain("manual fixing is required");
    }
}

