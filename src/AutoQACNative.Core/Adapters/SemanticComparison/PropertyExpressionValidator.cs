using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Linq.Expressions;
using System.Reflection;
using Loqui;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Validates compile-time-typed property selector expressions passed to <see cref="RuleBuilder{TRecord}"/>,
/// catching non-property expressions, external captures, mismatched declaring-type casts, nested property
/// chains, and non-Loqui-schema helper properties.
/// </summary>
internal static class PropertyExpressionValidator
{
    private static readonly ConcurrentDictionary<Type, FrozenSet<string>?> LoquiMaskFieldNamesCache = new();

    public static PropertyInfo ExtractAndValidateProperty<TRecord, TProp>(
        Expression<Func<TRecord, TProp>> propertyExpression)
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        var parameter = propertyExpression.Parameters[0];
        var body = UnwrapBoxingConvert(propertyExpression.Body, typeof(TProp));

        if (body is not MemberExpression memberExpr)
        {
            throw new ArgumentException(
                $"Rule expression '{propertyExpression}' on '{typeof(TRecord).Name}' must be a direct property access (e.g. 'r => r.PropertyName').",
                nameof(propertyExpression));
        }

        if (memberExpr.Member is not PropertyInfo propertyInfo)
        {
            throw new ArgumentException(
                $"Rule expression '{propertyExpression}' on '{typeof(TRecord).Name}' must target a property, not '{memberExpr.Member.MemberType}' '{memberExpr.Member.Name}'.",
                nameof(propertyExpression));
        }

        if (memberExpr.Expression != parameter)
        {
            if (memberExpr.Expression is MemberExpression)
            {
                throw new ArgumentException(
                    $"Rule expression '{propertyExpression}' on '{typeof(TRecord).Name}' navigates a nested property path. Register the rule directly on '{propertyInfo.DeclaringType?.Name ?? "the subrecord interface"}' via ForRecord<TSubrecord>(...).",
                    nameof(propertyExpression));
            }

            if (memberExpr.Expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } castExpr
                && castExpr.Operand == parameter)
            {
                throw new ArgumentException(
                    $"Rule expression '{propertyExpression}' casts '{typeof(TRecord).Name}' to unrelated type '{castExpr.Type.Name}'. Register the rule on '{castExpr.Type.Name}' instead.",
                    nameof(propertyExpression));
            }

            throw new ArgumentException(
                $"Rule expression '{propertyExpression}' on '{typeof(TRecord).Name}' must access a property directly on the lambda parameter '{parameter.Name}'.",
                nameof(propertyExpression));
        }

        if (propertyInfo.DeclaringType is null || !propertyInfo.DeclaringType.IsAssignableFrom(typeof(TRecord)))
        {
            throw new ArgumentException(
                $"Property '{propertyInfo.DeclaringType?.Name}.{propertyInfo.Name}' does not belong to '{typeof(TRecord).Name}'.",
                nameof(propertyExpression));
        }

        if (!propertyInfo.CanRead || propertyInfo.GetIndexParameters().Length != 0)
        {
            throw new ArgumentException(
                $"Property '{typeof(TRecord).Name}.{propertyInfo.Name}' must be a readable non-indexer property.",
                nameof(propertyExpression));
        }

        ValidateAgainstLoquiSchema(typeof(TRecord), propertyInfo);

        return propertyInfo;
    }

    public static void ValidateFlagMaskPropertyType(PropertyInfo propertyInfo)
    {
        var type = Nullable.GetUnderlyingType(propertyInfo.PropertyType) ?? propertyInfo.PropertyType;
        var isIntegralOrEnum = type.IsEnum
            || type == typeof(byte)
            || type == typeof(sbyte)
            || type == typeof(short)
            || type == typeof(ushort)
            || type == typeof(int)
            || type == typeof(uint)
            || type == typeof(long)
            || type == typeof(ulong);

        if (!isIntegralOrEnum)
        {
            throw new ArgumentException(
                $"FlagMask cannot be applied to '{propertyInfo.DeclaringType?.Name}.{propertyInfo.Name}' of type '{propertyInfo.PropertyType.Name}'. Only enum or integral types are supported.");
        }
    }

    internal static FrozenSet<string>? TryGetLoquiSchemaFieldNames(Type getterType)
        => LoquiMaskFieldNamesCache.GetOrAdd(getterType, ComputeLoquiSchemaFieldNames);

    internal static ILoquiRegistration? TryGetLoquiRegistration(Type getterType)
    {
        var staticRegProp = getterType.GetProperty(
            "StaticRegistration",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

        if (staticRegProp?.GetValue(null) is ILoquiRegistration reg)
        {
            return reg;
        }

        if (LoquiRegistration.TryGetRegister(getterType, out var registered))
        {
            return registered;
        }

        if (getterType.IsGenericType
            && LoquiRegistration.TryGetRegister(getterType.GetGenericTypeDefinition(), out var openReg))
        {
            return openReg;
        }

        return null;
    }

    private static Expression UnwrapBoxingConvert(Expression body, Type expectedResultType)
    {
        // Only allow value-type-to-object boxing Convert emitted by Expression<Func<TRecord, object?>>
        // (such as SupportsPartialForm / ExcludeChildGroups). Never unwrap unrelated reference casts.
        if (expectedResultType == typeof(object)
            && body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary
            && unary.Type == typeof(object))
        {
            return unary.Operand;
        }

        return body;
    }

    private static void ValidateAgainstLoquiSchema(Type recordType, PropertyInfo propertyInfo)
    {
        var schemaFields = TryGetLoquiSchemaFieldNames(recordType);
        if (schemaFields is null)
        {
            return;
        }

        if (!schemaFields.Contains(propertyInfo.Name))
        {
            throw new ArgumentException(
                $"Property '{recordType.Name}.{propertyInfo.Name}' is not a Loqui schema field on '{recordType.Name}' (it may be a computed or helper property such as MajorFlags or IsCompressed). Use the dedicated record-level header-flag rule APIs for record flags.");
        }
    }

    private static FrozenSet<string>? ComputeLoquiSchemaFieldNames(Type getterType)
    {
        var registration = TryGetLoquiRegistration(getterType);
        if (registration?.MaskType is null)
        {
            return null;
        }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
        var fields = registration.MaskType.GetFields(flags);
        var properties = registration.MaskType.GetProperties(flags);
        if (fields.Length == 0 && properties.Length == 0)
        {
            return null;
        }

        var names = new HashSet<string>(fields.Length + properties.Length, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            names.Add(field.Name);
        }

        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length == 0)
            {
                names.Add(property.Name);
            }
        }

        return names.ToFrozenSet(StringComparer.Ordinal);
    }
}
