using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Patching;
using AutoQACNative.Core.Runtime;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Patching;

public sealed class RunSpillBufferManagerTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public RunSpillBufferManagerTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Spill_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task WriteBufferAsync_KeepsPassBufferInMemoryAtOrBelowThresholdWithoutCreatingTempDir()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new SpillBufferManagerFactory(_appPaths, new CleaningEngineOptions());
        using var manager = factory.CreateRunManager("run-small");

        manager.PassSpillThresholdBytes.ShouldBe(RunSpillBufferManager.DefaultPassSpillThresholdBytes);
        manager.DryRunTotalRamBudgetBytes.ShouldBe(RunSpillBufferManager.DefaultDryRunTotalRamBudgetBytes);
        manager.RunSpillDirectory.ShouldBe(_appPaths.GetRunSpillDirectory(Environment.ProcessId, "run-small"));

        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        using var buffer = await manager.WriteBufferAsync(
            payload.Length,
            SpillBufferCategory.PassBuffer,
            "MyMod.esp",
            async (stream, token) => await stream.WriteAsync(payload, token),
            ct);

        buffer.IsSpilledToDisk.ShouldBeFalse();
        buffer.SpilledFilePath.ShouldBeNull();
        buffer.Length.ShouldBe(payload.Length);
        buffer.TryGetInMemoryBytes(out var mem).ShouldBeTrue();
        mem.ToArray().ShouldBe(payload);
        Directory.Exists(manager.RunSpillDirectory).ShouldBeFalse();

        // Opening multiple independent read streams works cleanly.
        using (var s1 = buffer.OpenReadStream())
        using (var s2 = buffer.OpenReadStream())
        {
            var b1 = new byte[payload.Length];
            var b2 = new byte[payload.Length];
            s1.ReadExactly(b1);
            s2.ReadExactly(b2);
            b1.ShouldBe(payload);
            b2.ShouldBe(payload);
        }
    }

    [Fact]
    public async Task WriteBufferAsync_SpillsPassBufferExceedingDefault64MiBToRunDirectoryAndCleansUp()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new SpillBufferManagerFactory(_appPaths, new CleaningEngineOptions());
        string runDir;
        string? spilledPath;

        const long over64MiB = RunSpillBufferManager.DefaultPassSpillThresholdBytes + 4096;

        using (var manager = factory.CreateRunManager("run-large"))
        {
            runDir = manager.RunSpillDirectory;
            using var buffer = await manager.WriteBufferAsync(
                over64MiB,
                SpillBufferCategory.PassBuffer,
                "HugePlugin.esm",
                async (stream, token) =>
                {
                    var chunk = new byte[1024 * 1024];
                    Array.Fill(chunk, (byte)0x5A);
                    var remaining = over64MiB;
                    while (remaining > 0)
                    {
                        var writeCount = (int)Math.Min(chunk.Length, remaining);
                        await stream.WriteAsync(chunk.AsMemory(0, writeCount), token);
                        remaining -= writeCount;
                    }
                },
                ct);

            buffer.IsSpilledToDisk.ShouldBeTrue();
            buffer.SpilledFilePath.ShouldNotBeNull();
            spilledPath = buffer.SpilledFilePath;
            Path.GetDirectoryName(spilledPath).ShouldBe(runDir);
            File.Exists(spilledPath).ShouldBeTrue();
            new FileInfo(spilledPath).Length.ShouldBe(over64MiB);
            buffer.TryGetInMemoryBytes(out _).ShouldBeFalse();
            manager.SpilledFileCount.ShouldBe(1);

            var payloadSource = buffer.ToPayloadSource();
            payloadSource.Length.ShouldBe(over64MiB);

            using (var reader = buffer.OpenReadStream())
            {
                reader.Length.ShouldBe(over64MiB);
                var head = new byte[16];
                reader.ReadExactly(head);
                head.ShouldAllBe(b => b == 0x5A);
            }

            buffer.Dispose();
            File.Exists(spilledPath).ShouldBeFalse();
        }

        Directory.Exists(runDir).ShouldBeFalse();
    }

    [Fact]
    public async Task WriteBufferAsync_SpillsChainedDryRunMastersAboveTotalRamBudgetAndReleasesBudgetOnDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new SpillBufferManagerFactory(
            _appPaths,
            new CleaningEngineOptions
            {
                PassSpillThresholdBytes = 1024,
                DryRunTotalRamBudgetBytes = 2048
            });

        using var manager = factory.CreateRunManager("run-dryrun");

        static Task WriteFilledAsync(Stream stream, int count, byte value, CancellationToken token)
        {
            var data = new byte[count];
            Array.Fill(data, value);
            return stream.WriteAsync(data, token).AsTask();
        }

        // First two 1024-byte Dry Run masters fit within the 2048-byte total RAM budget
        using var masterA = await manager.WriteBufferAsync(
            1024, SpillBufferCategory.DryRunMasterBuffer, "MasterA.esm",
            (s, t) => WriteFilledAsync(s, 1024, 0x11, t), ct);
        using var masterB = await manager.WriteBufferAsync(
            1024, SpillBufferCategory.DryRunMasterBuffer, "MasterB.esm",
            (s, t) => WriteFilledAsync(s, 1024, 0x22, t), ct);

        masterA.IsSpilledToDisk.ShouldBeFalse();
        masterB.IsSpilledToDisk.ShouldBeFalse();
        manager.CurrentDryRunRamBytes.ShouldBe(2048);

        // Third 512-byte Dry Run master exceeds the 2048-byte total RAM budget -> spills to disk
        using var masterC = await manager.WriteBufferAsync(
            512, SpillBufferCategory.DryRunMasterBuffer, "MasterC.esm",
            (s, t) => WriteFilledAsync(s, 512, 0x33, t), ct);

        masterC.IsSpilledToDisk.ShouldBeTrue();
        manager.CurrentDryRunRamBytes.ShouldBe(2048);

        // Disposing masterA releases 1024 bytes of RAM budget -> next 512-byte Dry Run master stays in RAM
        masterA.Dispose();
        manager.CurrentDryRunRamBytes.ShouldBe(1024);

        using var masterD = await manager.WriteBufferAsync(
            512, SpillBufferCategory.DryRunMasterBuffer, "MasterD.esm",
            (s, t) => WriteFilledAsync(s, 512, 0x44, t), ct);

        masterD.IsSpilledToDisk.ShouldBeFalse();
        manager.CurrentDryRunRamBytes.ShouldBe(1536);
    }

    [Fact]
    public async Task WriteBufferAsync_DiskFullIOException_DeletesPartialTempFileAndThrowsFatalDiagnostic()
    {
        var ct = TestContext.Current.CancellationToken;
        var runDir = _appPaths.GetRunSpillDirectory(Environment.ProcessId, "run-diskfull");
        var failingFactory = new FailingAfterBytesSpillStreamFactory(
            failAfterBytes: 128,
            hResult: unchecked((int)0x80070070)); // ERROR_DISK_FULL

        using var manager = new RunSpillBufferManager(
            runDir,
            passSpillThresholdBytes: 64,
            dryRunTotalRamBudgetBytes: 128,
            streamFactory: failingFactory);

        var ex = await Should.ThrowAsync<TempSpillFatalIOException>(() =>
            manager.WriteBufferAsync(
                512,
                SpillBufferCategory.PassBuffer,
                "DiskFullTest.esp",
                async (stream, token) =>
                {
                    await stream.WriteAsync(new byte[256], token);
                    await stream.WriteAsync(new byte[256], token);
                },
                ct));

        ex.IsDiskFull.ShouldBeTrue();
        ex.RunSpillDirectory.ShouldBe(runDir);
        ex.TempFilePath.ShouldNotBeNull();
        ex.Message.ShouldContain("disk full", Case.Insensitive);
        File.Exists(ex.TempFilePath).ShouldBeFalse();
        Directory.GetFiles(runDir).ShouldBeEmpty();
    }

    [Fact]
    public async Task WriteBufferAsync_CancellationDuringSpill_DeletesPartialTempFileAndRethrows()
    {
        using var cts = new CancellationTokenSource();
        var runDir = _appPaths.GetRunSpillDirectory(Environment.ProcessId, "run-cancel");

        using var manager = new RunSpillBufferManager(
            runDir,
            passSpillThresholdBytes: 64,
            dryRunTotalRamBudgetBytes: 128);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            manager.WriteBufferAsync(
                512,
                SpillBufferCategory.PassBuffer,
                "CancelTest.esp",
                async (stream, token) =>
                {
                    await stream.WriteAsync(new byte[128], token);
                    cts.Cancel();
                    token.ThrowIfCancellationRequested();
                },
                cts.Token));

        Directory.GetFiles(runDir).ShouldBeEmpty();
    }

    private sealed class FailingAfterBytesSpillStreamFactory : ISpillFileStreamFactory
    {
        private readonly long _failAfterBytes;
        private readonly int _hResult;

        public FailingAfterBytesSpillStreamFactory(long failAfterBytes, int hResult)
        {
            _failAfterBytes = failAfterBytes;
            _hResult = hResult;
        }

        public Stream CreateWriteStream(string filePath, long expectedLength)
        {
            var inner = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return new DiskFullFaultInjectingStream(inner, _failAfterBytes, _hResult);
        }

        private sealed class DiskFullFaultInjectingStream : Stream
        {
            private readonly Stream _inner;
            private readonly long _failAfterBytes;
            private readonly int _hResult;
            private long _written;

            public DiskFullFaultInjectingStream(Stream inner, long failAfterBytes, int hResult)
            {
                _inner = inner;
                _failAfterBytes = failAfterBytes;
                _hResult = hResult;
            }

            public override bool CanRead => false;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => true;
            public override long Length => _inner.Length;
            public override long Position
            {
                get => _inner.Position;
                set => _inner.Position = value;
            }

            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void SetLength(long value) => _inner.SetLength(value);

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (_written + count > _failAfterBytes)
                {
                    throw new IOException("There is not enough space on the disk.", _hResult);
                }

                _inner.Write(buffer, offset, count);
                _written += count;
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_written + buffer.Length > _failAfterBytes)
                {
                    throw new IOException("There is not enough space on the disk.", _hResult);
                }

                _written += buffer.Length;
                return _inner.WriteAsync(buffer, cancellationToken);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                }

                base.Dispose(disposing);
            }

            public override ValueTask DisposeAsync() => _inner.DisposeAsync();
        }
    }
}
