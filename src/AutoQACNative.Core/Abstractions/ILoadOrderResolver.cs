using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Input parameters for resolving a Target Game's Load Order snapshot without touching the Windows registry.
/// </summary>
public sealed record LoadOrderResolutionRequest
{
    public required TargetGame TargetGame { get; init; }
    public required string DataDirectory { get; init; }

    /// <summary>
    /// Optional explicit Plugins.txt path. When null or missing on disk, Plugins.txt is treated as absent
    /// with zero Windows registry or LocalAppData fallback.
    /// </summary>
    public string? PluginsTxtPath { get; init; }
}

/// <summary>
/// Activation classification of a discovered Plugin in the Target Game's Load Order.
/// Active, inactive, and unlisted Plugins all remain eligible for Quick Auto Clean and transitive Master closure.
/// </summary>
public enum PluginActivationState
{
    ImplicitOfficial = 0,
    ImplicitCreationClub = 1,
    Active = 2,
    Inactive = 3,
    Unlisted = 4
}

/// <summary>
/// Primary failure classification when a Plugin's transitive Master closure cannot be resolved.
/// </summary>
public enum MasterClosureFailureKind
{
    TargetPluginMissing = 0,
    UnreadableHeader = 1,
    MissingMaster = 2,
    UnreadableMaster = 3,
    CircularDependency = 4
}

/// <summary>
/// A valid Plugin discovered in Data/ with its TES4 header metadata and xEdit global Load Order rank.
/// </summary>
public sealed record ResolvedLoadOrderEntry(
    PluginKey Plugin,
    string FilePath,
    int GlobalLoadOrderIndex,
    PluginHeaderInfo Header,
    PluginActivationState ActivationState,
    int? OfficialIndex,
    int? CreationClubIndex,
    int? PluginsTxtIndex)
{
    public bool IsActive
        => ActivationState is PluginActivationState.ImplicitOfficial
            or PluginActivationState.ImplicitCreationClub
            or PluginActivationState.Active;

    public bool IsOfficialImplicit => OfficialIndex is not null;
    public bool IsCreationClub => CreationClubIndex is not null;
    public bool IsListedInPluginsTxt => PluginsTxtIndex is not null;
}

/// <summary>
/// Diagnostic for a .esm/.esp/.esl file discovered in Data/ whose TES4 header could not be read or parsed.
/// </summary>
public sealed record UnreadablePluginDiagnostic(
    PluginKey Plugin,
    string FilePath,
    string ErrorMessage);

/// <summary>
/// Immutable snapshot of all Plugins discovered in a Target Game's Data/ folder,
/// ordered strictly by TES5Edit global Load Order rules.
/// </summary>
public sealed class ResolvedLoadOrder
{
    private readonly Dictionary<PluginKey, ResolvedLoadOrderEntry> _entriesByKey;
    private readonly Dictionary<PluginKey, UnreadablePluginDiagnostic> _unreadableByKey;

    public ResolvedLoadOrder(
        TargetGame targetGame,
        string dataDirectory,
        string? creationClubFilePath,
        string? pluginsTxtPath,
        IReadOnlyList<ResolvedLoadOrderEntry> plugins,
        IReadOnlyList<UnreadablePluginDiagnostic> unreadablePlugins)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(unreadablePlugins);

        TargetGame = targetGame;
        DataDirectory = dataDirectory;
        CreationClubFilePath = creationClubFilePath;
        PluginsTxtPath = pluginsTxtPath;

        var copiedPlugins = plugins.ToArray();
        var copiedUnreadable = unreadablePlugins.ToArray();

        Plugins = copiedPlugins;
        UnreadablePlugins = copiedUnreadable;

        _entriesByKey = new Dictionary<PluginKey, ResolvedLoadOrderEntry>(copiedPlugins.Length);
        foreach (var entry in copiedPlugins)
        {
            _entriesByKey[entry.Plugin] = entry;
        }

        _unreadableByKey = new Dictionary<PluginKey, UnreadablePluginDiagnostic>(copiedUnreadable.Length);
        foreach (var diagnostic in copiedUnreadable)
        {
            _unreadableByKey[diagnostic.Plugin] = diagnostic;
        }
    }

    public TargetGame TargetGame { get; }
    public string DataDirectory { get; }
    public string? CreationClubFilePath { get; }
    public string? PluginsTxtPath { get; }
    public IReadOnlyList<ResolvedLoadOrderEntry> Plugins { get; }
    public IReadOnlyList<UnreadablePluginDiagnostic> UnreadablePlugins { get; }

    public bool TryGetPlugin(PluginKey plugin, [NotNullWhen(true)] out ResolvedLoadOrderEntry? entry)
        => _entriesByKey.TryGetValue(plugin, out entry);

    public bool TryGetUnreadablePlugin(PluginKey plugin, [NotNullWhen(true)] out UnreadablePluginDiagnostic? diagnostic)
        => _unreadableByKey.TryGetValue(plugin, out diagnostic);
}

/// <summary>
/// Diagnostic describing a required Master missing from Data/.
/// </summary>
public sealed record MissingMasterDiagnostic(
    PluginKey RequiredBy,
    PluginKey MissingMaster,
    bool IsDirect);

/// <summary>
/// Diagnostic describing a required Master present in Data/ whose TES4 header could not be parsed.
/// </summary>
public sealed record UnreadableMasterDiagnostic(
    PluginKey RequiredBy,
    PluginKey UnreadableMaster,
    string ErrorMessage,
    bool IsDirect);

/// <summary>
/// Diagnostic describing a circular MAST dependency chain (first and last Plugins are identical, e.g. A -> B -> A).
/// </summary>
public sealed record DependencyCycleDiagnostic(
    IReadOnlyList<PluginKey> CyclePath)
{
    public string FormatCycle() => string.Join(" -> ", CyclePath.Select(static p => p.FileName));
}

/// <summary>
/// Isolated transitive Master closure for a single target Plugin, ordered strictly by resolved Load Order
/// with xEdit SimulateLoad topological pull-forward, or structured failure diagnostics when unresolvable.
/// </summary>
public sealed record TransitiveMasterClosure(
    PluginKey TargetPlugin,
    MasterClosureFailureKind? FailureKind,
    string? TargetErrorMessage,
    IReadOnlyList<ResolvedLoadOrderEntry> OrderedMasters,
    IReadOnlyList<ResolvedLoadOrderEntry> OrderedPlugins,
    IReadOnlyList<MissingMasterDiagnostic> MissingMasters,
    IReadOnlyList<UnreadableMasterDiagnostic> UnreadableMasters,
    IReadOnlyList<DependencyCycleDiagnostic> DependencyCycles,
    string? FailureReason)
{
    public bool IsValid => FailureKind is null;
    public bool IsTargetMissing => FailureKind == MasterClosureFailureKind.TargetPluginMissing;
    public bool IsTargetUnreadable => FailureKind == MasterClosureFailureKind.UnreadableHeader;

    public static TransitiveMasterClosure Success(
        PluginKey targetPlugin,
        IReadOnlyList<ResolvedLoadOrderEntry> orderedMasters,
        IReadOnlyList<ResolvedLoadOrderEntry> orderedPlugins)
        => new(
            TargetPlugin: targetPlugin,
            FailureKind: null,
            TargetErrorMessage: null,
            OrderedMasters: orderedMasters,
            OrderedPlugins: orderedPlugins,
            MissingMasters: Array.Empty<MissingMasterDiagnostic>(),
            UnreadableMasters: Array.Empty<UnreadableMasterDiagnostic>(),
            DependencyCycles: Array.Empty<DependencyCycleDiagnostic>(),
            FailureReason: null);

    public static TransitiveMasterClosure TargetMissing(PluginKey targetPlugin, string dataDirectory)
        => new(
            TargetPlugin: targetPlugin,
            FailureKind: MasterClosureFailureKind.TargetPluginMissing,
            TargetErrorMessage: null,
            OrderedMasters: Array.Empty<ResolvedLoadOrderEntry>(),
            OrderedPlugins: Array.Empty<ResolvedLoadOrderEntry>(),
            MissingMasters: Array.Empty<MissingMasterDiagnostic>(),
            UnreadableMasters: Array.Empty<UnreadableMasterDiagnostic>(),
            DependencyCycles: Array.Empty<DependencyCycleDiagnostic>(),
            FailureReason: $"Target Plugin '{targetPlugin.FileName}' was not found in '{dataDirectory}'.");

    public static TransitiveMasterClosure TargetUnreadable(PluginKey targetPlugin, string errorMessage)
        => new(
            TargetPlugin: targetPlugin,
            FailureKind: MasterClosureFailureKind.UnreadableHeader,
            TargetErrorMessage: errorMessage,
            OrderedMasters: Array.Empty<ResolvedLoadOrderEntry>(),
            OrderedPlugins: Array.Empty<ResolvedLoadOrderEntry>(),
            MissingMasters: Array.Empty<MissingMasterDiagnostic>(),
            UnreadableMasters: Array.Empty<UnreadableMasterDiagnostic>(),
            DependencyCycles: Array.Empty<DependencyCycleDiagnostic>(),
            FailureReason: $"Target Plugin '{targetPlugin.FileName}' has an unreadable TES4 header: {errorMessage}");

    public static TransitiveMasterClosure DependencyFailure(
        PluginKey targetPlugin,
        IReadOnlyList<MissingMasterDiagnostic> missingMasters,
        IReadOnlyList<UnreadableMasterDiagnostic> unreadableMasters,
        IReadOnlyList<DependencyCycleDiagnostic> dependencyCycles,
        string failureReason)
    {
        var primaryKind = dependencyCycles.Count > 0
            ? MasterClosureFailureKind.CircularDependency
            : missingMasters.Count > 0
                ? MasterClosureFailureKind.MissingMaster
                : MasterClosureFailureKind.UnreadableMaster;

        return new TransitiveMasterClosure(
            TargetPlugin: targetPlugin,
            FailureKind: primaryKind,
            TargetErrorMessage: null,
            OrderedMasters: Array.Empty<ResolvedLoadOrderEntry>(),
            OrderedPlugins: Array.Empty<ResolvedLoadOrderEntry>(),
            MissingMasters: missingMasters,
            UnreadableMasters: unreadableMasters,
            DependencyCycles: dependencyCycles,
            FailureReason: failureReason);
    }
}

/// <summary>
/// Self-contained xEdit-rule Load Order and isolated transitive Master closure resolver.
/// </summary>
public interface ILoadOrderResolver
{
    ResolvedLoadOrder Resolve(LoadOrderResolutionRequest request);
    TransitiveMasterClosure ResolveTransitiveMasters(ResolvedLoadOrder loadOrder, PluginKey targetPlugin);
}
