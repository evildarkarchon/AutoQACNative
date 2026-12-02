namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Active per-&lt;AppConfigRoot&gt; single-instance lock handle.
/// Disposing releases the OS lock immediately.
/// </summary>
public interface ISingleInstanceLockHandle : IDisposable
{
    string AppConfigRoot { get; }
    string LockIdentifier { get; }
}

/// <summary>
/// Result of attempting to acquire a per-&lt;AppConfigRoot&gt; single-instance lock.
/// Never focuses or activates an existing window across USVFS/non-USVFS boundaries.
/// </summary>
public sealed record SingleInstanceLockResult(
    bool Acquired,
    ISingleInstanceLockHandle? Handle,
    string AppConfigRoot,
    string LockIdentifier);

/// <summary>
/// Acquires named OS-level single-instance locks keyed by canonical &lt;AppConfigRoot&gt; hash.
/// </summary>
public interface ISingleInstanceLockFactory
{
    SingleInstanceLockResult TryAcquire(string appConfigRoot);
}
