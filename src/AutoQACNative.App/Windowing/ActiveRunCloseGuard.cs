using Avalonia.Controls;
using Avalonia.Threading;

namespace AutoQACNative.App.Windowing;

/// <summary>
/// Thread-safe implementation of <see cref="IActiveRunCloseGuard"/> ensuring active runs prompt before exit
/// and never terminate during a non-cancellable atomic Plugin commit window.
/// </summary>
public sealed class ActiveRunCloseGuard : IActiveRunCloseGuard
{
    private readonly Lock _sync = new();

    private ActiveRunSession? _activeRun;
    private int _commitDepth;
    private string? _activeCommitPluginName;
    private TaskCompletionSource? _commitDrainTcs;
    private bool _isClosePending;
    private bool _approvedToClose;

    public bool IsRunActive
    {
        get
        {
            lock (_sync)
            {
                return _activeRun is not null;
            }
        }
    }

    public bool IsInNonCancellableCommit
    {
        get
        {
            lock (_sync)
            {
                return _commitDepth > 0;
            }
        }
    }

    public bool IsClosePending
    {
        get
        {
            lock (_sync)
            {
                return _isClosePending;
            }
        }
    }

    public ActiveRunProgressSnapshot? CurrentRun
    {
        get
        {
            lock (_sync)
            {
                return _activeRun?.Progress;
            }
        }
    }

    public event EventHandler? StateChanged;

    public IDisposable BeginRun(
        int totalCount,
        bool isDryRun,
        Action requestCancel,
        Task? runCompletionTask = null)
    {
        ArgumentNullException.ThrowIfNull(requestCancel);

        var normalizedTotal = Math.Max(0, totalCount);
        var session = new ActiveRunSession(
            new ActiveRunProgressSnapshot(0, normalizedTotal, isDryRun),
            requestCancel,
            runCompletionTask);

        lock (_sync)
        {
            _activeRun = session;
            _approvedToClose = false;
        }

        RaiseStateChanged();
        return new OneShotScope(() => EndRun(session));
    }

    public void UpdateRunProgress(int completedCount, int totalCount, string? activePluginName = null)
    {
        var changed = false;

        lock (_sync)
        {
            if (_activeRun is not null)
            {
                var safeTotal = Math.Max(0, totalCount);
                var safeCompleted = safeTotal > 0 ? Math.Clamp(completedCount, 0, safeTotal) : Math.Max(0, completedCount);
                _activeRun.Progress = _activeRun.Progress with
                {
                    CompletedCount = safeCompleted,
                    TotalCount = safeTotal,
                    ActivePluginName = activePluginName ?? _activeRun.Progress.ActivePluginName
                };
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    public IDisposable EnterNonCancellableCommitWindow(string? pluginName = null)
    {
        lock (_sync)
        {
            _commitDepth++;
            if (!string.IsNullOrWhiteSpace(pluginName))
            {
                _activeCommitPluginName = pluginName;
            }

            if (_commitDepth == 1)
            {
                _commitDrainTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _approvedToClose = false;
            }
        }

        RaiseStateChanged();
        return new OneShotScope(ExitNonCancellableCommitWindow);
    }

    public Task WaitForNonCancellableCommitToFinishAsync(CancellationToken cancellationToken = default)
    {
        Task? waitTask;
        lock (_sync)
        {
            waitTask = _commitDepth > 0 ? _commitDrainTcs?.Task : null;
        }

        if (waitTask is null)
        {
            return Task.CompletedTask;
        }

        return waitTask.WaitAsync(cancellationToken);
    }

    public bool ShouldInterceptClose(WindowCloseReason closeReason = WindowCloseReason.WindowClosing)
    {
        lock (_sync)
        {
            if (_approvedToClose)
            {
                return false;
            }

            return _activeRun is not null || _commitDepth > 0 || _isClosePending;
        }
    }

    public async Task<CloseGuardDecision> RequestCloseAsync(
        Func<ActiveRunClosePrompt, Task<bool>> confirmAsync,
        Action? approveAndClose = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmAsync);

        ActiveRunSession? runSnapshot;
        ActiveRunClosePrompt prompt;

        lock (_sync)
        {
            if (_isClosePending)
            {
                return CloseGuardDecision.AlreadyPending;
            }

            if (_activeRun is null && _commitDepth == 0)
            {
                _approvedToClose = true;
                runSnapshot = null;
                prompt = null!;
            }
            else
            {
                _isClosePending = true;
                runSnapshot = _activeRun;
                prompt = BuildPromptLocked();
            }
        }

        if (runSnapshot is null && prompt is null)
        {
            approveAndClose?.Invoke();
            return CloseGuardDecision.AllowedImmediately;
        }

        RaiseStateChanged();

        try
        {
            var confirmed = await confirmAsync(prompt).ConfigureAwait(false);
            if (!confirmed)
            {
                return CloseGuardDecision.CancelledByUser;
            }

            Action? cancelAction;
            Task? completionTask;

            lock (_sync)
            {
                cancelAction = _activeRun?.RequestCancel ?? runSnapshot?.RequestCancel;
                completionTask = _activeRun?.RunCompletionTask ?? runSnapshot?.RunCompletionTask;
            }

            cancelAction?.Invoke();

            // Always wait for any in-flight non-cancellable atomic commit window before permitting exit.
            await WaitForNonCancellableCommitToFinishAsync(cancellationToken).ConfigureAwait(false);

            if (completionTask is not null)
            {
                try
                {
                    await completionTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Active run ended via cooperative cancellation or teardown failure; proceed after commit barrier.
                }
            }

            // Re-check commit barrier in case a commit window closed synchronously right as the run unwound.
            await WaitForNonCancellableCommitToFinishAsync(cancellationToken).ConfigureAwait(false);

            lock (_sync)
            {
                _approvedToClose = true;
            }

            approveAndClose?.Invoke();
            return CloseGuardDecision.ApprovedAfterCancel;
        }
        finally
        {
            lock (_sync)
            {
                _isClosePending = false;
            }

            RaiseStateChanged();
        }
    }

    public IDisposable AttachToWindow(
        Window window,
        Func<ActiveRunClosePrompt, Task<bool>> confirmAsync)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(confirmAsync);

        void OnWindowClosing(object? sender, WindowClosingEventArgs args)
        {
            if (!ShouldInterceptClose(args.CloseReason))
            {
                return;
            }

            args.Cancel = true;

            _ = HandleInterceptedWindowCloseAsync(window, confirmAsync);
        }

        window.Closing += OnWindowClosing;
        return new OneShotScope(() => window.Closing -= OnWindowClosing);
    }

    private async Task HandleInterceptedWindowCloseAsync(
        Window window,
        Func<ActiveRunClosePrompt, Task<bool>> confirmAsync)
    {
        try
        {
            await RequestCloseAsync(
                confirmAsync,
                approveAndClose: () => Dispatcher.UIThread.Post(window.Close)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Prevent unobserved task exceptions from fire-and-forget Closing handler; leave window open.
        }
    }

    private ActiveRunClosePrompt BuildPromptLocked()
    {
        var progress = _activeRun?.Progress;
        var completed = progress?.CompletedCount ?? 0;
        var total = progress?.TotalCount ?? 0;
        var isDryRun = progress?.IsDryRun ?? false;
        var inCommit = _commitDepth > 0;
        var pluginName = _activeCommitPluginName ?? progress?.ActivePluginName;

        var runLabel = isDryRun ? "A Dry Run" : "A cleaning run";
        var progressSuffix = total > 0 ? $" ({completed}/{total})" : string.Empty;
        var commitNote = inCommit
            ? " Waiting for the current atomic Plugin commit to finish before exiting."
            : string.Empty;

        var title = isDryRun ? "Dry Run in Progress" : "Cleaning Run in Progress";
        var message = $"{runLabel} is in progress{progressSuffix}. Cancel safely and exit?{commitNote}";

        return new ActiveRunClosePrompt(
            Title: title,
            Message: message,
            CompletedCount: completed,
            TotalCount: total,
            IsDryRun: isDryRun,
            IsInNonCancellableCommit: inCommit,
            ActivePluginName: pluginName);
    }

    private void EndRun(ActiveRunSession session)
    {
        var changed = false;
        lock (_sync)
        {
            if (ReferenceEquals(_activeRun, session))
            {
                _activeRun = null;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    private void ExitNonCancellableCommitWindow()
    {
        TaskCompletionSource? drainToComplete = null;

        lock (_sync)
        {
            if (_commitDepth <= 0)
            {
                return;
            }

            _commitDepth--;
            if (_commitDepth == 0)
            {
                _activeCommitPluginName = null;
                drainToComplete = _commitDrainTcs;
                _commitDrainTcs = null;
            }
        }

        drainToComplete?.TrySetResult();
        RaiseStateChanged();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private sealed class ActiveRunSession(
        ActiveRunProgressSnapshot progress,
        Action requestCancel,
        Task? runCompletionTask)
    {
        public ActiveRunProgressSnapshot Progress { get; set; } = progress;
        public Action RequestCancel { get; } = requestCancel;
        public Task? RunCompletionTask { get; } = runCompletionTask;
    }

    private sealed class OneShotScope(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose()
        {
            Interlocked.Exchange(ref _onDispose, null)?.Invoke();
        }
    }
}
