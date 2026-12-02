using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AutoQACNative.App.Tests.Architecture;

public sealed record BoundaryViolation(string Location, int? LineNumber, string Reason);

/// <summary>
/// Enforces ADR-0004: AutoQACNative.App must never reference Mutagen.* or
/// AutoQACNative.Core.Adapters outside its DI composition root (Composition/).
/// </summary>
public static partial class AppBoundaryAnalyzer
{
    private const string CompositionRootFolder = "Composition";
    private const string CompositionRootNamespacePrefix = "AutoQACNative.App.Composition";

    private static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
    private static readonly OpCode[] MultiByteOpCodes = new OpCode[256];

    static AppBoundaryAnalyzer()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode)
            {
                continue;
            }

            var value = (ushort)opCode.Value;
            if (value < 0x100)
            {
                SingleByteOpCodes[value] = opCode;
            }
            else if ((value & 0xFF00) == 0xFE00)
            {
                MultiByteOpCodes[value & 0xFF] = opCode;
            }
        }
    }

    [GeneratedRegex(
        @"\b(?:global\s+)?using\s+(?:static\s+)?(?:[A-Za-z_][A-Za-z0-9_]*\s*=\s*)?(?:global::)?(?<target>Mutagen(?:\.[A-Za-z0-9_]+)*|AutoQACNative\.Core\.Adapters(?:\.[A-Za-z0-9_]+)*)\s*;",
        RegexOptions.Compiled)]
    private static partial Regex ForbiddenUsingRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])(?:global::)?(?<target>Mutagen\.[A-Za-z0-9_.]+|AutoQACNative\.Core\.Adapters(?:\.[A-Za-z0-9_.]+)?)",
        RegexOptions.Compiled)]
    private static partial Regex ForbiddenQualifiedReferenceRegex();

    [GeneratedRegex(
        @"(?:using:|clr-namespace:)(?<target>Mutagen(?:\.[A-Za-z0-9_]+)*|AutoQACNative\.Core\.Adapters(?:\.[A-Za-z0-9_]+)*)",
        RegexOptions.Compiled)]
    private static partial Regex ForbiddenAxamlNamespaceRegex();

    public static bool IsCompositionRootFile(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        return normalized.StartsWith($"{CompositionRootFolder}/", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<BoundaryViolation> AnalyzeAppProjectSourceDirectory(
        string appProjectDirectory,
        out int scannedNonCompositionFileCount)
    {
        if (!Directory.Exists(appProjectDirectory))
        {
            throw new DirectoryNotFoundException($"App project directory not found: '{appProjectDirectory}'.");
        }

        var violations = new List<BoundaryViolation>();
        scannedNonCompositionFileCount = 0;

        foreach (var filePath in Directory.EnumerateFiles(appProjectDirectory, "*.*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(filePath);
            if (!IsScannedExtension(extension))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(appProjectDirectory, filePath).Replace('\\', '/');
            if (IsBuildOutputPath(relativePath) || IsCompositionRootFile(relativePath))
            {
                continue;
            }

            scannedNonCompositionFileCount++;
            var content = File.ReadAllText(filePath);
            violations.AddRange(AnalyzeSourceFile(relativePath, content));
        }

        return violations;
    }

    public static IReadOnlyList<BoundaryViolation> AnalyzeSourceFile(string relativePath, string content)
    {
        if (IsCompositionRootFile(relativePath))
        {
            return Array.Empty<BoundaryViolation>();
        }

        var violations = new List<BoundaryViolation>();
        var extension = Path.GetExtension(relativePath);

        if (extension.Equals(".axaml", StringComparison.OrdinalIgnoreCase))
        {
            var strippedXml = StripXmlComments(content);
            CollectMatches(relativePath, strippedXml, ForbiddenAxamlNamespaceRegex(), "AXAML namespace references forbidden dependency", violations);
            return violations;
        }

        if (IsMsBuildProjectExtension(extension))
        {
            AnalyzeMsBuildGlobalUsings(relativePath, content, violations);
            return violations;
        }

        if (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            var strippedCSharp = StripCSharpCommentsAndStringLiterals(content);
            CollectMatches(relativePath, strippedCSharp, ForbiddenUsingRegex(), "Forbidden using directive", violations);
            CollectMatches(relativePath, strippedCSharp, ForbiddenQualifiedReferenceRegex(), "Forbidden qualified type or namespace reference", violations);
        }

        return violations;
    }

    public static IReadOnlyList<BoundaryViolation> AnalyzeAssembly(Assembly appAssembly)
    {
        ArgumentNullException.ThrowIfNull(appAssembly);

        var violations = new List<BoundaryViolation>();
        const BindingFlags allDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in appAssembly.GetTypes())
        {
            if (IsCompositionRootType(type))
            {
                continue;
            }

            CheckType(type.BaseType, $"{type.FullName} base type", violations);

            foreach (var iface in type.GetInterfaces())
            {
                CheckType(iface, $"{type.FullName} interface", violations);
            }

            foreach (var field in type.GetFields(allDeclared))
            {
                CheckType(field.FieldType, $"{type.FullName}.{field.Name}", violations);
            }

            foreach (var prop in type.GetProperties(allDeclared))
            {
                CheckType(prop.PropertyType, $"{type.FullName}.{prop.Name}", violations);
            }

            foreach (var ctor in type.GetConstructors(allDeclared))
            {
                foreach (var param in ctor.GetParameters())
                {
                    CheckType(param.ParameterType, $"{type.FullName}..ctor({param.Name})", violations);
                }

                CheckMethodBody(ctor, type, $"{type.FullName}..ctor", violations);
            }

            foreach (var method in type.GetMethods(allDeclared))
            {
                CheckType(method.ReturnType, $"{type.FullName}.{method.Name} return", violations);
                foreach (var param in method.GetParameters())
                {
                    CheckType(param.ParameterType, $"{type.FullName}.{method.Name}({param.Name})", violations);
                }

                CheckMethodBody(method, type, $"{type.FullName}.{method.Name}", violations);
            }
        }

        return violations;
    }

    private static void AnalyzeMsBuildGlobalUsings(
        string relativePath,
        string content,
        List<BoundaryViolation> violations)
    {
        var doc = XDocument.Parse(content, LoadOptions.SetLineInfo);
        foreach (var usingElement in doc.Descendants().Where(static e => e.Name.LocalName.Equals("Using", StringComparison.OrdinalIgnoreCase)))
        {
            var include = usingElement.Attribute("Include")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(include))
            {
                continue;
            }

            if (IsForbiddenNamespaceName(include))
            {
                var lineInfo = (System.Xml.IXmlLineInfo)usingElement;
                int? lineNumber = lineInfo.HasLineInfo() ? lineInfo.LineNumber : null;
                violations.Add(new BoundaryViolation(relativePath, lineNumber, $"MSBuild <Using Include=\"{include}\" /> imports forbidden namespace."));
            }
        }
    }

    private static void CheckMethodBody(
        MethodBase method,
        Type declaringType,
        string site,
        List<BoundaryViolation> violations)
    {
        MethodBody? body;
        try
        {
            body = method.GetMethodBody();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (body is null)
        {
            return;
        }

        foreach (var local in body.LocalVariables)
        {
            CheckType(local.LocalType, $"{site} local[{local.LocalIndex}]", violations);
        }

        var il = body.GetILAsByteArray();
        if (il is null || il.Length == 0)
        {
            return;
        }

        var genericTypeArgs = declaringType.IsGenericType ? declaringType.GetGenericArguments() : Type.EmptyTypes;
        var genericMethodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : Type.EmptyTypes;
        var module = method.Module;

        var offset = 0;
        while (offset < il.Length)
        {
            var op = ReadOpCode(il, ref offset);
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok)
            {
                if (offset + 4 > il.Length)
                {
                    break;
                }

                var token = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
                offset += 4;
                InspectMetadataToken(module, token, genericTypeArgs, genericMethodArgs, site, violations);
                continue;
            }

            offset += GetOperandLength(op.OperandType, il, offset);
        }
    }

    private static void InspectMetadataToken(
        Module module,
        int token,
        Type[] genericTypeArgs,
        Type[] genericMethodArgs,
        string site,
        List<BoundaryViolation> violations)
    {
        try
        {
            var member = module.ResolveMember(token, genericTypeArgs, genericMethodArgs);
            if (member is Type resolvedType)
            {
                CheckType(resolvedType, $"{site} IL type token", violations);
            }
            else if (member is not null)
            {
                CheckType(member.DeclaringType, $"{site} IL member '{member.Name}'", violations);
                if (member is MethodInfo methodInfo)
                {
                    CheckType(methodInfo.ReturnType, $"{site} IL call '{methodInfo.Name}' return", violations);
                }
                else if (member is FieldInfo fieldInfo)
                {
                    CheckType(fieldInfo.FieldType, $"{site} IL field '{fieldInfo.Name}'", violations);
                }
            }
        }
        catch (ArgumentException)
        {
            // Non-member tokens (e.g., standalone signatures).
        }
    }

    private static OpCode ReadOpCode(byte[] il, ref int offset)
    {
        var code = il[offset++];
        if (code == 0xFE && offset < il.Length)
        {
            return MultiByteOpCodes[il[offset++]];
        }

        return SingleByteOpCodes[code];
    }

    private static int GetOperandLength(OperandType operandType, byte[] il, int offset) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod
            or OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType
            or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => offset + 4 <= il.Length
            ? 4 + (BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4)) * 4)
            : il.Length - offset,
        _ => 0
    };

    private static void CheckType(Type? type, string site, List<BoundaryViolation> violations)
    {
        if (type is null)
        {
            return;
        }

        if (IsForbiddenType(type))
        {
            violations.Add(new BoundaryViolation(site, null, $"References forbidden type '{type.FullName}'."));
        }

        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
            {
                CheckType(arg, $"{site}<{arg.Name}>", violations);
            }
        }

        if (type.HasElementType)
        {
            CheckType(type.GetElementType(), site, violations);
        }
    }

    private static bool IsForbiddenType(Type type)
    {
        var assemblyName = type.Assembly.GetName().Name ?? string.Empty;
        if (assemblyName.Equals("Mutagen", StringComparison.Ordinal)
            || assemblyName.StartsWith("Mutagen.", StringComparison.Ordinal))
        {
            return true;
        }

        return IsForbiddenNamespaceName(type.Namespace ?? string.Empty);
    }

    private static bool IsForbiddenNamespaceName(string name)
        => name.Equals("Mutagen", StringComparison.Ordinal)
            || name.StartsWith("Mutagen.", StringComparison.Ordinal)
            || name.Equals("AutoQACNative.Core.Adapters", StringComparison.Ordinal)
            || name.StartsWith("AutoQACNative.Core.Adapters.", StringComparison.Ordinal);

    private static bool IsCompositionRootType(Type type)
    {
        var current = type;
        while (current.DeclaringType is not null)
        {
            current = current.DeclaringType;
        }

        var ns = current.Namespace ?? string.Empty;
        return ns.Equals(CompositionRootNamespacePrefix, StringComparison.Ordinal)
            || ns.StartsWith($"{CompositionRootNamespacePrefix}.", StringComparison.Ordinal);
    }

    private static bool IsScannedExtension(string extension)
        => extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".axaml", StringComparison.OrdinalIgnoreCase)
            || IsMsBuildProjectExtension(extension);

    private static bool IsMsBuildProjectExtension(string extension)
        => extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".props", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".targets", StringComparison.OrdinalIgnoreCase);

    private static bool IsBuildOutputPath(string relativePath)
    {
        var segments = relativePath.Split('/');
        return segments.Any(static s =>
            s.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || s.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static void CollectMatches(
        string relativePath,
        string content,
        Regex regex,
        string prefix,
        List<BoundaryViolation> violations)
    {
        var seenLines = new HashSet<(int Line, string Target)>();

        foreach (Match match in regex.Matches(content))
        {
            var target = match.Groups["target"].Value;
            var lineNumber = CountLineNumber(content, match.Index);
            if (seenLines.Add((lineNumber, target)))
            {
                violations.Add(new BoundaryViolation(relativePath, lineNumber, $"{prefix}: '{target}'."));
            }
        }
    }

    private static int CountLineNumber(string content, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < content.Length; i++)
        {
            if (content[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string StripXmlComments(string input)
    {
        var output = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (i + 3 < input.Length && input.AsSpan(i, 4).SequenceEqual("<!--"))
            {
                i += 4;
                while (i + 2 < input.Length && !input.AsSpan(i, 3).SequenceEqual("-->"))
                {
                    output.Append(input[i] == '\n' ? '\n' : ' ');
                    i++;
                }

                if (i + 2 < input.Length)
                {
                    output.Append("   ");
                    i += 3;
                }
            }
            else
            {
                output.Append(input[i]);
                i++;
            }
        }

        return output.ToString();
    }

    /// <summary>
    /// Replaces C# comments and literal text with spaces (preserving line breaks)
    /// while retaining executable code inside interpolated string holes ({...}).
    /// </summary>
    private static string StripCSharpCommentsAndStringLiterals(string input)
    {
        var output = new StringBuilder(input.Length);
        var index = 0;
        ScanCSharpCode(input, ref index, output, stopAtClosingBrace: false);
        return output.ToString();
    }

    private static void ScanCSharpCode(string input, ref int i, StringBuilder output, bool stopAtClosingBrace)
    {
        var braceDepth = 0;

        while (i < input.Length)
        {
            var c = input[i];
            var next = i + 1 < input.Length ? input[i + 1] : '\0';

            if (stopAtClosingBrace)
            {
                if (c == '{')
                {
                    braceDepth++;
                    output.Append(c);
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    if (braceDepth == 0)
                    {
                        return;
                    }

                    braceDepth--;
                    output.Append(c);
                    i++;
                    continue;
                }
            }

            if (c == '/' && next == '/')
            {
                while (i < input.Length && input[i] != '\n')
                {
                    output.Append(' ');
                    i++;
                }
            }
            else if (c == '/' && next == '*')
            {
                output.Append("  ");
                i += 2;
                while (i + 1 < input.Length && !(input[i] == '*' && input[i + 1] == '/'))
                {
                    output.Append(input[i] == '\n' ? '\n' : ' ');
                    i++;
                }

                if (i + 1 < input.Length)
                {
                    output.Append("  ");
                    i += 2;
                }
            }
            else if (TryScanStringOrCharLiteral(input, ref i, output))
            {
                continue;
            }
            else
            {
                output.Append(c);
                i++;
            }
        }
    }

    private static bool TryScanStringOrCharLiteral(string input, ref int i, StringBuilder output)
    {
        var start = i;
        var dollarCount = 0;
        var isVerbatim = false;

        if (input[i] == '@')
        {
            if (i + 1 < input.Length && input[i + 1] == '"')
            {
                isVerbatim = true;
                i++;
            }
            else if (i + 2 < input.Length && input[i + 1] == '$' && input[i + 2] == '"')
            {
                isVerbatim = true;
                dollarCount = 1;
                i += 2;
            }
            else
            {
                return false;
            }
        }
        else if (input[i] == '$')
        {
            while (i < input.Length && input[i] == '$')
            {
                dollarCount++;
                i++;
            }

            if (dollarCount == 1 && i < input.Length && input[i] == '@' && i + 1 < input.Length && input[i + 1] == '"')
            {
                isVerbatim = true;
                i++;
            }
            else if (i >= input.Length || input[i] != '"')
            {
                i = start;
                return false;
            }
        }
        else if (input[i] is not ('"' or '\''))
        {
            return false;
        }

        // Mask prefix chars (@ / $)
        for (var p = start; p < i; p++)
        {
            output.Append(' ');
        }

        // Raw string literal (3+ quotes, not verbatim)
        if (!isVerbatim && input[i] == '"' && CountConsecutive(input, i, '"') >= 3)
        {
            var quoteCount = CountConsecutive(input, i, '"');
            AppendSpaces(output, quoteCount);
            i += quoteCount;
            ScanRawStringBody(input, ref i, output, quoteCount, dollarCount);
            return true;
        }

        // Standard or verbatim string/char literal
        var delimiter = input[i];
        output.Append(' ');
        i++;

        while (i < input.Length)
        {
            var current = input[i];

            if (dollarCount > 0 && delimiter == '"' && current == '{')
            {
                if (i + 1 < input.Length && input[i + 1] == '{')
                {
                    output.Append("  ");
                    i += 2;
                    continue;
                }

                output.Append(' ');
                i++;
                ScanCSharpCode(input, ref i, output, stopAtClosingBrace: true);
                if (i < input.Length && input[i] == '}')
                {
                    output.Append(' ');
                    i++;
                }

                continue;
            }

            if (isVerbatim && current == '"')
            {
                if (i + 1 < input.Length && input[i + 1] == '"')
                {
                    output.Append("  ");
                    i += 2;
                    continue;
                }

                output.Append(' ');
                i++;
                break;
            }

            if (!isVerbatim && current == '\\' && i + 1 < input.Length)
            {
                output.Append("  ");
                i += 2;
                continue;
            }

            output.Append(current == '\n' ? '\n' : ' ');
            i++;
            if (current == delimiter)
            {
                break;
            }
        }

        return true;
    }

    private static void ScanRawStringBody(string input, ref int i, StringBuilder output, int quoteCount, int dollarCount)
    {
        while (i < input.Length)
        {
            if (input[i] == '"')
            {
                var run = CountConsecutive(input, i, '"');
                AppendSpaces(output, run);
                i += run;
                if (run >= quoteCount)
                {
                    return;
                }

                continue;
            }

            if (dollarCount > 0 && input[i] == '{')
            {
                var braceRun = CountConsecutive(input, i, '{');
                if (braceRun >= dollarCount && braceRun < dollarCount * 2)
                {
                    AppendSpaces(output, braceRun);
                    i += braceRun;
                    ScanCSharpCode(input, ref i, output, stopAtClosingBrace: true);
                    var closingRun = CountConsecutive(input, i, '}');
                    var consumed = Math.Min(closingRun, dollarCount);
                    AppendSpaces(output, consumed);
                    i += consumed;
                    continue;
                }

                AppendSpaces(output, braceRun);
                i += braceRun;
                continue;
            }

            output.Append(input[i] == '\n' ? '\n' : ' ');
            i++;
        }
    }

    private static int CountConsecutive(string input, int start, char target)
    {
        var count = 0;
        while (start + count < input.Length && input[start + count] == target)
        {
            count++;
        }

        return count;
    }

    private static void AppendSpaces(StringBuilder output, int count)
    {
        for (var j = 0; j < count; j++)
        {
            output.Append(' ');
        }
    }
}
