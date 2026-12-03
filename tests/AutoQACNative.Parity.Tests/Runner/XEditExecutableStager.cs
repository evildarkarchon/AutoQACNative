namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Isolated per-session staged copy of an xEdit executable and its sibling <c>*.Hardcoded.*.dat</c> files.
/// All personal <c>.ini</c> and <c>.modgroups</c> files are strictly excluded so user xEdit settings
/// (such as <c>UDRSetScale</c>) can never pollute parity runs.
/// </summary>
public sealed class StagedXEditTool : IDisposable
{
    private bool _disposed;

    public StagedXEditTool(
        string sourceExecutablePath,
        string stagedDirectory,
        string stagedExecutablePath,
        IReadOnlyList<string> stagedHardcodedDatFiles)
    {
        SourceExecutablePath = sourceExecutablePath;
        StagedDirectory = stagedDirectory;
        StagedExecutablePath = stagedExecutablePath;
        StagedHardcodedDatFiles = stagedHardcodedDatFiles;
    }

    public string SourceExecutablePath { get; }
    public string StagedDirectory { get; }
    public string StagedExecutablePath { get; }
    public IReadOnlyList<string> StagedHardcodedDatFiles { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StagingFileOps.TryDeleteDirectory(StagedDirectory);
    }
}

/// <summary>
/// Stages an xEdit executable into a clean isolated temp tool directory containing ONLY
/// the executable and sibling <c>*.Hardcoded.*.dat</c> files.
/// </summary>
public sealed class XEditExecutableStager
{
    private readonly string? _stagingRootDirectory;

    public XEditExecutableStager(string? stagingRootDirectory = null)
    {
        _stagingRootDirectory = stagingRootDirectory;
    }

    public StagedXEditTool Stage(string sourceExecutablePath)
        => StageExecutable(sourceExecutablePath, _stagingRootDirectory);

    public static StagedXEditTool StageExecutable(
        string sourceExecutablePath,
        string? stagingRootDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceExecutablePath);

        var fullSourceExe = Path.GetFullPath(sourceExecutablePath);
        if (!File.Exists(fullSourceExe))
        {
            throw new FileNotFoundException(
                $"xEdit executable was not found at '{fullSourceExe}'.",
                fullSourceExe);
        }

        var sourceDir = Path.GetDirectoryName(fullSourceExe)
            ?? throw new InvalidOperationException($"Could not determine parent directory for '{fullSourceExe}'.");

        var root = string.IsNullOrWhiteSpace(stagingRootDirectory)
            ? Path.GetTempPath()
            : Path.GetFullPath(stagingRootDirectory);

        var stagedDir = Path.Combine(root, $"AutoQACNative_XEditTool_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagedDir);

        try
        {
            var exeFileName = Path.GetFileName(fullSourceExe);
            var stagedExePath = Path.Combine(stagedDir, exeFileName);
            StagingFileOps.CopyFileWritable(fullSourceExe, stagedExePath);

            var stagedDatFiles = new List<string>();
            foreach (var candidatePath in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(candidatePath);
                if (!IsAllowedSiblingHardcodedDat(fileName))
                {
                    continue;
                }

                var stagedDatPath = Path.Combine(stagedDir, fileName);
                StagingFileOps.CopyFileWritable(candidatePath, stagedDatPath);
                stagedDatFiles.Add(stagedDatPath);
            }

            stagedDatFiles.Sort(StringComparer.OrdinalIgnoreCase);

            return new StagedXEditTool(
                sourceExecutablePath: fullSourceExe,
                stagedDirectory: stagedDir,
                stagedExecutablePath: stagedExePath,
                stagedHardcodedDatFiles: stagedDatFiles.AsReadOnly());
        }
        catch
        {
            StagingFileOps.TryDeleteDirectory(stagedDir);
            throw;
        }
    }

    /// <summary>
    /// Returns true ONLY for sibling <c>*.Hardcoded.*.dat</c> files, strictly rejecting
    /// <c>.ini</c>, <c>.modgroups</c>, and any unrelated files.
    /// </summary>
    public static bool IsAllowedSiblingHardcodedDat(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".modgroups", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!fileName.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var markerIndex = fileName.IndexOf(".Hardcoded.", StringComparison.OrdinalIgnoreCase);
        return markerIndex > 0 && markerIndex + ".Hardcoded.".Length < fileName.Length - ".dat".Length;
    }
}
