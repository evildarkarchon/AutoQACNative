using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Input artifacts captured into a gitignored failure diagnostic bundle on failing parity tests.
/// </summary>
public sealed record FailureBundleRequest
{
    public required TargetGame TargetGame { get; init; }
    public required string CaseName { get; init; }
    public required PluginKey Plugin { get; init; }
    public byte[]? InputPluginBytes { get; init; }
    public string? InputPluginPath { get; init; }
    public byte[]? AutoQacOutputBytes { get; init; }
    public string? AutoQacOutputPath { get; init; }
    public byte[]? XEditOutputBytes { get; init; }
    public string? XEditOutputPath { get; init; }
    public string? XEditLogText { get; init; }
    public string? XEditRecleanLogText { get; init; }
    public PluginCleaningResult? AutoQacResult { get; init; }
    public CleaningRunReport? AutoQacRunReport { get; init; }
    public ParityVerdict? Verdict { get; init; }
    public string? DiffSummaryOverride { get; init; }
    public DateTimeOffset? TimestampUtc { get; init; }
}

/// <summary>
/// Writes self-contained failure diagnostic bundles under
/// <c>TestResults/parity-failures/&lt;TargetGame&gt;/&lt;SanitizedCaseName&gt;_&lt;yyyyMMdd_HHmmssfff&gt;/</c>
/// and returns the absolute bundle path so xUnit failure messages surface it directly.
/// </summary>
public sealed class FailureBundleWriter
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string FailuresRootDirectory { get; }

    public FailureBundleWriter(string? failuresRootDirectory = null)
    {
        FailuresRootDirectory = string.IsNullOrWhiteSpace(failuresRootDirectory)
            ? ResolveDefaultFailuresRoot()
            : Path.GetFullPath(failuresRootDirectory);
    }

    public string WriteBundle(FailureBundleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.CaseName))
        {
            throw new ArgumentException("CaseName must not be empty.", nameof(request));
        }

        if (request.Plugin.IsNull)
        {
            throw new ArgumentException("Plugin must not be null.", nameof(request));
        }

        var timestamp = (request.TimestampUtc ?? DateTimeOffset.UtcNow)
            .ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture);
        var sanitizedCase = SanitizeCaseName(request.CaseName);
        var bundleDir = Path.GetFullPath(Path.Combine(
            FailuresRootDirectory,
            request.TargetGame.ToString(),
            $"{sanitizedCase}_{timestamp}"));

        Directory.CreateDirectory(bundleDir);

        var ext = request.Plugin.Extension; // includes leading dot: .esp / .esm / .esl

        WritePluginArtifact(Path.Combine(bundleDir, $"input{ext}"), request.InputPluginBytes, request.InputPluginPath);
        WritePluginArtifact(Path.Combine(bundleDir, $"autoqac{ext}"), request.AutoQacOutputBytes, request.AutoQacOutputPath);
        WritePluginArtifact(Path.Combine(bundleDir, $"xedit{ext}"), request.XEditOutputBytes, request.XEditOutputPath);

        if (request.XEditLogText is not null)
        {
            File.WriteAllText(Path.Combine(bundleDir, "xedit.log"), request.XEditLogText, Utf8NoBom);
        }

        if (request.XEditRecleanLogText is not null)
        {
            File.WriteAllText(Path.Combine(bundleDir, "xedit-reclean.log"), request.XEditRecleanLogText, Utf8NoBom);
        }

        object? reportObject = (object?)request.AutoQacRunReport ?? request.AutoQacResult;
        if (reportObject is not null)
        {
            var reportJson = JsonSerializer.Serialize(reportObject, reportObject.GetType(), ReportJsonOptions);
            File.WriteAllText(Path.Combine(bundleDir, "autoqac-report.json"), reportJson + "\n", Utf8NoBom);
        }
        else
        {
            File.WriteAllText(Path.Combine(bundleDir, "autoqac-report.json"), "{}\n", Utf8NoBom);
        }

        var summaryText = request.DiffSummaryOverride
            ?? request.Verdict?.FormatDiffSummary()
            ?? $"Parity failure for {request.TargetGame} / {request.CaseName} ({request.Plugin.FileName}).";
        File.WriteAllText(Path.Combine(bundleDir, "diff-summary.txt"), summaryText, Utf8NoBom);

        return bundleDir;
    }

    public static string SanitizeCaseName(string caseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseName);

        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(caseName.Length);
        var lastWasUnderscore = false;

        foreach (var ch in caseName.Trim())
        {
            var isBad = char.IsWhiteSpace(ch)
                || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'
                || Array.IndexOf(invalidChars, ch) >= 0;

            if (isBad)
            {
                if (!lastWasUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastWasUnderscore = false;
            }
        }

        var sanitized = sb.ToString().Trim('_');
        if (sanitized.Length == 0)
        {
            return "case";
        }

        const int maxLength = 80;
        return sanitized.Length > maxLength ? sanitized[..maxLength].TrimEnd('_') : sanitized;
    }

    private static void WritePluginArtifact(string destinationPath, byte[]? rawBytes, string? sourcePath)
    {
        if (rawBytes is not null)
        {
            File.WriteAllBytes(destinationPath, rawBytes);
        }
        else if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
        }
    }

    private static string ResolveDefaultFailuresRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AutoQACNative.slnx")))
            {
                return Path.Combine(current.FullName, "TestResults", "parity-failures");
            }

            current = current.Parent;
        }

        return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "TestResults", "parity-failures"));
    }
}
