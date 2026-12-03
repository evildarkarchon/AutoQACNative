using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Reporting;

/// <summary>
/// Canonical schemaVersion 1 JSON Cleaning Report formatter, deserializer, and byte-cap truncation guard.
/// </summary>
public sealed class JsonReportFormatter : IJsonReportFormatter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Converters =
        {
            new JsonStringEnumConverter(),
            new UtcIso8601DateTimeOffsetJsonConverter(),
            new PluginKeyJsonConverter()
        }
    };

    public JsonReportFormatResult Format(
        CleaningRunReport report,
        JsonReportFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var effectiveOptions = options ?? JsonReportFormatOptions.ExplicitExport;
        var totalRecordCount = CountTotalFindings(report.Results);

        var document = new JsonCleaningReportDocument
        {
            SchemaVersion = JsonCleaningReportDocument.CurrentSchemaVersion,
            Report = report,
            AppVersion = NormalizeOptionalText(effectiveOptions.AppVersion),
            EnvironmentBadge = NormalizeOptionalText(effectiveOptions.EnvironmentBadge),
            BackupRunId = effectiveOptions.BackupRunId
                ?? (!string.IsNullOrWhiteSpace(report.BackupDirectory) ? report.RunId : null),
            OutputArchivePath = NormalizeOptionalText(effectiveOptions.OutputArchivePath)
                ?? (IsZipFilePath(report.AlternateOutputPath) ? report.AlternateOutputPath : null),
            RecordsTruncated = false,
            TotalRecordCount = totalRecordCount,
            IncludedRecordCount = totalRecordCount
        };

        return FormatDocument(document, effectiveOptions.MaxUncompressedBytes);
    }

    public JsonReportFormatResult FormatDocument(
        JsonCleaningReportDocument document,
        int? maxUncompressedBytes = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.Report);

        if (maxUncompressedBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxUncompressedBytes),
                maxUncompressedBytes,
                "Maximum uncompressed byte cap must be positive when specified.");
        }

        var availableRecordCount = CountTotalFindings(document.Report.Results);
        var originalTotalRecordCount = Math.Max(document.TotalRecordCount, availableRecordCount);
        var alreadyTruncated = document.RecordsTruncated || originalTotalRecordCount > availableRecordCount;

        var fullEnvelope = BuildEnvelope(
            document,
            maxIncludedRecords: availableRecordCount,
            recordsTruncated: alreadyTruncated,
            totalRecordCount: originalTotalRecordCount,
            includedRecordCount: availableRecordCount);

        var fullBytes = JsonSerializer.SerializeToUtf8Bytes(fullEnvelope, SerializerOptions);
        if (maxUncompressedBytes is null || fullBytes.Length <= maxUncompressedBytes.Value)
        {
            return new JsonReportFormatResult
            {
                Json = Utf8NoBom.GetString(fullBytes),
                Utf8Bytes = fullBytes,
                UncompressedByteCount = fullBytes.Length,
                RecordsTruncated = alreadyTruncated,
                TotalRecordCount = originalTotalRecordCount,
                IncludedRecordCount = availableRecordCount
            };
        }

        if (availableRecordCount == 0)
        {
            return new JsonReportFormatResult
            {
                Json = Utf8NoBom.GetString(fullBytes),
                Utf8Bytes = fullBytes,
                UncompressedByteCount = fullBytes.Length,
                RecordsTruncated = alreadyTruncated,
                TotalRecordCount = originalTotalRecordCount,
                IncludedRecordCount = 0
            };
        }

        var cap = maxUncompressedBytes.Value;
        var allPluginRecords = fullEnvelope.Plugins!
            .Select(static p => p.Records ?? [])
            .ToArray();

        // Check zero-record metadata baseline first.
        var zeroEnvelope = CloneEnvelopeWithRecordBudget(
            fullEnvelope,
            allPluginRecords,
            keepRecordCount: 0,
            recordsTruncated: true,
            totalRecordCount: originalTotalRecordCount);
        var zeroBytes = JsonSerializer.SerializeToUtf8Bytes(zeroEnvelope, SerializerOptions);

        if (zeroBytes.Length >= cap)
        {
            return new JsonReportFormatResult
            {
                Json = Utf8NoBom.GetString(zeroBytes),
                Utf8Bytes = zeroBytes,
                UncompressedByteCount = zeroBytes.Length,
                RecordsTruncated = true,
                TotalRecordCount = originalTotalRecordCount,
                IncludedRecordCount = 0
            };
        }

        var bestCount = 0;
        var bestBytes = zeroBytes;
        var low = 1;
        var high = availableRecordCount - 1;

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var candidateEnvelope = CloneEnvelopeWithRecordBudget(
                fullEnvelope,
                allPluginRecords,
                keepRecordCount: mid,
                recordsTruncated: true,
                totalRecordCount: originalTotalRecordCount);
            var candidateBytes = JsonSerializer.SerializeToUtf8Bytes(candidateEnvelope, SerializerOptions);

            if (candidateBytes.Length <= cap)
            {
                bestCount = mid;
                bestBytes = candidateBytes;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return new JsonReportFormatResult
        {
            Json = Utf8NoBom.GetString(bestBytes),
            Utf8Bytes = bestBytes,
            UncompressedByteCount = bestBytes.Length,
            RecordsTruncated = true,
            TotalRecordCount = originalTotalRecordCount,
            IncludedRecordCount = bestCount
        };
    }

    public string FormatToString(
        CleaningRunReport report,
        JsonReportFormatOptions? options = null)
        => Format(report, options).Json;

    public JsonCleaningReportDocument Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return Deserialize(Utf8NoBom.GetBytes(json));
    }

    public JsonCleaningReportDocument Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length >= 3 && utf8Json[0] == 0xEF && utf8Json[1] == 0xBB && utf8Json[2] == 0xBF)
        {
            utf8Json = utf8Json[3..];
        }

        if (utf8Json.IsEmpty)
        {
            throw new InvalidDataException("Cleaning Report JSON payload is empty.");
        }

        ValidateRootStructure(utf8Json);

        var envelope = JsonSerializer.Deserialize<JsonReportEnvelope>(utf8Json, SerializerOptions)
            ?? throw new InvalidDataException("Cleaning Report JSON deserialized to null.");

        return ConvertEnvelopeToDocument(envelope);
    }

    private static void ValidateRootStructure(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json);
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Cleaning Report JSON root must be a JSON object.");
        }

        if (!TryGetPropertyCaseInsensitive(root, "schemaVersion", out var versionProp)
            || versionProp.ValueKind != JsonValueKind.Number
            || !versionProp.TryGetInt32(out var schemaVersion))
        {
            throw new InvalidDataException("Cleaning Report JSON is missing a valid integer 'schemaVersion'.");
        }

        if (schemaVersion != JsonCleaningReportDocument.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported Cleaning Report schemaVersion '{schemaVersion}' (expected {JsonCleaningReportDocument.CurrentSchemaVersion}).");
        }

        if (!TryGetPropertyCaseInsensitive(root, "plugins", out var pluginsProp)
            || pluginsProp.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Cleaning Report JSON is missing a valid 'plugins' array.");
        }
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

    public JsonReportFormatResult TruncateExistingJson(
        string json,
        int maxUncompressedBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return TruncateExistingJson(Utf8NoBom.GetBytes(json), maxUncompressedBytes);
    }

    public JsonReportFormatResult TruncateExistingJson(
        ReadOnlySpan<byte> utf8Json,
        int maxUncompressedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUncompressedBytes);
        var document = Deserialize(utf8Json);
        return FormatDocument(document, maxUncompressedBytes);
    }

    private static JsonReportEnvelope CloneEnvelopeWithRecordBudget(
        JsonReportEnvelope source,
        List<JsonFindingEntry>[] allPluginRecords,
        int keepRecordCount,
        bool recordsTruncated,
        int totalRecordCount)
    {
        var remaining = keepRecordCount;
        var sourcePlugins = source.Plugins!;
        var clonedPlugins = new List<JsonPluginEntry>(sourcePlugins.Count);

        for (var i = 0; i < sourcePlugins.Count; i++)
        {
            var plugin = sourcePlugins[i];
            var sourceRecords = allPluginRecords[i];
            List<JsonFindingEntry> slicedRecords;

            if (remaining <= 0 || sourceRecords.Count == 0)
            {
                slicedRecords = [];
            }
            else if (sourceRecords.Count <= remaining)
            {
                slicedRecords = sourceRecords;
                remaining -= sourceRecords.Count;
            }
            else
            {
                slicedRecords = sourceRecords.GetRange(0, remaining);
                remaining = 0;
            }

            clonedPlugins.Add(new JsonPluginEntry
            {
                Plugin = plugin.Plugin,
                Status = plugin.Status,
                ItmCount = plugin.ItmCount,
                UdrCount = plugin.UdrCount,
                DeletedNavmeshCount = plugin.DeletedNavmeshCount,
                EmptyGroupsRemoved = plugin.EmptyGroupsRemoved,
                PassesExecuted = plugin.PassesExecuted,
                PreCleanCrc32 = plugin.PreCleanCrc32,
                PostCleanCrc32 = plugin.PostCleanCrc32,
                OverwroteExistingOutput = plugin.OverwroteExistingOutput,
                LootStatus = plugin.LootStatus,
                LootComparison = plugin.LootComparison,
                SkipReason = plugin.SkipReason,
                ErrorMessage = plugin.ErrorMessage,
                Duration = plugin.Duration,
                Warnings = plugin.Warnings,
                Records = slicedRecords
            });
        }

        return new JsonReportEnvelope
        {
            SchemaVersion = source.SchemaVersion,
            RunId = source.RunId,
            TargetGame = source.TargetGame,
            Mode = source.Mode,
            DataDirectory = source.DataDirectory,
            StartedAtUtc = source.StartedAtUtc,
            CompletedAtUtc = source.CompletedAtUtc,
            Duration = source.Duration,
            WasCancelled = source.WasCancelled,
            FatalError = source.FatalError,
            AppVersion = source.AppVersion,
            EnvironmentBadge = source.EnvironmentBadge,
            BackupRunId = source.BackupRunId,
            BackupDirectory = source.BackupDirectory,
            AlternateOutputPath = source.AlternateOutputPath,
            OutputArchivePath = source.OutputArchivePath,
            RecordsTruncated = recordsTruncated,
            TotalRecordCount = totalRecordCount,
            IncludedRecordCount = keepRecordCount,
            Summary = source.Summary,
            RunWarnings = source.RunWarnings,
            Plugins = clonedPlugins
        };
    }

    private static JsonReportEnvelope BuildEnvelope(
        JsonCleaningReportDocument document,
        int maxIncludedRecords,
        bool recordsTruncated,
        int totalRecordCount,
        int includedRecordCount)
    {
        var report = document.Report;
        var remainingBudget = maxIncludedRecords;
        var plugins = new List<JsonPluginEntry>(report.Results.Count);
        var totalEmptyGroupsRemoved = 0;
        var totalWarnings = report.RunWarnings.Count;

        foreach (var result in report.Results)
        {
            totalEmptyGroupsRemoved += result.EmptyGroupsRemoved;
            totalWarnings += result.Warnings.Count;

            List<JsonFindingEntry> findings;
            if (remainingBudget <= 0 || result.Findings.Count == 0)
            {
                findings = [];
            }
            else if (result.Findings.Count <= remainingBudget)
            {
                findings = new List<JsonFindingEntry>(result.Findings.Count);
                foreach (var finding in result.Findings)
                {
                    findings.Add(ToJsonFinding(finding));
                }

                remainingBudget -= result.Findings.Count;
            }
            else
            {
                findings = new List<JsonFindingEntry>(remainingBudget);
                for (var i = 0; i < remainingBudget; i++)
                {
                    findings.Add(ToJsonFinding(result.Findings[i]));
                }

                remainingBudget = 0;
            }

            plugins.Add(new JsonPluginEntry
            {
                Plugin = result.Plugin,
                Status = result.Status,
                ItmCount = result.ItmCount,
                UdrCount = result.UdrCount,
                DeletedNavmeshCount = result.DeletedNavmeshCount,
                EmptyGroupsRemoved = result.EmptyGroupsRemoved,
                PassesExecuted = result.PassesExecuted,
                PreCleanCrc32 = result.PreCleanCrc32,
                PostCleanCrc32 = result.PostCleanCrc32,
                OverwroteExistingOutput = result.OverwroteExistingOutput,
                LootStatus = result.LootStatus,
                LootComparison = result.LootComparison is null ? null : ToJsonLootComparison(result.LootComparison),
                SkipReason = result.SkipReason,
                ErrorMessage = result.ErrorMessage,
                Duration = result.Duration,
                Warnings = result.Warnings.Select(ToJsonWarning).ToList(),
                Records = findings
            });
        }

        return new JsonReportEnvelope
        {
            SchemaVersion = JsonCleaningReportDocument.CurrentSchemaVersion,
            RunId = report.RunId,
            TargetGame = report.TargetGame,
            Mode = report.Mode,
            DataDirectory = report.DataDirectory,
            StartedAtUtc = report.StartedAtUtc.ToUniversalTime(),
            CompletedAtUtc = report.CompletedAtUtc.ToUniversalTime(),
            Duration = report.Duration,
            WasCancelled = report.WasCancelled,
            FatalError = report.FatalError,
            AppVersion = document.AppVersion,
            EnvironmentBadge = document.EnvironmentBadge,
            BackupRunId = document.BackupRunId,
            BackupDirectory = report.BackupDirectory,
            AlternateOutputPath = report.AlternateOutputPath,
            OutputArchivePath = document.OutputArchivePath,
            RecordsTruncated = recordsTruncated,
            TotalRecordCount = totalRecordCount,
            IncludedRecordCount = includedRecordCount,
            Summary = new JsonReportSummary
            {
                TotalPlugins = report.Results.Count,
                CleanedCount = report.CleanedCount,
                WouldCleanCount = report.WouldCleanCount,
                AlreadyCleanCount = report.AlreadyCleanCount,
                SkippedCount = report.SkippedCount,
                FailedCount = report.FailedCount,
                CancelledCount = report.CancelledCount,
                NotRunCount = report.NotRunCount,
                TotalItms = report.TotalItms,
                TotalUdrs = report.TotalUdrs,
                TotalDeletedNavmeshes = report.TotalDeletedNavmeshes,
                TotalEmptyGroupsRemoved = totalEmptyGroupsRemoved,
                TotalWarnings = totalWarnings
            },
            RunWarnings = report.RunWarnings.Select(ToJsonWarning).ToList(),
            Plugins = plugins
        };
    }

    private static JsonCleaningReportDocument ConvertEnvelopeToDocument(JsonReportEnvelope envelope)
    {
        if (envelope.SchemaVersion != JsonCleaningReportDocument.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported Cleaning Report schemaVersion '{envelope.SchemaVersion}' (expected {JsonCleaningReportDocument.CurrentSchemaVersion}).");
        }

        if (envelope.RunId == Guid.Empty)
        {
            throw new InvalidDataException("Cleaning Report JSON has an empty 'runId'.");
        }

        if (!Enum.IsDefined(envelope.TargetGame))
        {
            throw new InvalidDataException($"Cleaning Report JSON has an unsupported 'targetGame' value '{envelope.TargetGame}'.");
        }

        if (!Enum.IsDefined(envelope.Mode))
        {
            throw new InvalidDataException($"Cleaning Report JSON has an unsupported 'mode' value '{envelope.Mode}'.");
        }

        if (envelope.DataDirectory is null)
        {
            throw new InvalidDataException("Cleaning Report JSON is missing a 'dataDirectory' property.");
        }

        if (envelope.TotalRecordCount < 0 || envelope.IncludedRecordCount < 0)
        {
            throw new InvalidDataException("Cleaning Report JSON contains negative record counts.");
        }

        if (envelope.Plugins is null)
        {
            throw new InvalidDataException("Cleaning Report JSON is missing a valid 'plugins' array.");
        }

        var results = new List<PluginCleaningResult>(envelope.Plugins.Count);
        var actualIncludedRecords = 0;

        foreach (var entry in envelope.Plugins)
        {
            if (entry is null)
            {
                throw new InvalidDataException("Cleaning Report JSON contains a null Plugin entry.");
            }

            if (entry.Plugin.IsNull)
            {
                throw new InvalidDataException("Cleaning Report JSON contains an empty or invalid Plugin key.");
            }

            if (!Enum.IsDefined(entry.Status))
            {
                throw new InvalidDataException($"Cleaning Report JSON Plugin '{entry.Plugin.FileName}' has an unsupported status '{entry.Status}'.");
            }

            if (!Enum.IsDefined(entry.LootStatus))
            {
                throw new InvalidDataException($"Cleaning Report JSON Plugin '{entry.Plugin.FileName}' has an unsupported lootStatus '{entry.LootStatus}'.");
            }

            if (entry.ItmCount < 0
                || entry.UdrCount < 0
                || entry.DeletedNavmeshCount < 0
                || entry.EmptyGroupsRemoved < 0
                || entry.PassesExecuted < 0)
            {
                throw new InvalidDataException($"Cleaning Report JSON Plugin '{entry.Plugin.FileName}' contains negative counts.");
            }

            var findings = (entry.Records ?? []).Select(FromJsonFinding).ToArray();
            actualIncludedRecords += findings.Length;

            results.Add(new PluginCleaningResult
            {
                Plugin = entry.Plugin,
                Status = entry.Status,
                ItmCount = entry.ItmCount,
                UdrCount = entry.UdrCount,
                DeletedNavmeshCount = entry.DeletedNavmeshCount,
                EmptyGroupsRemoved = entry.EmptyGroupsRemoved,
                PassesExecuted = entry.PassesExecuted,
                PreCleanCrc32 = entry.PreCleanCrc32,
                PostCleanCrc32 = entry.PostCleanCrc32,
                OverwroteExistingOutput = entry.OverwroteExistingOutput,
                LootStatus = entry.LootStatus,
                LootComparison = entry.LootComparison is null ? null : FromJsonLootComparison(entry.LootComparison),
                SkipReason = entry.SkipReason,
                ErrorMessage = entry.ErrorMessage,
                Duration = entry.Duration,
                Warnings = (entry.Warnings ?? []).Select(FromJsonWarning).ToArray(),
                Findings = findings
            });
        }

        var report = new CleaningRunReport
        {
            RunId = envelope.RunId,
            TargetGame = envelope.TargetGame,
            Mode = envelope.Mode,
            DataDirectory = envelope.DataDirectory,
            StartedAtUtc = envelope.StartedAtUtc.ToUniversalTime(),
            CompletedAtUtc = envelope.CompletedAtUtc.ToUniversalTime(),
            WasCancelled = envelope.WasCancelled,
            FatalError = envelope.FatalError,
            BackupDirectory = envelope.BackupDirectory,
            AlternateOutputPath = envelope.AlternateOutputPath,
            Results = results,
            RunWarnings = (envelope.RunWarnings ?? []).Select(FromJsonWarning).ToArray()
        };

        var totalRecordCount = Math.Max(envelope.TotalRecordCount, actualIncludedRecords);
        return new JsonCleaningReportDocument
        {
            SchemaVersion = JsonCleaningReportDocument.CurrentSchemaVersion,
            Report = report,
            AppVersion = envelope.AppVersion,
            EnvironmentBadge = envelope.EnvironmentBadge,
            BackupRunId = envelope.BackupRunId,
            OutputArchivePath = envelope.OutputArchivePath,
            RecordsTruncated = envelope.RecordsTruncated,
            TotalRecordCount = totalRecordCount,
            IncludedRecordCount = actualIncludedRecords
        };
    }

    private static int CountTotalFindings(IReadOnlyList<PluginCleaningResult> results)
    {
        var total = 0;
        foreach (var result in results)
        {
            total += result.Findings.Count;
        }

        return total;
    }

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsZipFilePath(string? path)
        => !string.IsNullOrWhiteSpace(path)
            && path.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static JsonLootComparisonEntry ToJsonLootComparison(LootCleaningComparison source)
        => new()
        {
            PreCleanCrc32 = source.PreCleanCrc32,
            PostCleanCrc32 = source.PostCleanCrc32,
            PreCleanStatus = source.PreCleanStatus,
            PreCleanUnknownReason = source.PreCleanUnknownReason,
            ExpectedItmCount = source.ExpectedItmCount,
            ExpectedUdrCount = source.ExpectedUdrCount,
            ExpectedNavCount = source.ExpectedNavCount,
            PreCleanUtility = source.PreCleanUtility,
            PreCleanDetail = source.PreCleanDetail,
            PreCleanRequiresManualFix = source.PreCleanRequiresManualFix,
            PostCleanStatus = source.PostCleanStatus,
            PostCleanUnknownReason = source.PostCleanUnknownReason,
            PostCleanUtility = source.PostCleanUtility,
            CountsDivergedFromLoot = source.CountsDivergedFromLoot,
            InformationalNote = source.InformationalNote
        };

    private static LootCleaningComparison FromJsonLootComparison(JsonLootComparisonEntry source)
        => new()
        {
            PreCleanCrc32 = source.PreCleanCrc32,
            PostCleanCrc32 = source.PostCleanCrc32,
            PreCleanStatus = source.PreCleanStatus,
            PreCleanUnknownReason = source.PreCleanUnknownReason,
            ExpectedItmCount = source.ExpectedItmCount,
            ExpectedUdrCount = source.ExpectedUdrCount,
            ExpectedNavCount = source.ExpectedNavCount,
            PreCleanUtility = source.PreCleanUtility,
            PreCleanDetail = source.PreCleanDetail,
            PreCleanRequiresManualFix = source.PreCleanRequiresManualFix,
            PostCleanStatus = source.PostCleanStatus,
            PostCleanUnknownReason = source.PostCleanUnknownReason,
            PostCleanUtility = source.PostCleanUtility,
            CountsDivergedFromLoot = source.CountsDivergedFromLoot,
            InformationalNote = source.InformationalNote
        };

    private static JsonWarningEntry ToJsonWarning(CleaningWarning source)
        => new()
        {
            Category = source.Category,
            Message = source.Message,
            Record = source.Record is null ? null : ToJsonRecordIdentity(source.Record),
            PassNumber = source.PassNumber,
            Detail = source.Detail
        };

    private static CleaningWarning FromJsonWarning(JsonWarningEntry source)
    {
        if (source is null)
        {
            throw new InvalidDataException("Cleaning Report JSON contains a null warning entry.");
        }

        if (!Enum.IsDefined(source.Category))
        {
            throw new InvalidDataException($"Cleaning Report JSON contains an unsupported warning category '{source.Category}'.");
        }

        return new CleaningWarning(
            source.Category,
            source.Message ?? string.Empty,
            source.Record is null ? null : FromJsonRecordIdentity(source.Record),
            source.PassNumber,
            source.Detail);
    }

    private static JsonFindingEntry ToJsonFinding(CleaningFinding source)
        => new()
        {
            Category = source.Category,
            PassNumber = source.PassNumber,
            Record = source.Record is null ? null : ToJsonRecordIdentity(source.Record),
            Action = source.Action,
            Detail = source.Detail
        };

    private static CleaningFinding FromJsonFinding(JsonFindingEntry source)
    {
        if (source is null)
        {
            throw new InvalidDataException("Cleaning Report JSON contains a null record finding entry.");
        }

        if (!Enum.IsDefined(source.Category))
        {
            throw new InvalidDataException($"Cleaning Report JSON contains an unsupported finding category '{source.Category}'.");
        }

        if (!Enum.IsDefined(source.Action))
        {
            throw new InvalidDataException($"Cleaning Report JSON contains an unsupported finding action '{source.Action}'.");
        }

        return new CleaningFinding(
            source.Category,
            source.PassNumber,
            source.Record is null ? null : FromJsonRecordIdentity(source.Record),
            source.Action,
            source.Detail);
    }

    private static JsonRecordIdentityEntry ToJsonRecordIdentity(RecordIdentity source)
        => new()
        {
            OriginatingPlugin = source.OriginatingPlugin,
            FormId = source.FormId,
            Signature = source.Signature,
            EditorId = source.EditorId
        };

    private static RecordIdentity FromJsonRecordIdentity(JsonRecordIdentityEntry source)
    {
        if (source.OriginatingPlugin.IsNull)
        {
            throw new InvalidDataException("Cleaning Report JSON record identity is missing a valid 'originatingPlugin'.");
        }

        if (string.IsNullOrWhiteSpace(source.Signature))
        {
            throw new InvalidDataException("Cleaning Report JSON record identity is missing a valid 'signature'.");
        }

        return new RecordIdentity(
            source.OriginatingPlugin,
            source.FormId,
            source.Signature,
            source.EditorId);
    }

    private sealed class JsonReportEnvelope
    {
        public int SchemaVersion { get; init; }
        public Guid RunId { get; init; }
        public TargetGame TargetGame { get; init; }
        public CleaningMode Mode { get; init; }
        public string? DataDirectory { get; init; }
        public DateTimeOffset StartedAtUtc { get; init; }
        public DateTimeOffset CompletedAtUtc { get; init; }
        public TimeSpan Duration { get; init; }
        public bool WasCancelled { get; init; }
        public string? FatalError { get; init; }
        public string? AppVersion { get; init; }
        public string? EnvironmentBadge { get; init; }
        public Guid? BackupRunId { get; init; }
        public string? BackupDirectory { get; init; }
        public string? AlternateOutputPath { get; init; }
        public string? OutputArchivePath { get; init; }
        public bool RecordsTruncated { get; init; }
        public int TotalRecordCount { get; init; }
        public int IncludedRecordCount { get; init; }
        public JsonReportSummary? Summary { get; init; }
        public List<JsonWarningEntry>? RunWarnings { get; init; }
        public List<JsonPluginEntry>? Plugins { get; init; }
    }

    private sealed class JsonReportSummary
    {
        public int TotalPlugins { get; init; }
        public int CleanedCount { get; init; }
        public int WouldCleanCount { get; init; }
        public int AlreadyCleanCount { get; init; }
        public int SkippedCount { get; init; }
        public int FailedCount { get; init; }
        public int CancelledCount { get; init; }
        public int NotRunCount { get; init; }
        public int TotalItms { get; init; }
        public int TotalUdrs { get; init; }
        public int TotalDeletedNavmeshes { get; init; }
        public int TotalEmptyGroupsRemoved { get; init; }
        public int TotalWarnings { get; init; }
    }

    private sealed class JsonPluginEntry
    {
        public PluginKey Plugin { get; init; }
        public CleaningStatus Status { get; init; }
        public int ItmCount { get; init; }
        public int UdrCount { get; init; }
        public int DeletedNavmeshCount { get; init; }
        public int EmptyGroupsRemoved { get; init; }
        public int PassesExecuted { get; init; }

        [JsonConverter(typeof(NullableHexUInt32JsonConverter))]
        public uint? PreCleanCrc32 { get; init; }

        [JsonConverter(typeof(NullableHexUInt32JsonConverter))]
        public uint? PostCleanCrc32 { get; init; }

        public bool OverwroteExistingOutput { get; init; }
        public LootCleaningStatus LootStatus { get; init; }
        public JsonLootComparisonEntry? LootComparison { get; init; }
        public string? SkipReason { get; init; }
        public string? ErrorMessage { get; init; }
        public TimeSpan Duration { get; init; }
        public List<JsonWarningEntry>? Warnings { get; init; }
        public List<JsonFindingEntry>? Records { get; init; }
    }

    private sealed class JsonLootComparisonEntry
    {
        [JsonConverter(typeof(NullableHexUInt32JsonConverter))]
        public uint? PreCleanCrc32 { get; init; }

        [JsonConverter(typeof(NullableHexUInt32JsonConverter))]
        public uint? PostCleanCrc32 { get; init; }

        public LootCleaningStatus PreCleanStatus { get; init; }
        public LootUnknownReason? PreCleanUnknownReason { get; init; }
        public uint? ExpectedItmCount { get; init; }
        public uint? ExpectedUdrCount { get; init; }
        public uint? ExpectedNavCount { get; init; }
        public string? PreCleanUtility { get; init; }
        public string? PreCleanDetail { get; init; }
        public bool PreCleanRequiresManualFix { get; init; }
        public LootCleaningStatus? PostCleanStatus { get; init; }
        public LootUnknownReason? PostCleanUnknownReason { get; init; }
        public string? PostCleanUtility { get; init; }
        public bool CountsDivergedFromLoot { get; init; }
        public string? InformationalNote { get; init; }
    }

    private sealed class JsonWarningEntry
    {
        public CleaningWarningCategory Category { get; init; }
        public string? Message { get; init; }
        public JsonRecordIdentityEntry? Record { get; init; }
        public int? PassNumber { get; init; }
        public string? Detail { get; init; }
    }

    private sealed class JsonFindingEntry
    {
        public CleaningFindingCategory Category { get; init; }
        public int PassNumber { get; init; }
        public JsonRecordIdentityEntry? Record { get; init; }
        public CleaningFindingAction Action { get; init; }
        public string? Detail { get; init; }
    }

    private sealed class JsonRecordIdentityEntry
    {
        public PluginKey OriginatingPlugin { get; init; }

        [JsonConverter(typeof(HexUInt32JsonConverter))]
        public uint FormId { get; init; }

        public string? Signature { get; init; }
        public string? EditorId { get; init; }
    }

    private sealed class UtcIso8601DateTimeOffsetJsonConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected ISO-8601 timestamp string, found {reader.TokenType}.");
            }

            var raw = reader.GetString();
            if (string.IsNullOrWhiteSpace(raw)
                || !DateTimeOffset.TryParse(
                    raw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                    out var parsed))
            {
                throw new JsonException($"Invalid UTC ISO-8601 timestamp '{raw}'.");
            }

            return parsed.ToUniversalTime();
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
            => writer.WriteStringValue(
                value.ToUniversalTime().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", CultureInfo.InvariantCulture));
    }

    private sealed class PluginKeyJsonConverter : JsonConverter<PluginKey>
    {
        public override PluginKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected Plugin filename string, found {reader.TokenType}.");
            }

            var raw = reader.GetString();
            if (!PluginKey.TryParse(raw, out var key))
            {
                throw new JsonException($"Invalid Bethesda Plugin filename '{raw}'.");
            }

            return key;
        }

        public override void Write(Utf8JsonWriter writer, PluginKey value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.FileName);
    }

    private sealed class NullableHexUInt32JsonConverter : JsonConverter<uint?>
    {
        public override uint? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return null;
            }

            return HexUInt32JsonConverter.ReadUInt32Hex(ref reader);
        }

        public override void Write(Utf8JsonWriter writer, uint? value, JsonSerializerOptions options)
        {
            if (!value.HasValue)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStringValue($"0x{value.Value:X8}");
        }
    }

    private sealed class HexUInt32JsonConverter : JsonConverter<uint>
    {
        public override uint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadUInt32Hex(ref reader);

        public override void Write(Utf8JsonWriter writer, uint value, JsonSerializerOptions options)
            => writer.WriteStringValue($"0x{value:X8}");

        internal static uint ReadUInt32Hex(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetUInt32(out var numeric))
            {
                return numeric;
            }

            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected 0xXXXXXXXX hex string, found {reader.TokenType}.");
            }

            var raw = reader.GetString()?.Trim();
            if (string.IsNullOrEmpty(raw)
                || !raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                throw new JsonException($"Expected '0x'-prefixed hexadecimal value, found '{raw}'.");
            }

            var digits = raw[2..];
            if (digits.Length is 0 or > 8
                || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed))
            {
                throw new JsonException($"Invalid 32-bit hexadecimal value '{raw}'.");
            }

            return parsed;
        }
    }
}
