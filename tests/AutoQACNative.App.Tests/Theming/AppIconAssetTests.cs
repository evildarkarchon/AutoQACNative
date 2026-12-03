using System.Buffers.Binary;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Theming;

public sealed class AppIconAssetTests
{
    private static readonly int[] ExpectedSizes = [16, 24, 32, 48, 64, 128, 256];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void AutoQACNativeIco_ContainsValidMultiResolutionFramesForAllRequiredSizes()
    {
        var iconPath = LocateAppIconPath();
        File.Exists(iconPath).ShouldBeTrue($"Expected multi-resolution icon at '{iconPath}'.");

        var bytes = File.ReadAllBytes(iconPath);
        bytes.Length.ShouldBeGreaterThan(22);

        var reserved = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0, 2));
        var imageType = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2, 2));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));

        reserved.ShouldBe((ushort)0);
        imageType.ShouldBe((ushort)1);
        count.ShouldBe((ushort)ExpectedSizes.Length);

        var discoveredSizes = new List<int>(count);

        for (var i = 0; i < count; i++)
        {
            var entryOffset = 6 + (i * 16);
            var width = bytes[entryOffset] == 0 ? 256 : bytes[entryOffset];
            var height = bytes[entryOffset + 1] == 0 ? 256 : bytes[entryOffset + 1];
            var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(entryOffset + 6, 2));
            var bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(entryOffset + 8, 4));
            var imageOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(entryOffset + 12, 4));

            width.ShouldBe(height);
            bitCount.ShouldBe((ushort)32);
            bytesInRes.ShouldBeGreaterThan(32);
            imageOffset.ShouldBeGreaterThanOrEqualTo(6 + (count * 16));
            (imageOffset + bytesInRes).ShouldBeLessThanOrEqualTo(bytes.Length);

            var payload = bytes.AsSpan(imageOffset, bytesInRes);
            payload[..8].SequenceEqual(PngSignature).ShouldBeTrue($"Frame {width}x{height} must contain a valid PNG payload.");

            var pngWidth = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(16, 4));
            var pngHeight = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(20, 4));
            pngWidth.ShouldBe(width);
            pngHeight.ShouldBe(height);

            discoveredSizes.Add(width);
        }

        discoveredSizes.OrderBy(static s => s).ShouldBe(ExpectedSizes);
    }

    [AvaloniaFact]
    public void AutoQACNativeIco_LoadsCleanlyIntoAvaloniaWindowIcon()
    {
        var iconPath = LocateAppIconPath();
        using var stream = File.OpenRead(iconPath);

        var icon = new WindowIcon(stream);
        icon.ShouldNotBeNull();
    }

    private static string LocateAppIconPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutoQACNative.slnx")))
            {
                return Path.Combine(directory.FullName, "src", "AutoQACNative.App", "Assets", "AutoQACNative.ico");
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate AutoQACNative.slnx upward from '{AppContext.BaseDirectory}'.");
    }
}
