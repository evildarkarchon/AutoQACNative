using Avalonia.Controls;

namespace AutoQACNative.App.Windowing;

/// <summary>
/// Immutable progress snapshot of an active Cleaning Queue run used by <see cref="IActiveRunCloseGuard"/>.
/// </summary>
public sealed record ActiveRunProgressSnapshot(
    int CompletedCount,
    int TotalCount,
    bool IsDryRun,
    string? ActivePluginName = null);

/// <summary>
/// Confirmation payload presented to the user when attempting to close the window during an active run.
/// </summary>
public sealed record ActiveRunClosePrompt(
    string Title,
    string Message,
    int CompletedCount,
    int TotalCount,
    bool IsDryRun,
    bool IsInNonCancellableCommit,
    string? ActivePluginName);

/// <summary>
/// Outcome of an active-run close-guard evaluation.
/// </summary>
public enum CloseGuardDecision
{
    /// <summary>
    /// No run or atomic commit was active; immediate close permitted without prompting.
    /// </summary>
    AllowedImmediately = 0,

    /// <summary>
    /// User declined closing the window; active run continues uninterrupted.
    /// </summary>
    CancelledByUser = 1,

    /// <summary>
    /// User confirmed close, cooperative cancel was requested, any in-flight atomic commit finished,
    /// and window teardown was approved.
    /// </summary>
    ApprovedAfterCancel = 2,

    /// <summary>
    /// A close confirmation or safe-unwind wait is already in progress.
    /// </summary>
    AlreadyPending = 3
}

/// <summary>
/// Intercepts window close requests (<c>×</c> / <c>Alt+F4</c>) during active Cleaning Queue runs,
/// coordinates user confirmation and graceful cancellation, and guarantees any in-flight
/// non-cancellable atomic commit window finishes before permitting close.
/// </summary>
public interface IActiveRunCloseGuard
{
    bool IsRunActive { get; }
    bool IsInNonCancellableCommit { get; }
    bool IsClosePending { get; }
    ActiveRunProgressSnapshot? CurrentRun { get; }

    event EventHandler? StateChanged;

    IDisposable BeginRun(
        int totalCount,
        bool isDryRun,
        Action requestCancel,
        Task? runCompletionTask = null);

    void UpdateRunProgress(int completedCount, int totalCount, string? activePluginName = null);

    IDisposable EnterNonCancellableCommitWindow(string? pluginName = null);

    Task WaitForNonCancellableCommitToFinishAsync(CancellationToken cancellationToken = default);

    bool ShouldInterceptClose(WindowCloseReason closeReason = WindowCloseReason.WindowClosing);

    Task<CloseGuardDecision> RequestCloseAsync(
        Func<ActiveRunClosePrompt, Task<bool>> confirmAsync,
        Action? approveAndClose = null,
        CancellationToken cancellationToken = default);

    IDisposable AttachToWindow(
        Window window,
        Func<ActiveRunClosePrompt, Task<bool>> confirmAsync);
}
