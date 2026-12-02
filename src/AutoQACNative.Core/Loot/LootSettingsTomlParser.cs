using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;

namespace AutoQACNative.Core.Loot;

internal sealed record LootSettingsTomlGameEntry(
    string? Type,
    string? Name,
    string? Folder,
    string? InstallPath);

/// <summary>
/// Minimal, game-agnostic read-only parser for %LOCALAPPDATA%\LOOT\settings.toml [[games]] sections
/// used to locate custom LOOT/MO2 game metadata folders without modifying external files.
/// </summary>
internal static class LootSettingsTomlParser
{
    public static IReadOnlyList<LootSettingsTomlGameEntry> ParseGames(string tomlContent)
    {
        if (string.IsNullOrWhiteSpace(tomlContent))
        {
            return Array.Empty<LootSettingsTomlGameEntry>();
        }

        var entries = new List<LootSettingsTomlGameEntry>();
        var inGamesTable = false;
        string? type = null;
        string? name = null;
        string? folder = null;
        string? path = null;

        void FlushCurrent()
        {
            if (inGamesTable && (!string.IsNullOrWhiteSpace(folder) || !string.IsNullOrWhiteSpace(type)))
            {
                entries.Add(new LootSettingsTomlGameEntry(type, name, folder, path));
            }

            type = null;
            name = null;
            folder = null;
            path = null;
        }

        using var reader = new StringReader(tomlContent);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("[[", StringComparison.Ordinal) && line.EndsWith("]]", StringComparison.Ordinal))
            {
                FlushCurrent();
                var header = line[2..^2].Trim();
                inGamesTable = header.Equals("games", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                FlushCurrent();
                inGamesTable = false;
                continue;
            }

            if (!inGamesTable)
            {
                continue;
            }

            var equalsIndex = line.IndexOf('=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            var key = line[..equalsIndex].Trim();
            var valuePart = line[(equalsIndex + 1)..].Trim();
            if (!TryParseTomlString(valuePart, out var parsedValue))
            {
                continue;
            }

            if (key.Equals("type", StringComparison.OrdinalIgnoreCase)
                || key.Equals("gameId", StringComparison.OrdinalIgnoreCase))
            {
                type = parsedValue;
            }
            else if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
            {
                name = parsedValue;
            }
            else if (key.Equals("folder", StringComparison.OrdinalIgnoreCase))
            {
                folder = parsedValue;
            }
            else if (key.Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                path = parsedValue;
            }
        }

        FlushCurrent();
        return entries;
    }

    public static IReadOnlyList<string> ResolveCandidateFolders(
        IReadOnlyList<LootSettingsTomlGameEntry> entries,
        ITargetGameDescriptor descriptor,
        string? gameInstallPath)
    {
        var normalizedAliases = BuildNormalizedGameAliases(descriptor);
        var normalizedInstallPath = NormalizeComparablePath(gameInstallPath);
        var pathMatched = new List<string>();
        var typeMatched = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Folder))
            {
                continue;
            }

            if (!MatchesDescriptor(entry, normalizedAliases))
            {
                continue;
            }

            var trimmedFolder = entry.Folder.Trim();
            if (normalizedInstallPath is not null
                && NormalizeComparablePath(entry.InstallPath) is { } entryPath
                && string.Equals(normalizedInstallPath, entryPath, PathNormalization.PathComparison))
            {
                if (seen.Add(trimmedFolder))
                {
                    pathMatched.Add(trimmedFolder);
                }
            }
            else if (seen.Add(trimmedFolder))
            {
                typeMatched.Add(trimmedFolder);
            }
        }

        if (pathMatched.Count == 0)
        {
            return typeMatched;
        }

        pathMatched.AddRange(typeMatched);
        return pathMatched;
    }

    private static HashSet<string> BuildNormalizedGameAliases(ITargetGameDescriptor descriptor)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddNormalizedAlias(aliases, descriptor.Game.ToString());
        AddNormalizedAlias(aliases, descriptor.DisplayName);
        AddNormalizedAlias(aliases, descriptor.LootCoordinates.LootAppDataFolderName);
        AddNormalizedAlias(aliases, descriptor.LootCoordinates.RepositoryName);

        foreach (var spec in descriptor.StoreDiscoverySpecs)
        {
            AddNormalizedAlias(aliases, spec.LocalAppDataFolderName);
        }

        return aliases;
    }

    private static void AddNormalizedAlias(HashSet<string> aliases, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        aliases.Add(CompactIdentifier(raw));
    }

    private static bool MatchesDescriptor(LootSettingsTomlGameEntry entry, HashSet<string> normalizedAliases)
    {
        if (!string.IsNullOrWhiteSpace(entry.Type)
            && normalizedAliases.Contains(CompactIdentifier(entry.Type)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(entry.Name)
            && normalizedAliases.Contains(CompactIdentifier(entry.Name)))
        {
            return true;
        }

        return false;
    }

    private static string CompactIdentifier(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static string? NormalizeComparablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return PathNormalization.NormalizeDirectoryPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string StripComment(string line)
    {
        var inDoubleQuotes = false;
        var inSingleQuotes = false;
        var escaped = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inDoubleQuotes)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inDoubleQuotes = false;
                }
            }
            else if (inSingleQuotes)
            {
                if (ch == '\'')
                {
                    inSingleQuotes = false;
                }
            }
            else
            {
                if (ch == '"')
                {
                    inDoubleQuotes = true;
                }
                else if (ch == '\'')
                {
                    inSingleQuotes = true;
                }
                else if (ch == '#')
                {
                    return line[..i];
                }
            }
        }

        return line;
    }

    private static bool TryParseTomlString(string rawValue, out string result)
    {
        result = string.Empty;
        if (rawValue.Length < 2)
        {
            return false;
        }

        if (rawValue[0] == '\'' && rawValue[^1] == '\'')
        {
            result = rawValue[1..^1];
            return true;
        }

        if (rawValue[0] == '"' && rawValue[^1] == '"')
        {
            var sb = new StringBuilder(rawValue.Length - 2);
            for (var i = 1; i < rawValue.Length - 1; i++)
            {
                var ch = rawValue[i];
                if (ch == '\\' && i + 1 < rawValue.Length - 1)
                {
                    var next = rawValue[++i];
                    sb.Append(next switch
                    {
                        '\\' => '\\',
                        '"' => '"',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => next
                    });
                }
                else
                {
                    sb.Append(ch);
                }
            }

            result = sb.ToString();
            return true;
        }

        return false;
    }
}
