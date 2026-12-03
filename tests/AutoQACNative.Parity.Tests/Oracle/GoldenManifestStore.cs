using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Loads, saves, and verifies committed JSON <see cref="GoldenManifest"/> files under
/// <c>Goldens/&lt;TargetGame&gt;/&lt;fixtureId&gt;.golden.json</c>.
/// </summary>
public sealed class GoldenManifestStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string GoldensRootDirectory { get; }

    public GoldenManifestStore(string? goldensRootDirectory = null)
    {
        GoldensRootDirectory = string.IsNullOrWhiteSpace(goldensRootDirectory)
            ? ResolveDefaultGoldensRoot()
            : Path.GetFullPath(goldensRootDirectory);
    }

    public string GetManifestPath(TargetGame targetGame, string fixtureId)
    {
        ValidateFixtureId(fixtureId);
        return Path.Combine(GoldensRootDirectory, targetGame.ToString(), $"{fixtureId}.golden.json");
    }

    public bool Exists(TargetGame targetGame, string fixtureId)
        => File.Exists(GetManifestPath(targetGame, fixtureId));

    public bool TryLoad(TargetGame targetGame, string fixtureId, [NotNullWhen(true)] out GoldenManifest? manifest)
    {
        var path = GetManifestPath(targetGame, fixtureId);
        if (!File.Exists(path))
        {
            manifest = null;
            return false;
        }

        manifest = LoadFromPath(path);
        return true;
    }

    public GoldenManifest Load(TargetGame targetGame, string fixtureId)
    {
        var path = GetManifestPath(targetGame, fixtureId);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Golden manifest not found at '{path}'. Capture manifests via AUTOQAC_UPDATE_GOLDENS=1.",
                path);
        }

        return LoadFromPath(path);
    }

    public string Save(GoldenManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ValidateFixtureId(manifest.FixtureId);

        var canonical = manifest.Canonicalize();
        var path = GetManifestPath(canonical.TargetGame, canonical.FixtureId);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = SerializeDeterministic(canonical);
        File.WriteAllText(path, json, Utf8NoBom);
        return path;
    }

    public static string SerializeDeterministic(GoldenManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var canonical = manifest.Canonicalize();
        var raw = JsonSerializer.Serialize(canonical, JsonOptions);
        return raw.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    public static GoldenManifest Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<GoldenManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Golden manifest JSON deserialized to null.");
    }

    /// <summary>
    /// Verifies that the materialized fixture's <c>fixtureInputSha256</c> matches the committed manifest.
    /// Returns a hard <see cref="ParityViolation"/> instructing how to refresh via <c>AUTOQAC_UPDATE_GOLDENS=1</c>
    /// on drift.
    /// </summary>
    public static ParityViolation? VerifyInputHash(GoldenManifest manifest, string actualFixtureInputSha256)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(actualFixtureInputSha256);

        if (string.Equals(manifest.FixtureInputSha256, actualFixtureInputSha256, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new ParityViolation(
            ParityLayer.GoldenManifest,
            "GOLDEN_INPUT_SHA256_DRIFT",
            $"Fixture '{manifest.FixtureId}' ({manifest.TargetGame}) input SHA-256 drifted from committed golden manifest. "
            + $"Expected '{manifest.FixtureInputSha256}', actual '{actualFixtureInputSha256.ToLowerInvariant()}'. "
            + "Re-run the live xEdit Parity suite with AUTOQAC_UPDATE_GOLDENS=1 to refresh the committed golden manifest.",
            FieldOrSubrecord: "fixtureInputSha256",
            AutoQacValue: actualFixtureInputSha256.ToLowerInvariant(),
            XEditValue: manifest.FixtureInputSha256);
    }

    /// <summary>
    /// Verifies AutoQACNative's cleaning outcome, post-clean structural snapshot, and repaired UDR
    /// field-level assertions against a committed <see cref="GoldenManifest"/>.
    /// </summary>
    public static ParityVerdict VerifyAgainstGolden(
        GoldenManifest manifest,
        string actualFixtureInputSha256,
        PluginCleaningResult autoQacResult,
        PluginStructuralSnapshot? autoQacPostCleanSnapshot,
        IReadOnlyList<RepairedUdrAssertion>? autoQacRepairedUdrs,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(actualFixtureInputSha256);
        ArgumentNullException.ThrowIfNull(autoQacResult);

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        // 1. Schema version check
        if (manifest.SchemaVersion != GoldenManifest.CurrentSchemaVersion)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_SCHEMA_VERSION_MISMATCH",
                $"Golden manifest '{manifest.FixtureId}' has schemaVersion={manifest.SchemaVersion}, expected {GoldenManifest.CurrentSchemaVersion}.",
                FieldOrSubrecord: "schemaVersion",
                AutoQacValue: GoldenManifest.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture),
                XEditValue: manifest.SchemaVersion.ToString(CultureInfo.InvariantCulture)));
        }

        // 2. fixtureInputSha256 drift guard (hard fail)
        var driftViolation = VerifyInputHash(manifest, actualFixtureInputSha256);
        if (driftViolation is not null)
        {
            violations.Add(driftViolation);
        }

        // Merge manifest deliberate divergences with caller options
        var effectiveOptions = MergeOptions(manifest, options);

        // 3. Layer 1 outcome verification via synthetic XEditLogParseResult representing the golden verdict
        var goldenAsXEditLog = new XEditLogParseResult
        {
            XEditVersion = manifest.XEditVersion,
            TotalItmCount = manifest.ItmCount,
            TotalUdrCount = manifest.UdrCount,
            DeletedNavmeshCount = manifest.DeletedNavmeshCount,
            UnundeletableReferenceCount = manifest.UnundeletableReferenceCount,
            FileModified = manifest.Modified,
            FinishedCleanly = true
        };

        var outcomeResult = OutcomeParityChecker.Compare(autoQacResult, goldenAsXEditLog, effectiveOptions);
        violations.AddRange(outcomeResult.Violations);
        divergences.AddRange(outcomeResult.Divergences);

        if (effectiveOptions.HasDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed))
        {
            return new ParityVerdict
            {
                TargetGame = manifest.TargetGame,
                Plugin = autoQacResult.Plugin,
                OutcomeResult = outcomeResult,
                RecordedDivergences = divergences,
                Violations = violations
            };
        }

        // 4. Layer 2 structural snapshot verification
        StructuralParityResult? structuralResult = null;
        if (autoQacPostCleanSnapshot is not null)
        {
            var goldenSnapshot = new PluginStructuralSnapshot
            {
                Plugin = autoQacPostCleanSnapshot.Plugin,
                TargetGame = manifest.TargetGame,
                SurvivingRecords = manifest.SurvivingRecords,
                // Golden manifest does not constrain top-level GRUP order (TopLevelGrupOrder is allowed);
                // pass AutoQAC's top-level GRUP order so only surviving records, empty GRUPs, and TES4 are strictly compared.
                TopLevelGrupOrder = autoQacPostCleanSnapshot.TopLevelGrupOrder,
                EmptyGrupCount = 0,
                Tes4 = manifest.Tes4
            };

            structuralResult = StructuralParityChecker.Compare(autoQacPostCleanSnapshot, goldenSnapshot, effectiveOptions);
            violations.AddRange(structuralResult.Violations);
            divergences.AddRange(structuralResult.Divergences);
        }

        // 5. Repaired UDR field-level assertions verification
        if (autoQacRepairedUdrs is not null)
        {
            VerifyRepairedUdrs(
                manifest.RepairedUdrs,
                autoQacRepairedUdrs,
                autoQacResult,
                effectiveOptions,
                violations,
                divergences);
        }

        return new ParityVerdict
        {
            TargetGame = manifest.TargetGame,
            Plugin = autoQacResult.Plugin,
            OutcomeResult = outcomeResult,
            StructuralResult = structuralResult,
            RecordedDivergences = divergences,
            Violations = violations
        };
    }

    /// <summary>
    /// Verifies an additional non-primary plugin cleaned in a multi-plugin queue fixture against its
    /// captured <see cref="GoldenPluginVerdict"/> entry.
    /// </summary>
    public static ParityVerdict VerifyAdditionalPluginAgainstGolden(
        TargetGame targetGame,
        string xEditVersion,
        GoldenPluginVerdict expectedPluginVerdict,
        PluginCleaningResult autoQacResult,
        PluginStructuralSnapshot? autoQacPostCleanSnapshot,
        IReadOnlyList<RepairedUdrAssertion>? autoQacRepairedUdrs,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(expectedPluginVerdict);
        ArgumentNullException.ThrowIfNull(autoQacResult);

        var effectiveOptions = options ?? OracleComparisonOptions.Default;
        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();

        var goldenAsXEditLog = new XEditLogParseResult
        {
            XEditVersion = xEditVersion,
            TotalItmCount = expectedPluginVerdict.ItmCount,
            TotalUdrCount = expectedPluginVerdict.UdrCount,
            DeletedNavmeshCount = expectedPluginVerdict.DeletedNavmeshCount,
            UnundeletableReferenceCount = expectedPluginVerdict.UnundeletableReferenceCount,
            FileModified = expectedPluginVerdict.Modified,
            FinishedCleanly = true
        };

        var outcomeResult = OutcomeParityChecker.Compare(autoQacResult, goldenAsXEditLog, effectiveOptions);
        violations.AddRange(outcomeResult.Violations);
        divergences.AddRange(outcomeResult.Divergences);

        StructuralParityResult? structuralResult = null;
        if (autoQacPostCleanSnapshot is not null)
        {
            var goldenSnapshot = new PluginStructuralSnapshot
            {
                Plugin = autoQacPostCleanSnapshot.Plugin,
                TargetGame = targetGame,
                SurvivingRecords = expectedPluginVerdict.SurvivingRecords,
                TopLevelGrupOrder = autoQacPostCleanSnapshot.TopLevelGrupOrder,
                EmptyGrupCount = 0,
                Tes4 = expectedPluginVerdict.Tes4
            };

            structuralResult = StructuralParityChecker.Compare(autoQacPostCleanSnapshot, goldenSnapshot, effectiveOptions);
            violations.AddRange(structuralResult.Violations);
            divergences.AddRange(structuralResult.Divergences);
        }

        if (autoQacRepairedUdrs is not null)
        {
            VerifyRepairedUdrs(
                expectedPluginVerdict.RepairedUdrs,
                autoQacRepairedUdrs,
                autoQacResult,
                effectiveOptions,
                violations,
                divergences);
        }

        return new ParityVerdict
        {
            TargetGame = targetGame,
            Plugin = autoQacResult.Plugin,
            OutcomeResult = outcomeResult,
            StructuralResult = structuralResult,
            RecordedDivergences = divergences,
            Violations = violations
        };
    }

    private static void VerifyRepairedUdrs(
        IReadOnlyList<RepairedUdrAssertion> expectedUdrs,
        IReadOnlyList<RepairedUdrAssertion> actualUdrs,
        PluginCleaningResult autoQacResult,
        OracleComparisonOptions options,
        List<ParityViolation> violations,
        List<RecordedDivergence> divergences)
    {
        var expectedByKey = expectedUdrs.ToDictionary(static u => u.FormKey, StringComparer.OrdinalIgnoreCase);
        var actualByKey = actualUdrs.ToDictionary(static u => u.FormKey, StringComparer.OrdinalIgnoreCase);

        var localizedSkippedFormKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var warning in autoQacResult.Warnings)
        {
            if (warning.Category == CleaningWarningCategory.LocalizedMapMarkerSkipped && warning.Record is { } rec)
            {
                localizedSkippedFormKeys.Add(SurvivingRecordKey.FormatCanonicalFormKey(rec.OriginatingPlugin, rec.FormId));
            }
        }

        foreach (var (key, expected) in expectedByKey)
        {
            if (!actualByKey.TryGetValue(key, out var actual))
            {
                if (options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
                    && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard, key)
                    && localizedSkippedFormKeys.Contains(key))
                {
                    divergences.Add(RecordedDivergence.Deliberate(
                        ParityLayer.GoldenManifest,
                        FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                        $"Localized MapMarker UDR {key} omitted from AutoQACNative repaired UDRs as expected.",
                        recordKey: key));
                }
                else
                {
                    violations.Add(new ParityViolation(
                        ParityLayer.GoldenManifest,
                        "GOLDEN_REPAIRED_UDR_MISSING",
                        $"Golden manifest expects repaired UDR [{expected.Signature}] {key}, but AutoQACNative did not repair it.",
                        RecordKey: key,
                        AutoQacValue: "<not repaired>",
                        XEditValue: expected.Signature));
                }

                continue;
            }

            CompareUdrAssertionFields(actual, expected, violations);
        }

        foreach (var (key, actual) in actualByKey)
        {
            if (!expectedByKey.ContainsKey(key))
            {
                violations.Add(new ParityViolation(
                    ParityLayer.GoldenManifest,
                    "GOLDEN_REPAIRED_UDR_UNEXPECTED",
                    $"AutoQACNative repaired UDR [{actual.Signature}] {key} which is not present in the golden manifest.",
                    RecordKey: key,
                    AutoQacValue: actual.Signature,
                    XEditValue: "<not in golden>"));
            }
        }
    }

    private static void CompareUdrAssertionFields(
        RepairedUdrAssertion actual,
        RepairedUdrAssertion expected,
        List<ParityViolation> violations)
    {
        if (!string.Equals(actual.Signature, expected.Signature, StringComparison.Ordinal))
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_SIGNATURE_MISMATCH",
                $"Repaired UDR {actual.FormKey} signature mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "Signature",
                AutoQacValue: actual.Signature,
                XEditValue: expected.Signature));
        }

        if (actual.IsPersistent != expected.IsPersistent)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_PERSISTENT_MISMATCH",
                $"Repaired UDR {actual.FormKey} IsPersistent mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "IsPersistent",
                AutoQacValue: actual.IsPersistent.ToString(),
                XEditValue: expected.IsPersistent.ToString()));
        }

        if (!AreNullableFloatsEqual(actual.PositionZ, expected.PositionZ))
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_POSITION_Z_MISMATCH",
                $"Repaired UDR {actual.FormKey} PositionZ mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "PositionZ",
                AutoQacValue: actual.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<null>",
                XEditValue: expected.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<null>"));
        }

        if (actual.InitiallyDisabled != expected.InitiallyDisabled)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_INITIALLY_DISABLED_MISMATCH",
                $"Repaired UDR {actual.FormKey} InitiallyDisabled mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "InitiallyDisabled",
                AutoQacValue: actual.InitiallyDisabled.ToString(),
                XEditValue: expected.InitiallyDisabled.ToString()));
        }

        if (actual.HasXtel != expected.HasXtel)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_XTEL_MISMATCH",
                $"Repaired UDR {actual.FormKey} HasXtel mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "HasXtel",
                AutoQacValue: actual.HasXtel.ToString(),
                XEditValue: expected.HasXtel.ToString()));
        }

        if (actual.XespParentFormId != expected.XespParentFormId)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_XESP_PARENT_MISMATCH",
                $"Repaired UDR {actual.FormKey} XespParentFormId mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "XespParentFormId",
                AutoQacValue: actual.XespParentFormId.HasValue ? $"0x{actual.XespParentFormId.Value:X8}" : "<null>",
                XEditValue: expected.XespParentFormId.HasValue ? $"0x{expected.XespParentFormId.Value:X8}" : "<null>"));
        }

        if (actual.XespFlags != expected.XespFlags)
        {
            violations.Add(new ParityViolation(
                ParityLayer.GoldenManifest,
                "GOLDEN_UDR_XESP_FLAGS_MISMATCH",
                $"Repaired UDR {actual.FormKey} XespFlags mismatch.",
                RecordKey: actual.FormKey,
                FieldOrSubrecord: "XespFlags",
                AutoQacValue: actual.XespFlags.HasValue ? $"0x{actual.XespFlags.Value:X2}" : "<null>",
                XEditValue: expected.XespFlags.HasValue ? $"0x{expected.XespFlags.Value:X2}" : "<null>"));
        }
    }

    private static OracleComparisonOptions MergeOptions(GoldenManifest manifest, OracleComparisonOptions? callerOptions)
    {
        var merged = new HashSet<FixtureDeliberateDivergenceKind>(manifest.DeliberateDivergences);
        if (callerOptions is not null)
        {
            foreach (var kind in callerOptions.DeliberateDivergences)
            {
                merged.Add(kind);
            }

            return callerOptions with { DeliberateDivergences = merged };
        }

        return new OracleComparisonOptions { DeliberateDivergences = merged };
    }

    private static bool AreNullableFloatsEqual(float? a, float? b)
    {
        if (!a.HasValue && !b.HasValue)
        {
            return true;
        }

        if (!a.HasValue || !b.HasValue)
        {
            return false;
        }

        if (a.Value == 0.0f && b.Value == 0.0f)
        {
            return true;
        }

        return BitConverter.SingleToInt32Bits(a.Value) == BitConverter.SingleToInt32Bits(b.Value);
    }

    private static GoldenManifest LoadFromPath(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        return Deserialize(json);
    }

    private static void ValidateFixtureId(string fixtureId)
    {
        if (string.IsNullOrWhiteSpace(fixtureId))
        {
            throw new ArgumentException("FixtureId must not be empty or whitespace.", nameof(fixtureId));
        }

        if (fixtureId.IndexOfAny(['\\', '/', ':']) >= 0 || fixtureId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"FixtureId '{fixtureId}' contains invalid path characters.", nameof(fixtureId));
        }
    }

    private static string ResolveDefaultGoldensRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var projectDir = Path.Combine(current.FullName, "tests", "AutoQACNative.Parity.Tests");
            if (Directory.Exists(projectDir))
            {
                return Path.Combine(projectDir, "Goldens");
            }

            if (File.Exists(Path.Combine(current.FullName, "AutoQACNative.Parity.Tests.csproj")))
            {
                return Path.Combine(current.FullName, "Goldens");
            }

            current = current.Parent;
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Goldens"));
    }
}
