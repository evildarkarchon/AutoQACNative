using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Session-scoped startup options parsed from GUI launch arguments.
/// </summary>
public sealed record LaunchOptions(
    TargetGame? InitialGameOverride = null,
    string? ConfigDirectoryOverride = null)
{
    public static LaunchOptions Empty { get; } = new();
}

/// <summary>
/// Categorizes structured CLI launch argument parse failures.
/// </summary>
public enum LaunchArgumentsErrorKind
{
    UnrecognizedArgument = 0,
    MissingValue = 1,
    InvalidGameValue = 2,
    DuplicateOption = 3
}

/// <summary>
/// Describes a supported GUI launch option for usage messaging.
/// </summary>
public sealed record LaunchOptionUsage(string Syntax, string Description);

/// <summary>
/// Structured usage error returned when launch arguments are invalid.
/// </summary>
public sealed record LaunchArgumentsError(
    LaunchArgumentsErrorKind Kind,
    string OffendingArgument,
    string Message,
    IReadOnlyList<LaunchOptionUsage> SupportedOptions,
    string UsageText);

/// <summary>
/// Result of parsing process launch arguments.
/// </summary>
public sealed record LaunchArgumentsParseResult
{
    public bool IsSuccess => Error is null;
    public LaunchOptions? Options { get; }
    public LaunchArgumentsError? Error { get; }

    private LaunchArgumentsParseResult(LaunchOptions? options, LaunchArgumentsError? error)
    {
        Options = options;
        Error = error;
    }

    public static LaunchArgumentsParseResult Success(LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new LaunchArgumentsParseResult(options, error: null);
    }

    public static LaunchArgumentsParseResult Failure(LaunchArgumentsError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new LaunchArgumentsParseResult(options: null, error);
    }
}

/// <summary>
/// Parses GUI-only launch arguments (--game and --config-dir) and rejects unrecognized flags.
/// </summary>
public static class LaunchArgumentsParser
{
    private static readonly string[] TargetGameNames = Enum.GetNames<TargetGame>();
    private static readonly string SupportedGameSyntax = string.Join('|', TargetGameNames);
    private static readonly string SupportedGameProse = string.Join(" or ", TargetGameNames.Select(static n => $"'{n}'"));

    public static IReadOnlyList<LaunchOptionUsage> SupportedOptions { get; } =
    [
        new LaunchOptionUsage(
            $"--game <{SupportedGameSyntax}>",
            "Select the initial Target Game for this session without overwriting saved preferences."),
        new LaunchOptionUsage(
            "--config-dir <path>",
            "Override the <AppConfigRoot> directory for settings, Skip List, logs, reports, LOOT cache, and Backups.")
    ];

    public static string UsageText { get; } = string.Join(
        Environment.NewLine,
        [
            "AutoQACNative v1 is a desktop GUI application (no headless CLI mode).",
            "Supported options:",
            .. SupportedOptions.Select(static o => $"  {o.Syntax,-28} {o.Description}")
        ]);

    public static LaunchArgumentsParseResult Parse(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0)
        {
            return LaunchArgumentsParseResult.Success(LaunchOptions.Empty);
        }

        TargetGame? gameOverride = null;
        string? configDirOverride = null;

        for (var i = 0; i < args.Count; i++)
        {
            var raw = args[i] ?? string.Empty;
            var (optionName, inlineValue, hasInlineValue) = SplitOption(raw);

            if (optionName.Equals("--game", StringComparison.OrdinalIgnoreCase))
            {
                if (gameOverride.HasValue)
                {
                    return Failure(
                        LaunchArgumentsErrorKind.DuplicateOption,
                        raw,
                        "Option '--game' was specified more than once.");
                }

                if (!TryReadOptionValue(args, ref i, inlineValue, hasInlineValue, out var value))
                {
                    return Failure(
                        LaunchArgumentsErrorKind.MissingValue,
                        raw,
                        $"Option '--game' requires a Target Game value ({SupportedGameProse}).");
                }

                if (!TryParseTargetGame(value, out var parsedGame))
                {
                    return Failure(
                        LaunchArgumentsErrorKind.InvalidGameValue,
                        value,
                        $"Unsupported Target Game '{value}'. Expected {SupportedGameProse}.");
                }

                gameOverride = parsedGame;
                continue;
            }

            if (optionName.Equals("--config-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (configDirOverride is not null)
                {
                    return Failure(
                        LaunchArgumentsErrorKind.DuplicateOption,
                        raw,
                        "Option '--config-dir' was specified more than once.");
                }

                if (!TryReadOptionValue(args, ref i, inlineValue, hasInlineValue, out var value))
                {
                    return Failure(
                        LaunchArgumentsErrorKind.MissingValue,
                        raw,
                        "Option '--config-dir' requires a non-empty directory path.");
                }

                configDirOverride = value;
                continue;
            }

            return Failure(
                LaunchArgumentsErrorKind.UnrecognizedArgument,
                raw,
                $"Unrecognized launch argument '{raw}'.");
        }

        return LaunchArgumentsParseResult.Success(new LaunchOptions(gameOverride, configDirOverride));
    }

    private static (string OptionName, string? InlineValue, bool HasInlineValue) SplitOption(string argument)
    {
        var equalsIndex = argument.IndexOf('=');
        if (equalsIndex <= 0)
        {
            return (argument, null, false);
        }

        return (argument[..equalsIndex], argument[(equalsIndex + 1)..], true);
    }

    private static bool TryReadOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        string? inlineValue,
        bool hasInlineValue,
        out string value)
    {
        if (hasInlineValue)
        {
            value = inlineValue ?? string.Empty;
            return !string.IsNullOrWhiteSpace(value);
        }

        if (index + 1 >= args.Count)
        {
            value = string.Empty;
            return false;
        }

        var candidate = args[index + 1];
        if (string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith("--", StringComparison.Ordinal))
        {
            value = string.Empty;
            return false;
        }

        index++;
        value = candidate;
        return true;
    }

    private static bool TryParseTargetGame(string value, out TargetGame game)
    {
        foreach (var candidate in Enum.GetValues<TargetGame>())
        {
            if (value.Equals(candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                game = candidate;
                return true;
            }
        }

        game = default;
        return false;
    }

    private static LaunchArgumentsParseResult Failure(
        LaunchArgumentsErrorKind kind,
        string offendingArgument,
        string message)
        => LaunchArgumentsParseResult.Failure(
            new LaunchArgumentsError(
                kind,
                offendingArgument,
                message,
                SupportedOptions,
                UsageText));
}
