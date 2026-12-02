using System.Text;
using AutoQACNative.Core.Loot;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Loot;

public sealed class PluginCrc32HasherTests : IDisposable
{
    private readonly string _sandboxRoot;

    public PluginCrc32HasherTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Crc32_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ComputeCrc32_MatchesIeee8023TestVectorAndBigEndianLootHexFormat()
    {
        var ct = TestContext.Current.CancellationToken;
        var hasher = new PluginCrc32Hasher();
        var bytes = Encoding.ASCII.GetBytes("123456789");

        // Known IEEE 802.3 / zlib CRC-32 test vector: "123456789" -> 0xCBF43926 (not byte-reversed 0x2639F4CB).
        var spanCrc = hasher.ComputeCrc32(bytes);
        spanCrc.ShouldBe(0xCBF43926u);
        $"0x{spanCrc:X8}".ShouldBe("0xCBF43926");

        var filePath = Path.Combine(_sandboxRoot, "TestPlugin.esp");
        await File.WriteAllBytesAsync(filePath, bytes, ct);

        var fileCrc = await hasher.ComputeCrc32Async(filePath, cancellationToken: ct);
        fileCrc.ShouldBe(0xCBF43926u);
    }

    [Fact]
    public async Task ComputeCrc32Async_CachesUnchangedFileAndInvalidatesWhenSizeOrTimestampChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        var hasher = new PluginCrc32Hasher();
        var filePath = Path.Combine(_sandboxRoot, "CachedPlugin.esp");

        await File.WriteAllBytesAsync(filePath, "123456789"u8.ToArray(), ct);
        var originalWriteTime = File.GetLastWriteTimeUtc(filePath);

        var firstCrc = await hasher.ComputeCrc32Async(filePath, cancellationToken: ct);
        firstCrc.ShouldBe(0xCBF43926u);

        // Overwrite with DIFFERENT same-length content AND different timestamp -> must invalidate cache and recompute.
        await File.WriteAllBytesAsync(filePath, "987654321"u8.ToArray(), ct);
        File.SetLastWriteTimeUtc(filePath, originalWriteTime.AddSeconds(5));

        var updatedCrc = await hasher.ComputeCrc32Async(filePath, cancellationToken: ct);
        updatedCrc.ShouldBe(0x015F0201u);
        updatedCrc.ShouldNotBe(firstCrc);

        // Same-length overwrite keeping exact same timestamp -> bypassCache=true forces fresh disk hash.
        var fixedTime = File.GetLastWriteTimeUtc(filePath);
        await File.WriteAllBytesAsync(filePath, "123456789"u8.ToArray(), ct);
        File.SetLastWriteTimeUtc(filePath, fixedTime);

        var cachedStaleCrc = await hasher.ComputeCrc32Async(filePath, bypassCache: false, cancellationToken: ct);
        cachedStaleCrc.ShouldBe(0x015F0201u);

        var freshCrc = await hasher.ComputeCrc32Async(filePath, bypassCache: true, cancellationToken: ct);
        freshCrc.ShouldBe(0xCBF43926u);
    }
}
