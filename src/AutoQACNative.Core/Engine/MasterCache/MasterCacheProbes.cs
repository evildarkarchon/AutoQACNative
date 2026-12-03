using System.Runtime;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Injectable snapshot of system memory availability and load used for adaptive
/// soft ceiling calculation and 85% system-pressure trimming.
/// </summary>
public readonly record struct MemoryStatusSnapshot(
    long TotalAvailableMemoryBytes,
    long MemoryLoadBytes,
    long HighMemoryLoadThresholdBytes)
{
    public bool IsUnderSystemMemoryPressure
        => HighMemoryLoadThresholdBytes > 0
            && (double)MemoryLoadBytes / HighMemoryLoadThresholdBytes > MasterCachePolicyDefaults.SystemMemoryPressureThresholdRatio;
}

/// <summary>
/// Probe supplying system memory availability and load status.
/// </summary>
public interface IMemoryStatusProbe
{
    MemoryStatusSnapshot GetMemoryStatus();
}

/// <summary>
/// Default production memory probe backed by <see cref="GC.GetGCMemoryInfo()"/>.
/// </summary>
public sealed class SystemMemoryStatusProbe : IMemoryStatusProbe
{
    public static SystemMemoryStatusProbe Instance { get; } = new();

    private SystemMemoryStatusProbe()
    {
    }

    public MemoryStatusSnapshot GetMemoryStatus()
    {
        var info = GC.GetGCMemoryInfo();
        return new MemoryStatusSnapshot(
            TotalAvailableMemoryBytes: info.TotalAvailableMemoryBytes,
            MemoryLoadBytes: info.MemoryLoadBytes,
            HighMemoryLoadThresholdBytes: info.HighMemoryLoadThresholdBytes);
    }
}

/// <summary>
/// Injectable Large Object Heap (LOH) compaction trigger for pressure reclamation,
/// end-of-run cleanup, and per-Plugin OutOfMemoryException recovery.
/// </summary>
public interface ILohCompactionTrigger
{
    void RequestNonBlockingCompaction();
    void RequestForcedCompaction();
}

/// <summary>
/// Default production LOH compaction trigger matching issue #14 policy:
/// non-blocking optimized Gen2 compaction for pressure/end-of-run, forced compacting Gen2 for OOM recovery.
/// </summary>
public sealed class SystemLohCompactionTrigger : ILohCompactionTrigger
{
    public static SystemLohCompactionTrigger Instance { get; } = new();

    private SystemLohCompactionTrigger()
    {
    }

    public void RequestNonBlockingCompaction()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    public void RequestForcedCompaction()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
}

/// <summary>
/// Auto-tuned memory ceiling, handle cap, and LOH reclamation defaults from issue #14 / ADR-0006.
/// </summary>
public static class MasterCachePolicyDefaults
{
    public const long MinSoftMemoryCeilingBytes = 1L * 1024 * 1024 * 1024; // 1 GiB
    public const long MaxSoftMemoryCeilingBytes = 4L * 1024 * 1024 * 1024; // 4 GiB
    public const int DefaultMaxOpenMasterHandles = 64;
    public const double SystemMemoryPressureThresholdRatio = 0.85;
    public const long PressureLohCompactionThresholdBytes = 128L * 1024 * 1024; // 128 MiB
    public const double GrupMemoryOverheadFactor = 2.0;
    public const long EstimatedBytesPerRawSliceEntry = 64;
    public const long BaseEntryOverheadBytes = 64 * 1024; // 64 KiB baseline shell overhead

    public static long ComputeEffectiveSoftMemoryCeilingBytes(
        CleaningEngineOptions options,
        MemoryStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MasterCacheSoftCeilingBytes is { } overrideCeiling && overrideCeiling > 0)
        {
            return overrideCeiling;
        }

        var quarterRam = snapshot.TotalAvailableMemoryBytes / 4;
        return Math.Clamp(quarterRam, MinSoftMemoryCeilingBytes, MaxSoftMemoryCeilingBytes);
    }

    public static int ComputeEffectiveMaxOpenMasterHandles(CleaningEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.MaxOpenMasterHandles is { } overrideHandles && overrideHandles > 0
            ? overrideHandles
            : DefaultMaxOpenMasterHandles;
    }
}
