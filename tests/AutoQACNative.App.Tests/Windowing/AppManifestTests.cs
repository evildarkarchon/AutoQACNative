using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Windowing;

public sealed class AppManifestTests
{
    [Fact]
    public void AppManifest_DeclaresPerMonitorV2DpiAwarenessWindows10And11CompatibilityAndAsInvoker()
    {
        var manifestPath = LocateAppManifest();
        File.Exists(manifestPath).ShouldBeTrue();

        var doc = XDocument.Load(manifestPath);
        doc.Root.ShouldNotBeNull();

        XNamespace smi2005 = "http://schemas.microsoft.com/SMI/2005/WindowsSettings";
        XNamespace smi2016 = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";
        XNamespace compat = "urn:schemas-microsoft-com:compatibility.v1";
        XNamespace asmV3 = "urn:schemas-microsoft-com:asm.v3";

        var dpiAware = doc.Descendants(smi2005 + "dpiAware").SingleOrDefault()?.Value;
        dpiAware.ShouldBe("true/pm");

        var dpiAwareness = doc.Descendants(smi2016 + "dpiAwareness").SingleOrDefault()?.Value;
        dpiAwareness.ShouldNotBeNull();
        dpiAwareness.ShouldContain("PerMonitorV2");

        var supportedOsIds = doc.Descendants(compat + "supportedOS")
            .Select(static e => e.Attribute("Id")?.Value)
            .ToArray();
        supportedOsIds.ShouldContain("{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}");

        var executionLevel = doc.Descendants(asmV3 + "requestedExecutionLevel")
            .SingleOrDefault()
            ?.Attribute("level")
            ?.Value;
        executionLevel.ShouldBe("asInvoker");
    }

    private static string LocateAppManifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AutoQACNative.slnx")))
            {
                return Path.Combine(dir.FullName, "src", "AutoQACNative.App", "app.manifest");
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing AutoQACNative.slnx.");
    }
}
