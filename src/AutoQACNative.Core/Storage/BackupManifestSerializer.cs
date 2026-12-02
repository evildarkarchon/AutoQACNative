using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;

namespace AutoQACNative.Core.Storage;

/// <summary>
/// Reads, validates, and atomically writes per-run Backup manifest.json (schemaVersion: 1) documents.
/// </summary>
internal static class BackupManifestSerializer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public readonly record struct LoadResult(bool IsValid, BackupManifest? Manifest, string? ErrorReason)
    {
        public static LoadResult Ok(BackupManifest manifest) => new(true, manifest, null);
        public static LoadResult Fail(string reason) => new(false, null, reason);
    }

    public static async Task<LoadResult> TryLoadAsync(
        string runDirectoryPath,
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(runDirectoryPath, BackupManifest.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return LoadResult.Fail("manifest.json is missing.");
        }

        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
            var manifest = ParseAndValidate(json);
            return LoadResult.Ok(manifest);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return LoadResult.Fail(ex.Message);
        }
    }

    public static Task WriteAtomicAsync(
        string runDirectoryPath,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(runDirectoryPath, BackupManifest.ManifestFileName);
        var payload = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        return AtomicFileWriter.WriteAllBytesAsync(manifestPath, payload, cancellationToken);
    }

    private static BackupManifest ParseAndValidate(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("manifest.json root must be a JSON object.");
        }

        if (!TryGetPropertyCaseInsensitive(root, "schemaVersion", out var versionProp)
            || versionProp.ValueKind != JsonValueKind.Number
            || !versionProp.TryGetInt32(out var schemaVersion))
        {
            throw new InvalidDataException("manifest.json is missing a valid integer 'schemaVersion'.");
        }

        if (schemaVersion != BackupManifest.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported manifest.json schemaVersion '{schemaVersion}' (expected {BackupManifest.CurrentSchemaVersion}).");
        }

        if (!TryGetPropertyCaseInsensitive(root, "plugins", out var pluginsProp)
            || pluginsProp.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("manifest.json is missing a valid 'plugins' array.");
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("manifest.json deserialized to null.");

        if (manifest.RunId == Guid.Empty)
        {
            throw new InvalidDataException("manifest.json has an empty 'runId'.");
        }

        if (!Enum.IsDefined(manifest.TargetGame))
        {
            throw new InvalidDataException($"manifest.json has an unsupported 'targetGame' value '{manifest.TargetGame}'.");
        }

        var normalizedDataPath = PathNormalization.TryNormalizeDirectoryPath(manifest.DataPath)
            ?? throw new InvalidDataException("manifest.json has an empty or invalid 'dataPath'.");

        var validatedPlugins = new List<BackupPluginEntry>(manifest.Plugins.Count);
        foreach (var entry in manifest.Plugins)
        {
            if (entry is null)
            {
                throw new InvalidDataException("manifest.json contains a null Plugin entry.");
            }

            if (!PluginKey.TryParse(entry.PluginFileName, out _))
            {
                throw new InvalidDataException(
                    $"manifest.json contains an invalid PluginFileName '{entry.PluginFileName}'.");
            }

            if (entry.PreCleanFileSize < 0 || entry.PostCleanFileSize < 0 || entry.ItmRemoved < 0 || entry.UdrRepaired < 0)
            {
                throw new InvalidDataException(
                    $"manifest.json entry '{entry.PluginFileName}' contains negative sizes or counts.");
            }

            var validatedDeps = ValidateMasterDependencies(entry.CleanedMasterDependencies, entry.PluginFileName);
            validatedPlugins.Add(entry with { CleanedMasterDependencies = validatedDeps });
        }

        return manifest with
        {
            SchemaVersion = BackupManifest.CurrentSchemaVersion,
            DataPath = normalizedDataPath,
            Plugins = validatedPlugins
        };
    }

    private static IReadOnlyList<string> ValidateMasterDependencies(
        IReadOnlyList<string>? dependencies,
        string pluginFileName)
    {
        if (dependencies is null || dependencies.Count == 0)
        {
            return Array.Empty<string>();
        }

        var validated = new List<string>(dependencies.Count);
        foreach (var dep in dependencies)
        {
            if (!PluginKey.TryParse(dep, out _))
            {
                throw new InvalidDataException(
                    $"manifest.json entry '{pluginFileName}' contains invalid Master dependency '{dep}'.");
            }

            validated.Add(dep.Trim());
        }

        return validated;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
