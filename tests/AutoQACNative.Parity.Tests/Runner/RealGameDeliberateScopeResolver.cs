using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Oracle;
using Loqui;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Strictly verifies and scopes known, evidence-backed deliberate divergences on real-game plugins
/// (Tier 3 <c>RealGameParity</c>) without hardcoded FormIDs or wildcard allowlists.
/// <para>
/// Every record admitted into <see cref="OracleComparisonOptions"/> MUST pass an independent,
/// deterministic proof against the real plugin binaries, staged localization archives, and xEdit's log:
/// <list type="number">
///   <item><see cref="FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm"/>:
///     proven when xEdit's own log reports <c>Setting Persistent: [SIG:FORMID]</c> on an initially non-persistent record.</item>
///   <item><see cref="FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained"/>:
///     proven when an extra <c>CELL</c> in AutoQACNative contains &gt; 0 surviving children and EVERY child is a repaired UDR
///     that xEdit relocated under a different parent <c>CELL</c>.</item>
///   <item><see cref="FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved"/>:
///     proven on localized plugins when an extra record's English <see cref="ITranslatedStringGetter"/> values match its
///     winning master while at least one non-English language differs in the staged official strings archives.</item>
///   <item>Bottom-up parent container cascade: an extra parent container (<c>DIAL</c>, <c>CELL</c>, <c>WRLD</c>) is admitted
///     under the same proven kind ONLY when it has &gt; 0 surviving children in AutoQACNative and EVERY surviving child is
///     itself proven.</item>
/// </list>
/// </para>
/// </summary>
public static partial class RealGameDeliberateScopeResolver
{
    [GeneratedRegex(@"Setting Persistent:\s*\[([A-Z0-9_]{4}):([0-9A-Fa-f]{8})\]", RegexOptions.CultureInvariant)]
    private static partial Regex SettingPersistentRegex();

    public static OracleComparisonOptions Resolve(
        TargetGame targetGame,
        PluginKey plugin,
        string autoQacDataDirectory,
        string autoQacTargetPluginPath,
        IReadOnlyList<PluginKey> loadOrderPlugins,
        byte[] inputBytes,
        byte[] autoQacBytes,
        byte[] xEditBytes,
        string xEditRawLogText,
        PluginCleaningResult autoQacResult,
        IPluginFrameScanner? frameScanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(autoQacDataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(autoQacTargetPluginPath);
        ArgumentNullException.ThrowIfNull(loadOrderPlugins);
        ArgumentNullException.ThrowIfNull(inputBytes);
        ArgumentNullException.ThrowIfNull(autoQacBytes);
        ArgumentNullException.ThrowIfNull(xEditBytes);
        ArgumentNullException.ThrowIfNull(xEditRawLogText);
        ArgumentNullException.ThrowIfNull(autoQacResult);

        var scanner = frameScanner ?? StructuralParityChecker.GetDefaultScanner();
        var inputIndex = ScanBytes(scanner, inputBytes, plugin, targetGame);
        var autoIndex = ScanBytes(scanner, autoQacBytes, plugin, targetGame);
        var xEditIndex = ScanBytes(scanner, xEditBytes, plugin, targetGame);

        var extraRecords = new List<FramedRecord>();
        foreach (var rec in autoIndex.Records)
        {
            if (!xEditIndex.TryGetRecord(rec.FormKey, out _))
            {
                extraRecords.Add(rec);
            }
        }

        if (extraRecords.Count == 0)
        {
            return OracleComparisonOptions.Default;
        }

        var provenance = new Dictionary<PluginFormKey, FixtureDeliberateDivergenceKind>();

        // Proof 1: xEdit Setting Persistent: [SIG:FORMID] during Pass 1 save -> Pass 2 ITM
        var persistenceFixedKeys = ParseSettingPersistentKeys(xEditRawLogText, loadOrderPlugins, inputIndex, plugin);
        foreach (var rec in extraRecords)
        {
            if (persistenceFixedKeys.Contains(rec.FormKey)
                && inputIndex.TryGetRecord(rec.FormKey, out var inputRec)
                && !inputRec.IsPersistent)
            {
                provenance[rec.FormKey] = FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm;
            }
        }

        // Proof 2: Surgical in-place UDR container CELL retained when xEdit relocated every child UDR to another CELL
        var repairedUdrKeys = CollectRepairedUdrKeys(inputIndex, autoIndex, autoQacResult);
        foreach (var rec in extraRecords)
        {
            if (provenance.ContainsKey(rec.FormKey))
            {
                continue;
            }

            if (rec.Identity.Signature.Equals("CELL", StringComparison.Ordinal)
                && IsProvenSurgicalInPlaceUdrContainerCell(rec, autoIndex, xEditIndex, repairedUdrKeys))
            {
                provenance[rec.FormKey] = FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained;
            }
        }

        // Proof 3: Multi-language localization divergence (English equal, non-English differs in official .strings/.bsa/.ba2)
        if (autoIndex.Header.IsLocalized)
        {
            var unresolved = extraRecords.Where(r => !provenance.ContainsKey(r.FormKey)).ToList();
            if (unresolved.Count > 0)
            {
                var multiLangProven = FindProvenMultiLanguageRecords(
                    targetGame,
                    plugin,
                    autoQacDataDirectory,
                    autoQacTargetPluginPath,
                    inputIndex.Header.DeclaredMasters,
                    unresolved);

                foreach (var fk in multiLangProven)
                {
                    provenance[fk] = FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved;
                }
            }
        }

        // Proof 4: Bottom-up parent container cascade (DIAL / CELL / WRLD whose surviving children in autoIndex are ALL proven)
        var addedParent = true;
        while (addedParent)
        {
            addedParent = false;
            foreach (var rec in extraRecords)
            {
                if (provenance.ContainsKey(rec.FormKey) || rec.ChildGroupIndex is null)
                {
                    continue;
                }

                if (!rec.Identity.Signature.Equals("DIAL", StringComparison.Ordinal)
                    && !rec.Identity.Signature.Equals("CELL", StringComparison.Ordinal)
                    && !rec.Identity.Signature.Equals("WRLD", StringComparison.Ordinal))
                {
                    continue;
                }

                var children = CollectDescendantRecords(autoIndex, rec.ChildGroupIndex.Value);
                if (children.Count == 0)
                {
                    continue;
                }

                FixtureDeliberateDivergenceKind? inheritedKind = null;
                var allChildrenProven = true;
                foreach (var child in children)
                {
                    if (!provenance.TryGetValue(child.FormKey, out var childKind))
                    {
                        allChildrenProven = false;
                        break;
                    }

                    inheritedKind ??= childKind;
                }

                if (allChildrenProven && inheritedKind is { } kind)
                {
                    provenance[rec.FormKey] = kind;
                    addedParent = true;
                }
            }
        }

        if (provenance.Count == 0)
        {
            return OracleComparisonOptions.Default;
        }

        var deliberateKinds = new HashSet<FixtureDeliberateDivergenceKind>();
        var allScopedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scopedByKind = new Dictionary<FixtureDeliberateDivergenceKind, HashSet<string>>();

        foreach (var (fk, kind) in provenance)
        {
            deliberateKinds.Add(kind);
            var canonical = SurvivingRecordKey.FormatCanonicalFormKey(fk);
            allScopedKeys.Add(canonical);
            if (!scopedByKind.TryGetValue(kind, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                scopedByKind[kind] = set;
            }

            set.Add(canonical);
        }

        var readOnlyByKind = scopedByKind.ToDictionary(
            static kv => kv.Key,
            static kv => (IReadOnlySet<string>)kv.Value);

        scopedByKind.TryGetValue(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved, out var multiLangSet);
        scopedByKind.TryGetValue(FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm, out var persistenceSet);
        scopedByKind.TryGetValue(FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained, out var udrCellSet);

        return new OracleComparisonOptions
        {
            DeliberateDivergences = deliberateKinds,
            ScopedDeliberateRecordKeys = allScopedKeys,
            ScopedDeliberateRecordKeysByKind = readOnlyByKind,
            ExpectedLocalizedMultiLanguageItmPreservedCount = multiLangSet?.Count ?? 0,
            ExpectedXEditMasterUpdatePersistencePass2ItmCount = persistenceSet?.Count ?? 0,
            ExpectedSurgicalInPlaceUdrContainerCellRetainedCount = udrCellSet?.Count ?? 0
        };
    }

    private static HashSet<PluginFormKey> ParseSettingPersistentKeys(
        string xEditRawLogText,
        IReadOnlyList<PluginKey> loadOrderPlugins,
        PluginFrameIndex inputIndex,
        PluginKey targetPlugin)
    {
        var results = new HashSet<PluginFormKey>();
        foreach (Match match in SettingPersistentRegex().Matches(xEditRawLogText))
        {
            if (!uint.TryParse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var loadOrderFormId))
            {
                continue;
            }

            var masterIdx = (int)(loadOrderFormId >> 24);
            var localId = loadOrderFormId & 0x00FF_FFFFu;

            PluginKey originating;
            if (masterIdx < loadOrderPlugins.Count)
            {
                originating = loadOrderPlugins[masterIdx];
            }
            else if (masterIdx < inputIndex.Header.DeclaredMasters.Count)
            {
                originating = inputIndex.Header.DeclaredMasters[masterIdx];
            }
            else
            {
                originating = targetPlugin;
            }

            results.Add(new PluginFormKey(originating, localId));
        }

        return results;
    }

    private static HashSet<PluginFormKey> CollectRepairedUdrKeys(
        PluginFrameIndex inputIndex,
        PluginFrameIndex autoIndex,
        PluginCleaningResult autoQacResult)
    {
        var set = new HashSet<PluginFormKey>();
        foreach (var finding in autoQacResult.Findings)
        {
            if (finding.Category == CleaningFindingCategory.Udr
                && finding.Action == CleaningFindingAction.UndeletedAndDisabled
                && finding.Record is { } rec)
            {
                set.Add(new PluginFormKey(rec.OriginatingPlugin, rec.FormId));
            }
        }

        foreach (var autoRec in autoIndex.Records)
        {
            if (!autoRec.IsDeleted
                && QacUdrSignatures.IsRepairablePlacedRefSignature(autoRec.Identity.Signature)
                && inputIndex.TryGetRecord(autoRec.FormKey, out var inputRec)
                && inputRec.IsDeleted)
            {
                set.Add(autoRec.FormKey);
            }
        }

        return set;
    }

    private static bool IsProvenSurgicalInPlaceUdrContainerCell(
        FramedRecord autoCellRec,
        PluginFrameIndex autoIndex,
        PluginFrameIndex xEditIndex,
        HashSet<PluginFormKey> repairedUdrKeys)
    {
        if (autoCellRec.ChildGroupIndex is null)
        {
            return false;
        }

        var children = CollectDescendantRecords(autoIndex, autoCellRec.ChildGroupIndex.Value);
        if (children.Count == 0)
        {
            return false;
        }

        foreach (var child in children)
        {
            if (!repairedUdrKeys.Contains(child.FormKey))
            {
                return false;
            }

            if (!xEditIndex.TryGetRecord(child.FormKey, out var xEditChild))
            {
                return false;
            }

            var xEditParentCell = FindEnclosingCellFormKey(xEditIndex, xEditChild);
            if (xEditParentCell is null || xEditParentCell.Value == autoCellRec.FormKey)
            {
                return false;
            }
        }

        return true;
    }

    private static PluginFormKey? FindEnclosingCellFormKey(PluginFrameIndex index, FramedRecord record)
    {
        var groupIdx = record.ParentGroupIndex;
        while (groupIdx >= 0 && groupIdx < index.Groups.Count)
        {
            var group = index.Groups[groupIdx];
            if (group.GroupType == PluginGroupType.CellChildren)
            {
                return group.ParentFormKey;
            }

            groupIdx = group.ParentGroupIndex;
        }

        return null;
    }

    private static List<FramedRecord> CollectDescendantRecords(PluginFrameIndex index, int rootGroupIndex)
    {
        var result = new List<FramedRecord>();
        var stack = new Stack<int>();
        stack.Push(rootGroupIndex);

        while (stack.Count > 0)
        {
            var gIdx = stack.Pop();
            var group = index.Groups[gIdx];
            foreach (var recIdx in group.DirectChildRecordIndices)
            {
                result.Add(index.Records[recIdx]);
            }

            foreach (var childGroupIdx in group.DirectChildGroupIndices)
            {
                stack.Push(childGroupIdx);
            }
        }

        return result;
    }

    private static HashSet<PluginFormKey> FindProvenMultiLanguageRecords(
        TargetGame targetGame,
        PluginKey plugin,
        string dataDirectory,
        string targetPluginPath,
        IReadOnlyList<PluginKey> declaredMasters,
        IReadOnlyList<FramedRecord> candidates)
    {
        var proven = new HashSet<PluginFormKey>();
        var disposables = new List<IDisposable>();

        try
        {
            var readParams = new BinaryReadParameters
            {
                Parallel = false,
                ThrowOnUnknownSubrecord = false
            };

            var targetModKey = ModKey.FromFileName(plugin.FileName);
            var targetOverlay = OpenOverlay(targetGame, new ModPath(targetModKey, targetPluginPath), readParams);
            disposables.Add(targetOverlay);
            var targetLinkCache = CreateLinkCache(targetGame, targetOverlay);

            var masterCaches = new List<ILinkCache>(declaredMasters.Count);
            foreach (var master in declaredMasters)
            {
                var masterPath = Path.Combine(dataDirectory, master.FileName);
                if (!File.Exists(masterPath))
                {
                    continue;
                }

                var masterModKey = ModKey.FromFileName(master.FileName);
                var masterOverlay = OpenOverlay(targetGame, new ModPath(masterModKey, masterPath), readParams);
                disposables.Add(masterOverlay);
                masterCaches.Add(CreateLinkCache(targetGame, masterOverlay));
            }

            foreach (var candidate in candidates)
            {
                var mutagenFk = new FormKey(
                    ModKey.FromFileName(candidate.FormKey.OriginatingPlugin.FileName),
                    candidate.FormKey.FormId);

                if (!targetLinkCache.TryResolve<IMajorRecordGetter>(mutagenFk, out var targetRec))
                {
                    continue;
                }

                IMajorRecordGetter? winningMasterRec = null;
                for (var m = masterCaches.Count - 1; m >= 0; m--)
                {
                    if (masterCaches[m].TryResolve<IMajorRecordGetter>(mutagenFk, out var masterRec))
                    {
                        winningMasterRec = masterRec;
                        break;
                    }
                }

                if (winningMasterRec is null)
                {
                    continue;
                }

                if (HasNonEnglishOnlyTranslatedStringDifference(targetRec, winningMasterRec))
                {
                    proven.Add(candidate.FormKey);
                }
            }
        }
        finally
        {
            for (var i = disposables.Count - 1; i >= 0; i--)
            {
                disposables[i].Dispose();
            }
        }

        return proven;
    }

    private static IModDisposeGetter OpenOverlay(TargetGame targetGame, ModPath modPath, BinaryReadParameters readParams)
        => targetGame switch
        {
            TargetGame.SkyrimSE => SkyrimMod.CreateFromBinaryOverlay(modPath, SkyrimRelease.SkyrimSE, readParams),
            TargetGame.Fallout4 => Fallout4Mod.CreateFromBinaryOverlay(modPath, Fallout4Release.Fallout4, readParams),
            _ => throw new ArgumentOutOfRangeException(nameof(targetGame), targetGame, "Unsupported TargetGame.")
        };

    private static ILinkCache CreateLinkCache(TargetGame targetGame, IModGetter mod)
        => targetGame switch
        {
            TargetGame.SkyrimSE => ((ISkyrimModGetter)mod).ToImmutableLinkCache(),
            TargetGame.Fallout4 => ((IFallout4ModGetter)mod).ToImmutableLinkCache(),
            _ => throw new ArgumentOutOfRangeException(nameof(targetGame), targetGame, "Unsupported TargetGame.")
        };

    private static bool HasNonEnglishOnlyTranslatedStringDifference(IMajorRecordGetter targetRec, IMajorRecordGetter masterRec)
    {
        var targetStrings = new Dictionary<string, ITranslatedStringGetter>(StringComparer.Ordinal);
        var masterStrings = new Dictionary<string, ITranslatedStringGetter>(StringComparer.Ordinal);

        CollectTranslatedStrings(targetRec, string.Empty, targetStrings, depth: 0);
        CollectTranslatedStrings(masterRec, string.Empty, masterStrings, depth: 0);

        var allPaths = new HashSet<string>(targetStrings.Keys, StringComparer.Ordinal);
        allPaths.UnionWith(masterStrings.Keys);

        var sawNonEnglishDiff = false;
        foreach (var path in allPaths)
        {
            targetStrings.TryGetValue(path, out var tStr);
            masterStrings.TryGetValue(path, out var mStr);

            var tEnglish = GetEnglishText(tStr);
            var mEnglish = GetEnglishText(mStr);
            if (!string.Equals(tEnglish, mEnglish, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (NonEnglishLanguagesDiffer(tStr, mStr))
            {
                sawNonEnglishDiff = true;
            }
        }

        return sawNonEnglishDiff;
    }

    private static void CollectTranslatedStrings(
        object? node,
        string path,
        Dictionary<string, ITranslatedStringGetter> output,
        int depth)
    {
        if (node is null || depth > 8)
        {
            return;
        }

        if (node is ITranslatedStringGetter translated)
        {
            output[path] = translated;
            return;
        }

        if (node is string || node.GetType().IsPrimitive || node.GetType().IsEnum)
        {
            return;
        }

        if (node is IEnumerable enumerable and not ILoquiObject)
        {
            var idx = 0;
            foreach (var item in enumerable)
            {
                if (item is IMajorRecordGetter)
                {
                    // Do not descend into nested child major records (e.g., DIAL.Responses, CELL.Persistent/Temporary).
                    continue;
                }

                CollectTranslatedStrings(item, $"{path}[{idx}]", output, depth + 1);
                idx++;
            }

            return;
        }

        if (node is ILoquiObject loqui)
        {
            var getterType = loqui.Registration.GetterType;
            var props = GetOrderedGetterProperties(getterType);
            foreach (var prop in props)
            {
                if (prop.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                // Skip major-record properties, major-record collections, and FormLink navigation properties
                var propType = prop.PropertyType;
                if (typeof(IMajorRecordGetter).IsAssignableFrom(propType)
                    || typeof(IFormLinkGetter).IsAssignableFrom(propType)
                    || IsMajorRecordCollectionType(propType))
                {
                    continue;
                }

                object? val;
                try
                {
                    val = prop.GetValue(node);
                }
                catch
                {
                    continue;
                }

                if (val is null || val is IMajorRecordGetter)
                {
                    continue;
                }

                var childPath = string.IsNullOrEmpty(path) ? prop.Name : $"{path}.{prop.Name}";
                CollectTranslatedStrings(val, childPath, output, depth + 1);
            }
        }
    }

    private static readonly Dictionary<Type, PropertyInfo[]> PropertyCache = new();

    private static bool IsMajorRecordCollectionType(Type type)
    {
        if (type == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(type))
        {
            return false;
        }

        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
            {
                if (typeof(IMajorRecordGetter).IsAssignableFrom(arg))
                {
                    return true;
                }
            }
        }

        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                var elem = iface.GetGenericArguments()[0];
                if (typeof(IMajorRecordGetter).IsAssignableFrom(elem))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static PropertyInfo[] GetOrderedGetterProperties(Type getterType)
    {
        lock (PropertyCache)
        {
            if (PropertyCache.TryGetValue(getterType, out var cached))
            {
                return cached;
            }
        }

        var orderedTypes = new List<Type> { getterType };
        if (getterType.IsInterface)
        {
            var interfaces = getterType.GetInterfaces();
            Array.Sort(interfaces, static (a, b) =>
            {
                var depthCompare = b.GetInterfaces().Length.CompareTo(a.GetInterfaces().Length);
                return depthCompare != 0 ? depthCompare : string.CompareOrdinal(a.FullName, b.FullName);
            });
            orderedTypes.AddRange(interfaces);
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var props = new List<PropertyInfo>();
        foreach (var t in orderedTypes)
        {
            foreach (var prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                // Most-derived interface wins so ITranslatedStringGetter? shadows string? (e.g. Name).
                if (seenNames.Add(prop.Name))
                {
                    props.Add(prop);
                }
            }
        }

        var result = props.ToArray();
        lock (PropertyCache)
        {
            PropertyCache[getterType] = result;
        }

        return result;
    }

    private static string GetEnglishText(ITranslatedStringGetter? str)
    {
        if (str is null)
        {
            return string.Empty;
        }

        return str.TryLookup(Language.English, out var text) && text is not null ? text : string.Empty;
    }

    private static bool NonEnglishLanguagesDiffer(ITranslatedStringGetter? targetStr, ITranslatedStringGetter? masterStr)
    {
        var tMap = new Dictionary<Language, string>();
        if (targetStr is not null)
        {
            foreach (var pair in targetStr)
            {
                if (pair.Key != Language.English)
                {
                    tMap[pair.Key] = pair.Value ?? string.Empty;
                }
            }
        }

        var mMap = new Dictionary<Language, string>();
        if (masterStr is not null)
        {
            foreach (var pair in masterStr)
            {
                if (pair.Key != Language.English)
                {
                    mMap[pair.Key] = pair.Value ?? string.Empty;
                }
            }
        }

        var allLangs = new HashSet<Language>(tMap.Keys);
        allLangs.UnionWith(mMap.Keys);
        foreach (var lang in allLangs)
        {
            tMap.TryGetValue(lang, out var tv);
            mMap.TryGetValue(lang, out var mv);
            if (!string.Equals(tv ?? string.Empty, mv ?? string.Empty, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static PluginFrameIndex ScanBytes(
        IPluginFrameScanner scanner,
        byte[] bytes,
        PluginKey pluginKey,
        TargetGame targetGame)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        return scanner.Scan(ms, pluginKey, targetGame);
    }
}
