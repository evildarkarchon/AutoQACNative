using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Engine;
using AutoQACNative.Core.Patching;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine;

public sealed class VirtualPluginFileSystemTests : IDisposable
{
    private readonly string _tempDir;

    public VirtualPluginFileSystemTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"AutoQACNative_VfsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void VirtualPluginFileSystem_PassesThroughUnoverlaidDiskFiles()
    {
        var diskPath = Path.Combine(_tempDir, "DiskOnly.txt");
        var expected = Encoding.UTF8.GetBytes("real-disk-payload");
        File.WriteAllBytes(diskPath, expected);

        var vfs = new VirtualPluginFileSystem();

        vfs.File.Exists(diskPath).ShouldBeTrue();
        vfs.File.ReadAllBytes(diskPath).ShouldBe(expected);
        using (var openRead = vfs.File.OpenRead(diskPath))
        using (var ms = new MemoryStream())
        {
            openRead.CopyTo(ms);
            ms.ToArray().ShouldBe(expected);
        }

        using (var fsStream = vfs.FileStream.New(diskPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var ms = new MemoryStream())
        {
            fsStream.CopyTo(ms);
            ms.ToArray().ShouldBe(expected);
        }

        var fileInfo = vfs.FileInfo.New(diskPath);
        fileInfo.Exists.ShouldBeTrue();
        fileInfo.Length.ShouldBe(expected.Length);
    }

    [Fact]
    public void VirtualPluginFileSystem_OverlaysBytesAcrossOpenReadFileStreamAndFileInfoWithIndependentStreams()
    {
        var logicalPath = Path.Combine(_tempDir, "VirtualMod.esp");
        File.WriteAllBytes(logicalPath, Encoding.UTF8.GetBytes("stale-disk-content"));

        var overlaidBytes = Encoding.UTF8.GetBytes("fresh-overlaid-pass2-content");
        var vfs = new VirtualPluginFileSystem();
        vfs.SetBytesOverlay(logicalPath, overlaidBytes);

        vfs.File.Exists(logicalPath).ShouldBeTrue();
        vfs.File.ReadAllBytes(logicalPath).ShouldBe(overlaidBytes);

        var info = vfs.FileInfo.New(logicalPath);
        info.Exists.ShouldBeTrue();
        info.Length.ShouldBe(overlaidBytes.Length);

        // Two simultaneous readers must get independent stream positions.
        using var s1 = vfs.File.OpenRead(logicalPath);
        using var s2 = vfs.FileStream.New(logicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        s1.ReadByte().ShouldBe(overlaidBytes[0]);
        s1.Position.ShouldBe(1);
        s2.Position.ShouldBe(0);

        using var ms2 = new MemoryStream();
        s2.CopyTo(ms2);
        ms2.ToArray().ShouldBe(overlaidBytes);

        // Removing overlay restores disk view.
        vfs.RemoveOverlay(logicalPath).ShouldBeTrue();
        vfs.File.ReadAllBytes(logicalPath).ShouldBe(Encoding.UTF8.GetBytes("stale-disk-content"));
    }

    [Fact]
    public async Task VirtualPluginFileSystem_ServesInMemoryAndSpilledSpillableBuffers()
    {
        var spillRoot = Path.Combine(_tempDir, "spill");
        using var spillManager = new RunSpillBufferManager(
            spillRoot,
            passSpillThresholdBytes: 16,
            dryRunTotalRamBudgetBytes: 64);

        var smallBytes = Encoding.UTF8.GetBytes("small-ram-buf");
        var largeBytes = Encoding.UTF8.GetBytes("large-spilled-buffer-over-16-bytes");

        using var smallBuffer = await spillManager.WriteBufferAsync(
            smallBytes.Length,
            SpillBufferCategory.PassBuffer,
            "small",
            (s, ct) => s.WriteAsync(smallBytes, ct).AsTask(),
            TestContext.Current.CancellationToken);

        using var largeBuffer = await spillManager.WriteBufferAsync(
            largeBytes.Length,
            SpillBufferCategory.DryRunMasterBuffer,
            "large",
            (s, ct) => s.WriteAsync(largeBytes, ct).AsTask(),
            TestContext.Current.CancellationToken);

        smallBuffer.IsSpilledToDisk.ShouldBeFalse();
        largeBuffer.IsSpilledToDisk.ShouldBeTrue();

        var smallPath = Path.Combine(_tempDir, "Small.esp");
        var largePath = Path.Combine(_tempDir, "Large.esm");

        var vfs = new VirtualPluginFileSystem();
        vfs.SetBufferOverlay(smallPath, smallBuffer);
        vfs.SetBufferOverlay(largePath, largeBuffer);

        vfs.File.Exists(smallPath).ShouldBeTrue();
        vfs.File.Exists(largePath).ShouldBeTrue();
        vfs.FileInfo.New(largePath).Length.ShouldBe(largeBytes.Length);

        using (var s = vfs.FileStream.New(smallPath, FileMode.Open, FileAccess.Read))
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            ms.ToArray().ShouldBe(smallBytes);
        }

        using (var s = vfs.File.OpenRead(largePath))
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            ms.ToArray().ShouldBe(largeBytes);
        }
    }

    [Fact]
    public void VirtualPluginFileSystem_RedirectsLogicalDataPathToAlternateOutputWithoutTouchingData()
    {
        var dataDir = Path.Combine(_tempDir, "Data");
        var altDir = Path.Combine(_tempDir, "AltOut");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(altDir);

        var dataMasterPath = Path.Combine(dataDir, "Master.esm");
        var altMasterPath = Path.Combine(altDir, "Master.esm");

        var originalBytes = Encoding.UTF8.GetBytes("original-master");
        var cleanedBytes = Encoding.UTF8.GetBytes("cleaned-master-in-alt-output");

        File.WriteAllBytes(dataMasterPath, originalBytes);
        File.WriteAllBytes(altMasterPath, cleanedBytes);

        var vfs = new VirtualPluginFileSystem();
        vfs.SetFileRedirect(dataMasterPath, altMasterPath);

        vfs.File.ReadAllBytes(dataMasterPath).ShouldBe(cleanedBytes);
        vfs.FileInfo.New(dataMasterPath).Length.ShouldBe(cleanedBytes.Length);
        File.ReadAllBytes(dataMasterPath).ShouldBe(originalBytes);
    }

    [Fact]
    public void VirtualPluginFileSystem_SupportsMutagenCreateFromBinaryOverlayFromInMemoryBuffer()
    {
        var dataDir = Path.Combine(_tempDir, "Data");
        Directory.CreateDirectory(dataDir);

        var modKey = ModKey.FromNameAndExtension("VirtualSkyrim.esp");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);
        var weapon = mod.Weapons.AddNew("VirtualSword");
        weapon.Name = "Virtual Blade";

        using var mem = new MemoryStream();
        mod.WriteToBinary(mem);
        var modBytes = mem.ToArray();

        var virtualModPath = Path.Combine(dataDir, modKey.FileName);
        File.Exists(virtualModPath).ShouldBeFalse();

        var vfs = new VirtualPluginFileSystem();
        vfs.SetBytesOverlay(virtualModPath, modBytes);

        using var overlay = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(modKey, virtualModPath),
            SkyrimRelease.SkyrimSE,
            new BinaryReadParameters { FileSystem = vfs });

        overlay.Weapons.Count.ShouldBe(1);
        overlay.Weapons.First().EditorID.ShouldBe("VirtualSword");
        File.Exists(virtualModPath).ShouldBeFalse();
    }
}
