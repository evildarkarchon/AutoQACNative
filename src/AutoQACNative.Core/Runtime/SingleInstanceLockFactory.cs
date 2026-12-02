using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Default per-&lt;AppConfigRoot&gt; named OS single-instance lock factory.
/// Uses a Windows named Mutex (Local\AutoQACNative.Instance.&lt;sha256&gt;) owned by a dedicated
/// background thread so ReleaseMutex always executes on the acquiring thread even across async awaits,
/// and an exclusive lock file on non-Windows platforms.
/// </summary>
public sealed class SingleInstanceLockFactory : ISingleInstanceLockFactory
{
    private static readonly ConcurrentDictionary<string, byte> ActiveInProcessLocks = new(StringComparer.Ordinal);

    public SingleInstanceLockResult TryAcquire(string appConfigRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appConfigRoot);

        var canonicalRoot = PathNormalization.NormalizeDirectoryPath(appConfigRoot);
        var hashInput = OperatingSystem.IsWindows()
            ? canonicalRoot.ToUpperInvariant()
            : canonicalRoot;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        var lockIdentifier = OperatingSystem.IsWindows()
            ? $@"Local\AutoQACNative.Instance.{hash}"
            : $"AutoQACNative.Instance.{hash}";

        if (!ActiveInProcessLocks.TryAdd(lockIdentifier, 0))
        {
            return new SingleInstanceLockResult(
                Acquired: false,
                Handle: null,
                AppConfigRoot: canonicalRoot,
                LockIdentifier: lockIdentifier);
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return TryAcquireWindowsMutex(canonicalRoot, lockIdentifier);
            }

            return TryAcquireFileLock(canonicalRoot, lockIdentifier);
        }
        catch
        {
            ActiveInProcessLocks.TryRemove(lockIdentifier, out _);
            throw;
        }
    }

    private static SingleInstanceLockResult TryAcquireWindowsMutex(string canonicalRoot, string lockIdentifier)
    {
        var acquiredSignal = new ManualResetEventSlim(initialState: false);
        var releaseSignal = new ManualResetEventSlim(initialState: false);
        var acquired = false;
        Exception? acquireFailure = null;

        var ownerThread = new Thread(() =>
        {
            Mutex? mutex = null;
            var ownsMutex = false;

            try
            {
                mutex = new Mutex(initiallyOwned: false, name: lockIdentifier);
                try
                {
                    ownsMutex = mutex.WaitOne(TimeSpan.Zero, exitContext: false);
                }
                catch (AbandonedMutexException)
                {
                    // Previous process terminated abnormally; ownership is now transferred to us.
                    ownsMutex = true;
                }

                acquired = ownsMutex;
            }
            catch (UnauthorizedAccessException)
            {
                // An elevated instance already holds the named mutex with a stricter ACL.
                acquired = false;
            }
            catch (Exception ex)
            {
                acquireFailure = ex;
            }
            finally
            {
                acquiredSignal.Set();
            }

            if (!ownsMutex)
            {
                mutex?.Dispose();
                return;
            }

            try
            {
                releaseSignal.Wait();
            }
            finally
            {
                try
                {
                    mutex?.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    mutex?.Dispose();
                }
            }
        })
        {
            IsBackground = true,
            Name = "AutoQACNative.InstanceLock"
        };

        ownerThread.Start();
        acquiredSignal.Wait();
        acquiredSignal.Dispose();

        if (acquireFailure is not null)
        {
            releaseSignal.Dispose();
            ownerThread.Join();
            ActiveInProcessLocks.TryRemove(lockIdentifier, out _);
            throw new IOException($"Failed to acquire single-instance lock '{lockIdentifier}'.", acquireFailure);
        }

        if (!acquired)
        {
            releaseSignal.Dispose();
            ownerThread.Join();
            ActiveInProcessLocks.TryRemove(lockIdentifier, out _);
            return new SingleInstanceLockResult(
                Acquired: false,
                Handle: null,
                AppConfigRoot: canonicalRoot,
                LockIdentifier: lockIdentifier);
        }

        return new SingleInstanceLockResult(
            Acquired: true,
            Handle: new WindowsMutexLockHandle(canonicalRoot, lockIdentifier, ownerThread, releaseSignal),
            AppConfigRoot: canonicalRoot,
            LockIdentifier: lockIdentifier);
    }

    private static SingleInstanceLockResult TryAcquireFileLock(string canonicalRoot, string lockIdentifier)
    {
        Directory.CreateDirectory(canonicalRoot);
        var lockPath = Path.Combine(canonicalRoot, ".autoqac.instance.lock");

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);

            return new SingleInstanceLockResult(
                Acquired: true,
                Handle: new FileStreamLockHandle(canonicalRoot, lockIdentifier, stream),
                AppConfigRoot: canonicalRoot,
                LockIdentifier: lockIdentifier);
        }
        catch (IOException)
        {
            ActiveInProcessLocks.TryRemove(lockIdentifier, out _);
            return new SingleInstanceLockResult(
                Acquired: false,
                Handle: null,
                AppConfigRoot: canonicalRoot,
                LockIdentifier: lockIdentifier);
        }
    }

    private sealed class WindowsMutexLockHandle(
        string appConfigRoot,
        string lockIdentifier,
        Thread ownerThread,
        ManualResetEventSlim releaseSignal) : ISingleInstanceLockHandle
    {
        private int _disposed;

        public string AppConfigRoot { get; } = appConfigRoot;
        public string LockIdentifier { get; } = lockIdentifier;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                releaseSignal.Set();
                ownerThread.Join();
            }
            finally
            {
                releaseSignal.Dispose();
                ActiveInProcessLocks.TryRemove(LockIdentifier, out _);
            }
        }
    }

    private sealed class FileStreamLockHandle(string appConfigRoot, string lockIdentifier, FileStream stream)
        : ISingleInstanceLockHandle
    {
        private int _disposed;

        public string AppConfigRoot { get; } = appConfigRoot;
        public string LockIdentifier { get; } = lockIdentifier;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                stream.Dispose();
            }
            finally
            {
                ActiveInProcessLocks.TryRemove(LockIdentifier, out _);
            }
        }
    }
}
