using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;

namespace AutoQACNative.Core.LoadOrder;

/// <summary>
/// Self-contained xEdit-rule Load Order resolver and isolated transitive Master closure calculator.
/// Operates strictly on the supplied Data/ directory, adjacent .ccc file, and explicit Plugins.txt
/// without ever reading Windows registry keys or LocalAppData defaults.
/// </summary>
public sealed class LoadOrderResolver : ILoadOrderResolver
{
    private static readonly UTF8Encoding StrictUtf8Encoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Windows1252Encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252)
        ?? Encoding.Latin1;

    private readonly IGameRegistry _gameRegistry;
    private readonly IPluginHeaderInspector _headerInspector;

    public LoadOrderResolver(IGameRegistry gameRegistry, IPluginHeaderInspector headerInspector)
    {
        _gameRegistry = gameRegistry ?? throw new ArgumentNullException(nameof(gameRegistry));
        _headerInspector = headerInspector ?? throw new ArgumentNullException(nameof(headerInspector));
    }

    public ResolvedLoadOrder Resolve(LoadOrderResolutionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DataDirectory);

        var dataDirectory = PathNormalization.NormalizeDirectoryPath(request.DataDirectory.Trim());
        if (!Directory.Exists(dataDirectory))
        {
            throw new DirectoryNotFoundException($"Target Game Data directory was not found: '{dataDirectory}'.");
        }

        var descriptor = _gameRegistry.GetDescriptor(request.TargetGame);
        var officialIndices = BuildOfficialIndexMap(descriptor.OfficialImplicitMasters);
        var (creationClubPath, creationClubIndices) = LoadCreationClubEntries(dataDirectory, descriptor.CreationClubFileName);
        var (pluginsTxtPath, pluginsTxtEntries) = LoadPluginsTxtEntries(request.PluginsTxtPath);

        var candidateFiles = Directory.EnumerateFiles(dataDirectory, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);

        var validCandidates = new List<SortablePluginCandidate>();
        var unreadablePlugins = new List<UnreadablePluginDiagnostic>();

        foreach (var filePath in candidateFiles)
        {
            var fileName = Path.GetFileName(filePath);
            if (!PluginKey.TryParse(fileName, out var pluginKey))
            {
                continue;
            }

            var inspection = _headerInspector.Inspect(filePath, request.TargetGame);
            if (!inspection.IsValid || inspection.Header is null)
            {
                unreadablePlugins.Add(new UnreadablePluginDiagnostic(
                    pluginKey,
                    Path.GetFullPath(filePath),
                    inspection.ErrorMessage ?? $"Failed to read TES4 header for '{pluginKey.FileName}'."));
                continue;
            }

            var header = inspection.Header;
            int? officialIndex = officialIndices.TryGetValue(header.Plugin, out var offIdx) ? offIdx : null;
            int? ccIndex = creationClubIndices.TryGetValue(header.Plugin, out var cIdx) ? cIdx : null;
            int? pluginsTxtIndex = null;
            var activeInPluginsTxt = false;

            if (pluginsTxtEntries.TryGetValue(header.Plugin, out var txtEntry))
            {
                pluginsTxtIndex = txtEntry.LineIndex;
                activeInPluginsTxt = txtEntry.IsActive;
            }

            PluginActivationState activationState;
            if (officialIndex is not null)
            {
                activationState = PluginActivationState.ImplicitOfficial;
            }
            else if (ccIndex is not null)
            {
                activationState = PluginActivationState.ImplicitCreationClub;
            }
            else if (pluginsTxtIndex is not null)
            {
                activationState = activeInPluginsTxt
                    ? PluginActivationState.Active
                    : PluginActivationState.Inactive;
            }
            else
            {
                activationState = PluginActivationState.Unlisted;
            }

            validCandidates.Add(new SortablePluginCandidate(
                header,
                activationState,
                officialIndex,
                ccIndex,
                pluginsTxtIndex));
        }

        validCandidates.Sort(CompareByXEditLoadOrder);

        var resolvedEntries = new ResolvedLoadOrderEntry[validCandidates.Count];
        for (var i = 0; i < validCandidates.Count; i++)
        {
            var candidate = validCandidates[i];
            resolvedEntries[i] = new ResolvedLoadOrderEntry(
                Plugin: candidate.Header.Plugin,
                FilePath: candidate.Header.FilePath,
                GlobalLoadOrderIndex: i,
                Header: candidate.Header,
                ActivationState: candidate.ActivationState,
                OfficialIndex: candidate.OfficialIndex,
                CreationClubIndex: candidate.CreationClubIndex,
                PluginsTxtIndex: candidate.PluginsTxtIndex);
        }

        return new ResolvedLoadOrder(
            targetGame: request.TargetGame,
            dataDirectory: dataDirectory,
            creationClubFilePath: creationClubPath,
            pluginsTxtPath: pluginsTxtPath,
            plugins: resolvedEntries,
            unreadablePlugins: unreadablePlugins);
    }

    public TransitiveMasterClosure ResolveTransitiveMasters(ResolvedLoadOrder loadOrder, PluginKey targetPlugin)
    {
        ArgumentNullException.ThrowIfNull(loadOrder);
        if (targetPlugin.IsNull)
        {
            throw new ArgumentException("Target Plugin key must not be null.", nameof(targetPlugin));
        }

        if (loadOrder.TryGetUnreadablePlugin(targetPlugin, out var unreadableTarget))
        {
            return TransitiveMasterClosure.TargetUnreadable(unreadableTarget.Plugin, unreadableTarget.ErrorMessage);
        }

        if (!loadOrder.TryGetPlugin(targetPlugin, out var targetEntry))
        {
            return TransitiveMasterClosure.TargetMissing(targetPlugin, loadOrder.DataDirectory);
        }

        var activated = new HashSet<PluginKey>();
        var visitStates = new Dictionary<PluginKey, VisitState>();
        var pathStack = new List<PluginKey>();
        var missingMasters = new List<MissingMasterDiagnostic>();
        var seenMissing = new HashSet<(PluginKey RequiredBy, PluginKey MissingMaster)>();
        var unreadableMasters = new List<UnreadableMasterDiagnostic>();
        var seenUnreadable = new HashSet<(PluginKey RequiredBy, PluginKey UnreadableMaster)>();
        var dependencyCycles = new List<DependencyCycleDiagnostic>();
        var seenCycles = new HashSet<IReadOnlyList<PluginKey>>(PluginSequenceComparer.Instance);

        void Visit(ResolvedLoadOrderEntry current)
        {
            visitStates[current.Plugin] = VisitState.Visiting;
            activated.Add(current.Plugin);
            pathStack.Add(current.Plugin);

            var isDirect = current.Plugin == targetEntry.Plugin;

            foreach (var declaredMaster in current.Header.DeclaredMasters)
            {
                if (loadOrder.TryGetUnreadablePlugin(declaredMaster, out var unreadableMaster))
                {
                    if (seenUnreadable.Add((current.Plugin, unreadableMaster.Plugin)))
                    {
                        unreadableMasters.Add(new UnreadableMasterDiagnostic(
                            current.Plugin,
                            unreadableMaster.Plugin,
                            unreadableMaster.ErrorMessage,
                            isDirect));
                    }

                    continue;
                }

                if (!loadOrder.TryGetPlugin(declaredMaster, out var masterEntry))
                {
                    if (seenMissing.Add((current.Plugin, declaredMaster)))
                    {
                        missingMasters.Add(new MissingMasterDiagnostic(
                            current.Plugin,
                            declaredMaster,
                            isDirect));
                    }

                    continue;
                }

                if (visitStates.TryGetValue(masterEntry.Plugin, out var masterState))
                {
                    if (masterState == VisitState.Visiting)
                    {
                        var cycleStart = pathStack.IndexOf(masterEntry.Plugin);
                        var cyclePath = new List<PluginKey>(pathStack.Count - cycleStart + 1);
                        for (var i = cycleStart; i < pathStack.Count; i++)
                        {
                            cyclePath.Add(pathStack[i]);
                        }

                        cyclePath.Add(masterEntry.Plugin);
                        if (seenCycles.Add(cyclePath))
                        {
                            dependencyCycles.Add(new DependencyCycleDiagnostic(cyclePath));
                        }
                    }

                    continue;
                }

                Visit(masterEntry);
            }

            pathStack.RemoveAt(pathStack.Count - 1);
            visitStates[current.Plugin] = VisitState.Visited;
        }

        Visit(targetEntry);

        if (missingMasters.Count > 0 || unreadableMasters.Count > 0 || dependencyCycles.Count > 0)
        {
            return TransitiveMasterClosure.DependencyFailure(
                targetEntry.Plugin,
                missingMasters,
                unreadableMasters,
                dependencyCycles,
                BuildClosureFailureReason(missingMasters, unreadableMasters, dependencyCycles));
        }

        // Exact TES5Edit SimulateLoad walk over global Load Order restricted strictly to the activated closure.
        var loaded = new HashSet<PluginKey>(activated.Count);
        var orderedPlugins = new List<ResolvedLoadOrderEntry>(activated.Count);

        void SimulateLoad(ResolvedLoadOrderEntry entry)
        {
            if (loaded.Contains(entry.Plugin))
            {
                return;
            }

            foreach (var masterKey in entry.Header.DeclaredMasters)
            {
                if (loadOrder.TryGetPlugin(masterKey, out var masterEntry))
                {
                    SimulateLoad(masterEntry);
                }
            }

            loaded.Add(entry.Plugin);
            orderedPlugins.Add(entry);
        }

        foreach (var entry in loadOrder.Plugins)
        {
            if (activated.Contains(entry.Plugin))
            {
                SimulateLoad(entry);
            }
        }

        var orderedMasters = orderedPlugins
            .Where(e => e.Plugin != targetEntry.Plugin)
            .ToArray();

        return TransitiveMasterClosure.Success(targetEntry.Plugin, orderedMasters, orderedPlugins);
    }

    private static string BuildClosureFailureReason(
        IReadOnlyList<MissingMasterDiagnostic> missingMasters,
        IReadOnlyList<UnreadableMasterDiagnostic> unreadableMasters,
        IReadOnlyList<DependencyCycleDiagnostic> dependencyCycles)
    {
        var parts = new List<string>(3);

        if (missingMasters.Count > 0)
        {
            var missingList = string.Join(
                ", ",
                missingMasters.Select(static m => $"{m.MissingMaster.FileName} (required by {m.RequiredBy.FileName})"));
            parts.Add($"Missing required Master(s): {missingList}");
        }

        if (unreadableMasters.Count > 0)
        {
            var unreadableList = string.Join(
                ", ",
                unreadableMasters.Select(static u => $"{u.UnreadableMaster.FileName} (required by {u.RequiredBy.FileName})"));
            parts.Add($"Unreadable required Master(s): {unreadableList}");
        }

        if (dependencyCycles.Count > 0)
        {
            var cycleList = string.Join("; ", dependencyCycles.Select(static c => c.FormatCycle()));
            parts.Add($"Circular Master dependency detected: {cycleList}");
        }

        return string.Join("; ", parts) + ".";
    }

    private static Dictionary<PluginKey, int> BuildOfficialIndexMap(IReadOnlyList<PluginKey> officialImplicitMasters)
    {
        var map = new Dictionary<PluginKey, int>(officialImplicitMasters.Count);
        for (var i = 0; i < officialImplicitMasters.Count; i++)
        {
            var key = officialImplicitMasters[i];
            if (!key.IsNull)
            {
                map.TryAdd(key, i);
            }
        }

        return map;
    }

    private static (string? FilePath, Dictionary<PluginKey, int> Entries) LoadCreationClubEntries(
        string normalizedDataDirectory,
        string creationClubFileName)
    {
        var entries = new Dictionary<PluginKey, int>();
        if (string.IsNullOrWhiteSpace(creationClubFileName))
        {
            return (null, entries);
        }

        var parentDirectory = Directory.GetParent(normalizedDataDirectory);
        if (parentDirectory is null)
        {
            return (null, entries);
        }

        var cccPath = Path.GetFullPath(Path.Combine(parentDirectory.FullName, creationClubFileName));
        if (!File.Exists(cccPath))
        {
            return (null, entries);
        }

        // Match TES5Edit xeMainForm.pas / wbLoadOrder.pas: verbatim lines with later duplicate updating miCCIndex.
        var lines = ReadAllLinesShared(cccPath);
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (PluginKey.TryParse(trimmed, out var key))
            {
                entries[key] = i;
            }
        }

        return (cccPath, entries);
    }

    private static (string? FilePath, Dictionary<PluginKey, PluginsTxtEntry> Entries) LoadPluginsTxtEntries(
        string? rawPluginsTxtPath)
    {
        var entries = new Dictionary<PluginKey, PluginsTxtEntry>();
        if (string.IsNullOrWhiteSpace(rawPluginsTxtPath))
        {
            return (null, entries);
        }

        var fullPath = Path.GetFullPath(rawPluginsTxtPath.Trim());
        if (!File.Exists(fullPath))
        {
            return (null, entries);
        }

        var lines = ReadAllLinesShared(fullPath);
        for (var i = 0; i < lines.Count; i++)
        {
            var cleaned = StripCommentAndTrim(lines[i]);
            if (cleaned.Length == 0)
            {
                continue;
            }

            var isActive = cleaned.StartsWith('*');
            if (isActive)
            {
                cleaned = cleaned[1..].Trim();
            }

            if (!PluginKey.TryParse(cleaned, out var key))
            {
                continue;
            }

            // Match TES5Edit wbLoadOrder.pas: later duplicate line updates index while preserving any active marker.
            if (entries.TryGetValue(key, out var existing))
            {
                entries[key] = new PluginsTxtEntry(i, existing.IsActive || isActive);
            }
            else
            {
                entries[key] = new PluginsTxtEntry(i, isActive);
            }
        }

        return (fullPath, entries);
    }

    /// <summary>
    /// Reads text lines with shared read/write access, honoring BOMs and strict UTF-8 while falling back
    /// seamlessly to Windows-1252 for game-written / xEdit ANSI Plugins.txt and .ccc files.
    /// </summary>
    private static List<string> ReadAllLinesShared(string path)
    {
        byte[] rawBytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            rawBytes = new byte[stream.Length];
            stream.ReadExactly(rawBytes);
        }

        string text;
        if (HasUnicodeBom(rawBytes))
        {
            using var memStream = new MemoryStream(rawBytes, writable: false);
            using var reader = new StreamReader(memStream, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        else
        {
            try
            {
                text = StrictUtf8Encoding.GetString(rawBytes);
            }
            catch (DecoderFallbackException)
            {
                text = Windows1252Encoding.GetString(rawBytes);
            }
        }

        var lines = new List<string>();
        using var stringReader = new StringReader(text);
        while (stringReader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }

    private static bool HasUnicodeBom(ReadOnlySpan<byte> bytes)
        => (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            || (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)));

    private static string StripCommentAndTrim(string line)
    {
        var commentIndex = line.IndexOf('#');
        var withoutComment = commentIndex >= 0 ? line[..commentIndex] : line;
        return withoutComment.Trim();
    }

    /// <summary>
    /// Exact TES5Edit _ModulesLoadOrderCompare precedence for Skyrim SE/AE and Fallout 4:
    /// Official implicit masters -> .ccc Creation Club -> Master tier (mfIsESM) ->
    /// Plugins.txt line order -> LastWriteTimeUtc -> Filename (OrdinalIgnoreCase).
    /// </summary>
    private static int CompareByXEditLoadOrder(SortablePluginCandidate left, SortablePluginCandidate right)
    {
        var officialCompare = (left.OfficialIndex ?? int.MaxValue).CompareTo(right.OfficialIndex ?? int.MaxValue);
        if (officialCompare != 0)
        {
            return officialCompare;
        }

        var ccCompare = (left.CreationClubIndex ?? int.MaxValue).CompareTo(right.CreationClubIndex ?? int.MaxValue);
        if (ccCompare != 0)
        {
            return ccCompare;
        }

        if (left.Header.IsMasterForLoadOrder != right.Header.IsMasterForLoadOrder)
        {
            return left.Header.IsMasterForLoadOrder ? -1 : 1;
        }

        var pluginsTxtCompare = (left.PluginsTxtIndex ?? int.MaxValue).CompareTo(right.PluginsTxtIndex ?? int.MaxValue);
        if (pluginsTxtCompare != 0)
        {
            return pluginsTxtCompare;
        }

        var timestampCompare = left.Header.LastWriteTimeUtc.CompareTo(right.Header.LastWriteTimeUtc);
        if (timestampCompare != 0)
        {
            return timestampCompare;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left.Header.Plugin.FileName, right.Header.Plugin.FileName);
    }

    private enum VisitState
    {
        Visiting = 1,
        Visited = 2
    }

    private readonly record struct PluginsTxtEntry(int LineIndex, bool IsActive);

    private sealed record SortablePluginCandidate(
        PluginHeaderInfo Header,
        PluginActivationState ActivationState,
        int? OfficialIndex,
        int? CreationClubIndex,
        int? PluginsTxtIndex);

    private sealed class PluginSequenceComparer : IEqualityComparer<IReadOnlyList<PluginKey>>
    {
        public static PluginSequenceComparer Instance { get; } = new();

        public bool Equals(IReadOnlyList<PluginKey>? x, IReadOnlyList<PluginKey>? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null || y is null || x.Count != y.Count)
            {
                return false;
            }

            for (var i = 0; i < x.Count; i++)
            {
                if (x[i] != y[i])
                {
                    return false;
                }
            }

            return true;
        }

        public int GetHashCode(IReadOnlyList<PluginKey> obj)
        {
            var hash = new HashCode();
            for (var i = 0; i < obj.Count; i++)
            {
                hash.Add(obj[i]);
            }

            return hash.ToHashCode();
        }
    }
}
