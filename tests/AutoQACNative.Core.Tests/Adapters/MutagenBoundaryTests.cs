using System.Reflection;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters;

public sealed class MutagenBoundaryTests
{
    [Theory]
    [InlineData("Skyrim.esm", ModType.Master)]
    [InlineData("Update.esl", ModType.Light)]
    [InlineData("MyMod.esp", ModType.Plugin)]
    public void MutagenKeyConversions_RoundTripPluginKeyAndModKey(string fileName, ModType expectedModType)
    {
        var pluginKey = PluginKey.Parse(fileName);

        var modKey = pluginKey.ToModKey();
        modKey.Type.ShouldBe(expectedModType);
        modKey.FileName.String.ShouldBe(fileName);

        var roundTripped = modKey.ToPluginKey();
        roundTripped.ShouldBe(pluginKey);
    }

    [Fact]
    public void MutagenKeyConversions_ConvertRecordIdentityToFormKeyAndBack()
    {
        var identity = new RecordIdentity(PluginKey.Parse("Fallout4.esm"), 0x001234u, "REFR", "TestRef");

        var formKey = identity.ToFormKey();
        formKey.ModKey.FileName.String.ShouldBe("Fallout4.esm");
        formKey.ID.ShouldBe(0x001234u);

        var roundTripped = formKey.ToRecordIdentity("REFR", "TestRef");
        roundTripped.ShouldBe(identity);
    }

    [Fact]
    public void CorePublicConsumerApi_OutsideAdaptersNamespace_DoesNotExposeMutagenTypes()
    {
        var coreAssembly = typeof(TargetGame).Assembly;
        var violations = new List<string>();

        foreach (var type in coreAssembly.GetExportedTypes())
        {
            if (IsInAdaptersNamespace(type))
            {
                continue;
            }

            CheckTypeReference(type.BaseType, $"{type.FullName} base type", violations);

            foreach (var iface in type.GetInterfaces())
            {
                CheckTypeReference(iface, $"{type.FullName} interface", violations);
            }

            const BindingFlags publicFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (var prop in type.GetProperties(publicFlags))
            {
                CheckTypeReference(prop.PropertyType, $"{type.FullName}.{prop.Name}", violations);
            }

            foreach (var field in type.GetFields(publicFlags))
            {
                CheckTypeReference(field.FieldType, $"{type.FullName}.{field.Name}", violations);
            }

            foreach (var ctor in type.GetConstructors(publicFlags))
            {
                foreach (var param in ctor.GetParameters())
                {
                    CheckTypeReference(param.ParameterType, $"{type.FullName}..ctor({param.Name})", violations);
                }
            }

            foreach (var method in type.GetMethods(publicFlags))
            {
                CheckTypeReference(method.ReturnType, $"{type.FullName}.{method.Name} return", violations);
                foreach (var param in method.GetParameters())
                {
                    CheckTypeReference(param.ParameterType, $"{type.FullName}.{method.Name}({param.Name})", violations);
                }
            }
        }

        violations.ShouldBeEmpty();
    }

    private static bool IsInAdaptersNamespace(Type type)
        => type.Namespace is not null
            && (type.Namespace.Equals("AutoQACNative.Core.Adapters", StringComparison.Ordinal)
                || type.Namespace.StartsWith("AutoQACNative.Core.Adapters.", StringComparison.Ordinal));

    private static void CheckTypeReference(Type? type, string site, List<string> violations)
    {
        if (type is null)
        {
            return;
        }

        var ns = type.Namespace ?? string.Empty;
        if (ns.Equals("Mutagen", StringComparison.Ordinal)
            || ns.StartsWith("Mutagen.", StringComparison.Ordinal)
            || IsInAdaptersNamespace(type))
        {
            violations.Add($"{site} exposes forbidden type '{type.FullName}'");
        }

        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
            {
                CheckTypeReference(arg, $"{site}<{arg.Name}>", violations);
            }
        }

        if (type.HasElementType)
        {
            CheckTypeReference(type.GetElementType(), site, violations);
        }
    }
}
