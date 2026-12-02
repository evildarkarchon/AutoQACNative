using AutoQACNative.App;
using AutoQACNative.App.Tests.Architecture;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests;

public sealed class AppArchitectureGuardrailTests
{
    [Fact]
    public void AppSourceFiles_OutsideCompositionRoot_NeverImportMutagenOrCoreAdapters()
    {
        var appProjectDir = LocateAppProjectDirectory();

        var violations = AppBoundaryAnalyzer.AnalyzeAppProjectSourceDirectory(
            appProjectDir,
            out var scannedNonCompositionFileCount);

        scannedNonCompositionFileCount.ShouldBeGreaterThan(0);
        violations.ShouldBeEmpty();
    }

    [Fact]
    public void AppCompiledAssembly_OutsideCompositionRoot_NeverReferencesMutagenOrCoreAdapters()
    {
        var violations = AppBoundaryAnalyzer.AnalyzeAssembly(typeof(App).Assembly);

        violations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("ViewModels/CleanViewModel.cs", "using Mutagen.Bethesda.Plugins;\npublic class CleanViewModel { }")]
    [InlineData("ViewModels/CleanViewModel.cs", "using AutoQACNative.Core.Adapters;\npublic class CleanViewModel { }")]
    [InlineData("Views/CleanView.axaml.cs", "global using Mutagen.Bethesda;\npublic class CleanView { }")]
    [InlineData("Services/BadService.cs", "public class BadService { public void F() { _ = global::Mutagen.Bethesda.Plugins.ModKey.Null; } }")]
    [InlineData("Services/InterpolatedService.cs", "public class InterpolatedService { public string F() => $\"{Mutagen.Bethesda.Plugins.ModKey.Null}\"; }")]
    [InlineData("Services/VerbatimInterpolatedService.cs", "public class VerbatimInterpolatedService { public string F() => @$\"C:\\\\ {Mutagen.Bethesda.Plugins.ModKey.Null}\"; }")]
    [InlineData("Services/VerbatimEscapeBypassService.cs", "public class VerbatimEscapeBypassService { public string A() => @$\"\\\";\npublic void B() { _ = AutoQACNative.Core.Adapters.UdrRepairStatus.Repaired; } }")]
    [InlineData("Services/RawInterpolatedService.cs", "public class RawInterpolatedService { public string F() => $\"\"\"{AutoQACNative.Core.Adapters.UdrRepairStatus.Repaired}\"\"\"; }")]
    [InlineData("Services/AliasService.cs", "using Adapter = AutoQACNative.Core.Adapters.IGameCleaningAdapter;\npublic class AliasService { }")]
    [InlineData("Views/MainWindow.axaml", "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:m=\"using:Mutagen.Bethesda.Plugins\" />")]
    [InlineData("Views/MainWindow.axaml", "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:a=\"clr-namespace:AutoQACNative.Core.Adapters\" />")]
    [InlineData("AutoQACNative.App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Using Include=\"Mutagen.Bethesda.Plugins\" /></ItemGroup></Project>")]
    [InlineData("AutoQACNative.App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Using Include=\"AutoQACNative.Core.Adapters\" /></ItemGroup></Project>")]
    public void ArchitectureGuardrail_FailsWhenNonCompositionRootFileImportsForbiddenNamespaces(
        string relativePath,
        string sourceContent)
    {
        var violations = AppBoundaryAnalyzer.AnalyzeSourceFile(relativePath, sourceContent);

        violations.ShouldNotBeEmpty();
    }

    [Fact]
    public void ArchitectureGuardrail_AllowsCompositionRootAndIgnoresComments()
    {
        var compositionViolations = AppBoundaryAnalyzer.AnalyzeSourceFile(
            "Composition/ServiceCompositionRoot.cs",
            "using AutoQACNative.Core.Adapters;\npublic static class ServiceCompositionRoot { }");

        var commentOnlyViolations = AppBoundaryAnalyzer.AnalyzeSourceFile(
            "ViewModels/MainWindowViewModel.cs",
            "// Never import Mutagen.Bethesda or AutoQACNative.Core.Adapters here.\npublic class MainWindowViewModel { }");

        compositionViolations.ShouldBeEmpty();
        commentOnlyViolations.ShouldBeEmpty();
    }

    private static string LocateAppProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var slnxPath = Path.Combine(directory.FullName, "AutoQACNative.slnx");
            if (File.Exists(slnxPath))
            {
                return Path.Combine(directory.FullName, "src", "AutoQACNative.App");
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate AutoQACNative.slnx upward from '{AppContext.BaseDirectory}'.");
    }
}
