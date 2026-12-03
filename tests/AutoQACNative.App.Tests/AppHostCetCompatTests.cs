using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests;

public sealed class AppHostCetCompatTests
{
    private const int ImageDebugTypeExDllCharacteristics = 20;
    private const uint ImageDllCharacteristicsExCetCompat = 0x00000001u;

    [Fact]
    public void AppProject_DisablesCetCompatForModOrganizer2Compatibility()
    {
        var projectPath = LocateAppProjectPath();
        File.Exists(projectPath).ShouldBeTrue();

        var doc = XDocument.Load(projectPath);
        doc.Root.ShouldNotBeNull();

        var cetCompatValues = doc.Descendants()
            .Where(static element => string.Equals(element.Name.LocalName, "CetCompat", StringComparison.OrdinalIgnoreCase))
            .Select(static element => element.Value.Trim())
            .ToArray();

        cetCompatValues.ShouldNotBeEmpty();
        cetCompatValues.ShouldAllBe(static value => string.Equals(value, "false", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuiltAppHostExecutable_DoesNotSetCetCompatExtendedDllCharacteristic()
    {
        var appHostPath = Path.Combine(AppContext.BaseDirectory, "AutoQACNative.App.exe");
        if (!OperatingSystem.IsWindows() && !File.Exists(appHostPath))
        {
            return;
        }

        File.Exists(appHostPath).ShouldBeTrue($"Expected Windows apphost executable at '{appHostPath}'.");

        using var stream = File.OpenRead(appHostPath);
        using var peReader = new PEReader(stream);

        var exDllCharacteristicsEntries = peReader.ReadDebugDirectory()
            .Where(static entry => (int)entry.Type == ImageDebugTypeExDllCharacteristics)
            .ToArray();

        Span<byte> buffer = stackalloc byte[sizeof(uint)];
        foreach (var entry in exDllCharacteristicsEntries)
        {
            entry.DataSize.ShouldBeGreaterThanOrEqualTo(sizeof(uint));

            stream.Position = entry.DataPointer;
            stream.ReadExactly(buffer);

            var characteristics = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            (characteristics & ImageDllCharacteristicsExCetCompat).ShouldBe(
                0u,
                $"Expected IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT to be cleared in '{appHostPath}', but Extended DLL Characteristics was 0x{characteristics:X8}.");
        }
    }

    private static string LocateAppProjectPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AutoQACNative.slnx")))
            {
                return Path.Combine(dir.FullName, "src", "AutoQACNative.App", "AutoQACNative.App.csproj");
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing AutoQACNative.slnx.");
    }
}
