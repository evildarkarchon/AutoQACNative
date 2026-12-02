using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// OS-boundary probe checking whether a process ID is currently running.
/// </summary>
public interface IProcessLivenessProbe
{
    bool IsProcessAlive(int processId);
}

/// <summary>
/// Default OS process liveness probe treating access-denied processes as alive
/// so active processes are never swept.
/// </summary>
public sealed class SystemProcessLivenessProbe : IProcessLivenessProbe
{
    public static SystemProcessLivenessProbe Instance { get; } = new();

    public bool IsProcessAlive(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        if (processId == Environment.ProcessId)
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // Access denied indicates the process exists under elevated or protected context.
            return true;
        }
    }
}

/// <summary>
/// Best-effort startup sweeper for stale &lt;Temp&gt;\AutoQACNative\runs\&lt;pid&gt;_&lt;runId&gt;\ directories.
/// </summary>
public sealed class TempSpillDirectorySweeper : ITempSpillDirectorySweeper
{
    private readonly IProcessLivenessProbe _livenessProbe;

    public TempSpillDirectorySweeper(IProcessLivenessProbe? livenessProbe = null)
    {
        _livenessProbe = livenessProbe ?? SystemProcessLivenessProbe.Instance;
    }

    public TempSpillSweepResult Sweep(string tempRunsRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempRunsRootDirectory);

        if (!Directory.Exists(tempRunsRootDirectory))
        {
            return TempSpillSweepResult.Empty;
        }

        var removed = new List<string>();
        var skippedLive = 0;
        var skippedUnrecognized = 0;
        var failed = 0;
        var currentPid = Environment.ProcessId;

        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(tempRunsRootDirectory, "*", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (IOException)
        {
            return TempSpillSweepResult.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return TempSpillSweepResult.Empty;
        }

        foreach (var directory in directories)
        {
            var folderName = Path.GetFileName(directory);
            if (!TryParseRunFolderPid(folderName, out var pid))
            {
                skippedUnrecognized++;
                continue;
            }

            if (pid == currentPid || _livenessProbe.IsProcessAlive(pid))
            {
                skippedLive++;
                continue;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                removed.Add(directory);
            }
            catch (IOException)
            {
                failed++;
            }
            catch (UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return new TempSpillSweepResult(
            RemovedCount: removed.Count,
            SkippedLiveCount: skippedLive,
            SkippedUnrecognizedCount: skippedUnrecognized,
            FailedCount: failed,
            RemovedDirectories: removed);
    }

    private static bool TryParseRunFolderPid(string folderName, out int processId)
    {
        processId = 0;
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return false;
        }

        var separatorIndex = folderName.IndexOf('_');
        if (separatorIndex <= 0 || separatorIndex >= folderName.Length - 1)
        {
            return false;
        }

        var pidSpan = folderName.AsSpan(0, separatorIndex);
        return int.TryParse(pidSpan, NumberStyles.None, CultureInfo.InvariantCulture, out processId)
            && processId > 0;
    }
}
