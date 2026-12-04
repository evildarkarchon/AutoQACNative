using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.SkipList;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class SkipListViewModelTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _paths;
    private readonly IGameRegistry _gameRegistry;
    private readonly SkipListService _skipListService;
    private readonly IPlatformShellService _platformShell;
    private readonly UiaAnnouncementService _uia;
    private readonly ISkipListInteractionService _interaction;

    public SkipListViewModelTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SkipListVM_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        var cfgDir = Path.Combine(_sandboxRoot, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        _paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        _gameRegistry = CreateSpecGameRegistry();
        _skipListService = new SkipListService(_paths, _gameRegistry);
        _platformShell = Substitute.For<IPlatformShellService>();
        _uia = new UiaAnnouncementService(TimeSpan.Zero);
        _interaction = Substitute.For<ISkipListInteractionService>();
    }

    public void Dispose()
    {
        _uia.Dispose();
        _skipListService.Dispose();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_RendersFourLevelPrecedenceOrder_Counts_ScopeLabels_SearchAndFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Global,
            game: null,
            pattern: "Patch*.esp",
            matchKind: SkipRuleMatchKind.Glob,
            reason: "Custom merge patches",
            cancellationToken: ct);
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.Fallout4,
            pattern: "MyIntentionalItm.esp",
            matchKind: SkipRuleMatchKind.Exact,
            reason: "Author requires ITMs",
            cancellationToken: ct);
        await _skipListService.AddAllowOverrideAsync(
            TargetGame.Fallout4,
            PluginKey.Parse("DLCRobot.esm"),
            reason: "Testing Automatron clean",
            cancellationToken: ct);

        var sut = CreateSut();
        sut.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await sut.LoadAsync(TargetGame.Fallout4, ct);

        sut.IsSkipListCorrupt.ShouldBeFalse();
        sut.HasContent.ShouldBeTrue();
        sut.ShowEmptyState.ShouldBeFalse();

        // Counts reflect all 4 tiers for Fallout 4 (1 Hard-Blocked, 1 Allow Override, 2 User Skip, 7 Bundled).
        sut.HardBlockedMasterCount.ShouldBe(1);
        sut.AllowOverrideCount.ShouldBe(1);
        sut.UserSkipRuleCount.ShouldBe(2);
        sut.BundledRuleCount.ShouldBe(7);
        sut.UserRuleCount.ShouldBe(3);
        sut.AllRules.Count.ShouldBe(11);

        // Strict 4-level precedence order: Tier 1 -> Tier 2 -> Tier 3 -> Tier 4.
        sut.AllRules[0].Tier.ShouldBe(SkipListPrecedenceTier.HardBlockedMaster);
        sut.AllRules[0].BadgeDecision.ShouldBe(SkipListDecision.HardBlockedMaster);
        sut.AllRules[0].Pattern.ShouldBe("Fallout4.esm");
        sut.AllRules[0].CanOverride.ShouldBeFalse();
        sut.AllRules[0].CanRemove.ShouldBeFalse();
        sut.AllRules[0].CanRestoreDefault.ShouldBeFalse();

        sut.AllRules[1].Tier.ShouldBe(SkipListPrecedenceTier.UserAllowOverride);
        sut.AllRules[1].BadgeDecision.ShouldBe(SkipListDecision.AllowedByUserOverride);
        sut.AllRules[1].Pattern.ShouldBe("DLCRobot.esm");
        sut.AllRules[1].CanRestoreDefault.ShouldBeTrue();
        sut.AllRules[1].ScopeLabel.ShouldContain("Fallout 4");
        sut.AllRules[1].EffectNote.ShouldNotBeNullOrWhiteSpace();

        var userSkipRows = sut.AllRules.Where(static r => r.Tier == SkipListPrecedenceTier.UserSkipRule).ToList();
        userSkipRows.Count.ShouldBe(2);
        userSkipRows.ShouldContain(r => r.Pattern == "MyIntentionalItm.esp" && r.Scope == SkipRuleScope.Game && r.MatchKind == SkipRuleMatchKind.Exact && r.CanRemove && r.CanOverride);
        userSkipRows.ShouldContain(r => r.Pattern == "Patch*.esp" && r.Scope == SkipRuleScope.Global && r.ScopeLabel.Contains("Global") && r.MatchKind == SkipRuleMatchKind.Glob && r.CanRemove && !r.CanOverride);

        // Bundled DLCRobot.esm row is flagged as overridden (subdued + Restore default) while other FO4 DLCs can be overridden.
        var bundledRobot = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCRobot.esm");
        bundledRobot.IsOverriddenByUserAllow.ShouldBeTrue();
        bundledRobot.IsSubduedRow.ShouldBeTrue();
        bundledRobot.CanOverride.ShouldBeFalse();
        bundledRobot.CanRestoreDefault.ShouldBeTrue();
        bundledRobot.CanRemove.ShouldBeFalse();

        var bundledCoast = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCCoast.esm");
        bundledCoast.IsOverriddenByUserAllow.ShouldBeFalse();
        bundledCoast.CanOverride.ShouldBeTrue();
        bundledCoast.CanRestoreDefault.ShouldBeFalse();
        bundledCoast.CanRemove.ShouldBeFalse();

        // Filter chips narrow VisibleRules accurately.
        sut.SetFilterCommand.Execute(SkipListFilterKind.Overrides);
        sut.VisibleRules.Select(static r => r.Pattern).ShouldBe(["DLCRobot.esm"]);

        sut.SetFilterCommand.Execute(SkipListFilterKind.UserSkipRules);
        sut.VisibleRules.Count.ShouldBe(2);

        sut.SetFilterCommand.Execute(SkipListFilterKind.All);
        sut.SearchQuery = "Patch*";
        sut.VisibleRules.Select(static r => r.Pattern).ShouldBe(["Patch*.esp"]);

        sut.SearchQuery = "DoesNotMatchAnything";
        sut.VisibleRules.ShouldBeEmpty();
        sut.ShowNoFilterMatchesState.ShouldBeTrue();

        sut.ClearFiltersCommand.Execute(null);
        sut.VisibleRules.Count.ShouldBe(11);
        sut.ShowNoFilterMatchesState.ShouldBeFalse();

        // Switching active game via UpdateContext updates rules to Skyrim SE/AE (1 Hard-Blocked, 0 Bundled, 1 Global user skip).
        sut.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Games\SkyrimSE\Data");
        sut.HardBlockedMasterCount.ShouldBe(1);
        sut.BundledRuleCount.ShouldBe(0);
        sut.AllowOverrideCount.ShouldBe(0);
        sut.UserSkipRuleCount.ShouldBe(1);
        sut.AllRules.Select(static r => r.Pattern).ShouldBe(["Skyrim.esm", "Patch*.esp"]);
    }

    [Fact]
    public async Task AddAndRemoveUserSkipRules_SupportsExactAndWildcardGlobs_GameAndGlobal_WithValidationAndConfirmation()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateSut();
        var changedCount = 0;
        sut.SkipListChanged += (_, _) => changedCount++;

        sut.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Games\SkyrimSE\Data");
        await sut.LoadAsync(TargetGame.SkyrimSE, ct);

        // 1. Add game-scoped exact user skip rule.
        sut.NewRuleKind = SkipListRuleInputKind.UserSkipRule;
        sut.NewRuleScope = SkipRuleScope.Game;
        sut.NewRuleMatchKind = SkipRuleMatchKind.Exact;
        sut.NewRulePattern = "CustomPatch.esp";
        sut.NewRuleReason = "Intentional ITMs";
        await sut.AddRuleCommand.ExecuteAsync(null);

        sut.HasValidationError.ShouldBeFalse();
        sut.NewRulePattern.ShouldBeEmpty();
        sut.NewRuleReason.ShouldBeEmpty();
        changedCount.ShouldBe(1);
        _skipListService.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("CustomPatch.esp")).Decision
            .ShouldBe(SkipListDecision.SkippedByUserRule);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("CustomPatch.esp")).Decision
            .ShouldBe(SkipListDecision.Cleanable);

        // 2. Add global '*' and '?' filename-glob rules.
        sut.NewRuleScope = SkipRuleScope.Global;
        sut.NewRuleMatchKind = SkipRuleMatchKind.Glob;
        sut.NewRulePattern = "DynDOLOD*.es?";
        sut.NewRuleReason = "Generated LOD plugins";
        await sut.AddRuleCommand.ExecuteAsync(null);

        sut.HasValidationError.ShouldBeFalse();
        changedCount.ShouldBe(2);
        _skipListService.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("DynDOLOD_Output.esp")).Decision
            .ShouldBe(SkipListDecision.SkippedByUserRule);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DynDOLOD.esm")).Decision
            .ShouldBe(SkipListDecision.SkippedByUserRule);

        // 3. Validation errors reject invalid inputs without mutating state.
        sut.NewRuleScope = SkipRuleScope.Game;
        sut.NewRuleMatchKind = SkipRuleMatchKind.Exact;
        sut.NewRulePattern = "   ";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        changedCount.ShouldBe(2);

        sut.NewRulePattern = @"Data\CustomPatch.esp";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain("path");

        sut.NewRulePattern = "Patch*.esp";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain("wildcard");

        sut.NewRulePattern = "NotAPlugin.txt";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain(".esm");

        // Duplicate exact rule in same scope (case-insensitive) is rejected.
        sut.NewRulePattern = "custompatch.esp";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain("already exists");
        changedCount.ShouldBe(2);

        // 4. Confirmation-gated removal: cancel keeps rule; confirm removes rule and raises SkipListChanged.
        var exactRow = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.UserSkipRule && r.Pattern == "CustomPatch.esp");
        var hardBlockedRow = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.HardBlockedMaster);
        sut.RemoveRuleCommand.CanExecute(hardBlockedRow).ShouldBeFalse();
        sut.RemoveRuleCommand.CanExecute(exactRow).ShouldBeTrue();

        SkipListRemoveRuleConfirmationRequest? capturedReq = null;
        _interaction.ConfirmRemoveSkipRuleAsync(Arg.Any<SkipListRemoveRuleConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedReq = call.ArgAt<SkipListRemoveRuleConfirmationRequest>(0);
                return Task.FromResult(false);
            });

        await sut.RemoveRuleCommand.ExecuteAsync(exactRow);
        capturedReq.ShouldNotBeNull();
        capturedReq!.Pattern.ShouldBe("CustomPatch.esp");
        capturedReq.Scope.ShouldBe(SkipRuleScope.Game);
        changedCount.ShouldBe(2);
        sut.AllRules.ShouldContain(r => r.Pattern == "CustomPatch.esp");

        _interaction.ConfirmRemoveSkipRuleAsync(Arg.Any<SkipListRemoveRuleConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        await sut.RemoveRuleCommand.ExecuteAsync(exactRow);
        changedCount.ShouldBe(3);
        sut.AllRules.ShouldNotContain(r => r.Pattern == "CustomPatch.esp");
        _skipListService.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("CustomPatch.esp")).Decision
            .ShouldBe(SkipListDecision.Cleanable);
        _uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ConfirmationGatedOverrides_HardBlockedImmutability_AndOneClickRestoreDefault()
    {
        var ct = TestContext.Current.CancellationToken;
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Global,
            game: null,
            pattern: "Patch*.esp",
            matchKind: SkipRuleMatchKind.Glob,
            reason: "Auto-generated patches",
            cancellationToken: ct);

        var sut = CreateSut();
        var changedCount = 0;
        sut.SkipListChanged += (_, _) => changedCount++;

        sut.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await sut.LoadAsync(TargetGame.Fallout4, ct);

        // 1. Hard-Blocked Master cannot be overridden via row action or composer.
        var hardBlockedRow = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.HardBlockedMaster);
        sut.OverrideRuleCommand.CanExecute(hardBlockedRow).ShouldBeFalse();

        sut.NewRuleKind = SkipListRuleInputKind.UserAllowOverride;
        sut.NewRulePattern = "Fallout4.esm";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain("Hard-Blocked Master");
        await _interaction.DidNotReceive().ConfirmAllowOverrideAsync(
            Arg.Any<SkipListOverrideConfirmationRequest>(),
            Arg.Any<CancellationToken>());
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Fallout4.esm")).Decision
            .ShouldBe(SkipListDecision.HardBlockedMaster);

        // 2. Bundled rule override is confirmation-gated and explains why the bundled rule exists.
        var bundledRobot = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCRobot.esm");
        sut.OverrideRuleCommand.CanExecute(bundledRobot).ShouldBeTrue();

        SkipListOverrideConfirmationRequest? capturedRequest = null;
        _interaction.ConfirmAllowOverrideAsync(Arg.Any<SkipListOverrideConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<SkipListOverrideConfirmationRequest>(0);
                return Task.FromResult(false);
            });

        await sut.OverrideRuleCommand.ExecuteAsync(bundledRobot);
        capturedRequest.ShouldNotBeNull();
        capturedRequest!.Plugin.ShouldBe(PluginKey.Parse("DLCRobot.esm"));
        capturedRequest.OverridesBundledRule.ShouldBeTrue();
        capturedRequest.RuleReason.ShouldContain("Fallout 4 official DLCs");
        changedCount.ShouldBe(0);
        sut.AllowOverrideCount.ShouldBe(0);

        // Confirm override -> activates Tier 2 allow override.
        _interaction.ConfirmAllowOverrideAsync(Arg.Any<SkipListOverrideConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        await sut.OverrideRuleCommand.ExecuteAsync(bundledRobot);
        changedCount.ShouldBe(1);
        sut.AllowOverrideCount.ShouldBe(1);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm")).Decision
            .ShouldBe(SkipListDecision.AllowedByUserOverride);

        // Duplicate allow override via composer is rejected before showing confirmation.
        _interaction.ClearReceivedCalls();
        sut.NewRuleKind = SkipListRuleInputKind.UserAllowOverride;
        sut.NewRulePattern = "dlcrobot.esm";
        await sut.AddRuleCommand.ExecuteAsync(null);
        sut.HasValidationError.ShouldBeTrue();
        sut.ValidationErrorMessage!.ShouldContain("already exists");
        await _interaction.DidNotReceive().ConfirmAllowOverrideAsync(
            Arg.Any<SkipListOverrideConfirmationRequest>(),
            Arg.Any<CancellationToken>());

        // 3. One-click Restore default removes override immediately with zero confirmation dialogs.
        var bundledOverriddenRow = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCRobot.esm");
        bundledOverriddenRow.IsOverriddenByUserAllow.ShouldBeTrue();
        sut.RestoreDefaultCommand.CanExecute(bundledOverriddenRow).ShouldBeTrue();

        await sut.RestoreDefaultCommand.ExecuteAsync(bundledOverriddenRow);
        changedCount.ShouldBe(2);
        sut.AllowOverrideCount.ShouldBe(0);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm")).Decision
            .ShouldBe(SkipListDecision.SkippedByBundledRule);
        await _interaction.DidNotReceive().ConfirmAllowOverrideAsync(
            Arg.Any<SkipListOverrideConfirmationRequest>(),
            Arg.Any<CancellationToken>());
        await _interaction.DidNotReceive().ConfirmRemoveSkipRuleAsync(
            Arg.Any<SkipListRemoveRuleConfirmationRequest>(),
            Arg.Any<CancellationToken>());

        // 4. Adding an allow override via composer for a Plugin matched by a global glob rule explains the matched user rule.
        SkipListOverrideConfirmationRequest? globOverrideRequest = null;
        _interaction.ConfirmAllowOverrideAsync(Arg.Any<SkipListOverrideConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                globOverrideRequest = call.ArgAt<SkipListOverrideConfirmationRequest>(0);
                return Task.FromResult(true);
            });

        sut.NewRuleKind = SkipListRuleInputKind.UserAllowOverride;
        sut.NewRulePattern = "PatchSpecial.esp";
        sut.NewRuleReason = "Safe to clean this specific patch";
        await sut.AddRuleCommand.ExecuteAsync(null);

        globOverrideRequest.ShouldNotBeNull();
        globOverrideRequest!.OverridesUserSkipRule.ShouldBeTrue();
        globOverrideRequest.MatchedUserSkipPattern.ShouldBe("Patch*.esp");
        globOverrideRequest.MatchedUserSkipScope.ShouldBe(SkipRuleScope.Global);
        globOverrideRequest.RuleReason.ShouldContain("Auto-generated patches");
        changedCount.ShouldBe(3);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("PatchSpecial.esp")).Decision
            .ShouldBe(SkipListDecision.AllowedByUserOverride);
    }

    [Fact]
    public async Task CorruptSkipList_SurfacesFailClosedState_AllowsOpenRepairReload_AndConfirmationGatedReset()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SkipListFilePath)!);
        await File.WriteAllTextAsync(_paths.SkipListFilePath, "{ \"schemaVersion\": 99, \"broken\": true }", ct);

        var sut = CreateSut();
        var changedCount = 0;
        sut.SkipListChanged += (_, _) => changedCount++;

        sut.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await sut.LoadAsync(TargetGame.Fallout4, ct);

        // Fail-closed corrupt state blocks mutations while preserving Hard-Blocked + Bundled visibility.
        sut.IsSkipListCorrupt.ShouldBeTrue();
        sut.CorruptFilePath.ShouldBe(_paths.SkipListFilePath);
        sut.CorruptReason.ShouldNotBeNullOrWhiteSpace();
        sut.CanMutateRules.ShouldBeFalse();
        sut.AddRuleCommand.CanExecute(null).ShouldBeFalse();
        sut.HardBlockedMasterCount.ShouldBe(1);
        sut.BundledRuleCount.ShouldBe(7);

        // Open file to repair delegates to IPlatformShellService.
        sut.OpenCorruptFileToRepairCommand.CanExecute(null).ShouldBeTrue();
        sut.OpenCorruptFileToRepairCommand.Execute(null);
        _platformShell.Received(1).OpenFile(_paths.SkipListFilePath);

        // Cancelled reset leaves corrupt file untouched and stays corrupt.
        SkipListCorruptResetConfirmationRequest? capturedReset = null;
        _interaction.ConfirmCorruptResetAsync(Arg.Any<SkipListCorruptResetConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedReset = call.ArgAt<SkipListCorruptResetConfirmationRequest>(0);
                return Task.FromResult(SkipListCorruptResetConfirmationResult.Cancelled);
            });

        await sut.ResetCorruptSkipListCommand.ExecuteAsync(null);
        capturedReset.ShouldNotBeNull();
        capturedReset!.FilePath.ShouldBe(_paths.SkipListFilePath);
        capturedReset.CorruptReason.ShouldBe(sut.CorruptReason);
        sut.IsSkipListCorrupt.ShouldBeTrue();
        changedCount.ShouldBe(0);

        // Confirmed reset quarantines corrupt copy, writes clean schemaVersion 1, clears corrupt state, and emits SkipListChanged.
        _interaction.ConfirmCorruptResetAsync(Arg.Any<SkipListCorruptResetConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListCorruptResetConfirmationResult(Confirmed: true, QuarantineCorruptCopy: true)));

        await sut.ResetCorruptSkipListCommand.ExecuteAsync(null);
        sut.IsSkipListCorrupt.ShouldBeFalse();
        sut.CorruptReason.ShouldBeNull();
        sut.CanMutateRules.ShouldBeTrue();
        changedCount.ShouldBe(1);
        sut.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        sut.StatusMessage!.ShouldContain(".corrupt.");
        Directory.GetFiles(Path.GetDirectoryName(_paths.SkipListFilePath)!, "skiplist.json.corrupt.*")
            .Length.ShouldBe(1);

        // Simulate corrupt file again, manually repair JSON on disk, and verify Reload clears corrupt state.
        await File.WriteAllTextAsync(_paths.SkipListFilePath, "{ not valid json", ct);
        await sut.LoadAsync(TargetGame.Fallout4, ct);
        sut.IsSkipListCorrupt.ShouldBeTrue();

        await File.WriteAllTextAsync(
            _paths.SkipListFilePath,
            """
            {
              "schemaVersion": 1,
              "global": { "skip": [ { "pattern": "Repaired*.esp", "match": "glob", "reason": "Manually repaired" } ] },
              "games": {}
            }
            """,
            ct);

        await sut.ReloadSkipListCommand.ExecuteAsync(null);
        sut.IsSkipListCorrupt.ShouldBeFalse();
        sut.CorruptReason.ShouldBeNull();
        sut.UserSkipRuleCount.ShouldBe(1);
        sut.AllRules.ShouldContain(r => r.Pattern == "Repaired*.esp");
        changedCount.ShouldBe(2);
    }

    [Fact]
    public async Task ActiveRunLocking_DisablesAllMutationsReloadAndReset_AndNullInteractionBlocksConfirmationGatedActions()
    {
        var ct = TestContext.Current.CancellationToken;
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.Fallout4,
            "MyMod.esp",
            SkipRuleMatchKind.Exact,
            "Keep clean",
            cancellationToken: ct);
        await _skipListService.AddAllowOverrideAsync(
            TargetGame.Fallout4,
            PluginKey.Parse("DLCRobot.esm"),
            "Allowed",
            cancellationToken: ct);

        var sut = CreateSut();
        sut.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await sut.LoadAsync(TargetGame.Fallout4, ct);

        var bundledCoast = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCCoast.esm");
        var allowRobot = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.UserAllowOverride && r.Pattern == "DLCRobot.esm");
        var userMyMod = sut.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.UserSkipRule && r.Pattern == "MyMod.esp");

        // Active run locks all mutations & refresh/reload.
        sut.SetRunActive(true);
        sut.IsRunActive.ShouldBeTrue();
        sut.CanMutateRules.ShouldBeFalse();
        sut.AddRuleCommand.CanExecute(null).ShouldBeFalse();
        sut.OverrideRuleCommand.CanExecute(bundledCoast).ShouldBeFalse();
        sut.RestoreDefaultCommand.CanExecute(allowRobot).ShouldBeFalse();
        sut.RemoveRuleCommand.CanExecute(userMyMod).ShouldBeFalse();
        sut.ReloadSkipListCommand.CanExecute(null).ShouldBeFalse();
        sut.RefreshCommand.CanExecute(null).ShouldBeFalse();

        // Ending run unlocks commands again.
        sut.SetRunActive(false);
        sut.IsRunActive.ShouldBeFalse();
        sut.CanMutateRules.ShouldBeTrue();
        sut.AddRuleCommand.CanExecute(null).ShouldBeTrue();
        sut.OverrideRuleCommand.CanExecute(bundledCoast).ShouldBeTrue();
        sut.RestoreDefaultCommand.CanExecute(allowRobot).ShouldBeTrue();
        sut.RemoveRuleCommand.CanExecute(userMyMod).ShouldBeTrue();
        sut.ReloadSkipListCommand.CanExecute(null).ShouldBeTrue();

        // Null InteractionService never silently bypasses confirmation-gated override or removal.
        sut.InteractionService = null;
        await sut.OverrideRuleCommand.ExecuteAsync(bundledCoast);
        await sut.RemoveRuleCommand.ExecuteAsync(userMyMod);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCCoast.esm")).Decision
            .ShouldBe(SkipListDecision.SkippedByBundledRule);
        _skipListService.Evaluate(TargetGame.Fallout4, PluginKey.Parse("MyMod.esp")).Decision
            .ShouldBe(SkipListDecision.SkippedByUserRule);
    }

    private SkipListViewModel CreateSut()
        => new(
            skipListService: _skipListService,
            platformShellService: _platformShell,
            uiaAnnouncementService: _uia,
            interactionService: _interaction);

    private static IGameRegistry CreateSpecGameRegistry()
    {
        var skyrim = Substitute.For<ITargetGameDescriptor>();
        skyrim.Game.Returns(TargetGame.SkyrimSE);
        skyrim.DisplayName.Returns("Skyrim SE/AE");
        skyrim.GameMasterPlugin.Returns(PluginKey.Parse("Skyrim.esm"));
        skyrim.HardBlockedMasters.Returns([PluginKey.Parse("Skyrim.esm")]);
        skyrim.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        skyrim.BundledSkipListRationale.Returns(string.Empty);

        var fallout4 = Substitute.For<ITargetGameDescriptor>();
        fallout4.Game.Returns(TargetGame.Fallout4);
        fallout4.DisplayName.Returns("Fallout 4");
        fallout4.GameMasterPlugin.Returns(PluginKey.Parse("Fallout4.esm"));
        fallout4.HardBlockedMasters.Returns([PluginKey.Parse("Fallout4.esm")]);
        fallout4.BundledSkipListPlugins.Returns(
        [
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ]);
        fallout4.BundledSkipListRationale.Returns(
            "Fallout 4 official DLCs are default-skipped because cleaning them is generally not recommended despite LOOT dirty entries.");

        var registry = Substitute.For<IGameRegistry>();
        registry.SupportedGames.Returns([TargetGame.SkyrimSE, TargetGame.Fallout4]);
        registry.Descriptors.Returns([skyrim, fallout4]);
        registry.IsSupported(TargetGame.SkyrimSE).Returns(true);
        registry.IsSupported(TargetGame.Fallout4).Returns(true);
        registry.GetDescriptor(TargetGame.SkyrimSE).Returns(skyrim);
        registry.GetDescriptor(TargetGame.Fallout4).Returns(fallout4);
        return registry;
    }
}
