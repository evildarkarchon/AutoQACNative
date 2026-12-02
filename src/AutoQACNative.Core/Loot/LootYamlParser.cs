using System.Globalization;
using System.Text;
using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace AutoQACNative.Core.Loot;

/// <summary>
/// Pure-C# LOOT v0.29 YAML parser using <see cref="YamlDotNet.Core.MergingParser"/> to resolve
/// embedded English prelude merge anchors (&lt;&lt;: *quickClean, &lt;&lt;: *reqManualFix) and extract
/// dirty/clean checksum metadata while conservatively skipping conditional entries with a diagnostic log.
/// </summary>
public sealed class LootYamlParser : ILootYamlParser
{
    private static readonly char[] LootRegexIndicatorChars = [':', '\\', '*', '?', '|'];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ILogger<LootYamlParser> _logger;

    public LootYamlParser(ILogger<LootYamlParser>? logger = null)
    {
        _logger = logger ?? NullLogger<LootYamlParser>.Instance;
    }

    public LootParsedDocument Parse(string yamlContent, string? sourceFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(yamlContent);
        using var reader = new StringReader(yamlContent);
        return Parse(reader, sourceFilePath);
    }

    public async Task<LootParsedDocument> ParseFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var content = await File.ReadAllTextAsync(filePath, Utf8NoBom, cancellationToken)
            .ConfigureAwait(false);
        return Parse(content, filePath);
    }

    public LootParsedDocument Parse(TextReader reader, string? sourceFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var rawParser = new Parser(reader);
        var aliasTracker = new MergeAliasTrackingParser(rawParser);
        var parser = new MergingParser(aliasTracker);

        var plugins = new List<LootPluginMetadataEntry>();
        var warnings = new List<LootDiagnosticWarning>();
        var ctx = new ParseContext(parser, aliasTracker, sourceFilePath, warnings, _logger);

        if (!parser.MoveNext())
        {
            return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
        }

        if (parser.Current is not StreamStart)
        {
            throw new InvalidDataException("Expected YAML stream start when parsing LOOT metadata.");
        }

        if (!parser.MoveNext() || parser.Current is StreamEnd)
        {
            return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
        }

        if (parser.Current is not DocumentStart)
        {
            throw new InvalidDataException("Expected YAML document start when parsing LOOT metadata.");
        }

        if (!parser.MoveNext())
        {
            return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
        }

        // Empty YAML files (or comment-only userlists) produce a null scalar or immediate DocumentEnd.
        if (parser.Current is DocumentEnd or StreamEnd)
        {
            return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
        }

        if (parser.Current is Scalar emptyRootScalar && IsYamlNullScalar(emptyRootScalar))
        {
            return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
        }

        if (parser.Current is not MappingStart)
        {
            throw new InvalidDataException(
                $"Expected root YAML mapping in LOOT metadata, found '{parser.Current?.GetType().Name ?? "EOF"}'.");
        }

        parser.MoveNext();
        while (parser.Current is not null and not MappingEnd)
        {
            var rootKey = ReadScalarKey(parser, "root");
            if (rootKey.Equals("plugins", StringComparison.Ordinal))
            {
                ParsePluginsValue(ref ctx, plugins);
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        if (parser.Current is not MappingEnd)
        {
            throw new InvalidDataException("Unexpected end of YAML stream inside root LOOT mapping.");
        }

        return new LootParsedDocument(plugins, ctx.SkippedConditionalCount, warnings);
    }

    internal static bool IsRegexPluginName(string name)
        => name.IndexOfAny(LootRegexIndicatorChars) >= 0;

    private static void ParsePluginsValue(
        ref ParseContext ctx,
        List<LootPluginMetadataEntry> plugins)
    {
        var parser = ctx.Parser;
        if (parser.Current is Scalar nullScalar && IsYamlNullScalar(nullScalar))
        {
            parser.MoveNext();
            return;
        }

        if (parser.Current is not SequenceStart)
        {
            throw new InvalidDataException(
                $"Expected YAML sequence for 'plugins:', found '{parser.Current?.GetType().Name ?? "EOF"}'.");
        }

        parser.MoveNext();
        while (parser.Current is not null and not SequenceEnd)
        {
            var pluginEntry = ParsePluginMapping(ref ctx);
            if (pluginEntry is not null && pluginEntry.HasCleaningData)
            {
                plugins.Add(pluginEntry);
            }
        }

        if (parser.Current is not SequenceEnd)
        {
            throw new InvalidDataException("Unexpected end of YAML stream inside 'plugins:' sequence.");
        }

        parser.MoveNext();
    }

    private static LootPluginMetadataEntry? ParsePluginMapping(ref ParseContext ctx)
    {
        var parser = ctx.Parser;
        if (parser.Current is not MappingStart)
        {
            throw new InvalidDataException(
                $"Expected YAML mapping for plugin entry, found '{parser.Current?.GetType().Name ?? "EOF"}'.");
        }

        parser.MoveNext();

        string? name = null;
        List<LootDirtyEntry>? dirtyEntries = null;
        List<LootCleanEntry>? cleanEntries = null;

        while (parser.Current is not null and not MappingEnd)
        {
            var key = ReadScalarKey(parser, "plugin");
            switch (key)
            {
                case "name":
                    name = ReadOptionalScalarString(parser);
                    break;
                case "dirty":
                    dirtyEntries = ParseEntrySequence(ref ctx, "dirty", name, ParseDirtyEntryMapping);
                    break;
                case "clean":
                    cleanEntries = ParseEntrySequence(ref ctx, "clean", name, ParseCleanEntryMapping);
                    break;
                default:
                    parser.SkipThisAndNestedEvents();
                    break;
            }
        }

        if (parser.Current is not MappingEnd)
        {
            throw new InvalidDataException("Unexpected end of YAML stream inside plugin mapping.");
        }

        parser.MoveNext();

        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmedName = name.Trim();
        var dirtyList = dirtyEntries ?? (IReadOnlyList<LootDirtyEntry>)Array.Empty<LootDirtyEntry>();
        var cleanList = cleanEntries ?? (IReadOnlyList<LootCleanEntry>)Array.Empty<LootCleanEntry>();

        return new LootPluginMetadataEntry(
            Name: trimmedName,
            IsRegex: IsRegexPluginName(trimmedName),
            DirtyEntries: dirtyList,
            CleanEntries: cleanList);
    }

    private delegate TEntry? EntryParser<TEntry>(ref ParseContext ctx, string? pluginName) where TEntry : class;

    private static List<TEntry> ParseEntrySequence<TEntry>(
        ref ParseContext ctx,
        string sectionName,
        string? pluginName,
        EntryParser<TEntry> entryParser)
        where TEntry : class
    {
        var parser = ctx.Parser;
        var results = new List<TEntry>();

        if (parser.Current is Scalar nullScalar && IsYamlNullScalar(nullScalar))
        {
            parser.MoveNext();
            return results;
        }

        if (parser.Current is not SequenceStart)
        {
            throw new InvalidDataException(
                $"Expected YAML sequence for '{sectionName}:' on plugin '{pluginName ?? "<unknown>"}'.");
        }

        parser.MoveNext();
        while (parser.Current is not null and not SequenceEnd)
        {
            var entry = entryParser(ref ctx, pluginName);
            if (entry is not null && !results.Contains(entry))
            {
                results.Add(entry);
            }
        }

        if (parser.Current is not SequenceEnd)
        {
            throw new InvalidDataException($"Unexpected end of YAML stream inside '{sectionName}:' sequence.");
        }

        parser.MoveNext();
        return results;
    }

    private static LootDirtyEntry? ParseDirtyEntryMapping(ref ParseContext ctx, string? pluginName)
    {
        var parser = ctx.Parser;
        if (parser.Current is not MappingStart mappingStart)
        {
            throw new InvalidDataException(
                $"Expected YAML mapping for 'dirty' entry on plugin '{pluginName ?? "<unknown>"}'.");
        }

        var mappingStartIndex = mappingStart.Start.Index;
        var requiresManualFix = ctx.AliasTracker.HasMergeAlias(mappingStartIndex, "reqManualFix");
        parser.MoveNext();

        uint? crc = null;
        var crcExplicit = false;
        uint itm = 0;
        var itmExplicit = false;
        uint udr = 0;
        var udrExplicit = false;
        uint nav = 0;
        var navExplicit = false;
        string? util = null;
        var utilExplicit = false;
        string? detail = null;
        var detailExplicit = false;
        string? condition = null;
        var conditionExplicit = false;

        while (parser.Current is not null and not MappingEnd)
        {
            var (key, keyStartIndex) = ReadScalarKeyWithPosition(parser, "dirty");
            var isExplicit = ctx.AliasTracker.IsExplicitKeyEvent(mappingStartIndex, keyStartIndex);

            switch (key)
            {
                case "crc":
                {
                    var parsedCrc = ParseCrc32Value(ReadRequiredScalarString(parser, "dirty.crc"), pluginName);
                    if (ShouldApplyField(crcExplicit, isExplicit))
                    {
                        crc = parsedCrc;
                        crcExplicit = isExplicit;
                    }

                    break;
                }
                case "itm":
                {
                    var parsedItm = ParseUnsignedIntValue(ReadRequiredScalarString(parser, "dirty.itm"), "itm", pluginName);
                    if (ShouldApplyField(itmExplicit, isExplicit))
                    {
                        itm = parsedItm;
                        itmExplicit = isExplicit;
                    }

                    break;
                }
                case "udr":
                {
                    var parsedUdr = ParseUnsignedIntValue(ReadRequiredScalarString(parser, "dirty.udr"), "udr", pluginName);
                    if (ShouldApplyField(udrExplicit, isExplicit))
                    {
                        udr = parsedUdr;
                        udrExplicit = isExplicit;
                    }

                    break;
                }
                case "nav":
                {
                    var parsedNav = ParseUnsignedIntValue(ReadRequiredScalarString(parser, "dirty.nav"), "nav", pluginName);
                    if (ShouldApplyField(navExplicit, isExplicit))
                    {
                        nav = parsedNav;
                        navExplicit = isExplicit;
                    }

                    break;
                }
                case "util":
                {
                    var parsedUtil = ReadOptionalScalarString(parser);
                    if (ShouldApplyField(utilExplicit, isExplicit))
                    {
                        util = parsedUtil;
                        utilExplicit = isExplicit;
                    }

                    break;
                }
                case "detail":
                {
                    var parsedDetail = ReadDetailValue(parser);
                    if (ShouldApplyField(detailExplicit, isExplicit))
                    {
                        detail = parsedDetail;
                        detailExplicit = isExplicit;
                    }

                    break;
                }
                case "condition":
                {
                    var parsedCondition = ReadOptionalScalarString(parser);
                    if (ShouldApplyField(conditionExplicit, isExplicit))
                    {
                        condition = parsedCondition;
                        conditionExplicit = isExplicit;
                    }

                    break;
                }
                default:
                    parser.SkipThisAndNestedEvents();
                    break;
            }
        }

        if (parser.Current is not MappingEnd)
        {
            throw new InvalidDataException("Unexpected end of YAML stream inside 'dirty' entry mapping.");
        }

        parser.MoveNext();

        if (!string.IsNullOrWhiteSpace(condition))
        {
            ctx.RecordSkippedConditionalEntry("dirty", pluginName, condition);
            return null;
        }

        if (crc is null)
        {
            throw new InvalidDataException(
                $"LOOT 'dirty' entry for plugin '{pluginName ?? "<unknown>"}' is missing required 'crc'.");
        }

        return new LootDirtyEntry(
            Crc32: crc.Value,
            ItmCount: itm,
            UdrCount: udr,
            NavCount: nav,
            Utility: util ?? string.Empty,
            Detail: string.IsNullOrWhiteSpace(detail) ? null : detail,
            RequiresManualFix: requiresManualFix);
    }

    private static LootCleanEntry? ParseCleanEntryMapping(ref ParseContext ctx, string? pluginName)
    {
        var parser = ctx.Parser;
        if (parser.Current is not MappingStart mappingStart)
        {
            throw new InvalidDataException(
                $"Expected YAML mapping for 'clean' entry on plugin '{pluginName ?? "<unknown>"}'.");
        }

        var mappingStartIndex = mappingStart.Start.Index;
        parser.MoveNext();

        uint? crc = null;
        var crcExplicit = false;
        string? util = null;
        var utilExplicit = false;
        string? condition = null;
        var conditionExplicit = false;

        while (parser.Current is not null and not MappingEnd)
        {
            var (key, keyStartIndex) = ReadScalarKeyWithPosition(parser, "clean");
            var isExplicit = ctx.AliasTracker.IsExplicitKeyEvent(mappingStartIndex, keyStartIndex);

            switch (key)
            {
                case "crc":
                {
                    var parsedCrc = ParseCrc32Value(ReadRequiredScalarString(parser, "clean.crc"), pluginName);
                    if (ShouldApplyField(crcExplicit, isExplicit))
                    {
                        crc = parsedCrc;
                        crcExplicit = isExplicit;
                    }

                    break;
                }
                case "util":
                {
                    var parsedUtil = ReadOptionalScalarString(parser);
                    if (ShouldApplyField(utilExplicit, isExplicit))
                    {
                        util = parsedUtil;
                        utilExplicit = isExplicit;
                    }

                    break;
                }
                case "condition":
                {
                    var parsedCondition = ReadOptionalScalarString(parser);
                    if (ShouldApplyField(conditionExplicit, isExplicit))
                    {
                        condition = parsedCondition;
                        conditionExplicit = isExplicit;
                    }

                    break;
                }
                default:
                    parser.SkipThisAndNestedEvents();
                    break;
            }
        }

        if (parser.Current is not MappingEnd)
        {
            throw new InvalidDataException("Unexpected end of YAML stream inside 'clean' entry mapping.");
        }

        parser.MoveNext();

        if (!string.IsNullOrWhiteSpace(condition))
        {
            ctx.RecordSkippedConditionalEntry("clean", pluginName, condition);
            return null;
        }

        if (crc is null)
        {
            throw new InvalidDataException(
                $"LOOT 'clean' entry for plugin '{pluginName ?? "<unknown>"}' is missing required 'crc'.");
        }

        return new LootCleanEntry(
            Crc32: crc.Value,
            Utility: util ?? string.Empty);
    }

    private static string? ReadDetailValue(IParser parser)
    {
        if (parser.Current is Scalar scalar)
        {
            var text = IsYamlNullScalar(scalar) ? null : scalar.Value;
            parser.MoveNext();
            return text;
        }

        if (parser.Current is SequenceStart)
        {
            parser.MoveNext();
            string? exactEnglish = null;
            string? closeEnglish = null;
            string? firstFallback = null;

            while (parser.Current is not null and not SequenceEnd)
            {
                if (parser.Current is not MappingStart)
                {
                    parser.SkipThisAndNestedEvents();
                    continue;
                }

                parser.MoveNext();
                string? lang = null;
                string? text = null;

                while (parser.Current is not null and not MappingEnd)
                {
                    var key = ReadScalarKey(parser, "detail");
                    switch (key)
                    {
                        case "lang":
                            lang = ReadOptionalScalarString(parser);
                            break;
                        case "text":
                        case "str":
                            text = ReadOptionalScalarString(parser);
                            break;
                        default:
                            parser.SkipThisAndNestedEvents();
                            break;
                    }
                }

                if (parser.Current is MappingEnd)
                {
                    parser.MoveNext();
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                firstFallback ??= text;

                if (lang is not null)
                {
                    var trimmedLang = lang.Trim();
                    if (exactEnglish is null && trimmedLang.Equals("en", StringComparison.OrdinalIgnoreCase))
                    {
                        exactEnglish = text;
                    }
                    else if (closeEnglish is null
                        && (trimmedLang.StartsWith("en_", StringComparison.OrdinalIgnoreCase)
                            || trimmedLang.StartsWith("en-", StringComparison.OrdinalIgnoreCase)))
                    {
                        closeEnglish = text;
                    }
                }
            }

            if (parser.Current is SequenceEnd)
            {
                parser.MoveNext();
            }

            return exactEnglish ?? closeEnglish ?? firstFallback;
        }

        parser.SkipThisAndNestedEvents();
        return null;
    }

    private static bool ShouldApplyField(bool existingIsExplicit, bool incomingIsExplicit)
        => incomingIsExplicit || !existingIsExplicit;

    private static (string Key, long StartIndex) ReadScalarKeyWithPosition(IParser parser, string context)
    {
        if (parser.Current is not Scalar scalar)
        {
            throw new InvalidDataException(
                $"Expected scalar key in LOOT '{context}' mapping, found '{parser.Current?.GetType().Name ?? "EOF"}'.");
        }

        var key = scalar.Value;
        var startIndex = scalar.Start.Index;
        parser.MoveNext();
        return (key, startIndex);
    }

    private static string ReadScalarKey(IParser parser, string context)
        => ReadScalarKeyWithPosition(parser, context).Key;

    private static string? ReadOptionalScalarString(IParser parser)
    {
        if (parser.Current is Scalar scalar)
        {
            var value = IsYamlNullScalar(scalar) ? null : scalar.Value;
            parser.MoveNext();
            return value;
        }

        parser.SkipThisAndNestedEvents();
        return null;
    }

    private static string ReadRequiredScalarString(IParser parser, string fieldName)
    {
        if (parser.Current is not Scalar scalar || IsYamlNullScalar(scalar))
        {
            throw new InvalidDataException($"Expected non-null scalar value for LOOT field '{fieldName}'.");
        }

        var value = scalar.Value;
        parser.MoveNext();
        return value;
    }

    private static uint ParseCrc32Value(string rawValue, string? pluginName)
    {
        var trimmed = rawValue.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(trimmed[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexCrc))
        {
            return hexCrc;
        }

        if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decimalCrc))
        {
            return decimalCrc;
        }

        throw new InvalidDataException(
            $"Invalid CRC-32 value '{rawValue}' in LOOT entry for plugin '{pluginName ?? "<unknown>"}'.");
    }

    private static uint ParseUnsignedIntValue(string rawValue, string fieldName, string? pluginName)
    {
        var trimmed = rawValue.Trim();
        if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        throw new InvalidDataException(
            $"Invalid unsigned integer '{rawValue}' for '{fieldName}' in LOOT entry for plugin '{pluginName ?? "<unknown>"}'.");
    }

    private static bool IsYamlNullScalar(Scalar scalar)
    {
        if (!scalar.IsPlainImplicit)
        {
            return false;
        }

        return string.IsNullOrEmpty(scalar.Value)
            || scalar.Value.Equals("~", StringComparison.Ordinal)
            || scalar.Value.Equals("null", StringComparison.OrdinalIgnoreCase);
    }

    private ref struct ParseContext
    {
        public IParser Parser { get; }
        public MergeAliasTrackingParser AliasTracker { get; }
        public string? SourceFilePath { get; }
        public List<LootDiagnosticWarning> Warnings { get; }
        public ILogger<LootYamlParser> Logger { get; }
        public int SkippedConditionalCount { get; private set; }

        public ParseContext(
            IParser parser,
            MergeAliasTrackingParser aliasTracker,
            string? sourceFilePath,
            List<LootDiagnosticWarning> warnings,
            ILogger<LootYamlParser> logger)
        {
            Parser = parser;
            AliasTracker = aliasTracker;
            SourceFilePath = sourceFilePath;
            Warnings = warnings;
            Logger = logger;
            SkippedConditionalCount = 0;
        }

        public void RecordSkippedConditionalEntry(string entryKind, string? pluginName, string condition)
        {
            SkippedConditionalCount++;
            var targetPlugin = pluginName ?? "<unknown>";
            Logger.LogDebug(
                "Ignored conditional LOOT '{EntryKind}' entry for '{Plugin}' in '{SourceFile}' (condition: {Condition}).",
                entryKind,
                targetPlugin,
                SourceFilePath ?? "<inline>",
                condition);

            Warnings.Add(new LootDiagnosticWarning(
                Code: LootDiagnosticCodes.ConditionalEntrySkipped,
                Message: $"Ignored conditional LOOT '{entryKind}' entry for '{targetPlugin}' (condition evaluation is not enabled in v1).",
                FilePath: SourceFilePath,
                Detail: condition));
        }
    }

    /// <summary>
    /// Lightweight IParser decorator placed underneath <see cref="MergingParser"/> to record
    /// YAML 1.1 merge-key aliases (such as '&lt;&lt;: *reqManualFix') and explicit key positions
    /// before MergingParser expands '&lt;&lt;' keys in the event stream.
    /// </summary>
    private sealed class MergeAliasTrackingParser : IParser
    {
        private readonly IParser _inner;
        private readonly Stack<ContainerFrame> _frames = new();
        private readonly Dictionary<long, HashSet<string>> _aliasesByMappingIndex = new();
        private readonly HashSet<(long MappingStartIndex, long KeyStartIndex)> _explicitKeyEvents = new();

        public MergeAliasTrackingParser(IParser inner)
        {
            _inner = inner;
        }

        public ParsingEvent? Current => _inner.Current;

        public bool MoveNext()
        {
            if (!_inner.MoveNext())
            {
                return false;
            }

            ObserveEvent(_inner.Current!);
            return true;
        }

        public bool HasMergeAlias(long mappingStartIndex, string aliasName)
            => _aliasesByMappingIndex.TryGetValue(mappingStartIndex, out var aliases)
                && aliases.Contains(aliasName);

        public bool IsExplicitKeyEvent(long mappingStartIndex, long keyStartIndex)
            => _explicitKeyEvents.Contains((mappingStartIndex, keyStartIndex));

        private void ObserveEvent(ParsingEvent ev)
        {
            switch (ev)
            {
                case MappingStart mappingStart:
                {
                    var parentWasKey = _frames.Count > 0 && _frames.Peek().IsMapping && _frames.Peek().ExpectingKey;
                    _frames.Push(ContainerFrame.ForMapping(mappingStart.Start.Index, parentWasKey));
                    break;
                }

                case MappingEnd:
                {
                    if (_frames.Count > 0)
                    {
                        var finished = _frames.Pop();
                        AdvanceParentAfterValueOrKey(finished.ParentWasKey);
                    }

                    break;
                }

                case SequenceStart:
                {
                    var parentWasKey = false;
                    var isMergeSequence = false;
                    long mergeOwnerIndex = -1;

                    if (_frames.Count > 0 && _frames.Peek().IsMapping)
                    {
                        var parent = _frames.Peek();
                        parentWasKey = parent.ExpectingKey;
                        if (!parentWasKey && parent.InMergeKey)
                        {
                            isMergeSequence = true;
                            mergeOwnerIndex = parent.MappingStartIndex;
                        }
                    }

                    _frames.Push(ContainerFrame.ForSequence(isMergeSequence, mergeOwnerIndex, parentWasKey));
                    break;
                }

                case SequenceEnd:
                {
                    if (_frames.Count > 0)
                    {
                        var finished = _frames.Pop();
                        AdvanceParentAfterValueOrKey(finished.ParentWasKey);
                    }

                    break;
                }

                case Scalar scalar:
                {
                    if (_frames.Count > 0 && _frames.Peek().IsMapping)
                    {
                        var top = _frames.Pop();
                        if (top.ExpectingKey)
                        {
                            top.InMergeKey = scalar.IsPlainImplicit && scalar.Value == "<<";
                            if (!top.InMergeKey)
                            {
                                _explicitKeyEvents.Add((top.MappingStartIndex, scalar.Start.Index));
                            }

                            top.ExpectingKey = false;
                        }
                        else
                        {
                            top.InMergeKey = false;
                            top.ExpectingKey = true;
                        }

                        _frames.Push(top);
                    }

                    break;
                }

                case AnchorAlias alias:
                {
                    if (_frames.Count > 0)
                    {
                        var top = _frames.Peek();
                        if (top.IsMapping)
                        {
                            top = _frames.Pop();
                            if (top.ExpectingKey)
                            {
                                top.InMergeKey = false;
                                top.ExpectingKey = false;
                            }
                            else
                            {
                                if (top.InMergeKey && !alias.Value.IsEmpty)
                                {
                                    RecordAlias(top.MappingStartIndex, alias.Value.Value);
                                }

                                top.InMergeKey = false;
                                top.ExpectingKey = true;
                            }

                            _frames.Push(top);
                        }
                        else if (top.IsMergeSequence && !alias.Value.IsEmpty)
                        {
                            RecordAlias(top.MergeOwnerIndex, alias.Value.Value);
                        }
                    }

                    break;
                }
            }
        }

        private void AdvanceParentAfterValueOrKey(bool finishedWasKey)
        {
            if (_frames.Count == 0 || !_frames.Peek().IsMapping)
            {
                return;
            }

            var parent = _frames.Pop();
            parent.ExpectingKey = !finishedWasKey;
            parent.InMergeKey = false;
            _frames.Push(parent);
        }

        private void RecordAlias(long mappingStartIndex, string aliasName)
        {
            if (!_aliasesByMappingIndex.TryGetValue(mappingStartIndex, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _aliasesByMappingIndex[mappingStartIndex] = set;
            }

            set.Add(aliasName);
        }

        private struct ContainerFrame
        {
            public bool IsMapping;
            public long MappingStartIndex;
            public bool ExpectingKey;
            public bool InMergeKey;
            public bool IsMergeSequence;
            public long MergeOwnerIndex;
            public bool ParentWasKey;

            public static ContainerFrame ForMapping(long startIndex, bool parentWasKey)
                => new()
                {
                    IsMapping = true,
                    MappingStartIndex = startIndex,
                    ExpectingKey = true,
                    ParentWasKey = parentWasKey
                };

            public static ContainerFrame ForSequence(bool isMergeSequence, long mergeOwnerIndex, bool parentWasKey)
                => new()
                {
                    IsMapping = false,
                    IsMergeSequence = isMergeSequence,
                    MergeOwnerIndex = mergeOwnerIndex,
                    ParentWasKey = parentWasKey
                };
        }
    }
}
