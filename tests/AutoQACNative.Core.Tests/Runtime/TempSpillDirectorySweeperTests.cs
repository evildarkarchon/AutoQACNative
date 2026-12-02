using AutoQACNative.Core.Runtime;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Runtime;

public sealed class TempSpillDirectorySweeperTests : IDisposable
{
    private readonly string _runsRoot;

    public TempSpillDirectorySweeperTests()
    {
        _runsRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"TempSweep_{Guid.NewGuid():N}", "runs");
        Directory.CreateDirectory(_runsRoot);
    }

    public void Dispose()
    {
        var parent = Path.GetDirectoryName(_runsRoot);
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void Sweep_RemovesDeadPidDirectoriesAndPreservesLiveAndUnrecognizedDirectories()
    {
        var deadDir = CreateRunDir("424242_run01", "spill.bin");
        var liveDir = CreateRunDir("999999_run02", "active.bin");
        var currentProcessDir = CreateRunDir($"{Environment.ProcessId}_current", "self.bin");
        var unrecognizedDir = CreateRunDir("not-a-pid-folder", "other.txt");
        var zeroPidDir = CreateRunDir("0_invalid", "zero.bin");

        var probe = Substitute.For<IProcessLivenessProbe>();
        probe.IsProcessAlive(424242).Returns(false);
        probe.IsProcessAlive(999999).Returns(true);

        var sweeper = new TempSpillDirectorySweeper(probe);
        var result = sweeper.Sweep(_runsRoot);

        result.RemovedCount.ShouldBe(1);
        result.RemovedDirectories.ShouldBe([deadDir]);
        result.SkippedLiveCount.ShouldBe(2);
        result.SkippedUnrecognizedCount.ShouldBe(2);
        result.FailedCount.ShouldBe(0);

        Directory.Exists(deadDir).ShouldBeFalse();
        Directory.Exists(liveDir).ShouldBeTrue();
        Directory.Exists(currentProcessDir).ShouldBeTrue();
        Directory.Exists(unrecognizedDir).ShouldBeTrue();
        Directory.Exists(zeroPidDir).ShouldBeTrue();
    }

    [Fact]
    public void Sweep_MissingRunsRoot_ReturnsEmptyResultWithoutThrowing()
    {
        var missingPath = Path.Combine(_runsRoot, "does-not-exist");
        var sweeper = new TempSpillDirectorySweeper();

        var result = sweeper.Sweep(missingPath);

        result.RemovedCount.ShouldBe(0);
        result.SkippedLiveCount.ShouldBe(0);
        result.SkippedUnrecognizedCount.ShouldBe(0);
        result.FailedCount.ShouldBe(0);
    }

    [Fact]
    public void Sweep_LockedFileInDeadPidDirectory_RecordsFailureWithoutThrowing()
    {
        var deadLockedDir = CreateRunDir("555555_locked", "locked.tmp");
        var deadCleanDir = CreateRunDir("555556_clean", "clean.tmp");
        var lockedFilePath = Path.Combine(deadLockedDir, "locked.tmp");

        var probe = Substitute.For<IProcessLivenessProbe>();
        probe.IsProcessAlive(555555).Returns(false);
        probe.IsProcessAlive(555556).Returns(false);

        var sweeper = new TempSpillDirectorySweeper(probe);

        using (new FileStream(lockedFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = sweeper.Sweep(_runsRoot);

            result.RemovedCount.ShouldBe(1);
            result.FailedCount.ShouldBe(1);
            Directory.Exists(deadCleanDir).ShouldBeFalse();
            Directory.Exists(deadLockedDir).ShouldBeTrue();
        }
    }

    private string CreateRunDir(string name, string sampleFile)
    {
        var path = Path.Combine(_runsRoot, name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, sampleFile), "sample");
        return path;
    }
}
