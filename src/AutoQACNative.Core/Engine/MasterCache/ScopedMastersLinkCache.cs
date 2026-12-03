using System.Diagnostics.CodeAnalysis;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Records;

#pragma warning disable CS0618 // Implementing obsolete untyped ILinkCache members intentionally to guard against _untypedMajorRecords

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Lightweight per-Plugin <see cref="ILinkCache"/> facade (ADR-0006) exposing strictly the Plugin's
/// ordered transitive Masters. Standardizes exclusively on typed per-Master <c>TryResolve</c> and
/// intercepts untyped <c>TryResolve(FormKey, out _)</c> probes (such as Mutagen's
/// <c>RecordTypeInfoCacheReader.IsOfRecordType&lt;T&gt;</c> on Faction-owned <c>COED</c> subrecords)
/// with an <c>IFactionGetter</c>-first probe + single-Master header scan fallback so Mutagen's
/// <c>_untypedMajorRecords</c> full-mod enumeration is NEVER triggered.
/// </summary>
public sealed class ScopedMastersLinkCache : ILinkCache
{
    private static readonly HashSet<RecordType> FactionSkipSet = [GameRecordTypeResolver.FactionRecordType];

    private readonly GameCategory _gameCategory;
    private readonly IReadOnlyList<IScopedMasterEntry> _listedEntries;
    private readonly IReadOnlyList<IScopedMasterEntry> _priorityEntries;
    private readonly Dictionary<ModKey, IScopedMasterEntry> _entriesByModKey;
    private readonly IReadOnlyList<IModGetter> _listedOrder;
    private readonly IReadOnlyList<IModGetter> _priorityOrder;

    public ScopedMastersLinkCache(
        GameCategory gameCategory,
        IReadOnlyList<IScopedMasterEntry> orderedMasterEntries)
    {
        ArgumentNullException.ThrowIfNull(orderedMasterEntries);

        _gameCategory = gameCategory;

        var count = orderedMasterEntries.Count;
        var listed = new IScopedMasterEntry[count];
        var priority = new IScopedMasterEntry[count];
        var listedMods = new IModGetter[count];
        var priorityMods = new IModGetter[count];
        var byModKey = new Dictionary<ModKey, IScopedMasterEntry>(count);

        for (var i = 0; i < count; i++)
        {
            var entry = orderedMasterEntries[i]
                ?? throw new ArgumentException($"Master entry at index {i} must not be null.", nameof(orderedMasterEntries));
            listed[i] = entry;
            priority[count - 1 - i] = entry;
            listedMods[i] = entry.ModOverlay;
            priorityMods[count - 1 - i] = entry.ModOverlay;
            byModKey[entry.ModKey] = entry;
        }

        _listedEntries = listed;
        _priorityEntries = priority;
        _entriesByModKey = byModKey;
        _listedOrder = listedMods;
        _priorityOrder = priorityMods;
    }

    public IReadOnlyList<IModGetter> ListedOrder => _listedOrder;
    public IReadOnlyList<IModGetter> PriorityOrder => _priorityOrder;

    /// <summary>
    /// Facade disposal never disposes the underlying shared cached Master entries.
    /// </summary>
    public void Dispose()
    {
        // Shared MasterCacheEntry lifetimes are managed by IMasterRunCache.
    }

    public bool TryGetLinkCacheForMod(ModKey modKey, [MaybeNullWhen(false)] out ILinkCache cache)
    {
        if (_entriesByModKey.TryGetValue(modKey, out var entry))
        {
            cache = entry.SingleModLinkCache;
            return true;
        }

        cache = default;
        return false;
    }

    private static bool IsUntypedMajorRecordType(Type type)
        => type == typeof(IMajorRecordGetter) || type == typeof(IMajorRecord);

    /// <summary>
    /// Guarded untyped FormKey lookup: probes IFactionGetter on formKey.ModKey first (COED fast path),
    /// then falls back to single-Master streaming header scanning -> typed TryResolve, ensuring
    /// Mutagen's _untypedMajorRecords full-mod enumeration is NEVER triggered.
    /// </summary>
    private bool TryResolveUntypedGuarded(
        FormKey formKey,
        [MaybeNullWhen(false)] out IMajorRecordGetter majorRec,
        out ModKey resolvedModKey,
        ResolveTarget target)
    {
        if (formKey.IsNull)
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        var hasOriginEntry = _entriesByModKey.TryGetValue(formKey.ModKey, out var originEntry);
        if (target == ResolveTarget.Origin && !hasOriginEntry)
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        // Fast path: IFactionGetter-first probe (COED ExtraData.Owner Faction probe).
        if (GameRecordTypeResolver.TryGetFactionGetterType(_gameCategory, out var factionGetterType))
        {
            if (hasOriginEntry)
            {
                originEntry!.NotifyTypeTouched(factionGetterType);
                if (originEntry.SingleModLinkCache.TryResolve(formKey, factionGetterType, out var originFaction, ResolveTarget.Origin))
                {
                    if (target == ResolveTarget.Origin)
                    {
                        majorRec = originFaction;
                        resolvedModKey = originEntry.ModKey;
                        return true;
                    }

                    // Return the winning override of this Faction across scoped Masters.
                    if (TryResolveTypedWithModKey(formKey, factionGetterType, out majorRec, out resolvedModKey, ResolveTarget.Winner))
                    {
                        return true;
                    }

                    majorRec = originFaction;
                    resolvedModKey = originEntry.ModKey;
                    return true;
                }
            }
            else if (target == ResolveTarget.Winner)
            {
                if (TryResolveTypedWithModKey(formKey, factionGetterType, out majorRec, out resolvedModKey, ResolveTarget.Winner))
                {
                    return true;
                }
            }
        }

        // Fallback path: lightweight single-Master header scan (skipping FACT, already probed) -> typed TryResolve.
        if (hasOriginEntry
            && originEntry!.TryFindRecordTypeByHeaderScan(formKey, FactionSkipSet, out var foundRecordType)
            && GameRecordTypeResolver.TryGetGetterTypeForRecordType(_gameCategory, foundRecordType, out var resolvedGetterType))
        {
            if (TryResolveTypedWithModKey(formKey, resolvedGetterType, out majorRec, out resolvedModKey, target))
            {
                return true;
            }
        }

        if (target == ResolveTarget.Winner)
        {
            for (var i = 0; i < _priorityEntries.Count; i++)
            {
                var candidate = _priorityEntries[i];
                if (hasOriginEntry && candidate.ModKey == originEntry!.ModKey)
                {
                    continue;
                }

                if (candidate.TryFindRecordTypeByHeaderScan(formKey, FactionSkipSet, out var fallbackRecordType)
                    && GameRecordTypeResolver.TryGetGetterTypeForRecordType(_gameCategory, fallbackRecordType, out var fallbackGetterType)
                    && TryResolveTypedWithModKey(formKey, fallbackGetterType, out majorRec, out resolvedModKey, ResolveTarget.Winner))
                {
                    return true;
                }
            }
        }

        majorRec = default;
        resolvedModKey = default;
        return false;
    }

    private bool TryResolveTypedWithModKey<TMajor>(
        FormKey formKey,
        [MaybeNullWhen(false)] out TMajor majorRec,
        out ModKey resolvedModKey,
        ResolveTarget target)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (formKey.IsNull)
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        if (IsUntypedMajorRecordType(typeof(TMajor)))
        {
            if (TryResolveUntypedGuarded(formKey, out var untyped, out resolvedModKey, target)
                && untyped is TMajor cast)
            {
                majorRec = cast;
                return true;
            }

            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        if (target == ResolveTarget.Origin)
        {
            if (_entriesByModKey.TryGetValue(formKey.ModKey, out var originEntry))
            {
                originEntry.NotifyTypeTouched(typeof(TMajor));
                if (originEntry.SingleModLinkCache.TryResolve<TMajor>(formKey, out majorRec, ResolveTarget.Origin))
                {
                    resolvedModKey = originEntry.ModKey;
                    return true;
                }
            }

            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(typeof(TMajor));
            if (entry.SingleModLinkCache.TryResolve<TMajor>(formKey, out majorRec, ResolveTarget.Winner))
            {
                resolvedModKey = entry.ModKey;
                return true;
            }
        }

        majorRec = default;
        resolvedModKey = default;
        return false;
    }

    private bool TryResolveTypedWithModKey(
        FormKey formKey,
        Type type,
        [MaybeNullWhen(false)] out IMajorRecordGetter majorRec,
        out ModKey resolvedModKey,
        ResolveTarget target)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (formKey.IsNull)
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        if (IsUntypedMajorRecordType(type))
        {
            return TryResolveUntypedGuarded(formKey, out majorRec, out resolvedModKey, target);
        }

        if (target == ResolveTarget.Origin)
        {
            if (_entriesByModKey.TryGetValue(formKey.ModKey, out var originEntry))
            {
                originEntry.NotifyTypeTouched(type);
                if (originEntry.SingleModLinkCache.TryResolve(formKey, type, out majorRec, ResolveTarget.Origin))
                {
                    resolvedModKey = originEntry.ModKey;
                    return true;
                }
            }

            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(type);
            if (entry.SingleModLinkCache.TryResolve(formKey, type, out majorRec, ResolveTarget.Winner))
            {
                resolvedModKey = entry.ModKey;
                return true;
            }
        }

        majorRec = default;
        resolvedModKey = default;
        return false;
    }

    private bool TryResolveEditorIdWithModKey<TMajor>(
        string editorId,
        [MaybeNullWhen(false)] out TMajor majorRec,
        out ModKey resolvedModKey)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (string.IsNullOrWhiteSpace(editorId) || IsUntypedMajorRecordType(typeof(TMajor)))
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(typeof(TMajor));
            if (entry.SingleModLinkCache.TryResolve<TMajor>(editorId, out majorRec))
            {
                resolvedModKey = entry.ModKey;
                return true;
            }
        }

        majorRec = default;
        resolvedModKey = default;
        return false;
    }

    private bool TryResolveEditorIdWithModKey(
        string editorId,
        Type type,
        [MaybeNullWhen(false)] out IMajorRecordGetter majorRec,
        out ModKey resolvedModKey)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (string.IsNullOrWhiteSpace(editorId) || IsUntypedMajorRecordType(type))
        {
            majorRec = default;
            resolvedModKey = default;
            return false;
        }

        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(type);
            if (entry.SingleModLinkCache.TryResolve(editorId, type, out majorRec))
            {
                resolvedModKey = entry.ModKey;
                return true;
            }
        }

        majorRec = default;
        resolvedModKey = default;
        return false;
    }

    #region TryResolve (FormKey / FormLink / Record / EditorID)

    public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveUntypedGuarded(formKey, out majorRec, out _, target);

    public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
    {
        // Untyped EditorID resolution would trigger _untypedMajorRecords across entire ESMs; disabled by design.
        majorRec = default;
        return false;
    }

    public bool TryResolve<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveTypedWithModKey(formKey, out majorRec, out _, target);

    public bool TryResolve<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolveTypedWithModKey(formLink.FormKey, out majorRec, out _, target);

    public bool TryResolve<TMajor>(TMajor record, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolveTypedWithModKey(record.FormKey, out majorRec, out _, target);

    public bool TryResolve<TMajor>(string editorId, [MaybeNullWhen(false)] out TMajor majorRec)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveEditorIdWithModKey(editorId, out majorRec, out _);

    public bool TryResolve(FormKey formKey, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveTypedWithModKey(formKey, type, out majorRec, out _, target);

    public bool TryResolve(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveTypedWithModKey(formLink.FormKey, formLink.Type, out majorRec, out _, target);

    public bool TryResolve(string editorId, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
        => TryResolveEditorIdWithModKey(editorId, type, out majorRec, out _);

    public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
        => TryResolve(formKey, (IEnumerable<Type>)types, out majorRec, out _, ResolveTarget.Winner);

    public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
        => TryResolve(editorId, (IEnumerable<Type>)types, out majorRec, out _);

    public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formKey, types, out majorRec, out _, target);

    public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (TryResolve(formKey, type, out majorRec, target))
            {
                matchedType = type;
                return true;
            }
        }

        majorRec = default;
        matchedType = default;
        return false;
    }

    public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
        => TryResolve(editorId, types, out majorRec, out _);

    public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            if (TryResolve(editorId, type, out majorRec))
            {
                matchedType = type;
                return true;
            }
        }

        majorRec = default;
        matchedType = default;
        return false;
    }

    #endregion

    #region Resolve (throwing)

    public IMajorRecordGetter Resolve(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formKey, out var rec, target)
            ? rec
            : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public IMajorRecordGetter Resolve(string editorId)
        => TryResolve(editorId, out var rec)
            ? rec
            : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public IMajorRecordGetter Resolve(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formKey, type, out var rec, target)
            ? rec
            : throw new MissingRecordException(formKey, type);

    public IMajorRecordGetter Resolve(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formLink, out var rec, target)
            ? rec
            : throw new MissingRecordException(formLink);

    public IMajorRecordGetter Resolve(string editorId, Type type)
        => TryResolve(editorId, type, out var rec)
            ? rec
            : throw new MissingRecordException(editorId, type);

    public IMajorRecordGetter Resolve(FormKey formKey, params Type[] types)
        => Resolve(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

    public IMajorRecordGetter Resolve(string editorId, params Type[] types)
        => Resolve(editorId, (IEnumerable<Type>)types);

    public IMajorRecordGetter Resolve(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
    {
        var typeArr = types as Type[] ?? types.ToArray();
        return TryResolve(formKey, typeArr, out var rec, out _, target)
            ? rec
            : throw new MissingRecordException(formKey, typeArr);
    }

    public IMajorRecordGetter Resolve(string editorId, IEnumerable<Type> types)
    {
        var typeArr = types as Type[] ?? types.ToArray();
        return TryResolve(editorId, typeArr, out var rec, out _)
            ? rec
            : throw new MissingRecordException(editorId, typeArr);
    }

    public TMajor Resolve<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolve<TMajor>(formKey, out var rec, target)
            ? rec
            : throw new MissingRecordException(formKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolve(formLink, out var rec, target)
            ? rec
            : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolve(record, out var rec, target)
            ? rec
            : throw new MissingRecordException(record.FormKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolve<TMajor>(editorId, out var rec)
            ? rec
            : throw new MissingRecordException(editorId, typeof(TMajor));

    #endregion

    #region ResolveAll (strictly via per-Master typed TryResolve)

    public IEnumerable<TMajor> ResolveAll<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (formKey.IsNull)
        {
            yield break;
        }

        if (IsUntypedMajorRecordType(typeof(TMajor)))
        {
            foreach (var rec in ResolveAll(formKey, target))
            {
                if (rec is TMajor cast)
                {
                    yield return cast;
                }
            }

            yield break;
        }

        var entries = target == ResolveTarget.Origin ? _listedEntries : _priorityEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.NotifyTypeTouched(typeof(TMajor));
            if (entry.SingleModLinkCache.TryResolve<TMajor>(formKey, out var rec, ResolveTarget.Winner))
            {
                yield return rec;
            }
        }
    }

    public IEnumerable<TMajor> ResolveAll<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveAll<TMajor>(record.FormKey, target);

    public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (formKey.IsNull)
        {
            yield break;
        }

        if (IsUntypedMajorRecordType(type))
        {
            foreach (var rec in ResolveAll(formKey, target))
            {
                yield return rec;
            }

            yield break;
        }

        var entries = target == ResolveTarget.Origin ? _listedEntries : _priorityEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.NotifyTypeTouched(type);
            if (entry.SingleModLinkCache.TryResolve(formKey, type, out var rec, ResolveTarget.Winner))
            {
                yield return rec;
            }
        }
    }

    public IEnumerable<IMajorRecordGetter> ResolveAll(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => ResolveAll(formLink.FormKey, formLink.Type, target);

    public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
    {
        if (!TryResolveUntypedGuarded(formKey, out var first, out _, ResolveTarget.Winner))
        {
            yield break;
        }

        var concreteGetterType = first.Registration.GetterType;
        foreach (var rec in ResolveAll(formKey, concreteGetterType, target))
        {
            yield return rec;
        }
    }

    #endregion

    #region SimpleContexts (backed strictly by typed TryResolve to avoid duplicate GRUP caches)

    public bool TryResolveSimpleContext(FormKey formKey, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        if (TryResolveUntypedGuarded(formKey, out var rec, out var modKey, target))
        {
            majorRec = new ModContext<IMajorRecordGetter>(modKey, parent: null, rec);
            return true;
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(string editorId, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
    {
        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (TryResolveTypedWithModKey<TMajor>(formKey, out var rec, out var modKey, target))
        {
            majorRec = new ModContext<TMajor>(modKey, parent: null, rec);
            return true;
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolveSimpleContext<TMajor>(formLink.FormKey, out majorRec, target);

    public bool TryResolveSimpleContext<TMajor>(string editorId, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (TryResolveEditorIdWithModKey<TMajor>(editorId, out var rec, out var modKey))
        {
            majorRec = new ModContext<TMajor>(modKey, parent: null, rec);
            return true;
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(FormKey formKey, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        if (TryResolveTypedWithModKey(formKey, type, out var rec, out var modKey, target))
        {
            majorRec = new ModContext<IMajorRecordGetter>(modKey, parent: null, rec);
            return true;
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formLink.FormKey, formLink.Type, out majorRec, target);

    public bool TryResolveSimpleContext(string editorId, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
    {
        if (TryResolveEditorIdWithModKey(editorId, type, out var rec, out var modKey))
        {
            majorRec = new ModContext<IMajorRecordGetter>(modKey, parent: null, rec);
            return true;
        }

        majorRec = default;
        return false;
    }

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formKey, out var ctx, target)
            ? ctx
            : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId)
        => TryResolveSimpleContext(editorId, out var ctx)
            ? ctx
            : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formKey, type, out var ctx, target)
            ? ctx
            : throw new MissingRecordException(formKey, type);

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formLink, out var ctx, target)
            ? ctx
            : throw new MissingRecordException(formLink);

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveSimpleContext<TMajor>(record.FormKey, target);

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId, Type type)
        => TryResolveSimpleContext(editorId, type, out var ctx)
            ? ctx
            : throw new MissingRecordException(editorId, type);

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveSimpleContext<TMajor>(formKey, out var ctx, target)
            ? ctx
            : throw new MissingRecordException(formKey, typeof(TMajor));

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolveSimpleContext(formLink, out var ctx, target)
            ? ctx
            : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveSimpleContext<TMajor>(editorId, out var ctx)
            ? ctx
            : throw new MissingRecordException(editorId, typeof(TMajor));

    public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (formKey.IsNull)
        {
            yield break;
        }

        if (IsUntypedMajorRecordType(typeof(TMajor)))
        {
            foreach (var ctx in ResolveAllSimpleContexts(formKey, target))
            {
                if (ctx.Record is TMajor cast)
                {
                    yield return new ModContext<TMajor>(ctx.ModKey, parent: null, cast);
                }
            }

            yield break;
        }

        var entries = target == ResolveTarget.Origin ? _listedEntries : _priorityEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.NotifyTypeTouched(typeof(TMajor));
            if (entry.SingleModLinkCache.TryResolve<TMajor>(formKey, out var rec, ResolveTarget.Winner))
            {
                yield return new ModContext<TMajor>(entry.ModKey, parent: null, rec);
            }
        }
    }

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (formKey.IsNull)
        {
            yield break;
        }

        if (IsUntypedMajorRecordType(type))
        {
            foreach (var ctx in ResolveAllSimpleContexts(formKey, target))
            {
                yield return ctx;
            }

            yield break;
        }

        var entries = target == ResolveTarget.Origin ? _listedEntries : _priorityEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.NotifyTypeTouched(type);
            if (entry.SingleModLinkCache.TryResolve(formKey, type, out var rec, ResolveTarget.Winner))
            {
                yield return new ModContext<IMajorRecordGetter>(entry.ModKey, parent: null, rec);
            }
        }
    }

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => ResolveAllSimpleContexts(formLink.FormKey, formLink.Type, target);

    public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveAllSimpleContexts<TMajor>(record.FormKey, target);

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
    {
        if (!TryResolveUntypedGuarded(formKey, out var first, out _, ResolveTarget.Winner))
        {
            yield break;
        }

        var concreteGetterType = first.Registration.GetterType;
        foreach (var ctx in ResolveAllSimpleContexts(formKey, concreteGetterType, target))
        {
            yield return ctx;
        }
    }

    #endregion

    #region IIdentifierLinkCache

    public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        if (TryResolve(formKey, out var rec, target))
        {
            editorId = rec.EditorID;
            return true;
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formKey, out var edid, target)
            ? edid
            : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
    {
        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId)
        => throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public bool TryResolveIdentifier(FormKey formKey, Type type, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        if (TryResolve(formKey, type, out var rec, target))
        {
            editorId = rec.EditorID;
            return true;
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formKey, type, out var edid, target)
            ? edid
            : throw new MissingRecordException(formKey, type);

    public bool TryResolveIdentifier(IFormLinkIdentifier formLink, out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formLink.FormKey, formLink.Type, out editorId, target);

    public string? ResolveIdentifier(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formLink, out var edid, target)
            ? edid
            : throw new MissingRecordException(formLink);

    public bool TryResolveIdentifier(string editorId, Type type, [MaybeNullWhen(false)] out FormKey formKey)
    {
        if (TryResolve(editorId, type, out var rec))
        {
            formKey = rec.FormKey;
            return true;
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId, Type type)
        => TryResolveIdentifier(editorId, type, out var fk)
            ? fk
            : throw new MissingRecordException(editorId, type);

    public bool TryResolveIdentifier<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier(formKey, typeof(TMajor), out editorId, target);

    public string? ResolveIdentifier<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier<TMajor>(formKey, out var edid, target)
            ? edid
            : throw new MissingRecordException(formKey, typeof(TMajor));

    public bool TryResolveIdentifier<TMajor>(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier(editorId, typeof(TMajor), out formKey);

    public FormKey ResolveIdentifier<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier<TMajor>(editorId, out var fk)
            ? fk
            : throw new MissingRecordException(editorId, typeof(TMajor));

    public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, params Type[] types)
        => TryResolveIdentifier(formKey, (IEnumerable<Type>)types, out editorId, out _, ResolveTarget.Winner);

    public string? ResolveIdentifier(FormKey formKey, params Type[] types)
        => ResolveIdentifier(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

    public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey, params Type[] types)
        => TryResolveIdentifier(editorId, (IEnumerable<Type>)types, out formKey, out _);

    public FormKey ResolveIdentifier(string editorId, params Type[] types)
        => ResolveIdentifier(editorId, (IEnumerable<Type>)types);

    public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formKey, types, out editorId, out _, target);

    public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
    {
        if (TryResolve(formKey, types, out var rec, out matchedType, target))
        {
            editorId = rec.EditorID;
            return true;
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
    {
        var typeArr = types as Type[] ?? types.ToArray();
        return TryResolveIdentifier(formKey, typeArr, out var edid, out _, target)
            ? edid
            : throw new MissingRecordException(formKey, typeArr);
    }

    public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey)
        => TryResolveIdentifier(editorId, types, out formKey, out _);

    public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey, [MaybeNullWhen(false)] out Type matchedType)
    {
        if (TryResolve(editorId, types, out var rec, out matchedType))
        {
            formKey = rec.FormKey;
            return true;
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId, IEnumerable<Type> types)
    {
        var typeArr = types as Type[] ?? types.ToArray();
        return TryResolveIdentifier(editorId, typeArr, out var fk, out _)
            ? fk
            : throw new MissingRecordException(editorId, typeArr);
    }

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(Type type, CancellationToken? cancel = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (IsUntypedMajorRecordType(type))
        {
            yield break;
        }

        var seen = new HashSet<FormKey>();
        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            cancel?.ThrowIfCancellationRequested();
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(type);
            foreach (var id in entry.SingleModLinkCache.AllIdentifiers(type, cancel))
            {
                if (seen.Add(id.FormKey))
                {
                    yield return id;
                }
            }
        }
    }

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers<TMajor>(CancellationToken? cancel = null)
        where TMajor : class, IMajorRecordQueryableGetter
        => AllIdentifiers(typeof(TMajor), cancel);

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(IEnumerable<Type> types, CancellationToken? cancel = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        var seen = new HashSet<FormKey>();
        foreach (var type in types)
        {
            foreach (var id in AllIdentifiers(type, cancel))
            {
                if (seen.Add(id.FormKey))
                {
                    yield return id;
                }
            }
        }
    }

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(params Type[] types)
        => AllIdentifiers((IEnumerable<Type>)types, cancel: null);

    #endregion

    #region Warmup & IWinningOverrideProvider

    public void Warmup(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (IsUntypedMajorRecordType(type))
        {
            return;
        }

        for (var i = 0; i < _listedEntries.Count; i++)
        {
            var entry = _listedEntries[i];
            entry.NotifyTypeTouched(type);
            entry.SingleModLinkCache.Warmup(type);
        }
    }

    public void Warmup<TMajor>()
        => Warmup(typeof(TMajor));

    public void Warmup(params Type[] types)
        => Warmup((IEnumerable<Type>)types);

    public void Warmup(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        foreach (var type in types)
        {
            Warmup(type);
        }
    }

    public IEnumerable<TMajor> WinningOverrides<TMajor>(bool includeDeletedRecords = false)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        if (IsUntypedMajorRecordType(typeof(TMajor)))
        {
            yield break;
        }

        foreach (var rec in WinningOverrides(typeof(TMajor), includeDeletedRecords))
        {
            if (rec is TMajor cast)
            {
                yield return cast;
            }
        }
    }

    public IEnumerable<IMajorRecordGetter> WinningOverrides(Type type, bool includeDeletedRecords = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (IsUntypedMajorRecordType(type))
        {
            yield break;
        }

        var seen = new HashSet<FormKey>();
        for (var i = 0; i < _priorityEntries.Count; i++)
        {
            var entry = _priorityEntries[i];
            entry.NotifyTypeTouched(type);
            foreach (var rec in entry.ModOverlay.EnumerateMajorRecords(type))
            {
                if (!seen.Add(rec.FormKey))
                {
                    continue;
                }

                if (!includeDeletedRecords && rec.IsDeleted)
                {
                    continue;
                }

                yield return rec;
            }
        }
    }

    #endregion
}
