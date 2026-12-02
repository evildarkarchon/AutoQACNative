using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Runtime;

public sealed class SingleInstanceLockTests : IDisposable
{
    private readonly string _sandboxRoot;

    public SingleInstanceLockTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"InstanceLock_{Guid.NewGuid():N}");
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
    public void TryAcquire_SameCanonicalRoot_BlocksSecondAcquisitionUntilDisposed()
    {
        var rootA = Path.Combine(_sandboxRoot, "config-root");
        Directory.CreateDirectory(rootA);
        var rootWithTrailingSeparator = rootA + Path.DirectorySeparatorChar;
        var factory = new SingleInstanceLockFactory();

        var first = factory.TryAcquire(rootA);
        first.Acquired.ShouldBeTrue();
        first.Handle.ShouldNotBeNull();

        try
        {
            var second = factory.TryAcquire(rootWithTrailingSeparator);
            second.Acquired.ShouldBeFalse();
            second.Handle.ShouldBeNull();
            second.LockIdentifier.ShouldBe(first.LockIdentifier);
        }
        finally
        {
            first.Handle.Dispose();
        }

        using var reacquired = factory.TryAcquire(rootA).Handle;
        reacquired.ShouldNotBeNull();
    }

    [Fact]
    public void TryAcquire_DifferentConfigRoots_SucceedConcurrently()
    {
        var rootA = Path.Combine(_sandboxRoot, "config-a");
        var rootB = Path.Combine(_sandboxRoot, "config-b");
        Directory.CreateDirectory(rootA);
        Directory.CreateDirectory(rootB);
        var factory = new SingleInstanceLockFactory();

        var first = factory.TryAcquire(rootA);
        var second = factory.TryAcquire(rootB);

        try
        {
            first.Acquired.ShouldBeTrue();
            second.Acquired.ShouldBeTrue();
            first.LockIdentifier.ShouldNotBe(second.LockIdentifier);
        }
        finally
        {
            first.Handle?.Dispose();
            second.Handle?.Dispose();
        }
    }

    [Fact]
    public void TryAcquire_SameCanonicalRootFromDifferentThread_IsBlockedByOsLock()
    {
        var root = Path.Combine(_sandboxRoot, "config-cross-thread");
        Directory.CreateDirectory(root);
        var factory = new SingleInstanceLockFactory();

        var first = factory.TryAcquire(root);
        first.Acquired.ShouldBeTrue();

        try
        {
            SingleInstanceLockResult? secondResult = null;
            var worker = new Thread(() =>
            {
                secondResult = factory.TryAcquire(root);
            });
            worker.Start();
            worker.Join();

            secondResult.ShouldNotBeNull();
            secondResult.Acquired.ShouldBeFalse();
            secondResult.Handle.ShouldBeNull();

            if (OperatingSystem.IsWindows())
            {
                bool? otherThreadAcquiredOsMutex = null;
                var osProbeThread = new Thread(() =>
                {
                    using var probeMutex = new Mutex(initiallyOwned: false, name: first.LockIdentifier);
                    otherThreadAcquiredOsMutex = probeMutex.WaitOne(TimeSpan.Zero, exitContext: false);
                    if (otherThreadAcquiredOsMutex == true)
                    {
                        probeMutex.ReleaseMutex();
                    }
                });
                osProbeThread.Start();
                osProbeThread.Join();

                otherThreadAcquiredOsMutex.ShouldBe(false);
            }
        }
        finally
        {
            first.Handle?.Dispose();
        }
    }

    [Fact]
    public void TryAcquire_DisposedOnDifferentThread_ReleasesOsMutexCleanly()
    {
        var root = Path.Combine(_sandboxRoot, "config-cross-thread-dispose");
        Directory.CreateDirectory(root);
        var factory = new SingleInstanceLockFactory();

        using var acquiredSignal = new ManualResetEventSlim();
        using var allowAcquireThreadExit = new ManualResetEventSlim();
        SingleInstanceLockResult? acquired = null;

        var acquireThread = new Thread(() =>
        {
            acquired = factory.TryAcquire(root);
            acquiredSignal.Set();
            allowAcquireThreadExit.Wait();
        });
        acquireThread.Start();
        acquiredSignal.Wait(TestContext.Current.CancellationToken);

        try
        {
            acquired.ShouldNotBeNull();
            acquired.Acquired.ShouldBeTrue();
            acquired.Handle.ShouldNotBeNull();

            // Hold an open handle to the same named kernel object (simulating another process)
            // before disposing on a different thread while acquireThread stays alive.
            using var observerMutex = OperatingSystem.IsWindows()
                ? new Mutex(initiallyOwned: false, name: acquired.LockIdentifier)
                : null;

            var disposeThread = new Thread(() => acquired.Handle.Dispose());
            disposeThread.Start();
            disposeThread.Join();

            // Verify the OS named mutex itself was truly released immediately (not stuck owned by acquireThread).
            if (OperatingSystem.IsWindows() && observerMutex is not null)
            {
                bool? probeAcquired = null;
                var probeThread = new Thread(() =>
                {
                    try
                    {
                        probeAcquired = observerMutex.WaitOne(TimeSpan.Zero, exitContext: false);
                    }
                    catch (AbandonedMutexException)
                    {
                        probeAcquired = false;
                    }

                    if (probeAcquired == true)
                    {
                        observerMutex.ReleaseMutex();
                    }
                });
                probeThread.Start();
                probeThread.Join();

                probeAcquired.ShouldBe(true);
            }

            using var reacquired = factory.TryAcquire(root).Handle;
            reacquired.ShouldNotBeNull();
        }
        finally
        {
            allowAcquireThreadExit.Set();
            acquireThread.Join();
        }
    }
}
