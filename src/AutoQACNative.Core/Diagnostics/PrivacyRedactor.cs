using System.Text;
using System.Text.RegularExpressions;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Diagnostics;

/// <summary>
/// Redacts local user paths, usernames, and machine names from diagnostic text while preserving
/// separator/JSON-escaping style and keeping Plugin filenames unredacted.
/// </summary>
public sealed class PrivacyRedactor : IPrivacyRedactor
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private static readonly HashSet<string> RedactionPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "<LOCALAPPDATA>",
        "<APPDATA>",
        "<TEMP>",
        "<USERPROFILE>",
        "<USER>",
        "<MACHINE>"
    };

    private readonly IReadOnlyList<(Regex Pattern, string Replacement)> _folderRules;
    private readonly Regex? _usersSegmentRegex;
    private readonly Regex? _machineNameRegex;

    public PrivacyRedactor(PrivacyRedactionContext? context = null)
    {
        var effectiveContext = context ?? PrivacyRedactionContext.FromCurrentEnvironment();
        _folderRules = BuildFolderRules(effectiveContext);
        _usersSegmentRegex = BuildUsersSegmentRegex(effectiveContext.UserName);
        _machineNameRegex = BuildMachineNameRegex(effectiveContext.MachineName);
    }

    public string Redact(string content, bool redactPaths = true)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (!redactPaths || content.Length == 0)
        {
            return content;
        }

        var result = content;
        foreach (var (pattern, replacement) in _folderRules)
        {
            result = pattern.Replace(result, replacement);
        }

        if (_usersSegmentRegex is not null)
        {
            result = _usersSegmentRegex.Replace(result, static match =>
                $"{match.Groups["sep1"].Value}{match.Groups["users"].Value}{match.Groups["sep2"].Value}<USER>");
        }

        if (_machineNameRegex is not null)
        {
            var source = result;
            result = _machineNameRegex.Replace(source, match =>
            {
                if (IsInsideRedactionPlaceholder(source, match)
                    || IsPartOfPluginFileName(source, match))
                {
                    return match.Value;
                }

                return "<MACHINE>";
            });
        }

        return result;
    }

    private static Regex? BuildMachineNameRegex(string? machineName)
    {
        if (string.IsNullOrWhiteSpace(machineName))
        {
            return null;
        }

        var trimmed = machineName.Trim();
        if (RedactionPlaceholders.Contains(trimmed))
        {
            return null;
        }

        var pattern = $@"(?<![A-Za-z0-9_-]){Regex.Escape(trimmed)}(?![A-Za-z0-9_-])";
        return new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);
    }

    private static bool IsInsideRedactionPlaceholder(string source, Match match)
    {
        var start = match.Index;
        var end = match.Index + match.Length;
        if (start > 0 && end < source.Length && source[start - 1] == '<' && source[end] == '>')
        {
            var token = source[(start - 1)..(end + 1)];
            return RedactionPlaceholders.Contains(token);
        }

        return false;
    }

    private static bool IsPartOfPluginFileName(string source, Match match)
    {
        var segmentStart = match.Index;
        while (segmentStart > 0 && !IsPathOrTextDelimiter(source[segmentStart - 1]))
        {
            segmentStart--;
        }

        var segmentEnd = match.Index + match.Length;
        while (segmentEnd < source.Length && !IsPathOrTextDelimiter(source[segmentEnd]))
        {
            segmentEnd++;
        }

        var segment = source.AsSpan(segmentStart, segmentEnd - segmentStart).TrimEnd('.');
        return segment.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
            || segment.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
            || segment.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathOrTextDelimiter(char ch)
        => char.IsWhiteSpace(ch)
            || ch is '\\' or '/' or '"' or '\'' or ',' or ';' or ':' or '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or '=' or '|';

    private static Regex? BuildUsersSegmentRegex(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return null;
        }

        var trimmed = userName.Trim();
        if (trimmed.Equals("<USER>", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var pattern = $@"(?<sep1>\\\\|\\|/)(?<users>Users)(?<sep2>\\\\|\\|/){Regex.Escape(trimmed)}(?=$|[\\/""'\)\]\}},;\s:]|(?:\.(?=$|\s|[""'\)\]\}},;])))";
        return new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);
    }

    private static IReadOnlyList<(Regex Pattern, string Replacement)> BuildFolderRules(PrivacyRedactionContext context)
    {
        var candidates = new List<(string NormalizedPath, string Token, int Priority)>();

        AddCandidate(candidates, context.Temp, "<TEMP>", priority: 0);
        AddCandidate(candidates, context.LocalAppData, "<LOCALAPPDATA>", priority: 1);
        AddCandidate(candidates, context.AppData, "<APPDATA>", priority: 2);
        AddCandidate(candidates, context.UserProfile, "<USERPROFILE>", priority: 3);

        // Longest-prefix-first so nested folders (e.g., %TEMP% inside %LOCALAPPDATA% inside %USERPROFILE%)
        // always match the most specific token first.
        candidates.Sort(static (left, right) =>
        {
            var lengthComparison = right.NormalizedPath.Length.CompareTo(left.NormalizedPath.Length);
            return lengthComparison != 0 ? lengthComparison : left.Priority.CompareTo(right.Priority);
        });

        var rules = new List<(Regex, string)>(candidates.Count);
        foreach (var (normalizedPath, token, _) in candidates)
        {
            var patternText = BuildFolderPathRegexPattern(normalizedPath);
            var regex = new Regex(
                patternText,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
                RegexTimeout);
            rules.Add((regex, token));
        }

        return rules;
    }

    private static void AddCandidate(
        List<(string NormalizedPath, string Token, int Priority)> candidates,
        string? rawPath,
        string token,
        int priority)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return;
        }

        var trimmed = rawPath.Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 0)
        {
            return;
        }

        candidates.Add((trimmed, token, priority));
    }

    private static string BuildFolderPathRegexPattern(string normalizedPath)
    {
        var sb = new StringBuilder();
        sb.Append("(?<![A-Za-z0-9_])");

        var index = 0;
        if (normalizedPath.StartsWith(@"\\", StringComparison.Ordinal)
            || normalizedPath.StartsWith("//", StringComparison.Ordinal))
        {
            sb.Append(@"(?:\\\\\\\\|\\\\|//)");
            index = 2;
        }

        var segmentStart = index;
        for (var i = index; i < normalizedPath.Length; i++)
        {
            var ch = normalizedPath[i];
            if (ch is '\\' or '/')
            {
                if (i > segmentStart)
                {
                    sb.Append(Regex.Escape(normalizedPath[segmentStart..i]));
                }

                // Consume consecutive separators as one logical path separator.
                while (i + 1 < normalizedPath.Length && normalizedPath[i + 1] is '\\' or '/')
                {
                    i++;
                }

                sb.Append(@"(?:\\\\|\\|/)");
                segmentStart = i + 1;
            }
        }

        if (segmentStart < normalizedPath.Length)
        {
            sb.Append(Regex.Escape(normalizedPath[segmentStart..]));
        }

        // Require a valid path/delimiter boundary after the folder root so e.g. C:\Users\Bob
        // does not partially match C:\Users\Bobby.
        sb.Append(@"(?=$|[\\/""'\)\]\},;\s:]|(?:\.(?=$|\s|[""'\)\]\},;])))");
        return sb.ToString();
    }
}
