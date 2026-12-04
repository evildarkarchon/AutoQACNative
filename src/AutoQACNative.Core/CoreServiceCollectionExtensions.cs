using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Diagnostics;
using AutoQACNative.Core.Discovery;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Engine;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Patching;
using AutoQACNative.Core.Registry;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.SkipList;
using AutoQACNative.Core.Storage;
using AutoQACNative.Core.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoQACNative.Core;

/// <summary>
/// Compile-time DI composition extensions for AutoQACNative.Core.
/// </summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddAutoQACCore(
        this IServiceCollection services,
        CleaningEngineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(options ?? new CleaningEngineOptions());
        services.TryAddSingleton(LaunchOptions.Empty);
        services.TryAddSingleton<IAppPaths>(_ => AppPathsResolver.Resolve());
        services.TryAddSingleton<ISingleInstanceLockFactory, SingleInstanceLockFactory>();
        services.TryAddSingleton<IProcessLivenessProbe>(SystemProcessLivenessProbe.Instance);
        services.TryAddSingleton<ITempSpillDirectorySweeper, TempSpillDirectorySweeper>();
        services.TryAddSingleton<ISettingsService, JsonSettingsService>();
        services.TryAddSingleton<ILogRingBuffer, LogRingBuffer>();
        services.TryAddSingleton<ILogSinkHealthMonitor, LogSinkHealthMonitor>();
        services.TryAddSingleton<IGameRegistryReader>(WindowsGameRegistryReader.Instance);
        services.TryAddSingleton<IUsvfsModuleProbe>(WindowsUsvfsModuleProbe.Instance);
        services.TryAddSingleton<IRuntimeEnvironmentDetector, RuntimeEnvironmentDetector>();
        services.TryAddSingleton<IGameDiscoveryService, GameDiscoveryService>();
        services.TryAddSingleton<IPluginHeaderInspector, Tes4HeaderInspector>();
        services.TryAddSingleton<ILoadOrderResolver, LoadOrderResolver>();
        services.TryAddSingleton<ICleaningQueueSorter, CleaningQueueSorter>();
        services.TryAddSingleton<ISkipListService, SkipListService>();
        services.TryAddSingleton<ILootYamlParser, LootYamlParser>();
        services.TryAddSingleton<IPluginCrc32Hasher, PluginCrc32Hasher>();
        services.TryAddSingleton<ILootMasterlistHttpClient, HttpClientLootMasterlistClient>();
        services.TryAddSingleton<ILootExternalPathsProvider>(LootExternalPathsProvider.Instance);
        services.TryAddSingleton<ILootMetadataService, LootMetadataService>();
        services.TryAddSingleton<IDiskSpaceProbe>(SystemDiskSpaceProbe.Instance);
        services.TryAddSingleton<IAtomicFileMover>(SystemAtomicFileMover.Instance);
        services.TryAddSingleton<IBackupService, BackupService>();
        services.TryAddSingleton<IPluginCommitService, PluginCommitService>();
        services.TryAddSingleton<IAlternateOutputService, AlternateOutputService>();
        services.TryAddSingleton<IBinaryRangePatcher, SortedRangePatcher>();
        services.TryAddSingleton<ISpillFileStreamFactory>(SystemSpillFileStreamFactory.Instance);
        services.TryAddSingleton<ISpillBufferManagerFactory, SpillBufferManagerFactory>();
        services.TryAddSingleton<IPluginFrameScanner, RecordLocatorFrameScanner>();
        services.TryAddSingleton<ISurgicalPluginPatcher, SurgicalPluginPatcher>();
        services.TryAddSingleton<ICandidateItmUnknownSubrecordValidator, CandidateItmUnknownSubrecordValidator>();
        services.TryAddSingleton<ISemanticItmComparatorFactory, CompiledSemanticItmComparatorFactory>();
        services.TryAddSingleton<IMasterRunCacheFactory, MasterRunCacheFactory>();

        services.TryAddSingleton<IPlainTextReportFormatter, PlainTextReportFormatter>();
        services.TryAddSingleton<ICsvReportFormatter, CsvReportFormatter>();
        services.TryAddSingleton<ILootYamlReportFormatter, LootYamlReportFormatter>();
        services.TryAddSingleton<IJsonReportFormatter, JsonReportFormatter>();
        services.TryAddSingleton<IReportHistoryService, ReportHistoryService>();
        services.TryAddSingleton<IPrivacyRedactor, PrivacyRedactor>();
        services.TryAddSingleton<IDiagnosticLatestReportProvider, ReportHistoryDiagnosticLatestReportProvider>();
        services.TryAddSingleton<IDiagnosticBundleService, DiagnosticBundleService>();
        services.TryAddSingleton<IAppUpdateChecker, GitHubReleasesUpdateChecker>();

        services.TryAddSingleton<IGameRegistry, GameRegistry>();
        services.TryAddSingleton<IGameAdapterRegistry, GameAdapterRegistry>();
        services.TryAddSingleton<ICleaningEngine, CleaningEngine>();

        return services;
    }
}
