using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;
using Xunit;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Structured outcome of checking a detected xEdit version against the pinned baseline.
/// </summary>
public sealed record XEditVersionCheckResult(
    string ExpectedVersion,
    string? DetectedVersion,
    bool IsMatch,
    string? WarningMessage,
    bool ShouldFail,
    string? FailureMessage);

/// <summary>
/// Fail-closed gating and xEdit baseline version enforcement helpers for parity tests.
/// </summary>
public static class ParityGate
{
    public const string BaselineXEditVersion = "4.1.5s";

    /// <summary>
    /// Dynamically skips the current xUnit v3 test via <see cref="Assert.Skip(string)"/> unless
    /// <see cref="ParityConfig.ParityRequired"/> (<c>AUTOQAC_PARITY_REQUIRED=1</c>) is enabled,
    /// in which case a fail-closed <see cref="InvalidOperationException"/> is thrown.
    /// </summary>
    [DoesNotReturn]
    public static void SkipOrFailIfRequired(ParityConfig config, string reason)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (config.ParityRequired)
        {
            throw new InvalidOperationException(
                $"Parity requirement enforced ({ParityConfigLoader.EnvParityRequired}=1): {reason}");
        }

        Assert.Skip(reason);
    }

    /// <summary>
    /// Resolves the configured xEdit executable path for <paramref name="game"/> and validates it exists on disk,
    /// skipping or failing via <see cref="SkipOrFailIfRequired"/> when absent.
    /// </summary>
    public static string RequireXEditExecutablePath(ParityConfig config, TargetGame game)
    {
        ArgumentNullException.ThrowIfNull(config);

        var path = config.ResolveXEditPath(game);
        if (string.IsNullOrWhiteSpace(path))
        {
            var gameEnv = game == TargetGame.SkyrimSE
                ? ParityConfigLoader.EnvSseEditPath
                : ParityConfigLoader.EnvFo4EditPath;

            SkipOrFailIfRequired(
                config,
                $"No xEdit executable configured for {game}. Set {ParityConfigLoader.EnvXEditPath}, {gameEnv}, or configure {ParityConfig.DefaultConfigFileName}.");
        }

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            SkipOrFailIfRequired(
                config,
                $"Configured xEdit executable for {game} does not exist at '{fullPath}'.");
        }

        return fullPath;
    }

    /// <summary>
    /// Validates a detected xEdit version string against <see cref="BaselineXEditVersion"/> (<c>4.1.5s</c>).
    /// Warns on mismatch in normal mode; fails when <see cref="ParityConfig.StrictXEditVersion"/> is enabled
    /// or when capturing goldens without <see cref="ParityConfig.AllowNonBaselineGoldens"/>.
    /// </summary>
    public static XEditVersionCheckResult ValidateXEditVersion(
        ParityConfig config,
        string? detectedVersion,
        bool isGoldenCapture = false)
    {
        ArgumentNullException.ThrowIfNull(config);

        var normalizedDetected = string.IsNullOrWhiteSpace(detectedVersion) ? null : detectedVersion.Trim();
        var isMatch = normalizedDetected is not null
            && string.Equals(normalizedDetected, BaselineXEditVersion, StringComparison.OrdinalIgnoreCase);

        if (isMatch)
        {
            return new XEditVersionCheckResult(
                ExpectedVersion: BaselineXEditVersion,
                DetectedVersion: normalizedDetected,
                IsMatch: true,
                WarningMessage: null,
                ShouldFail: false,
                FailureMessage: null);
        }

        var displayDetected = normalizedDetected ?? "<unknown>";

        if (isGoldenCapture && !config.AllowNonBaselineGoldens)
        {
            return new XEditVersionCheckResult(
                ExpectedVersion: BaselineXEditVersion,
                DetectedVersion: normalizedDetected,
                IsMatch: false,
                WarningMessage: null,
                ShouldFail: true,
                FailureMessage:
                    $"Golden manifest capture ({ParityConfigLoader.EnvUpdateGoldens}=1) requires xEdit baseline {BaselineXEditVersion}, "
                    + $"but detected '{displayDetected}'. Use xEdit {BaselineXEditVersion} or set {ParityConfigLoader.EnvAllowNonBaselineGoldens}=1 to override.");
        }

        if (config.StrictXEditVersion)
        {
            return new XEditVersionCheckResult(
                ExpectedVersion: BaselineXEditVersion,
                DetectedVersion: normalizedDetected,
                IsMatch: false,
                WarningMessage: null,
                ShouldFail: true,
                FailureMessage:
                    $"Strict xEdit version check ({ParityConfigLoader.EnvStrictXEditVersion}=1) failed: "
                    + $"expected baseline '{BaselineXEditVersion}', but detected '{displayDetected}'.");
        }

        var warning = isGoldenCapture
            ? $"Warning: capturing golden manifest with non-baseline xEdit '{displayDetected}' (expected '{BaselineXEditVersion}'; overridden via {ParityConfigLoader.EnvAllowNonBaselineGoldens}=1)."
            : $"Warning: detected xEdit version '{displayDetected}' differs from pinned baseline '{BaselineXEditVersion}'.";

        return new XEditVersionCheckResult(
            ExpectedVersion: BaselineXEditVersion,
            DetectedVersion: normalizedDetected,
            IsMatch: false,
            WarningMessage: warning,
            ShouldFail: false,
            FailureMessage: null);
    }

    /// <summary>
    /// Runs <see cref="ValidateXEditVersion"/> and throws <see cref="InvalidOperationException"/>
    /// if <see cref="XEditVersionCheckResult.ShouldFail"/> is true.
    /// </summary>
    public static XEditVersionCheckResult EnforceXEditVersion(
        ParityConfig config,
        string? detectedVersion,
        bool isGoldenCapture = false)
    {
        var result = ValidateXEditVersion(config, detectedVersion, isGoldenCapture);
        if (result.ShouldFail)
        {
            throw new InvalidOperationException(result.FailureMessage);
        }

        return result;
    }
}
