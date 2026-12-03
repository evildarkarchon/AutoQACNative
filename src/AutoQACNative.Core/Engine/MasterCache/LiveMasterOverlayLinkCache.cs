using System.Diagnostics.CodeAnalysis;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Records;

#pragma warning disable CS0618 // Delegating obsolete untyped ILinkCache members intentionally to active guarded ScopedMastersLinkCache

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Lightweight dynamic <see cref="ILinkCache"/> delegator passed into cached Master overlays'
/// <c>BinaryReadParameters.LinkCache</c>. Holds ZERO strong references to any <see cref="MasterCacheEntry"/>
/// or <see cref="IModGetter"/>, delegating all lookups to <see cref="MasterRunCache"/>'s currently active
/// <see cref="ScopedMastersLinkCache"/> so evicted/invalidated Masters are immediately GC-reclaimable
/// and cross-Master <c>COED</c> probes always resolve against live, non-disposed Masters.
/// </summary>
internal sealed class LiveMasterOverlayLinkCache : ILinkCache
{
    private readonly MasterRunCache _owner;

    public LiveMasterOverlayLinkCache(MasterRunCache owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    private ILinkCache? ResolveActiveCache() => _owner.GetCurrentLiveScopedLinkCache();

    public IReadOnlyList<IModGetter> ListedOrder
        => ResolveActiveCache()?.ListedOrder ?? Array.Empty<IModGetter>();

    public IReadOnlyList<IModGetter> PriorityOrder
        => ResolveActiveCache()?.PriorityOrder ?? Array.Empty<IModGetter>();

    public void Dispose()
    {
        // Lifetime is owned by MasterRunCache; never disposes active scopes or shared Master entries.
    }

    public bool TryGetLinkCacheForMod(ModKey modKey, [MaybeNullWhen(false)] out ILinkCache cache)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryGetLinkCacheForMod(modKey, out cache);
        }

        cache = default;
        return false;
    }

    public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formLink, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve<TMajor>(TMajor record, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(record, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve<TMajor>(string editorId, [MaybeNullWhen(false)] out TMajor majorRec)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(FormKey formKey, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, type, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formLink, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(string editorId, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, type, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, out majorRec, types);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, out majorRec, types);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, types, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(formKey, types, out majorRec, out matchedType, target);
        }

        majorRec = default;
        matchedType = default;
        return false;
    }

    public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, types, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolve(editorId, types, out majorRec, out matchedType);
        }

        majorRec = default;
        matchedType = default;
        return false;
    }

    public IMajorRecordGetter Resolve(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formKey, out var rec, target) ? rec : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public IMajorRecordGetter Resolve(string editorId)
        => TryResolve(editorId, out var rec) ? rec : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public IMajorRecordGetter Resolve(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formKey, type, out var rec, target) ? rec : throw new MissingRecordException(formKey, type);

    public IMajorRecordGetter Resolve(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolve(formLink, out var rec, target) ? rec : throw new MissingRecordException(formLink);

    public IMajorRecordGetter Resolve(string editorId, Type type)
        => TryResolve(editorId, type, out var rec) ? rec : throw new MissingRecordException(editorId, type);

    public IMajorRecordGetter Resolve(FormKey formKey, params Type[] types)
        => Resolve(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

    public IMajorRecordGetter Resolve(string editorId, params Type[] types)
        => Resolve(editorId, (IEnumerable<Type>)types);

    public IMajorRecordGetter Resolve(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
    {
        var arr = types as Type[] ?? types.ToArray();
        return TryResolve(formKey, arr, out var rec, out _, target) ? rec : throw new MissingRecordException(formKey, arr);
    }

    public IMajorRecordGetter Resolve(string editorId, IEnumerable<Type> types)
    {
        var arr = types as Type[] ?? types.ToArray();
        return TryResolve(editorId, arr, out var rec, out _) ? rec : throw new MissingRecordException(editorId, arr);
    }

    public TMajor Resolve<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolve<TMajor>(formKey, out var rec, target) ? rec : throw new MissingRecordException(formKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolve(formLink, out var rec, target) ? rec : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolve(record, out var rec, target) ? rec : throw new MissingRecordException(record.FormKey, typeof(TMajor));

    public TMajor Resolve<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolve<TMajor>(editorId, out var rec) ? rec : throw new MissingRecordException(editorId, typeof(TMajor));

    public IEnumerable<TMajor> ResolveAll<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => ResolveActiveCache()?.ResolveAll<TMajor>(formKey, target) ?? Array.Empty<TMajor>();

    public IEnumerable<TMajor> ResolveAll<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveActiveCache()?.ResolveAll(record, target) ?? Array.Empty<TMajor>();

    public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAll(formKey, type, target) ?? Array.Empty<IMajorRecordGetter>();

    public IEnumerable<IMajorRecordGetter> ResolveAll(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAll(formLink, target) ?? Array.Empty<IMajorRecordGetter>();

    public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAll(formKey, target) ?? Array.Empty<IMajorRecordGetter>();

    public bool TryResolveSimpleContext(FormKey formKey, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(formKey, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(string editorId, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(editorId, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(formKey, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(formLink, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext<TMajor>(string editorId, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(editorId, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(FormKey formKey, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(formKey, type, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(formLink, out majorRec, target);
        }

        majorRec = default;
        return false;
    }

    public bool TryResolveSimpleContext(string editorId, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveSimpleContext(editorId, type, out majorRec);
        }

        majorRec = default;
        return false;
    }

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formKey, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId)
        => TryResolveSimpleContext(editorId, out var ctx) ? ctx : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formKey, type, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, type);

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveSimpleContext(formLink, out var ctx, target) ? ctx : throw new MissingRecordException(formLink);

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveSimpleContext<TMajor>(record.FormKey, target);

    public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId, Type type)
        => TryResolveSimpleContext(editorId, type, out var ctx) ? ctx : throw new MissingRecordException(editorId, type);

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveSimpleContext<TMajor>(formKey, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, typeof(TMajor));

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => TryResolveSimpleContext(formLink, out var ctx, target) ? ctx : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

    public IModContext<TMajor> ResolveSimpleContext<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveSimpleContext<TMajor>(editorId, out var ctx) ? ctx : throw new MissingRecordException(editorId, typeof(TMajor));

    public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => ResolveActiveCache()?.ResolveAllSimpleContexts<TMajor>(formKey, target) ?? Array.Empty<IModContext<TMajor>>();

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAllSimpleContexts(formKey, type, target) ?? Array.Empty<IModContext<IMajorRecordGetter>>();

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAllSimpleContexts(formLink, target) ?? Array.Empty<IModContext<IMajorRecordGetter>>();

    public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordGetter
        => ResolveActiveCache()?.ResolveAllSimpleContexts(record, target) ?? Array.Empty<IModContext<TMajor>>();

    public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => ResolveActiveCache()?.ResolveAllSimpleContexts(formKey, target) ?? Array.Empty<IModContext<IMajorRecordGetter>>();

    public void Warmup(Type type) => ResolveActiveCache()?.Warmup(type);
    public void Warmup<TMajor>() => ResolveActiveCache()?.Warmup<TMajor>();
    public void Warmup(params Type[] types) => ResolveActiveCache()?.Warmup(types);
    public void Warmup(IEnumerable<Type> types) => ResolveActiveCache()?.Warmup(types);

    public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formKey, out editorId, target);
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formKey, out var edid, target) ? edid : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

    public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(editorId, out formKey);
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId)
        => TryResolveIdentifier(editorId, out var fk) ? fk : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

    public bool TryResolveIdentifier(FormKey formKey, Type type, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formKey, type, out editorId, target);
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formKey, type, out var edid, target) ? edid : throw new MissingRecordException(formKey, type);

    public bool TryResolveIdentifier(IFormLinkIdentifier formLink, out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formLink, out editorId, target);
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
        => TryResolveIdentifier(formLink, out var edid, target) ? edid : throw new MissingRecordException(formLink);

    public bool TryResolveIdentifier(string editorId, Type type, [MaybeNullWhen(false)] out FormKey formKey)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(editorId, type, out formKey);
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId, Type type)
        => TryResolveIdentifier(editorId, type, out var fk) ? fk : throw new MissingRecordException(editorId, type);

    public bool TryResolveIdentifier<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier<TMajor>(formKey, out editorId, target);
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier<TMajor>(formKey, out var edid, target) ? edid : throw new MissingRecordException(formKey, typeof(TMajor));

    public bool TryResolveIdentifier<TMajor>(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
        where TMajor : class, IMajorRecordQueryableGetter
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier<TMajor>(editorId, out formKey);
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier<TMajor>(string editorId)
        where TMajor : class, IMajorRecordQueryableGetter
        => TryResolveIdentifier<TMajor>(editorId, out var fk) ? fk : throw new MissingRecordException(editorId, typeof(TMajor));

    public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, params Type[] types)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formKey, out editorId, types);
        }

        editorId = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, params Type[] types)
        => ResolveIdentifier(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

    public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey, params Type[] types)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(editorId, out formKey, types);
        }

        formKey = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId, params Type[] types)
        => ResolveIdentifier(editorId, (IEnumerable<Type>)types);

    public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formKey, types, out editorId, target);
        }

        editorId = default;
        return false;
    }

    public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(formKey, types, out editorId, out matchedType, target);
        }

        editorId = default;
        matchedType = default;
        return false;
    }

    public string? ResolveIdentifier(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
    {
        var arr = types as Type[] ?? types.ToArray();
        return TryResolveIdentifier(formKey, arr, out var edid, out _, target) ? edid : throw new MissingRecordException(formKey, arr);
    }

    public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(editorId, types, out formKey);
        }

        formKey = default;
        return false;
    }

    public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey, [MaybeNullWhen(false)] out Type matchedType)
    {
        var active = ResolveActiveCache();
        if (active is not null)
        {
            return active.TryResolveIdentifier(editorId, types, out formKey, out matchedType);
        }

        formKey = default;
        matchedType = default;
        return false;
    }

    public FormKey ResolveIdentifier(string editorId, IEnumerable<Type> types)
    {
        var arr = types as Type[] ?? types.ToArray();
        return TryResolveIdentifier(editorId, arr, out var fk, out _) ? fk : throw new MissingRecordException(editorId, arr);
    }

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(Type type, CancellationToken? cancel = null)
        => ResolveActiveCache()?.AllIdentifiers(type, cancel) ?? Array.Empty<IMajorRecordIdentifierGetter>();

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers<TMajor>(CancellationToken? cancel = null)
        where TMajor : class, IMajorRecordQueryableGetter
        => ResolveActiveCache()?.AllIdentifiers<TMajor>(cancel) ?? Array.Empty<IMajorRecordIdentifierGetter>();

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(IEnumerable<Type> types, CancellationToken? cancel = null)
        => ResolveActiveCache()?.AllIdentifiers(types, cancel) ?? Array.Empty<IMajorRecordIdentifierGetter>();

    public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(params Type[] types)
        => ResolveActiveCache()?.AllIdentifiers(types) ?? Array.Empty<IMajorRecordIdentifierGetter>();

    public IEnumerable<TMajor> WinningOverrides<TMajor>(bool includeDeletedRecords = false)
        where TMajor : class, IMajorRecordQueryableGetter
        => ResolveActiveCache()?.WinningOverrides<TMajor>(includeDeletedRecords) ?? Array.Empty<TMajor>();

    public IEnumerable<IMajorRecordGetter> WinningOverrides(Type type, bool includeDeletedRecords = false)
        => ResolveActiveCache()?.WinningOverrides(type, includeDeletedRecords) ?? Array.Empty<IMajorRecordGetter>();
}
