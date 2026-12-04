using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace AutoQACNative.App.Tests.Theming;

internal sealed record ResourceReferenceLocation(
    string ResourceKey,
    string RelativeFilePath,
    ThemeVariant? ScopedThemeVariant);

/// <summary>
/// Statically discovers every DynamicResource and StaticResource key referenced across
/// src/AutoQACNative.App (.axaml and .cs files) so headless theme tests can verify zero
/// missing or unresolved keys across Light, Dark, and HighContrast variants.
/// </summary>
internal static partial class XamlDynamicResourceAuditor
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [GeneratedRegex(@"\{DynamicResource\s+([^\}\s,]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex DynamicResourceMarkupRegex();

    [GeneratedRegex(@"\{StaticResource\s+([^\}\s,]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex StaticResourceMarkupRegex();

    [GeneratedRegex(@"DynamicResourceExtension\s*\(\s*""([^""]+)""\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex DynamicResourceExtensionCtorRegex();

    [GeneratedRegex(@"TryFindResource\s*\(\s*""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex TryFindResourceLiteralRegex();

    [GeneratedRegex(@"CreateDialogNoticeBlock\s*\((?:[^""]*""[^""]*""[^""]*,\s*)*""([^""]+Brush)""\s*,\s*""([^""]+Brush)""\s*,\s*""([^""]+Brush)""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex DialogNoticeBlockBrushKeysRegex();

    public static string LocateAppProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutoQACNative.slnx")))
            {
                return Path.Combine(directory.FullName, "src", "AutoQACNative.App");
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate AutoQACNative.slnx upward from '{AppContext.BaseDirectory}'.");
    }

    public static IReadOnlyList<ResourceReferenceLocation> DiscoverAllResourceReferences(string appProjectDirectory)
    {
        var references = new List<ResourceReferenceLocation>();

        foreach (var axamlFile in Directory.EnumerateFiles(appProjectDirectory, "*.axaml", SearchOption.AllDirectories))
        {
            if (IsInBuildOutputFolder(appProjectDirectory, axamlFile))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(appProjectDirectory, axamlFile).Replace('\\', '/');
            var doc = XDocument.Load(axamlFile);
            CollectFromElement(doc.Root, relativePath, scopedVariant: null, references);
        }

        foreach (var csFile in Directory.EnumerateFiles(appProjectDirectory, "*.cs", SearchOption.AllDirectories))
        {
            if (IsInBuildOutputFolder(appProjectDirectory, csFile))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(appProjectDirectory, csFile).Replace('\\', '/');
            var content = File.ReadAllText(csFile);

            foreach (Match match in DynamicResourceExtensionCtorRegex().Matches(content))
            {
                references.Add(new ResourceReferenceLocation(match.Groups[1].Value, relativePath, ScopedThemeVariant: null));
            }

            foreach (Match match in TryFindResourceLiteralRegex().Matches(content))
            {
                references.Add(new ResourceReferenceLocation(match.Groups[1].Value, relativePath, ScopedThemeVariant: null));
            }

            foreach (Match match in DialogNoticeBlockBrushKeysRegex().Matches(content))
            {
                for (var group = 1; group <= 3; group++)
                {
                    references.Add(new ResourceReferenceLocation(match.Groups[group].Value, relativePath, ScopedThemeVariant: null));
                }
            }
        }

        return references;
    }

    private static void CollectFromElement(
        XElement? element,
        string relativePath,
        ThemeVariant? scopedVariant,
        List<ResourceReferenceLocation> references)
    {
        if (element is null)
        {
            return;
        }

        var currentScope = scopedVariant;
        if (element.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries"
            && element.Name.LocalName == "ResourceDictionary")
        {
            var keyAttr = element.Attribute(XamlNs + "Key")?.Value;
            currentScope = ParseThemeDictionaryScope(keyAttr);
        }

        foreach (var attr in element.Attributes())
        {
            foreach (Match match in DynamicResourceMarkupRegex().Matches(attr.Value))
            {
                references.Add(new ResourceReferenceLocation(match.Groups[1].Value, relativePath, currentScope));
            }

            foreach (Match match in StaticResourceMarkupRegex().Matches(attr.Value))
            {
                references.Add(new ResourceReferenceLocation(match.Groups[1].Value, relativePath, currentScope));
            }
        }

        foreach (var child in element.Elements())
        {
            CollectFromElement(child, relativePath, currentScope, references);
        }
    }

    private static ThemeVariant? ParseThemeDictionaryScope(string? keyValue)
    {
        if (string.IsNullOrWhiteSpace(keyValue))
        {
            return null;
        }

        if (keyValue.Equals("Light", StringComparison.Ordinal))
        {
            return ThemeVariant.Light;
        }

        if (keyValue.Equals("Dark", StringComparison.Ordinal))
        {
            return ThemeVariant.Dark;
        }

        if (keyValue.Contains("HighContrastTheme", StringComparison.Ordinal))
        {
            return FluentAvaloniaTheme.HighContrastTheme;
        }

        return null;
    }

    private static bool IsInBuildOutputFolder(string rootDir, string filePath)
    {
        var relative = Path.GetRelativePath(rootDir, filePath);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(static s =>
            s.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || s.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }
}
