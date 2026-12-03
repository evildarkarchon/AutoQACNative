using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Loqui;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

internal readonly record struct CompiledObjectSlot(
    object? Instance,
    SemanticEvaluationContext Context,
    bool IsDontShow = false,
    bool IsPartialFormRecord = false,
    bool IsInheritedPartialFormMissing = false,
    SemanticConflictPriority? InheritedPriority = null);

internal readonly record struct TypedObjectSlot<TGetter>(
    TGetter? Instance,
    SemanticEvaluationContext Context,
    bool IsDontShow = false,
    bool IsPartialFormRecord = false,
    bool IsInheritedPartialFormMissing = false,
    SemanticConflictPriority? InheritedPriority = null)
    where TGetter : class;

internal interface ICompiledTypePlan
{
    Type GetterType { get; }
    SemanticRecordRule RecordRule { get; }
    Func<IMajorRecordGetter, uint>? CompiledDontShowHeaderFlagsSelector { get; }
    bool HasLiveProperties { get; }

    void CompareChain(
        ReadOnlySpan<CompiledObjectSlot> slots,
        bool inheritedOptionalAndMissing,
        ref SemanticChainAggregate aggregate);

    void AppendSortKey(object instance, SemanticEvaluationContext context, StringBuilder sb);
    bool IsAllZero(object instance, SemanticEvaluationContext context);
}

internal interface ICompiledPropertyStep<TGetter>
    where TGetter : class
{
    void CompareChain(
        ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
        bool inheritedOptionalAndMissing,
        ref SemanticChainAggregate aggregate);

    void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb);
    bool IsAllZero(TGetter instance, SemanticEvaluationContext context);
}

/// <summary>
/// Compiles and caches per-Loqui-getter-interface semantic comparison plans using
/// <see cref="System.Linq.Expressions"/> so record traversal executes with zero per-record reflection.
/// </summary>
internal sealed class CompiledSemanticWalkerFactory
{
    private static readonly FrozenSet<string> MajorRecordHeaderExcludedProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IMajorRecordGetter.MajorRecordFlagsRaw),
        nameof(IMajorRecordGetter.FormKey),
        nameof(IMajorRecordGetter.VersionControl),
        nameof(IMajorRecordGetter.FormVersion),
        nameof(IMajorRecordGetter.IsCompressed),
        nameof(IMajorRecordGetter.IsDeleted),
        "Version2"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> InfrastructureOnlyPropertyNames = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(ILoquiObject.Registration),
        "BinaryWriteTranslator",
        "StaticRegistration",
        "TitleString"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<Type, Type> CanonicalGetterTypeCache = new();

    private static readonly MethodInfo BuildPlanGenericMethod = typeof(CompiledSemanticWalkerFactory)
        .GetMethod(nameof(BuildTypePlanCore), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly MethodInfo CreateStepForPropertyMethod = typeof(CompiledSemanticWalkerFactory)
        .GetMethod(nameof(CreateStepForPropertyCore), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly MethodInfo CreateStepForAccessorMethod = typeof(CompiledSemanticWalkerFactory)
        .GetMethod(nameof(CreateStepForAccessorCore), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly ISemanticRuleRegistry _rules;
    private readonly ConcurrentDictionary<Type, ICompiledTypePlan> _planCache = new();

    public CompiledSemanticWalkerFactory(ISemanticRuleRegistry rules)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
    }

    public int CompiledTypeCount => _planCache.Count;

    public static Type ResolveCanonicalGetterType(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var runtimeType = instance.GetType();
        if (CanonicalGetterTypeCache.TryGetValue(runtimeType, out var cached))
        {
            return cached;
        }

        Type resolved;
        if (instance is ILoquiObject loquiObj && loquiObj.Registration is { } reg)
        {
            var getterType = reg.GetterType;
            if (!getterType.IsGenericTypeDefinition)
            {
                resolved = getterType;
            }
            else
            {
                resolved = runtimeType.GetInterfaces()
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == getterType)
                    ?? runtimeType;
            }
        }
        else
        {
            resolved = runtimeType;
        }

        return CanonicalGetterTypeCache.GetOrAdd(runtimeType, resolved);
    }

    public static Func<TInput, TResult>? CompileSingleArgDelegate<TInput, TResult>(Delegate? source)
    {
        if (source is null)
        {
            return null;
        }

        var method = source.Method;
        var parameters = method.GetParameters();
        if (parameters.Length != 1 || method.ReturnType != typeof(TResult))
        {
            throw new InvalidOperationException(
                $"Delegate must have signature Func<T, {typeof(TResult).Name}>, got '{source.GetType().Name}'.");
        }

        var param = Expression.Parameter(typeof(TInput), "instance");
        Expression arg = parameters[0].ParameterType == typeof(TInput)
            ? param
            : Expression.Convert(param, parameters[0].ParameterType);

        Expression call = source.Target is not null
            ? Expression.Call(Expression.Constant(source.Target), method, arg)
            : Expression.Call(method, arg);

        return Expression.Lambda<Func<TInput, TResult>>(call, param).Compile();
    }

    public static bool TryGetGenericInterfaceArg(Type candidateType, Type openGenericInterface, out Type typeArg)
    {
        if (TryGetGenericInterfaceArgs(candidateType, openGenericInterface, out var args) && args.Length == 1)
        {
            typeArg = args[0];
            return true;
        }

        typeArg = null!;
        return false;
    }

    public static bool TryGetGenericInterfaceArgs(Type candidateType, Type openGenericInterface, out Type[] typeArgs)
    {
        if (candidateType.IsGenericType && candidateType.GetGenericTypeDefinition() == openGenericInterface)
        {
            typeArgs = candidateType.GetGenericArguments();
            return true;
        }

        foreach (var iface in candidateType.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == openGenericInterface)
            {
                typeArgs = iface.GetGenericArguments();
                return true;
            }
        }

        typeArgs = [];
        return false;
    }

    public ICompiledTypePlan GetOrCompilePlan(Type getterType)
    {
        ArgumentNullException.ThrowIfNull(getterType);
        return _planCache.GetOrAdd(getterType, CompilePlan);
    }

    internal void CompareNestedObjectChain(
        ReadOnlySpan<CompiledObjectSlot> slots,
        bool isOptionalAndMissing,
        ref SemanticChainAggregate aggregate)
    {
        var count = slots.Length;
        Type? commonGetterType = null;
        var hasPolymorphicMismatch = false;
        var hasAnyNonNullActive = false;
        var hasAnyAbsentActive = false;

        for (var i = 0; i < count; i++)
        {
            var slot = slots[i];
            if (slot.IsDontShow || slot.IsInheritedPartialFormMissing)
            {
                continue;
            }

            if (slot.Instance is null)
            {
                hasAnyAbsentActive = true;
                continue;
            }

            hasAnyNonNullActive = true;
            var resolvedType = ResolveCanonicalGetterType(slot.Instance);
            if (commonGetterType is null)
            {
                commonGetterType = resolvedType;
            }
            else if (commonGetterType != resolvedType)
            {
                hasPolymorphicMismatch = true;
            }
        }

        if (!hasAnyNonNullActive)
        {
            return;
        }

        if (hasPolymorphicMismatch)
        {
            SemanticLeafSlotBuffer typeSlotBuffer = default;
            Span<SemanticLeafSlot> typeSlots = count <= SemanticLeafSlotBuffer.Capacity
                ? ((Span<SemanticLeafSlot>)typeSlotBuffer)[..count]
                : new SemanticLeafSlot[count];

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var present = slot.Instance is not null && !slot.IsDontShow;
                var typeKey = present ? ResolveCanonicalGetterType(slot.Instance!).FullName : null;
                typeSlots[i] = new SemanticLeafSlot(
                    IsPresent: present,
                    CanonicalKey: typeKey,
                    IsDontShow: slot.IsDontShow,
                    IsPartialFormMissing: !present && slot.IsInheritedPartialFormMissing,
                    SlotPriority: slot.InheritedPriority ?? SemanticConflictPriority.Normal,
                    IsAllZero: false);
            }

            var (polyAll, polyTarget) = SemanticChainConflictEvaluator.EvaluateLeaf(typeSlots, isOptionalAndMissing: false);
            aggregate.Merge(polyAll, polyTarget);
            return;
        }

        var plan = GetOrCompilePlan(commonGetterType!);

        // esOptionalAndMissing: if at least one non-partial active slot is null and every present slot is all-zero,
        // downgrade to caNoConflict / ctIdenticalToMaster matching TES5Edit wbConflict.pas:679-700.
        if (isOptionalAndMissing && hasAnyAbsentActive)
        {
            var allZero = true;
            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                if (!slot.IsDontShow && slot.Instance is not null && !plan.IsAllZero(slot.Instance, slot.Context))
                {
                    allZero = false;
                    break;
                }
            }

            if (allZero)
            {
                return;
            }
        }

        if (!plan.HasLiveProperties)
        {
            // Empty marker subrecord (no live fields): compare presence itself.
            SemanticLeafSlotBuffer presenceSlotBuffer = default;
            Span<SemanticLeafSlot> presenceSlots = count <= SemanticLeafSlotBuffer.Capacity
                ? ((Span<SemanticLeafSlot>)presenceSlotBuffer)[..count]
                : new SemanticLeafSlot[count];

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var present = slot.Instance is not null && !slot.IsDontShow;
                presenceSlots[i] = new SemanticLeafSlot(
                    IsPresent: present,
                    CanonicalKey: present ? "1" : null,
                    IsDontShow: slot.IsDontShow,
                    IsPartialFormMissing: !present && slot.IsInheritedPartialFormMissing,
                    SlotPriority: slot.InheritedPriority ?? SemanticConflictPriority.Normal,
                    IsAllZero: true);
            }

            var (presAll, presTarget) = SemanticChainConflictEvaluator.EvaluateLeaf(presenceSlots, isOptionalAndMissing);
            aggregate.Merge(presAll, presTarget);
            return;
        }

        plan.CompareChain(slots, isOptionalAndMissing, ref aggregate);
    }

    internal string ComputeObjectSortKey(object? instance, SemanticEvaluationContext context)
    {
        if (instance is null)
        {
            return string.Empty;
        }

        var plan = GetOrCompilePlan(ResolveCanonicalGetterType(instance));
        var sb = new StringBuilder(64);
        sb.Append(plan.GetterType.Name);
        sb.Append('{');
        plan.AppendSortKey(instance, context, sb);
        sb.Append('}');
        return sb.ToString();
    }

    internal bool IsObjectAllZero(object? instance, SemanticEvaluationContext context)
    {
        if (instance is null)
        {
            return true;
        }

        var plan = GetOrCompilePlan(ResolveCanonicalGetterType(instance));
        return plan.IsAllZero(instance, context);
    }

    private ICompiledTypePlan CompilePlan(Type getterType)
        => (ICompiledTypePlan)BuildPlanGenericMethod
            .MakeGenericMethod(getterType)
            .Invoke(this, null)!;

    private ICompiledTypePlan BuildTypePlanCore<TGetter>()
        where TGetter : class
    {
        var getterType = typeof(TGetter);
        var recordRule = _rules.GetRecordRule(getterType);
        var properties = DiscoverSchemaProperties(getterType);
        var isMajorRecord = typeof(IMajorRecordGetter).IsAssignableFrom(getterType);
        var steps = new List<ICompiledPropertyStep<TGetter>>(properties.Count);

        foreach (var prop in properties)
        {
            if (isMajorRecord && IsExcludedMajorRecordHeaderProperty(prop.Name))
            {
                continue;
            }

            var propRule = _rules.GetPropertyRule(getterType, prop.Name);
            if (propRule.IsUnconditionallyIgnored)
            {
                continue;
            }

            var step = (ICompiledPropertyStep<TGetter>)CreateStepForPropertyMethod
                .MakeGenericMethod(getterType, prop.PropertyType)
                .Invoke(this, [prop, propRule, isMajorRecord])!;

            steps.Add(step);
        }

        var compiledDontShowFlags = isMajorRecord
            ? RecordHeaderFlagComparator.CompileDontShowFlagsSelector(recordRule.DontShowHeaderFlagsSelector)
            : null;

        return new CompiledTypePlan<TGetter>(
            recordRule,
            compiledDontShowFlags,
            steps.ToArray());
    }

    private static bool IsExcludedMajorRecordHeaderProperty(string propertyName)
        => MajorRecordHeaderExcludedProperties.Contains(propertyName)
            || propertyName.EndsWith("MajorRecordFlags", StringComparison.Ordinal);

    private ICompiledPropertyStep<TGetter> CreateStepForPropertyCore<TGetter, TProp>(
        PropertyInfo prop,
        SemanticPropertyRule rule,
        bool isMajorRecord)
        where TGetter : class
    {
        var getter = CompilePropertyGetter<TGetter, TProp>(prop);
        var metadata = new PropertyStepMetadata<TGetter>(
            rule,
            CompileSingleArgDelegate<TGetter, bool>(rule.IgnorePredicate),
            CompileSingleArgDelegate<TGetter, bool>(rule.DontShowPredicate),
            CompileSingleArgDelegate<TGetter, SemanticConflictPriority>(rule.ConflictPrioritySelector));

        var isEditorId = isMajorRecord && prop.Name.Equals(nameof(IMajorRecordGetter.EditorID), StringComparison.Ordinal);
        return CreateStepForAccessorCore(getter, metadata, isEditorId);
    }

    internal ICompiledPropertyStep<TGetter> CreateStepForAccessorCore<TGetter, TProp>(
        Func<TGetter, TProp> getter,
        PropertyStepMetadata<TGetter> metadata,
        bool isEditorId)
        where TGetter : class
    {
        var rule = metadata.Rule;
        if (rule.CustomKeyExtractor is not null)
        {
            var customExtractor = CompileCustomKeyExtractor<TGetter, TProp>(rule.CustomKeyExtractor);
            return new CustomKeyPropertyStep<TGetter, TProp>(getter, customExtractor, metadata);
        }

        if (SemanticLeafAdapterFactory.TryCreate<TProp>(rule, isEditorId, out var leafAdapter) && leafAdapter is not null)
        {
            return new LeafPropertyStep<TGetter, TProp>(getter, leafAdapter, metadata);
        }

        var propType = typeof(TProp);
        var unwrappedType = Nullable.GetUnderlyingType(propType) ?? propType;

        if (TryGetGenericInterfaceArg(unwrappedType, typeof(IGenderedItemGetter<>), out var genderedItemType))
        {
            var stepType = typeof(GenderedItemPropertyStep<,,>).MakeGenericType(typeof(TGetter), propType, genderedItemType);
            return (ICompiledPropertyStep<TGetter>)Activator.CreateInstance(stepType, getter, metadata, this)!;
        }

        if (TryGetGenericInterfaceArgs(unwrappedType, typeof(IReadOnlyDictionary<,>), out var dictArgs))
        {
            var stepType = typeof(DictionaryPropertyStep<,,,>).MakeGenericType(typeof(TGetter), propType, dictArgs[0], dictArgs[1]);
            return (ICompiledPropertyStep<TGetter>)Activator.CreateInstance(stepType, getter, metadata, this)!;
        }

        if (TryGetGenericInterfaceArg(unwrappedType, typeof(IReadOnlyArray2d<>), out var array2dElementType))
        {
            var stepType = typeof(Array2dPropertyStep<,,>).MakeGenericType(typeof(TGetter), propType, array2dElementType);
            return (ICompiledPropertyStep<TGetter>)Activator.CreateInstance(stepType, getter, metadata, this)!;
        }

        if (TryGetGenericInterfaceArg(unwrappedType, typeof(IReadOnlyList<>), out var listElementType))
        {
            var listExtractor = CompileListExtractor(getter, propType, listElementType);
            var stepType = typeof(ListPropertyStep<,>).MakeGenericType(typeof(TGetter), listElementType);
            return (ICompiledPropertyStep<TGetter>)Activator.CreateInstance(stepType, listExtractor, metadata, this)!;
        }

        if (TryGetMemorySliceElementType(unwrappedType, out var sliceElementType, out var isReadOnlySlice))
        {
            var listExtractor = CompileMemorySliceListExtractor(getter, propType, sliceElementType, isReadOnlySlice);
            var stepType = typeof(ListPropertyStep<,>).MakeGenericType(typeof(TGetter), sliceElementType);
            return (ICompiledPropertyStep<TGetter>)Activator.CreateInstance(stepType, listExtractor, metadata, this)!;
        }

        return new NestedObjectPropertyStep<TGetter, TProp>(getter, metadata, this);
    }

    private static bool TryGetMemorySliceElementType(Type type, out Type elementType, out bool isReadOnly)
    {
        if (type.IsGenericType)
        {
            var genericDef = type.GetGenericTypeDefinition();
            if (genericDef == typeof(ReadOnlyMemorySlice<>))
            {
                elementType = type.GetGenericArguments()[0];
                isReadOnly = true;
                return true;
            }

            if (genericDef == typeof(MemorySlice<>))
            {
                elementType = type.GetGenericArguments()[0];
                isReadOnly = false;
                return true;
            }
        }

        elementType = null!;
        isReadOnly = false;
        return false;
    }

    private static Delegate CompileMemorySliceListExtractor<TGetter, TProp>(
        Func<TGetter, TProp> rawGetter,
        Type propType,
        Type elementType,
        bool isReadOnlySlice)
        where TGetter : class
    {
        var listInterface = typeof(IReadOnlyList<>).MakeGenericType(elementType);
        var adapterType = (isReadOnlySlice ? typeof(ReadOnlyMemorySliceListAdapter<>) : typeof(MemorySliceListAdapter<>))
            .MakeGenericType(elementType);
        var sliceType = (isReadOnlySlice ? typeof(ReadOnlyMemorySlice<>) : typeof(MemorySlice<>))
            .MakeGenericType(elementType);
        var ctor = adapterType.GetConstructor([sliceType])!;

        var instanceParam = Expression.Parameter(typeof(TGetter), "instance");
        var rawVar = Expression.Variable(propType, "raw");
        var assignRaw = Expression.Assign(rawVar, Expression.Invoke(Expression.Constant(rawGetter), instanceParam));

        Expression resultExpr;
        if (Nullable.GetUnderlyingType(propType) is not null)
        {
            var hasValue = Expression.Property(rawVar, nameof(Nullable<int>.HasValue));
            var valueProp = Expression.Property(rawVar, nameof(Nullable<int>.Value));
            resultExpr = Expression.Condition(
                hasValue,
                Expression.Convert(Expression.New(ctor, valueProp), listInterface),
                Expression.Constant(null, listInterface));
        }
        else
        {
            resultExpr = Expression.Convert(Expression.New(ctor, rawVar), listInterface);
        }

        var block = Expression.Block([rawVar], assignRaw, resultExpr);
        var funcType = typeof(Func<,>).MakeGenericType(typeof(TGetter), listInterface);
        return Expression.Lambda(funcType, block, instanceParam).Compile();
    }

    private sealed class ReadOnlyMemorySliceListAdapter<T>(ReadOnlyMemorySlice<T> slice) : IReadOnlyList<T>
    {
        public int Count => slice.Length;
        public T this[int index] => slice[index];

        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < slice.Length; i++)
            {
                yield return slice[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class MemorySliceListAdapter<T>(MemorySlice<T> slice) : IReadOnlyList<T>
    {
        public int Count => slice.Length;
        public T this[int index] => slice[index];

        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < slice.Length; i++)
            {
                yield return slice[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Delegate CompileListExtractor<TGetter, TProp>(
        Func<TGetter, TProp> rawGetter,
        Type propType,
        Type elementType)
        where TGetter : class
    {
        // Produces Func<TGetter, IReadOnlyList<TElement>?> for reference lists, value-type slices
        // (ReadOnlyMemorySlice<T>, MemorySlice<T>), and Nullable<ReadOnlyMemorySlice<T>> uniformly.
        var listInterface = typeof(IReadOnlyList<>).MakeGenericType(elementType);
        var instanceParam = Expression.Parameter(typeof(TGetter), "instance");
        var rawVar = Expression.Variable(propType, "raw");
        var assignRaw = Expression.Assign(rawVar, Expression.Invoke(Expression.Constant(rawGetter), instanceParam));

        Expression resultExpr;
        if (Nullable.GetUnderlyingType(propType) is not null)
        {
            var hasValue = Expression.Property(rawVar, nameof(Nullable<int>.HasValue));
            var valueProp = Expression.Property(rawVar, nameof(Nullable<int>.Value));
            resultExpr = Expression.Condition(
                hasValue,
                Expression.Convert(valueProp, listInterface),
                Expression.Constant(null, listInterface));
        }
        else
        {
            resultExpr = Expression.Convert(rawVar, listInterface);
        }

        var block = Expression.Block([rawVar], assignRaw, resultExpr);
        var funcType = typeof(Func<,>).MakeGenericType(typeof(TGetter), listInterface);
        return Expression.Lambda(funcType, block, instanceParam).Compile();
    }

    private static List<PropertyInfo> DiscoverSchemaProperties(Type getterType)
    {
        var schemaFields = PropertyExpressionValidator.TryGetLoquiSchemaFieldNames(getterType);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<PropertyInfo>();

        var orderedTypes = new List<Type> { getterType };
        if (getterType.IsInterface)
        {
            var interfaces = getterType.GetInterfaces();
            // Most-derived interfaces first so e.g. ICellGetter.Name (ITranslatedStringGetter?)
            // takes precedence over INamedGetter.Name (string?).
            Array.Sort(interfaces, static (a, b) =>
            {
                var depthCompare = b.GetInterfaces().Length.CompareTo(a.GetInterfaces().Length);
                return depthCompare != 0 ? depthCompare : string.CompareOrdinal(a.FullName, b.FullName);
            });
            orderedTypes.AddRange(interfaces);
        }
        else
        {
            for (var current = getterType.BaseType; current is not null && current != typeof(object); current = current.BaseType)
            {
                orderedTypes.Add(current);
            }
        }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var type in orderedTypes)
        {
            // Skip pure Mutagen/Loqui infrastructure interfaces (never skip schema properties named "Type"!).
            if (IsInfrastructureInterface(type))
            {
                continue;
            }

            foreach (var prop in type.GetProperties(flags))
            {
                if (!prop.CanRead
                    || prop.GetIndexParameters().Length != 0
                    || prop.PropertyType.IsByRefLike
                    || InfrastructureOnlyPropertyNames.Contains(prop.Name))
                {
                    continue;
                }

                if (schemaFields is not null && !schemaFields.Contains(prop.Name))
                {
                    continue;
                }

                if (seen.Add(prop.Name))
                {
                    result.Add(prop);
                }
            }
        }

        return result;
    }

    private static bool IsInfrastructureInterface(Type type)
        => type == typeof(ILoquiObject)
            || type == typeof(IBinaryItem)
            || type == typeof(IFormLinkIdentifier)
            || type == typeof(ILinkIdentifier);

    private static Func<TGetter, TProp> CompilePropertyGetter<TGetter, TProp>(PropertyInfo prop)
        where TGetter : class
    {
        var instanceParam = Expression.Parameter(typeof(TGetter), "instance");
        Expression target = prop.DeclaringType is not null && prop.DeclaringType != typeof(TGetter)
            ? Expression.Convert(instanceParam, prop.DeclaringType)
            : instanceParam;
        Expression body = Expression.Property(target, prop);
        if (body.Type != typeof(TProp))
        {
            body = Expression.Convert(body, typeof(TProp));
        }

        return Expression.Lambda<Func<TGetter, TProp>>(body, instanceParam).Compile();
    }

    private static Func<TGetter, TProp, SemanticEvaluationContext, string?> CompileCustomKeyExtractor<TGetter, TProp>(Delegate extractor)
        where TGetter : class
    {
        var method = extractor.Method;
        var parameters = method.GetParameters();
        var recParam = Expression.Parameter(typeof(TGetter), "record");
        var propParam = Expression.Parameter(typeof(TProp), "value");
        var ctxParam = Expression.Parameter(typeof(SemanticEvaluationContext), "context");

        Expression recArg = parameters[0].ParameterType == typeof(TGetter)
            ? recParam
            : Expression.Convert(recParam, parameters[0].ParameterType);
        Expression propArg = parameters[1].ParameterType == typeof(TProp)
            ? propParam
            : Expression.Convert(propParam, parameters[1].ParameterType);

        Expression call = extractor.Target is not null
            ? Expression.Call(Expression.Constant(extractor.Target), method, recArg, propArg, ctxParam)
            : Expression.Call(method, recArg, propArg, ctxParam);

        return Expression.Lambda<Func<TGetter, TProp, SemanticEvaluationContext, string?>>(call, recParam, propParam, ctxParam).Compile();
    }

    internal static Func<TElement, SemanticEvaluationContext, string>? CompileElementSortKeySelector<TElement>(Delegate? selector)
    {
        if (selector is null)
        {
            return null;
        }

        var method = selector.Method;
        var parameters = method.GetParameters();
        var elemParam = Expression.Parameter(typeof(TElement), "element");
        var ctxParam = Expression.Parameter(typeof(SemanticEvaluationContext), "context");
        Expression elemArg = parameters[0].ParameterType == typeof(TElement)
            ? elemParam
            : Expression.Convert(elemParam, parameters[0].ParameterType);

        Expression call = selector.Target is not null
            ? Expression.Call(Expression.Constant(selector.Target), method, elemArg, ctxParam)
            : Expression.Call(method, elemArg, ctxParam);

        return Expression.Lambda<Func<TElement, SemanticEvaluationContext, string>>(call, elemParam, ctxParam).Compile();
    }

    private sealed class CompiledTypePlan<TGetter>(
        SemanticRecordRule recordRule,
        Func<IMajorRecordGetter, uint>? compiledDontShowHeaderFlagsSelector,
        ICompiledPropertyStep<TGetter>[] steps) : ICompiledTypePlan
        where TGetter : class
    {
        public Type GetterType => typeof(TGetter);
        public SemanticRecordRule RecordRule { get; } = recordRule;
        public Func<IMajorRecordGetter, uint>? CompiledDontShowHeaderFlagsSelector { get; } = compiledDontShowHeaderFlagsSelector;
        public bool HasLiveProperties => steps.Length > 0;

        public void CompareChain(
            ReadOnlySpan<CompiledObjectSlot> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var typedSlots = new TypedObjectSlot<TGetter>[count];
            for (var i = 0; i < count; i++)
            {
                var s = slots[i];
                typedSlots[i] = new TypedObjectSlot<TGetter>(
                    Instance: s.Instance is not null ? (TGetter)s.Instance : null,
                    Context: s.Context,
                    IsDontShow: s.IsDontShow,
                    IsPartialFormRecord: s.IsPartialFormRecord,
                    IsInheritedPartialFormMissing: s.IsInheritedPartialFormMissing,
                    InheritedPriority: s.InheritedPriority);
            }

            for (var i = 0; i < steps.Length; i++)
            {
                steps[i].CompareChain(typedSlots, inheritedOptionalAndMissing, ref aggregate);
            }
        }

        public void AppendSortKey(object instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            var typed = (TGetter)instance;
            for (var i = 0; i < steps.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append('\u001D');
                }

                steps[i].AppendSortKey(typed, context, sb);
            }
        }

        public bool IsAllZero(object instance, SemanticEvaluationContext context)
        {
            var typed = (TGetter)instance;
            for (var i = 0; i < steps.Length; i++)
            {
                if (!steps[i].IsAllZero(typed, context))
                {
                    return false;
                }
            }

            return true;
        }
    }

    internal sealed class PropertyStepMetadata<TGetter>(
        SemanticPropertyRule rule,
        Func<TGetter, bool>? ignorePredicate,
        Func<TGetter, bool>? dontShowPredicate,
        Func<TGetter, SemanticConflictPriority>? prioritySelector)
        where TGetter : class
    {
        public SemanticPropertyRule Rule { get; } = rule;

        public bool EvaluateDontShow(in TypedObjectSlot<TGetter> slot)
            => slot.IsDontShow || (slot.Instance is not null && dontShowPredicate is not null && dontShowPredicate(slot.Instance));

        public bool EvaluateDontShow(TGetter instance)
            => dontShowPredicate is not null && dontShowPredicate(instance);

        public SemanticConflictPriority EvaluatePriority(in TypedObjectSlot<TGetter> slot)
        {
            if (slot.Instance is not null)
            {
                if (ignorePredicate is not null && ignorePredicate(slot.Instance))
                {
                    return SemanticConflictPriority.Ignore;
                }

                if (prioritySelector is not null)
                {
                    return prioritySelector(slot.Instance);
                }
            }

            if (Rule.Priority.HasValue)
            {
                return Rule.Priority.Value;
            }

            return slot.InheritedPriority ?? SemanticConflictPriority.Normal;
        }

        public bool IsIgnoredForSortKey(TGetter instance)
            => Rule.Priority == SemanticConflictPriority.Ignore
                || (ignorePredicate is not null && ignorePredicate(instance))
                || (prioritySelector is not null && prioritySelector(instance) == SemanticConflictPriority.Ignore);

        public bool CanBePartialFormMissing(in TypedObjectSlot<TGetter> slot)
            => slot.IsInheritedPartialFormMissing || (slot.IsPartialFormRecord && !Rule.KeepInPartialForm);
    }

    private sealed class LeafPropertyStep<TGetter, TProp>(
        Func<TGetter, TProp> getter,
        ISemanticLeafAdapter<TProp> adapter,
        PropertyStepMetadata<TGetter> metadata) : ICompiledPropertyStep<TGetter>
        where TGetter : class
    {
        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            SemanticLeafSlotBuffer leafSlotBuffer = default;
            Span<SemanticLeafSlot> leafSlots = count <= SemanticLeafSlotBuffer.Capacity
                ? ((Span<SemanticLeafSlot>)leafSlotBuffer)[..count]
                : new SemanticLeafSlot[count];

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var isDontShow = metadata.EvaluateDontShow(slot);
                var partialMissingEligible = metadata.CanBePartialFormMissing(slot);
                var priority = metadata.EvaluatePriority(slot);

                if (isDontShow || slot.Instance is null)
                {
                    leafSlots[i] = new SemanticLeafSlot(
                        IsPresent: false,
                        CanonicalKey: null,
                        IsDontShow: isDontShow,
                        IsPartialFormMissing: !isDontShow && partialMissingEligible,
                        SlotPriority: priority,
                        IsAllZero: true);
                    continue;
                }

                var value = getter(slot.Instance);
                var isAllZero = adapter.IsAllZero(value);
                // On a PartialForm record, omitted non-KeepInPartialForm subrecords (including
                // non-nullable value types that default to 0 on Mutagen overlays) inherit from Master.
                var isPresent = adapter.IsPresent(value) && !(partialMissingEligible && isAllZero);
                if (!isPresent)
                {
                    leafSlots[i] = new SemanticLeafSlot(
                        IsPresent: false,
                        CanonicalKey: null,
                        IsDontShow: false,
                        IsPartialFormMissing: partialMissingEligible,
                        SlotPriority: priority,
                        IsAllZero: true);
                }
                else
                {
                    leafSlots[i] = new SemanticLeafSlot(
                        IsPresent: true,
                        CanonicalKey: adapter.FormatKey(value, slot.Context),
                        IsDontShow: false,
                        IsPartialFormMissing: false,
                        SlotPriority: priority,
                        IsAllZero: isAllZero);
                }
            }

            var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(
                leafSlots,
                isOptionalAndMissing: metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing);
            aggregate.Merge(all, target);
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var value = getter(instance);
            if (adapter.IsPresent(value))
            {
                sb.Append(adapter.FormatKey(value, context));
            }
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            return adapter.IsAllZero(getter(instance));
        }
    }

    private sealed class CustomKeyPropertyStep<TGetter, TProp>(
        Func<TGetter, TProp> getter,
        Func<TGetter, TProp, SemanticEvaluationContext, string?> keyExtractor,
        PropertyStepMetadata<TGetter> metadata) : ICompiledPropertyStep<TGetter>
        where TGetter : class
    {
        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            SemanticLeafSlotBuffer leafSlotBuffer = default;
            Span<SemanticLeafSlot> leafSlots = count <= SemanticLeafSlotBuffer.Capacity
                ? ((Span<SemanticLeafSlot>)leafSlotBuffer)[..count]
                : new SemanticLeafSlot[count];

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var isDontShow = metadata.EvaluateDontShow(slot);
                var partialMissingEligible = metadata.CanBePartialFormMissing(slot);
                var priority = metadata.EvaluatePriority(slot);

                if (isDontShow || slot.Instance is null)
                {
                    leafSlots[i] = new SemanticLeafSlot(
                        IsPresent: false,
                        CanonicalKey: null,
                        IsDontShow: isDontShow,
                        IsPartialFormMissing: !isDontShow && partialMissingEligible,
                        SlotPriority: priority,
                        IsAllZero: true);
                    continue;
                }

                var key = keyExtractor(slot.Instance, getter(slot.Instance), slot.Context);
                var isPresent = key is not null;
                leafSlots[i] = new SemanticLeafSlot(
                    IsPresent: isPresent,
                    CanonicalKey: key,
                    IsDontShow: false,
                    IsPartialFormMissing: !isPresent && partialMissingEligible,
                    SlotPriority: priority,
                    IsAllZero: string.IsNullOrEmpty(key));
            }

            var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(
                leafSlots,
                isOptionalAndMissing: metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing);
            aggregate.Merge(all, target);
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var key = keyExtractor(instance, getter(instance), context);
            if (key is not null)
            {
                sb.Append(key);
            }
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            var key = keyExtractor(instance, getter(instance), context);
            return string.IsNullOrEmpty(key);
        }
    }

    private sealed class GenderedItemPropertyStep<TGetter, TProp, TItem> : ICompiledPropertyStep<TGetter>
        where TGetter : class
        where TProp : class, IGenderedItemGetter<TItem>
    {
        private readonly Func<TGetter, TProp?> _getter;
        private readonly PropertyStepMetadata<TGetter> _metadata;
        private readonly ICompiledPropertyStep<IGenderedItemGetter<TItem>> _maleStep;
        private readonly ICompiledPropertyStep<IGenderedItemGetter<TItem>> _femaleStep;

        public GenderedItemPropertyStep(
            Func<TGetter, TProp?> getter,
            PropertyStepMetadata<TGetter> metadata,
            CompiledSemanticWalkerFactory walkerFactory)
        {
            _getter = getter;
            _metadata = metadata;

            var branchMetadata = new PropertyStepMetadata<IGenderedItemGetter<TItem>>(
                metadata.Rule with { IgnorePredicate = null, DontShowPredicate = null, ConflictPrioritySelector = null, CustomKeyExtractor = null },
                ignorePredicate: null,
                dontShowPredicate: null,
                prioritySelector: null);

            Func<IGenderedItemGetter<TItem>, TItem> maleAccessor = static g => g.Male;
            Func<IGenderedItemGetter<TItem>, TItem> femaleAccessor = static g => g.Female;

            _maleStep = (ICompiledPropertyStep<IGenderedItemGetter<TItem>>)CreateStepForAccessorMethod
                .MakeGenericMethod(typeof(IGenderedItemGetter<TItem>), typeof(TItem))
                .Invoke(walkerFactory, [maleAccessor, branchMetadata, false])!;

            _femaleStep = (ICompiledPropertyStep<IGenderedItemGetter<TItem>>)CreateStepForAccessorMethod
                .MakeGenericMethod(typeof(IGenderedItemGetter<TItem>), typeof(TItem))
                .Invoke(walkerFactory, [femaleAccessor, branchMetadata, false])!;
        }

        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var branchSlots = new TypedObjectSlot<IGenderedItemGetter<TItem>>[count];
            var anyNonNull = false;

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var ds = _metadata.EvaluateDontShow(slot);
                var prio = _metadata.EvaluatePriority(slot);
                var pmEligible = _metadata.CanBePartialFormMissing(slot);
                var gendered = !ds && slot.Instance is not null ? _getter(slot.Instance) : null;
                if (gendered is not null)
                {
                    anyNonNull = true;
                }

                branchSlots[i] = new TypedObjectSlot<IGenderedItemGetter<TItem>>(
                    Instance: gendered,
                    Context: slot.Context,
                    IsDontShow: ds,
                    IsPartialFormRecord: slot.IsPartialFormRecord,
                    IsInheritedPartialFormMissing: !ds && gendered is null && pmEligible,
                    InheritedPriority: prio);
            }

            if (!anyNonNull)
            {
                return;
            }

            var isOpt = _metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing;
            _maleStep.CompareChain(branchSlots, isOpt, ref aggregate);
            _femaleStep.CompareChain(branchSlots, isOpt, ref aggregate);
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var gendered = _getter(instance);
            if (gendered is null)
            {
                return;
            }

            sb.Append("M:");
            _maleStep.AppendSortKey(gendered, context, sb);
            sb.Append("|F:");
            _femaleStep.AppendSortKey(gendered, context, sb);
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            var gendered = _getter(instance);
            if (gendered is null)
            {
                return true;
            }

            return _maleStep.IsAllZero(gendered, context) && _femaleStep.IsAllZero(gendered, context);
        }
    }

    private readonly record struct ListSlotState<TElement>(
        IReadOnlyList<TElement>? List,
        bool IsDontShow,
        bool IsPartialMissing,
        SemanticConflictPriority Priority);

    private sealed class ListPropertyStep<TGetter, TElement> : ICompiledPropertyStep<TGetter>
        where TGetter : class
    {
        private readonly Func<TGetter, IReadOnlyList<TElement>?> _getter;
        private readonly PropertyStepMetadata<TGetter> _metadata;
        private readonly CompiledSemanticWalkerFactory _walkerFactory;
        private readonly bool _isSorted;
        private readonly Func<TElement, SemanticEvaluationContext, string>? _customSortKeySelector;
        private readonly ISemanticLeafAdapter<TElement>? _elementLeafAdapter;

        public ListPropertyStep(
            Func<TGetter, IReadOnlyList<TElement>?> getter,
            PropertyStepMetadata<TGetter> metadata,
            CompiledSemanticWalkerFactory walkerFactory)
        {
            _getter = getter;
            _metadata = metadata;
            _walkerFactory = walkerFactory;
            _isSorted = metadata.Rule.ArrayOrdering == SemanticArrayOrdering.Sorted;
            _customSortKeySelector = CompileElementSortKeySelector<TElement>(metadata.Rule.CustomElementSortKeySelector);
            // Forward metadata.Rule so float/string/color/byte-array rules apply to primitive list elements.
            SemanticLeafAdapterFactory.TryCreate(metadata.Rule, isEditorIdProperty: false, out _elementLeafAdapter);
        }

        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var isOpt = _metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing;
            var states = new ListSlotState<TElement>[count];
            var maxCount = 0;
            var anyNonNullList = false;
            var anyNullList = false;

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var ds = _metadata.EvaluateDontShow(slot);
                var prio = _metadata.EvaluatePriority(slot);
                var pmEligible = _metadata.CanBePartialFormMissing(slot);

                if (ds || slot.Instance is null)
                {
                    states[i] = new ListSlotState<TElement>(null, ds, !ds && pmEligible, prio);
                    continue;
                }

                var list = _getter(slot.Instance);
                if (list is null || (pmEligible && list.Count == 0))
                {
                    states[i] = new ListSlotState<TElement>(null, false, pmEligible, prio);
                    if (!pmEligible)
                    {
                        anyNullList = true;
                    }
                }
                else
                {
                    states[i] = new ListSlotState<TElement>(list, false, false, prio);
                    anyNonNullList = true;
                    if (list.Count > maxCount)
                    {
                        maxCount = list.Count;
                    }
                }
            }

            if (!anyNonNullList)
            {
                return;
            }

            if (maxCount == 0)
            {
                if (anyNullList)
                {
                    SemanticLeafSlotBuffer emptySlotBuffer = default;
                    Span<SemanticLeafSlot> emptySlots = count <= SemanticLeafSlotBuffer.Capacity
                        ? ((Span<SemanticLeafSlot>)emptySlotBuffer)[..count]
                        : new SemanticLeafSlot[count];

                    for (var i = 0; i < count; i++)
                    {
                        var st = states[i];
                        var present = st.List is not null && !st.IsDontShow;
                        emptySlots[i] = new SemanticLeafSlot(
                            IsPresent: present,
                            CanonicalKey: present ? "[]" : null,
                            IsDontShow: st.IsDontShow,
                            IsPartialFormMissing: !present && st.IsPartialMissing,
                            SlotPriority: st.Priority,
                            IsAllZero: true);
                    }

                    var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(emptySlots, isOpt);
                    aggregate.Merge(all, target);
                }

                return;
            }

            if (_isSorted)
            {
                CompareSortedLists(slots, states, isOpt, ref aggregate);
            }
            else
            {
                CompareUnsortedLists(slots, states, maxCount, isOpt, ref aggregate);
            }
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var list = _getter(instance);
            if (list is null || list.Count == 0)
            {
                return;
            }

            var keys = new string[list.Count];
            for (var i = 0; i < list.Count; i++)
            {
                keys[i] = GetElementSortKey(list[i], context);
            }

            if (_isSorted && keys.Length > 1)
            {
                Array.Sort(keys, StringComparer.Ordinal);
            }

            sb.Append('[');
            for (var i = 0; i < keys.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(keys[i]);
            }

            sb.Append(']');
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            var list = _getter(instance);
            if (list is null || list.Count == 0)
            {
                return true;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (!IsElementAllZero(list[i], context))
                {
                    return false;
                }
            }

            return true;
        }

        private void CompareSortedLists(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            ListSlotState<TElement>[] states,
            bool isOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            // TES5Edit wbConflict.pas:850-908: sort each slot's elements by DisplaySortKey,
            // append <DupCounter> hex suffix for duplicate keys, align rows across the union.
            var count = slots.Length;
            var perSlotAligned = new Dictionary<string, (TElement Element, string BaseKey)>?[count];
            var allAlignedKeys = new SortedSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < count; i++)
            {
                var st = states[i];
                if (st.List is null || st.IsDontShow)
                {
                    continue;
                }

                var items = new (string BaseKey, TElement Element)[st.List.Count];
                for (var j = 0; j < st.List.Count; j++)
                {
                    items[j] = (GetElementSortKey(st.List[j], slots[i].Context), st.List[j]);
                }

                Array.Sort(items, static (a, b) => StringComparer.Ordinal.Compare(a.BaseKey, b.BaseKey));

                var map = new Dictionary<string, (TElement, string)>(items.Length, StringComparer.Ordinal);
                var dupCounter = 0;
                string? lastKey = null;

                for (var j = 0; j < items.Length; j++)
                {
                    var key = items[j].BaseKey;
                    if (lastKey is not null && string.Equals(lastKey, key, StringComparison.Ordinal))
                    {
                        dupCounter++;
                    }
                    else
                    {
                        dupCounter = 0;
                        lastKey = key;
                    }

                    var alignedKey = string.Create(CultureInfo.InvariantCulture, $"{key}<{dupCounter:X4}>");
                    map[alignedKey] = (items[j].Element, key);
                    allAlignedKeys.Add(alignedKey);
                }

                perSlotAligned[i] = map;
            }

            var rowElements = new (bool HasElement, TElement Element, string? PrecomputedKey)[count];
            foreach (var alignedKey in allAlignedKeys)
            {
                for (var i = 0; i < count; i++)
                {
                    if (!states[i].IsDontShow && perSlotAligned[i] is { } map && map.TryGetValue(alignedKey, out var entry))
                    {
                        rowElements[i] = (true, entry.Element, entry.BaseKey);
                    }
                    else
                    {
                        rowElements[i] = (false, default!, null);
                    }
                }

                EvaluateElementRow(slots, states, rowElements, isOptionalAndMissing, ref aggregate);
            }
        }

        private void CompareUnsortedLists(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            ListSlotState<TElement>[] states,
            int maxCount,
            bool isOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var rowElements = new (bool HasElement, TElement Element, string? PrecomputedKey)[count];

            for (var idx = 0; idx < maxCount; idx++)
            {
                for (var i = 0; i < count; i++)
                {
                    var st = states[i];
                    if (!st.IsDontShow && st.List is not null && idx < st.List.Count)
                    {
                        rowElements[i] = (true, st.List[idx], null);
                    }
                    else
                    {
                        rowElements[i] = (false, default!, null);
                    }
                }

                EvaluateElementRow(slots, states, rowElements, isOptionalAndMissing, ref aggregate);
            }
        }

        private void EvaluateElementRow(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            ListSlotState<TElement>[] states,
            ReadOnlySpan<(bool HasElement, TElement Element, string? PrecomputedKey)> rowElements,
            bool isOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            if (_elementLeafAdapter is not null)
            {
                SemanticLeafSlotBuffer rowSlotBuffer = default;
                Span<SemanticLeafSlot> rowSlots = count <= SemanticLeafSlotBuffer.Capacity
                    ? ((Span<SemanticLeafSlot>)rowSlotBuffer)[..count]
                    : new SemanticLeafSlot[count];

                for (var i = 0; i < count; i++)
                {
                    var st = states[i];
                    var cell = rowElements[i];
                    if (st.IsDontShow)
                    {
                        rowSlots[i] = new SemanticLeafSlot(false, null, IsDontShow: true, SlotPriority: st.Priority, IsAllZero: true);
                    }
                    else if (cell.HasElement && _elementLeafAdapter.IsPresent(cell.Element))
                    {
                        rowSlots[i] = new SemanticLeafSlot(
                            IsPresent: true,
                            CanonicalKey: cell.PrecomputedKey ?? _elementLeafAdapter.FormatKey(cell.Element, slots[i].Context),
                            IsDontShow: false,
                            IsPartialFormMissing: false,
                            SlotPriority: st.Priority,
                            IsAllZero: _elementLeafAdapter.IsAllZero(cell.Element));
                    }
                    else
                    {
                        rowSlots[i] = new SemanticLeafSlot(
                            IsPresent: false,
                            CanonicalKey: null,
                            IsDontShow: false,
                            IsPartialFormMissing: st.IsPartialMissing,
                            SlotPriority: st.Priority,
                            IsAllZero: true);
                    }
                }

                var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(rowSlots, isOptionalAndMissing);
                aggregate.Merge(all, target);
                return;
            }

            var nestedRowSlots = new CompiledObjectSlot[count];
            for (var i = 0; i < count; i++)
            {
                var st = states[i];
                var cell = rowElements[i];
                if (st.IsDontShow)
                {
                    nestedRowSlots[i] = new CompiledObjectSlot(null, slots[i].Context, IsDontShow: true, InheritedPriority: st.Priority);
                }
                else if (cell.HasElement)
                {
                    nestedRowSlots[i] = new CompiledObjectSlot(
                        Instance: cell.Element,
                        Context: slots[i].Context,
                        IsDontShow: false,
                        IsPartialFormRecord: false,
                        IsInheritedPartialFormMissing: false,
                        InheritedPriority: st.Priority);
                }
                else
                {
                    nestedRowSlots[i] = new CompiledObjectSlot(
                        Instance: null,
                        Context: slots[i].Context,
                        IsDontShow: false,
                        IsPartialFormRecord: false,
                        IsInheritedPartialFormMissing: st.IsPartialMissing,
                        InheritedPriority: st.Priority);
                }
            }

            _walkerFactory.CompareNestedObjectChain(nestedRowSlots, isOptionalAndMissing, ref aggregate);
        }

        private string GetElementSortKey(TElement element, SemanticEvaluationContext context)
        {
            if (_customSortKeySelector is not null)
            {
                return _customSortKeySelector(element, context);
            }

            if (_elementLeafAdapter is not null)
            {
                return _elementLeafAdapter.IsPresent(element)
                    ? _elementLeafAdapter.FormatKey(element, context)
                    : string.Empty;
            }

            return _walkerFactory.ComputeObjectSortKey(element, context);
        }

        private bool IsElementAllZero(TElement element, SemanticEvaluationContext context)
            => _elementLeafAdapter is not null
                ? _elementLeafAdapter.IsAllZero(element)
                : _walkerFactory.IsObjectAllZero(element, context);
    }

    private sealed class DictionaryPropertyStep<TGetter, TProp, TKey, TValue> : ICompiledPropertyStep<TGetter>
        where TGetter : class
        where TProp : class, IReadOnlyDictionary<TKey, TValue>
        where TKey : notnull
    {
        private readonly Func<TGetter, TProp?> _getter;
        private readonly PropertyStepMetadata<TGetter> _metadata;
        private readonly CompiledSemanticWalkerFactory _walkerFactory;
        private readonly ISemanticLeafAdapter<TKey>? _keyLeafAdapter;
        private readonly ISemanticLeafAdapter<TValue>? _valueLeafAdapter;

        public DictionaryPropertyStep(
            Func<TGetter, TProp?> getter,
            PropertyStepMetadata<TGetter> metadata,
            CompiledSemanticWalkerFactory walkerFactory)
        {
            _getter = getter;
            _metadata = metadata;
            _walkerFactory = walkerFactory;
            SemanticLeafAdapterFactory.TryCreate(SemanticPropertyRule.Default, isEditorIdProperty: false, out _keyLeafAdapter);
            SemanticLeafAdapterFactory.TryCreate(metadata.Rule, isEditorIdProperty: false, out _valueLeafAdapter);
        }

        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var isOpt = _metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing;
            var dicts = new IReadOnlyDictionary<TKey, TValue>?[count];
            var dontShows = new bool[count];
            var partialMissing = new bool[count];
            var priorities = new SemanticConflictPriority[count];
            var allKeys = new SortedDictionary<string, TKey>(StringComparer.Ordinal);
            var anyNonNull = false;

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var ds = _metadata.EvaluateDontShow(slot);
                dontShows[i] = ds;
                priorities[i] = _metadata.EvaluatePriority(slot);
                var pmEligible = _metadata.CanBePartialFormMissing(slot);

                if (ds || slot.Instance is null)
                {
                    partialMissing[i] = !ds && pmEligible;
                    continue;
                }

                var dict = _getter(slot.Instance);
                if (dict is null || (pmEligible && dict.Count == 0))
                {
                    partialMissing[i] = pmEligible;
                    continue;
                }

                dicts[i] = dict;
                anyNonNull = true;
                foreach (var key in dict.Keys)
                {
                    var keyStr = FormatKey(key, slot.Context);
                    allKeys.TryAdd(keyStr, key);
                }
            }

            if (!anyNonNull)
            {
                return;
            }

            foreach (var (_, dictKey) in allKeys)
            {
                if (_valueLeafAdapter is not null)
                {
                    SemanticLeafSlotBuffer rowSlotBuffer = default;
                    Span<SemanticLeafSlot> rowSlots = count <= SemanticLeafSlotBuffer.Capacity
                        ? ((Span<SemanticLeafSlot>)rowSlotBuffer)[..count]
                        : new SemanticLeafSlot[count];

                    for (var i = 0; i < count; i++)
                    {
                        if (dontShows[i])
                        {
                            rowSlots[i] = new SemanticLeafSlot(false, null, IsDontShow: true, SlotPriority: priorities[i], IsAllZero: true);
                        }
                        else if (dicts[i] is { } dict && dict.TryGetValue(dictKey, out var val) && _valueLeafAdapter.IsPresent(val))
                        {
                            rowSlots[i] = new SemanticLeafSlot(
                                IsPresent: true,
                                CanonicalKey: _valueLeafAdapter.FormatKey(val, slots[i].Context),
                                IsDontShow: false,
                                IsPartialFormMissing: false,
                                SlotPriority: priorities[i],
                                IsAllZero: _valueLeafAdapter.IsAllZero(val));
                        }
                        else
                        {
                            rowSlots[i] = new SemanticLeafSlot(
                                IsPresent: false,
                                CanonicalKey: null,
                                IsDontShow: false,
                                IsPartialFormMissing: partialMissing[i],
                                SlotPriority: priorities[i],
                                IsAllZero: true);
                        }
                    }

                    var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(rowSlots, isOpt);
                    aggregate.Merge(all, target);
                }
                else
                {
                    var nestedSlots = new CompiledObjectSlot[count];
                    for (var i = 0; i < count; i++)
                    {
                        if (dontShows[i])
                        {
                            nestedSlots[i] = new CompiledObjectSlot(null, slots[i].Context, IsDontShow: true, InheritedPriority: priorities[i]);
                        }
                        else if (dicts[i] is { } dict && dict.TryGetValue(dictKey, out var val))
                        {
                            nestedSlots[i] = new CompiledObjectSlot(val, slots[i].Context, InheritedPriority: priorities[i]);
                        }
                        else
                        {
                            nestedSlots[i] = new CompiledObjectSlot(null, slots[i].Context, IsInheritedPartialFormMissing: partialMissing[i], InheritedPriority: priorities[i]);
                        }
                    }

                    _walkerFactory.CompareNestedObjectChain(nestedSlots, isOpt, ref aggregate);
                }
            }
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var dict = _getter(instance);
            if (dict is null || dict.Count == 0)
            {
                return;
            }

            var ordered = new List<(string KeyStr, TValue Value)>(dict.Count);
            foreach (var (k, v) in dict)
            {
                ordered.Add((FormatKey(k, context), v));
            }

            ordered.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.KeyStr, b.KeyStr));

            sb.Append('{');
            for (var i = 0; i < ordered.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(ordered[i].KeyStr);
                sb.Append('=');
                if (_valueLeafAdapter is not null)
                {
                    if (_valueLeafAdapter.IsPresent(ordered[i].Value))
                    {
                        sb.Append(_valueLeafAdapter.FormatKey(ordered[i].Value, context));
                    }
                }
                else
                {
                    sb.Append(_walkerFactory.ComputeObjectSortKey(ordered[i].Value, context));
                }
            }

            sb.Append('}');
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            var dict = _getter(instance);
            if (dict is null || dict.Count == 0)
            {
                return true;
            }

            foreach (var val in dict.Values)
            {
                var zero = _valueLeafAdapter is not null
                    ? _valueLeafAdapter.IsAllZero(val)
                    : _walkerFactory.IsObjectAllZero(val, context);
                if (!zero)
                {
                    return false;
                }
            }

            return true;
        }

        private string FormatKey(TKey key, SemanticEvaluationContext context)
            => _keyLeafAdapter is not null
                ? _keyLeafAdapter.FormatKey(key, context)
                : key.ToString() ?? string.Empty;
    }

    private sealed class Array2dPropertyStep<TGetter, TProp, TElement> : ICompiledPropertyStep<TGetter>
        where TGetter : class
        where TProp : class, IReadOnlyArray2d<TElement>
    {
        private readonly Func<TGetter, TProp?> _getter;
        private readonly PropertyStepMetadata<TGetter> _metadata;
        private readonly CompiledSemanticWalkerFactory _walkerFactory;
        private readonly ISemanticLeafAdapter<TElement>? _elementLeafAdapter;

        public Array2dPropertyStep(
            Func<TGetter, TProp?> getter,
            PropertyStepMetadata<TGetter> metadata,
            CompiledSemanticWalkerFactory walkerFactory)
        {
            _getter = getter;
            _metadata = metadata;
            _walkerFactory = walkerFactory;
            SemanticLeafAdapterFactory.TryCreate(metadata.Rule, isEditorIdProperty: false, out _elementLeafAdapter);
        }

        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var isOpt = _metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing;
            var grids = new IReadOnlyArray2d<TElement>?[count];
            var dontShows = new bool[count];
            var partialMissing = new bool[count];
            var priorities = new SemanticConflictPriority[count];
            var maxWidth = 0;
            var maxHeight = 0;
            var anyNonNull = false;

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var ds = _metadata.EvaluateDontShow(slot);
                dontShows[i] = ds;
                priorities[i] = _metadata.EvaluatePriority(slot);
                var pmEligible = _metadata.CanBePartialFormMissing(slot);

                if (ds || slot.Instance is null)
                {
                    partialMissing[i] = !ds && pmEligible;
                    continue;
                }

                var grid = _getter(slot.Instance);
                if (grid is null || (pmEligible && (grid.Width == 0 || grid.Height == 0)))
                {
                    partialMissing[i] = pmEligible;
                    continue;
                }

                grids[i] = grid;
                anyNonNull = true;
                if (grid.Width > maxWidth) maxWidth = grid.Width;
                if (grid.Height > maxHeight) maxHeight = grid.Height;
            }

            if (!anyNonNull)
            {
                return;
            }

            for (var y = 0; y < maxHeight; y++)
            {
                for (var x = 0; x < maxWidth; x++)
                {
                    if (_elementLeafAdapter is not null)
                    {
                        SemanticLeafSlotBuffer rowSlotBuffer = default;
                        Span<SemanticLeafSlot> rowSlots = count <= SemanticLeafSlotBuffer.Capacity
                            ? ((Span<SemanticLeafSlot>)rowSlotBuffer)[..count]
                            : new SemanticLeafSlot[count];

                        for (var i = 0; i < count; i++)
                        {
                            if (dontShows[i])
                            {
                                rowSlots[i] = new SemanticLeafSlot(false, null, IsDontShow: true, SlotPriority: priorities[i], IsAllZero: true);
                            }
                            else if (grids[i] is { } grid && x < grid.Width && y < grid.Height)
                            {
                                var el = grid[x, y];
                                var present = _elementLeafAdapter.IsPresent(el);
                                rowSlots[i] = new SemanticLeafSlot(
                                    IsPresent: present,
                                    CanonicalKey: present ? _elementLeafAdapter.FormatKey(el, slots[i].Context) : null,
                                    IsDontShow: false,
                                    IsPartialFormMissing: false,
                                    SlotPriority: priorities[i],
                                    IsAllZero: _elementLeafAdapter.IsAllZero(el));
                            }
                            else
                            {
                                rowSlots[i] = new SemanticLeafSlot(
                                    IsPresent: false,
                                    CanonicalKey: null,
                                    IsDontShow: false,
                                    IsPartialFormMissing: partialMissing[i],
                                    SlotPriority: priorities[i],
                                    IsAllZero: true);
                            }
                        }

                        var (all, target) = SemanticChainConflictEvaluator.EvaluateLeaf(rowSlots, isOpt);
                        aggregate.Merge(all, target);
                    }
                    else
                    {
                        var nestedSlots = new CompiledObjectSlot[count];
                        for (var i = 0; i < count; i++)
                        {
                            if (dontShows[i])
                            {
                                nestedSlots[i] = new CompiledObjectSlot(null, slots[i].Context, IsDontShow: true, InheritedPriority: priorities[i]);
                            }
                            else if (grids[i] is { } grid && x < grid.Width && y < grid.Height)
                            {
                                nestedSlots[i] = new CompiledObjectSlot(grid[x, y], slots[i].Context, InheritedPriority: priorities[i]);
                            }
                            else
                            {
                                nestedSlots[i] = new CompiledObjectSlot(null, slots[i].Context, IsInheritedPartialFormMissing: partialMissing[i], InheritedPriority: priorities[i]);
                            }
                        }

                        _walkerFactory.CompareNestedObjectChain(nestedSlots, isOpt, ref aggregate);
                    }
                }
            }
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var grid = _getter(instance);
            if (grid is null)
            {
                return;
            }

            sb.Append(grid.Width);
            sb.Append('x');
            sb.Append(grid.Height);
            sb.Append('[');
            for (var y = 0; y < grid.Height; y++)
            {
                for (var x = 0; x < grid.Width; x++)
                {
                    if (x > 0 || y > 0) sb.Append(',');
                    var el = grid[x, y];
                    if (_elementLeafAdapter is not null)
                    {
                        if (_elementLeafAdapter.IsPresent(el))
                        {
                            sb.Append(_elementLeafAdapter.FormatKey(el, context));
                        }
                    }
                    else
                    {
                        sb.Append(_walkerFactory.ComputeObjectSortKey(el, context));
                    }
                }
            }

            sb.Append(']');
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (_metadata.EvaluateDontShow(instance) || _metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            var grid = _getter(instance);
            if (grid is null)
            {
                return true;
            }

            for (var y = 0; y < grid.Height; y++)
            {
                for (var x = 0; x < grid.Width; x++)
                {
                    var el = grid[x, y];
                    var zero = _elementLeafAdapter is not null
                        ? _elementLeafAdapter.IsAllZero(el)
                        : _walkerFactory.IsObjectAllZero(el, context);
                    if (!zero)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
    }

    private sealed class NestedObjectPropertyStep<TGetter, TProp>(
        Func<TGetter, TProp> getter,
        PropertyStepMetadata<TGetter> metadata,
        CompiledSemanticWalkerFactory walkerFactory) : ICompiledPropertyStep<TGetter>
        where TGetter : class
    {
        public void CompareChain(
            ReadOnlySpan<TypedObjectSlot<TGetter>> slots,
            bool inheritedOptionalAndMissing,
            ref SemanticChainAggregate aggregate)
        {
            var count = slots.Length;
            var childSlots = new CompiledObjectSlot[count];

            for (var i = 0; i < count; i++)
            {
                var slot = slots[i];
                var isDontShow = metadata.EvaluateDontShow(slot);
                var priority = metadata.EvaluatePriority(slot);
                var partialMissingEligible = metadata.CanBePartialFormMissing(slot);
                object? childObj = !isDontShow && slot.Instance is not null ? getter(slot.Instance) : null;

                childSlots[i] = new CompiledObjectSlot(
                    Instance: childObj,
                    Context: slot.Context,
                    IsDontShow: isDontShow,
                    IsPartialFormRecord: false,
                    IsInheritedPartialFormMissing: !isDontShow && childObj is null && partialMissingEligible,
                    InheritedPriority: priority);
            }

            walkerFactory.CompareNestedObjectChain(
                childSlots,
                isOptionalAndMissing: metadata.Rule.IsOptionalAndMissing || inheritedOptionalAndMissing,
                ref aggregate);
        }

        public void AppendSortKey(TGetter instance, SemanticEvaluationContext context, StringBuilder sb)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return;
            }

            var child = getter(instance);
            if (child is not null)
            {
                sb.Append(walkerFactory.ComputeObjectSortKey(child, context));
            }
        }

        public bool IsAllZero(TGetter instance, SemanticEvaluationContext context)
        {
            if (metadata.EvaluateDontShow(instance) || metadata.IsIgnoredForSortKey(instance))
            {
                return true;
            }

            return walkerFactory.IsObjectAllZero(getter(instance), context);
        }
    }
}
