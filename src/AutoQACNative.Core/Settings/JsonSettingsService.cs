using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Settings;

/// <summary>
/// System.Text.Json implementation of <see cref="ISettingsService"/> using atomic temp-file replacement
/// and corrupt-file quarantine (settings.json.corrupt.&lt;timestamp&gt;) with safe defaults fallback.
/// </summary>
public sealed class JsonSettingsService : ISettingsService, IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IAppPaths _paths;
    private readonly ILogger<JsonSettingsService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lifecycleLock = new();

    private AppSettings _current = AppSettings.Default;
    private SettingsLoadWarning? _lastLoadWarning;
    private int _activeOperations;
    private bool _disposed;
    private ManualResetEventSlim? _drainedEvent;

    public JsonSettingsService(
        IAppPaths paths,
        ILogger<JsonSettingsService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger ?? NullLogger<JsonSettingsService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public AppSettings Current => Volatile.Read(ref _current);
    public SettingsLoadWarning? LastLoadWarning => Volatile.Read(ref _lastLoadWarning);

    public event EventHandler<AppSettings>? SettingsChanged;

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        EnterOperation();
        AppSettings loadedSettings;
        SettingsLoadWarning? warning = null;

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var settingsPath = _paths.SettingsFilePath;
                if (!File.Exists(settingsPath))
                {
                    loadedSettings = AppSettings.Default;
                    Volatile.Write(ref _current, loadedSettings);
                    Volatile.Write(ref _lastLoadWarning, null);
                    return new SettingsLoadResult(loadedSettings);
                }

                try
                {
                    var json = await File.ReadAllTextAsync(settingsPath, Utf8NoBom, cancellationToken)
                        .ConfigureAwait(false);
                    loadedSettings = ParseAndValidate(json);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
                {
                    warning = QuarantineCorruptSettingsFile(settingsPath, ex.Message);
                    loadedSettings = AppSettings.Default;
                    _logger.LogWarning(
                        ex,
                        "Quarantined corrupt settings.json from '{OriginalPath}' to '{QuarantinedPath}'; falling back to safe defaults.",
                        warning.OriginalPath,
                        warning.QuarantinedPath);
                }

                Volatile.Write(ref _current, loadedSettings);
                Volatile.Write(ref _lastLoadWarning, warning);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            ExitOperation();
        }

        if (!IsDisposed)
        {
            SettingsChanged?.Invoke(this, loadedSettings);
        }

        return new SettingsLoadResult(loadedSettings, warning);
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = settings.Normalize();

        EnterOperation();
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await WriteAtomicAsync(normalized, cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _current, normalized);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            ExitOperation();
        }

        if (!IsDisposed)
        {
            SettingsChanged?.Invoke(this, normalized);
        }
    }

    public async Task<AppSettings> UpdateAsync(
        Func<AppSettings, AppSettings> updater,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);

        EnterOperation();
        AppSettings updated;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var candidate = updater(_current)
                    ?? throw new InvalidOperationException("Settings updater returned null.");
                updated = candidate.Normalize();
                await WriteAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _current, updated);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            ExitOperation();
        }

        if (!IsDisposed)
        {
            SettingsChanged?.Invoke(this, updated);
        }

        return updated;
    }

    public void Dispose()
    {
        ManualResetEventSlim? waitEvent = null;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_activeOperations > 0)
            {
                waitEvent = new ManualResetEventSlim(initialState: false);
                _drainedEvent = waitEvent;
            }
        }

        if (waitEvent is not null)
        {
            try
            {
                waitEvent.Wait();
            }
            finally
            {
                lock (_lifecycleLock)
                {
                    _drainedEvent = null;
                }

                waitEvent.Dispose();
            }
        }

        _gate.Dispose();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed);

    private void EnterOperation()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeOperations++;
        }
    }

    private void ExitOperation()
    {
        lock (_lifecycleLock)
        {
            _activeOperations--;
            if (_disposed && _activeOperations == 0)
            {
                _drainedEvent?.Set();
            }
        }
    }

    private static AppSettings ParseAndValidate(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("settings.json root must be a JSON object.");
        }

        if (!TryGetSchemaVersion(document.RootElement, out var schemaVersion))
        {
            throw new InvalidDataException("settings.json is missing a valid integer 'schemaVersion'.");
        }

        if (schemaVersion != AppSettings.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported settings.json schemaVersion '{schemaVersion}' (expected {AppSettings.CurrentSchemaVersion}).");
        }

        var deserialized = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions)
            ?? throw new InvalidDataException("settings.json deserialized to null.");

        return deserialized.Normalize();
    }

    private static bool TryGetSchemaVersion(JsonElement root, out int schemaVersion)
    {
        schemaVersion = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetInt32(out schemaVersion);
            }
        }

        return false;
    }

    private async Task WriteAtomicAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var settingsPath = _paths.SettingsFilePath;
        var directory = Path.GetDirectoryName(settingsPath)
            ?? throw new InvalidOperationException($"Settings path '{settingsPath}' has no parent directory.");
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $"settings.json.tmp.{Guid.NewGuid():N}");
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(settings, SerializerOptions);
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup of abandoned temp file.
                }
            }
        }
    }

    private SettingsLoadWarning QuarantineCorruptSettingsFile(string settingsPath, string reason)
    {
        var timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture);
        var baseQuarantinePath = $"{settingsPath}.corrupt.{timestamp}";
        var quarantinePath = baseQuarantinePath;
        var suffix = 1;

        while (File.Exists(quarantinePath))
        {
            quarantinePath = $"{baseQuarantinePath}_{suffix++}";
        }

        File.Move(settingsPath, quarantinePath, overwrite: false);
        return new SettingsLoadWarning(
            OriginalPath: settingsPath,
            QuarantinedPath: quarantinePath,
            Reason: $"settings.json was corrupt or invalid ({reason}) and was moved to '{Path.GetFileName(quarantinePath)}'. Safe defaults were loaded.");
    }
}
