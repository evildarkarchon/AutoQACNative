using System.Text;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Isolated temporary workspace containing a materialized synthetic fixture's <c>Data/</c> directory,
/// deterministic <c>plugins.txt</c>, and verified <see cref="FixtureInputSha256"/>.
/// </summary>
public sealed class MaterializedFixtureWorkspace : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private bool _disposed;

    private MaterializedFixtureWorkspace(
        SyntheticFixtureDefinition definition,
        string rootDirectory,
        string dataDirectory,
        string pluginsTxtPath,
        string fixtureInputSha256,
        IReadOnlyList<string> materializedRelativePaths)
    {
        Definition = definition;
        RootDirectory = rootDirectory;
        DataDirectory = dataDirectory;
        PluginsTxtPath = pluginsTxtPath;
        FixtureInputSha256 = fixtureInputSha256;
        MaterializedRelativePaths = materializedRelativePaths;
    }

    public SyntheticFixtureDefinition Definition { get; }
    public string RootDirectory { get; }
    public string DataDirectory { get; }
    public string PluginsTxtPath { get; }
    public string TargetPluginPath => Path.Combine(DataDirectory, Definition.TargetPluginFileName);
    public string FixtureInputSha256 { get; }
    public IReadOnlyList<string> MaterializedRelativePaths { get; }

    /// <summary>
    /// When set to <c>true</c>, <see cref="Dispose"/> retains <see cref="RootDirectory"/> on disk
    /// for post-mortem failure inspection.
    /// </summary>
    public bool RetainOnDispose { get; set; }

    public string GetDataFilePath(string relativePath)
    {
        var normalized = FixtureDeterminismHasher.NormalizeRelativePath(relativePath);
        return Path.Combine(DataDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
    }

    public static MaterializedFixtureWorkspace Create(
        SyntheticFixtureDefinition definition,
        string? rootDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var workspaceRoot = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Path.GetTempPath(),
                $"AutoQACNative_Fixture_{definition.TargetGame}_{SanitizeToken(definition.FixtureId)}_{Guid.NewGuid():N}")
            : Path.GetFullPath(rootDirectory);

        var dataDir = Path.Combine(workspaceRoot, "Data");
        Directory.CreateDirectory(dataDir);

        var files = definition.BuildFiles();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonicalPaths = new List<string>(files.Count);

        foreach (var file in files)
        {
            var canonical = FixtureDeterminismHasher.NormalizeRelativePath(file.RelativePath);
            if (!seenPaths.Add(canonical))
            {
                throw new InvalidOperationException(
                    $"Fixture '{definition.FixtureId}' produced duplicate relative file path '{canonical}'.");
            }

            var targetPath = Path.Combine(dataDir, canonical.Replace('/', Path.DirectorySeparatorChar));
            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.WriteAllBytes(targetPath, file.Content);
            canonicalPaths.Add(canonical);
        }

        canonicalPaths.Sort(StringComparer.Ordinal);

        var pluginsTxtPath = Path.Combine(workspaceRoot, "plugins.txt");
        var pluginsTxtBuilder = new StringBuilder();
        foreach (var pluginFileName in definition.LoadOrderPluginFileNames)
        {
            pluginsTxtBuilder.Append('*').Append(pluginFileName).Append('\n');
        }

        File.WriteAllText(pluginsTxtPath, pluginsTxtBuilder.ToString(), Utf8NoBom);

        var sha256 = FixtureDeterminismHasher.ComputeSha256FromDataDirectory(dataDir);
        return new MaterializedFixtureWorkspace(
            definition,
            workspaceRoot,
            dataDir,
            pluginsTxtPath,
            sha256,
            canonicalPaths);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (RetainOnDispose)
        {
            return;
        }

        try
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private static string SanitizeToken(string value)
    {
        var chars = value.Select(static c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }
}
